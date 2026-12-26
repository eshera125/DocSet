using System.IO;
using DocSet.Desktop.ViewModels;
using DocSet.Infrastructure.Workspace;
using Xunit;

namespace DocSet.Desktop.Tests;

public sealed class WorkspaceStartupTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("docset-startup-").FullName;

    [Fact]
    public void Clean_profile_requires_confirmation_and_suggests_local_application_data()
    {
        string legacy = Path.Combine(_root, "Documents", "DocSet");
        Assert.Null(WorkspaceStartup.Resolve(null, null, legacy));
        Assert.False(Directory.Exists(legacy));
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DocSetData"),
            FileSystemObjectWorkspace.SuggestedLocalRoot);
    }

    [Fact]
    public void Redirected_documents_are_not_selected_for_a_clean_profile()
    {
        string oneDrive = Path.Combine(_root, "OneDrive - test");
        string legacy = Directory.CreateDirectory(Path.Combine(oneDrive, "Documents", "DocSet")).FullName;
        Assert.Null(WorkspaceStartup.Resolve(null, null, legacy));
        Assert.Empty(Directory.EnumerateFileSystemEntries(legacy));
        Assert.True(WorkspaceStartup.LooksSynchronized(legacy, [oneDrive]));
    }

    [Theory]
    [InlineData("OneDrive - test")]
    [InlineData("Google Drive")]
    [InlineData("Dropbox")]
    public void Cloud_folder_names_are_detected_without_environment_configuration(string folder)
    {
        Assert.True(WorkspaceStartup.LooksSynchronized(Path.Combine(_root, folder, "DocSet"), []));
        Assert.False(WorkspaceStartup.LooksSynchronized(Path.Combine(_root, "Local", "DocSet"), []));
    }

    [Fact]
    public void Unverified_legacy_root_does_not_bypass_first_run_confirmation()
    {
        string legacy = Path.Combine(_root, "OneDrive", "Documents", "DocSet");
        Assert.Null(WorkspaceStartup.Resolve(null, null, legacy, _ => throw new UnauthorizedAccessException()));
        Assert.Equal(legacy, WorkspaceStartup.Resolve(null, legacy, legacy, _ => throw new UnauthorizedAccessException()));
    }

    [Fact]
    public void Existing_profile_preserves_its_choice_even_when_the_directory_is_unavailable()
    {
        string settingsPath = Path.Combine(_root, "ui-settings.json");
        string selected = Path.Combine(_root, "Unavailable");
        new UiSettings(settingsPath).SetWorkspaceRoot(selected);
        byte[] original = File.ReadAllBytes(settingsPath);
        var reopened = new UiSettings(settingsPath);

        Assert.Equal(selected, WorkspaceStartup.Resolve(null, reopened.WorkspaceRoot, Path.Combine(_root, "Legacy")));
        Assert.Equal(original, File.ReadAllBytes(settingsPath));
        Assert.False(Directory.Exists(selected));
    }

    [Fact]
    public void Updating_implicit_workspace_reopens_existing_library_without_moving_it()
    {
        string legacy = Path.Combine(_root, "OneDrive", "Documents", "DocSet");
        var workspace = new FileSystemObjectWorkspace(legacy);
        using (workspace.OpenLibrary()) { }
        string file = Assert.Single(Directory.GetFiles(workspace.LibraryFolder, "*.docset"));
        byte[] original = File.ReadAllBytes(file);

        Assert.Equal(legacy, WorkspaceStartup.Resolve(null, null, legacy));
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.Equal(Path.Combine(_root, "Override"), WorkspaceStartup.Resolve(Path.Combine(_root, "Override"), legacy, legacy));
    }

    [Fact]
    public void Selection_checks_writability_without_leaving_a_probe_or_writing_into_the_installation()
    {
        string install = Path.Combine(_root, "Program");
        string inside = Path.Combine(install, "Workspace");
        Assert.Throws<InvalidOperationException>(() => WorkspaceStartup.VerifySelection(inside, path => path == inside));
        Assert.False(Directory.Exists(install));
        string local = Path.Combine(_root, "Local");
        WorkspaceStartup.VerifySelection(local, _ => false);
        Assert.Empty(Directory.EnumerateFileSystemEntries(local));
        string file = Path.Combine(_root, "regular-file");
        File.WriteAllText(file, "original");
        Assert.Throws<InvalidOperationException>(() => WorkspaceStartup.VerifySelection(file, _ => false));
        Assert.Equal("original", File.ReadAllText(file));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
