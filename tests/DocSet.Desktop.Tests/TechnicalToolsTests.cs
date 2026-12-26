using System.IO;
using System.Text.Json;
using DocSet.Application.Objects;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Sqlite;
using DocSet.Infrastructure.Workspace;
using Microsoft.Data.Sqlite;
using Xunit;
using static DocSet.Desktop.Tests.DesktopHarness;

namespace DocSet.Desktop.Tests;

public sealed class TechnicalToolsTests
{
    [Fact]
    public void RenameSavesClosesAndReopensTheWorkingDatabaseAndRecentEntry() => Sta(() =>
    {
        using var harness = new DesktopHarness();
        var group = new FileSystemObjectWorkspace(harness.Root).CreateConstructionSite("Учебное строительство");
        var location = harness.Shell.CreateObject("Подрядчик", "", group.Id, "Официальное название")!;
        var messages = new List<string>();
        harness.Shell.ShowMessage = messages.Add;
        harness.Shell.AskObjectName = (_, _) => "Подрядчик новый";
        harness.Shell.RenameObjectCommand.Execute(location);
        Assert.Empty(messages);
        Assert.False(Directory.Exists(location.Folder));
        Assert.Equal(location.ObjectId, harness.Acts.Session!.Location.ObjectId);
        Assert.Equal("Официальное название", harness.Acts.Session.Catalog.Site.Name);
        Assert.Equal("Подрядчик новый", Assert.Single(harness.Shell.Recent).Name);
        Assert.Equal("Учебное строительство / Подрядчик новый", harness.Shell.CurrentObjectName);
        harness.Shell.CloseObjectCommand.Execute(null);

        using var reopened = new DesktopHarness(harness.Root);
        reopened.OpenRecent();
        Assert.Equal(group.Id, reopened.Acts.Session!.Location.ConstructionSiteId);
        Assert.Equal("Подрядчик новый", reopened.Acts.Session.Location.Name);
        Assert.Equal("Официальное название", reopened.Acts.Session.Catalog.Site.Name);
    });

    [Fact]
    public void Regular_start_creates_the_library_and_waits_for_explicit_open() => Sta(() =>
    {
        using var harness = new DesktopHarness();
        Assert.True(harness.Shell.IsWorkspaceReady);
        Assert.False(harness.Shell.HasObject);
        Assert.Empty(harness.Shell.Objects);
        Assert.Empty(harness.Shell.Recent);
        Assert.False(Directory.Exists(Path.Combine(harness.Root, "case-001")));
        Assert.True(File.Exists(Path.Combine(harness.Root, "_library", SqliteLibrary.FileName)));
        Assert.NotNull(harness.Shell.CreateObject("Синтетический объект", ""));

        using var reopened = new DesktopHarness(harness.Root);
        Assert.False(reopened.Shell.HasObject);
        Assert.Single(reopened.Shell.Objects);
        var messages = new List<string>();
        reopened.Shell.ShowMessage = messages.Add;
        reopened.OpenRecent();
        Assert.False(reopened.Shell.HasObject);
        Assert.Contains("уже открыта", Assert.Single(messages));
        harness.Shell.CloseObjectCommand.Execute(null);
        reopened.OpenRecent();
        Assert.True(reopened.Shell.HasObject);
    });

    [Fact]
    public void Refresh_after_trash_reopens_the_session_and_keeps_recovery_diagnostics_visible() => Sta(() =>
    {
        using var harness = new DesktopHarness();
        var location = harness.Shell.CreateObject("Синтетический объект", "")!;
        var initial = harness.Acts.Session;
        var messages = new List<string>();
        harness.Shell.ShowMessage = messages.Add;
        string directory = Directory.CreateDirectory(Path.Combine(location.Folder, ".operations")).FullName;
        string record = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(record, "{broken");

        harness.Shell.WithTrash((trash, _) =>
        {
            Assert.IsAssignableFrom<IObjectTrash>(trash);
            return true;
        });

        Assert.True(harness.Shell.HasObject);
        Assert.NotSame(initial, harness.Acts.Session);
        Assert.True(harness.Shell.HasRecoveryIssues);
        Assert.Contains(record, harness.Shell.RecoveryInfo);
        Assert.Contains("Объект открыт", Assert.Single(messages));
        Assert.Equal("{broken", File.ReadAllText(record));
    });

