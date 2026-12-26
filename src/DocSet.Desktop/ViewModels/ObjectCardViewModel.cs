using System.Collections.ObjectModel;
using System.Globalization;
using DocSet.Application.Common;
using DocSet.Application.Generation;
using DocSet.Application.Grid;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Desktop.Mvvm;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Objects;
using DocSet.Domain.People;

namespace DocSet.Desktop.ViewModels;

/// <summary>
/// Карточка объекта: то, что не повторяется в каждом акте — наименование и адрес, застройщик / лицо, осуществляющее
/// строительство / проектировщик, основные представители и экземпляры для новых актов, настройки генерации
/// (маска номера, реестры, приложения), где хранятся данные и проверка шаблонов.
/// </summary>
public sealed class ObjectCardViewModel : ObservableBase
{
    private readonly ObjectSession _session;
    private readonly ObjectData _data;
    private readonly IRegistryRenderer _registries;
    private readonly string? _templatesSource;
    private string _templateReport = string.Empty;
    private bool _rebuilding;

    public ObjectCardViewModel(ObjectSession session, ObjectData data, IRegistryRenderer registries, string? templatesSource)
    {
        _session = session;
        _data = data;
        _registries = registries;
        _templatesSource = templatesSource;
        CheckTemplatesCommand = new RelayCommand(CheckTemplates);
        AddOrganizationCommand = new RelayCommand(p => AskAndAddOrganization(p as string));
        AddRepresentativeCommand = new RelayCommand(p => AskAndAddRepresentative(p is SignatoryRole r ? r : null));
        OpenOrganizationsCommand = new RelayCommand(() => Navigate?.Invoke(ShellSection.Organizations));
        OpenPeopleCommand = new RelayCommand(() => Navigate?.Invoke(ShellSection.People));
        RestoreTemplatesCommand = new RelayCommand(RestoreTemplates, () => templatesSource is not null);
        Rebuild();
        CheckTemplates();
    }

    private ObjectSite Site => _data.Catalog.Site;

    private ObjectSettings Settings => Site.Settings;

    public string Name
    {
        get => Site.Name;
        set => Track(Site.Name, value?.Trim() ?? string.Empty, name => Site.Name = name, "Наименование объекта");
    }

    public string Address
    {
        get => Site.Address;
        set => Track(Site.Address, value?.Trim() ?? string.Empty, address => Site.Address = address, "Адрес объекта");
    }

    public ObservableCollection<PickItem<Guid?>> Organizations { get; } = [];

    public PickItem<Guid?>? Customer
    {
        get => Organizations.FirstOrDefault(o => o.Value == Site.CustomerId);
        set => SetParticipant(Site.CustomerId, Site.CustomerSnapshot, value?.Value,
            (id, snapshot) => (Site.CustomerId, Site.CustomerSnapshot) = (id, snapshot));
    }

    public PickItem<Guid?>? GeneralContractor
    {
        get => Organizations.FirstOrDefault(o => o.Value == Site.GeneralContractorId);
        set => SetParticipant(Site.GeneralContractorId, Site.GeneralContractorSnapshot, value?.Value,
            (id, snapshot) => (Site.GeneralContractorId, Site.GeneralContractorSnapshot) = (id, snapshot));
    }

    public PickItem<Guid?>? Designer
    {
        get => Organizations.FirstOrDefault(o => o.Value == Site.DesignerId);
        set => SetParticipant(Site.DesignerId, Site.DesignerSnapshot, value?.Value,
            (id, snapshot) => (Site.DesignerId, Site.DesignerSnapshot) = (id, snapshot));
    }

    public string DefaultCopies
    {
        get => Settings.DefaultCopies;
        set => Update(s => s with { DefaultCopies = value?.Trim() ?? string.Empty });
    }

    public ObservableCollection<DefaultSignatorySlot> DefaultSignatories { get; } = [];

    public bool ShortSignatoryNames
    {
        get => Settings.ShortSignatoryNames;
        set => Update(s => s with { ShortSignatoryNames = value });
    }

    public bool MaterialNamesInAppendix
    {
        get => Settings.MaterialNamesInAppendix;
        set => Update(s => s with { MaterialNamesInAppendix = value });
    }

