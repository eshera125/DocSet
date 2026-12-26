namespace DocSet.Domain.Objects;

/// <summary>Организация. Реквизиты — текст, как в legacy (ОГРН, ИНН, адрес, СРО одной строкой).</summary>
public sealed class Organization
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public string Requisites { get; set; } = string.Empty;

    /// <summary>Запись принадлежит только объекту и не публикуется в общую библиотеку.</summary>
    public bool IsObjectOnly { get; set; }
}
