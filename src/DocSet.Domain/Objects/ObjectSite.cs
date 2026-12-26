using DocSet.Domain.People;

namespace DocSet.Domain.Objects;

/// <summary>Объект капитального строительства — основной рабочий контекст.</summary>
public sealed class ObjectSite
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    /// <summary>Почтовый или строительный адрес (печатается после наименования).</summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>Застройщик / технический заказчик.</summary>
    public Guid? CustomerId { get; set; }

    /// <summary>Лицо, осуществляющее строительство.</summary>
    public Guid? GeneralContractorId { get; set; }

    /// <summary>Лицо, осуществляющее подготовку проектной документации.</summary>
    public Guid? DesignerId { get; set; }

    public OrganizationSnapshot? CustomerSnapshot { get; set; }

    public OrganizationSnapshot? GeneralContractorSnapshot { get; set; }

    public OrganizationSnapshot? DesignerSnapshot { get; set; }

    public ObjectSettings Settings { get; set; } = ObjectSettings.Default;

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>Исторические наименование и реквизиты участника объекта.</summary>
public sealed record OrganizationSnapshot(string Name, string Requisites);

/// <summary>Группы приложений к АОСР (порядок задаётся настройками объекта).</summary>
public enum AppendixGroup
{
    ExecutiveSchemes,
    MaterialCertificates,
    TestReports,
}

/// <summary>
/// Настройки генерации объекта (лист «Настройки» legacy) в объёме АОСР.
/// Маска номера: нечётные позиции — литералы, чётные — поля акта (<see cref="ActNumberFields"/>).
/// </summary>
public sealed record ObjectSettings
{
    public static ObjectSettings Default { get; } = new();

    public IReadOnlyList<string> NumberMask { get; init; } = ["", ActNumberFields.Number];

    /// <summary>Роли, блоки которых удаляются из акта, если подписант не выбран («Иные 2 и 3» удаляются всегда).</summary>
    public IReadOnlySet<SignatoryRole> RemoveEmptyRoleBlocks { get; init; } = new HashSet<SignatoryRole>();

    /// <summary>Под подписью «Фамилия И.О.» вместо полного ФИО.</summary>
    public bool ShortSignatoryNames { get; init; } = true;

    public IReadOnlyList<AppendixGroup> AppendixOrder { get; init; } =
        [AppendixGroup.ExecutiveSchemes, AppendixGroup.MaterialCertificates, AppendixGroup.TestReports];

    /// <summary>В приложениях — «Материал — документ» вместо одного документа.</summary>
    public bool MaterialNamesInAppendix { get; init; } = true;

    /// <summary>Добавлять «на N л.» к документам.</summary>
    public bool SheetCountInAppendix { get; init; }

    /// <summary>При числе документов материалов больше порога — реестр материалов (XLSX-приложение) вместо перечня.</summary>
    public bool MaterialRegistryEnabled { get; init; } = true;

    /// <summary>При числе схем и протоколов больше порога — реестр приложений (XLSX).</summary>
    public bool AppendixRegistryEnabled { get; init; } = true;

    /// <summary>Порог реестра — 5 документов (форма 344/пр), хранится параметром.</summary>
    public int RegistryThreshold { get; init; } = 5;

    /// <summary>Основные представители объекта: подставляются в новый акт (в акте их можно заменить).</summary>
    public IReadOnlyDictionary<SignatoryRole, Guid> DefaultSignatories { get; init; } = new Dictionary<SignatoryRole, Guid>();

    /// <summary>«Кол-во экз.» для нового акта.</summary>
    public string DefaultCopies { get; init; } = string.Empty;

    /// <summary>Суффикс новых актов (система: «ЭОМ», «ВК»…) — рабочий признак для фильтра и номера.</summary>
    public string DefaultSuffix { get; init; } = string.Empty;

    /// <summary>
    /// Роли, у которых в строку представителя выводятся реквизиты его организации (из карточки организации).
    /// Данные — в организации; здесь только правило вывода для объекта. Legacy задавал это флагом в каждой строке «Люди».
    /// </summary>
    public IReadOnlySet<SignatoryRole> RequisitesRoles { get; init; } = new HashSet<SignatoryRole>();

    public bool Equals(ObjectSettings? other)
        => other is not null
           && NumberMask.SequenceEqual(other.NumberMask)
           && RemoveEmptyRoleBlocks.SetEquals(other.RemoveEmptyRoleBlocks)
           && ShortSignatoryNames == other.ShortSignatoryNames
           && AppendixOrder.SequenceEqual(other.AppendixOrder)
           && MaterialNamesInAppendix == other.MaterialNamesInAppendix
           && SheetCountInAppendix == other.SheetCountInAppendix
           && MaterialRegistryEnabled == other.MaterialRegistryEnabled
           && AppendixRegistryEnabled == other.AppendixRegistryEnabled
           && RegistryThreshold == other.RegistryThreshold
           && DefaultCopies == other.DefaultCopies
           && DefaultSuffix == other.DefaultSuffix
           && RequisitesRoles.SetEquals(other.RequisitesRoles)
           && DefaultSignatories.Count == other.DefaultSignatories.Count
           && DefaultSignatories.All(kv => other.DefaultSignatories.TryGetValue(kv.Key, out var v) && v == kv.Value);

    public override int GetHashCode() => HashCode.Combine(NumberMask.Count, ShortSignatoryNames, MaterialNamesInAppendix, SheetCountInAppendix);
}

/// <summary>Поля акта, допустимые в маске номера (названия колонок legacy).</summary>
public static class ActNumberFields
{
    public const string LegacyId = "id";
    public const string Number = "Номер акта";
    public const string Suffix = "Суффикс акта";
    public const string Level1 = "Уровень1";
    public const string Level2 = "Уровень2";
    public const string Level3 = "Уровень3";

    public static IReadOnlyList<string> All { get; } = [LegacyId, Number, Suffix, Level1, Level2, Level3];
}
