namespace DocSet.Domain.People;

/// <summary>
/// Роль подписанта в акте (блок формы 344/пр). Роль — свойство документа, а не человека:
/// у человека есть только подсказки ролей в назначении (<see cref="PersonAssignment.RoleHints"/>).
/// </summary>
public enum SignatoryRole
{
    /// <summary>Представитель застройщика/технического заказчика по строительному контролю (ТНЗ).</summary>
    CustomerSupervisor,

    /// <summary>Представитель лица, осуществляющего строительство (Г).</summary>
    GeneralContractor,

    /// <summary>Представитель лица, осуществляющего строительство, по строительному контролю (ТНГ).</summary>
    GeneralContractorSupervisor,

    /// <summary>Представитель проектировщика — авторский надзор (Пр).</summary>
    Designer,

    /// <summary>Представитель лица, выполнившего работы (Пд).</summary>
    Contractor,

    /// <summary>Иные представители (И1–И3).</summary>
    Other1,
    Other2,
    Other3,
}

public static class SignatoryRoles
{
    public static IReadOnlyList<SignatoryRole> All { get; } = Enum.GetValues<SignatoryRole>();

    /// <summary>Название роли, как в колонках legacy и в редакторе акта.</summary>
    public static string Title(SignatoryRole role) => role switch
    {
        SignatoryRole.CustomerSupervisor => "СК Заказчика",
        SignatoryRole.GeneralContractor => "Генподрядчик",
        SignatoryRole.GeneralContractorSupervisor => "СК Генподрядчика",
        SignatoryRole.Designer => "Авторский надзор",
        SignatoryRole.Contractor => "Подрядчик",
        SignatoryRole.Other1 => "Иное лицо 1",
        SignatoryRole.Other2 => "Иное лицо 2",
        SignatoryRole.Other3 => "Иное лицо 3",
        _ => role.ToString(),
    };

    /// <summary>Подсказка роли из назначения: «Иное лицо» подходит для И1–И3.</summary>
    public static SignatoryRole HintFor(SignatoryRole role)
        => role is SignatoryRole.Other2 or SignatoryRole.Other3 ? SignatoryRole.Other1 : role;

    /// <summary>Роль по тексту legacy «Представитель» (т_Люди). Неизвестный текст — null.</summary>
    public static SignatoryRole? FromLegacyHint(string text) => text.Trim() switch
    {
        "СК Заказчика" => SignatoryRole.CustomerSupervisor,
        "Генподрядчик" => SignatoryRole.GeneralContractor,
        "СК Генподрядчика" => SignatoryRole.GeneralContractorSupervisor,
        "Авторский надзор" => SignatoryRole.Designer,
        "Подрядчик" => SignatoryRole.Contractor,
        "Иное лицо" => SignatoryRole.Other1,
        _ => null,
    };
}
