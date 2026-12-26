using System.Globalization;
using System.IO;
using System.Windows.Threading;
using DocSet.Application.Acts;
using DocSet.Desktop.ViewModels;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;

namespace DocSet.Desktop.Bench;

/// <summary>
/// Сценарий Фазы 1D в реальном окне (теми же моделями, что вызывает интерфейс), с перезапуском процесса между фазами:
/// <list type="number">
/// <item>1d-edit: новый объект → организации, люди, карточка объекта → карточка материала в общей библиотеке (защита от
/// дублей) с 6 документами и файлами → материал на объекте под своим названием → РД, 6 схем с файлами → АОСР
/// (РД в п. 2 / п. 6, 2 НТД, материал, схемы) → сохранение → комплект (DOCX + 2 реестра + файлы).</item>
/// <item>1d-verify: новый процесс → объект из «недавних» → все связи, названия, выбор документов на месте → повторная
/// генерация даёт те же входные хэши → граница 5/6 на месте → замеры.</item>
/// </list>
/// Данные вымышленные; снимки окна разделов — в папке screens рядом с отчётом.
/// </summary>
internal sealed partial class SliceBenchRunner
{
    private const string ObjectName1D = "Объект 1D — проверка";
    private const string CardName = "Труба гофрированная ДУ20";
    private const string ObjectMaterialName = "Труба гофр. д20";

    private string Marker1DPath => Path.Combine(options.Workspace, "phase1d-act.txt");

    private async Task Phase1DEditAsync()
    {
        string folder = Path.Combine(options.Workspace, ObjectName1D);

        // Чистая рабочая папка: карточки общей библиотеки прошлого прогона иначе срабатывают как «похожие».
        shell.CloseObjectCommand.Execute(null);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (string dir in new[] { folder, Path.Combine(options.Workspace, "_library") })
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        Add("Создание объекта (своя БД, копии шаблонов)", await Time(() => shell.CreateObject(ObjectName1D, "г. Тест, ул. Проверочная, д. 1")), folder);
        Check("Объект создан и открыт; данные в своей папке", Acts.Session?.Location.Folder == Path.GetFullPath(folder) && File.Exists(Path.Combine(folder, "object.docset")), folder);
        Check("Шаблоны АОСР и реестров скопированы в объект", Directory.GetFiles(Path.Combine(folder, "templates")).Length == 3, "templates");
        var data = Acts.Data!;
        var catalog = Acts.Session!.Catalog;

        // Справочники: организации и люди — общая библиотека; назначения — объект.
        var customer = data.Organizations.Add(new Organization { Name = "АО «Заказчик-Тест»", Requisites = "ОГРН 1000000000001, ИНН 7700000001" }).Item;
        var builder = data.Organizations.Add(new Organization { Name = "ООО «Строитель-Тест»", Requisites = "ОГРН 1000000000002, ИНН 7700000002" }).Item;
        var engineer = data.Persons.Add(new Person { FullName = "Тестов Тест Тестович", NrsNumber = "С-00-000000" }).Item;
        var foreman = data.Persons.Add(new Person { FullName = "Пробный Пётр Петрович" }).Item;
        var a1 = data.Assignments.Add(new PersonAssignment { PersonId = engineer.Id, OrganizationId = customer.Id, ObjectId = catalog.Site.Id, Position = "Инженер СК", AuthorityDocument = "Приказ № 1 от 01.01.2026", RoleHints = { SignatoryRole.CustomerSupervisor } }).Item;
        var a2 = data.Assignments.Add(new PersonAssignment { PersonId = foreman.Id, OrganizationId = builder.Id, ObjectId = catalog.Site.Id, Position = "Прораб", AuthorityDocument = "Приказ № 2 от 01.01.2026", RoleHints = { SignatoryRole.GeneralContractor } }).Item;

        shell.Section = ShellSection.Object;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var card = shell.Card!;
        card.Rebuild(); // организации добавлены после открытия карточки
        card.Customer = card.Organizations.First(o => o.Value == customer.Id);
        card.GeneralContractor = card.Organizations.First(o => o.Value == builder.Id);
        card.DefaultCopies = "4";
        card.DefaultSignatories.First(s => s.Title == SignatoryRoles.Title(SignatoryRole.CustomerSupervisor)).Selected =
            card.DefaultSignatories.First(s => s.Title == SignatoryRoles.Title(SignatoryRole.CustomerSupervisor)).Options.First(o => o.Value == a1.Id);
        card.DefaultSignatories.First(s => s.Title == SignatoryRoles.Title(SignatoryRole.GeneralContractor)).Selected =
            card.DefaultSignatories.First(s => s.Title == SignatoryRoles.Title(SignatoryRole.GeneralContractor)).Options.First(o => o.Value == a2.Id);
        await Shot("30-объект-карточка.png");

        // Материал: карточка общей библиотеки (повторное создание того же — показывает похожие), 6 общих документов с файлами.
        shell.Section = ShellSection.Materials;
        var materials = shell.Materials;
        materials.NewCardName = CardName;
        materials.NewCardManufacturer = "DKC";
        materials.CreateCardCommand.Execute(null);
        var om = Assert1D(catalog.ObjectMaterials.SingleOrDefault(), "материал объекта создан");
        var cardItem = catalog.Material(om.MaterialId)!;
        materials.NewCardName = CardName + " ";
        materials.NewCardManufacturer = "dkc";
        materials.CreateCardCommand.Execute(null);
        Check("Защита от дублей: при создании похожей карточки показаны существующие, вторая карточка не создана",
            materials.SimilarInfo.Contains(CardName, StringComparison.Ordinal) && catalog.Materials.Count(m => m.Name.StartsWith(CardName, StringComparison.Ordinal)) == 1, materials.SimilarInfo.Split('\n')[0]);
        data.ObjectMaterials.RowOf(om)!["DisplayName"] = ObjectMaterialName;

        string files = Path.Combine(options.Workspace, "исходные файлы");
        Directory.CreateDirectory(files);
        data.SelectCard(cardItem);
        string[] kinds = ["Паспорт", "Сертификат соответствия", "Декларация о соответствии", "Протокол испытаний", "Этикетка", "Письмо"];
        for (int i = 0; i < kinds.Length; i++)
        {
            var doc = data.CardDocuments.Add(new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = kinds[i], Number = "Т-" + (i + 1), DateText = "01.10.2026", SheetCount = 1 }).Item;
            if (i < 2)
            {
                string src = Path.Combine(files, $"{kinds[i]} DKC.pdf");
                File.WriteAllText(src, "файл " + kinds[i]);
                data.AttachFile(doc, src);
            }
        }