    public bool SheetCountInAppendix
    {
        get => Settings.SheetCountInAppendix;
        set => Update(s => s with { SheetCountInAppendix = value });
    }

    public bool MaterialRegistryEnabled
    {
        get => Settings.MaterialRegistryEnabled;
        set => Update(s => s with { MaterialRegistryEnabled = value });
    }

    public bool AppendixRegistryEnabled
    {
        get => Settings.AppendixRegistryEnabled;
        set => Update(s => s with { AppendixRegistryEnabled = value });
    }

    /// <summary>Порог реестра: форма АОСР 344/пр — «более 5 документов».</summary>
    private string? _rawThreshold;

    public string RegistryThreshold
    {
        get => _rawThreshold ?? Settings.RegistryThreshold.ToString(CultureInfo.InvariantCulture);
        set
        {
            bool valid = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 0;
            Track((_rawThreshold, Settings.RegistryThreshold), valid ? (null, n) : (value, Settings.RegistryThreshold),
                state =>
                {
                    _rawThreshold = state.Item1;
                    Site.Settings = Settings with { RegistryThreshold = state.Item2 };
                }, "Порог реестра");
        }
    }

    internal DraftInput? CaptureDraftInput(string? field = null, string? text = null)
    {
        string? current = field switch
        {
            nameof(Name) => Name,
            nameof(Address) => Address,
            nameof(DefaultCopies) => DefaultCopies,
            nameof(DefaultSuffix) => DefaultSuffix,
            nameof(RegistryThreshold) => RegistryThreshold,
            _ => null,
        };
        if (current is not null && text is not null && current != text)
            return new("card", Site.Id, field!, text, IsActive: true);
        return _rawThreshold is { } raw ? new("card", Site.Id, nameof(RegistryThreshold), raw) : null;
    }

    internal void RestoreDraftInputs(IEnumerable<DraftInput> inputs)
    {
        foreach (var input in inputs.Where(input => input.Section == "card" && input.RowId == Site.Id))
            switch (input.Field)
            {
                case nameof(Name): Name = input.Text; break;
                case nameof(Address): Address = input.Text; break;
                case nameof(DefaultCopies): DefaultCopies = input.Text; break;
                case nameof(DefaultSuffix): DefaultSuffix = input.Text; break;
                case nameof(RegistryThreshold): RegistryThreshold = input.Text; break;
            }
    }

    internal IEnumerable<string> ValidateDraftInput() =>
        _rawThreshold is null ? [] : ["Порог реестра должен быть целым неотрицательным числом."];

    public ObservableCollection<RemoveBlockOption> RemoveBlocks { get; } = [];

    public ObservableCollection<MaskSlot> Mask { get; } = [];

    public IReadOnlyList<string> MaskFields { get; } = ["", .. ActNumberFields.All];

    public string ObjectFolder => _session.Location.Folder;

    public string LibraryFolder => _session.Library.Folder;

    public string TemplatesFolder => _session.Location.TemplatesFolder;

    public string TemplateReport
    {
        get => _templateReport;
        private set => SetField(ref _templateReport, value);
    }

    public RelayCommand CheckTemplatesCommand { get; }

    /// <summary>«+ Организация» у поля участника (параметр — Customer / GeneralContractor / Designer): создать и сразу выбрать.</summary>
    public RelayCommand AddOrganizationCommand { get; }

    /// <summary>«+ Представитель…»: новый человек и/или назначение на объекте из карточки объекта, сразу — основной представитель роли.</summary>
    public RelayCommand AddRepresentativeCommand { get; }

    public RelayCommand OpenOrganizationsCommand { get; }

    public RelayCommand OpenPeopleCommand { get; }

    /// <summary>Перейти в раздел (задаёт оболочка).</summary>
    public Action<ShellSection>? Navigate { get; set; }

    /// <summary>Запрос новой организации: наименование и реквизиты (null — отмена). Задаёт окно.</summary>
    public Func<(string Name, string Requisites)?>? AskOrganization { get; set; }

    /// <summary>Запрос представителя (null — отмена). Задаёт окно; подсказки — <see cref="PersonDefaults"/>.</summary>
    public Func<SignatoryRole?, RepresentativeRequest?>? AskRepresentative { get; set; }

