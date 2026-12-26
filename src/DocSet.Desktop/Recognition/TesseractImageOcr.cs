using System.IO;
using System.Runtime.InteropServices;
using DocSet.Application.Recognition;
using Tesseract;

namespace DocSet.Desktop.Recognition;

internal sealed class TesseractImageOcr : IImageOcr, INumberRegionOcr
{
    private static readonly SemaphoreSlim Engine = new(1, 1);
    // A native OCR pass holds substantial memory. Each interactive Windows session has one
    // slot across DocSet processes. Windows releases the mutex if a worker crashes.
    private static readonly Mutex SessionEngine = new(false, @"Local\DocSet.Tesseract");

    private const string NumberCharacters = "ABCDEFGHIJKLMNOPQRSTUVWXYZАБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯ" +
        "abcdefghijklmnopqrstuvwxyzабвгдеёжзийклмнопрстуфхцчшщъыьэюя0123456789 №°.-/–—";
    private static string Models => Path.Combine(AppContext.BaseDirectory, "RecognitionAssets", "tessdata");

    public async Task<IReadOnlyList<NumberReading>> ReadAsync(PageImage image, int page, PageRegion region,
        int rotation, bool multiline, CancellationToken cancellationToken)
    {
        await Engine.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => RunWithSessionEngine(
                () => ReadNumber(image, page, region, rotation, multiline, cancellationToken), cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        finally { Engine.Release(); }
    }

    private static IReadOnlyList<NumberReading> ReadNumber(PageImage image, int page, PageRegion region, int rotation,
        bool multiline, CancellationToken token)
    {
        if (image.Grayscale is not { } gray || gray.Length != checked(image.Width * image.Height))
            throw new InvalidDataException("Для OCR области нужна растровая страница в оттенках серого.");
        using var engine = new TesseractEngine(Models, "rus+eng", EngineMode.LstmOnly);
        var segment = multiline ? PageSegMode.SingleBlock : PageSegMode.SingleLine;
        var output = new List<NumberReading>();
        Add(gray, "Повторный OCR области, оттенки серого");
        var contrasted = gray.Select(pixel => (byte)Math.Clamp((pixel - 35) * 255 / 185, 0, 255)).ToArray();
        Add(contrasted, "Повторный OCR области, усиленный контраст");
        if (!output.Any(reading => RegistrationNumberParser.Find(reading.Text).Any(number => number.Normalized is not null)))
        {
            using var alternative = new TesseractEngine(Models, "eng+rus", EngineMode.LstmOnly);
            alternative.SetVariable("tessedit_char_whitelist", NumberCharacters);
            Add(contrasted, "Повторный OCR области, английская модель первой и алфавит номера", alternative);
        }
        return output;

        void Add(byte[] pixels, string method, TesseractEngine? selected = null)
        {
            token.ThrowIfCancellationRequested();
            var blocks = ReadRotation(selected ?? engine, pixels, image.Width, image.Height, rotation, token, segment, 576);
            // Сохраняем карту и текст каждого прохода, включая пустое чтение.
            output.Add(new(string.Join('\n', blocks.Select(block => block.Text)), page, region,
                blocks.Count == 1 ? blocks[0].Confidence : null, method));
        }
    }

    public async ValueTask<RecognizedPage> ReadAsync(PageImage image, int page, CancellationToken cancellationToken)
    {
        await Engine.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => RunWithSessionEngine(() => Read(image, page, cancellationToken), cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        finally { Engine.Release(); }
    }

    private static T RunWithSessionEngine<T>(Func<T> read, CancellationToken token)
    {
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (SessionEngine.WaitOne(50)) break;
            }
        }
        catch (AbandonedMutexException)
        {
            // The previous process ended during native OCR. This thread now owns the slot.
        }
        try
        {
            token.ThrowIfCancellationRequested();
            return read();
        }
        finally { SessionEngine.ReleaseMutex(); }
    }

