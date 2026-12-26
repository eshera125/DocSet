using Xunit;

// DesktopHarness installs one process-wide settings instance for each test.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