    public Action<string>? ShowMessage { get; set; }

    public IReadOnlyList<string> PersonNames => _data.Catalog.Persons.Select(p => p.FullName).Where(n => n.Length > 0).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    public IReadOnlyList<string> OrganizationNames => _data.Catalog.Organizations.Select(o => o.Name).Where(n => n.Length > 0).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Текущие организация и должность человека из его карточки (подсказка для нового назначения).</summary>
    public (string Organization, string Position, string Nrs)? PersonDefaults(string fullName)
    {
        var people = _data.Catalog.Persons.Where(x => string.Equals(x.FullName, fullName.Trim(), StringComparison.CurrentCultureIgnoreCase)).Take(2).ToList();
        if (people.Count != 1) return null;
        var p = people[0];
        return (p.CurrentOrganizationId is { } o ? _data.Catalog.Organization(o)?.Name ?? string.Empty : string.Empty, p.CurrentPosition, p.NrsNumber);
    }

    /// <summary>Суффикс новых актов («ЭОМ»): рабочий признак системы, виден в номере и в фильтре таблицы актов.</summary>
    public string DefaultSuffix
    {
        get => Settings.DefaultSuffix;
        set => Update(s => s with { DefaultSuffix = value?.Trim() ?? string.Empty });
    }

    /// <summary>Живой пример номера нового акта по текущей маске и суффиксу.</summary>
    public string NumberPreview
    {
        get
        {
            int next = _data.Acts.Select(a => a.NumberBase ?? 0).DefaultIfEmpty(0).Max() + 1;
            var sample = new Act { NumberBase = next, NumberSuffix = Settings.DefaultSuffix, Level1 = "Уровень1", Level2 = "Уровень2", Level3 = "Уровень3" };
            string number = ActNumbering.FinalNumber(sample, Settings.NumberMask);
            return number.Length == 0 ? "Маска пуста — номер акта будет пустым" : $"Следующий акт: {number}  (порядковый № {next}" + (Settings.DefaultSuffix.Length > 0 ? $", суффикс «{Settings.DefaultSuffix}»)" : ", без суффикса)");
        }
    }

    /// <summary>Роли, у которых в строке подписанта печатаются реквизиты организации (настройка объекта).</summary>
    public ObservableCollection<RoleOption> RequisitesRoles { get; } = [];

    /// <summary>Создать организацию в общей библиотеке (или найти одноимённую) и, если указан участник, сразу выбрать её.</summary>
    public Organization AddOrganization(string name, string requisites, string? participant)
        => _session.EditingHistory.Group("Организация и участник строительства",
            () => AddOrganizationCore(name, requisites, participant), Rebuild);

    private Organization AddOrganizationCore(string name, string requisites, string? participant)
    {
        // Такая организация уже есть в общем справочнике — выбрать её, а не плодить дубль.
        var sameName = _data.Catalog.Organizations.Where(o => string.Equals(o.Name.Trim(), name.Trim(), StringComparison.CurrentCultureIgnoreCase)).Take(2).ToList();
        if (sameName.Count > 1) throw new InvalidOperationException("Найдено несколько организаций с таким названием. Уточните записи в разделе «Организации».");
        var org = sameName.FirstOrDefault();
        if (org is not null && requisites.Trim().Length > 0 && org.Requisites.Trim().Length > 0 &&
            !string.Equals(org.Requisites.Trim(), requisites.Trim(), StringComparison.CurrentCultureIgnoreCase))
            throw new InvalidOperationException("Название организации совпадает, но реквизиты отличаются. Проверьте записи в разделе «Организации».");
        if (org is null)
        {
            org = _data.Organizations.Add(new Organization { Name = name.Trim(), Requisites = requisites.Trim() }).Item;
            if (org.IsObjectOnly) _data.MarkObjectChanged(); else _data.MarkLibraryChanged(org.Id);
        }
        else if (org.Requisites.Trim().Length == 0 && requisites.Trim().Length > 0)
        {
            if (_data.Organizations.RowOf(org) is { } row) row["Requisites"] = requisites.Trim();
        }
        Rebuild();
        var pick = Organizations.First(o => o.Value == org.Id);
        switch (participant)
        {
            case "Customer":
                Customer = pick;
                break;
            case "GeneralContractor":
                GeneralContractor = pick;
                break;
            case "Designer":
                Designer = pick;
                break;
        }

        return org;
    }

