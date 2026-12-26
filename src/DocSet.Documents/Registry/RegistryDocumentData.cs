using DocSet.Documents.Aosr;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Objects;

namespace DocSet.Documents.Registry;

/// <summary>Подписант реестра: «Должность Организация» и ФИО (как getRole/getCompany/getFIO legacy).</summary>
public sealed record RegistrySigner(string Position, string Name);

/// <summary>
/// Данные XLSX-реестра (приложения к АОСР) — то, что legacy (modHelpers.createReestrMaterials / createReestrPril)
/// вставлял в шаблон: строки таблицы «Таблица1», название объекта, «Приложение к АОСР № от …г.» и 5 подписантов.
/// </summary>
public sealed record RegistryDocumentData
{
    public required AosrRegistryKind Kind { get; init; }

    /// <summary>Ячейка «Название_объекта»: «наименование адрес».</summary>
    public required string ObjectText { get; init; }

    /// <summary>Ячейка «Название_реестра»: «Приложение к АОСР &lt;№&gt; от dd.MM.yyyyг.».</summary>
    public required string Caption { get; init; }

    public required IReadOnlyList<AosrRegistryRow> Rows { get; init; }

    /// <summary>Подписанты по суффиксам именованных ячеек шаблона: ТНЗ, Г, ТНГ, АН, ПД.</summary>
    public required IReadOnlyDictionary<string, RegistrySigner> Signers { get; init; }
}

/// <summary>Mapping «акт + рабочий набор + реестр → данные XLSX-реестра» по правилам legacy.</summary>
public static class RegistryDocumentMapper
{
    /// <summary>Суффиксы именованных ячеек шаблона реестра и роли акта (Должность_X / ФИО_X).</summary>
    public static IReadOnlyList<(string Suffix, SignatoryRole Role)> SignerCells { get; } =
    [
        ("ТНЗ", SignatoryRole.CustomerSupervisor),
        ("Г", SignatoryRole.GeneralContractor),
        ("ТНГ", SignatoryRole.GeneralContractorSupervisor),
        ("АН", SignatoryRole.Designer),
        ("ПД", SignatoryRole.Contractor),
    ];

    public static RegistryDocumentData Map(Act act, ObjectCatalog catalog, AosrRegistry registry)
    {
        var site = catalog.Site;
        string number = ActNumbering.FinalNumber(act, site.Settings.NumberMask);
        string date = act.ActDate?.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;

        var signers = new Dictionary<string, RegistrySigner>(StringComparer.Ordinal);
        foreach (var (suffix, role) in SignerCells)
        {
            string position = string.Empty;
            string organization = string.Empty;
            string name = string.Empty;
            if (act.Signatories.TryGetValue(role, out var id) && catalog.Assignment(id) is { } a)
            {
                position = a.Position;
                organization = a.OrganizationNameSnapshot ?? catalog.Organization(a.OrganizationId)?.Name ?? string.Empty;
                name = AosrBookmarkMap.SignatureName(a.PersonNameSnapshot ?? catalog.Person(a.PersonId)?.FullName ?? string.Empty, site.Settings.ShortSignatoryNames);
            }

            // legacy: getRole(id) & " " & getCompany(id) — пробел остаётся и у пустой роли.
            signers[suffix] = new RegistrySigner(position + " " + organization, name);
        }

        return new RegistryDocumentData
        {
            Kind = registry.Kind,
            ObjectText = site.Name + " " + site.Address,
            Caption = $"Приложение к {act.ActType} {number} от {date}г.",
            Rows = registry.Rows,
            Signers = signers,
        };
    }
}
