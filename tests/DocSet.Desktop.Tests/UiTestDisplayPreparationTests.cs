using System.IO;
using DocSet.Desktop.Acceptance;
using DocSetDisplay;
using Xunit;

namespace DocSet.Desktop.Tests;

public sealed class UiTestDisplayPreparationTests
{
    private static string RepoFile(string relative)
    {
        using Stream stream = typeof(UiTestDisplayPreparationTests).Assembly.GetManifestResourceStream(relative)
            ?? throw new InvalidOperationException($"Missing test resource: {relative}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static DisplayModeInfo Mode(uint width, uint height, uint bitsPerPel = 32, uint frequency = 60) =>
        new() { Width = width, Height = height, BitsPerPel = bitsPerPel, Frequency = frequency };

    [Fact]
    public void Display_policy_selects_the_smallest_enumerated_mode_that_fits_the_real_work_area()
    {
        var modes = new[]
        {
            Mode(1024, 768),
            Mode(1600, 900),
            Mode(1920, 1080),
            Mode(2560, 1440),
        };
        int requiredWidthPx = DisplayPolicy.RequiredPixels(1440, 96);
        int requiredHeightPx = DisplayPolicy.RequiredPixels(880, 96);
        Assert.Equal(1440, requiredWidthPx);
        Assert.Equal(880, requiredHeightPx);

        List<int> ranked = DisplayPolicy.RankCandidates(modes, requiredWidthPx, requiredHeightPx, 0, 0, 0, 40);

        Assert.Equal(new[] { 2, 3, 1 }, ranked);
        Assert.Equal(1920u, modes[ranked[0]].Width);
        Assert.Equal(1080u, modes[ranked[0]].Height);
    }

    [Fact]
    public void Display_policy_requires_physical_work_area_after_dpi_scaling()
    {
        Assert.Equal(1800, DisplayPolicy.RequiredPixels(1440, 120));
        Assert.Equal(1100, DisplayPolicy.RequiredPixels(880, 120));

        Assert.True(DisplayPolicy.IsWorkAreaSufficient(1920, 1040, 96, 1440, 880,
            out int width96, out int height96));
        Assert.Equal(1440, width96);
        Assert.Equal(880, height96);

        Assert.False(DisplayPolicy.IsWorkAreaSufficient(1920, 1040, 120, 1440, 880,
            out int width120, out int height120));
        Assert.Equal(1800, width120);
        Assert.Equal(1100, height120);

        Assert.True(DisplayPolicy.IsWorkAreaSufficient(1800, 1100, 120, 1440, 880, out _, out _));
    }

    [Fact]
    public void Display_policy_verifies_real_rollback_and_reports_adjusted_or_failed_restore()
    {
        DisplayModeInfo original = Mode(1024, 768);
        var attempts = new List<string>();
        int applied = 0;

        string? error = DisplayPolicy.RestoreMode(original,
            () => { applied++; return 0; },
            () => Mode(1024, 768),
            attempts);

        Assert.Null(error);
        Assert.Equal(1, applied);
        Assert.Contains(attempts, line => line.Contains("verified", StringComparison.Ordinal));

        attempts.Clear();
        error = DisplayPolicy.RestoreMode(original, () => 5, () => original, attempts);
        Assert.NotNull(error);
        Assert.Contains("ChangeDisplaySettingsEx returned 5", error, StringComparison.Ordinal);
        Assert.Contains(attempts, line => line.Contains("returned 5", StringComparison.Ordinal));

        attempts.Clear();
        error = DisplayPolicy.RestoreMode(original, () => 0, () => Mode(1280, 720), attempts);
        Assert.NotNull(error);
        Assert.Contains("differs from original", error, StringComparison.Ordinal);
        Assert.Contains(attempts, line => line.Contains("differs from original", StringComparison.Ordinal));

        attempts.Clear();
        error = DisplayPolicy.RestoreMode(original, () => 0, () => Mode(1024, 768, frequency: 75), attempts);
        Assert.NotNull(error);
        Assert.Contains("differs from original", error, StringComparison.Ordinal);

        attempts.Clear();
        error = DisplayPolicy.RestoreMode(original,
            () => throw new InvalidOperationException("apply failed"),
            () => original,
            attempts);
        Assert.NotNull(error);
        Assert.Contains("apply failed", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Display_stability_waits_for_delayed_work_area_and_dpi_changes()
    {
        var stability = new DisplayStability();
        bool Observe(int dpi, int bottom) => stability.Observe(1920, 1200, dpi, 0, 0, 1920, bottom, 1920, 1200, 1440, 880);

        Assert.False(Observe(120, 1040));
        Assert.False(Observe(120, 1040));
        Assert.False(Observe(120, 1040));
        Assert.False(Observe(120, 1040));
        Assert.False(Observe(120, 1100));
        Assert.False(Observe(120, 1160));
        Assert.False(Observe(120, 1160));
        Assert.True(Observe(120, 1160));
        Assert.False(stability.Observe(1280, 720, 120, 0, 0, 1280, 680, 1920, 1200, 1440, 880));
        Assert.False(Observe(120, 1160));
    }

    [Fact]
    public void Display_stability_never_accepts_an_insufficient_work_area_before_timeout()
    {
        var stability = new DisplayStability();
        for (int sample = 0; sample < 40; sample++)
            Assert.False(stability.Observe(1920, 1080, 120, 0, 0, 1920, 1040, 1920, 1080, 1440, 880));
    }

    [Fact]
    public void Failed_rollback_stops_preparation_before_fallback()
    {
        var attempts = new List<string>();
        string? error = DisplayPolicy.RestoreMode(Mode(1024, 768), () => 5, () => Mode(1024, 768), attempts);
        bool fallbackCalled = false;

        void PrepareFallback()
        {
            DisplayPolicy.EnsureRollbackVerified(error);
            fallbackCalled = true;
        }

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(PrepareFallback);
        Assert.Contains("returned 5", exception.Message, StringComparison.Ordinal);
        Assert.False(fallbackCalled);
        DisplayPolicy.EnsureRollbackVerified(null);
    }

    [Fact]
    public void Fallback_resolutions_are_dpi_aware_and_cover_the_required_work_area()
    {
        List<int[]> at100 = DisplayPolicy.FallbackResolutions(1440, 880, 96, 0, 0, 0, 40);
        Assert.NotEmpty(at100);
        Assert.Equal(new[] { 1920, 1080 }, at100[0]);
        Assert.True(DisplayPolicy.IsWorkAreaSufficient(at100[0][0], at100[0][1] - 40, 96, 1440, 880, out _, out _));

        List<int[]> at125 = DisplayPolicy.FallbackResolutions(1440, 880, 120, 0, 0, 0, 40);
        Assert.NotEmpty(at125);
        Assert.DoesNotContain(at125, mode => mode[0] == 1920 && mode[1] == 1080);
        Assert.Equal(new[] { 1920, 1200 }, at125[0]);
        Assert.True(DisplayPolicy.IsWorkAreaSufficient(at125[0][0], at125[0][1] - 40, 120, 1440, 880, out _, out _));

        List<int[]> at150 = DisplayPolicy.FallbackResolutions(1440, 880, 144, 0, 0, 0, 48);
        Assert.NotEmpty(at150);
        Assert.Equal(new[] { 2560, 1440 }, at150[0]);
        Assert.True(DisplayPolicy.IsWorkAreaSufficient(at150[0][0], at150[0][1] - 48, 144, 1440, 880, out _, out _));

        Assert.Empty(DisplayPolicy.FallbackResolutions(5000, 3000, 144, 0, 0, 0, 0));
    }

    [Fact]
    public void Display_preparation_script_uses_policy_fallback_and_verified_rollback()
    {
        string script = RepoFile("scripts/regression/prepare-display.ps1");
        Assert.Contains("$env:GITHUB_ACTIONS -ne 'true'", script, StringComparison.Ordinal);
        Assert.Contains("$env:RUNNER_ENVIRONMENT -eq 'github-hosted'", script, StringComparison.Ordinal);
        Assert.Contains("if (!$IsWindows)", script, StringComparison.Ordinal);
        Assert.Contains("not-github-hosted", script, StringComparison.Ordinal);
        Assert.Contains("RequiredWidthDip = 1440", script, StringComparison.Ordinal);
        Assert.Contains("RequiredHeightDip = 880", script, StringComparison.Ordinal);
        Assert.Contains("EnumDisplaySettingsExW", script, StringComparison.Ordinal);
        Assert.Contains("ChangeDisplaySettingsExW", script, StringComparison.Ordinal);
        Assert.Contains("GetDpiForMonitor", script, StringComparison.Ordinal);
        Assert.Contains("GetMonitorInfoW", script, StringComparison.Ordinal);
        Assert.Contains("display/DisplayPolicy.cs", script, StringComparison.Ordinal);
        Assert.Contains("DisplayPolicy.IsWorkAreaSufficient", script, StringComparison.Ordinal);
        Assert.Contains("DisplayPolicy.RankCandidates", script, StringComparison.Ordinal);
        Assert.Contains("DisplayPolicy]::FallbackResolutions", script, StringComparison.Ordinal);
        Assert.Contains("$fallback.candidates", script, StringComparison.Ordinal);
        Assert.Contains("$fallback.attempts", script, StringComparison.Ordinal);
        Assert.Contains("$restoredMode.Frequency -eq $beforeMode.Frequency", script, StringComparison.Ordinal);
        Assert.Contains("WaitForMode(device, original.Width, original.Height, original.Frequency)", script, StringComparison.Ordinal);
        Assert.Contains("DmDisplayFrequency", script, StringComparison.Ordinal);
        Assert.Contains("DisplayPolicy.RestoreMode", script, StringComparison.Ordinal);
        Assert.Contains("Set-DisplayResolution", script, StringComparison.Ordinal);
        Assert.Contains("dedicatedHostRequired", script, StringComparison.Ordinal);
        Assert.Contains("a dedicated interactive test host", script, StringComparison.Ordinal);
        Assert.Contains("'@\n)", script.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("RollbackError", script, StringComparison.Ordinal);
        Assert.Contains("ConvertTo-Json", script, StringComparison.Ordinal);
        Assert.Contains("$diagnostics.status = 'failed'", script, StringComparison.Ordinal);
        Assert.Contains("Use an interactive Windows host or RDP session with a larger desktop", script, StringComparison.Ordinal);
        int fallback = script.IndexOf("FallbackResolutions", StringComparison.Ordinal);
        int rollbackGuard = script.IndexOf("[DocSetDisplay.DisplayPolicy]::EnsureRollbackVerified($result.RollbackError)", StringComparison.Ordinal);
        int failed = script.LastIndexOf("$diagnostics.reason = 'insufficient-work-area'", StringComparison.Ordinal);
        Assert.True(rollbackGuard > 0 && rollbackGuard < fallback && fallback < failed,
            "The built-in hosted-runner fallback must run before reporting an insufficient work area.");
        Assert.Contains("[DocSetDisplay.Setup]::Measure($RequiredWidthDip, $RequiredHeightDip)", script, StringComparison.Ordinal);
        Assert.Contains("if (!$hostedRunner)", script, StringComparison.Ordinal);
        Assert.Contains("Wait-DisplayStabilization $fallback.width $fallback.height", script, StringComparison.Ordinal);
        Assert.Contains("WaitForStableMode(device, candidate.Info.Width, candidate.Info.Height, candidate.Info.Frequency, requiredWidthDip, requiredHeightDip)", script, StringComparison.Ordinal);
        Assert.Contains("[DocSetDisplay.DisplayPolicy]::EnsureRollbackVerified($result.RollbackError)", script, StringComparison.Ordinal);
        Assert.Contains("$deadline.Elapsed.TotalSeconds -lt 10", script, StringComparison.Ordinal);
        int selfHosted = script.IndexOf("if (!$hostedRunner)", StringComparison.Ordinal);
        int measure = script.IndexOf("[DocSetDisplay.Setup]::Measure($RequiredWidthDip, $RequiredHeightDip)", selfHosted, StringComparison.Ordinal);
        int apply = script.IndexOf("[DocSetDisplay.Setup]::Apply($RequiredWidthDip, $RequiredHeightDip)", selfHosted, StringComparison.Ordinal);
        Assert.True(selfHosted >= 0 && measure > selfHosted && apply > measure);
        Assert.Contains("self-hosted-measured", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Shared_regression_entry_point_prepares_display_before_UI_tests_and_workflows_upload_diagnostics()
    {
        string run = RepoFile("scripts/regression/run.ps1");
        int stage = run.IndexOf("Stage 'windows-e2e'", StringComparison.Ordinal);
        int prepare = run.IndexOf("prepare-display.ps1", StringComparison.Ordinal);
        int publish = run.IndexOf("Run 'Windows x64 publish'", StringComparison.Ordinal);
        Assert.True(stage >= 0 && prepare > stage && prepare < publish,
            "Display preparation must run at the start of the shared Windows E2E stage, before builds and UI tests.");
        Assert.Contains("Join-Path $outputRoot 'display.json'", run, StringComparison.Ordinal);

        string release = RepoFile(".github/workflows/release.yml");
        Assert.Contains("-Mode All -E2ERepeat 2", release, StringComparison.Ordinal);
        Assert.Contains("artifacts/release-ci/${{ github.run_attempt }}/regression/display.json", release, StringComparison.Ordinal);
        Assert.Contains("DOCSET_WINDOWS_UI_RUNNER || '[\"windows-latest\"]'", release, StringComparison.Ordinal);
        string regression = RepoFile(".github/workflows/regression.yml");
        Assert.Contains("-Mode E2E -Output artifacts/ui-check", regression, StringComparison.Ordinal);
        Assert.Contains("DOCSET_WINDOWS_UI_RUNNER || '[\"windows-latest\"]'", regression, StringComparison.Ordinal);
        Assert.Contains("artifacts/ui-check/display.json", regression, StringComparison.Ordinal);
        Assert.Contains("artifacts/ui-check/display.log", regression, StringComparison.Ordinal);
    }

    [Fact]
    public void Window_placement_geometry_compares_workspace_and_work_area_in_screen_coordinates()
    {
        var mapped = WindowPlacementGeometry.WorkspaceToScreen(0, 0, 100, 100, 0, 0, 200, 40);
        Assert.Equal((200, 40, 300, 140), mapped);

        string? issue = WindowPlacementGeometry.ValidateNormalRectangle(
            0, 0, 100, 100, 1,
            0, 0, 1920, 1080,
            200, 40, 1920, 1040,
            out var screenRectangle);
        Assert.Null(issue);
        Assert.Equal((200, 40, 300, 140), screenRectangle);

        issue = WindowPlacementGeometry.ValidateNormalRectangle(
            -500, -500, -450, -450, 1,
            0, 0, 1920, 1080,
            200, 40, 1920, 1040,
            out _);
        Assert.NotNull(issue);
        Assert.Contains("does not intersect the monitor work area", issue, StringComparison.Ordinal);

        issue = WindowPlacementGeometry.ValidateNormalRectangle(
            0, 0, 100, 100, 4,
            0, 0, 1920, 1080,
            0, 0, 1920, 1040,
            out _);
        Assert.NotNull(issue);
        Assert.Contains("unexpected show command 4", issue, StringComparison.Ordinal);

        string geometry = RepoFile("scripts/regression/desktop/WindowPlacementGeometry.cs");
        Assert.Contains("Initial WINDOWPLACEMENT normal rectangle", geometry, StringComparison.Ordinal);
        string driver = RepoFile("scripts/regression/desktop/DesktopDriver.cs");
        Assert.Contains("ValidateWindowPlacementRestorable", driver, StringComparison.Ordinal);
        Assert.Contains("WindowScreen", driver, StringComparison.Ordinal);
        Assert.Contains("WorkspaceToScreen", driver, StringComparison.Ordinal);
        Assert.Contains("Windows adjusted the initial WINDOWPLACEMENT", driver, StringComparison.Ordinal);
        Assert.Contains("SameNormalPosition", driver, StringComparison.Ordinal);
    }

    [Fact]
    public void Window_placement_is_validated_before_scenario_and_restored_exactly()
    {
        string driver = RepoFile("scripts/regression/desktop/DesktopDriver.cs");
        Assert.Contains("ValidateWindowPlacementRestorable", driver, StringComparison.Ordinal);
        Assert.Contains("Windows adjusted the initial WINDOWPLACEMENT", driver, StringComparison.Ordinal);
        Assert.Contains("SameNormalPosition", driver, StringComparison.Ordinal);

        string acceptance = RepoFile("scripts/regression/desktop/AcceptanceCases.cs");
        int method = acceptance.IndexOf("private static void VerifyTopMenuAccessibilityWithPhysicalCoordinates", StringComparison.Ordinal);
        Assert.True(method >= 0, "Missing physical-coordinate menu scenario.");
        string body = acceptance.Substring(method);
        int capture = body.IndexOf("var initialPlacement = CaptureWindowPlacement", StringComparison.Ordinal);
        int validate = body.IndexOf("ValidateWindowPlacementRestorable(desktop.Main, initialPlacement", StringComparison.Ordinal);
        int scenario = body.IndexOf("foreach (var (widthDip, heightDip)", StringComparison.Ordinal);
        int restore = body.IndexOf("RestoreWindowPlacement(desktop.Main, initialPlacement)", StringComparison.Ordinal);
        int exact = body.IndexOf("SameNormalPosition(CaptureWindowPlacement(desktop.Main), initialPlacement)", StringComparison.Ordinal);
        Assert.True(capture >= 0 && validate > capture && validate < scenario,
            "The original WINDOWPLACEMENT must be validated before the resize scenario changes the window.");
        Assert.True(restore > scenario && exact > restore,
            "The scenario must restore the captured placement and then require exact normal coordinates.");
        Assert.Contains("windowPattern.Current.WindowVisualState == initialState", body, StringComparison.Ordinal);
    }
}
