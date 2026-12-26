using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.People;

namespace DocSet.Desktop.Bench;

/// <summary>
/// Стабилизация 1D: ручной сценарий владельца (23 шага) в реальном окне через те же команды и модели, что кнопки,
/// с реальными таблицами (выбор строк — через DataGrid), перезапуском процесса и снимками окна, в том числе
/// в половине экрана Full HD со свёрнутой левой панелью. Данные вымышленные.
/// </summary>
internal sealed partial class SliceBenchRunner
{
    private const string SmokeObject = "Объект стабилизации 1D";
    private string SmokeMarker => Path.Combine(options.Workspace, "smoke-act.txt");

    private async Task SmokeEditAsync()
    {
        // Чистая рабочая папка: общая библиотека прошлого прогона не должна влиять на сценарий.
        shell.CloseObjectCommand.Execute(null);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (string dir in new[] { Path.Combine(options.Workspace, SmokeObject), Path.Combine(options.Workspace, "_library") })
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        // 1. Новый объект.
        shell.CreateObject(SmokeObject, "г. Тест, ул. Проверочная, д. 2");
        await Idle();
        Check("1. Объект создан, открыта карточка объекта", Acts.Session is not null && shell.Section == ShellSection.Object, shell.SectionName);
        var card = shell.Card!;
        var data = Acts.Data!;

        // 2. Организации — прямо из карточки объекта (кнопка «+ Организация»).
        var customer = card.AddOrganization("АО «Заказчик-1D»", "ОГРН 1000000000011, ИНН 7700000011, г. Тест", "Customer");
        var builder = card.AddOrganization("ООО «Строитель-1D»", "ОГРН 1000000000012, ИНН 7700000012", "GeneralContractor");
        await Idle();
        Check("2. Организации созданы из карточки объекта и сразу выбраны", Acts.Session!.Catalog.Site.CustomerId == customer.Id && card.GeneralContractor?.Value == builder.Id, card.GeneralContractor?.Text ?? "—");
        card.DefaultSuffix = "ЭОМ";
        card.Mask[0].Field = Domain.Objects.ActNumberFields.Suffix;
        card.Mask[1].Literal = "-";
        card.Mask[1].Field = Domain.Objects.ActNumberFields.Number;
        card.RequisitesRoles.First(r => r.Role == SignatoryRole.CustomerSupervisor).IsOn = true;
        await Shot("60-объект-карточка.png");
        Check("13*. Пример номера в карточке объекта", card.NumberPreview.Contains("ЭОМ-1", StringComparison.Ordinal), card.NumberPreview);

        // 3–4. Человек (раздел «Люди», таблица) и назначение: пустое → выбор человека → организация и должность из карточки.
        shell.Section = ShellSection.People;
        await Idle();
        var people = shell.People!;
        people.Persons.AddRowCommand.Execute(null);
        var personRow = people.Persons.Table.RowOf(people.Persons.Current!)!;
        personRow["FullName"] = "Тестов Тест Тестович";
        personRow["Nrs"] = "С-00-000001";
        personRow["CurrentOrganization"] = "АО «Заказчик-1D»";
        personRow["CurrentPosition"] = "Инженер строительного контроля";
        people.Assignments.AddRowCommand.Execute(null);
        var assignmentRow = people.Assignments.Table.RowOf(people.Assignments.Current!)!;
        bool emptyFirst = assignmentRow["Person"].Length == 0 && assignmentRow.Item.OrganizationId == Guid.Empty && assignmentRow.HasErrors;
        string emptyInfo = $"новое: ФИО «{assignmentRow["Person"]}», ошибок {assignmentRow.Errors.Count}, строк назначений {people.Assignments.Table.Rows.Count}";
        assignmentRow["Person"] = "Тестов Тест Тестович";
        assignmentRow["Authority"] = "Приказ № 7 от 01.10.2026";
        assignmentRow["Roles"] = "СК Заказчика";
        await Shot("61-люди-назначение.png");
        Check("3–4. Назначение: сначала пустое (без случайного человека), затем организация и должность из карточки человека",
            emptyFirst && assignmentRow.Item.OrganizationId == customer.Id && assignmentRow.Item.Position == "Инженер строительного контроля", emptyInfo + " → " + assignmentRow["Organization"] + " / " + assignmentRow["Position"] + $" | org={assignmentRow.Item.OrganizationId == customer.Id}; pos=«{assignmentRow.Item.Position}»; empty={emptyFirst}");
        var foreman = card.AddRepresentative(SignatoryRole.GeneralContractor, new RepresentativeRequest("Пробный Пётр Петрович", string.Empty, builder.Name, "Прораб", "Приказ № 8 от 01.10.2026"));
        card.DefaultSignatories.First(s => s.Role == SignatoryRole.CustomerSupervisor).Selected =
            card.DefaultSignatories.First(s => s.Role == SignatoryRole.CustomerSupervisor).Options.First(o => o.Value == assignmentRow.Item.Id);

        // 5–8. Материалы: карточка общей библиотеки → добавить на объект → объектное название → документ партии → A → B → A.
        shell.Section = ShellSection.Materials;
        await Idle();
        var m = shell.Materials;
        m.IsLibraryMode = true;
        foreach (string name in new[] { "Труба гофрированная ДУ20 DKC", "Кабель ВВГнг-LS 3х2,5" })
        {
            m.NewCardName = name;
            m.CreateCardCommand.Execute(null);
        }

        m.IsLibraryMode = false;
        await Idle();
        foreach (string name in new[] { "Труба гофрированная ДУ20 DKC", "Кабель ВВГнг-LS 3х2,5" })
        {
            m.SelectedCandidate = m.Candidates.First(c => c.Text == name);
            m.AddFromLibraryCommand.Execute(null);
        }

        await Idle();
        var grids = ExcelGridController.FindVisualChildren<RecordGridView>(window).ToList();
        var matGrid = grids.First(g => ReferenceEquals(g.DataContext, m.ObjectMaterials));
        var rowA = m.ObjectMaterials!.Table.Rows.First(r => r.Item.DisplayName.StartsWith("Труба", StringComparison.Ordinal));
        var rowB = m.ObjectMaterials.Table.Rows.First(r => r.Item.DisplayName.StartsWith("Кабель", StringComparison.Ordinal));
        Check("5. Материалы добавлены из общей библиотеки; 12. название на объекте = каноническое", rowA["DisplayName"] == "Труба гофрированная ДУ20 DKC", rowA["DisplayName"]);
        rowA["DisplayName"] = "Труба гофр. д20";
        var cardA = data.CardOf(rowA.Item)!;
        Check("6. Объектное название изменено, каноническое — нет", data.Catalog.ObjectNameOf(rowA.Item) == "Труба гофр. д20" && cardA.Name == "Труба гофрированная ДУ20 DKC", cardA.Name);

        matGrid.Table.FocusCell(rowA, "DisplayName");
        await Idle();
        m.ObjectDocuments!.AddRowCommand.Execute(null);
        await Idle();
        var docRow = m.ObjectDocuments.Table.Rows.Single();
        docRow["Kind"] = "Паспорт партии";
        docRow["Number"] = "П-77";
        docRow["Date"] = "02.10.2026";
        string files = Path.Combine(options.Workspace, "исходные файлы");
        Directory.CreateDirectory(files);
        string pdf = Path.Combine(files, "Паспорт партии П-77.pdf");
        File.WriteAllText(pdf, "паспорт партии");
        data.AttachFile(docRow.Item, pdf);
        m.ConfirmAction = _ => true;
        m.AddSharedDocumentCommand.Execute(null);
        var shared = m.CardDocuments!.Table.Rows.Last();
        shared["Kind"] = "Сертификат соответствия";
        shared["Number"] = "С-1D";
        shared["Date"] = "01.01.2026 по 31.12.2028";
        await Shot("62-общая-карточка-документ.png");
        m.IsLibraryMode = false;
        await Idle();
        matGrid = ExcelGridController.FindVisualChildren<RecordGridView>(window).First(g => ReferenceEquals(g.DataContext, m.ObjectMaterials));
        matGrid.Table.FocusCell(rowA, "DisplayName");
        await Idle();
        Check("7. Документ объекта/партии и общий документ видны у материала", m.ObjectDocuments.Table.Rows.Count == 2, string.Join("; ", m.ObjectDocuments.Table.Rows.Select(r => r["Scope"] + ":" + r["Number"])));
        matGrid.Table.FocusCell(rowB, "DisplayName");
        await Idle();
        int bDocs = m.ObjectDocuments.Table.Rows.Count;
        matGrid.Table.FocusCell(rowA, "DisplayName");
        await Idle();
        Check("8. A → B → A: документы материала на месте", bDocs == 0 && m.ObjectDocuments.Table.Rows.Count == 2 && m.ObjectDocuments.Table.Rows.Any(r => r["Number"] == "П-77"),
            $"B: {bDocs}; A: {m.ObjectDocuments.Table.Rows.Count}");
        await Shot("63-материалы-объекта.png");

        // 9. Сохранить.
        Check("9. Сохранено", Acts.Save(), Acts.StatusMessage);

        // РД и схемы объекта (для шагов 14 и 17).
        var rd = data.Design.Add(new DesignDocument { ObjectId = data.Catalog.Site.Id, Code = "1D-ЭОМ", Section = "Электроснабжение", Sheets = "1-4", Revision = "Изм. 0", IssueDate = "01.09.2026", OrganizationText = "ООО «Проект-1D»" }).Item;
        string rdPdf = Path.Combine(files, "1D-ЭОМ.pdf");
        File.WriteAllText(rdPdf, "РД");
        data.AttachFile(rd, rdPdf);
        var scheme = data.Schemes.Editor.AddRow();
        scheme.Number = "1D-ИС-1";
        scheme.Title = "Прокладка трубы";
        scheme.DateText = "05.10.2026";
        shell.Section = ShellSection.Design;
        await Shot("64-рд.png");

        // 10–11. Новый АОСР — кнопкой «Акт»: выбран и открыт в редакторе.
        shell.Section = ShellSection.Acts;
        await Idle();
        Acts.AddRowCommand.Execute(null);
        await Idle();
        var act = Acts.CurrentRow;
        Check("10–11. Новый АОСР создан кнопкой и сразу выбран в редакторе", act is not null && Acts.ActEditor?.Row == act && Acts.ActEditor.HasAct, Acts.ActEditor?.Title ?? "—");
        if (act is null)
        {
            return;
        }

        var editor = Acts.ActEditor!;

        // 12. Основное (через поля редактора).
        editor.Row!.WorkName = "Прокладка гофрированной трубы для кабеля освещения";
        editor.Row.StartDateText = "01.10.2026";
        editor.Row.EndDateText = "05.10.2026";
        editor.Row.ActDateText = "06.10.2026";
        editor.NextWorks = "Прокладка кабеля";
        Check("12. Номер и суффикс нового акта", act.FinalNumber == "ЭОМ-1" && act.Suffix == "ЭОМ", act.FinalNumber);

        // 13. Подписанты: из карточки объекта подставлены оба представителя.
        Check("13. Подписанты подставлены из карточки объекта", act.Act.Signatories.GetValueOrDefault(SignatoryRole.CustomerSupervisor) == assignmentRow.Item.Id
                                                               && act.Act.Signatories.GetValueOrDefault(SignatoryRole.GeneralContractor) == foreman.Id, string.Join(", ", act.Act.Signatories.Keys));

        // 14–17. РД, материалы, п. 6, схемы.
        editor.AddDesign(rd.Id, inPoint2: true, inPoint6: true);
        editor.AddMaterial(rowA.Item.Id);
        editor.AddNormatives(data.Catalog.NormativeDocuments.Where(n => n.Designation.StartsWith("СП 76", StringComparison.Ordinal)).Take(1).Select(n => n.Id));
        editor.AddNormativeText("Проект производства работ");
        editor.AddSupporting(scheme.Document.Id);
        Check("14–17. РД, материал (2 документа), п. 6, схема — в акте", act.Act.DesignRefs.Count == 1 && act.Act.Materials.Single().DocumentIds.Count == 2
                                                                         && act.Act.NormativeRefs.Count >= 1 && act.Act.SupportingDocumentIds.Count == 1, string.Join(" · ", editor.Preview.Summary.Take(5)));

        // 18. Сохранить.
        Check("18. Сохранено", Acts.Save(), Acts.StatusMessage);
        await CaptureEditorTabsAsync("7");
        File.WriteAllText(SmokeMarker, act.ActId.ToString("D", CultureInfo.InvariantCulture));

        // Половина экрана Full HD со свёрнутой левой панелью.
        double width = window.Width;
        var state = window.WindowState;
        window.WindowState = WindowState.Normal;
        window.Width = 960;
        window.Height = 1000;
        shell.IsSidebarCollapsed = true;
        await Idle();
        await Shot("80-половина-экрана-акты.png");
        double contentWidth = window.ActsView.ActualWidth;
        shell.Section = ShellSection.Materials;
        await Shot("81-половина-экрана-материалы.png");
        shell.Section = ShellSection.Object;
        await Shot("82-половина-экрана-объект.png");
        shell.IsSidebarCollapsed = false;
        await Idle();
        shell.Section = ShellSection.Acts;
        await Idle();
        double expandedWidth = window.ActsView.ActualWidth;
        Check("Половина экрана: свёрнутая панель отдаёт место рабочей области", contentWidth > expandedWidth + 120, $"{contentWidth:0} против {expandedWidth:0} DIP");
        window.Width = width;
        window.WindowState = state;
        await Shot("83-панель-развёрнута.png");
    }

