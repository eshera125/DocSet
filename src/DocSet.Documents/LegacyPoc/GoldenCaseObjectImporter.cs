using System.Globalization;
using DocSet.Domain.Acts;
using DocSet.Domain.Library;
using DocSet.Domain.Objects;

namespace DocSet.Documents.LegacyPoc;

/// <summary>Результат импорта: объект со справочниками, АОСР и отчёт о пропущенном.</summary>
public sealed record GoldenCaseImport(ObjectCatalog Catalog, IReadOnlyList<Act> Acts, IReadOnlyList<string> Report);

/// <summary>
/// Одноразовый dev/POC-импорт Golden Case: legacy-книга (.xlsm) → доменная модель DocSet. Это seed, а не полный импорт:
/// переносятся только данные, нужные АОСР (Реквизиты, Настройки, т_Люди, т_Материалы, т_Схемы, т_Протоколы, т_РД,
/// База_НТД, строки «АОСР» из т_База_актов). Книга не является базой приложения: после импорта всё живёт в SQLite.
/// Ссылки «[id]_…» превращаются в связи по Id; тексты пунктов не переносятся — они вычисляются.
/// </summary>
public static class GoldenCaseObjectImporter
{
    private static readonly (SignatoryRole Role, string Column)[] RoleColumns =
    [
        (SignatoryRole.CustomerSupervisor, "СК Заказчика"),
        (SignatoryRole.GeneralContractor, "Генподрядчик"),
        (SignatoryRole.GeneralContractorSupervisor, "СК Генподрядчика"),
        (SignatoryRole.Designer, "Авторский надзор"),
        (SignatoryRole.Contractor, "Подрядчик"),
        (SignatoryRole.Other1, "Иное лицо 1"),
        (SignatoryRole.Other2, "Иное лицо 2"),
        (SignatoryRole.Other3, "Иное лицо 3"),
    ];

    private static readonly (SignatoryRole Role, string Setting)[] RemoveSettings =
    [
        (SignatoryRole.GeneralContractor, "НАСТР_удал_ГП"),
        (SignatoryRole.GeneralContractorSupervisor, "НАСТР_удал_СКГП"),
        (SignatoryRole.Designer, "НАСТР_удал_АН"),
        (SignatoryRole.Contractor, "НАСТР_удал_Подр"),
        (SignatoryRole.Other1, "НАСТР_удал_Иное"),
    ];

    public static GoldenCaseImport Import(string workbookPath)
    {
        using var book = XlsxWorkbookReader.Open(workbookPath);
        // Источник для детерминированных Id записей общей библиотеки: повторный импорт не плодит дубли.
        string source = "legacy:" + Path.GetFileName(workbookPath);
        var report = new List<string>();
        var site = new ObjectSite
        {
            Name = book.Named("название_объекта").Text,
            Address = book.Named("адрес_объекта").Text,
            Settings = ReadSettings(book),
        };

        var organizations = new List<Organization>();
        Organization OrganizationByName(string name, string requisites = "")
        {
            var org = organizations.FirstOrDefault(o => string.Equals(o.Name, name, StringComparison.Ordinal));
            if (org is null)
            {
                org = new Organization { Id = StableGuid.From("organization\n" + name.Trim()), Name = name, Requisites = requisites };
                organizations.Add(org);
            }
            else if (org.Requisites.Length == 0 && requisites.Length > 0)
            {
                org.Requisites = requisites;
            }

            return org;
        }

        site.CustomerId = OrganizationByName(book.Named("наименование_заказчика").Text, book.Named("реквизиты_заказчика").Text).Id;
        site.GeneralContractorId = OrganizationByName(book.Named("наименование_генподрядчика").Text, book.Named("реквизиты_генподрядчика").Text).Id;
        site.DesignerId = OrganizationByName(book.Named("наименование_проектировщика").Text, book.Named("реквизиты_проектировщика").Text).Id;

        // Люди: одна строка т_Люди = одно назначение; человек — по ФИО (один человек может иметь несколько строк).
        var persons = new List<Person>();
        var assignments = new List<PersonAssignment>();
        var assignmentByLegacyId = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var row in book.Table("т_Люди").Where(r => !r["id"].IsEmpty))
        {
            string fullName = row["ФИО"].Text.Trim();
            string nrs = row["Идентификационный номер специалиста в НРС и дата"].Text;
            string requisites = row["Реквизиты организации"].Text;
            var organization = OrganizationByName(row["Организация"].Text);
            var person = persons.FirstOrDefault(p => p.FullName == fullName && (p.NrsNumber == nrs || nrs.Length == 0 || p.NrsNumber.Length == 0));
            if (person is null)
            {
                person = new Person { Id = StableGuid.From("person\n" + fullName + "\n" + nrs), FullName = fullName, NrsNumber = nrs };
                persons.Add(person);
            }
            else if (person.NrsNumber.Length == 0)
            {
                person.NrsNumber = nrs;
            }

            var assignment = new PersonAssignment
            {
                PersonId = person.Id,
                OrganizationId = organization.Id,
                ObjectId = site.Id,
                Position = row["Должность"].Text,
                AuthorityDocument = row["Реквизиты распорядительного документа"].Text,
                ValidFrom = row["Дата начала работы"].AsDate(),
                ValidTo = row["Дата окончания работы"].AsDate(),
                IncludeOrganizationRequisites = Yes(row["Включать реквизиты организации"]),
                OrganizationRequisitesOverride = requisites.Length > 0 ? requisites : null,
            };
            if (SignatoryRoles.FromLegacyHint(row["Представитель"].Text) is { } hint)
            {
                assignment.RoleHints.Add(hint);
            }

            assignments.Add(assignment);
            assignmentByLegacyId[row["id"].Text] = assignment.Id;
        }

