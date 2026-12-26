using System.Windows;
using DocSet.Domain.Objects;

namespace DocSet.Desktop.Views;

public static class NewObjectDialog
{
    public static (string Name, string OfficialName, string Address)? Ask(Window owner, string? constructionName)
    {
        var fields = FormDialog.Show(owner, "Новый рабочий объект", constructionName ?? "",
            [new("name", "Рабочее наименование", Required: true),
             new("official", "Официальное наименование для ИД", constructionName ?? "", Required: true),
             new("address", "Строительный адрес")]);
        return fields is null ? null : (fields["name"], fields["official"], fields["address"]);
    }

    public static string? AskName(Window owner, string title, string current)
    {
        var fields = FormDialog.Show(owner, title, "", [new("name", "Наименование", current, Required: true)],
            confirmLabel: current.Length == 0 ? "Создать" : "Переименовать");
        return fields?["name"];
    }

    public static (Guid? SiteId, bool Confirmed) ChooseConstruction(Window owner, IReadOnlyList<ConstructionSite> sites, Guid? current, bool allowUnassigned)
    {
        const string unassigned = "Не распределены";
        var choices = sites.Select(site => site.Name).ToList();
        if (allowUnassigned) choices.Add(unassigned);
        string selected = sites.FirstOrDefault(site => site.Id == current)?.Name ??
            (allowUnassigned ? unassigned : choices[0]);
        var fields = FormDialog.Show(owner, "Выбор строительства", "",
            [new("site", "Строительный объект", selected, Choices: choices, Required: true, ExistingChoiceOnly: true)],
            confirmLabel: "Выбрать");
        return fields is null ? (null, false) : (sites.SingleOrDefault(site => site.Name == fields["site"])?.Id, true);
    }
}
