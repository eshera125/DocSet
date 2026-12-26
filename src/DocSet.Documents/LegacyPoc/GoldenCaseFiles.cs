namespace DocSet.Documents.LegacyPoc;

/// <summary>Пути к файлам Golden Case case-001 в репозитории (только чтение).</summary>
public sealed class GoldenCaseFiles
{
    private GoldenCaseFiles(string root)
    {
        RepositoryRoot = root;
        CaseDirectory = Path.Combine(root, "legacy", "golden", "case-001");
        TemplatesDirectory = Path.Combine(root, "legacy", "templates", "[Шаблоны]");
        TemplatePath = Path.Combine(TemplatesDirectory, "АОСР.docx");
        WorkbookPath = Directory.GetFiles(Path.Combine(CaseDirectory, "source"), "*.xlsm").Single();
        ExpectedDirectory = Path.Combine(CaseDirectory, "expected");
    }

    public string RepositoryRoot { get; }

    public string CaseDirectory { get; }

    /// <summary>Шаблон, которым legacy сформировал эталонные акты (АОСР.docx, проверено по структуре).</summary>
    public string TemplatePath { get; }

    /// <summary>Папка шаблонов legacy «[Шаблоны]» (АОСР.docx, Приложения_материалы.xlsx, Приложения_сх_протоколы.xlsx…).</summary>
    public string TemplatesDirectory { get; }

    public string WorkbookPath { get; }

    public string ExpectedDirectory { get; }

    /// <summary>Ищет корень репозитория (папку с DocSet.sln) вверх от указанной папки.</summary>
    public static GoldenCaseFiles Locate(string? startDirectory = null)
    {
        var dir = new DirectoryInfo(startDirectory ?? AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DocSet.sln")))
        {
            dir = dir.Parent;
        }

        return dir is null
            ? throw new DirectoryNotFoundException("Не найден корень репозитория (DocSet.sln)")
            : new GoldenCaseFiles(dir.FullName);
    }

    /// <summary>Эталонный DOCX legacy для акта: имя файла «NNN_АОСР {номер}_{начало наименования}.docx».</summary>
    public string ExpectedDocx(string actNumber)
        => Directory.GetFiles(ExpectedDirectory, "*.docx")
               .SingleOrDefault(f => Path.GetFileName(f).Contains("_АОСР " + actNumber + "_", StringComparison.Ordinal))
           ?? throw new FileNotFoundException($"Нет эталонного DOCX для акта «{actNumber}»");
}