    private async Task SmokeVerifyAsync()
    {
        // 19–22. Новый процесс: открыть тот же объект и АОСР, проверить данные.
        OpenLastObject();
        await Idle();
        Check("20. Открыт объект из «недавних»", Acts.Session?.Catalog.Site.Name == SmokeObject, Acts.Session?.Location.Folder ?? "—");
        var actId = Guid.Parse(File.ReadAllText(SmokeMarker));
        shell.Section = ShellSection.Acts;
        await Idle();
        var row = Acts.Editor.Rows.Single(r => r.ActId == actId);
        window.ActsView.SelectRow(row);
        await Idle();
        var act = row.Act;
        var catalog = Acts.Session!.Catalog;
        Check("21. Тот же АОСР открыт в редакторе", Acts.ActEditor?.Row == row, row.FinalNumber);
        var om = catalog.ObjectMaterials.Single(x => x.Id == act.Materials.Single().ObjectMaterialId);
        Check("22. Данные на месте: основное, подписанты, РД, материал и документы, п. 6, схема",
            act.WorkName.StartsWith("Прокладка гофрированной", StringComparison.Ordinal) && act.Signatories.Count == 2 && act.DesignRefs.Count == 1
            && catalog.ObjectNameOf(om) == "Труба гофр. д20" && om.Documents.Single().Number == "П-77" && act.Materials.Single().DocumentIds.Count == 2
            && act.NormativeRefs.Count >= 1 && act.SupportingDocumentIds.Count == 1 && row.FinalNumber == "ЭОМ-1",
            $"{row.FinalNumber}; {catalog.ObjectNameOf(om)}; документов партии {om.Documents.Count}");
        var person = catalog.Persons.Single(p => p.FullName == "Тестов Тест Тестович");
        Check("Текущие организация и должность человека сохранены", person.CurrentPosition == "Инженер строительного контроля" && person.CurrentOrganizationId is not null, person.CurrentPosition);

        // 23. Сформировать комплект.
        Acts.GenerateCurrent();
        var outcome = Acts.LastGeneration;
        Check("23. Комплект сформирован (DOCX + файлы приложений)", outcome is not null && File.Exists(outcome.FullPath), outcome is null ? Acts.StatusMessage : string.Join(", ", outcome.Files.Select(f => Path.GetFileName(f.FullPath))));
        if (outcome is not null)
        {
            var doc = DocSet.Documents.Aosr.AosrDocumentMapper.Map(act, catalog);
            Check("Реквизиты СК заказчика выводятся по настройке объекта", doc.Signatories[SignatoryRole.CustomerSupervisor].OrganizationRequisites?.StartsWith("ОГРН 1000000000011", StringComparison.Ordinal) == true,
                doc.Signatories[SignatoryRole.CustomerSupervisor].OrganizationRequisites ?? "—");
        }

        await Shot("90-после-перезапуска.png");
    }