    /// <summary>
    /// Представитель из карточки объекта: человек (существующий по ФИО или новый), назначение на объекте (организация,
    /// должность, документ о полномочиях — снимок) и, если роль задана, — основной представитель этой роли для новых актов.
    /// </summary>
    public PersonAssignment AddRepresentative(SignatoryRole? role, RepresentativeRequest r)
        => _session.EditingHistory.Group("Представитель и назначение", () => AddRepresentativeCore(role, r), Rebuild);

    private PersonAssignment AddRepresentativeCore(SignatoryRole? role, RepresentativeRequest r)
    {
        var catalog = _data.Catalog;
        var organizations = catalog.Organizations.Where(o => string.Equals(o.Name, r.Organization.Trim(), StringComparison.CurrentCultureIgnoreCase)).Take(2).ToList();
        if (organizations.Count > 1) throw new InvalidOperationException("Найдено несколько организаций с таким названием. Уточните записи в разделе «Организации».");
        var people = catalog.Persons.Where(p => string.Equals(p.FullName, r.FullName.Trim(), StringComparison.CurrentCultureIgnoreCase)).Take(2).ToList();
        if (people.Count > 1) throw new InvalidOperationException("Найдено несколько людей с таким ФИО. Уточните записи в разделе «Люди».");
        var person = people.FirstOrDefault();
        if (person is not null && r.Nrs.Trim().Length > 0 && person.NrsNumber.Trim().Length > 0 &&
            !string.Equals(person.NrsNumber.Trim(), r.Nrs.Trim(), StringComparison.CurrentCultureIgnoreCase))
            throw new InvalidOperationException("ФИО совпадает, но данные НРС отличаются. Проверьте записи в разделе «Люди».");
        var org = organizations.FirstOrDefault() ?? AddOrganization(r.Organization, string.Empty, null);
        if (person is null)
        {
            person = _data.Persons.Add(new Person { FullName = r.FullName.Trim(), NrsNumber = r.Nrs.Trim(), CurrentOrganizationId = org.Id, CurrentPosition = r.Position.Trim(), IsObjectOnly = org.IsObjectOnly }).Item;
            if (person.IsObjectOnly) _data.MarkObjectChanged(); else _data.MarkLibraryChanged(person.Id);
        }

        var assignment = new PersonAssignment { ObjectId = Site.Id, OrganizationId = org.Id, Position = r.Position.Trim(), AuthorityDocument = r.Authority.Trim() };
        ObjectData.ApplyPersonDefaults(assignment, person);
        if (role is { } hint)
        {
            assignment.RoleHints.Add(SignatoryRoles.HintFor(hint));
        }

        _data.Assignments.Add(assignment);
        if (role is { } target)
        {
            SetDefaultSignatory(target, assignment.Id);
        }

        Rebuild();
        return assignment;
    }

    private void AskAndAddOrganization(string? participant)
    {
        if (AskOrganization?.Invoke() is { } input)
        {
            try { AddOrganization(input.Name, input.Requisites, participant); }
            catch (InvalidOperationException ex) { ShowMessage?.Invoke(ex.Message); }
        }
    }

    private void AskAndAddRepresentative(SignatoryRole? role)
    {
        if (AskRepresentative?.Invoke(role) is { } request)
        {
            try { AddRepresentative(role, request); }
            catch (InvalidOperationException ex) { ShowMessage?.Invoke(ex.Message); }
        }
    }

    public RelayCommand RestoreTemplatesCommand { get; }

    /// <summary>Пересобрать списки (организации и назначения меняются в других разделах).</summary>
    public void Rebuild()
    {
        // Пока списки пересобираются, выпадающие списки сбрасывают выбор (null) — это не выбор пользователя.
        _rebuilding = true;
        try
        {
            RebuildLists();
        }
        finally
        {
            _rebuilding = false;
        }

        OnPropertyChanged(string.Empty);
    }