        // Материалы: строки с одним «id материала» — один материал; строка — документ (порядок строк сохраняется).
        // Карточка уходит в общую библиотеку (документы legacy — общие документы карточки), на объект — ссылка на неё.
        var materials = new List<Material>();
        var objectMaterials = new List<ObjectMaterial>();
        var materialByLegacyId = new Dictionary<string, ObjectMaterial>(StringComparer.Ordinal);
        foreach (var row in book.Table("т_Материалы").Where(r => !r["id материала"].IsEmpty))
        {
            string legacyId = row["id материала"].Text;
            if (!materialByLegacyId.TryGetValue(legacyId, out var om))
            {
                var card = new Material
                {
                    Id = Material.StableId(source, legacyId),
                    Category = row["Категория"].Text,
                    Name = row["Название материала"].Text,
                    Unit = Column(row, "Ед. изм."),
                    Manufacturer = Column(row, "Завод изготовитель"),
                    Note = Column(row, "Примечание"),
                };
                materials.Add(card);
                om = new ObjectMaterial
                {
                    ObjectId = site.Id,
                    MaterialId = card.Id,
                    LegacyId = row["id материала"].Number is { } n ? (int)n : null,
                };
                materialByLegacyId[legacyId] = om;
                objectMaterials.Add(om);
            }

            var owner = materials.First(m => m.Id == om.MaterialId);
            owner.Documents.Add(new MaterialDocument
            {
                Id = StableGuid.From("material-document\n" + owner.Id.ToString("D") + "\n" + owner.Documents.Count.ToString(CultureInfo.InvariantCulture)),
                Scope = MaterialDocumentScope.Shared,
                Kind = row["Тип документа"].Text,
                Number = row["Номер документа"].Text,
                DateText = DocumentDateText(row["Дата документа"]),
                SheetCount = row["Число листов"].Number is { } s ? (int)s : null,
                Issuer = row["Организация"].Text,
            });
        }

        var supporting = new List<SupportingDocument>();
        var schemeByLegacyId = ReadSupporting(book, "т_Схемы", "Название документа", SupportingDocumentKind.ExecutiveScheme, site.Id, supporting);
        var protocolByLegacyId = ReadSupporting(book, "т_Протоколы", "Название документа (локация)", SupportingDocumentKind.TestReport, site.Id, supporting);

