using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using DocSet.Application.Generation;

namespace DocSet.Documents.Pdf;

public enum PdfComponentSource
{
    Missing,
    ExplicitPath,
    Bundled,
    SystemInstalled,
}

public sealed record PdfComponentResolution(PdfComponentSource Source, string Path)
{
    public string Label => Source switch
    {
        PdfComponentSource.ExplicitPath => "явный путь",
        PdfComponentSource.Bundled => "встроенный",
        PdfComponentSource.SystemInstalled => "системный",
        _ => "не найден",
    };
}

public sealed record PdfRuntimeResolution(
    PdfComponentResolution LibreOffice,
    PdfComponentResolution Python,
    string WorkerPath);

/// <summary>Локальные процессы с отдельным профилем LibreOffice. Установка и пользовательский профиль не изменяются.</summary>
public sealed class LocalPdfBatchEngine : IPdfBatchEngine
{
    public const string BundledLibreOfficeRelativePath = @"Runtime\libreoffice\program\soffice.com";
    public const string BundledPythonRelativePath = @"Runtime\python\python.exe";
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);
    private readonly string _libreOffice;
    private readonly string _python;
    private readonly string _worker;

    public LocalPdfBatchEngine(string libreOffice, string python, string worker)
        : this(new PdfRuntimeResolution(
            new(string.IsNullOrWhiteSpace(libreOffice) ? PdfComponentSource.Missing : PdfComponentSource.ExplicitPath, libreOffice),
            new(string.IsNullOrWhiteSpace(python) ? PdfComponentSource.Missing : PdfComponentSource.ExplicitPath, python),
            worker))
    { }

    public LocalPdfBatchEngine(PdfRuntimeResolution resolution)
    {
        Resolution = resolution;
        _libreOffice = resolution.LibreOffice.Path;
        _python = resolution.Python.Path;
        _worker = resolution.WorkerPath;
    }

    public PdfRuntimeResolution Resolution { get; }

    public static LocalPdfBatchEngine FromEnvironment() => new(ResolveFromEnvironment(probeSystemPython: true));

    public static IPdfBatchEngine CreateDeferredFromEnvironment() => new DeferredPdfBatchEngine();

    public static PdfRuntimeResolution ResolveFromEnvironment(bool probeSystemPython = true, CancellationToken cancellationToken = default) => Resolve(
        explicitLibreOffice: Environment.GetEnvironmentVariable("DOCSET_LIBREOFFICE"),
        explicitPython: Environment.GetEnvironmentVariable("DOCSET_PDF_PYTHON"),
        allowSystemFallback: !string.Equals(
            Environment.GetEnvironmentVariable("DOCSET_DISABLE_SYSTEM_PDF_DISCOVERY"),
            "1",
            StringComparison.Ordinal),
        probeSystemPython: probeSystemPython,
        cancellationToken: cancellationToken);

    public static PdfRuntimeResolution ResolvePythonOnlyFromEnvironment(bool probeSystemPython = true, CancellationToken cancellationToken = default) => ResolvePythonOnly(
        explicitPython: Environment.GetEnvironmentVariable("DOCSET_PDF_PYTHON"),
        allowSystemFallback: !string.Equals(
            Environment.GetEnvironmentVariable("DOCSET_DISABLE_SYSTEM_PDF_DISCOVERY"),
            "1",
            StringComparison.Ordinal),
        probeSystemPython: probeSystemPython,
        cancellationToken: cancellationToken);

    public static PdfRuntimeResolution ResolvePythonOnly(
        string? baseDirectory = null,
        string? explicitPython = null,
        bool allowSystemFallback = true,
        string? pathVariable = null,
        IReadOnlyList<string>? systemPythonCandidates = null,
        Func<string, string, bool>? pythonProbe = null,
        bool probeSystemPython = true,
        CancellationToken cancellationToken = default)
    {
        string appRoot = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        string worker = Path.Combine(appRoot, "Pdf", "pdf_batch.py");
        string? pathEnv = pathVariable ?? Environment.GetEnvironmentVariable("PATH");

        var python = ResolvePython(appRoot, worker, explicitPython, allowSystemFallback, pathEnv, systemPythonCandidates, pythonProbe, probeSystemPython, cancellationToken);
        return new(new PdfComponentResolution(PdfComponentSource.Missing, ""), python, worker);
    }

    public static PdfRuntimeResolution Resolve(
        string? baseDirectory = null,
        string? explicitLibreOffice = null,
        string? explicitPython = null,
        bool allowSystemFallback = true,
        string? pathVariable = null,
        IReadOnlyList<string>? systemLibreOfficeCandidates = null,
        IReadOnlyList<string>? systemPythonCandidates = null,
        Func<string, string, bool>? pythonProbe = null,
        bool probeSystemPython = true,
        CancellationToken cancellationToken = default)
    {
        string appRoot = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        string worker = Path.Combine(appRoot, "Pdf", "pdf_batch.py");
        string? pathEnv = pathVariable ?? Environment.GetEnvironmentVariable("PATH");

        var libreOffice = ResolveLibreOffice(appRoot, explicitLibreOffice, allowSystemFallback, pathEnv, systemLibreOfficeCandidates);
        var python = ResolvePython(appRoot, worker, explicitPython, allowSystemFallback, pathEnv, systemPythonCandidates, pythonProbe, probeSystemPython, cancellationToken);
        return new(libreOffice, python, worker);
    }

    private static PdfComponentResolution ResolveLibreOffice(
        string appRoot,
        string? explicitPath,
        bool allowSystemFallback,
        string? pathEnv,
        IReadOnlyList<string>? systemCandidates)
    {
        string cleanedExplicit = CleanExplicitPath(explicitPath);
        if (cleanedExplicit.Length > 0)
            return new(PdfComponentSource.ExplicitPath, cleanedExplicit);

        string bundled = Path.Combine(appRoot, BundledLibreOfficeRelativePath);
        if (File.Exists(bundled))
            return new(PdfComponentSource.Bundled, bundled);

        if (!allowSystemFallback)
            return new(PdfComponentSource.Missing, "");

        IEnumerable<string> candidates = systemCandidates ?? DefaultSystemLibreOfficeCandidates(pathEnv);
        foreach (string candidate in DeduplicatePaths(candidates))
        {
            if (File.Exists(candidate))
                return new(PdfComponentSource.SystemInstalled, candidate);
        }
        return new(PdfComponentSource.Missing, "");
    }

    private static PdfComponentResolution ResolvePython(
        string appRoot,
        string worker,
        string? explicitPath,
        bool allowSystemFallback,
        string? pathEnv,
        IReadOnlyList<string>? systemCandidates,
        Func<string, string, bool>? pythonProbe,
        bool probeSystemPython,
        CancellationToken cancellationToken)
    {
        string cleanedExplicit = CleanExplicitPath(explicitPath);
        if (cleanedExplicit.Length > 0)
            return new(PdfComponentSource.ExplicitPath, cleanedExplicit);

        string bundled = Path.Combine(appRoot, BundledPythonRelativePath);
        if (File.Exists(bundled))
            return new(PdfComponentSource.Bundled, bundled);

        if (!allowSystemFallback)
            return new(PdfComponentSource.Missing, "");

        var existing = DeduplicatePaths(systemCandidates ?? DefaultSystemPythonCandidates(pathEnv))
            .Where(File.Exists)
            .ToArray();
        if (existing.Length == 0)
            return new(PdfComponentSource.Missing, "");
        if (existing.Length == 1 || !probeSystemPython)
            return new(PdfComponentSource.SystemInstalled, existing[0]);

        var probe = pythonProbe ?? ((py, w) => ProbePythonCandidate(py, w, cancellationToken));
        foreach (string candidate in existing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (probe(candidate, worker))
                return new(PdfComponentSource.SystemInstalled, candidate);
        }
        return new(PdfComponentSource.SystemInstalled, existing[0]);
    }

    private static string CleanExplicitPath(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "" : value.Trim().Trim('"').Trim();

    private static IEnumerable<string> DefaultSystemLibreOfficeCandidates(string? pathEnv)
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
            yield return Path.Combine(programFiles, "LibreOffice", "program", "soffice.com");
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(programFilesX86))
            yield return Path.Combine(programFilesX86, "LibreOffice", "program", "soffice.com");
        foreach (string found in FindOnPath(pathEnv, "soffice.com"))
            yield return found;
    }

    private static IEnumerable<string> DefaultSystemPythonCandidates(string? pathEnv)
    {
        foreach (string found in FindOnPath(pathEnv, "python.exe"))
        {
            if (!IsWindowsAppsAlias(found))
                yield return found;
        }
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (string found in EnumeratePythonDirectories(Path.Combine(localAppData, "Programs", "Python")))
            yield return found;
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (string found in EnumeratePythonDirectories(programFiles))
            yield return found;
    }

    internal static IEnumerable<string> EnumeratePythonDirectories(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            yield break;
        IEnumerable<string> directories;
        try
        {
            directories = Directory.EnumerateDirectories(root, "Python3*")
                .OrderByDescending(ParsePythonDirectoryVersion)
                .ThenByDescending(d => d, StringComparer.OrdinalIgnoreCase);
        }
        catch (IOException) { yield break; }
        catch (UnauthorizedAccessException) { yield break; }
        foreach (string dir in directories)
            yield return Path.Combine(dir, "python.exe");
    }

    private static int ParsePythonDirectoryVersion(string directoryPath)
    {
        string name = Path.GetFileName(directoryPath);
        if (name.StartsWith("Python3", StringComparison.OrdinalIgnoreCase))
        {
            string digits = new(name[7..].TakeWhile(char.IsAsciiDigit).ToArray());
            if (int.TryParse(digits, out int minor))
                return minor;
        }
        return -1;
    }

    private static IEnumerable<string> FindOnPath(string? pathEnv, string fileName)
    {
        if (string.IsNullOrWhiteSpace(pathEnv))
            yield break;
        foreach (string raw in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string trimmed = raw.Trim('"');
            if (trimmed.Length == 0) continue;
            string candidate;
            try { candidate = Path.Combine(trimmed, fileName); }
            catch (ArgumentException) { continue; }
            if (Path.IsPathFullyQualified(candidate))
                yield return candidate;
        }
    }

    internal static bool IsWindowsAppsAlias(string path) =>
        path.Replace('/', '\\').Contains(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> DeduplicatePaths(IEnumerable<string> candidates)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in candidates)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string full;
            try { full = Path.GetFullPath(raw.Trim()); }
            catch (Exception) { continue; }
            if (seen.Add(full))
                yield return full;
        }
    }

    private static bool ProbePythonCandidate(string pythonExecutable, string workerPath, CancellationToken cancellationToken)
    {
        if (!File.Exists(workerPath)) return false;
        try
        {
            Run(pythonExecutable, ["-I", "-B", "-X", "utf8", workerPath, "probe"], cancellationToken, ProbeTimeout);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public string CheckAvailability(CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(_libreOffice) || !File.Exists(_libreOffice))
        {
            throw new IOException(Resolution.LibreOffice.Source == PdfComponentSource.ExplicitPath
                ? $"LibreOffice не найден по пути из DOCSET_LIBREOFFICE: {_libreOffice}"
                : "LibreOffice недоступен (не найден во встроенных компонентах DocSet и в системе). Переустановите DocSet или укажите путь к soffice.com в DOCSET_LIBREOFFICE.");
        }
        ValidatePythonAndWorkerPaths();
        var version = Run(_libreOffice, ["--version"], cancellationToken).Output.Trim();
        if (!version.StartsWith("LibreOffice ", StringComparison.Ordinal)) throw new IOException("Не удалось определить версию LibreOffice");
        var packages = Call(["probe"], cancellationToken, ProbeTimeout);
        return $"{version} [{Resolution.LibreOffice.Label}], {packages.Version} [{Resolution.Python.Label}]";
    }

    /// <summary>Проверяет доступность Python + worker (pypdf 6.21.4, Pillow 13.0.0) через probe без требования LibreOffice.</summary>
    public string CheckPythonAvailability(CancellationToken cancellationToken)
    {
        ValidatePythonAndWorkerPaths();
        var packages = Call(["probe"], cancellationToken, ProbeTimeout);
        if (string.IsNullOrWhiteSpace(packages.Version))
            throw new IOException("Модуль PDF не вернул версию Python-окружения");
        return $"{packages.Version} [{Resolution.Python.Label}]";
    }

    /// <summary>Асинхронно проверяет доступность Python + worker через probe без требования LibreOffice.</summary>
    public async Task<string> CheckPythonAvailabilityAsync(CancellationToken cancellationToken)
    {
        ValidatePythonAndWorkerPaths();
        var output = await RunAsync(_python, ["-I", "-B", "-X", "utf8", _worker, "probe"], cancellationToken, ProbeTimeout)
            .ConfigureAwait(false);
        WorkerResult packages;
        try { packages = JsonSerializer.Deserialize<WorkerResult>(output.Output) ?? throw new IOException("Модуль PDF вернул пустой ответ"); }
        catch (JsonException e) { throw new IOException("Модуль PDF вернул нечитаемый ответ", e); }
        if (string.IsNullOrWhiteSpace(packages.Version))
            throw new IOException("Модуль PDF не вернул версию Python-окружения");
        return $"{packages.Version} [{Resolution.Python.Label}]";
    }

    internal async Task<MaterialImageWorkerResult> ConvertMaterialImageAsync(
        string input,
        string output,
        string expectedFormat,
        long maxPixels,
        long maxOutputBytes,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ValidatePythonAndWorkerPaths();
        string[] args =
        [
            "-I", "-B", "-X", "utf8", _worker,
            "material_image",
            input,
            output,
            expectedFormat,
            maxPixels.ToString(CultureInfo.InvariantCulture),
            maxOutputBytes.ToString(CultureInfo.InvariantCulture),
        ];

        ProcessOutput processOutput;
        try
        {
            processOutput = await RunAsync(_python, args, cancellationToken, timeout, rawExitErrors: true)
                .ConfigureAwait(false);
        }
        catch (WorkerProcessExitException exitEx)
        {
            throw ParseMaterialWorkerError(exitEx.Stderr, exitEx.ExitCode);
        }

        try
        {
            var result = JsonSerializer.Deserialize<MaterialImageWorkerResult>(processOutput.Output)
                ?? throw new MaterialImageWorkerException("CONVERTER_FAILED", "Модуль подготовки PDF вернул пустой ответ.");
            if (result.Pages != 1 || result.PixelWidth < 1 || result.PixelHeight < 1 ||
                !double.IsFinite(result.WidthPt) || !double.IsFinite(result.HeightPt))
            {
                throw new MaterialImageWorkerException("CONVERTER_FAILED", "Модуль подготовки PDF вернул некорректные параметры страницы.");
            }
            return result;
        }
        catch (JsonException e)
        {
            throw new MaterialImageWorkerException("CONVERTER_FAILED", "Модуль подготовки PDF вернул нечитаемый ответ.", e);
        }
    }

    private void ValidatePythonAndWorkerPaths()
    {
        if (!Path.IsPathFullyQualified(_python) || !File.Exists(_python))
        {
            throw new IOException(Resolution.Python.Source == PdfComponentSource.ExplicitPath
                ? $"Python не найден по пути из DOCSET_PDF_PYTHON: {_python}"
                : "Python с pypdf 6.21.4 и Pillow 13.0.0 недоступен (не найден во встроенных компонентах DocSet и в системе). Переустановите DocSet или укажите путь в DOCSET_PDF_PYTHON.");
        }
        if (!Path.IsPathFullyQualified(_worker) || !File.Exists(_worker))
            throw new IOException("Отсутствует модуль сборки PDF");
    }

    private static MaterialImageWorkerException ParseMaterialWorkerError(string stderr, int exitCode)
    {
        const string prefix = "MATERIAL_ERROR:";
        foreach (string rawLine in stderr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rawLine.StartsWith(prefix, StringComparison.Ordinal))
            {
                string payload = rawLine[prefix.Length..];
                int sep = payload.IndexOf(':');
                if (sep > 0)
                {
                    string code = payload[..sep].Trim();
                    string message = payload[(sep + 1)..].Trim();
                    if (code.Length > 0 && message.Length > 0)
                        return new MaterialImageWorkerException(code, message);
                }
            }
        }
        return new MaterialImageWorkerException("CONVERTER_FAILED", $"Ошибка конвертации изображения в PDF (код {exitCode}).");
    }

    public int Inspect(string path, CancellationToken cancellationToken) => Pages(Call(["inspect", path], cancellationToken));

    public void ValidateImage(string path, CancellationToken cancellationToken) => Call(["check_image", path], cancellationToken);

    public int ConvertOffice(string input, string output, CancellationToken cancellationToken)
    {
        string filter = Path.GetExtension(input).ToLowerInvariant() switch
        {
            ".docx" => "writer_pdf_Export",
            ".xlsx" => "calc_pdf_Export",
            _ => throw new ArgumentException("PDF-конвертация поддерживает DOCX и XLSX, сформированные DocSet", nameof(input)),
        };
        EnsureLocalDocument(input);
        // Длинные пути и имена пакетов могут превышать предел офисного фильтра Windows.
        var temporary = Directory.CreateTempSubdirectory("docset-pdf-");
        try
        {
            string localInput = Path.Combine(temporary.FullName, "input" + Path.GetExtension(input));
            File.Copy(input, localInput, overwrite: false);
            string profile = Path.Combine(temporary.FullName, "profile");
            InitializeProfile(profile);
            var operation = Run(_libreOffice, ["-env:UserInstallation=" + new Uri(profile).AbsoluteUri,
                "--headless", "--nologo", "--nodefault", "--nofirststartwizard", "--norestore", "--convert-to", "pdf:" + filter,
                "--outdir", temporary.FullName, localInput], cancellationToken);
            string exported = Path.Combine(temporary.FullName, "input.pdf");
            if (!File.Exists(exported)) throw new IOException("LibreOffice не сформировал PDF для «" + Path.GetFileName(input) + "». " + ShortError(operation.Error));
            int pages = Inspect(exported, cancellationToken);
            File.Move(exported, output, overwrite: false);
            return pages;
        }
        finally { temporary.Delete(recursive: true); }
    }

    public int ConvertImage(string input, string output, CancellationToken cancellationToken) =>
        Pages(Call(["image", input, output], cancellationToken));

    public int Merge(IReadOnlyList<PdfSource> sources, IReadOnlyList<PdfBookmark> bookmarks, string output, string workingFolder,
        CancellationToken cancellationToken)
    {
        string request = Path.Combine(workingFolder, $"merge-{Guid.NewGuid():N}.json");
        File.WriteAllText(request, JsonSerializer.Serialize(new { Sources = sources, Bookmarks = bookmarks }));
        int pages = Pages(Call(["merge", request, output], cancellationToken));
        if (pages != sources.Sum(s => s.Pages)) throw new IOException("Число страниц объединённого PDF не совпадает с суммой входов");
        return pages;
    }

    private WorkerResult Call(string[] arguments, CancellationToken cancellationToken, TimeSpan? timeoutOverride = null)
    {
        var result = Run(_python, ["-I", "-B", "-X", "utf8", _worker, .. arguments], cancellationToken, timeoutOverride).Output;
        try { return JsonSerializer.Deserialize<WorkerResult>(result) ?? throw new IOException("Модуль PDF вернул пустой ответ"); }
        catch (JsonException e) { throw new IOException("Модуль PDF вернул нечитаемый ответ", e); }
    }

    private static int Pages(WorkerResult result) => result.Pages > 0 ? result.Pages : throw new IOException("PDF не содержит страниц");

    private static ProcessOutput Run(string executable, IReadOnlyList<string> args, CancellationToken cancellationToken, TimeSpan? timeoutOverride = null) =>
        RunAsync(executable, args, cancellationToken, timeoutOverride, rawExitErrors: false).GetAwaiter().GetResult();

    private static async Task<ProcessOutput> RunAsync(
        string executable,
        IReadOnlyList<string> args,
        CancellationToken cancellationToken,
        TimeSpan? timeoutOverride = null,
        bool rawExitErrors = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception e) { throw new IOException("Компонент PDF не удалось запустить: " + Path.GetFileName(executable), e); }

        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeoutOverride ?? Timeout);
        try
        {
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillProcessTreeSafely(process);
            ObserveStreamsAfterKill(stdout, stderr);
            cancellationToken.ThrowIfCancellationRequested();
            throw new WorkerProcessTimeoutException("Истекло время ожидания компонента PDF: " + Path.GetFileName(executable));
        }

        string outText = await stdout.ConfigureAwait(false);
        string errText = await stderr.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            if (rawExitErrors)
                throw new WorkerProcessExitException(process.ExitCode, errText);
            throw new IOException("Ошибка «" + Path.GetFileName(executable) + "» (" + process.ExitCode + ") " + ShortError(errText));
        }
        return new(outText, errText);
    }

    private static void KillProcessTreeSafely(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
        catch (NotSupportedException) { }

        try
        {
            process.WaitForExit(2_000);
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    private static void ObserveStreamsAfterKill(Task<string> stdout, Task<string> stderr)
    {
        try
        {
            Task.WhenAll(stdout, stderr).Wait(500);
        }
        catch
        {
            // Процесс принудительно завершён; игнорируем ошибки чтения прерванных потоков.
        }
    }

    private static string ShortError(string error)
    {
        string text = error.Trim();
        return text[..Math.Min(800, text.Length)];
    }

    private static void EnsureLocalDocument(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        XName relationship = XName.Get("Relationship", "http://schemas.openxmlformats.org/package/2006/relationships");
        foreach (var entry in archive.Entries)
        {
            if (entry.Name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) && entry.Name.StartsWith("vbaProject", StringComparison.OrdinalIgnoreCase))
                throw new IOException("PDF-конвертация документа с VBA недоступна");
            if (!entry.Name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)) continue;
            using var xml = entry.Open();
            var links = XDocument.Load(xml).Descendants(relationship);
            if (links.Any(link => (string?)link.Attribute("TargetMode") == "External" &&
                !((string?)link.Attribute("Type") ?? "").EndsWith("/hyperlink", StringComparison.Ordinal)))
                throw new IOException("Документ с внешними источниками данных нельзя конвертировать автономно");
        }
    }

    private static void InitializeProfile(string profile)
    {
        string settings = Path.Combine(Directory.CreateDirectory(Path.Combine(profile, "user")).FullName, "registrymodifications.xcu");
        if (File.Exists(settings)) return;
        File.WriteAllText(settings, """
            <?xml version="1.0" encoding="UTF-8"?>
            <oor:items xmlns:oor="http://openoffice.org/2001/registry">
              <item oor:path="/org.openoffice.Office.Common/Security/Scripting">
                <prop oor:name="MacroSecurityLevel" oor:op="fuse"><value>3</value></prop>
              </item>
            </oor:items>
            """);
    }

    private sealed record WorkerResult(int Pages, string? Version);
    private sealed record ProcessOutput(string Output, string Error);

    internal sealed record MaterialImageWorkerResult(
        int Pages,
        double WidthPt,
        double HeightPt,
        int PixelWidth,
        int PixelHeight,
        long OutputBytes,
        string? ConverterVersion);

    internal sealed class WorkerProcessTimeoutException(string message) : IOException(message);

    internal sealed class WorkerProcessExitException(int exitCode, string stderr)
        : IOException($"Worker exited with code {exitCode}")
    {
        public int ExitCode { get; } = exitCode;
        public string Stderr { get; } = stderr;
    }

    internal sealed class MaterialImageWorkerException(string code, string message, Exception? inner = null)
        : IOException(message, inner)
    {
        public string Code { get; } = code;
    }

    private sealed class DeferredPdfBatchEngine : IPdfBatchEngine
    {
        private readonly object _gate = new();
        private LocalPdfBatchEngine? _engine;

        private LocalPdfBatchEngine ResolveEngine(CancellationToken cancellationToken)
        {
            if (_engine is { } cached) return cached;
            var resolved = new LocalPdfBatchEngine(ResolveFromEnvironment(probeSystemPython: true, cancellationToken: cancellationToken));
            lock (_gate)
            {
                _engine ??= resolved;
                return _engine;
            }
        }

        public string CheckAvailability(CancellationToken cancellationToken) =>
            ResolveEngine(cancellationToken).CheckAvailability(cancellationToken);

        public int Inspect(string path, CancellationToken cancellationToken) =>
            ResolveEngine(cancellationToken).Inspect(path, cancellationToken);

        public void ValidateImage(string path, CancellationToken cancellationToken) =>
            ResolveEngine(cancellationToken).ValidateImage(path, cancellationToken);

        public int ConvertOffice(string input, string output, CancellationToken cancellationToken) =>
            ResolveEngine(cancellationToken).ConvertOffice(input, output, cancellationToken);

        public int ConvertImage(string input, string output, CancellationToken cancellationToken) =>
            ResolveEngine(cancellationToken).ConvertImage(input, output, cancellationToken);

        public int Merge(IReadOnlyList<PdfSource> sources, IReadOnlyList<PdfBookmark> bookmarks, string output, string workingFolder,
            CancellationToken cancellationToken) =>
            ResolveEngine(cancellationToken).Merge(sources, bookmarks, output, workingFolder, cancellationToken);
    }
}