    private void RebuildLists()
    {
        Organizations.Clear();
        Organizations.Add(new PickItem<Guid?>(null, "— не выбрана —"));
        foreach (var o in _data.Catalog.Organizations.OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            Organizations.Add(new PickItem<Guid?>(o.Id, o.Name));
        }

        DefaultSignatories.Clear();
        foreach (var role in SignatoryRoles.All)
        {
            var options = new List<PickItem<Guid?>> { new(null, "— не задан —") };
            options.AddRange(_data.Catalog.SuggestSignatories(role, null).Select(a => new PickItem<Guid?>(a.Id, _data.Catalog.AssignmentTitle(a))));
            DefaultSignatories.Add(new DefaultSignatorySlot(this, role, options, Settings.DefaultSignatories.TryGetValue(role, out var id) ? id : null));
        }

        RequisitesRoles.Clear();
        foreach (var role in SignatoryRoles.All.Where(r => r is not SignatoryRole.Other2 and not SignatoryRole.Other3))
        {
            RequisitesRoles.Add(new RoleOption(role, Settings.RequisitesRoles.Contains(role), (r, on) => SetRequisitesRole(r, on)));
        }

        RemoveBlocks.Clear();
        foreach (var role in new[] { SignatoryRole.GeneralContractor, SignatoryRole.GeneralContractorSupervisor, SignatoryRole.Designer, SignatoryRole.Contractor, SignatoryRole.Other1 })
        {
            RemoveBlocks.Add(new RemoveBlockOption(this, role, Settings.RemoveEmptyRoleBlocks.Contains(role)));
        }

        Mask.Clear();
        var mask = Settings.NumberMask;
        for (int i = 0; i < 12; i += 2)
        {
            Mask.Add(new MaskSlot(this, i / 2, i < mask.Count ? mask[i] : string.Empty, i + 1 < mask.Count ? mask[i + 1] : string.Empty));
        }
    }

    private void SetParticipant(Guid? previous, OrganizationSnapshot? snapshot, Guid? next, Action<Guid?, OrganizationSnapshot?> apply)
    {
        if (!_rebuilding && previous != next)
            Track((previous, snapshot), (next, (OrganizationSnapshot?)null), value => apply(value.Item1, value.Item2), "Участник строительства");
    }

    internal void SetDefaultSignatory(SignatoryRole role, Guid? id)
        => UpdateUnlessRebuilding(s =>
        {
            var map = s.DefaultSignatories.ToDictionary(kv => kv.Key, kv => kv.Value);
            if (id is { } v)
            {
                map[role] = v;
            }
            else
            {
                map.Remove(role);
            }

            return s with { DefaultSignatories = map };
        });

    internal void SetRequisitesRole(SignatoryRole role, bool on)
        => Update(s =>
        {
            var set = s.RequisitesRoles.ToHashSet();
            foreach (var r in role == SignatoryRole.Other1 ? [SignatoryRole.Other1, SignatoryRole.Other2, SignatoryRole.Other3] : new[] { role })
            {
                if (on)
                {
                    set.Add(r);
                }
                else
                {
                    set.Remove(r);
                }
            }

            return s with { RequisitesRoles = set };
        });

    internal void SetRemoveBlock(SignatoryRole role, bool remove)
        => Update(s =>
        {
            var set = s.RemoveEmptyRoleBlocks.ToHashSet();
            if (remove)
            {
                set.Add(role);
            }
            else
            {
                set.Remove(role);
            }

            return s with { RemoveEmptyRoleBlocks = set };
        });

    internal void MaskChanged()
    {
        var list = new List<string>();
        foreach (var slot in Mask)
        {
            list.Add(slot.Literal);
            list.Add(slot.Field);
        }

        while (list.Count > 2 && list[^1].Length == 0 && list[^2].Length == 0)
        {
            list.RemoveRange(list.Count - 2, 2);
        }

        Update(s => s with { NumberMask = list });
    }

    private void Track<T>(T before, T after, Action<T> set, string description, bool rebuild = false)
    {
        if (_rebuilding || EqualityComparer<T>.Default.Equals(before, after)) return;
        void Apply(T value, bool replay)
        {
            set(value);
            _data.MarkObjectChanged();
            if (rebuild && replay) Rebuild();
            else OnPropertyChanged(string.Empty);
        }
        Apply(after, false);
        _session.EditingHistory.Push(new DelegateAction(description, () => Apply(before, true), () => Apply(after, true)));
    }