        var design = new List<DesignDocument>();
        var designByLegacyId = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var row in book.Table("т_РД").Where(r => !r["id"].IsEmpty))
        {
            var d = new DesignDocument
            {
                ObjectId = site.Id,
                LegacyId = row["id"].Number is { } n ? (int)n : null,
                Section = row["Шифр и название раздела"].Text,
                Sheets = row["Номера листов"].Text,
                OrganizationText = row["Организация, ГИП"].Text,
            };
            design.Add(d);
            designByLegacyId[row["id"].Text] = d.Id;
        }

        var normative = new List<NormativeDocument>();
        foreach (var row in book.Table("База_НТД"))
        {
            // Заголовки колонок в книге — с пробелом на конце («Обозначение »).
            string designation = Column(row, "Обозначение").Trim();
            if (designation.Length > 0)
            {
                string title = Column(row, "Наименование").Trim();
                var id = NormativeDocument.StableId(designation, title);
                if (normative.All(n => n.Id != id)) // одинаковые строки База_НТД — один документ
                {
                    normative.Add(new NormativeDocument { Id = id, Designation = designation, Title = title });
                }
            }
        }

        var acts = new List<Act>();
        int skipped = 0;
        int order = 0;
        foreach (var row in book.Table("т_База_актов"))
        {
            order++;
            if (row["Тип"].Text.Replace("_старый", string.Empty) != ActTypes.Aosr)
            {
                skipped += row["Тип"].IsEmpty ? 0 : 1;
                continue;
            }

            int legacyId = (int)(row["id"].Number ?? 0);
            var act = new Act
            {
                ObjectId = site.Id,
                LegacyId = legacyId,
                SortOrder = order,
                ActType = ActTypes.Aosr,
                NumberBase = row["Номер акта"].Number is { } num ? (int)num : null,
                NumberSuffix = row["Суффикс акта"].Text,
                WorkName = row["Наименование работ"].Text,
                Level1 = row["Уровень1"].Text,
                Level2 = row["Уровень2"].Text,
                Level3 = row["Уровень3"].Text,
                Elevation = row["Отм."].Text,
                Axes = row["В осях"].Text,
                Quantity = row["Объём"].Number is { } q ? (decimal)q : null,
                Unit = row["Ед.изм."].Text,
                ProductionConditions = row["Условия производства работ"].Text,
                NextWorks = row["Последующие работы"].Text,
                StartDate = row["Дата начала"].AsDate(),
                EndDate = row["Дата окончания"].AsDate(),
                ActDate = row["Дата акта"].AsDate(),
                Copies = row["Кол-во экз."].Text,
                AdditionalInfo = row["Дополнительные сведения"].Text,
                ManualAppendices = row["Приложения (вручную)"].Text,
                MarkedForGeneration = Yes(row["Создать акт"]),
            };

            foreach (var (role, column) in RoleColumns)
            {
                string id = LegacyIds(row[column].Text).FirstOrDefault() ?? string.Empty;
                if (id.Length == 0)
                {
                    continue;
                }

                if (assignmentByLegacyId.TryGetValue(id, out var assignmentId))
                {
                    act.Signatories[role] = assignmentId;
                }
                else
                {
                    report.Add($"Акт id {legacyId}: «{column}» ссылается на отсутствующего человека [{id}]");
                }
            }

            foreach (string id in LegacyIds(row["Материалы"].Text))
            {
                if (materialByLegacyId.TryGetValue(id, out var m))
                {
                    // legacy печатает все документы материала — в акт выбираются все.
                    act.AddMaterial(m.Id, materials.First(x => x.Id == m.MaterialId).Documents.Select(d => d.Id));
                }
                else
                {
                    report.Add($"Акт id {legacyId}: нет материала [{id}]");
                }
            }

            Link(LegacyIds(row["Исполнительные схемы"].Text), schemeByLegacyId, act.SupportingDocumentIds, legacyId, "схемы", report);
            Link(LegacyIds(row["Результаты экспертиз, обследований, лабораторных и иных испытаний"].Text), protocolByLegacyId, act.SupportingDocumentIds, legacyId, "протокола", report);
            var designIds = new List<Guid>();
            Link(LegacyIds(row["Проектная / рабочая документация"].Text), designByLegacyId, designIds, legacyId, "РД", report);
            foreach (var d in designIds)
            {
                act.AddDesign(d); // legacy: одна колонка РД питает и п. 2, и п. 6.
            }

            // НТД в legacy — свободный текст через «; ». Совпадение со справочником — связь, остальное — текст.
            foreach (string text in row["Выполнено в соответствии с"].Text.Split("; ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var match = normative.FirstOrDefault(n => n.DisplayText == text) ?? normative.FirstOrDefault(n => n.Designation == text);
                act.NormativeRefs.Add(new ActNormativeRef(match?.Id, text));
            }

            acts.Add(act);
        }

        if (skipped > 0)
        {
            report.Add($"Строк других видов актов (не АОСР) пропущено: {skipped}");
        }

        var catalog = new ObjectCatalog(site, organizations, persons, assignments, materials, objectMaterials, supporting, design, normative);
        return new GoldenCaseImport(catalog, acts, report);
    }

    /// <summary>fSquareToList: «[12]_текст;\n[13]_…» → «12», «13».</summary>
    private static IReadOnlyList<string> LegacyIds(string cell)
        => cell.Split(';')
            .Select(x => x.Replace("[", string.Empty))
            .Select(x => (x.Contains(']') ? x[..x.IndexOf(']')] : x).Trim())
            .Where(x => x.Length > 0)
            .ToList();

    /// <summary>Дата документа как текст: числовая дата Excel → «dd.MM.yyyy», текст («б/д», «… по …») — как есть.</summary>
    private static string DocumentDateText(XlsxValue v)
        => v.AsDate() is { } d && v.Number is not null
            ? d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
            : v.Text.Replace(" 0:00:00", string.Empty);

    private static Dictionary<string, Guid> ReadSupporting(
        XlsxWorkbookReader book, string table, string titleColumn, SupportingDocumentKind kind, Guid objectId, List<SupportingDocument> target)
    {
        var map = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var row in book.Table(table).Where(r => !r["id"].IsEmpty))
        {
            var d = new SupportingDocument
            {
                ObjectId = objectId,
                LegacyId = row["id"].Number is { } n ? (int)n : null,
                Kind = kind,
                TypeText = row["Тип документа"].Text,
                Number = row["№ документа"].Text,
                Date = row["Дата"].AsDate(),
                Title = row[titleColumn].Text,
                SheetCount = row["Число листов"].Number is { } s ? (int)s : null,
                Issuer = row["Организация"].Text,
            };
            target.Add(d);
            map[row["id"].Text] = d.Id;
        }

        return map;
    }

    private static void Link(IEnumerable<string> ids, Dictionary<string, Guid> map, List<Guid> target, int actId, string what, List<string> report)
    {
        foreach (string id in ids)
        {
            if (map.TryGetValue(id, out var g))
            {
                if (!target.Contains(g))
                {
                    target.Add(g);
                }
            }
            else if (id.Length > 20 || id.Any(char.IsWhiteSpace))
            {
                // Свободный текст вместо «[id]_…»: Power Query legacy не находит такой id и молча его пропускает.
                report.Add($"Акт id {actId}: в ячейке {what} свободный текст вместо ссылки — пропущен, как и в legacy");
            }
            else
            {
                report.Add($"Акт id {actId}: нет {what} [{id}]");
            }
        }
    }

    private static ObjectSettings ReadSettings(XlsxWorkbookReader book)
    {
        var mask = new List<string>();
        for (int k = 1; k <= 13; k++)
        {
            mask.Add(TryNamed(book, "мс" + k));
        }

        var remove = new HashSet<SignatoryRole>();
        foreach (var (role, setting) in RemoveSettings)
        {
            if (Yes(TryNamedValue(book, setting)))
            {
                remove.Add(role);
            }
        }

        var order = new List<AppendixGroup>();
        foreach (var row in book.Table("т_ПорядокПоАктам"))
        {
            AppendixGroup? group = row.Values.FirstOrDefault().Text switch
            {
                "Исполнительные схемы" => AppendixGroup.ExecutiveSchemes,
                "Сертификаты на материалы" => AppendixGroup.MaterialCertificates,
                "Протоколы испытаний" => AppendixGroup.TestReports,
                _ => null,
            };
            if (group is { } g && !order.Contains(g))
            {
                order.Add(g);
            }
        }

        return new ObjectSettings
        {
            NumberMask = mask,
            RemoveEmptyRoleBlocks = remove,
            ShortSignatoryNames = Yes(TryNamedValue(book, "ФИО_подписантов")),
            AppendixOrder = order,
            MaterialNamesInAppendix = Yes(TryNamedValue(book, "НАСТР_названия_мат_прил")),
            SheetCountInAppendix = Yes(TryNamedValue(book, "НАСТР_страниц_прил")),
            MaterialRegistryEnabled = Yes(TryNamedValue(book, "СоздатьРеестрМатАОСР")),
            AppendixRegistryEnabled = Yes(TryNamedValue(book, "СоздатьРеестрПрилАОСР")),
        };
    }

    private static string Column(IReadOnlyDictionary<string, XlsxValue> row, string name)
        => row.FirstOrDefault(kv => string.Equals(kv.Key.Trim(), name, StringComparison.Ordinal)).Value.Text ?? string.Empty;

    private static string TryNamed(XlsxWorkbookReader book, string name) => TryNamedValue(book, name).Text;

    private static XlsxValue TryNamedValue(XlsxWorkbookReader book, string name)
    {
        try
        {
            return book.Named(name);
        }
        catch (KeyNotFoundException)
        {
            return XlsxValue.Empty;
        }
    }

    private static bool Yes(XlsxValue v) => string.Equals(v.Text.Trim(), "да", StringComparison.OrdinalIgnoreCase);
}