    private static RecognizedPage Read(PageImage image, int page, CancellationToken token)
    {
        if (image.Grayscale is not { } gray || gray.Length != checked(image.Width * image.Height))
            throw new InvalidDataException("Для OCR нужна растровая страница в оттенках серого.");
        using var engine = new TesseractEngine(Models, "rus+eng", EngineMode.LstmOnly);
        var best = ReadRotation(engine, gray, image.Width, image.Height, 0, token);
        int rotation = 0;
        if (Score(best) < 87 && EnoughInk(gray))
        {
            foreach (int angle in new[] { 180, 90, 270 })
            {
                token.ThrowIfCancellationRequested();
                var alternative = ReadRotation(engine, gray, image.Width, image.Height, angle, token);
                if (Score(alternative) > Score(best) + 4)
                {
                    rotation = angle;
                    best = alternative;
                }
                if (Score(best) >= 87) break;
            }
        }
        string? warning = best.Count == 0 ? "OCR не распознал текст." :
            rotation != 0 ? $"OCR проверил страницу с поворотом {rotation}°." : null;
        return new(page, RecognitionProvider.LocalOcr, best, warning, Unreadable: best.Count == 0, Rotation: rotation);
    }

    private static List<TextBlock> ReadRotation(TesseractEngine engine, byte[] gray, int width, int height, int angle,
        CancellationToken token, PageSegMode segment = PageSegMode.Auto, int dpi = 288)
    {
        byte[] raster = gray;
        if (angle == 180)
        {
            raster = (byte[])gray.Clone();
            Array.Reverse(raster);
        }
        if (angle is 90 or 270)
        {
            raster = new byte[gray.Length];
            for (int y = 0; y < height; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = 0; x < width; x++)
                {
                    int target = angle == 90 ? x * height + (height - 1 - y) : (width - 1 - x) * height + y;
                    raster[target] = gray[y * width + x];
                }
            }
            (width, height) = (height, width);
        }
        using var pix = Pix.Create(width, height, 8);
        pix.XRes = pix.YRes = dpi;
        var pixels = pix.GetData();
        int stride = pixels.WordsPerLine * sizeof(uint);
        for (int row = 0; row < height; row++)
            Marshal.Copy(raster, row * width, IntPtr.Add(pixels.Data, row * stride), width);
        pixels.EndianByteSwap();
        using var recognized = engine.Process(pix, segment);
        using var iterator = recognized.GetIterator();
        var blocks = new List<TextBlock>();
        string origin = $"Tesseract {engine.Version}, строка текста";
        iterator.Begin();
        do
        {
            token.ThrowIfCancellationRequested();
            string? text = iterator.GetText(PageIteratorLevel.TextLine)?.Trim();
            if (string.IsNullOrWhiteSpace(text)) continue;
            var region = iterator.TryGetBoundingBox(PageIteratorLevel.TextLine, out var box)
                ? OriginalRegion(new((double)box.X1 / width, (double)box.Y1 / height,
                    (double)box.Width / width, (double)box.Height / height), angle)
                : null;
            double score = iterator.GetConfidence(PageIteratorLevel.TextLine);
            var confidence = score is >= 0 and <= 100 ? new OcrConfidence(score, origin) : null;
            blocks.Add(new(text, region, confidence));
        } while (iterator.Next(PageIteratorLevel.TextLine));
        return blocks;
    }

    private static PageRegion OriginalRegion(PageRegion box, int angle) => angle switch
    {
        90 => new(box.Y, 1 - box.X - box.Width, box.Height, box.Width),
        180 => new(1 - box.X - box.Width, 1 - box.Y - box.Height, box.Width, box.Height),
        270 => new(1 - box.Y - box.Height, box.X, box.Height, box.Width),
        _ => box
    };

    private static double Score(IReadOnlyList<TextBlock> blocks)
    {
        int letters = 0;
        double weighted = 0;
        foreach (var block in blocks)
        {
            int count = block.Text.Count(char.IsLetter);
            letters += count;
            weighted += count * (block.Confidence?.Percent ?? 0);
        }
        return weighted / Math.Max(letters, 18);
    }

    private static bool EnoughInk(byte[] raster)
    {
        int samples = 0;
        for (int index = 0; index < raster.Length; index += 97)
            if (raster[index] < 165 && ++samples == 6) return true;
        return false;
    }
}