    [Fact]
    public void Incompatible_workspace_is_left_intact_and_another_folder_can_be_selected() => Sta(() =>
    {
        string parent = Directory.CreateTempSubdirectory("docset-startup-").FullName;
        try
        {
            string oldRoot = Directory.CreateDirectory(Path.Combine(parent, "Историческая")).FullName;
            string database = Path.Combine(Directory.CreateDirectory(Path.Combine(oldRoot, "Объект")).FullName, "object.docset");
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
            {
                connection.Open();
                SqliteSchema.Upgrade(connection, SqliteSchema.Steps.Take(11).ToArray(), "тестовой БД");
            }
            byte[] before = File.ReadAllBytes(database);
            string profile = Path.Combine(parent, "ui-settings.json");
            using var harness = new DesktopHarness(oldRoot, profile);
            Assert.Contains("11, требуется", harness.Shell.WorkspaceProblem);
            Assert.False(harness.Shell.CreateObjectCommand.CanExecute(null));
            Assert.False(harness.Shell.HasObject);
            Assert.False(Directory.Exists(Path.Combine(oldRoot, "_library")));

            var messages = new List<string>();
            harness.Shell.ShowMessage = messages.Add;
            Assert.False(harness.Shell.SwitchWorkspace(oldRoot));
            Assert.Contains("11, требуется", Assert.Single(messages));
            string target = Directory.CreateDirectory(Path.Combine(parent, "Новая")).FullName;
            File.WriteAllText(Path.Combine(target, "recent.json"), JsonSerializer.Serialize(new[]
            {
                new { Folder = Path.GetDirectoryName(database), Name = "Внешняя запись" },
            }));
            Assert.True(harness.Shell.SwitchWorkspace(target));
            Assert.Equal(target, new ViewModels.UiSettings(profile).WorkspaceRoot);
            Assert.True(harness.Shell.CreateObjectCommand.CanExecute(null));
            Assert.Empty(harness.Shell.Objects);
            Assert.Empty(harness.Shell.Recent);
            Assert.Equal(before, File.ReadAllBytes(database));
            Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(database)!));
            Assert.Single(Directory.EnumerateFileSystemEntries(oldRoot));
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    });

    [Fact]
    public void Work_tables_omit_import_columns_and_round_trip_saved_material_fields() => Sta(() =>
    {
        using var harness = new DesktopHarness();
        Assert.NotNull(harness.Shell.CreateObject("Синтетический объект", ""));
        var data = harness.Acts.Data!;
        const string metadata = """[{"Заводской номер, номер партии":"Тест-25"}]""";
        data.ObjectMaterials.Add(new ObjectMaterial
        {
            DisplayName = "Синтетический материал", LegacyId = 7,
            LegacyMetadataJson = metadata,
        });
        Assert.DoesNotContain(data.ObjectMaterials.Columns.All, column => column.Key is "LegacyId" or "LegacyDetails");
        Assert.DoesNotContain(data.Schemes.Editor.Columns.All, column => column.Key == "LegacyId");
        Assert.DoesNotContain(data.Design.Columns.All, column => column.Key == "LegacyId");
        Assert.True(harness.Acts.Save());
        harness.Shell.CloseObjectCommand.Execute(null);
        harness.OpenRecent();
        var material = Assert.Single(harness.Acts.Data!.Catalog.ObjectMaterials);
        Assert.Equal(7, material.LegacyId);
        Assert.Equal(metadata, material.LegacyMetadataJson);
    });
}
