using DocSet.Documents.Pdf;

namespace DocSet.Documents.Tests;

public sealed class PdfRuntimeResolutionTests
{
    [Fact]
    public void Explicit_paths_take_precedence_over_bundled_and_system_components()
    {
        using var dir = new TempDir();
        string bundledLo = dir.Touch(LocalPdfBatchEngine.BundledLibreOfficeRelativePath);
        string bundledPy = dir.Touch(LocalPdfBatchEngine.BundledPythonRelativePath);
        string systemLo = dir.Touch(@"system\lo\soffice.com");
        string systemPy = dir.Touch(@"system\py\python.exe");
        string explicitLo = dir.Touch(@"custom\soffice.com");
        string explicitPy = dir.Touch(@"custom\python.exe");

        var resolved = LocalPdfBatchEngine.Resolve(
            baseDirectory: dir.Root,
            explicitLibreOffice: explicitLo,
            explicitPython: explicitPy,
            allowSystemFallback: true,
            pathVariable: "",
            systemLibreOfficeCandidates: [systemLo],
            systemPythonCandidates: [systemPy]);

        Assert.Equal(PdfComponentSource.ExplicitPath, resolved.LibreOffice.Source);
        Assert.Equal(explicitLo, resolved.LibreOffice.Path);
        Assert.Equal(PdfComponentSource.ExplicitPath, resolved.Python.Source);
        Assert.Equal(explicitPy, resolved.Python.Path);
        Assert.NotEqual(bundledLo, resolved.LibreOffice.Path);
        Assert.NotEqual(bundledPy, resolved.Python.Path);
    }

    [Fact]
    public void Bundled_components_take_precedence_over_system_components_when_explicit_paths_are_unset()
    {
        using var dir = new TempDir();
        string bundledLo = dir.Touch(LocalPdfBatchEngine.BundledLibreOfficeRelativePath);
        string bundledPy = dir.Touch(LocalPdfBatchEngine.BundledPythonRelativePath);
        string systemLo = dir.Touch(@"system\lo\soffice.com");
        string systemPy = dir.Touch(@"system\py\python.exe");

        var resolved = LocalPdfBatchEngine.Resolve(
            baseDirectory: dir.Root,
            explicitLibreOffice: null,
            explicitPython: "   ",
            allowSystemFallback: true,
            pathVariable: "",
            systemLibreOfficeCandidates: [systemLo],
            systemPythonCandidates: [systemPy]);

        Assert.Equal(PdfComponentSource.Bundled, resolved.LibreOffice.Source);
        Assert.Equal(bundledLo, resolved.LibreOffice.Path);
        Assert.Equal(PdfComponentSource.Bundled, resolved.Python.Source);
        Assert.Equal(bundledPy, resolved.Python.Path);
    }