        await Shot("31-материалы-объекта.png");
        materials.IsLibraryMode = true;
        await Shot("32-общая-библиотека.png");
        materials.IsLibraryMode = false;

        // РД и схемы объекта.
        var rd1 = data.Design.Add(new DesignDocument { ObjectId = catalog.Site.Id, Section = "1D-ВК Внутренний водопровод", Sheets = "1-4", OrganizationText = "ООО «Проект-Тест», ГИП Тестов" }).Item;
        var rd2 = data.Design.Add(new DesignDocument { ObjectId = catalog.Site.Id, Section = "1D-КР Конструкции", Sheets = "7", OrganizationText = "ООО «Проект-Тест», ГИП Тестов" }).Item;
        var schemes = new List<SupportingDocument>();
        for (int i = 1; i <= 6; i++)
        {
            var row = data.Schemes.Editor.AddRow();
            row.Number = "1D-ИС-" + i;
            row.Title = "Прокладка трубы, участок " + i;
            row.DateText = "05.10.2026";
            string src = Path.Combine(files, $"Схема {i}.pdf");
            File.WriteAllText(src, "схема " + i);
            data.AttachFile(row.Document, src);
            schemes.Add(row.Document);
        }

        shell.Section = ShellSection.Design;
        await Shot("33-рд.png");
        shell.Section = ShellSection.Schemes;
        await Shot("34-схемы.png");
        shell.Section = ShellSection.Normative;
        await Shot("35-нтд.png");
        shell.Section = ShellSection.People;
        await Shot("36-люди.png");
        shell.Section = ShellSection.Organizations;
        await Shot("37-организации.png");

