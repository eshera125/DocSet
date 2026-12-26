using DocSet.Domain.Library;
using DocSet.Domain.People;

namespace DocSet.Domain.Objects;

/// <summary>
/// Рабочий набор открытого объекта: данные объекта (карточка, назначения людей, материалы объекта, схемы и протоколы, РД)
/// и нужная ему часть общей библиотеки DocSet (организации, люди, карточки материалов с общими документами, НТД).
/// Общая библиотека объекту не принадлежит: она одна на рабочую область, объект ссылается на неё по Id.
/// Справочники изменяемые: разделы программы добавляют и удаляют записи, акты ссылаются на них по Id.
/// Акты хранятся отдельно — их много и они меняются чаще.
/// </summary>
public sealed class ObjectCatalog
{
    private readonly Registry<Organization> _organizations;
    private readonly Registry<Person> _persons;
    private readonly Registry<PersonAssignment> _assignments;
    private readonly Registry<Material> _materials;
    private readonly Registry<ObjectMaterial> _objectMaterials;
    private readonly Registry<SupportingDocument> _supporting;
    private readonly Registry<DesignDocument> _design;
    private readonly Registry<NormativeDocument> _normative;
    private Registry<DesignDocument>? _constructionDesign;

    public ObjectCatalog(
        ObjectSite site,
        IEnumerable<Organization> organizations,
        IEnumerable<Person> persons,
        IEnumerable<PersonAssignment> assignments,
        IEnumerable<Material> materials,
        IEnumerable<ObjectMaterial> objectMaterials,
        IEnumerable<SupportingDocument> supportingDocuments,
        IEnumerable<DesignDocument> designDocuments,
        IEnumerable<NormativeDocument> normativeDocuments)
    {
        Site = site ?? throw new ArgumentNullException(nameof(site));
        _organizations = new(organizations, o => o.Id);
        _persons = new(persons, p => p.Id);
        _assignments = new(assignments, a => a.Id);
        _materials = new(materials, m => m.Id);
        _objectMaterials = new(objectMaterials, m => m.Id);
        _supporting = new(supportingDocuments, d => d.Id);
        _design = new(designDocuments, d => d.Id);
        _normative = new(normativeDocuments, d => d.Id);
    }

    public ObjectSite Site { get; }

    public IReadOnlyList<Organization> Organizations => _organizations.Items;

    public IReadOnlyList<Person> Persons => _persons.Items;

    public IReadOnlyList<PersonAssignment> Assignments => _assignments.Items;

    /// <summary>Карточки общей библиотеки материалов (все известные материалы, включая архивные).</summary>
    public IReadOnlyList<Material> Materials => _materials.Items;

    /// <summary>Материалы, используемые на этом объекте (ссылки на карточки библиотеки с объектными сведениями).</summary>
    public IReadOnlyList<ObjectMaterial> ObjectMaterials => _objectMaterials.Items;

    /// <summary>Библиотека исполнительных схем и протоколов объекта (меняется в разделе «Схемы»).</summary>
    public IReadOnlyList<SupportingDocument> SupportingDocuments => _supporting.Items;

    public IEnumerable<SupportingDocument> ExecutiveSchemes => _supporting.Items.Where(d => d.Kind == SupportingDocumentKind.ExecutiveScheme);

    public IReadOnlyList<DesignDocument> DesignDocuments => _design.Items;

    public IReadOnlyList<DesignDocument> DesignChoices => _constructionDesign?.Items ?? _design.Items;

    public void SetConstructionDesign(IEnumerable<DesignDocument> documents) =>
        _constructionDesign = new(documents, document => document.Id);

    /// <summary>Общий справочник НТД (один на рабочую область, не на объект).</summary>
    public IReadOnlyList<NormativeDocument> NormativeDocuments => _normative.Items;

    public void AddSupportingDocument(SupportingDocument document) => _supporting.Add(document);

