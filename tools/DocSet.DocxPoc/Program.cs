using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DocSet.Documents.Aosr;
using DocSet.Documents.Diagnostics;
using DocSet.Documents.LegacyPoc;

// Фаза 1B — POC генерации АОСР без Word.
// Использование: DocSet.DocxPoc [--act 43] [--runs 10]
// Отчёт без персональных данных: artifacts\phase-1b\report.md; подробные отличия (с данными акта) — artifacts\phase-1b\diff-*.txt.

int act = 43;
int runs = 10;
for (int i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--act")
    {
        act = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
    }
    else if (args[i] == "--runs")
    {
        runs = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
    }
}

var files = GoldenCaseFiles.Locate(Environment.CurrentDirectory);
string outRoot = Path.Combine(files.RepositoryRoot, "artifacts", "phase-1b");
string runsDir = Path.Combine(outRoot, "runs");
string visualDir = Path.Combine(outRoot, "visual");
if (Directory.Exists(runsDir))
{
    Directory.Delete(runsDir, recursive: true);
}

Directory.CreateDirectory(runsDir);
Directory.CreateDirectory(visualDir);

var report = new StringBuilder();
void Line(string s = "")
{
    report.AppendLine(s);
    Console.WriteLine(s);
}

string F(double ms) => ms.ToString("0.0", CultureInfo.InvariantCulture);

var protectedFiles = new[] { files.TemplatePath, files.WorkbookPath }
    .Concat(Directory.GetFiles(files.ExpectedDirectory, "*.docx"))
    .ToDictionary(f => f, Sha256);