        // АОСР.
        shell.Section = ShellSection.Acts;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var act = Acts.Editor.AddRow();
        Select(act);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check("Новый акт: представители и экземпляры из карточки объекта", act.Act.Signatories.GetValueOrDefault(SignatoryRole.CustomerSupervisor) == a1.Id && act.Act.Copies == "4", "СК заказчика, Генподрядчик, экз.");
        act.NumberText = "1";
        act.WorkName = "Прокладка трубопровода водоснабжения";
        act.StartDateText = "01.10.2026";
        act.EndDateText = "05.10.2026";
        act.ActDateText = "06.10.2026";
        var editor = Acts.ActEditor!;
        editor.AddDesign(rd1.Id, inPoint2: true, inPoint6: false);
        editor.AddDesign(rd2.Id, inPoint2: false, inPoint6: true);
        editor.NormativePicker.SearchText = "СП 30";
        double ntdMs = await Time(() => editor.NormativePicker.SearchText = "СП 73");
        Add("Поиск НТД в общем справочнике («СП 73»)", ntdMs, $"найдено {editor.NormativePicker.Results.Count}");
        var ntd = catalog.NormativeDocuments.Where(n => n.Designation.StartsWith("СП 73", StringComparison.Ordinal) || n.Designation.StartsWith("СП 30", StringComparison.Ordinal)).Take(2).Select(n => n.Id).ToList();
        editor.AddNormatives(ntd);
        editor.AddMaterial(om.Id);
        foreach (var s in schemes)
        {
            editor.AddSupporting(s.Id);
        }

        Check("Предпросмотр: 6 документов → реестр материалов, 6 схем → реестр схем", editor.Preview.Registries.Count == 2, string.Join("; ", editor.Preview.Summary));
        Check("п. 6 = НТД + РД (только «в п. 6»)", editor.Preview.Point6.EndsWith(";1D-КР Конструкции, л.7", StringComparison.Ordinal) && editor.Preview.Point2 == "1D-ВК Внутренний водопровод, л.1-4, ООО «Проект-Тест», ГИП Тестов", editor.Preview.Point6);
        Add("Сохранение объекта (библиотека + объект)", await Time(() => Acts.Save()), Acts.StatusMessage);
        Check("Сохранено без ошибок", !Acts.HasUnsavedChanges, Acts.StatusMessage);
        await CaptureEditorTabsAsync1D();

