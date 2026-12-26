using System.IO;
using System.Text;

namespace DocSet.Desktop.Acceptance;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args is ["--installer-cycle", var cycleOutput, var setup, var nextAssets])
            return AcceptanceCases.RunInstallerCycle(cycleOutput, setup, nextAssets, "0.1.0", "0.1.1");
        if (args is ["--installer-cycle", var versionedOutput, var versionedSetup, var releaseAssets, var baselineVersion, var targetVersion])
            return AcceptanceCases.RunInstallerCycle(versionedOutput, versionedSetup, releaseAssets, baselineVersion, targetVersion);
        if (args is ["--foundation-f3-fixture", var fixtureRoot, ..]) return FoundationF3Fixture.Run(fixtureRoot);
        if (args.Length is < 2 or > 4) throw new ArgumentException("Expected Release executable, new output path, optional scenario name and --pdf.");
        if (!Environment.UserInteractive || !Environment.Is64BitProcess)
            throw new InvalidOperationException("An unlocked interactive Windows x64 session is required.");
        string executable = Path.GetFullPath(args[0]);
        string output = Path.GetFullPath(args[1]);
        if (!File.Exists(executable)) throw new FileNotFoundException("Release executable", executable);
        Directory.CreateDirectory(output);
        (string Name, Action<AcceptanceCases> Run)[] cases =
        [
            ("recognition-manual-result-recovery", c => c.RecognitionManualResultRecovery()),
            ("recognition-material-mixed-batch", c => c.RecognitionMaterialMixedBatch()),
            ("cloud-result-reuse", c => c.RecognitionManualResultRecovery(verifyMultipleAttempts: true)),
            ("cloud-manual-profile-pages", c => c.CloudManualProfilePages()),
            ("cloud-f3-controlled-batch", c => c.FoundationF3Batch()),
            ("cloud-f3-strict-and-revocation", c => c.FoundationF3Revocation()),
            ("recognition-f3-crash-and-privacy", c => c.FoundationF3CrashAndCleanup()),
            ("editing-lease", c => c.EditingLease()),
            ("workspace-workflow", c => c.WorkspaceWorkflow()),
            ("shared-library", c => c.SharedLibrary()),
            ("release-history", c => c.ReleaseHistory()),
            ("construction-archive", c => c.ConstructionArchive()),
            ("recovery-diagnostics", c => c.RecoveryDiagnostics()),
            ("workspace-upgrade", c => c.WorkspaceMigration()),
            ("draft-crash-recovery", c => c.DraftCrashRecovery()),
            ("draft-revision-conflict", c => c.DraftRevisionConflict()),
            ("workspace-backup", c => c.WorkspaceBackup()),
            ("workspace-restore", c => c.WorkspaceRestore()),
            ("act-copy-options", c => c.ActCopyOptions()),
            ("act-copy-independence", c => c.ActCopyIndependence()),
            ("construction-number-uniqueness", c => c.ConstructionNumberUniqueness()),
            ("signed-act-editing", c => c.SignedActEditing()),
            ("draft-document-generation", c => c.DraftDocumentGeneration()),
            ("final-release-validation", c => c.FinalReleaseValidation()),
            ("historical-revision-release", c => c.HistoricalRevisionRelease()),
            ("grid-clipboard-and-bulk-history", c => c.GridClipboardAndBulkHistory()),
            ("workspace-cross-tab-history", c => c.WorkspaceCrossTabHistory()),
            ("find-replace-preview", c => c.FindReplacePreview()),
            ("materials-all-documents-integrity", c => c.MaterialsAllDocumentsIntegrity()),
            ("draft-after-undo-recovery", c => c.DraftAfterUndoRecovery()),
            ("recognition-crash-recovery", c => c.RecognitionCrashRecovery()),
            ("recognition-batch-resume", c => c.RecognitionBatchResume()),
            ("recognition-background-work", c => c.RecognitionBackgroundWork()),
            ("recognition-cancel-late-response", c => c.RecognitionBatchResume(lateCompletion: true)),
            ("recognition-queue-ownership", c => c.RecognitionQueueOwnership()),
            ("recognition-stale-result", c => c.RecognitionStaleResult()),
            ("recognition-apply-undo-redo", c => c.RecognitionBatchResume(exerciseEditing: true)),
            ("cloud-budget-concurrency", c => c.CloudBudget("concurrent")),
            ("cloud-budget-exhausted", c => c.CloudBudget("exhausted")),
            ("cloud-tariff-and-period-reconciliation", c => c.CloudBudget("period")),
            ("cloud-unknown-and-confirmed-repeat", c => c.CloudBudget("repeat")),
        ];
        var options = args.Skip(2).ToArray();
        string? scenario = options.SingleOrDefault(option => option != "--pdf");
        var selected = cases.Where(c => scenario is null || c.Name == scenario ||
            scenario == "foundation-c" && c.Name is "draft-crash-recovery" or "draft-revision-conflict" or "workspace-backup" or "workspace-restore" ||
            scenario == "foundation-d" && c.Name is "act-copy-options" or "act-copy-independence" or "construction-number-uniqueness" or "signed-act-editing" or "draft-document-generation" or "final-release-validation" or "historical-revision-release" ||
            scenario == "foundation-e" && c.Name is "grid-clipboard-and-bulk-history" or "workspace-cross-tab-history" or
                "find-replace-preview" or "signed-act-editing" or "draft-after-undo-recovery" ||
            scenario == "foundation-f" && c.Name.StartsWith("recognition-", StringComparison.Ordinal) ||
            scenario == "foundation-f2" && c.Name.StartsWith("cloud-", StringComparison.Ordinal) ||
            scenario == "foundation-f3" && c.Name.Contains("-f3-", StringComparison.Ordinal)).ToArray();
        if (selected.Length == 0) throw new ArgumentException($"Unknown scenario {scenario}.");
        bool generatePdf = options.Contains("--pdf");
        int passed = 0;
        foreach (var test in selected)
        {
            string root = Directory.CreateDirectory(Path.Combine(output, test.Name + "-" + Guid.NewGuid().ToString("N")[..8])).FullName;
            using var watchdog = new System.Threading.Timer(_ =>
            {
                var timeout = $"Hard timeout while running {test.Name}. Owned processes are in the driver's Windows job.";
                File.WriteAllText(Path.Combine(root, "timeout.txt"), timeout);
                Console.Error.WriteLine(timeout);
                Environment.Exit(124);
            }, null, TimeSpan.FromMinutes(4), Timeout.InfiniteTimeSpan);
            try
            {
                using (var driver = new DesktopDriver(executable, root))
                {
                    driver.Trace($"START {test.Name}");
                    try
                    {
                        test.Run(new AcceptanceCases(driver, root, Path.Combine(Path.GetDirectoryName(executable)!, "Templates"), generatePdf));
                    }
                    catch
                    {
                        try { driver.Capture(); }
                        catch (Exception capture) { driver.Trace($"Diagnostic capture failed: {capture}"); }
                        throw;
                    }
                    driver.Trace($"PASS {test.Name}");
                }
                passed++;
            }
            catch (Exception e)
            {
                File.WriteAllText(Path.Combine(root, "failure.txt"), e.ToString());
                Console.Error.WriteLine($"FAIL {test.Name}: {e}");
            }
        }
        Console.WriteLine($"External Windows Desktop scenarios: {passed}/{selected.Length} passed.");
        return passed == selected.Length ? 0 : 1;
    }
}