Line("# Фаза 1B — прогон POC генерации АОСР (Open XML, без Word)");
Line();
Line($"- Дата: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
Line($"- .NET: {Environment.Version}, ОС: {Environment.OSVersion}, процессоров: {Environment.ProcessorCount}");
Line($"- Шаблон: legacy/templates/[Шаблоны]/{Path.GetFileName(files.TemplatePath)}, SHA-256 {protectedFiles[files.TemplatePath][..16]}…");
Line($"- Книга Golden Case: {Path.GetFileName(files.WorkbookPath)}");
Line($"- Word: не запускается (процессов WINWORD до прогона: {WordProcesses()})");
Line();

// 1. Извлечение данных акта
var sw = Stopwatch.StartNew();
var data = GoldenCaseAosrExtractor.Extract(files.WorkbookPath, act);
double extractMs = sw.Elapsed.TotalMilliseconds;
string expectedPath = files.ExpectedDocx(data.ActNumber);
Line($"## Акт id {act}: «{data.ActNumber}»");
Line();
Line($"- Эталон: {Path.GetFileName(expectedPath)}");
Line($"- Извлечение из книги (POC, не входит в генерацию): {F(extractMs)} мс");
Line($"- Подписантов: {data.Signatories.Count}, приложений: {data.Attachments.Count}, удаляемых пустых блоков: {AosrBookmarkMap.Build(data).RemoveTablesContainingBookmarks.Count / 2}");
Line();

// 2. Прогрев + N прогонов
string warm = Path.Combine(runsDir, "warmup.docx");
var warmResult = AosrDocxGenerator.Generate(files.TemplatePath, data, warm);
Line($"Прогрев (первый запуск, с JIT): чтение {F(warmResult.Timings.ReadTemplateMs)} / заполнение {F(warmResult.Timings.FillMs)} / сохранение {F(warmResult.Timings.SaveMs)} / всего {F(warmResult.Timings.TotalMs)} мс");
Line();

var reference = DocxSnapshot.Load(warm);
var timings = new List<GenerationTimings>();
var handles = new List<int>();
int unstable = 0, templateChanged = 0, templateLocked = 0;
Line("| Прогон | Чтение, мс | Заполнение, мс | Сохранение, мс | Всего, мс | Шаблон не изменён | Шаблон не заблокирован | Результат = прогон 0 | Handles |");
Line("|---|---|---|---|---|---|---|---|---|");
for (int r = 1; r <= runs; r++)
{
    string output = Path.Combine(runsDir, $"run-{r:00}.docx");
    var result = AosrDocxGenerator.Generate(files.TemplatePath, data, output);
    timings.Add(result.Timings);

    bool same = Sha256(files.TemplatePath) == protectedFiles[files.TemplatePath];
    bool unlocked = CanOpenExclusive(files.TemplatePath);
    var snap = DocxSnapshot.Load(output);
    bool equal = DocxComparer.CompareContent(reference, snap).Count == 0
                 && DocxComparer.CompareStructure(reference, snap).Count == 0
                 && DocxComparer.CompareNormalizedXml(reference, snap).Count == 0;
    GC.Collect();
    GC.WaitForPendingFinalizers();
    int handleCount = Process.GetCurrentProcess().HandleCount;
    handles.Add(handleCount);
    unstable += equal ? 0 : 1;
    templateChanged += same ? 0 : 1;
    templateLocked += unlocked ? 0 : 1;
    Line($"| {r} | {F(result.Timings.ReadTemplateMs)} | {F(result.Timings.FillMs)} | {F(result.Timings.SaveMs)} | {F(result.Timings.TotalMs)} | {Yes(same)} | {Yes(unlocked)} | {Yes(equal)} | {handleCount} |");
}

Line();
Line($"Итого {runs} прогонов: среднее {F(timings.Average(t => t.TotalMs))} мс, медиана {F(Median(timings.Select(t => t.TotalMs)))} мс, макс {F(timings.Max(t => t.TotalMs))} мс; " +
     $"нестабильных результатов: {unstable}; изменений шаблона: {templateChanged}; блокировок шаблона: {templateLocked}; " +
     $"handles: {handles.First()} → {handles.Last()}");
Line();

// 3. Валидация
var tplValidation = DocxValidation.Validate(files.TemplatePath);
var genValidation = DocxValidation.Validate(Path.Combine(runsDir, "run-01.docx"));
var expValidation = DocxValidation.Validate(expectedPath);
var newErrors = genValidation.Keys.Except(tplValidation.Keys).ToList();
Line("## Валидация Open XML SDK (OpenXmlValidator, Office 2019)");
Line();
Line($"- Шаблон: {tplValidation.ErrorCount} ошибок схемы; эталон legacy: {expValidation.ErrorCount}; результат POC: {genValidation.ErrorCount}; новых видов ошибок относительно шаблона: {newErrors.Count}");
foreach (string e in tplValidation.Errors.Concat(genValidation.Errors).Distinct().Take(20))
{
    Line($"  - `{e}`");
}

Line();

// 4. Сравнение с эталоном для выбранного акта
Line("## Сравнение с эталоном legacy");
Line();
Line("| Акт | Уровень 1: текст | Уровень 2: структура | Нормализованный XML (body, footers, styles, numbering) |");
Line("|---|---|---|---|");
var diffLog = new StringBuilder();
string chosenSummary = string.Empty;
foreach (int id in new[] { 35, 36, 43, 45 })
{
    var d = id == act ? data : GoldenCaseAosrExtractor.Extract(files.WorkbookPath, id);
    string generated = id == act ? Path.Combine(runsDir, "run-01.docx") : Path.Combine(runsDir, $"act-{id}.docx");
    if (id != act)
    {
        AosrDocxGenerator.Generate(files.TemplatePath, d, generated);
    }

    string exp = files.ExpectedDocx(d.ActNumber);
    var e = DocxSnapshot.Load(exp);
    var a = DocxSnapshot.Load(generated);
    var c = DocxComparer.CompareContent(e, a);
    var s = DocxComparer.CompareStructure(e, a);
    var x = DocxComparer.CompareNormalizedXml(e, a);
    Line($"| id {id} «{d.ActNumber}»{(id == act ? " (выбранный)" : string.Empty)} | {Diff(c.Count)} | {Diff(s.Count)} | {Diff(x.Count)} |");
    diffLog.AppendLine($"=== act {id} ===");
    foreach (var item in c.Concat(s).Concat(x))
    {
        diffLog.AppendLine($"[{item.Level}] {item.What}\n  legacy: {item.Expected}\n  poc:    {item.Actual}");
    }

    if (id == act)
    {
        chosenSummary = $"Выбранный акт: таблиц {a.Tables.Count} (эталон {e.Tables.Count}), абзацев {a.Paragraphs} ({e.Paragraphs}), " +
                        $"строк текста {a.TextLines.Count} ({e.TextLines.Count}), разрывов страниц {a.PageBreaks} ({e.PageBreaks}), " +
                        $"объединений ячеек {a.Tables.Sum(t => t.GridSpans)} ({e.Tables.Sum(t => t.GridSpans)}), секций {a.Sections.Count} ({e.Sections.Count}), " +
                        $"колонтитулов {a.HeaderFooterTexts.Count} ({e.HeaderFooterTexts.Count}), изображений {a.Images} ({e.Images}), закладок {a.Bookmarks.Count} ({e.Bookmarks.Count})";
        File.Copy(exp, Path.Combine(visualDir, $"legacy-{id}.docx"), overwrite: true);
        File.Copy(generated, Path.Combine(visualDir, $"docset-{id}.docx"), overwrite: true);
    }
}

File.WriteAllText(Path.Combine(outRoot, "diff-details.txt"), diffLog.ToString());
Line();
Line(chosenSummary);
Line();

// 5. Пустые значения
var empty = new AosrDocumentData
{
    ActNumber = string.Empty,
    ObjectName = string.Empty,
    ObjectAddress = string.Empty,
    Customer = new OrganizationInfo(string.Empty, string.Empty),
    GeneralContractor = new OrganizationInfo(string.Empty, string.Empty),
    Designer = new OrganizationInfo(string.Empty, string.Empty),
    WorkName = string.Empty,
};
string emptyPath = Path.Combine(visualDir, "docset-empty.docx");
var emptyResult = AosrDocxGenerator.Generate(files.TemplatePath, empty, emptyPath);
var emptySnap = DocxSnapshot.Load(emptyPath);
var leftovers = DocxSnapshot.Load(files.TemplatePath).Bookmarks
    .Where(b => b is not "_Hlk80713493" and not "приложения")
    // Целым словом: «экз» входит в постоянный текст шаблона «экземплярах».
    .Where(b => Regex.IsMatch(emptySnap.AllText, $@"(?<!\w){Regex.Escape(b)}(?!\w)"))
    .ToList();
Line("## Пустые значения");
Line();
Line($"- Заполнено закладок: {emptyResult.Report.FilledBookmarks.Count}, не найдено: {emptyResult.Report.MissingBookmarks.Count}, удалено таблиц-блоков: {emptyResult.Report.RemovedTables.Count}, " +
     $"осталось закладок: {string.Join(", ", emptyResult.Report.RemainingBookmarks)}; текст-заглушек в результате: {leftovers.Count}");
Line();

// 6. Защищённые файлы
var changed = protectedFiles.Where(p => Sha256(p.Key) != p.Value).Select(p => Path.GetFileName(p.Key)).ToList();
Line("## Неизменность legacy");
Line();
Line($"- Проверено файлов (шаблон, книга, эталоны DOCX): {protectedFiles.Count}; изменено: {changed.Count}{(changed.Count > 0 ? " — " + string.Join(", ", changed) : string.Empty)}");
Line($"- Процессов WINWORD после прогона: {WordProcesses()}");
File.WriteAllText(Path.Combine(outRoot, "report.md"), report.ToString());
return changed.Count == 0 && unstable == 0 && templateLocked == 0 ? 0 : 1;

static string Sha256(string path)
{
    using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    return Convert.ToHexString(SHA256.HashData(s));
}

static bool CanOpenExclusive(string path)
{
    try
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        return true;
    }
    catch (IOException)
    {
        return false;
    }
}

static int WordProcesses() => Process.GetProcessesByName("WINWORD").Length;

static string Yes(bool b) => b ? "да" : "НЕТ";

static string Diff(int n) => n == 0 ? "совпадает" : $"{n} отличий";

static double Median(IEnumerable<double> values)
{
    var v = values.OrderBy(x => x).ToList();
    return v.Count % 2 == 1 ? v[v.Count / 2] : (v[(v.Count / 2) - 1] + v[v.Count / 2]) / 2;
}