    private async Task CaptureEditorTabsAsync(string prefix)
    {
        var editorView = window.ActsView.FindName("ActDetails") as ActEditorView;
        if (editorView is null)
        {
            return;
        }

        editorView.CollapseAll();
        await Idle();
        SaveWindowPng(Path.Combine(ScreensFolder, $"{prefix}0-акт-свёрнутая-сводка.png"));

        editorView.ExpandAll();
        await Idle();
        SaveWindowPng(Path.Combine(ScreensFolder, $"{prefix}1-акт-все-секции.png"));

        editorView.JumpToSection(DocSet.Application.Acts.AosrSectionId.Point3);
        await Idle();
        SaveWindowPng(Path.Combine(ScreensFolder, $"{prefix}2-акт-п3-материалы.png"));

        editorView.JumpToSection(DocSet.Application.Acts.AosrSectionId.Check);
        await Idle();
        SaveWindowPng(Path.Combine(ScreensFolder, $"{prefix}3-акт-проверка.png"));

        editorView.CollapseAll();
        editorView.JumpToSection(DocSet.Application.Acts.AosrSectionId.Header);
        editorView.JumpToSection(DocSet.Application.Acts.AosrSectionId.Point1);
        editorView.JumpToSection(DocSet.Application.Acts.AosrSectionId.Point5);
        await Idle();
    }

    private static async Task Idle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }
}
