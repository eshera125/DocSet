namespace DocSet.Domain.People;

/// <summary>
/// Физлицо, упоминаемое в документах. Постоянной роли и организации у человека нет — они в назначениях.
/// Это не пользователь программы.
/// </summary>
public sealed class Person
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>ФИО как введено («Иванов Иван Иванович» или «Иванов И.И.»).</summary>
    public string FullName { get; set; } = string.Empty;

    /// <summary>Идентификационный номер в национальном реестре специалистов (текст, как в документах).</summary>
    public string NrsNumber { get; set; } = string.Empty;

    /// <summary>
    /// Текущая организация (по умолчанию для новых назначений). Удобство ввода, а не роль: изменение не переписывает
    /// уже сделанные назначения — они хранят свои значения.
    /// </summary>
    public Guid? CurrentOrganizationId { get; set; }

    /// <summary>Текущая должность (по умолчанию для новых назначений; исторические назначения не меняются).</summary>
    public string CurrentPosition { get; set; } = string.Empty;

    /// <summary>Запись принадлежит только объекту и не публикуется в общую библиотеку.</summary>
    public bool IsObjectOnly { get; set; }
}

/// <summary>
/// Назначение человека: организация, объект (null — все объекты), должность, распорядительный документ, период.
/// Один человек может иметь несколько назначений одновременно. Назначение — исторический снимок: организация и
/// должность хранятся в нём самом и не меняются при изменении текущих данных в карточке человека.
/// </summary>
public sealed class PersonAssignment
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public Guid PersonId { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid? ObjectId { get; set; }

    public string Position { get; set; } = string.Empty;

    /// <summary>Реквизиты распорядительного документа (текст, как в акте).</summary>
    public string AuthorityDocument { get; set; } = string.Empty;

    public DateOnly? ValidFrom { get; set; }

    public DateOnly? ValidTo { get; set; }

    /// <summary>Подсказки ролей для пикера. Роль в конкретном акте выбирается в акте.</summary>
    public HashSet<SignatoryRole> RoleHints { get; init; } = [];

    /// <summary>
    /// Включать реквизиты организации в строку представителя — флаг строки legacy «Люди» (импорт). В DocSet вывод реквизитов
    /// задаётся настройкой объекта по ролям (<see cref="Objects.ObjectSettings.RequisitesRoles"/>); флаг сохраняется для совместимости.
    /// </summary>
    public bool IncludeOrganizationRequisites { get; set; }

    /// <summary>Реквизиты организации для строки представителя, если отличаются от карточки организации (импорт legacy).</summary>
    public string? OrganizationRequisitesOverride { get; set; }

    /// <summary>Исторические значения для импортированного назначения; null означает текущую карточку.</summary>
    public string? PersonNameSnapshot { get; set; }

    public string? PersonNrsSnapshot { get; set; }

    public string? OrganizationNameSnapshot { get; set; }

    /// <summary>Назначение заполнено (выбраны человек и организация) — можно сохранять и выбирать в акте.</summary>
    public bool IsComplete => PersonId != Guid.Empty && OrganizationId != Guid.Empty;

    /// <summary>Действует ли назначение на дату (пустая дата — действует).</summary>
    public bool IsValidOn(DateOnly? date)
        => date is not { } d || ((ValidFrom is null || ValidFrom <= d) && (ValidTo is null || ValidTo >= d));

    /// <summary>Подходит для роли акта на дату — для подсказок (не для запрета выбора).</summary>
    public bool Suits(SignatoryRole role, DateOnly? date)
        => RoleHints.Contains(SignatoryRoles.HintFor(role)) && IsValidOn(date);
}
