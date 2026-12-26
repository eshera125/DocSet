using System.Security.Cryptography;
using System.Text;

namespace DocSet.Domain.Library;

public interface IAttachedFile
{
    string? FilePath { get; set; }
    string? FileHash { get; set; }
}

/// <summary>
/// Каноническая карточка материала <b>общей библиотеки DocSet</b> (уровень 1). Не принадлежит объекту: один и тот же
/// физический материал («Труба гофрированная ДУ20 DKC») используется многими объектами через <see cref="ObjectMaterial"/>.
/// Идентичность — Id, а не текст наименования. Поля — из legacy <c>т_Материалы</c> в объёме АОСР
/// (категория, название, ед. изм., завод-изготовитель, примечание) плюс марка/тип по требованию владельца.
/// </summary>
public sealed class Material
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Category { get; set; } = string.Empty;

    /// <summary>CanonicalName — основное название в общей библиотеке.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Марка / тип (необязательно; в legacy обычно часть названия).</summary>
    public string Brand { get; set; } = string.Empty;

    /// <summary>«Завод изготовитель».</summary>
    public string Manufacturer { get; set; } = string.Empty;

    /// <summary>«Ед. изм.».</summary>
    public string Unit { get; set; } = string.Empty;

    public string Note { get; set; } = string.Empty;

    /// <summary>
    /// Карточка убрана из выбора без удаления. Отдельное явное удаление также поддерживается;
    /// снимки уже добавленных материалов объекта сохраняются в обоих случаях.
    /// </summary>
    public bool IsArchived { get; set; }

    /// <summary>Общие документы карточки; при добавлении на объект сохраняется независимый снимок текущего набора.</summary>
    public List<MaterialDocument> Documents { get; init; } = [];

    /// <summary>Независимый снимок с теми же идентификаторами для сохранённых связей акта.</summary>
    public Material Snapshot() => new()
    {
        Id = Id, Name = Name, Category = Category, Brand = Brand, Manufacturer = Manufacturer, Unit = Unit,
        Note = Note, IsArchived = IsArchived,
        Documents = Documents.Select(d => d.Snapshot()).ToList(),
    };

    /// <summary>Детерминированный Id карточки, импортированной из legacy (повторный импорт не плодит дубли).</summary>
    public static Guid StableId(string source, string key) => StableGuid.From("material\n" + source + "\n" + key);
}

/// <summary>
/// Использование материала на конкретном объекте (уровень 2): ссылка на происхождение в общей библиотеке
/// и независимый снимок реквизитов/документов с собственными проверенными копиями файлов объекта.
/// Объектные сведения: название по смете, примечание, номер legacy, документы партии / поставки / объекта.
/// </summary>
public sealed class ObjectMaterial
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public Guid ObjectId { get; set; }

    /// <summary>Карточка общей библиотеки; Guid.Empty означает материал только этого объекта.</summary>
    public Guid MaterialId { get; set; }

    /// <summary>Сохранённые реквизиты и документы на момент добавления в объект.</summary>
    public Material? CardSnapshot { get; set; }

    /// <summary>Номер материала на объекте (id legacy; новым — max + 1). Используется в именах файлов комплекта.</summary>
    public int? LegacyId { get; set; }

    /// <summary>ObjectDisplayName — название на этом объекте (например, по смете). Пусто — каноническое.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Реквизиты материала, созданного непосредственно на объекте.</summary>
    public string LocalCategory { get; set; } = string.Empty;

    public string LocalBrand { get; set; } = string.Empty;

    public string LocalManufacturer { get; set; } = string.Empty;

    public string LocalUnit { get; set; } = string.Empty;

    /// <summary>Снимок исходных строк legacy для полей, ещё не представленных в модели.</summary>
    public string LegacyMetadataJson { get; set; } = string.Empty;

    public string Note { get; set; } = string.Empty;

    /// <summary>Готовность к использованию подтверждена пользователем.</summary>
    public bool IsReadyForAosr { get; set; }

    /// <summary>Отметка о необходимости проверки материала.</summary>
    public bool NeedsAttention { get; set; }

    /// <summary>Объектные/партийные документы: относятся только к этому использованию материала.</summary>
    public List<MaterialDocument> Documents { get; init; } = [];

    /// <summary>
    /// Общие документы карточки, которые на этом объекте <b>не используются</b> (уровень B: применимость на объекте).
    /// Исключение не удаляет документ из общей библиотеки и не влияет на другие объекты. Хранится список исключённых,
    /// а не разрешённых: новый общий документ карточки по умолчанию доступен на всех объектах.
    /// </summary>
    public HashSet<Guid> ExcludedDocumentIds { get; init; } = [];

    /// <summary>Общий документ карточки используется на этом объекте (объектные документы — всегда).</summary>
    public bool Uses(MaterialDocument document)
        => document.Scope == MaterialDocumentScope.Object || !ExcludedDocumentIds.Contains(document.Id);
}

