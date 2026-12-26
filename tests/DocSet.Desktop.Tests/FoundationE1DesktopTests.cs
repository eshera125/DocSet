using System.IO;
using DocSet.Application.Acts;
using DocSet.Application.Commands;
using DocSet.Desktop.ViewModels;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;
using static DocSet.Desktop.Tests.DesktopHarness;

namespace DocSet.Desktop.Tests;

public sealed class FoundationE1DesktopTests
{
    [Fact]
    public void E01_Declining_signed_correction_Redo_preserves_Signed_state_counts_and_allows_subsequent_confirmed_Redo() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект E-01 Desktop", "Адрес");
        var session = h.Acts.Session!;
        var site = session.Catalog.Site;
        var org = new Organization { Name = "ООО «Подряд»" };
        var person = new Person { FullName = "Инженер И.И." };
        var assignment = new PersonAssignment { PersonId = person.Id, OrganizationId = org.Id, ObjectId = site.Id, Position = "Инженер" };
        session.Catalog.AddOrganization(org);
        session.Catalog.AddPerson(person);
        session.Catalog.AddAssignment(assignment);
        site.CustomerId = site.GeneralContractorId = org.Id;
        var design = new DesignDocument { ObjectId = site.Id, Code = "РД-1", Section = "КЖ" };
        session.Catalog.AddDesignDocument(design);

        h.Acts.AddRow();
        var row = h.Acts.CurrentRow!;
        row.NumberText = "1";
        row.WorkName = "Подписанная работа";
        row.StartDateText = "01.10.2026";
        row.EndDateText = "02.10.2026";
        row.ActDateText = "03.10.2026";
        row.Act.SetSignatory(SignatoryRole.CustomerSupervisor, assignment.Id);
        row.Act.SetSignatory(SignatoryRole.GeneralContractor, assignment.Id);
        row.Act.SetSignatory(SignatoryRole.GeneralContractorSupervisor, assignment.Id);
        row.Act.AddDesign(design.Id, true, true);
        Assert.True(h.Acts.Save());

        h.Acts.GenerateCurrent();
        row.Status = "Подписан";
        Assert.True(h.Acts.Save());

        h.Acts.ConfirmOperation = _ => true;
        row.WorkName = "Правка в корректировке";
        Assert.Equal((2, 0), (session.EditingHistory.UndoCount, session.EditingHistory.RedoCount));

        h.Acts.Undo();
        h.Acts.Undo();
        Assert.Equal(ActStatus.Signed, row.Act.Status);
        Assert.Equal((0, 2), (session.EditingHistory.UndoCount, session.EditingHistory.RedoCount));

        // Отказ от повторного подтверждения при Redo:
        h.Acts.ConfirmOperation = _ => false;
        h.Acts.Redo();
        Assert.Equal(ActStatus.Signed, row.Act.Status);
        Assert.Equal("Подписанная работа", row.WorkName);
        Assert.Equal((0, 2), (session.EditingHistory.UndoCount, session.EditingHistory.RedoCount));
        h.Acts.AutosaveDraft();
        Assert.Null(session.WrittenDraft);

