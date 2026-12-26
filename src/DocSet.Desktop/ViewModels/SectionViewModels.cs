using System.Diagnostics;
using System.IO;
using DocSet.Application.Common;
using DocSet.Application.Library;
using DocSet.Desktop.Mvvm;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;
using DocSet.Domain.People;

namespace DocSet.Desktop.ViewModels;

/// <summary>Раздел-справочник с одной таблицей (РД, НТД, организации): заголовок, подсказка, таблица, файлы — при необходимости.</summary>
public sealed class SectionViewModel : ObservableBase
{
    private string _message = string.Empty;

    public SectionViewModel(string title, string subtitle, IRecordGridViewModel grid, ActsViewModel acts)
    {
        Title = title;
        Subtitle = subtitle;
        Grid = grid;
        Acts = acts;
    }

    public string Title { get; }

    public string Subtitle { get; }

    /// <summary>Модель таблицы (<see cref="RecordGridViewModel{T}"/>).</summary>
    public IRecordGridViewModel Grid { get; }

    internal void Detach() => Grid.Detach();

    public ActsViewModel Acts { get; }

    public string ObjectTitle => Acts.ObjectTitle;

    public RelayCommand? AttachFileCommand { get; init; }

    public DocumentFileCommands? FileCommands { get; init; }

    public RelayCommand? OpenFileCommand => FileCommands?.Open;

    public RelayCommand? DetachFileCommand { get; init; }

    /// <summary>Прикрепить файл к текущей записи без окна выбора (окно вызывает это после выбора файла; тесты — напрямую).</summary>
    public Action<string>? AttachFileTo { get; init; }

    /// <summary>Доступность команд файла изменилась (сменилась запись, прикреплён или убран файл).</summary>
    public void RefreshFileCommands()
    {
        AttachFileCommand?.RaiseCanExecuteChanged();
        FileCommands?.Refresh();
        DetachFileCommand?.RaiseCanExecuteChanged();
    }

    public bool HasFiles => AttachFileCommand is not null;

    /// <summary>«Новая редакция» записи РД (только в разделе РД).</summary>
    public RelayCommand? NewRevisionCommand { get; init; }
    public RelayCommand? TransferDesignCommand { get; init; }

    public bool HasRevisions => NewRevisionCommand is not null;
    public bool CanTransferDesign => TransferDesignCommand is not null;
    public Func<string, bool>? ConfirmDesignTransfer { get; set; }

    /// <summary>Запрос обозначения новой редакции (текущая → новая; null — отмена). Задаёт окно.</summary>
    public Func<string, string?>? AskRevision { get; set; }

    public string Message
    {
        get => _message;
        set => SetField(ref _message, value);
    }

    public Func<string?>? PickFile { get; set; }

    public void OnShown()
    {
        (Grid as RecordGridViewModel<DesignDocument>)?.Table.RefreshAll();
        OnPropertyChanged(nameof(ObjectTitle));
        RefreshFileCommands();
    }