/// <summary>Чей документ материала: общий (карточки библиотеки) или объектный (партия, поставка, объект).</summary>
public enum MaterialDocumentScope
{
    Shared,
    Object,
}

/// <summary>Документ о качестве материала (сертификат, паспорт, декларация, протокол, письмо…).</summary>
public sealed class MaterialDocument : IAttachedFile, System.Text.Json.Serialization.IJsonOnDeserialized
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public MaterialDocumentScope Scope { get; set; }

    /// <summary>Тип документа: «Сертификат соответствия», «Паспорт»…</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Номер как введён («РОСС RU…», «б/н», «№ 12»).</summary>
    public string Number { get; set; } = string.Empty;

    public MaterialDocumentDates Dates { get; set; } = MaterialDocumentDates.Empty;

    /// <summary>Представление для печати и старых потребителей. Присваивание используется при импорте legacy.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DateText { get => Dates.Display(); set => Dates = MaterialDocumentDates.FromLegacy(value); }

    private string? _legacyDateInput;

    [System.Text.Json.Serialization.JsonPropertyName("DateText")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyDateInput { get => null; init => _legacyDateInput = value; }

    void System.Text.Json.Serialization.IJsonOnDeserialized.OnDeserialized()
    {
        if (ReferenceEquals(Dates, MaterialDocumentDates.Empty) && _legacyDateInput is not null)
            Dates = MaterialDocumentDates.FromLegacy(_legacyDateInput);
        _legacyDateInput = null;
    }

    /// <summary>
    /// Число листов документа (PageCount). Печатается в «Приложениях» АОСР как « на Nл.» (настройка объекта «число листов
    /// в приложениях», как у схем) и в колонке «Кол. листов» реестра. null — не указано: ничего не подставляется.
    /// </summary>
    public int? SheetCount { get; set; }

    /// <summary>«Организация» legacy: кто выдал / производитель.</summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>
    /// Файл относительно хранилища контекста: библиотека для общей карточки, объект для её локального снимка
    /// и объектных документов. Scope обозначает происхождение, а не физический корень. null — файла нет.
    /// </summary>
    public string? FilePath { get; set; }

    /// <summary>SHA-256 файла: дедупликация (один физический файл на одинаковое содержимое) и проверка целостности.</summary>
    public string? FileHash { get; set; }

    public string Note { get; set; } = string.Empty;

    /// <summary>
    /// Пользовательская отметка «Требует внимания» (заменить сертификат, запросить новую версию, проверить…).
    /// На печать не влияет; видна в таблицах документов и в редакторе акта.
    /// </summary>
    [System.Text.Json.Serialization.JsonPropertyName("NeedsAttention")]
    public bool HasAttentionMark { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsAttention
    {
        get => HasAttentionMark || CompletenessWarning is not null;
        set => HasAttentionMark = value;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? CompletenessWarning => MaterialDocumentCompleteness.MissingReason(Kind, Number, Dates);

    [System.Text.Json.Serialization.JsonIgnore]
    public string AttentionReason => string.Join(" ", new[] { HasAttentionMark ? AttentionNote.Trim() : "", CompletenessWarning }
        .Where(reason => !string.IsNullOrEmpty(reason)));

    /// <summary>Причина независимой отметки / что сделать (необязательно).</summary>
    public string AttentionNote { get; set; } = string.Empty;

    public MaterialDocument Snapshot() => new()
    {
        Id = Id, Scope = Scope, Kind = Kind, Number = Number, Dates = Dates, SheetCount = SheetCount, Issuer = Issuer,
        FilePath = FilePath, FileHash = FileHash, Note = Note, HasAttentionMark = HasAttentionMark, AttentionNote = AttentionNote,
    };

    public MaterialDocument CopyAs(MaterialDocumentScope scope) => new()
    {
        Scope = scope, Kind = Kind, Number = Number, Dates = Dates, SheetCount = SheetCount, Issuer = Issuer,
        FilePath = FilePath, FileHash = FileHash, Note = Note, HasAttentionMark = HasAttentionMark, AttentionNote = AttentionNote,
    };
}

/// <summary>Виды документов материала — подсказки ввода (значение — свободный текст, как в legacy).</summary>
public static class MaterialDocumentKinds
{
    public static IReadOnlyList<string> Suggested { get; } =
    [
        "Сертификат соответствия", "Паспорт", "Декларация о соответствии", "Протокол испытаний", "Свидетельство",
        "Этикетка", "Отказное письмо", "Письмо", "Технические условия", "Руководство по эксплуатации", "Инструкция",
    ];
}

/// <summary>
/// Поиск материалов и базовая защита от дублей: без fuzzy/AI — нормализация регистра и знаков, совпадение всех слов запроса.
/// </summary>
public static class MaterialSearch
{
    /// <summary>Все слова запроса встречаются в тексте (регистр, «ё», знаки препинания не важны).</summary>
    public static bool Matches(string query, params string?[] texts)
    {
        var words = Words(query);
        if (words.Count == 0)
        {
            return true;
        }

        string hay = " " + string.Join(" ", texts.Where(t => !string.IsNullOrEmpty(t)).Select(t => Normalize(t!))) + " ";
        return words.All(w => hay.Contains(w, StringComparison.Ordinal));
    }

    /// <summary>
    /// Похожие карточки для нового материала: совпадает нормализованное название или все слова одного названия есть в другом
    /// (с учётом производителя). Создание не блокируется — пользователю показываются существующие варианты.
    /// </summary>
    public static IReadOnlyList<Material> FindSimilar(string name, string manufacturer, IEnumerable<Material> library, Guid? except = null)
    {
        var mine = Words(name + " " + manufacturer);
        if (mine.Count == 0)
        {
            return [];
        }

        return library.Where(m => m.Id != except).Where(m =>
        {
            var theirs = Words(m.Name + " " + m.Manufacturer + " " + m.Brand);
            return theirs.Count > 0 && (mine.All(theirs.Contains) || theirs.All(mine.Contains));
        }).ToList();
    }

    public static string Normalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s.ToLowerInvariant().Replace('ё', 'е'))
        {
            sb.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        }

        return sb.ToString();
    }

    private static HashSet<string> Words(string s)
        => Normalize(s).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
}

