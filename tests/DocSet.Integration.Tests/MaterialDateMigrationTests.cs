using DocSet.Application.Objects;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Workspace;
using Microsoft.Data.Sqlite;

namespace DocSet.Integration.Tests;

public sealed class MaterialDateMigrationTests
{
    [Theory]
    [InlineData("09.02.2024", true, false, false)]
    [InlineData("«17» марта 2026", true, false, false)]
    [InlineData("Действует с 09.02.2024 по 06.02.2029", false, true, false)]
    [InlineData("09.02.2024 по 06.02.2029", false, false, true)]
    [InlineData("Действует с 06.02.2029 по 09.02.2024", false, false, true)]
    [InlineData("б/д", true, false, false)]
    public void Dates_from_legacy_json_preserve_original_and_printing(string text, bool document, bool period, bool review)
    {
        string json = System.Text.Json.JsonSerializer.Serialize(new { Kind = "Учебный документ", DateText = text });
        var loaded = SnapshotJson.Read<MaterialDocument>(json);
        Assert.Equal(document, loaded.Dates.DocumentDate is not null);
        Assert.Null(loaded.Dates.DocumentDate?.Meaning);
        Assert.Equal(period, loaded.Dates.ValidFrom is not null);
        Assert.Equal(period, loaded.Dates.ValidUntil is not null);
        Assert.Equal(review, loaded.Dates.LegacyNeedsReview);
        Assert.Equal(text, loaded.DateText);
        Assert.Equal(text, loaded.Dates.LegacyOriginal);
        Assert.Contains(text, AosrProjection.MaterialAppendixText(loaded, false));
        var roundTrip = SnapshotJson.Read<MaterialDocument>(SnapshotJson.Write(loaded));
        Assert.Equal(loaded.Dates, roundTrip.Dates);
        Assert.Equal(loaded.Dates, roundTrip.CopyAs(MaterialDocumentScope.Object).Dates);
    }

    [Fact]
    public void Library_upgrade_of_a_copy_retains_raw_legacy_string_after_independent_edits()
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-date-migration-" + Guid.NewGuid().ToString("N"));
        var original = new FileSystemObjectWorkspace(Path.Combine(root, "source"));
        var copy = new FileSystemObjectWorkspace(Path.Combine(root, "copy"));
        const string legacy = "Действует с 09.02.2024 по 06.02.2029";
        try
        {
            using (var library = original.OpenLibrary())
            {
                var material = new Material { Name = "Учебный материал" };
                material.Documents.Add(new MaterialDocument { Kind = "Сертификат" });
                library.Save(new([material], [], [], [], [], [], []));
            }
            string sourceFile = Path.Combine(original.LibraryFolder, SqliteLibrary.FileName);
            using (var connection = new SqliteConnection($"Data Source={sourceFile};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA user_version";
                long version = (long)command.ExecuteScalar()!;
                command.CommandText = $"DROP TABLE material_file_binding; DROP TABLE applied_operation; DROP TABLE save_revision; " +
                    $"ALTER TABLE material_document DROP COLUMN dates_json; PRAGMA user_version={version - 2}; " +
                    "UPDATE material_document SET date_text=$date; PRAGMA wal_checkpoint(TRUNCATE);";
                command.Parameters.AddWithValue("$date", legacy);
                command.ExecuteNonQuery();
            }
            SqliteConnection.ClearAllPools();
            byte[] before = File.ReadAllBytes(sourceFile);
            WorkspaceUpgrade.CreateUpgradedCopy(original.Root, copy.Root);
            var corrected = new MaterialDate(new(2024, 2, 8), DocumentDateMeaning.Registration, "08.02.2024", 1, "Дата регистрации 08.02.2024");
            using (var migrated = copy.OpenLibrary())
            {
                var material = Assert.Single(migrated.Load().Materials);
                var doc = Assert.Single(material.Documents);
                Assert.Equal(new MaterialDateValue(2024, 2, 9), doc.Dates.ValidFrom?.Value);
                doc.Dates = doc.Dates.WithDate(MaterialDateSlot.Document, corrected);
                migrated.Save(new([material], [], [], [], [], [], []));
            }
            using (var reopened = copy.OpenLibrary())
            {
                var doc = Assert.Single(Assert.Single(reopened.Load().Materials).Documents);
                Assert.Equal(corrected, doc.Dates.DocumentDate);
                Assert.Equal(new MaterialDateValue(2029, 2, 6), doc.Dates.ValidUntil?.Value);
                Assert.Equal(legacy, doc.Dates.LegacyOriginal);
                Assert.Equal("08.02.2024 (с 09.02.2024 по 06.02.2029)", doc.DateText);
            }
            Assert.Equal(before, File.ReadAllBytes(sourceFile));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }
}