        Add("Формирование комплекта (DOCX + 2 реестра + 8 файлов)", await Time(() => Acts.GenerateCurrent()), Acts.StatusMessage);
        var outcome = Acts.LastGeneration;
        Check("Комплект: DOCX, реестр материалов, реестр схем, 2 файла материала, 6 файлов схем",
            outcome is not null && outcome.Files.Count(f => f.Kind.StartsWith("Реестр", StringComparison.Ordinal)) == 2 && outcome.Files.Count(f => f.Kind == "Приложение") == 8,
            outcome is null ? Acts.StatusMessage : string.Join(", ", outcome.Files.Select(f => Path.GetFileName(f.FullPath))));
        File.WriteAllText(Marker1DPath, act.ActId.ToString("D", CultureInfo.InvariantCulture));
    }

    private async Task Phase1DVerifyAsync()
    {
        Add("Открытие последнего объекта после перезапуска", await Time(OpenLastObject), shell.CurrentObjectInfo.Replace('\n', ' '));
        var actId = Guid.Parse(File.ReadAllText(Marker1DPath));
        Check("Открыт объект из «недавних»", Acts.Session?.Catalog.Site.Name == ObjectName1D, Acts.Session?.Location.Folder ?? "—");
        var catalog = Acts.Session!.Catalog;
        var row = Acts.Editor.Rows.Single(r => r.ActId == actId);
        Add("Открытие АОСР в редакторе", await Time(() => Select(row)), row.FinalNumber);
        var act = row.Act;
        var om = catalog.ObjectMaterials.Single();
        Check("Материал: объектное название, карточка библиотеки не изменена", catalog.ObjectNameOf(om) == ObjectMaterialName && catalog.Material(om.MaterialId)!.Name == CardName, ObjectMaterialName);
        Check("Выбранные документы материала (6) на месте", act.Materials.Single().DocumentIds.Count == 6, "общие документы карточки");
        Check("РД: одна в п. 2, другая в п. 6; порядок сохранён", act.DesignRefs.Select(r => (r.InPoint2, r.InPoint6)).SequenceEqual([(true, false), (false, true)]), "act_design_document");
        Check("НТД (2) и схемы (6) на месте, порядок сохранён", act.NormativeRefs.Count == 2 && act.SupportingDocumentIds.Count == 6
            && act.SupportingDocumentIds.Select(id => catalog.SupportingDocument(id)!.Number).SequenceEqual(Enumerable.Range(1, 6).Select(i => "1D-ИС-" + i)), "п. 4 / п. 6");
        Check("Представители из карточки объекта на месте", act.Signatories.Count >= 2, string.Join(", ", act.Signatories.Keys));

        var before = Acts.Session.Repository.LoadGeneratedArtifacts(actId);
        Add("Повторное формирование после перезапуска", await Time(() => Acts.GenerateCurrent()), Acts.StatusMessage);
        var after = Acts.Session.Repository.LoadGeneratedArtifacts(actId);
        bool sameInputs = new[] { ActTypes.Aosr, GeneratedArtifact.KindMaterialRegistry, GeneratedArtifact.KindSupportingRegistry }.All(kind =>
            before.LastOrDefault(a => a.DocumentKind == kind)?.InputHash is { } h && after.Last(a => a.DocumentKind == kind).InputHash == h);
        Check("Повторная генерация — семантически тот же результат (входные хэши DOCX и обоих реестров совпали)", sameInputs, $"записей GeneratedArtifact: {after.Count}");

        // Граница 5/6 в окне: снять один документ — реестра материалов нет, вернуть — есть.
        var editor = Acts.ActEditor!;
        var item = editor.Materials.Single();
        item.Documents[^1].IsIncluded = false;
        bool five = editor.Preview.Registries.Count == 1 && editor.Preview.Point3.StartsWith(ObjectMaterialName + " — Паспорт", StringComparison.Ordinal);
        item.Documents[^1].IsIncluded = true;
        bool six = editor.Preview.Point3 == AosrRegistries.MaterialsTitle;
        Check("Граница: 5 документов → в п. 3, 6 → ссылка на реестр", five && six, editor.Preview.Point3);
        Acts.Save();

        shell.Section = ShellSection.Materials;
        double materialsMs = await Time(() => shell.Materials.OnShown());
        Add("Открытие раздела «Материалы»", materialsMs, $"материалов объекта {catalog.ObjectMaterials.Count}, карточек библиотеки {catalog.Materials.Count}");
        shell.Section = ShellSection.Normative;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Add("Сохранение без изменений", await Time(() => Acts.Save()), Acts.StatusMessage);
        Check("Общая библиотека: одна карточка материала, НТД legacy доступна", catalog.Materials.Count(m => m.Name == CardName) == 1 && catalog.NormativeDocuments.Count >= 280,
            $"НТД: {catalog.NormativeDocuments.Count}");
        shell.Section = ShellSection.Acts;
        await Shot("40-после-перезапуска.png");
    }

    private async Task CaptureEditorTabsAsync1D()
    {
        var tabs = Views.ExcelGridController.FindVisualChildren<System.Windows.Controls.TabControl>(window.ActsView).FirstOrDefault();
        if (tabs is null)
        {
            return;
        }

        for (int i = 0; i < tabs.Items.Count; i++)
        {
            tabs.SelectedIndex = i;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            string header = ((System.Windows.Controls.TabItem)tabs.Items[i]).Header?.ToString() ?? i.ToString(CultureInfo.InvariantCulture);
            SaveWindowPng(Path.Combine(ScreensFolder, $"5{i}-акт-{header.Replace('.', '_')}.png"));
        }

        tabs.SelectedIndex = 0;
    }

    private async Task Shot(string file)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        SaveWindowPng(Path.Combine(ScreensFolder, file));
    }

    private T Assert1D<T>(T? value, string what)
        where T : class
    {
        Check(what, value is not null, string.Empty);
        return value ?? throw new InvalidOperationException("Не выполнено: " + what);
    }
}