public enum SupportingDocumentKind
{
    ExecutiveScheme,
    TestReport,
    Other,
}

/// <summary>Исполнительная схема или протокол испытаний объекта (п. 4 АОСР).</summary>
public sealed class SupportingDocument : IAttachedFile
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public Guid ObjectId { get; set; }

    public int? LegacyId { get; set; }

    public SupportingDocumentKind Kind { get; set; }

    /// <summary>Тип, как печатается: «Исполнительная схема».</summary>
    public string TypeText { get; set; } = string.Empty;

    public string Number { get; set; } = string.Empty;

    public DateOnly? Date { get; set; }

    public string Title { get; set; } = string.Empty;

    public int? SheetCount { get; set; }

    public string Issuer { get; set; } = string.Empty;

    /// <summary>Файл схемы относительно папки объекта (null — файла нет).</summary>
    public string? FilePath { get; set; }

    public string? FileHash { get; set; }

    public string Note { get; set; } = string.Empty;
}

/// <summary>
/// Раздел/листы рабочей документации объекта (legacy <c>т_РД</c>: «Шифр и название раздела», «Номера листов», «Организация, ГИП»).
/// Один раздел может встречаться разными записями с разными листами. Ревизия/дата в legacy — часть шифра.
/// </summary>
public sealed class DesignDocument : IAttachedFile
{
    public Guid Id { get; init; } = Guid.NewGuid();
    /// <summary>Постоянный идентификатор проекта в архиве строительства, общий для его редакций.</summary>
    public Guid? ProjectId { get; set; }
    public Guid? AttachmentVersionId { get; set; }

