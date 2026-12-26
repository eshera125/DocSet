using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DocSet.Desktop.Controls;
using DocSet.Domain.Acts;

namespace DocSet.Desktop.Views;

/// <summary>Диалог выбора состава копирования одного или нескольких актов (D.2).</summary>
internal static class CopyActsDialog
{
    public static ActCopyOptions? Show(Window? owner, int actCount, ActCopyOptions initial)
    {
        var current = (initial ?? ActCopyOptions.Full).Normalized();
        var window = DialogShell.CreateWindow(owner, actCount > 1 ? $"Копирование актов ({actCount})" : "Копирование акта", 520, 570);
        string description = actCount > 1
            ? $"Выбрано актов для копирования: {actCount}. Выбранный состав применяется ко всей группе."
            : "Выберите разделы исходного акта, которые нужно перенести в копию.";
        var root = new StackPanel();
        root.Children.Add(new TextBlock
        {
            Text = "Номер копии всегда остаётся пустым, статус — «Черновик», история выпуска и подписания не копируются.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78,
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 10),
        });

        CheckBox AddOption(string id, string label, bool isChecked, Thickness? margin = null)
        {
            var box = new CheckBox
            {
                Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
                IsChecked = isChecked,
                Margin = margin ?? new Thickness(0, 3, 0, 3),
            };
            AutomationProperties.SetAutomationId(box, id);
            AutomationProperties.SetName(box, label);
            root.Children.Add(box);
            return box;
        }

        var basic = AddOption("CopyBasicRequisites", "Основные реквизиты (работы, уровни, отметки, оси, условия, экземпляры)", current.BasicRequisites);
        var dates = AddOption("CopyDates", "Все даты (начало работ, окончание работ, дата акта)", current.Dates);
        var volumes = AddOption("CopyVolumes", "Объёмы и единицы измерения", current.VolumesAndUnits);
        var materials = AddOption("CopyMaterials", "Материалы", current.Materials);
        var materialDocs = AddOption("CopyMaterialDocuments", "Документы материалов (включаемые в акт)", current.Materials && current.MaterialDocuments, new Thickness(20, 2, 0, 4));
        var design = AddOption("CopyDesignDocuments", "Рабочая документация (РД)", current.DesignDocuments);
        var normatives = AddOption("CopyNormatives", "Нормативная документация (НТД)", current.Normatives);
        var schemes = AddOption("CopySchemes", "Исполнительные схемы", current.Schemes);
        var protocols = AddOption("CopyProtocols", "Протоколы испытаний", current.Protocols);
        var signatories = AddOption("CopySignatories", "Подписанты", current.Signatories);
        var additional = AddOption("CopyAdditionalInfo", "Дополнительные сведения, приложения вручную и примечание", current.AdditionalInfo);

        CheckBox[] allBoxes = [basic, dates, volumes, materials, materialDocs, design, normatives, schemes, protocols, signatories, additional];

        void SyncMaterialDependency()
        {
            bool enabled = materials.IsChecked == true;
            materialDocs.IsEnabled = enabled;
            if (!enabled) materialDocs.IsChecked = false;
        }

        materials.Checked += (_, _) => SyncMaterialDependency();
        materials.Unchecked += (_, _) => SyncMaterialDependency();
        SyncMaterialDependency();

        var quickBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 12) };
        var selectAll = new Button { Content = "Выбрать всё", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 0) };
        selectAll.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButton");
        AutomationProperties.SetAutomationId(selectAll, "SelectAllCopyOptions");
        selectAll.Click += (_, _) =>
        {
            foreach (var box in allBoxes) box.IsChecked = true;
            SyncMaterialDependency();
        };
        var clearAll = new Button { Content = "Снять всё", Padding = new Thickness(10, 4, 10, 4) };
        clearAll.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButton");
        AutomationProperties.SetAutomationId(clearAll, "ClearAllCopyOptions");
        clearAll.Click += (_, _) =>
        {
            foreach (var box in allBoxes) box.IsChecked = false;
            SyncMaterialDependency();
        };
        quickBar.Children.Add(selectAll);
        quickBar.Children.Add(clearAll);
        root.Children.Add(quickBar);

        var cancel = new Button { Content = "Отмена", IsCancel = true };
        cancel.SetResourceReference(FrameworkElement.StyleProperty, "ToolbarButton");
        AutomationProperties.SetAutomationId(cancel, "CancelCopyActs");
        var confirm = new Button { Content = "Копировать", IsDefault = true, Padding = new Thickness(14, 5, 14, 5) };
        if (System.Windows.Application.Current?.TryFindResource("PrimaryButton") is Style primary)
            confirm.Style = primary;
        AutomationProperties.SetAutomationId(confirm, "ConfirmCopyActs");
        confirm.Click += (_, _) => window.DialogResult = true;
        window.Content = DialogShell.BuildLayout(window.Title, description,
            new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, [cancel, confirm]);
        if (window.ShowDialog() != true)
            return null;

        return new ActCopyOptions(
            BasicRequisites: basic.IsChecked == true,
            Dates: dates.IsChecked == true,
            VolumesAndUnits: volumes.IsChecked == true,
            Materials: materials.IsChecked == true,
            MaterialDocuments: materials.IsChecked == true && materialDocs.IsChecked == true,
            DesignDocuments: design.IsChecked == true,
            Normatives: normatives.IsChecked == true,
            Schemes: schemes.IsChecked == true,
            Protocols: protocols.IsChecked == true,
            Signatories: signatories.IsChecked == true,
            AdditionalInfo: additional.IsChecked == true).Normalized();
    }
}
