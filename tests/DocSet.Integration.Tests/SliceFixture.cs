using System.Security.Cryptography;
using DocSet.Application.Objects;
using DocSet.Documents.LegacyPoc;
using DocSet.Infrastructure.Workspace;

namespace DocSet.Integration.Tests;

/// <summary>
/// Временная рабочая область (вне репозитория) с объектом, засеянным из Golden Case case-001.
/// Golden Case и оригинальный шаблон только читаются; их SHA-256 проверяется до и после.
/// </summary>
public sealed class SliceFixture : IDisposable
{
    public SliceFixture()
    {
        Files = GoldenCaseFiles.Locate();
        Root = Path.Combine(Path.GetTempPath(), "docset-1c-tests-" + Guid.NewGuid().ToString("N"));
        Workspace = new FileSystemObjectWorkspace(Root);
        ProtectedHashes = new[] { Files.TemplatePath, Files.WorkbookPath }
            .Concat(Directory.GetFiles(Files.ExpectedDirectory, "*.docx"))
            .ToDictionary(f => f, Sha256);
        (Location, Import) = GoldenCaseSeeder.Seed(Workspace, Files);
    }

    public GoldenCaseFiles Files { get; }

    public string Root { get; }

    public FileSystemObjectWorkspace Workspace { get; }

    public ObjectLocation Location { get; }

    public GoldenCaseImport Import { get; }

    public IReadOnlyDictionary<string, string> ProtectedHashes { get; }

    /// <summary>Отдельный объект для теста, который меняет данные (общий засеянный объект не трогаем).</summary>
    public ObjectLocation SeedCopy(string name) => GoldenCaseSeeder.Seed(Workspace, Files, name).Location;

    public static string Sha256(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

[CollectionDefinition(Name)]
public sealed class SliceCollection : ICollectionFixture<SliceFixture>
{
    public const string Name = "slice";
}