    private void Update(Func<ObjectSettings, ObjectSettings> change)
        => Track(Settings, change(Settings), value => Site.Settings = value, "Настройки объекта", rebuild: true);

    private void UpdateUnlessRebuilding(Func<ObjectSettings, ObjectSettings> change)
    {
        if (!_rebuilding)
        {
            Update(change);
        }
    }

    private void CheckTemplates()
    {
        var lines = new List<string>();
        var docx = _session.Renderer.ValidateTemplate(_session.Location.TemplatePath(Domain.Acts.ActTypes.Aosr));
        lines.Add(docx.IsValid ? "АОСР.docx — OK" + (docx.Warnings.Count > 0 ? " (" + string.Join("; ", docx.Warnings) + ")" : string.Empty) : "АОСР.docx — " + string.Join("; ", docx.Errors));
        foreach (string file in new[] { AosrRegistries.MaterialsTemplate, AosrRegistries.SupportingTemplate })
        {
            var check = _registries.ValidateTemplate(_session.Location.TemplateFile(file));
            lines.Add(check.IsValid ? $"{file} — OK" : $"{file} — " + string.Join("; ", check.Errors));
        }

        TemplateReport = string.Join("\n", lines);
    }

    private void RestoreTemplates()
    {
        int n = ObjectSetup.CopyTemplates(_templatesSource, _session.Location, overwrite: true);
        CheckTemplates();
        TemplateReport = $"Скопировано шаблонов из поставки DocSet: {n}\n" + TemplateReport;
    }
}

/// <summary>Флажок роли (например, «реквизиты организации в строке подписанта»).</summary>
public sealed class RoleOption(SignatoryRole role, bool isOn, Action<SignatoryRole, bool> changed) : ObservableBase
{
    private bool _isOn = isOn;

    public SignatoryRole Role => role;

    public string Title => role == SignatoryRole.Other1 ? "Иные лица" : SignatoryRoles.Title(role);

    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (SetField(ref _isOn, value))
            {
                changed(role, value);
            }
        }
    }
}

/// <summary>Новый представитель из карточки объекта: ФИО (существующий или новый человек) и назначение.</summary>
public sealed record RepresentativeRequest(string FullName, string Nrs, string Organization, string Position, string Authority);

public sealed class DefaultSignatorySlot(ObjectCardViewModel owner, SignatoryRole role, IReadOnlyList<PickItem<Guid?>> options, Guid? current) : ObservableBase
{
    private PickItem<Guid?> _selected = options.FirstOrDefault(o => o.Value == current) ?? options[0];

    public SignatoryRole Role => role;

    public string Title => SignatoryRoles.Title(role);

    public IReadOnlyList<PickItem<Guid?>> Options => options;

    public PickItem<Guid?> Selected
    {
        get => _selected;
        set
        {
            if (value is not null && SetField(ref _selected, value))
            {
                owner.SetDefaultSignatory(role, value.Value);
            }
        }
    }
}

public sealed class RemoveBlockOption(ObjectCardViewModel owner, SignatoryRole role, bool remove) : ObservableBase
{
    private bool _remove = remove;

    public string Title => SignatoryRoles.Title(role);

    public bool Remove
    {
        get => _remove;
        set
        {
            if (SetField(ref _remove, value))
            {
                owner.SetRemoveBlock(role, value);
            }
        }
    }
}

/// <summary>Пара маски номера: литерал + поле акта (legacy мс1…мс12).</summary>
public sealed class MaskSlot(ObjectCardViewModel owner, int index, string literal, string field) : ObservableBase
{
    private string _literal = literal;
    private string _field = field;

    public int Index => index + 1;

    public string Literal
    {
        get => _literal;
        set
        {
            if (SetField(ref _literal, value ?? string.Empty))
            {
                owner.MaskChanged();
            }
        }
    }

    public string Field
    {
        get => _field;
        set
        {
            if (SetField(ref _field, value ?? string.Empty))
            {
                owner.MaskChanged();
            }
        }
    }
}
