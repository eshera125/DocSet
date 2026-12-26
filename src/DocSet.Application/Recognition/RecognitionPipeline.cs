using System.Security.Cryptography;

namespace DocSet.Application.Recognition;

public sealed class RecognitionPipeline(IPdfTextExtractor pdfText, IPageImages images, IImageOcr localOcr,
    IDocumentClassifier classifier, IRequisiteExtractor extractor, IRequisiteValidator validator,
    IEnumerable<IRecognitionProvider> providers, IPageStructureAnalyzer? structure = null) : IRecognitionPipeline
{
    private readonly IPageStructureAnalyzer _structure = structure ?? new PageStructureAnalyzer();

    public async Task<RecognitionResult> ReadAsync(Guid id, string path, RecognitionOptions options, CancellationToken cancellationToken)
    {
        path = Path.GetFullPath(path);
        bool pdf = Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        if (!pdf && !new[] { ".png", ".jpg", ".jpeg", ".tif", ".tiff" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Выберите PDF, JPEG, PNG или TIFF.");
        await using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is 0 or > RecognitionLimits.MaxFileBytes)
            throw new InvalidDataException("Поддерживаются файлы размером до 150 МБ.");
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(input, cancellationToken).ConfigureAwait(false));
        var source = new RecognitionSource(path, Path.GetFileName(path), hash, input.Length);
        var warnings = new List<string>();
        var errors = new List<string>();
        IReadOnlyList<RecognizedPage>? textPages = null;
        if (pdf)
        {
            try
            {
                input.Position = 0;
                textPages = pdfText.Read(input, cancellationToken);
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                warnings.Add("Текстовый слой PDF недоступен. " + error.Message);
            }
        }
        using var rasterSource = new PageImageSession(images, path);
        int count = textPages?.Count ?? (await rasterSource.GetAsync(cancellationToken).ConfigureAwait(false)).Count;
        if (count is < 1 or > RecognitionLimits.MaxPagesPerFile)
            throw new InvalidDataException($"Поддерживаются файлы от 1 до {RecognitionLimits.MaxPagesPerFile} страниц.");
        var pages = new List<RecognizedPage>(count);
        async Task<PageImage> Render(int page, CancellationToken token)
        {
            if (page < 1 || page > count) throw new ArgumentOutOfRangeException(nameof(page));
            var document = await rasterSource.GetAsync(token).ConfigureAwait(false);
            return await document.RenderAsync(page, token).ConfigureAwait(false);
        }
        async Task<PageImage?> RenderRegion(int page, PageRegion region, CancellationToken token)
        {
            var document = await rasterSource.GetAsync(token).ConfigureAwait(false);
            return document is IPageRegionImages regional
                ? await regional.RenderRegionAsync(page, region, token).ConfigureAwait(false) : null;
        }
        async Task<PageImage> RenderVision(int page, CancellationToken token)
        {
            var document = await rasterSource.GetAsync(token).ConfigureAwait(false);
            return document is IPageVisionImages vision
                ? await vision.RenderVisionAsync(page, null, token).ConfigureAwait(false)
                : await Render(page, token).ConfigureAwait(false);
        }
        async Task<PageImage?> RenderVisionRegion(int page, PageRegion region, CancellationToken token)
        {
            var document = await rasterSource.GetAsync(token).ConfigureAwait(false);
            return document is IPageVisionImages vision
                ? await vision.RenderVisionAsync(page, region, token).ConfigureAwait(false)
                : await RenderRegion(page, region, token).ConfigureAwait(false);
        }
        bool visionOnly = options.Mode == RecognitionMode.Ollama && options.UsePageImages;

        for (int page = 1; page <= count; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var layer = textPages?[page - 1];
            if (visionOnly)
            {
                pages.Add(new(page, RecognitionProvider.Ollama, [], layer?.Warning, Unreadable: true));
                continue;
            }
            if (layer is { Unreadable: false })
            {
                pages.Add(_structure.Analyze(layer));
                continue;
            }
            try
            {
                var image = await Render(page, cancellationToken).ConfigureAwait(false);
                var recognized = await localOcr.ReadAsync(image, page, cancellationToken).ConfigureAwait(false);
                string warning = string.Join(" ", new[] { layer?.Warning, recognized.Warning }
                    .Where(message => !string.IsNullOrWhiteSpace(message)));
                pages.Add(_structure.Analyze(recognized with { Warning = warning.Length > 0 ? warning : null }));
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                pages.Add(new(page, RecognitionProvider.LocalOcr, [], error.Message, Unreadable: true));
                errors.Add($"Страница {page}. {error.Message}");
            }
        }

        var kind = classifier.Classify(pages);
        if (!visionOnly && localOcr is INumberRegionOcr regionOcr && (kind == RecognizedKind.Other || RegistrationNumberParser.IsRegistration(kind)))
        {
            foreach (var area in RegistrationNumberEvidence.Locate(kind, pages))
            {
                try
                {
                    if (await RenderRegion(area.Page, area.Region, cancellationToken).ConfigureAwait(false) is not { } crop) continue;
                    var readings = await regionOcr.ReadAsync(crop, area.Page, area.Region, area.Rotation, area.Multiline,
                        cancellationToken).ConfigureAwait(false);
                    var page = pages[area.Page - 1];
                    pages[area.Page - 1] = page with { NumberReadings = (page.NumberReadings ?? []).Concat(readings).ToArray() };
                }
                catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                { warnings.Add($"Дополнительный OCR номера, страница {area.Page}. {error.Message}"); }
            }
            if (kind == RecognizedKind.Other) kind = classifier.Classify(pages);
        }
        var fields = extractor.Extract(kind, pages).ToDictionary(field => field.Field);
        var modelFields = new List<RecognizedField>();
        if (options.Mode is RecognitionMode.Ollama or RecognitionMode.LocalWithOllama)
        {
            int providerLimit = options.UsePageImages ? 8 : 24;
            if (count > providerLimit)
                warnings.Add($"Ollama получает первые {providerLimit} страниц.");
            var provider = providers.SingleOrDefault(candidate => candidate.Kind == RecognitionProvider.Ollama);
            if (provider is null || string.IsNullOrWhiteSpace(options.Model))
                errors.Add("Выберите доступную модель Ollama.");
            else if (!options.UsePageImages && pages.All(page => page.Blocks.Count == 0))
                errors.Add("Текст документа недоступен. Выберите Ollama с передачей изображений.");
            else
            {
                try
                {
                    var inputPages = new ProviderInput(options.Model, pages, options.UsePageImages, RenderVision, kind,
                        fields.GetValueOrDefault(Requisite.Number)?.NumberCandidates, RenderVisionRegion);
                    var response = await provider.ExtractAsync(inputPages, cancellationToken).ConfigureAwait(false);
                    warnings.AddRange(response.Warnings ?? []);
                    var evidence = RequisiteRules.Evidence(pages).GroupBy(line => line.Page).ToDictionary(g => g.Key, g => g.ToArray());
                    foreach (var candidate in response.Fields.Where(item => item.Field is not (Requisite.PageCount or Requisite.Number))
                                 .OrderBy(item => item.Field).DistinctBy(item => item.Field))
                    {
                        if (candidate.Page < 1 || candidate.Page > count || string.IsNullOrWhiteSpace(candidate.Value) ||
                            string.IsNullOrWhiteSpace(candidate.Quote)) continue;
                        if (!fields.ContainsKey(candidate.Field)) continue;
                        bool literal = candidate.Quote.Contains(candidate.Value, StringComparison.OrdinalIgnoreCase);
                        var line = evidence.GetValueOrDefault(candidate.Page)?.FirstOrDefault(block =>
                            block.Quote.Contains(candidate.Quote, StringComparison.OrdinalIgnoreCase));
                        if (!literal || (line is null && !(candidate.FromImage && options.UsePageImages))) continue;
                        var previous = fields[candidate.Field];
                        var inferred = kind;
                        if (candidate.Field == Requisite.Type)
                        {
                            inferred = classifier.Classify([new RecognizedPage(1, RecognitionProvider.Ollama, [new TextBlock(candidate.Quote)])]);
                            if (inferred == RecognizedKind.Other) continue;
                        }
                        string value = candidate.Field == Requisite.Type ? RequisiteRules.Label(inferred) : candidate.Value;
                        var proposal = validator.Validate(inferred, new(candidate.Field, value, ValueState.Found,
                            Verification.Review, line ?? new(candidate.Page, null, candidate.Quote),
                            line is null ? "Цитата Ollama по изображению. Сверьте её с оригиналом." : "Предложено Ollama, цитата сверена с текстом."));
                        modelFields.Add(proposal);
                        if (previous.Value is not null && options.Mode == RecognitionMode.LocalWithOllama)
                        {
                            if (!string.Equals(previous.Value, value, StringComparison.OrdinalIgnoreCase))
                                warnings.Add($"Ollama предложила другое значение поля «{RequisiteRules.Label(candidate.Field)}». Сверьте источник.");
                            continue;
                        }
                        if (candidate.Field == Requisite.Type && kind != RecognizedKind.Other && inferred != kind)
                        {
                            warnings.Add("Тип документа по Ollama отличается от локального чтения. Сверьте оригинал.");
                            continue;
                        }
                        kind = inferred;
                        fields[candidate.Field] = proposal;
                    }
                    if (fields.TryGetValue(Requisite.Number, out var numberField))
                    {
                        var reviewed = ReviewModelNumbers(kind, numberField, response.Fields, pages, options, evidence);
                        fields[Requisite.Number] = reviewed;
                        var modelNumbers = (reviewed.NumberCandidates ?? []).Where(item => item.Provider == RecognitionProvider.Ollama).ToArray();
                        if (modelNumbers.Length > 0)
                            modelFields.Add(RegistrationNumberEvidence.Resolve(new(Requisite.Number, null, ValueState.NotFound,
                                Verification.Review), modelNumbers));
                    }
                }
                catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                { errors.Add("Ollama. " + error.Message); }
            }
        }
        else if (options.Mode != RecognitionMode.LocalOnly)
            warnings.Add("Облачное распознавание пока недоступно. Выполнена локальная обработка.");

        return new RecognitionResult(id, source, kind, pages, fields.Values.ToArray(), warnings, errors, options,
            modelFields.Count > 0 ? modelFields : null);
    }

    private RecognizedField ReviewModelNumbers(RecognizedKind kind, RecognizedField field, IReadOnlyList<ProviderField> modelFields,
        IReadOnlyList<RecognizedPage> pages, RecognitionOptions options, Dictionary<int, FieldSource[]> evidence)
    {
        var candidates = (field.NumberCandidates ?? []).ToList();
        foreach (var model in modelFields.Where(item => item.Field == Requisite.Number))
        {
            if (model.Page < 1 || model.Page > pages.Count || string.IsNullOrWhiteSpace(model.Value) ||
                string.IsNullOrWhiteSpace(model.Quote) || RegistrationNumberParser.IsOtherNumber(model.Quote) ||
                !RegistrationNumberEvidence.Key(model.Quote).Contains(RegistrationNumberEvidence.Key(model.Value), StringComparison.Ordinal))
                continue;
            var local = candidates.FirstOrDefault(item => item.Provider != RecognitionProvider.Ollama && item.Source.Page == model.Page &&
                (RegistrationNumberEvidence.Key(item.Raw) == RegistrationNumberEvidence.Key(model.Value) ||
                 item.Normalized is { } normalized && RegistrationNumberEvidence.Key(normalized) == RegistrationNumberEvidence.Key(model.Value)));
            var line = evidence.GetValueOrDefault(model.Page)?.FirstOrDefault(block =>
                RegistrationNumberEvidence.Key(block.Quote).Contains(RegistrationNumberEvidence.Key(model.Quote), StringComparison.Ordinal));
            bool image = model.FromImage && options.UsePageImages;
            if (local is null && line is null && !image) continue;

            var source = local?.Source ?? line ?? new FieldSource(model.Page, null, model.Quote);
            var block = line?.Block is { } index ? pages[model.Page - 1].Blocks[index] : null;
            if (kind == RecognizedKind.Passport && !RequisiteRules.IsPassportNumberQuote(model.Quote,
                    image || !RosaccreditationRegistry.IsExact(field.Value ?? "", model.Value)))
                continue;
            var parsed = RegistrationNumberParser.Parse(model.Value, kind);
            if (RegistrationNumberParser.IsRegistration(kind) && parsed is null &&
                RegistrationNumberParser.Parse(model.Value, RecognizedKind.Other) is { } other && other.Kind != kind)
                continue;
            if (RegistrationNumberParser.IsRegistration(kind) && parsed is null && local is null &&
                !RegistrationNumberParser.HasRegistrationLabel(model.Quote)) continue;
            if (candidates.Count == 0 && field.Value is { } previous && field.Source is { } original)
            {
                var page = pages[original.Page - 1];
                var originalBlock = original.Block is { } position ? page.Blocks[position] : null;
                candidates.Add(new(previous, previous, page.Provider, original, originalBlock?.Region,
                    originalBlock?.Confidence, "Исходное локальное чтение"));
            }
            candidates.Add(new(model.Value, parsed?.Normalized ?? local?.Normalized ??
                (!RegistrationNumberParser.IsRegistration(kind) ? model.Value : null), RecognitionProvider.Ollama,
                source, model.Region ?? local?.Region ?? block?.Region, null,
                (image ? "Цитата Ollama по изображению. Сверьте оригинал." : "Предложение Ollama сверено с локальным чтением.") +
                (string.IsNullOrWhiteSpace(model.Evidence) ? "" : " Основание модели: " + model.Evidence)));
        }
        if (candidates.All(item => item.Provider != RecognitionProvider.Ollama)) return field;
        var resolved = RegistrationNumberEvidence.Resolve(field, candidates.Distinct().ToArray());
        return resolved.Value is not null && candidates.All(item => item.Provider == RecognitionProvider.Ollama)
            ? validator.Validate(kind, resolved) with { Verification = Verification.Review } : resolved;
    }

    private sealed class PageImageSession(IPageImages images, string path) : IDisposable
    {
        private IPageImageDocument? _document;

        public async Task<IPageImageDocument> GetAsync(CancellationToken token) =>
            _document ??= await images.OpenAsync(path, token).ConfigureAwait(false);

        public void Dispose() => _document?.Dispose();
    }
}