    public Guid ObjectId { get; set; }

    public int? LegacyId { get; set; }

    /// <summary>Шифр раздела («ЭОМ-01-24»). Необязателен: в данных legacy шифр — часть <see cref="Section"/>.</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>«Шифр и название раздела» legacy или название раздела, если шифр задан отдельно.</summary>
    public string Section { get; set; } = string.Empty;

    /// <summary>Ревизия / изменение («Изм. 2», «Rev.B»). На печать не идёт; различает редакции.</summary>
    public string Revision { get; set; } = string.Empty;

    /// <summary>Дата выпуска редакции (текст, как в штампе).</summary>
    public string IssueDate { get; set; } = string.Empty;

    /// <summary>
    /// Запись заменена новой редакцией (Id новой записи). Старая запись не удаляется и не меняется: акты, где она выбрана,
    /// продолжают ссылаться на неё; в новых актах её не предлагают.
    /// </summary>
    public Guid? SupersededById { get; set; }

    public bool IsSuperseded => SupersededById is not null;

    /// <summary>Раздел для печати в акте: «шифр название» (если шифр задан отдельно) — иначе как в legacy.</summary>
    public string PrintSection => Code.Trim().Length == 0 || Section.StartsWith(Code.Trim(), StringComparison.Ordinal)
        ? Section
        : (Code.Trim() + " " + Section).Trim();

    /// <summary>Номера листов: «34-41».</summary>
    public string Sheets { get; set; } = string.Empty;

    /// <summary>«Организация, ГИП».</summary>
    public string OrganizationText { get; set; } = string.Empty;

    /// <summary>Файл раздела относительно папки объекта (справочно; РД в комплект акта не копируется, как в legacy).</summary>
    public string? FilePath { get; set; }

    public string? FileHash { get; set; }

    public string Note { get; set; } = string.Empty;

    /// <summary>Подпись для списков: «раздел л.листы».</summary>
    public string DisplayText => Sheets.Length == 0 ? PrintSection : $"{PrintSection} л.{Sheets}";

    /// <summary>Новая редакция этой записи (старая помечается заменённой вызывающим кодом).</summary>
    public DesignDocument NewRevision(string revision) => new()
    {
        ObjectId = ObjectId, ProjectId = ProjectId, Code = Code, Section = Section, Sheets = Sheets,
        OrganizationText = OrganizationText, Revision = revision, Note = Note,
    };

    public DesignDocument CopyFor(Guid owner)
    {
        var copy = (DesignDocument)MemberwiseClone();
        copy.ObjectId = owner;
        return copy;
    }
}

/// <summary>
/// Нормативный документ общего справочника НТД (legacy <c>База_НТД</c>: обозначение + наименование).
/// Редакция/год — часть обозначения («СП 1.13130.2009 с Изм. 1»); разные редакции — разные записи, старые не удаляются.
/// </summary>
public sealed class NormativeDocument
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Designation { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    /// <summary>Статус по выбору пользователя («действует», «заменён»…); на печать не влияет.</summary>
    public string Status { get; set; } = string.Empty;

    public string Note { get; set; } = string.Empty;

    /// <summary>Как вставляется в акт: «Обозначение Наименование».</summary>
    public string DisplayText => Title.Length == 0 ? Designation : $"{Designation} {Title}";

    /// <summary>
    /// Детерминированный Id записи справочника по обозначению и наименованию: одна и та же позиция legacy
    /// получает одинаковый Id в общем справочнике и при импорте объекта — ссылки актов совпадают.
    /// </summary>
    public static Guid StableId(string designation, string title) => StableGuid.From("ntd\n" + designation.Trim() + "\n" + title.Trim());
}

/// <summary>Детерминированный GUID из строки (SHA-256, версия 5-подобная).</summary>
public static class StableGuid
{
    public static Guid From(string text)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }
}
