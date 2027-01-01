using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Automation;
using System.Windows.Input;
using DocSet.Application.Generation;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Documents.Aosr;
using DocSet.Documents.Registry;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Library;
using DocSet.Infrastructure.Sqlite;
using DocSet.Infrastructure.Workspace;
using Microsoft.Data.Sqlite;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using static DocSet.Desktop.Acceptance.DesktopDriver;

namespace DocSet.Desktop.Acceptance;

internal sealed partial class AcceptanceCases(DesktopDriver driver, string root, string templates, bool generatePdf)
{
    private readonly FileSystemObjectWorkspace _workspace = new(Path.Combine(root, "workspace"));
    private static readonly LibraryChanges NoLibraryChanges = LibraryChanges.Upsert(LibrarySnapshot.Empty);

    private ObjectLocation Seed(string name) => ObjectSetup.Create(_workspace, name, "", templates);

    private static ObjectSession Read(FileSystemObjectWorkspace workspace, ObjectLocation location) =>
        ObjectSession.Open(workspace, location, new AosrDocumentRenderer(), new RegistryRenderer());

    private (Process Process, AutomationElement Main) Start(FileSystemObjectWorkspace? workspace = null)
    {
        var process = driver.Launch("--workspace", (workspace ?? _workspace).Root);
        var main = Window(process, "DocSet");
        Find(main, "CreateWorkingObject");
        return (process, main);
    }