    /// <summary>Убрать документ из библиотеки. Ссылки актов на него перестают действовать (документ не печатается).</summary>
    public bool RemoveSupportingDocument(Guid id) => _supporting.Remove(id);

    public void AddMaterial(Material material) => _materials.Add(material);

    public bool RemoveMaterial(Guid id) => _materials.Remove(id);

    public void AddObjectMaterial(ObjectMaterial material) => _objectMaterials.Add(material);

    public bool RemoveObjectMaterial(Guid id) => _objectMaterials.Remove(id);

    public void AddDesignDocument(DesignDocument document) => _design.Add(document);

    public bool RemoveDesignDocument(Guid id) => _design.Remove(id);

    public void AddOrganization(Organization organization) => _organizations.Add(organization);

    public bool RemoveOrganization(Guid id) => _organizations.Remove(id);

    public void AddPerson(Person person) => _persons.Add(person);

    public bool RemovePerson(Guid id) => _persons.Remove(id);

    public void AddAssignment(PersonAssignment assignment) => _assignments.Add(assignment);

    public bool RemoveAssignment(Guid id) => _assignments.Remove(id);

    public void AddNormativeDocument(NormativeDocument document) => _normative.Add(document);

    public bool RemoveNormativeDocument(Guid id) => _normative.Remove(id);

    /// <summary>Привести справочник к порядку строк раздела (порядок влияет на подсказки и на новые записи).</summary>
    public void ReorderObjectMaterials(IEnumerable<Guid> order) => _objectMaterials.Reorder(order);

    public void ReorderDesignDocuments(IEnumerable<Guid> order) => _design.Reorder(order);

    /// <summary>Следующий номер схемы как в legacy: max(id) + 1 (номер папки «1_Схемы\&lt;id&gt;»).</summary>
    public int NextSupportingLegacyId(SupportingDocumentKind kind)
        => _supporting.Items.Where(d => d.Kind == kind).Select(d => d.LegacyId ?? 0).DefaultIfEmpty(0).Max() + 1;

    public int NextObjectMaterialLegacyId() => _objectMaterials.Items.Select(m => m.LegacyId ?? 0).DefaultIfEmpty(0).Max() + 1;

    public int NextDesignLegacyId() => _design.Items.Select(d => d.LegacyId ?? 0).DefaultIfEmpty(0).Max() + 1;

    public Organization? Organization(Guid? id) => id is { } k ? _organizations.Get(k) : null;

    public Person? Person(Guid id) => _persons.Get(id);

    public PersonAssignment? Assignment(Guid id) => _assignments.Get(id);

    public Material? Material(Guid id) => _materials.Get(id);

    public ObjectMaterial? ObjectMaterial(Guid id) => _objectMaterials.Get(id);

    public Material? ObjectCard(ObjectMaterial material) => material.CardSnapshot ?? Material(material.MaterialId);

    /// <summary>Материал объекта, использующий карточку (на объекте карточка используется одной записью).</summary>
    public ObjectMaterial? ObjectMaterialFor(Guid materialId) => _objectMaterials.Items.FirstOrDefault(m => m.MaterialId == materialId);

    /// <summary>
    /// Документы, доступные материалу <b>на этом объекте</b> (уровень B → выбор в акте, уровень C): общие документы карточки,
    /// кроме исключённых на объекте, затем объектные/партийные. Акт видит и печатает только их.
    /// </summary>
    public IReadOnlyList<MaterialDocument> DocumentsOf(ObjectMaterial material)
        => AllDocumentsOf(material).Where(material.Uses).ToList();

    /// <summary>Все документы материала: все общие документы карточки (в том числе исключённые на объекте), затем объектные.</summary>
    public IReadOnlyList<MaterialDocument> AllDocumentsOf(ObjectMaterial material)
        => (ObjectCard(material)?.Documents ?? []).Concat(material.Documents).ToList();

    /// <summary>Название на объекте: ObjectDisplayName → CanonicalName.</summary>
    public string ObjectNameOf(ObjectMaterial material)
        => material.DisplayName.Trim().Length > 0 ? material.DisplayName : ObjectCard(material)?.Name ?? string.Empty;