        // Повторная попытка Redo с подтверждением проходит штатно:
        h.Acts.ConfirmOperation = _ => true;
        h.Acts.Redo();
        h.Acts.Redo();
        Assert.Equal(ActStatus.Draft, row.Act.Status);
        Assert.Equal(2, row.Act.Lifecycle.RevisionNumber);
        Assert.Equal("Правка в корректировке", row.WorkName);
        Assert.Equal((2, 0), (session.EditingHistory.UndoCount, session.EditingHistory.RedoCount));
    });

    [Fact]
    public void E02_Mass_ApplyStatus_rejects_mixed_protected_or_invalid_rows_without_partial_mutation() => Sta(() =>
    {
        using var h = new DesktopHarness();
        h.Shell.CreateObject("Объект E-02 Статусы", "Адрес");
        h.Acts.AddRow();
        var draftRow = h.Acts.CurrentRow!;
        draftRow.WorkName = "Рабочий черновик";
        h.Acts.AddRow();
        var cancelledRow = h.Acts.CurrentRow!;
        cancelledRow.WorkName = "Отменяемый акт";
        Assert.True(h.Acts.Save());

        cancelledRow.Status = "Отменён";
        Assert.Equal(ActStatus.Cancelled, cancelledRow.Act.Status);
        Assert.True(h.Acts.Save());

        // Массовая смена статуса для диапазона [Draft, Cancelled] не должна частично менять Draft-строку!
        h.ActsSurface.Selected.Clear();
        h.ActsSurface.Selected.AddRange([draftRow, cancelledRow]);
        h.Acts.ApplyStatus("Готов");

        Assert.Equal(ActStatus.Draft, draftRow.Act.Status);
        Assert.Equal(ActStatus.Cancelled, cancelledRow.Act.Status);
        Assert.False(h.Acts.Editor.History.CanUndo);
    });

    [Fact]
    public void E04_Valid_to_invalid_Undo_Redo_Autosave_Crash_Restore_preserves_working_input_and_errors() => Sta(() =>
    {
        string sharedRoot = Path.Combine(Path.GetTempPath(), "docset-fe1-draft-" + Guid.NewGuid().ToString("N"));
        try
        {
            Guid actId, docId, matId;
            using (var h1 = new DesktopHarness(sharedRoot))
            {
                var loc = h1.Shell.CreateObject("Объект E-04", "Адрес 1")!;
                h1.Acts.AddRow();
                var row = h1.Acts.CurrentRow!;
                actId = row.ActId;
                row.NumberText = "7";
                row.WorkName = "Устройство стяжки";
                row.Act.Quantity = 12.5000m;
                row.ActDateText = "10.10.2026";

                h1.Acts.AddRow();
                var scaleRow = h1.Acts.CurrentRow!;
                Guid scaleActId = scaleRow.ActId;
                scaleRow.NumberText = "8";
                scaleRow.WorkName = "Точный масштаб";
                scaleRow.Act.Quantity = 12.5000m;

                var data = h1.Acts.Data!;
                var org = data.Organizations.Add(new Organization { Name = "ООО «Проверка E-04»" }).Item;
                var person = data.Persons.Add(new Person { FullName = "Ответственный Р.Р.", CurrentOrganizationId = org.Id, CurrentPosition = "Прораб" }).Item;
                var assignRow = data.Assignments.AddRow();
                assignRow["Person"] = person.FullName;
                Guid assignId = assignRow.Item.Id;

                var mat = data.ObjectMaterials.Add(new ObjectMaterial { ObjectId = h1.Acts.Session!.Catalog.Site.Id, DisplayName = "Бетон В25" }).Item;
                matId = mat.Id;
                data.SelectObjectMaterial(mat);
                var doc = data.ObjectDocuments.AddRow().Item;
                doc.Kind = "Паспорт";
                doc.Number = "П-77";
                doc.SheetCount = 4;
                docId = doc.Id;
                Assert.True(h1.Acts.Save());

                // Проверяем разграничение локального Undo активного TextBox и общей истории сеанса:
                // когда источник события — сам TextBox или его потомок, MainWindow.TryHandleWorkspaceUndoRedo не перехватывает Ctrl+Z,
                // оставляя его локальной истории активного текстового редактора; вне текстового ввода Ctrl+Z выполняет шаг истории сеанса.
                row.WorkName = "Завершённая правка до локального ввода";
                Assert.Equal(1, h1.Acts.Session.EditingHistory.UndoCount);
                var localBox = new System.Windows.Controls.TextBox();
                var binding = new System.Windows.Data.Binding(nameof(ActRow.WorkName))
                {
                    Source = row,
                    Mode = System.Windows.Data.BindingMode.TwoWay,
                    UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.LostFocus,
                };
                localBox.SetBinding(System.Windows.Controls.TextBox.TextProperty, binding);
                Assert.True(MainWindow.IsActiveTextInput(localBox));
                Assert.True(MainWindow.IsActiveTextInput(new System.Windows.Controls.ComboBox()));
                localBox.Text = "Черновой незавершённый набор";
                Assert.False(MainWindow.TryHandleWorkspaceUndoRedo(
                    h1.Shell, localBox, System.Windows.Input.Key.Z, System.Windows.Input.ModifierKeys.Control));
                Assert.False(MainWindow.TryHandleWorkspaceUndoRedo(
                    h1.Shell, localBox, System.Windows.Input.Key.Y, System.Windows.Input.ModifierKeys.Control));
                Assert.Equal(1, h1.Acts.Session.EditingHistory.UndoCount);
                Assert.Equal("Завершённая правка до локального ввода", row.WorkName);
                Assert.Equal("Черновой незавершённый набор", localBox.Text);

                var nonTextTarget = new System.Windows.Controls.Button();
                Assert.True(MainWindow.TryHandleWorkspaceUndoRedo(
                    h1.Shell, nonTextTarget, System.Windows.Input.Key.Z, System.Windows.Input.ModifierKeys.Control));
                Assert.Equal(0, h1.Acts.Session.EditingHistory.UndoCount);
                Assert.Equal("Устройство стяжки", row.WorkName);
                h1.Acts.Session.EditingHistory.Clear();

                // Сценарий E-04: корректное значение -> невалидный ввод -> Undo -> Redo -> автосохранение -> аварийное завершение -> восстановление.
                row.VolumeText = "некорректный_объём";
                row.ActDateText = "31.02.2026";
                scaleRow.VolumeText = "ошибка_масштаба";
                assignRow["Person"] = string.Empty; // Явный пустой невалидный ввод в справочнике назначений
                data.SelectObjectMaterial(mat);
                var docRow = Assert.Single(data.ObjectDocuments.Rows);
                docRow["Sheets"] = "ноль_листов";

                // Undo всех пяти невалидных правок -> возвращаются точные типизированные значения (включая масштаб 12.5000m) без ошибок.
                for (int i = 0; i < 5; i++) h1.Acts.Undo();
                Assert.Equal(12.5000m, row.Volume);
                Assert.Equal("12.5000", row.Volume!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Assert.Equal(12.5000m, scaleRow.Volume);
                Assert.Equal("12.5000", scaleRow.Volume!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Assert.Equal(new DateOnly(2026, 10, 10), row.Act.ActDate);
                Assert.False(row.HasErrors);
                Assert.Equal(person.Id, assignRow.Item.PersonId);
                Assert.False(assignRow.HasErrors);
                Assert.Equal(4, docRow.Item.SheetCount);
                Assert.False(docRow.HasErrors);

                // Redo первых двух и последних двух правок, оставляя scaleRow в 12.5000m?
                // Проверим полный Redo (все 5), а затем 1 изменение? Нет: сделаем Redo всех 5, потом Undo только на scaleRow?
                // В стеке порядок: row.Volume, row.ActDate, scaleRow.Volume, assignRow.Person, docRow.Sheets.
                // Выполним Redo всех пяти правок -> снова невалидный ввод и ошибки валидации; у scaleRow проверим восстановление точного масштаба на отдельном поле до невалидных правок.
                for (int i = 0; i < 5; i++) h1.Acts.Redo();
                Assert.Equal("некорректный_объём", row.VolumeText);
                Assert.Equal("31.02.2026", row.ActDateText);
                Assert.Equal("ошибка_масштаба", scaleRow.VolumeText);
                Assert.Equal(string.Empty, assignRow["Person"]);
                Assert.NotNull(assignRow.GetInputError("Person"));
                Assert.Equal("ноль_листов", docRow["Sheets"]);
                Assert.True(row.HasErrors);
                Assert.True(docRow.HasErrors);

                // Вернём scaleRow точное значение 12.5000m? Нет: в Undo выше мы уже доказали сохранение масштаба 12.5000m;
                // зададим scaleRow "12,5000" для проверки сохранения масштаба через WorkingDraft!
                scaleRow.VolumeText = "12,5000";
                Assert.Equal("12.5000", scaleRow.Volume!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));

                // Автосохранение черновика и имитация аварийного завершения (закрываем без Save и без DiscardWrittenDraft).
                h1.Acts.AutosaveDraft();
                Assert.NotNull(h1.Acts.Session.WrittenDraft);
                _ = (loc, scaleActId, assignId);
            }

            // Новый процесс открывает объект и восстанавливает WorkingDraft:
            using (var h2 = new DesktopHarness(sharedRoot))
            {
                h2.Shell.OfferDraft = s =>
                {
                    var entry = Assert.Single(s.ReadDrafts());
                    return s.RestoreDraft(entry);
                };
                h2.OpenRecent();

                Assert.False(h2.Acts.Session!.EditingHistory.CanUndo);
                Assert.False(h2.Acts.Session.EditingHistory.CanRedo);

                var restoredActRow = h2.Acts.Editor.Rows.Single(r => r.ActId == actId);
                Assert.Equal("некорректный_объём", restoredActRow.VolumeText);
                Assert.Null(restoredActRow.Volume);
                Assert.NotNull(restoredActRow.GetInputError(ColumnKeys.Volume));
                Assert.Equal("31.02.2026", restoredActRow.ActDateText);
                Assert.Null(restoredActRow.Act.ActDate);
                Assert.NotNull(restoredActRow.GetInputError(ColumnKeys.ActDate));

                var restoredScaleRow = h2.Acts.Editor.Rows.Single(r => r.ActId != actId);
                Assert.Equal(12.5000m, restoredScaleRow.Volume);
                Assert.Equal("12.5000", restoredScaleRow.Volume!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));

                var restoredAssignRow = Assert.Single(h2.Acts.Data!.Assignments.Rows);
                Assert.Equal(string.Empty, restoredAssignRow["Person"]);
                Assert.NotNull(restoredAssignRow.GetInputError("Person"));

                var restoredMat = h2.Acts.Data.Catalog.ObjectMaterial(matId)!;
                h2.Acts.Data.SelectObjectMaterial(restoredMat);
                var restoredDocRow = Assert.Single(h2.Acts.Data.ObjectDocuments.Rows);
                Assert.Equal(docId, restoredDocRow.Item.Id);
                Assert.Equal("ноль_листов", restoredDocRow["Sheets"]);
                Assert.NotNull(restoredDocRow.GetInputError("Sheets"));

                // Невалидный восстановленный ввод блокирует штатное сохранение до исправления:
                Assert.False(h2.Acts.Save());

                restoredActRow.VolumeText = "25,75";
                restoredActRow.ActDateText = "10.10.2026";
                restoredAssignRow["Person"] = "Ответственный Р.Р.";
                restoredDocRow["Sheets"] = "4";
                Assert.True(h2.Acts.Save());
            }
        }
        finally
        {
            if (Directory.Exists(sharedRoot))
            {
                try { Directory.Delete(sharedRoot, recursive: true); }
                catch (IOException) { }
            }
        }
    });

    [Fact]
    public void E05_Section_switch_commits_pending_records_and_cross_tab_Undo_Redo_preserves_material_document_contexts() => Sta(() =>
    {
        string sharedRoot = Path.Combine(Path.GetTempPath(), "docset-fe1-e05-" + Guid.NewGuid().ToString("N"));
        try
        {
            Guid matAId, matBId, docAId, docBId;
            using (var h = new DesktopHarness(sharedRoot))
            {
                h.Shell.CreateObject("Объект E-05 Вкладки", "Адрес");
                int commitCalls = 0;
                h.Shell.CommitVisibleRecords = () => commitCalls++;

                h.Shell.Section = ShellSection.Materials;
                var omGrid = h.Shell.Materials.ObjectMaterials!;
                var docGrid = h.Shell.Materials.ObjectDocuments!;
                Attach(omGrid);
                Attach(docGrid);

                // Проверка сброса выбора удалённой строки при межвкладочном Undo:
                omGrid.AddRow();
                Assert.NotNull(omGrid.Current);
                h.Shell.Section = ShellSection.Acts;
                Assert.True(commitCalls >= 1);
                h.Acts.Undo();
                Assert.Empty(omGrid.Editor.Rows);
                Assert.Null(omGrid.Current);
                Assert.Null(h.Acts.Data!.CurrentObjectMaterial);

                // Подготовка материалов А и Б с сохранёнными документами:
                h.Shell.Section = ShellSection.Materials;
                omGrid.AddRow();
                var matA = omGrid.Current!;
                matA.DisplayName = "Материал А";
                matAId = matA.Id;
                docGrid.AddRow();
                var docA = docGrid.Current!;
                docA.Kind = "Паспорт";
                docA.Number = "А-1";
                docAId = docA.Id;

                omGrid.AddRow();
                var matB = omGrid.Current!;
                matB.DisplayName = "Материал Б";
                matBId = matB.Id;
                docGrid.AddRow();
                var docB = docGrid.Current!;
                docB.Kind = "Сертификат";
                docB.Number = "Б-1";
                docBId = docB.Id;
                Assert.True(h.Acts.Save());

                // 1. Правка документа материала А -> 2. Переключение на материал Б -> 3. Правка документа материала Б:
                omGrid.SelectRow(omGrid.Table.RowOf(matA));
                var rowDocA = Assert.Single(docGrid.Table.Rows);
                rowDocA["Number"] = "А-2";

                omGrid.SelectRow(omGrid.Table.RowOf(matB));
                var rowDocB = Assert.Single(docGrid.Table.Rows);
                rowDocB["Number"] = "Б-2";

                // 4. Переход на другую вкладку -> 5. Undo обеих операций -> 6. Redo обеих операций:
                h.Shell.Section = ShellSection.Object;
                h.Acts.Undo();
                h.Acts.Undo();
                Assert.Equal("А-1", matA.Documents.Single().Number);
                Assert.Equal("Б-1", matB.Documents.Single().Number);

                h.Acts.Redo();
                h.Acts.Redo();
                Assert.Equal("А-2", matA.Documents.Single().Number);
                Assert.Equal("Б-2", matB.Documents.Single().Number);

                // 7. Повторный выбор каждого материала -> те же ID и те же экземпляры строк:
                h.Shell.Section = ShellSection.Materials;
                omGrid.SelectRow(omGrid.Table.RowOf(matA));
                Assert.Same(rowDocA, Assert.Single(docGrid.Table.Rows));
                Assert.Equal("А-2", rowDocA["Number"]);

                omGrid.SelectRow(omGrid.Table.RowOf(matB));
                Assert.Same(rowDocB, Assert.Single(docGrid.Table.Rows));
                Assert.Equal("Б-2", rowDocB["Number"]);

                // 8. Сохранение и повторное открытие объекта:
                Assert.True(h.Acts.Save());
            }

            using (var reopened = new DesktopHarness(sharedRoot))
            {
                reopened.OpenRecent();
                var cat = reopened.Acts.Session!.Catalog;
                var pDocA = Assert.Single(cat.ObjectMaterial(matAId)!.Documents);
                var pDocB = Assert.Single(cat.ObjectMaterial(matBId)!.Documents);
                Assert.Equal((docAId, "А-2"), (pDocA.Id, pDocA.Number));
                Assert.Equal((docBId, "Б-2"), (pDocB.Id, pDocB.Number));
            }
        }
        finally
        {
            if (Directory.Exists(sharedRoot))
            {
                try { Directory.Delete(sharedRoot, recursive: true); }
                catch (IOException) { }
            }
        }
    });
}
