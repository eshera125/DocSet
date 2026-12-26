using System.Security.Cryptography;
using DocSet.Documents.Aosr;
using DocSet.Documents.LegacyPoc;

namespace DocSet.Documents.Tests;

/// <summary>Golden Case, извлечённые данные и временная папка для результатов (не внутри legacy).</summary>
public sealed class GoldenFixture : IDisposable
{
    public const int ChosenActId = 43;

    private readonly Dictionary<int, AosrDocumentData> _data = [];

    public GoldenFixture()
    {
        Files = GoldenCaseFiles.Locate();
        OutputDirectory = Path.Combine(Path.GetTempPath(), "docset-1b-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(OutputDirectory);
        TemplateHashBefore = Sha256(Files.TemplatePath);
    }

    public GoldenCaseFiles Files { get; }

    public string OutputDirectory { get; }

    public string TemplateHashBefore { get; }

    public AosrDocumentData Data(int actId)
    {
        lock (_data)
        {
            if (!_data.TryGetValue(actId, out var d))
            {
                d = GoldenCaseAosrExtractor.Extract(Files.WorkbookPath, actId);
                _data[actId] = d;
            }

            return d;
        }
    }

    public string Generate(int actId, string? name = null)
    {
        string path = Path.Combine(OutputDirectory, (name ?? $"act-{actId}") + "-" + Guid.NewGuid().ToString("N")[..8] + ".docx");
        AosrDocxGenerator.Generate(Files.TemplatePath, Data(actId), path);
        return path;
    }

    public static string Sha256(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(OutputDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

[CollectionDefinition(Name)]
public sealed class GoldenCollection : ICollectionFixture<GoldenFixture>
{
    public const string Name = "golden";
}