    /// <summary>
    /// Материал акта для печати: итоговое название и выбранные документы (порядок — общие, затем объектные).
    /// null — материала объекта больше нет (связь не печатается).
    /// </summary>
    public (string Name, IReadOnlyList<MaterialDocument> Documents)? Resolve(Acts.ActMaterial inAct)
    {
        if (ObjectMaterial(inAct.ObjectMaterialId) is not { } m)
        {
            return null;
        }

        return (EffectiveName(inAct), DocumentsOf(m).Where(d => inAct.Includes(d.Id)).ToList());
    }

    /// <summary>Итоговое название материала в акте: ActDisplayNameOverride → ObjectDisplayName → CanonicalName.</summary>
    public string EffectiveName(Acts.ActMaterial inAct)
    {
        if (inAct.DisplayNameOverride.Trim().Length > 0)
        {
            return inAct.DisplayNameOverride;
        }

        return ObjectMaterial(inAct.ObjectMaterialId) is { } m ? ObjectNameOf(m) : string.Empty;
    }

    public SupportingDocument? SupportingDocument(Guid id) => _supporting.Get(id);

    public DesignDocument? DesignDocument(Guid id) => _design.Get(id) ?? _constructionDesign?.Get(id);

    public NormativeDocument? NormativeDocument(Guid id) => _normative.Get(id);

    /// <summary>Подпись назначения для пикеров: «ФИО — должность, организация».</summary>
    public string AssignmentTitle(PersonAssignment a)
    {
        string name = a.PersonNameSnapshot ?? Person(a.PersonId)?.FullName ?? "?";
        string org = a.OrganizationNameSnapshot ?? Organization(a.OrganizationId)?.Name ?? string.Empty;
        return string.Join(", ", new[] { $"{name} — {a.Position}", org }.Where(s => s.Length > 0));
    }

    /// <summary>
    /// Кандидаты в подписанты роли на дату: сначала подходящие по подсказке роли и периоду (как пикер legacy),
    /// затем остальные назначения объекта. Выбор любого назначения не запрещается.
    /// </summary>
    public IReadOnlyList<PersonAssignment> SuggestSignatories(SignatoryRole role, DateOnly? date)
    {
        var forObject = Assignments.Where(a => a.IsComplete && (a.ObjectId is null || a.ObjectId == Site.Id)).ToList();
        return forObject.Where(a => a.Suits(role, date))
            .Concat(forObject.Where(a => !a.Suits(role, date)))
            .ToList();
    }

    /// <summary>Список с поиском по Id и стабильным порядком.</summary>
    private sealed class Registry<T>
        where T : class
    {
        private readonly Func<T, Guid> _key;
        private readonly List<T> _items;
        private readonly Dictionary<Guid, T> _byId;

        public Registry(IEnumerable<T> items, Func<T, Guid> key)
        {
            _key = key;
            // Повтор одного Id (например, одинаковые строки справочника legacy) — одна запись.
            _items = items.DistinctBy(key).ToList();
            _byId = _items.ToDictionary(key);
        }

        public IReadOnlyList<T> Items => _items;

        public T? Get(Guid id) => _byId.GetValueOrDefault(id);

        /// <summary>Повторное добавление ничего не делает.</summary>
        public void Add(T item)
        {
            if (_byId.TryAdd(_key(item), item))
            {
                _items.Add(item);
            }
        }

        public bool Remove(Guid id)
        {
            if (!_byId.Remove(id, out var item))
            {
                return false;
            }

            _items.Remove(item);
            return true;
        }

        public void Reorder(IEnumerable<Guid> order)
        {
            var index = order.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
            var sorted = _items.OrderBy(x => index.TryGetValue(_key(x), out int i) ? i : int.MaxValue).ToList();
            _items.Clear();
            _items.AddRange(sorted);
        }
    }
}
