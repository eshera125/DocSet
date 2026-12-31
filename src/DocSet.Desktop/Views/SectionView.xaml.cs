using System.Windows;
using System.Windows.Controls;
using DocSet.Desktop.ViewModels;

namespace DocSet.Desktop.Views;

/// <summary>Раздел-справочник с одной таблицей. Логика — в SectionViewModel / ObjectData.</summary>
public partial class SectionView : UserControl
{
    public SectionView()
    {
        InitializeComponent();
        DocSet.Desktop.Views.ActionLabels.Track(this);
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is SectionViewModel vm)
            {
                vm.PickFile = () => Dialogs.PickFile(Window.GetWindow(this), "Файл");
                vm.AskRevision = current => FormDialog.Show(Window.GetWindow(this), "Новая редакция РД",
                        "Будет создана новая запись РД с теми же шифром, разделом и листами. Прежняя запись не удаляется: акты, где она выбрана, останутся как были.",
                        [new FormField("rev", "Ревизия / изменение", current.Length == 0 ? "Изм. 1" : string.Empty, Required: true, Hint: "Текущая: " + (current.Length == 0 ? "не указана" : current))])
                    ?["rev"];
                vm.ConfirmDesignTransfer = preview => FormDialog.Show(Window.GetWindow(this), "Подключение РД рабочей базы",
                    "Редакции будут скопированы в архив строительства. Исходные записи и PDF сохранятся.\n\n" + preview,
                    [], confirmLabel: "Подключить РД") is not null;
                vm.ShowDesignTransferReport = report =>
                {
                    if (report.Length > 0)
                        TextEditDialog.Show(Window.GetWindow(this), new LongTextRequest("Проверка РД рабочей базы", report, "Подключение РД"));
                };
            }
        };
    }
}