    private static AutomationElement Working(AutomationElement main, string name) =>
        Wait($"working object {name}", () => main.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "WorkingObject")).Cast<AutomationElement>()
            .FirstOrDefault(e => !e.Current.IsOffscreen && e.Current.Name == name));

    private static void Open(AutomationElement main, string name)
    {
        Invoke(Working(main, name));
        Find(main, "SaveObject");
    }

    private static void ShowActs(AutomationElement main)
    {
        // Opening an object can already show the act grid while the sidebar button is unrealized.
        var target = Wait("act grid or act navigation", () => Locate(main, "ActsGrid") ??
            Locate(main, "Acts", enabled: true, pattern: InvokePattern.Pattern));
        if (target.Current.AutomationId == "Acts") Invoke(target);
    }

    private static AutomationElement Notice(Process process, string expected, string title = "DocSet")
    {
        var dialog = Window(process, title, native: true);
        string text = Text(dialog);
        Require(text.Contains(expected, StringComparison.OrdinalIgnoreCase), $"Expected '{expected}' in dialog, got '{text}'.");
        return dialog;
    }

    private static long Revision(ObjectLocation location)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = FileSystemObjectWorkspace.DatabasePath(location), Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ToString());
        connection.Open();
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT value FROM save_revision";
        return (long)query.ExecuteScalar()!;
    }

    private static void Save(AutomationElement main, ObjectLocation location)
    {
        long previous = Revision(location);
        Invoke(main, "SaveObject");
        Until("new persisted object revision", () => Revision(location) > previous);
    }

    private static void Address(AutomationElement main, ObjectLocation location, string value, bool paste = false)
    {
        var card = Find(main, "Object", enabled: true, pattern: InvokePattern.Pattern);
        Focus(main, card);
        Invoke(card);
        var field = Find(main, "ObjectAddress");
        if (paste) Paste(main, field, value, () => Value(field) == value);
        else ((ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
        long previous = Revision(location);
        Keys(main, Find(main, "ObjectName"), Key.LeftCtrl, Key.S);
        Until("keyboard save persisted the object", () => Revision(location) > previous);
    }

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static AutomationElement FirstItem(AutomationElement container) =>
        Wait("first list item", () => container.FindFirst(TreeScope.Children,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)));

    private static void Choose(AutomationElement combo, string label)
    {
        var pattern = (ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern);
        pattern.Expand();
        Select(Find(combo, label, byName: true, pattern: SelectionItemPattern.Pattern));
    }

    private static void OpenContextMenu(Process process, AutomationElement main, AutomationElement control, string menuItem)
    {
        Keys(main, control, Key.LeftShift, Key.F10);
        Invoke(InProcess(process, menuItem, ControlType.MenuItem));
    }

    public void EditingLease()
    {
        var a = Seed("Lease A");
        var b = Seed("Lease B");
        var primer = Start();
        Open(primer.Main, a.Name);
        Close(primer.Process, primer.Main);

        var first = Start();
        var second = Start();
        Open(first.Main, a.Name);
        Invoke(second.Main, "RecentObject");
        Invoke(Notice(second.Process, "Рабочая база уже открыта"), "2");
        Require(Locate(second.Main, "CreateWorkingObject") is not null, "Rejected recent open left the start page.");

        Invoke(second.Main, "OpenObjectFolder");
        FolderOrFile(second.Process, "Папка объекта DocSet", a.Folder);
        var busy = Notice(second.Process, "Рабочая база уже открыта");
        Require(Text(busy).Contains(FileSystemObjectWorkspace.DatabasePath(a), StringComparison.OrdinalIgnoreCase),
            "Opening through the folder picker did not reach the held database.");
        Invoke(busy, "2");
        Open(second.Main, b.Name);
        Address(first.Main, a, "Keyboard address A");
        Address(second.Main, b, "Keyboard address B");
        Close(first.Process, first.Main);

        var newHolder = Start();
        Open(newHolder.Main, a.Name);
        Invoke(newHolder.Main, "Object");
        Require(Value(Find(newHolder.Main, "ObjectAddress")) == "Keyboard address A", "Address A was not restored after normal close.");
        driver.Kill(newHolder.Process);
        var final = Start();
        Open(final.Main, a.Name);
        Invoke(final.Main, "Object");
        Require(Value(Find(final.Main, "ObjectAddress")) == "Keyboard address A", "Saved address A missing after force stop.");
        Close(final.Process, final.Main);
        Close(second.Process, second.Main);
        using var firstDb = Read(_workspace, a);
        using var secondDb = Read(_workspace, b);
        Require(firstDb.Catalog.Site.Address == "Keyboard address A" && secondDb.Catalog.Site.Address == "Keyboard address B",
            "Independent object saves did not reach their databases.");
    }

    private string Pdf(string file, string title)
    {
        string path = Path.Combine(_workspace.Root, file);
        using var pdf = new PdfDocumentBuilder();
        var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
        pdf.AddPage(PageSize.A4).AddText(title, 20, new PdfPoint(70, 730), font);
        File.WriteAllBytes(path, pdf.Build());
        return path;
    }

    private static void Confirm(AutomationElement dialog) => Invoke(dialog, "ConfirmForm");

    public void WorkspaceWorkflow()
    {
        var desktop = Start();
        var main = desktop.Main;
        VerifyTopMenuAccessibilityInNarrowWindow(desktop);
        Invoke(main, "CreateWorkingObject");
        var dialog = Window(desktop.Process, "Новое строительство");
        Value(dialog, "name", "Synthetic site");
        Confirm(dialog);
        dialog = Window(desktop.Process, "Новый рабочий объект");
        Value(dialog, "name", "Workflow");
        Value(dialog, "official", "Synthetic construction card");
        Confirm(dialog);
        Find(main, "ObjectAddress");
        var location = _workspace.ListObjects().Single();
        VerifyNarrowGrid(desktop);
        Address(main, location, "Synthetic address", paste: true);
        Invoke(main, "AddCustomer");
        dialog = Window(desktop.Process, "Новая организация");
        Value(dialog, "name", "Synthetic customer");
        Value(dialog, "req", "Synthetic requisites");
        Confirm(dialog);
        Invoke(main, "CustomerSupervisor");
        dialog = Window(desktop.Process, "Представитель:");
        SetComboText(dialog, "fio", "Synthetic Person");
        SetComboText(dialog, "org", "Synthetic customer");
        Value(dialog, "pos", "Engineer");
        Confirm(dialog);
        Save(main, location);
        VerifyNarrowOrganizationFilter(desktop);

        Invoke(main, "Materials");
        ((TogglePattern)Find(main, "LibraryPanelToggle").GetCurrentPattern(TogglePattern.Pattern)).Toggle();
        Select(Find(main, "Новая карточка", byName: true, pattern: SelectionItemPattern.Pattern));
        Value(main, "NewMaterialName", "Synthetic pipe");
        Invoke(main, "Создать и добавить", byName: true);
        ((TogglePattern)Find(main, "LibraryPanelToggle").GetCurrentPattern(TogglePattern.Pattern)).Toggle();
        var grid = Find(Find(main, "ObjectRows"), "Grid");
        SelectCell(main, grid, 0, 0);
        if (Locate(main, "DocumentMode", pattern: TogglePattern.Pattern) is { } mode &&
            mode.GetCurrentPattern(TogglePattern.Pattern) is TogglePattern toggle &&
            toggle.Current.ToggleState == ToggleState.Off)
        {
            toggle.Toggle();
        }
        Invoke(main, "Добавить документ…", byName: true);
        dialog = Window(desktop.Process, "Добавить документ");
        SetComboText(dialog, "Kind", "Паспорт");
        Value(dialog, "Number", "QA-101");
        Value(dialog, "Sheets", "1");
        string original = Pdf("attachment.pdf", "Synthetic material attachment");
        Value(dialog, "File", original);
        Confirm(dialog);
        string expectedHash = Hash(original);
        Until("attachment persisted with document number and hash", () => ReadDocuments(location)
            .Any(d => d.Number == "QA-101" && string.Equals(d.FileHash, expectedHash, StringComparison.OrdinalIgnoreCase)), 60);

        Invoke(main, "Acts");
        Invoke(main, "Добавить акт", byName: true);
        OpenActEditor(main);
        Value(main, "ActWorkName", "Synthetic pipe installation");
        Invoke(main, "OutlinePoint3");
        Select(FirstItem(Find(main, "MaterialList")));
        Invoke(main, "Добавить выбранные материалы", byName: true);
        Save(main, location);
        Close(desktop.Process, main);

        var reopened = Start();
        Invoke(reopened.Main, "RecentObject");
        Find(reopened.Main, "SaveObject");
        Invoke(reopened.Main, "Object");
        Require(Value(Find(reopened.Main, "ObjectName")) == "Synthetic construction card" &&
            Value(Find(reopened.Main, "ObjectAddress")) == "Synthetic address", "Persisted object card did not reopen.");
        Close(reopened.Process, reopened.Main);

        using var saved = Read(_workspace, location);
        var act = saved.InitialActs.Single();
        var material = saved.Catalog.ObjectMaterials.Single();
        var document = material.Documents.Single();
        Require(act.WorkName == "Synthetic pipe installation" && act.Materials.Single().DocumentIds.Contains(document.Id),
            "Saved act did not retain its selected attachment.");
        Require(saved.Catalog.Site.CustomerId is not null && saved.Library.Load().Persons.Single().FullName == "Synthetic Person",
            "Saved organization or representative is missing.");
        Require(document.Number == "QA-101" && document.FilePath is not null &&
            Hash(Path.Combine(location.Folder, document.FilePath)) == Hash(original), "The PDF bytes stored for the object differ.");
    }

    private static void VerifyNarrowGrid((Process Process, AutomationElement Main) desktop)
    {
        var matches = new List<(int Edit, int Reset)>();
        AddFilterPair(matches, 1, 1, (a, b) => a == b, (a, b) => a == b);
        AddFilterPair(matches, 1, 1, (a, b) => a == b, (a, b) => a == b);
        AddFilterPair(matches, 1, 2, (a, b) => a == b, (a, b) => a == b);
        Require(matches.Count == 1, "Duplicate elements or controls from different popups were matched incorrectly.");
        AddFilterPair(matches, 2, 2, (a, b) => a == b, (a, b) => a == b);
        Require(UniqueFilterPair(matches) is null,
            "Two physical column filter pairs must be rejected.");
        var main = desktop.Main;
        Invoke(main, "Schemes");
        if (Locate(main, "InspectorCloseButton", enabled: true, pattern: InvokePattern.Pattern) is { } close)
            Invoke(close);
        var grid = Find(main, "SchemesGrid");
        Keys(main, grid, Key.LeftCtrl, Key.Enter);
        EditCell(main, grid, 0, 0, "Z synthetic");
        EditCell(main, grid, 0, 2, "Narrow first");
        Keys(main, grid, Key.LeftCtrl, Key.Enter);
        EditCell(main, grid, 1, 0, "A synthetic");
        EditCell(main, grid, 1, 2, "Narrow second");

        var initialBounds = main.Current.BoundingRectangle;
        var windowPattern = (WindowPattern)main.GetCurrentPattern(WindowPattern.Pattern);
        var initialState = windowPattern.Current.WindowVisualState;
        try
        {
            double scale = WindowDpiScale(main);
            ResizeWindow(main, Math.Round(420 * scale), Math.Round(700 * scale));
            grid = Find(main, "SchemesGrid");
            SelectCell(main, grid, 0, 0);
            var header = Find(grid, "Тип документа", byName: true, enabled: true, pattern: InvokePattern.Pattern);
            Invoke(header);
            Until("ascending sort at 420 DIP", () => Text(Cell(grid, 0, 0)).Contains("A synthetic"));
            Invoke(header);
            Until("descending sort at 420 DIP", () => Text(Cell(grid, 0, 0)).Contains("Z synthetic"));
            Value(main, "SchemesSearch", "Narrow second");
            Until("filtered grid at 420 DIP", () => ((GridPattern)grid.GetCurrentPattern(GridPattern.Pattern)).Current.RowCount == 1);
            EditCell(main, grid, 0, 2, "Narrow second edited");
            Value(main, "SchemesSearch", "");
            Until("filter cleared at 420 DIP", () => ((GridPattern)grid.GetCurrentPattern(GridPattern.Pattern)).Current.RowCount == 2);
            Until("edited scheme retained at 420 DIP", () => Text(Cell(grid, 1, 0)).Contains("A synthetic") &&
                Text(Cell(grid, 1, 2)).Contains("Narrow second edited"));
            SelectCell(main, grid, 1, 0);
            var schemeFilter = ApplyColumnFilter(desktop.Process, grid, "Тип документа", "A synthetic");
            Until("column filter input at 420 DIP", () => Value(schemeFilter.Edit) == "A synthetic");
            Until("column filter at 420 DIP", () => ((GridPattern)grid.GetCurrentPattern(GridPattern.Pattern)).Current.RowCount == 1 &&
                Text(Cell(grid, 0, 0)).Contains("A synthetic"));
            Invoke(schemeFilter.Reset);
            Until("column filter input cleared at 420 DIP", () => Value(schemeFilter.Edit) == "");
            Until("column filter cleared at 420 DIP", () => ((GridPattern)grid.GetCurrentPattern(GridPattern.Pattern)).Current.RowCount == 2 &&
                Text(Cell(grid, 1, 0)).Contains("A synthetic") && Text(Cell(grid, 1, 2)).Contains("Narrow second edited"));
        }
        finally
        {
            if (initialState == WindowVisualState.Maximized)
                windowPattern.SetWindowVisualState(WindowVisualState.Maximized);
            else if (!initialBounds.IsEmpty)
                ResizeWindow(main, initialBounds.Width, initialBounds.Height);
        }
    }

    private static void VerifyNarrowOrganizationFilter((Process Process, AutomationElement Main) desktop)
    {
        VerifyOrganizationCellMatching();
        var main = desktop.Main;
        var initialBounds = main.Current.BoundingRectangle;
        var windowPattern = (WindowPattern)main.GetCurrentPattern(WindowPattern.Pattern);
        var initialState = windowPattern.Current.WindowVisualState;
        try
        {
            double scale = WindowDpiScale(main);
            ResizeWindow(main, Math.Round(420 * scale), Math.Round(700 * scale));
            Invoke(main, "Organizations");
            var grid = Find(main, "Grid");
            UntilOrganizationState("initial row", grid, 1, null);
            EditCell(main, grid, 0, 0, "Synthetic customer edited", organization: true);
            UntilOrganizationState("edited text before filtering", grid, 1, "Synthetic customer edited");
            SelectCell(main, grid, 0, 0);
            var filter = ApplyColumnFilter(desktop.Process, grid, "Наименование", "absent synthetic organization");
            Until("organization filter input at 420 DIP", () => Value(filter.Edit) == "absent synthetic organization");
            UntilOrganizationState("filter applied", grid, 0, null);
            Invoke(filter.Reset);
            Until("organization filter input cleared at 420 DIP", () => Value(filter.Edit) == "");
            var toggle = (TogglePattern)filter.Toggle.GetCurrentPattern(TogglePattern.Pattern);
            if (toggle.Current.ToggleState == ToggleState.On) toggle.Toggle();
            try
            {
                Until("organization filter popup closed at 420 DIP", () =>
                    toggle.Current.ToggleState == ToggleState.Off &&
                    PopupElementHidden(filter.Edit) && PopupElementHidden(filter.Reset));
            }
            catch (TimeoutException e)
            {
                throw new TimeoutException($"Organization filter popup at 420 DIP: toggleState={toggle.Current.ToggleState}, editHidden={PopupElementHidden(filter.Edit)}, resetHidden={PopupElementHidden(filter.Reset)}.", e);
            }
            UntilOrganizationState("row restored", grid, 1, null);
            SelectCell(main, grid, 0, 0);
            UntilOrganizationState("edited text restored", grid, 1, "Synthetic customer edited");
            EditCell(main, grid, 0, 0, "Synthetic customer", organization: true);
        }
        finally
        {
            if (initialState == WindowVisualState.Maximized)
                windowPattern.SetWindowVisualState(WindowVisualState.Maximized);
            else if (!initialBounds.IsEmpty)
                ResizeWindow(main, initialBounds.Width, initialBounds.Height);
        }
    }

    private static void UntilOrganizationState(string stage, AutomationElement grid, int expectedRows, string? expectedText)
    {
        int rows = -1;
        bool visible = false, matches = false, original = false, editor = false, missing = false, valueAvailable = false, valueMatches = false;
        int textNodes = 0, nonEmptyTextNodes = 0, visibleTextNodes = 0;
        try
        {
            Until($"organization {stage} at 420 DIP", () =>
            {
                var pattern = (GridPattern)grid.GetCurrentPattern(GridPattern.Pattern);
                rows = pattern.Current.RowCount;
                visible = false;
                matches = false;
                original = false;
                editor = false;
                missing = false;
                valueAvailable = false;
                valueMatches = false;
                textNodes = 0;
                nonEmptyTextNodes = 0;
                visibleTextNodes = 0;
                if (rows != expectedRows) return false;
                if (expectedText is not null)
                {
                    var cell = pattern.GetItem(0, 0);
                    if (cell is null) return false;
                    visible = !cell.Current.IsOffscreen;
                    var cellBounds = cell.Current.BoundingRectangle;
                    var nodes = cell.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>().ToArray();
                    var nonEmptyNodes = nodes.Where(node => node.Current.Name.Length > 0).ToArray();
                    var names = nonEmptyNodes.Select(node => node.Current.Name).ToArray();
                    var visibleNames = nonEmptyNodes.Where(node => IsDisplayedTextNode(node, cellBounds)).Select(node => node.Current.Name).ToArray();
                    textNodes = nodes.Length;
                    nonEmptyTextNodes = names.Length;
                    visibleTextNodes = visibleNames.Length;
                    missing = visible && visibleNames.Length == 0;
                    original = visibleNames.Any(name => name == "Synthetic customer");
                    editor = cell.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)) is not null;
                    valueAvailable = cell.TryGetCurrentPattern(ValuePattern.Pattern, out var valuePattern);
                    valueMatches = valueAvailable && string.Equals(((ValuePattern)valuePattern).Current.Value, expectedText, StringComparison.Ordinal);
                    matches = OrganizationCellMatches(visible, editor, textNodes, names, visibleNames, valueAvailable, valueMatches, expectedText);
                }
                return expectedText is null || visible && matches;
            });
        }
        catch (TimeoutException e)
        {
            throw new TimeoutException($"Organization {stage} at 420 DIP: rowCount={rows}, cellVisible={visible}, textMatches={matches}, originalRestored={original}, textMissing={missing}, textNodes={textNodes}, nonEmptyTextNodes={nonEmptyTextNodes}, visibleTextNodes={visibleTextNodes}, editorPresent={editor}, valueAvailable={valueAvailable}, valueMatches={valueMatches}.", e);
        }
    }

    private static bool OrganizationCellMatches(bool visible, bool editor, int textNodes, string[] names, string[] visibleNames, bool valueAvailable, bool valueMatches, string expected) =>
        visible && !editor && names.All(name => string.Equals(name, expected, StringComparison.Ordinal)) && (visibleNames.Length == 0
            ? textNodes == 0 && valueAvailable && valueMatches
            : visibleNames.Length == 1 && string.Equals(visibleNames[0], expected, StringComparison.Ordinal) && (!valueAvailable || valueMatches));

    private static void VerifyOrganizationCellMatching()
    {
        if (!OrganizationCellMatches(true, false, 0, [], [], true, true, "edited") ||
            !OrganizationCellMatches(true, false, 1, ["edited"], ["edited"], false, false, "edited") ||
            OrganizationCellMatches(true, false, 1, ["original"], ["original"], true, true, "edited") ||
            OrganizationCellMatches(true, false, 2, ["edited", "original"], ["edited"], true, true, "edited") ||
            OrganizationCellMatches(true, false, 1, ["edited"], ["edited"], true, false, "edited") ||
            OrganizationCellMatches(true, false, 1, [], [], true, true, "edited") ||
            OrganizationCellMatches(false, false, 0, [], [], true, true, "edited") ||
            OrganizationCellMatches(true, true, 0, [], [], true, true, "edited") ||
            OrganizationCellMatches(true, false, 0, [], [], false, false, "edited"))
            throw new InvalidOperationException("Organization cell matching regression.");
    }

    private static bool PopupElementHidden(AutomationElement element)
    {
        try { return element.Current.IsOffscreen; }
        catch (ElementNotAvailableException) { return true; }
    }

    private static bool IsDisplayedTextNode(AutomationElement node, System.Windows.Rect cellBounds)
    {
        if (node.Current.IsOffscreen || cellBounds.IsEmpty) return false;
        System.Windows.Rect bounds = node.Current.BoundingRectangle;
        return !bounds.IsEmpty && bounds.Width > 0.1 && bounds.Height > 0.1 && cellBounds.IntersectsWith(bounds);
    }

    private static (AutomationElement Edit, AutomationElement Reset, AutomationElement Toggle) ApplyColumnFilter(Process process, AutomationElement grid, string column, string value)
    {
        var header = Find(grid, column, byName: true, enabled: true, pattern: InvokePattern.Pattern);
        var toggle = Find(header, "Фильтр колонки", byName: true, enabled: true, pattern: TogglePattern.Pattern);
        ((TogglePattern)toggle.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
        int resetCount = 0, editCount = 0, pairCount = 0, uniqueResets = 0, uniqueEdits = 0, uniquePairs = 0;
        (AutomationElement Edit, AutomationElement Reset) controls;
        try
        {
            var pair = Wait($"column filter popup {column}", () =>
            {
                var candidates = new List<(AutomationElement Edit, AutomationElement Reset)>();
                var allResets = new List<AutomationElement>();
                var allEdits = new List<AutomationElement>();
                resetCount = 0;
                editCount = 0;
                pairCount = 0;
                foreach (var window in DesktopDriver.Windows(process))
                {
                    var resetId = $"ColumnFilterReset:{column}";
                    var resets = window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, resetId))
                        .Cast<AutomationElement>().Where(e => !e.Current.IsOffscreen && e.Current.IsEnabled &&
                            e.TryGetCurrentPattern(InvokePattern.Pattern, out _)).ToArray();
                    var edits = window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "ColumnFilterText"))
                        .Cast<AutomationElement>().Where(e => !e.Current.IsOffscreen && e.Current.IsEnabled &&
                            e.TryGetCurrentPattern(ValuePattern.Pattern, out _)).ToArray();
                    resetCount += resets.Length;
                    editCount += edits.Length;
                    foreach (var reset in resets)
                    {
                        if (!allResets.Any(e => Automation.Compare(e, reset))) allResets.Add(reset);
                        foreach (var edit in edits)
                        {
                            if (AddFilterPair(candidates, edit, reset, Automation.Compare,
                                (a, b) => ShareFilterPopup(a, b, grid))) pairCount++;
                        }
                    }
                    foreach (var edit in edits)
                        if (!allEdits.Any(e => Automation.Compare(e, edit))) allEdits.Add(edit);
                }
                uniqueResets = allResets.Count;
                uniqueEdits = allEdits.Count;
                uniquePairs = candidates.Count;
                var match = UniqueFilterPair(candidates);
                return match is { } selected ? Tuple.Create(selected.Edit, selected.Reset) : null;
            });
            controls = (pair.Item1, pair.Item2);
        }
        catch (TimeoutException e)
        {
            throw new TimeoutException($"Column filter popup {column}: reset candidates={resetCount} (unique={uniqueResets}), edit candidates={editCount} (unique={uniqueEdits}), matched pairs={pairCount} (unique={uniquePairs}).", e);
        }
        ((ValuePattern)controls.Edit.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
        return (controls.Edit, controls.Reset, toggle);
    }

    private static (T Edit, T Reset)? UniqueFilterPair<T>(IReadOnlyList<(T Edit, T Reset)> pairs) =>
        pairs.Count == 1 ? pairs[0] : null;

    private static bool AddFilterPair<T>(List<(T Edit, T Reset)> pairs, T edit, T reset,
        Func<T, T, bool> sameElement, Func<T, T, bool> samePopup)
    {
        if (!samePopup(edit, reset)) return false;
        if (!pairs.Any(p => sameElement(p.Edit, edit) && sameElement(p.Reset, reset)))
            pairs.Add((edit, reset));
        return true;
    }

    private static bool ShareFilterPopup(AutomationElement reset, AutomationElement edit, AutomationElement grid)
    {
        int mainHandle = 0;
        for (AutomationElement? current = grid; current is not null; current = TreeWalker.RawViewWalker.GetParent(current))
            if (current.Current.NativeWindowHandle != 0) { mainHandle = current.Current.NativeWindowHandle; break; }
        if (mainHandle == 0) return false;
        AutomationElement? PopupAncestor(AutomationElement element)
        {
            for (AutomationElement? current = element; current is not null; current = TreeWalker.RawViewWalker.GetParent(current))
            {
                if (Automation.Compare(current, AutomationElement.RootElement) || current.Current.NativeWindowHandle == mainHandle)
                    return null;
                if (current.Current.NativeWindowHandle != 0) return current;
            }
            return null;
        }
        var resetPopup = PopupAncestor(reset);
        var editPopup = PopupAncestor(edit);
        return resetPopup is not null && editPopup is not null && Automation.Compare(resetPopup, editPopup);
    }

    private static void VerifyTopMenuAccessibilityInNarrowWindow((Process Process, AutomationElement Main) desktop)
    {
        nint previousDpi = SetPerMonitorV2DpiAwareness();
        try
        {
            VerifyTopMenuAccessibilityWithPhysicalCoordinates(desktop);
        }
        finally
        {
            RestoreDpiAwareness(previousDpi);
        }
    }

    private static void VerifyTopMenuAccessibilityWithPhysicalCoordinates((Process Process, AutomationElement Main) desktop)
    {
        var windowPattern = (WindowPattern)desktop.Main.GetCurrentPattern(WindowPattern.Pattern);
        var initialState = windowPattern.Current.WindowVisualState;
        var initialPlacement = CaptureWindowPlacement(desktop.Main);
        var initialBounds = desktop.Main.Current.BoundingRectangle;
        string? placementIssue = ValidateWindowPlacementRestorable(desktop.Main, initialPlacement, WindowScreen(desktop.Main));
        if (placementIssue is not null) throw new InvalidOperationException(placementIssue);
        double scale = WindowDpiScale(desktop.Main);
        bool failed = false;
        try
        {
            foreach (var (widthDip, heightDip) in new[] { (1360.0, 520.0), (680.0, 520.0), (460.0, 480.0), (420.0, 480.0) })
            {
                double targetWidth = Math.Round(widthDip * scale);
                double maxHeight = !initialBounds.IsEmpty && initialBounds.Height > 0
                    ? initialBounds.Height
                    : Math.Round(heightDip * scale);
                double minHeight = Math.Round(360.0 * scale);
                double targetHeight = Math.Max(minHeight, Math.Min(Math.Round(heightDip * scale), maxHeight));
                // Exercise the native bypass even when UI Automation happens to fit the monitor.
                ResizeWindow(desktop.Main, targetWidth, targetHeight, forceNative: widthDip == 1360.0);
                Until($"window reaches {widthDip:0} DIP", () =>
                    Math.Abs(desktop.Main.Current.BoundingRectangle.Width / scale - widthDip) < 2);
                var compactMenu = Wait("CompactMenuButton bounds", () =>
                {
                    var menu = desktop.Main.FindFirst(TreeScope.Descendants, new AndCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                        new PropertyCondition(AutomationElement.AutomationIdProperty, "CompactMenuButton")));
                    if (menu is null) return null;
                    var bounds = menu.Current.BoundingRectangle;
                    return !bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0 ? menu : null;
                });
                PositionWindowForMenu(desktop.Main, compactMenu);
                compactMenu = InProcessById(desktop.Process, "CompactMenuButton", ControlType.MenuItem);
                var menuBounds = compactMenu.Current.BoundingRectangle;
                var winBounds = desktop.Main.Current.BoundingRectangle;
                var work = System.Windows.Forms.Screen.FromHandle(desktop.Main.Current.NativeWindowHandle).WorkingArea;
                Require(Math.Abs(winBounds.Width / scale - widthDip) < 2,
                    $"Window width is {winBounds.Width / scale:0.##} DIP instead of {widthDip:0} DIP.");
                Require(!menuBounds.IsEmpty && menuBounds.Width > 0 && menuBounds.Height > 0 &&
                        menuBounds.Left >= winBounds.Left - 2 && menuBounds.Right <= winBounds.Right + 2,
                    $"CompactMenuButton is clipped or offscreen at {widthDip:0}x{heightDip:0} DIP ({targetWidth:0}x{targetHeight:0} px).");
                Require(menuBounds.Left >= work.Left && menuBounds.Right <= work.Right &&
                        menuBounds.Top >= work.Top && menuBounds.Bottom <= work.Bottom,
                    $"CompactMenuButton is outside the monitor work area at {widthDip:0} DIP: menu={menuBounds}, work area={work}.");
                ((ExpandCollapsePattern)compactMenu.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
                var help = InProcessById(desktop.Process, "MenuCategoryHelp", ControlType.MenuItem);
                ((ExpandCollapsePattern)help.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
                Invoke(InProcessById(desktop.Process, "MenuHelpAbout", ControlType.MenuItem));
                var about = Window(desktop.Process, "Просмотр — О программе DocSet");
                Invoke(about, "Закрыть", byName: true);
                Until("about dialog closed from narrow menu", () =>
                    DesktopDriver.Windows(desktop.Process).All(w => !w.Current.Name.StartsWith("Просмотр — О программе DocSet", StringComparison.Ordinal)));
            }
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            try
            {
                RestoreWindowPlacement(desktop.Main, initialPlacement);
                Until("window visual state restored", () => windowPattern.Current.WindowVisualState == initialState);
                Until("normal window placement restored", () =>
                    SameNormalPosition(CaptureWindowPlacement(desktop.Main), initialPlacement));
            }
            catch when (failed)
            {
            }
        }
    }

    private static void OpenActEditor(AutomationElement main)
    {
        if (Locate(main, "ActWorkName") is null && Locate(main, "ActStatus") is null)
            Invoke(main, "DetailsSwitch");
    }

    private static void SetComboText(AutomationElement dialog, string id, string value)
    {
        var combo = Find(dialog, id);
        if (combo.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) && !((ValuePattern)pattern).Current.IsReadOnly)
            ((ValuePattern)pattern).SetValue(value);
        else
        {
            var edit = combo.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
            ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
        }
    }

    private static AutomationElement Cell(AutomationElement grid, int row, int column) =>
        Wait($"grid cell {row}, {column}", () =>
        {
            var pattern = (GridPattern)grid.GetCurrentPattern(GridPattern.Pattern);
            return pattern.Current.RowCount > row ? pattern.GetItem(row, column) : null;
        });

    private static AutomationElement SelectCell(AutomationElement main, AutomationElement grid, int row, int column)
    {
        var cell = Cell(grid, row, column);
        if (cell.TryGetCurrentPattern(ScrollItemPattern.Pattern, out object pattern)) ((ScrollItemPattern)pattern).ScrollIntoView();
        Focus(main, cell);
        return cell;
    }
}