    [Fact]
    public void System_fallback_selects_compatible_python_candidate_when_bundled_is_absent()
    {
        using var dir = new TempDir();
        string systemLo = dir.Touch(@"system\lo\soffice.com");
        string wrongPy = dir.Touch(@"system\py311\python.exe");
        string compatiblePy = dir.Touch(@"system\py313\python.exe");

        var resolved = LocalPdfBatchEngine.Resolve(
            baseDirectory: dir.Root,
            explicitLibreOffice: null,
            explicitPython: null,
            allowSystemFallback: true,
            pathVariable: "",
            systemLibreOfficeCandidates: [systemLo],
            systemPythonCandidates: [wrongPy, compatiblePy],
            pythonProbe: (py, _) => string.Equals(py, compatiblePy, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(PdfComponentSource.SystemInstalled, resolved.LibreOffice.Source);
        Assert.Equal(systemLo, resolved.LibreOffice.Path);
        Assert.Equal(PdfComponentSource.SystemInstalled, resolved.Python.Source);
        Assert.Equal(compatiblePy, resolved.Python.Path);
    }

    [Fact]
    public void Disabling_system_fallback_reports_missing_when_bundled_and_explicit_are_absent()
    {
        using var dir = new TempDir();
        string systemLo = dir.Touch(@"system\lo\soffice.com");
        string systemPy = dir.Touch(@"system\py\python.exe");

        var resolved = LocalPdfBatchEngine.Resolve(
            baseDirectory: dir.Root,
            explicitLibreOffice: null,
            explicitPython: null,
            allowSystemFallback: false,
            pathVariable: "",
            systemLibreOfficeCandidates: [systemLo],
            systemPythonCandidates: [systemPy]);

        Assert.Equal(PdfComponentSource.Missing, resolved.LibreOffice.Source);
        Assert.Equal(PdfComponentSource.Missing, resolved.Python.Source);
        var engine = new LocalPdfBatchEngine(resolved);
        var error = Assert.Throws<IOException>(() => engine.CheckAvailability(CancellationToken.None));
        Assert.Contains("LibreOffice недоступен", error.Message);
    }

    [Fact]
    public void Broken_explicit_path_does_not_silently_fall_back_to_bundled()
    {
        using var dir = new TempDir();
        dir.Touch(LocalPdfBatchEngine.BundledLibreOfficeRelativePath);
        dir.Touch(LocalPdfBatchEngine.BundledPythonRelativePath);
        string missingExplicit = Path.Combine(dir.Root, "missing", "soffice.com");

        var resolved = LocalPdfBatchEngine.Resolve(
            baseDirectory: dir.Root,
            explicitLibreOffice: missingExplicit,
            explicitPython: null,
            allowSystemFallback: true,
            pathVariable: "");

        Assert.Equal(PdfComponentSource.ExplicitPath, resolved.LibreOffice.Source);
        Assert.Equal(missingExplicit, resolved.LibreOffice.Path);
        var engine = new LocalPdfBatchEngine(resolved);
        var error = Assert.Throws<IOException>(() => engine.CheckAvailability(CancellationToken.None));
        Assert.Contains("DOCSET_LIBREOFFICE", error.Message);
    }

    [Fact]
    public void Quoted_explicit_paths_are_trimmed_and_broken_explicit_python_reports_env_var()
    {
        using var dir = new TempDir();
        string lo = dir.Touch(@"custom\soffice.com");
        string missingPy = Path.Combine(dir.Root, "missing", "python.exe");

        var resolved = LocalPdfBatchEngine.Resolve(
            baseDirectory: dir.Root,
            explicitLibreOffice: $"  \"{lo}\"  ",
            explicitPython: $"\"{missingPy}\"",
            allowSystemFallback: true,
            pathVariable: "");

        Assert.Equal(lo, resolved.LibreOffice.Path);
        Assert.Equal(missingPy, resolved.Python.Path);
        var engine = new LocalPdfBatchEngine(resolved);
        var error = Assert.Throws<IOException>(() => engine.CheckAvailability(CancellationToken.None));
        Assert.Contains("DOCSET_PDF_PYTHON", error.Message);
    }

    [Fact]
    public void Relative_explicit_path_is_rejected_by_CheckAvailability()
    {
        using var dir = new TempDir();
        var resolved = LocalPdfBatchEngine.Resolve(
            baseDirectory: dir.Root,
            explicitLibreOffice: @"relative\soffice.com",
            explicitPython: null,
            allowSystemFallback: false,
            pathVariable: "");

        Assert.Equal(PdfComponentSource.ExplicitPath, resolved.LibreOffice.Source);
        var engine = new LocalPdfBatchEngine(resolved);
        var error = Assert.Throws<IOException>(() => engine.CheckAvailability(CancellationToken.None));
        Assert.Contains("DOCSET_LIBREOFFICE", error.Message);
    }

    [Fact]
    public void WindowsApps_alias_detection_handles_both_slash_directions()
    {
        Assert.True(LocalPdfBatchEngine.IsWindowsAppsAlias(@"C:\Users\test\AppData\Local\Microsoft\WindowsApps\python.exe"));
        Assert.True(LocalPdfBatchEngine.IsWindowsAppsAlias("C:/Users/test/AppData/Local/Microsoft/WindowsApps/python.exe"));
        Assert.False(LocalPdfBatchEngine.IsWindowsAppsAlias(@"C:\Users\test\AppData\Local\Programs\Python\Python313\python.exe"));
    }

    [Fact]
    public void EnumeratePythonDirectories_sorts_Python313_ahead_of_Python39()
    {
        using var dir = new TempDir();
        string py39 = dir.Touch(Path.Combine("Python39", "python.exe"));
        string py311 = dir.Touch(Path.Combine("Python311", "python.exe"));
        string py313 = dir.Touch(Path.Combine("Python313", "python.exe"));

        var ordered = LocalPdfBatchEngine.EnumeratePythonDirectories(dir.Root).ToArray();

        Assert.Equal([py313, py311, py39], ordered);
    }

    [Fact]
    public void ResolvePythonOnly_leaves_LibreOffice_missing_and_preserves_python_precedence()
    {
        using var dir = new TempDir();
        dir.Touch(LocalPdfBatchEngine.BundledLibreOfficeRelativePath);
        string bundledPy = dir.Touch(LocalPdfBatchEngine.BundledPythonRelativePath);
        string explicitPy = dir.Touch(@"custom\python.exe");

        var resolvedExplicit = LocalPdfBatchEngine.ResolvePythonOnly(
            baseDirectory: dir.Root,
            explicitPython: explicitPy,
            allowSystemFallback: true,
            pathVariable: "");

        Assert.Equal(PdfComponentSource.Missing, resolvedExplicit.LibreOffice.Source);
        Assert.Equal(PdfComponentSource.ExplicitPath, resolvedExplicit.Python.Source);
        Assert.Equal(explicitPy, resolvedExplicit.Python.Path);

        var resolvedBundled = LocalPdfBatchEngine.ResolvePythonOnly(
            baseDirectory: dir.Root,
            explicitPython: null,
            allowSystemFallback: false,
            pathVariable: "");

        Assert.Equal(PdfComponentSource.Missing, resolvedBundled.LibreOffice.Source);
        Assert.Equal(PdfComponentSource.Bundled, resolvedBundled.Python.Source);
        Assert.Equal(bundledPy, resolvedBundled.Python.Path);
    }

    [Fact]
    public void CheckPythonAvailability_validates_python_path_without_requiring_LibreOffice()
    {
        using var dir = new TempDir();
        string missingExplicitPy = Path.Combine(dir.Root, "missing", "python.exe");
        var resolved = LocalPdfBatchEngine.ResolvePythonOnly(
            baseDirectory: dir.Root,
            explicitPython: missingExplicitPy,
            allowSystemFallback: false,
            pathVariable: "");

        var engine = new LocalPdfBatchEngine(resolved);
        var error = Assert.Throws<IOException>(() => engine.CheckPythonAvailability(CancellationToken.None));
        Assert.Contains("DOCSET_PDF_PYTHON", error.Message);
        Assert.DoesNotContain("LibreOffice", error.Message);
    }

    [Fact]
    public void CheckPythonAvailability_rejects_relative_explicit_python_path()
    {
        using var dir = new TempDir();
        var resolved = LocalPdfBatchEngine.ResolvePythonOnly(
            baseDirectory: dir.Root,
            explicitPython: @"relative\python.exe",
            allowSystemFallback: false,
            pathVariable: "");

        var engine = new LocalPdfBatchEngine(resolved);
        var error = Assert.Throws<IOException>(() => engine.CheckPythonAvailability(CancellationToken.None));
        Assert.Contains("DOCSET_PDF_PYTHON", error.Message);
    }

    private sealed class TempDir : IDisposable
    {
        private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("docset-pdf-resolve-");
        public string Root => _dir.FullName;

        public string Touch(string relative)
        {
            string full = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "");
            return full;
        }

        public void Dispose() => _dir.Delete(recursive: true);
    }
}
