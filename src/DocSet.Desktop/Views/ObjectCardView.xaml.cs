using System.Windows;
using System.Windows.Controls;
using DocSet.Desktop.ViewModels;
using DocSet.Domain.People;

namespace DocSet.Desktop.Views;

/// <summary>Карточка объекта. Логика — в ObjectCardViewModel; здесь только формы «создать из контекста».</summary>
public partial class ObjectCardView : UserControl
{
    public ObjectCardView()
    {
        InitializeComponent();
        DocSet.Desktop.Views.ActionLabels.Track(this);
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is not ObjectCardViewModel vm)
            {
                return;
            }

            vm.AskOrganization = () => FormDialog.Show(Window.GetWindow(this), "Новая организация",
                    "Организация попадёт в общий справочник DocSet (доступна всем объектам) и сразу будет выбрана в карточке объекта.",
                    [
                        new FormField("name", "Наименование", Required: true, Hint: "Как в акте: ООО «Компания»"),
                        new FormField("req", "Реквизиты (ОГРН, ИНН, адрес, СРО)", Multiline: true, Hint: "Одной строкой, как печатаются в акте; можно дополнить позже в «Организациях»"),
                    ]) is { } v ? (v["name"], v["req"]) : null;

            vm.AskRepresentative = role => AskRepresentative(vm, role);
            vm.ShowMessage = message => MessageBox.Show(Window.GetWindow(this), message, "DocSet", MessageBoxButton.OK, MessageBoxImage.Warning);
        };
    }

    private void OnCardViewportChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender) || e.ViewportWidthChange == 0) return;
        var inset = (Thickness)FindResource("PageInset");
        double width = Math.Max(1, e.ViewportWidth - inset.Left - inset.Right);
        Cards.ItemWidth = width >= 840 ? Math.Floor(width / 2) : width;
    }

    private RepresentativeRequest? AskRepresentative(ObjectCardViewModel vm, SignatoryRole? role)
    {
        string title = role is { } r ? "Представитель: " + SignatoryRoles.Title(r) : "Новый представитель";
        var values = FormDialog.Show(Window.GetWindow(this), title,
            "Выберите человека из общего справочника или введите нового. Организация и должность подставляются из его карточки (текущие данные) — " +
            "в назначении их можно изменить; назначение хранит свои значения и не меняется при правке карточки человека.",
            [
                new FormField("fio", "ФИО", Choices: vm.PersonNames, Required: true),
                new FormField("org", "Организация", Choices: vm.OrganizationNames, Required: true, Hint: "Новое название — организация будет создана"),
                new FormField("pos", "Должность", Required: true),
                new FormField("doc", "Документ о полномочиях (приказ №, дата)"),
                new FormField("nrs", "Номер в НРС (для нового человека)"),
            ],
            (key, text, get) =>
            {
                if (key != "fio" || vm.PersonDefaults(text) is not { } d)
                {
                    return;
                }

                if (get("org") is ComboBox org && org.Text.Trim().Length == 0)
                {
                    org.Text = d.Organization;
                }

                if (get("pos") is TextBox pos && pos.Text.Trim().Length == 0)
                {
                    pos.Text = d.Position;
                }

                if (get("nrs") is TextBox nrs && nrs.Text.Trim().Length == 0)
                {
                    nrs.Text = d.Nrs;
                }
            });
        return values is null ? null : new RepresentativeRequest(values["fio"], values["nrs"], values["org"], values["pos"], values["doc"]);
    }
}
