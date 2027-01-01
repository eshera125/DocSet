using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using DocSet.Application.Acts;
using DocSet.Application.Common;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Desktop.ViewModels;
using DocSet.Desktop.Views;
using DocSet.Documents.Aosr;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Infrastructure.Workspace;
using Xunit;
using Xunit.Abstractions;

namespace DocSet.Desktop.Tests;

public sealed class UiMaterialsWorkspaceH33Tests(ITestOutputHelper output)
{
    [Fact]
    public void Inspector_restores_actual_width_after_hidden_section_and_fullscreen()
    {
        RunSta(() =>
        {
            var app = System.Windows.Application.Current ?? new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            if (app.Resources.MergedDictionaries.Count == 0)
            {
                foreach (string file in new[] { "Colors.xaml", "Typography.xaml", "Controls.xaml", "DataGrid.xaml" })
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri($"/DocSet.Desktop;component/Resources/{file}", UriKind.Relative),
                    });
            }
            var previousSettings = UiSettings.Current;
            var previousConfirmDelete = SectionViewModel.ConfirmDelete;
            using var harness = new DesktopHarness();
            UiSettings.Current.InspectorWidth = 430;
            UiSettings.Current.InspectorCollapsed = false;
            harness.Shell.InspectorWidth = 430;
            harness.Shell.CreateObject("Тестовый объект", "Адрес");
            harness.Shell.Section = ShellSection.Materials;
            var window = new MainWindow { DataContext = harness.Shell, Width = 1600, Height = 800, ShowInTaskbar = false };
            var view = window.MaterialsView;
            // Keep the content width independent of the CI desktop's work area.
            view.Width = 1400;
            var column = (ColumnDefinition)view.FindName("InspectorColumn");
            var main = (ColumnDefinition)view.FindName("MainAreaColumn");
            var tables = (Grid)view.FindName("TablesAndPickerGrid");
            var pane = (DocSet.Desktop.Controls.ContextInspectorPane)view.FindName("MaterialInspectorPane");
            void Layout()
            {
                window.UpdateLayout();
                var frame = new System.Windows.Threading.DispatcherFrame();
                window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                    new Action(() => frame.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                window.UpdateLayout();
            }
            void AssertSplit(double width)
            {
                Assert.True(column.Width.IsAbsolute);
                Assert.Equal(width, column.Width.Value, 1);
                Assert.InRange(column.ActualWidth, width - 1.99, width + 1.99);
                Assert.True(main.ActualWidth > 0);
                Assert.Equal(Visibility.Visible, tables.Visibility);
            }
            try
            {
                window.Show();
                Layout();
                Assert.True(view.IsVisible);
                Assert.Equal(1400, view.ActualWidth, 1);
                AssertSplit(430);
                harness.Shell.Section = ShellSection.Object;
                Layout();
                Assert.False(view.IsVisible);
                harness.Shell.InspectorWidth = 510;
                Assert.Equal(510, UiSettings.Current.InspectorWidth);
                harness.Shell.Section = ShellSection.Materials;
                Layout();
                Assert.True(view.IsVisible);
                AssertSplit(510);
                view.Width = 860;
                Layout();
                Assert.Equal(860, view.ActualWidth, 1);
                AssertSplit(860 * 0.56);
                Assert.Equal(510, UiSettings.Current.InspectorWidth);
                Assert.Equal(510, harness.Shell.InspectorWidth);
                view.Width = 1400;
                Layout();
                Assert.Equal(1400, view.ActualWidth, 1);
                AssertSplit(510);
                pane.ToggleFullscreenCommand!.Execute(null);
                Layout();
                Assert.Equal(Visibility.Collapsed, tables.Visibility);
                Assert.True(column.Width.IsStar);
                pane.ToggleFullscreenCommand!.Execute(null);
                Layout();
                AssertSplit(510);
                view.ToggleInspector();
                Layout();
                Assert.Equal(0, column.ActualWidth);
                view.ToggleInspector();
                Layout();
                AssertSplit(510);
            }
            finally
            {
                window.DataContext = null;
                window.Close();
                SectionViewModel.ConfirmDelete = previousConfirmDelete;
                UiSettings.Current = previousSettings;
            }
        });
    }

    [Fact]
    public void Materials_full_inspector_excludes_tables_and_restores_them_on_layout_transitions()
    {
        RunSta(() =>
        {
            var app = System.Windows.Application.Current ?? new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            if (app.Resources.MergedDictionaries.Count == 0)
            {
                foreach (string file in new[] { "Colors.xaml", "Typography.xaml", "Controls.xaml", "DataGrid.xaml" })
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri($"/DocSet.Desktop;component/Resources/{file}", UriKind.Relative),
                    });
            }

            bool collapsed = UiSettings.Current.InspectorCollapsed;
            UiSettings.Current.InspectorCollapsed = false;
            var (_, data, vm) = CreateMaterialsHarness();
            var material = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = data.Catalog.Site.Id, DisplayName = "Материал" }).Item;
            vm.ObjectMaterials!.SelectRow(vm.ObjectMaterials.Table.RowOf(material), "DisplayName");
            var view = new MaterialsView { DataContext = vm };
            var tables = (Grid)view.FindName("TablesAndPickerGrid");
            var tablesArea = (Grid)view.FindName("TablesArea");
            var picker = (ToggleButton)view.FindName("LibraryPanelToggle");
            var main = (ColumnDefinition)view.FindName("MainAreaColumn");
            void Layout(double width)
            {
                view.Measure(new Size(width, 700));
                view.Arrange(new Rect(0, 0, width, 700));
                view.UpdateLayout();
            }
            try
            {
                Layout(420);
                picker.IsChecked = true;
                Assert.Equal(Visibility.Collapsed, tablesArea.Visibility);
                view.ToggleInspector();
                Layout(420);
                Assert.Equal(Visibility.Collapsed, tables.Visibility);
                Assert.Equal(0, main.Width.Value);
                int visibilityChanges = 0;
                var descriptor = DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(Grid))!;
                EventHandler changed = (_, _) => visibilityChanges++;
                descriptor.AddValueChanged(tables, changed);
                try { Layout(430); }
                finally { descriptor.RemoveValueChanged(tables, changed); }
                Assert.Equal(0, visibilityChanges);
                Assert.Same(material, vm.ObjectMaterials.Current);

                view.ToggleInspector();
                Layout(420);
                Assert.Equal(Visibility.Visible, tables.Visibility);
                Assert.True(main.ActualWidth > 0);
                Assert.Equal(Visibility.Collapsed, tablesArea.Visibility);
                picker.IsChecked = false;
                Assert.Equal(Visibility.Visible, tablesArea.Visibility);

                view.ToggleInspector();
                Layout(420);
                Layout(1000);
                Assert.Equal(Visibility.Visible, tables.Visibility);
                Assert.True(main.ActualWidth > 0);
                Layout(420);
                Assert.Equal(Visibility.Collapsed, tables.Visibility);
                vm.OpenSelectedDocumentsTableCommand.Execute(null);
                Layout(420);
                Assert.True(vm.IsSelectedDocumentsTableMode);
                Assert.Equal(Visibility.Visible, tables.Visibility);
                Assert.True(main.ActualWidth > 0);
                vm.CloseSelectedDocumentsTableCommand.Execute(null);
                Layout(420);
                Assert.Equal(Visibility.Collapsed, tables.Visibility);
                Assert.Same(material, vm.ObjectMaterials.Current);
            }
            finally
            {
                view.DataContext = null;
                vm.Detach();
                UiSettings.Current.InspectorCollapsed = collapsed;
            }
        });
    }

    [Fact]
    public void SharedFindReplace_CurrentColumnScope_with_null_column_returns_zero_matches_and_never_falls_back_to_all_columns()
    {
        RunSta(() =>
        {
            // 1. Проверка на ActsViewModel (остаточный дефект H.3.2 §6)
            var actsVm = new ActsViewModel { SuppressDialogs = true };
            var actsCtx = ActRowContext.For(EmptyCatalog("Поиск актов"));
            actsVm.Editor.Load([
                new ActRow(new Act { NumberBase = 1, WorkName = "Монтаж трубы Альфа", NumberSuffix = "ОВ" }, actsCtx),
                new ActRow(new Act { NumberBase = 2, WorkName = "Монтаж трубы Бета", NumberSuffix = "ВК" }, actsCtx),
            ]);
            var actsSurface = new DynamicGridSurface(() => actsVm.RowsView.OfType<IGridRow>().ToArray(),
                [ColumnKeys.Number, ColumnKeys.WorkName, ColumnKeys.Suffix])
            {
                CurrentColumnKey = null,
                SelectedCells = [],
            };
            actsVm.AttachSurface(actsSurface);

            actsVm.Find(replace: true);
            actsVm.FindScopeIndex = 1; // «Текущий столбец» при CurrentColumnKey == null
            actsVm.FindText = "трубы";
            actsVm.ReplaceText = "кабеля";

            Assert.Equal(0, actsVm.FindMatchCount);
            Assert.False(actsVm.ExecuteReplace(all: true));
            Assert.Equal("Монтаж трубы Альфа", actsVm.Editor.Rows[0].WorkName);
            Assert.Equal("Монтаж трубы Бета", actsVm.Editor.Rows[1].WorkName);

            // 2. Проверка на RecordGridViewModel (материалы используют ту же реализацию GridViewModel.Find)
            var catalog = EmptyCatalog("Проверка поиска");
            var data = new ObjectData(catalog, () => [], history: new UndoRedoStack());
            data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = catalog.Site.Id, DisplayName = "Труба стальная" });
            var gridVm = new RecordGridViewModel<ObjectMaterial>(actsVm, data.ObjectMaterials, "Материалы", "DisplayName",
                rowIdentitySelector: m => m.Id) { SuppressDialogs = true };
            var matSurface = new DynamicGridSurface(() => gridVm.RowsView.OfType<IGridRow>().ToArray(),
                ["DisplayName", "Brand", "Manufacturer"])
            {
                CurrentColumnKey = null,
                SelectedCells = [],
            };
            gridVm.AttachSurface(matSurface);

            gridVm.Find(replace: true);
            gridVm.FindScopeIndex = 1; // «Текущий столбец» при null
            gridVm.FindText = "Труба";
            gridVm.ReplaceText = "Швеллер";

            Assert.Equal(0, gridVm.FindMatchCount);
            Assert.False(gridVm.ExecuteReplace(all: true));
            Assert.Equal("Труба стальная", catalog.ObjectMaterials[0].DisplayName);
        });
    }

    [Fact]
    public void SharedFindReplace_pinned_scope_survives_sorting_filtering_column_reorder_and_column_hide()
    {
        RunSta(() =>
        {
            var actsVm = new ActsViewModel { SuppressDialogs = true };
            var catalog = EmptyCatalog("Закреплённая область");
            var data = new ObjectData(catalog, () => [], history: new UndoRedoStack());

            var m1 = new ObjectMaterial { ObjectId = catalog.Site.Id, DisplayName = "А-Блок маркер", LocalBrand = "маркер-1" };
            var m2 = new ObjectMaterial { ObjectId = catalog.Site.Id, DisplayName = "Б-Блок маркер", LocalBrand = "маркер-2" };
            var m3 = new ObjectMaterial { ObjectId = catalog.Site.Id, DisplayName = "В-Блок маркер", LocalBrand = "маркер-3" };
            data.ObjectMaterials.Add(m1);
            data.ObjectMaterials.Add(m2);
            data.ObjectMaterials.Add(m3);

            var gridVm = new RecordGridViewModel<ObjectMaterial>(actsVm, data.ObjectMaterials, "Материалы", "DisplayName",
                rowIdentitySelector: m => m.Id) { SuppressDialogs = true };

            var surface = new DynamicGridSurface(
                () => gridVm.RowsView.OfType<IGridRow>().ToArray(),
                ["DisplayName", "Brand", "Note"]);
            gridVm.AttachSurface(surface);

            // A) Режим «Выделенные ячейки»: закрепляем только DisplayName у m1 и m3 (индексы 0 и 2)
            surface.CurrentColumnKey = "DisplayName";
            surface.SelectedCells = [new GridCell(0, 0), new GridCell(2, 0)];
            gridVm.Find(replace: true);
            gridVm.FindScopeIndex = 2; // Выделенные ячейки
            gridVm.FindText = "маркер";
            gridVm.ReplaceText = "ЗАМЕНА";
            Assert.Equal(2, gridVm.FindMatchCount);

            // Меняем выделение на другую ячейку, сортируем в обратном порядке, переставляем колонки и фильтруем m3!
            surface.SelectedCells = [new GridCell(1, 1)]; // чужое выделение (Brand у m2) не должно подхватиться!
            gridVm.SetSort([new ColumnSort("DisplayName", Descending: true)]);
            surface.ColumnKeys = ["Note", "Brand", "DisplayName"]; // переставили колонки!
            gridVm.QuickSearch = "А-Блок"; // отфильтровали так, что остался только m1
            gridVm.ApplyFilterNow();

            // Замена должна затронуть ТОЛЬКО m1.DisplayName (m3 скрыт фильтром, m2 не был в закреплённой области, Brand не тронут!)
            Assert.True(gridVm.ExecuteReplace(all: true));
            Assert.Equal("А-Блок ЗАМЕНА", m1.DisplayName);
            Assert.Equal("Б-Блок маркер", m2.DisplayName);
            Assert.Equal("В-Блок маркер", m3.DisplayName);
            Assert.Equal("маркер-1", m1.LocalBrand);
            Assert.Equal("маркер-2", m2.LocalBrand);

            // B) Режим «Текущий столбец»: закрепляем Brand, затем СКРЫВАЕМ колонку Brand → 0 совпадений, не падает на всю таблицу!
            gridVm.ClearFilters();
            gridVm.SetSort([]);
            surface.ColumnKeys = ["DisplayName", "Brand", "Note"];
            surface.CurrentColumnKey = "Brand";
            surface.SelectedCells = [new GridCell(0, 1)];
            gridVm.Find(replace: true);
            gridVm.FindScopeIndex = 1; // Текущий столбец = Brand
            gridVm.FindText = "маркер";
            gridVm.ReplaceText = "НОВОЕ";
            Assert.Equal(3, gridVm.FindMatchCount);

            // Переставляем колонки — Brand переместился на индекс 0, область всё ещё строго Brand
            surface.ColumnKeys = ["Brand", "DisplayName", "Note"];
            gridVm.RefreshFindMatches(refreshSnapshot: true, captureScope: false);
            Assert.Equal(3, gridVm.FindMatchCount);

            // Скрываем Brand — область даёт 0 совпадений и НИЧЕГО не заменяет в DisplayName!
            surface.ColumnKeys = ["DisplayName", "Note"];
            Assert.False(gridVm.ExecuteReplace(all: true));
            Assert.Equal("Б-Блок маркер", m2.DisplayName);
            Assert.Equal("маркер-1", m1.LocalBrand);
        });
    }

    [Fact]
    public void MaterialsWorkspace_three_modes_and_jump_to_material_with_context_return()
    {
        RunSta(() =>
        {
            var (_, data, matVm) = CreateMaterialsHarness();
            var m1 = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = data.Catalog.Site.Id, DisplayName = "Труба Ду50" }).Item;
            var d1 = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Паспорт", Number = "П-50", HasAttentionMark = true };
            m1.Documents.Add(d1);

            var m2 = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = data.Catalog.Site.Id, DisplayName = "Задвижка чугунная" }).Item;
            var d2 = new MaterialDocument
            {
                Scope = MaterialDocumentScope.Object,
                Kind = "Сертификат",
                Number = "С-EXP",
                Dates = new(null, null, new MaterialDate(new(2020, 5, 1), DocumentDateMeaning.Expiration)),
            };
            m2.Documents.Add(d2);
            data.InvalidateAllObjectDocuments();

            // Режим 1: реестр материалов объекта
            Assert.True(matVm.IsObjectRegistryVisible);
            Assert.False(matVm.IsSelectedObjectDocumentsVisible);
            Assert.False(matVm.IsAllDocumentsVisible);

            // Режим 2: полноширинная таблица документов выбранного материала
            matVm.ObjectMaterials!.SelectRow(matVm.ObjectMaterials.Table.RowOf(m1), "DisplayName");
            matVm.OpenSelectedDocumentsTableCommand.Execute(null);
            Assert.True(matVm.IsSelectedObjectDocumentsVisible);
            Assert.False(matVm.IsObjectRegistryVisible);
            matVm.CloseSelectedDocumentsTableCommand.Execute(null);
            Assert.True(matVm.IsObjectRegistryVisible);

            // Режим 3: общий реестр всех документов объекта с быстрым фильтром «Истёк срок»
            matVm.ShowAllDocumentsCommand.Execute(null);
            Assert.True(matVm.IsAllDocumentsVisible);
            Assert.Equal(2, matVm.AllObjectDocuments!.TotalCount);

            matVm.AllDocsQuickFilter = AllObjectDocumentsQuickFilter.Expired;
            Assert.Equal(1, matVm.AllObjectDocuments.VisibleCount);
            Assert.True(matVm.AllObjectDocuments.HasActiveFilters);
            Assert.Contains(matVm.AllObjectDocuments.ActiveFilters, c => c.Key == "AllDocsQuickFilter");

            var expiredRow = matVm.AllObjectDocuments.RowsView.OfType<RecordRow<ObjectDocumentEntry>>().Single();
            matVm.AllObjectDocuments.SelectRow(expiredRow, "MaterialName");

            // Переход к родительскому материалу m2
            matVm.JumpToMaterialFromAllDocumentsCommand.Execute(null);
            Assert.True(matVm.IsObjectRegistryVisible);
            Assert.True(matVm.CanReturnToAllDocuments);
            Assert.Same(m2, matVm.ObjectMaterials.Current);
            Assert.Same(d2, matVm.ObjectDocuments!.Current);

            // Возврат в «Все документы объекта» с сохранением фильтра и выбранного документа
            matVm.ReturnToAllDocumentsCommand.Execute(null);
            Assert.True(matVm.IsAllDocumentsVisible);
            Assert.False(matVm.CanReturnToAllDocuments);
            Assert.Equal(AllObjectDocumentsQuickFilter.Expired, matVm.AllDocsQuickFilter);
            Assert.Equal(d2.Id, matVm.AllObjectDocuments.Current?.DocumentId);

            matVm.Detach();
        });
    }

    [Fact]
    public void MaterialsWorkspace_bulk_edit_across_different_materials_undo_redo_save_and_reopen_sqlite()
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-h33-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            RunSta(() =>
            {
                var workspace = new FileSystemObjectWorkspace(root);
                var actsVm = new ActsViewModel { SuppressDialogs = true };
                ObjectLocation location;
                Guid localMatId, linkedMatId, docLocal1Id, docLocal2Id;

                using (var shell = new ShellViewModel(workspace, new AosrDocumentRenderer(), actsVm))
                {
                    location = shell.CreateObject("Тестовый объект H33", "Адрес")!;
                    var data = actsVm.Data!;
                    var matVm = shell.Materials;

                    // 2 разных материала: локальный и из общей библиотеки
                    var localMat = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = data.Catalog.Site.Id, DisplayName = "Швеллер 12П" }).Item;
                    var dLocal1 = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Сертификат", Number = "ШВ-001", SheetCount = 2 };
                    localMat.Documents.Add(dLocal1);

                    var card = data.CreateCard("Болт М12", "Метизный завод");
                    card.Documents.Add(new MaterialDocument { Scope = MaterialDocumentScope.Shared, Kind = "Декларация", Number = "ОБЩ-М12", SheetCount = 1 });
                    var linkedMat = data.AddToObject(card);
                    var dLocal2 = new MaterialDocument { Scope = MaterialDocumentScope.Object, Kind = "Паспорт партии", Number = "БЛ-002", SheetCount = 3 };
                    linkedMat.Documents.Add(dLocal2);
                    data.InvalidateAllObjectDocuments();

                    localMatId = localMat.Id;
                    linkedMatId = linkedMat.Id;
                    docLocal1Id = dLocal1.Id;
                    docLocal2Id = dLocal2.Id;

                    // Открываем Режим 3 и отмечаем (☑) документы разных материалов (независимо от выделения)
                    matVm.ShowAllDocumentsCommand.Execute(null);
                    var allDocs = matVm.AllObjectDocuments!;
                    var entry1 = allDocs.Table.Rows.Single(r => r.Item.DocumentId == dLocal1.Id).Item;
                    var entry2 = allDocs.Table.Rows.Single(r => r.Item.DocumentId == dLocal2.Id).Item;
                    var entryShared = allDocs.Table.Rows.Single(r => r.Item.Document.Scope == MaterialDocumentScope.Shared).Item;

                    allDocs.SetMarked(entry1, true);
                    allDocs.SetMarked(entry2, true);
                    Assert.Equal(2, allDocs.MarkedCount);

                    // Пакетная операция по отмеченным документам разных материалов
                    matVm.BatchSetDocsAttentionCommand.Execute(null);
                    Assert.True(dLocal1.HasAttentionMark);
                    Assert.True(dLocal2.HasAttentionMark);
                    Assert.False(entryShared.Document.HasAttentionMark);

                    // Прямая массовая правка реквизитов документов РАЗНЫХ материалов в сводном реестре
                    var bulkPlan = allDocs.Table.PlanCells(
                    [
                        (allDocs.Table.RowOf(entry1)!, "Number", "ШВ-001-ПРОВ"),
                        (allDocs.Table.RowOf(entry2)!, "Number", "БЛ-002-ПРОВ"),
                    ], "Массовая правка разных материалов");
                    Assert.True(bulkPlan.Summary.CanApply);
                    Assert.True(bulkPlan.Apply());

                    // Пакетное исключение снимка общего документа на объекте
                    allDocs.ClearMarked();
                    allDocs.SetMarked(entryShared, true);
                    matVm.BatchExcludeDocsUsedCommand.Execute(null);
                    Assert.False(linkedMat.Uses(entryShared.Document));

                    // Undo / Redo всей цепочки
                    allDocs.Undo();
                    Assert.True(linkedMat.Uses(entryShared.Document));
                    allDocs.Redo();
                    Assert.False(linkedMat.Uses(entryShared.Document));

                    // Сохраняем в SQLite
                    Assert.True(actsVm.Save());
                }

                // Переоткрываем объект из SQLite с нуля и проверяем сохранность всех правок
                var actsVm2 = new ActsViewModel { SuppressDialogs = true };
                using (var shell2 = new ShellViewModel(workspace, new AosrDocumentRenderer(), actsVm2))
                {
                    shell2.OpenObjectCommand.Execute(location);
                    var catalog2 = actsVm2.Data!.Catalog;
                    var savedLocal = catalog2.ObjectMaterials.Single(m => m.Id == localMatId);
                    var savedLinked = catalog2.ObjectMaterials.Single(m => m.Id == linkedMatId);

                    Assert.Equal("ШВ-001-ПРОВ", savedLocal.Documents.Single(d => d.Id == docLocal1Id).Number);
                    Assert.True(savedLocal.Documents.Single(d => d.Id == docLocal1Id).HasAttentionMark);
                    Assert.Equal("БЛ-002-ПРОВ", savedLinked.Documents.Single(d => d.Id == docLocal2Id).Number);
                    Assert.True(savedLinked.Documents.Single(d => d.Id == docLocal2Id).HasAttentionMark);
                    var savedSharedDoc = savedLinked.CardSnapshot!.Documents.Single();
                    Assert.Equal("ОБЩ-М12", savedSharedDoc.Number);
                    Assert.False(savedLinked.Uses(savedSharedDoc));
                }
            });
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void MaterialInspector_bidirectional_sync_and_shared_snapshot_readonly_protection()
    {
        RunSta(() =>
        {
            var (_, data, matVm) = CreateMaterialsHarness();

            var localMat = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = data.Catalog.Site.Id, DisplayName = "Краска ПФ-115" }).Item;
            matVm.ObjectMaterials!.SelectRow(matVm.ObjectMaterials.Table.RowOf(localMat), "DisplayName");
            Assert.True(matVm.Inspector.HasSelection);
            Assert.True(matVm.Inspector.AreCatalogFieldsEditable);

            // Правка в инспекторе сразу обновляет таблицу материалов и поддерживает Undo
            matVm.Inspector.DisplayName = "Краска ПФ-115 серая";
            matVm.Inspector.Brand = "ГОСТ 6465";
            matVm.Inspector.IsReadyForAosr = true;
            Assert.Equal("Краска ПФ-115 серая", localMat.DisplayName);
            Assert.Equal("ГОСТ 6465", localMat.LocalBrand);
            Assert.True(localMat.IsReadyForAosr);

            matVm.ObjectMaterials.Undo();
            matVm.Inspector.Refresh();
            Assert.False(localMat.IsReadyForAosr);

            // Для материала-снимка общей библиотеки характеристики защищены
            var card = data.CreateCard("Грунтовка ГФ-021", "Лакокраска", "ГФ-021");
            var linkedMat = data.AddToObject(card);
            matVm.ObjectMaterials.SelectRow(matVm.ObjectMaterials.Table.RowOf(linkedMat), "DisplayName");
            Assert.False(matVm.Inspector.AreCatalogFieldsEditable);
            Assert.True(matVm.Inspector.AreCatalogFieldsReadOnly);

            matVm.Inspector.Brand = "ПОПЫТКА-ПРАВКИ";
            Assert.Equal("ГФ-021", data.Catalog.ObjectCard(linkedMat)?.Brand);

            // А название на объекте (по смете) редактируется свободно!
            matVm.Inspector.DisplayName = "Грунтовка антикоррозийная (по смете)";
            Assert.Equal("Грунтовка антикоррозийная (по смете)", linkedMat.DisplayName);
            Assert.Equal("Грунтовка ГФ-021", card.Name);

            matVm.Detach();
        });
    }

    [Fact]
    public void ShellViewModel_hides_ShellInspector_on_Materials_and_Acts_without_duplication()
    {
        string root = Path.Combine(Path.GetTempPath(), "docset-h33-shell-" + Guid.NewGuid().ToString("N")[..8]);
        bool prevCollapsed = UiSettings.Current.InspectorCollapsed;
        Directory.CreateDirectory(root);
        try
        {
            RunSta(() =>
            {
                var workspace = new FileSystemObjectWorkspace(root);
                var actsVm = new ActsViewModel { SuppressDialogs = true };
                using var shell = new ShellViewModel(workspace, new AosrDocumentRenderer(), actsVm);
                var loc = shell.CreateObject("Оболочка H33", "Адрес");
                Assert.NotNull(loc);

                shell.IsInspectorOpen = true;
                foreach (var section in new[] { ShellSection.Design, ShellSection.Normative, ShellSection.Organizations, ShellSection.People })
                {
                    shell.Section = section;
                    Assert.False(shell.IsShellInspectorVisible);
                }
                shell.Section = ShellSection.Schemes;
                Assert.True(shell.IsShellInspectorVisible);

                shell.Section = ShellSection.Acts;
                Assert.False(shell.IsShellInspectorVisible);

                shell.Section = ShellSection.Materials;
                Assert.False(shell.IsShellInspectorVisible);
                Assert.True(shell.IsInspectorVisible);

                // Синхронизация закрытия инспектора из UiSettings
                UiSettings.Current.InspectorCollapsed = true;
                Assert.False(shell.IsInspectorOpen);
                UiSettings.Current.InspectorCollapsed = false;
                Assert.True(shell.IsInspectorOpen);
                Assert.False(shell.IsShellInspectorVisible);
            });
        }
        finally
        {
            UiSettings.Current.InspectorCollapsed = prevCollapsed;
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void MaterialsWorkspace_synthetic_10000_materials_30000_documents_benchmark_and_memory()
    {
        const int materialCount = 10_000;
        const int docsPerMaterial = 3;
        RunSta(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long memBefore = GC.GetTotalMemory(true);

            var swSeed = Stopwatch.StartNew();
            var catalog = EmptyCatalog("Бенчмарк 10000 материалов");
            for (int i = 0; i < materialCount; i++)
            {
                var mat = new ObjectMaterial
                {
                    ObjectId = catalog.Site.Id,
                    LegacyId = i + 1,
                    DisplayName = $"Материал синтетический № {i + 1:D5}",
                    LocalBrand = $"М-{(i % 50) + 1}",
                    LocalManufacturer = $"Завод-{(i % 25) + 1}",
                    LocalCategory = $"Категория-{(i % 10) + 1}",
                    LocalUnit = "шт",
                    IsReadyForAosr = i % 3 == 0,
                    NeedsAttention = i % 30 == 0,
                };
                for (int d = 0; d < docsPerMaterial; d++)
                {
                    mat.Documents.Add(new MaterialDocument
                    {
                        Scope = MaterialDocumentScope.Object,
                        Kind = d switch { 0 => "Сертификат соответствия", 1 => "Паспорт качества", _ => "Декларация" },
                        Number = $"DOC-{i + 1:D5}-{d + 1}",
                        SheetCount = (d % 4) + 1,
                        HasAttentionMark = i % 40 == 0 && d == 0,
                        Dates = d == 2 && i % 20 == 0
                            ? new(null, null, new MaterialDate(new(2020, 1, 1), DocumentDateMeaning.Expiration))
                            : new(new MaterialDate(new(2026, 5, 1), DocumentDateMeaning.Issue), null, new MaterialDate(new(2030, 5, 1), DocumentDateMeaning.Expiration)),
                    });
                }
                catalog.AddObjectMaterial(mat);
            }
            swSeed.Stop();

            var swOpen = Stopwatch.StartNew();
            var actsVm = new ActsViewModel { SuppressDialogs = true };
            var data = new ObjectData(catalog, () => [], history: new UndoRedoStack());
            var matVm = new MaterialsViewModel(actsVm, data);
            swOpen.Stop();

            Assert.Equal(materialCount, matVm.ObjectMaterials!.TotalCount);
            Assert.False(data.IsAllObjectDocumentsLoaded); // ленивая загрузка!

            // Выбор материала и построение 6 секций инспектора
            var swSelect = Stopwatch.StartNew();
            matVm.ObjectMaterials.SelectRow(matVm.ObjectMaterials.Table.Rows[5000], "DisplayName");
            swSelect.Stop();
            Assert.Equal(6, matVm.Inspector.OrderedSections.Count);

            // Открытие Режима 3 («Все документы объекта» — 30 000 строк)
            var swAllDocs = Stopwatch.StartNew();
            matVm.ShowAllDocumentsCommand.Execute(null);
            swAllDocs.Stop();
            Assert.Equal(materialCount * docsPerMaterial, matVm.AllObjectDocuments!.TotalCount);

            // Быстрый фильтр «Истёк срок» на 30 000 документах
            var swFilter = Stopwatch.StartNew();
            matVm.AllDocsQuickFilter = AllObjectDocumentsQuickFilter.Expired;
            swFilter.Stop();
            Assert.Equal(500, matVm.AllObjectDocuments.VisibleCount);
            matVm.AllDocsQuickFilter = AllObjectDocumentsQuickFilter.All;

            // Сортировка 30 000 документов по номеру
            var swSort = Stopwatch.StartNew();
            matVm.AllObjectDocuments.SetSort([new ColumnSort("Number", Descending: true)]);
            swSort.Stop();

            // Немодальный поиск по 30 000 документам
            var swFind = Stopwatch.StartNew();
            matVm.AllObjectDocuments.Find(replace: false);
            matVm.AllObjectDocuments.FindText = "DOC-05000";
            swFind.Stop();
            Assert.Equal(3, matVm.AllObjectDocuments.FindMatchCount);
            matVm.AllObjectDocuments.IsFindBarOpen = false;

            // Массовое редактирование 100 документов из 100 разных материалов + Undo/Redo
            var swBulk = Stopwatch.StartNew();
            var batch = Enumerable.Range(0, 100)
                .Select(i => (matVm.AllObjectDocuments.Table.Rows[i * docsPerMaterial], "Number", $"BENCH-{i + 1:D3}"))
                .ToArray();
            var plan = matVm.AllObjectDocuments.Table.PlanCells(batch, "Бенчмарк правки 100 документов");
            Assert.True(plan.Summary.CanApply);
            Assert.True(plan.Apply());
            matVm.AllObjectDocuments.Undo();
            matVm.AllObjectDocuments.Redo();
            swBulk.Stop();

            long memAfter = GC.GetTotalMemory(true);
            long workingSetMb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
            long managedDeltaMb = Math.Max(0, (memAfter - memBefore) / (1024 * 1024));

            output.WriteLine($"H33-BENCH-10K: seed={swSeed.ElapsedMilliseconds}ms, initVm={swOpen.ElapsedMilliseconds}ms, " +
                $"select+inspector={swSelect.ElapsedMilliseconds}ms, allDocs30k={swAllDocs.ElapsedMilliseconds}ms, " +
                $"filterExpired={swFilter.ElapsedMilliseconds}ms, sort30k={swSort.ElapsedMilliseconds}ms, " +
                $"find30k={swFind.ElapsedMilliseconds}ms, bulk100+UndoRedo={swBulk.ElapsedMilliseconds}ms, " +
                $"managedDelta={managedDeltaMb}MB, workingSet={workingSetMb}MB");

            matVm.Detach();

            Assert.True(swOpen.ElapsedMilliseconds < 10_000, $"Init 10k materials took {swOpen.ElapsedMilliseconds}ms");
            Assert.True(swAllDocs.ElapsedMilliseconds < 10_000, $"Load 30k docs took {swAllDocs.ElapsedMilliseconds}ms");
            Assert.True(swFilter.ElapsedMilliseconds < 3_000, $"Filter 30k docs took {swFilter.ElapsedMilliseconds}ms");
            Assert.True(swBulk.ElapsedMilliseconds < 3_000, $"Bulk 100 docs + Undo/Redo took {swBulk.ElapsedMilliseconds}ms");
        });
    }

    private static ObjectCatalog EmptyCatalog(string name) =>
        new(new ObjectSite { Name = name }, [], [], [], [], [], [], [], []);

    private static (ActsViewModel Acts, ObjectData Data, MaterialsViewModel Materials) CreateMaterialsHarness()
    {
        var actsVm = new ActsViewModel { SuppressDialogs = true };
        var catalog = EmptyCatalog("Учебный объект");
        var data = new ObjectData(catalog, () => [], history: new UndoRedoStack());
        var matVm = new MaterialsViewModel(actsVm, data);
        return (actsVm, data, matVm);
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private sealed class DynamicGridSurface(Func<IReadOnlyList<IGridRow>> rowsProvider, IReadOnlyList<string> initialColumns) : IGridSurface
    {
        public IReadOnlyList<string> ColumnKeys { get; set; } = initialColumns;
        public IReadOnlyList<GridCell> SelectedCells { get; set; } = [];
        public IReadOnlyList<IGridRow> SelectedRows { get; set; } = [];
        public IGridRow? CurrentRow { get; set; }
        public string? CurrentColumnKey { get; set; }

        public void CommitEdit() { }
        public void ShowSort(IReadOnlyList<ColumnSort> keys) { }
        public void FocusCell(IGridRow row, string columnKey)
        {
            CurrentRow = row;
            CurrentColumnKey = columnKey;
        }

        public GridSelectionSnapshot CaptureSelection()
        {
            var rows = rowsProvider();
            return new GridSelectionSnapshot(rows, ColumnKeys, SelectedCells, SelectedRows, CurrentRow, CurrentColumnKey);
        }
    }
}