    public static SectionViewModel Design(ActsViewModel acts, ObjectData data)
    {
        var grid = new RecordGridViewModel<DesignDocument>(acts, data.Design, "РД", "Section", addLabel: "Запись РД");
        SectionViewModel? section = null;
        var archive = data.ConstructionDesign;
        grid.DeleteGuard = items =>
        {
            if (archive is not null && items.Any(d => archive.IsPublished(d.Id)))
            {
                section!.Message = "Сохранённые редакции остаются в архиве строительства. Для замены создайте новую редакцию.";
                return false;
            }
            var used = items.Where(d => data.ActsUsingDesign(d).Length > 0).ToList();
            return used.Count == 0 || grid.SuppressDialogs || ConfirmDelete?.Invoke(
                "РД используется в актах:\n" + string.Join("\n", used.Take(10).Select(d => $"{d.DisplayText}: {data.ActsUsingDesign(d)}")) +
                "\n\nУдалить? Ctrl+Z вернёт запись и связи с актами (п. 2 и п. 6).") != false;
        };
        void Attach(string path)
        {
            if (grid.Current is not { } d)
            {
                section!.Message = "Выберите запись РД, к которой прикрепить файл";
                return;
            }

            try
            {
                data.AttachFile(d, path);
                section!.Message = $"Файл «{Path.GetFileName(path)}» прикреплён к «{d.DisplayText}»";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                section!.Message = "Файл не прикреплён: " + ex.Message;
            }

            section.RefreshFileCommands();
        }

        section = new SectionViewModel(
            "Рабочая документация",
            (archive is null ? "РД рабочей базы." : "Общий архив РД строительства. Снимки выбранных редакций сохраняются в рабочей базе.") +
            " В акте запись используется в п. 2 и/или п. 6.",
            grid,
            acts)
        {
            TransferDesignCommand = archive is null || data.Catalog.DesignDocuments.Count == 0 ? null : new RelayCommand(() =>
            {
                if (acts.Session is not { } session || !acts.Save()) return;
                try
                {
                    var preview = session.PreviewNativeDesign();
                    var lines = preview.Rows.Select(row => "• " + row)
                        .Concat(preview.Notes.Select(note => "• " + note))
                        .Concat(preview.Errors.Select(error => "Ошибка — " + error));
                    string description = string.Join("\n", lines);
                    if (!preview.CanPublish)
                    {
                        section!.Message = preview.Errors.Count > 0 ? preview.Errors[0] : "Новых записей РД для подключения нет.";
                        section.ShowDesignTransferReport?.Invoke(description);
                        return;
                    }
                    if (section!.ConfirmDesignTransfer?.Invoke(description) != true) return;
                    int transferred = session.TransferNativeDesign(preview);
                    data.Design.Load(data.Catalog.DesignChoices);
                    section.Message = $"В архив добавлено редакций РД — {transferred}. Исходные записи и файлы сохранены в рабочей базе.";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Data.Common.DbException)
                {
                    section!.Message = "РД не подключена. " + ex.Message;
                }
            }),
            NewRevisionCommand = new RelayCommand(() =>
            {
                if (grid.Current is not { } d)
                {
                    section!.Message = "Выберите запись РД, для которой выпущена новая редакция";
                    return;
                }

                if (d.IsSuperseded)
                {
                    section!.Message = "У этой записи уже есть новая редакция — выберите действующую";
                    return;
                }

                if (section!.AskRevision?.Invoke(d.Revision) is { } revision)
                {
                    var next = data.NewDesignRevision(d, revision);
                    grid.SelectRow(data.Design.RowOf(next), "Revision");
                    section.Message = $"Создана редакция «{revision}» для «{d.DisplayText}». Прежняя запись осталась в актах: {(data.ActsUsingDesign(d) is { Length: > 0 } a ? a : "—")}. Прикрепите новый PDF кнопкой «Файл…».";
                }
            }),
            AttachFileTo = Attach,
            AttachFileCommand = new RelayCommand(() =>
            {
                if (grid.Current is not null && section!.PickFile?.Invoke() is { } path)
                {
                    Attach(path);
                }
            }, () => grid.Current is not null),
            DetachFileCommand = new RelayCommand(() =>
            {
                if (grid.Current is { FilePath: not null } d && (SectionViewModel.ConfirmDelete?.Invoke($"Убрать файл у записи «{d.DisplayText}»?\n\nРанее сохранённые версии файла останутся в хранилище.") ?? true))
                {
                    data.DetachFile(d);
                    section!.Message = $"Файл убран у «{d.DisplayText}»";
                    section.RefreshFileCommands();
                }
            }, () => grid.Current is { FilePath: not null }),
            FileCommands = new(() => grid.Current is { FilePath: not null },
                () => grid.Current is { } d ? data.Inspect(d) : null, text => section!.Message = text,
                folder => grid.Current is { } d ? data.Export(d, folder) : null),
        };
        data.Design.HistoryChanged += (_, _) => section.RefreshFileCommands();
        grid.CurrentChanged += (_, _) => section.RefreshFileCommands();
        return section;
    }

    public Action<string>? ShowDesignTransferReport { get; set; }

    public static SectionViewModel Normative(ActsViewModel acts, ObjectData data)
        => new(
            "Нормативная документация",
            "Справочник НТД для всех объектов рабочей области. Добавляйте новые редакции отдельными записями.",
            new RecordGridViewModel<NormativeDocument>(acts, data.Normative, "НТД", "Designation", addLabel: "Документ"),
            acts);

    public static SectionViewModel Organizations(ActsViewModel acts, ObjectData data)
        => new(
            "Организации",
            "Общий справочник организаций DocSet. Реквизиты — одной строкой, как печатаются в акте (ОГРН, ИНН, адрес, СРО).",
            new RecordGridViewModel<Organization>(acts, data.Organizations, "Организации", "Name", addLabel: "Организация"),
            acts);

    /// <summary>Подтверждение удаления (задаёт окно).</summary>
    public static Func<string, bool>? ConfirmDelete { get; set; }
}

/// <summary>
/// Раздел «Люди»: люди — общий справочник DocSet (человек не принадлежит организации и должности); назначения —
/// данные объекта: организация, должность, распорядительный документ, период, обычные роли (Person ≠ Organization ≠ PersonAssignment).
/// </summary>
public sealed class PeopleViewModel(ActsViewModel acts, ObjectData data) : ObservableBase
{
    public RecordGridViewModel<Person> Persons { get; } = new(acts, data.Persons, "Люди", "FullName", addLabel: "Человек");

    public RecordGridViewModel<PersonAssignment> Assignments { get; } = new(acts, data.Assignments, "Назначения на объекте", "Position", addLabel: "Назначение");

    public string ObjectTitle => acts.ObjectTitle;

    internal void Detach()
    {
        Persons.Detach();
        Assignments.Detach();
    }

    public void OnShown()
    {
        Assignments.Table.RefreshAll();
        OnPropertyChanged(nameof(ObjectTitle));
    }
}
