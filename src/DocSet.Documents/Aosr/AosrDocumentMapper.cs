using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DocSet.Domain.Acts;
using DocSet.Domain.Acts.Aosr;
using DocSet.Domain.Objects;

namespace DocSet.Documents.Aosr;

/// <summary>
/// Mapping «доменный акт + справочники объекта → <see cref="AosrDocumentData"/>». Тексты пунктов берутся из
/// доменной проекции <see cref="AosrProjection"/>; генератор DOCX получает только готовые данные документа
/// и ничего не знает о хранилище, UI и доменной модели.
/// </summary>
public static class AosrDocumentMapper
{
    public static AosrDocumentData Map(Act act, ObjectCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(act);
        ArgumentNullException.ThrowIfNull(catalog);
        var site = catalog.Site;
        var texts = AosrProjection.Build(act, catalog);

        var signatories = new Dictionary<SignatoryRole, SignatoryInfo>();
        foreach (var (role, assignmentId) in act.Signatories)
        {
            var assignment = catalog.Assignment(assignmentId);
            if (assignment is null)
            {
                continue;
            }

            var person = catalog.Person(assignment.PersonId);
            var organization = catalog.Organization(assignment.OrganizationId);
            bool withRequisites = assignment.IncludeOrganizationRequisites || site.Settings.RequisitesRoles.Contains(role);
            string? requisites = withRequisites
                ? assignment.OrganizationRequisitesOverride ?? organization?.Requisites
                : null;
            signatories[role] = new SignatoryInfo(
                assignment.Position,
                assignment.OrganizationNameSnapshot ?? organization?.Name ?? string.Empty,
                assignment.PersonNameSnapshot ?? person?.FullName ?? string.Empty,
                assignment.AuthorityDocument,
                string.IsNullOrEmpty(assignment.PersonNrsSnapshot ?? person?.NrsNumber) ? null : assignment.PersonNrsSnapshot ?? person?.NrsNumber,
                string.IsNullOrEmpty(requisites) ? null : requisites);
        }

        return new AosrDocumentData
        {
            ActNumber = texts.ActNumber,
            ObjectName = site.Name,
            ObjectAddress = site.Address,
            Customer = Org(catalog.Organization(site.CustomerId), site.CustomerSnapshot),
            GeneralContractor = Org(catalog.Organization(site.GeneralContractorId), site.GeneralContractorSnapshot),
            Designer = Org(catalog.Organization(site.DesignerId), site.DesignerSnapshot),
            WorkName = texts.WorkTitle,
            DesignDocumentation = texts.DesignDocumentation,
            Materials = texts.Materials,
            ExecutiveSchemes = texts.ExecutiveSchemes,
            TestReports = texts.TestReports,
            StartDate = act.StartDate,
            EndDate = act.EndDate,
            ActDate = act.ActDate,
            NormativeDocuments = texts.NormativeDocuments,
            DesignDocumentReferences = texts.DesignReferences,
            NextWorks = act.NextWorks,
            AdditionalInfo = act.AdditionalInfo,
            CopiesCount = act.Copies,
            Attachments = texts.Attachments,
            Signatories = signatories,
            OmitBlocksWhenEmpty = site.Settings.RemoveEmptyRoleBlocks.ToHashSet(),
            ShortenSignatureNames = site.Settings.ShortSignatoryNames,
        };
    }

    /// <summary>
    /// Хэш входных данных документа: значения закладок, удаляемые блоки и версия шаблона в каноническом порядке.
    /// Одинаковые данные → одинаковый хэш, независимо от порядка словарей.
    /// </summary>
    public static string InputHash(AosrDocumentData data, string templateVersion)
    {
        var values = AosrBookmarkMap.Build(data);
        var sb = new StringBuilder();
        sb.Append("template=").Append(templateVersion).Append('\n');
        foreach (var (key, value) in values.Bookmarks.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            sb.Append(key).Append('=').Append(value.Replace("\r", string.Empty, StringComparison.Ordinal)).Append('\n');
        }

        foreach (string remove in values.RemoveTablesContainingBookmarks.Order(StringComparer.Ordinal))
        {
            sb.Append("remove=").Append(remove).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static OrganizationInfo Org(Organization? o, OrganizationSnapshot? snapshot) => new(snapshot?.Name ?? o?.Name ?? string.Empty, snapshot?.Requisites ?? o?.Requisites ?? string.Empty);
}

/// <summary>Служебные метаданные DOCX. Не участвуют в Golden semantic diff.</summary>
public sealed record DocumentMetadata(string Author, DateTimeOffset GeneratedAt)
{
    /// <summary>До появления пользователей программы автор и последний изменивший — «DocSet».</summary>
    public static DocumentMetadata DocSet(DateTimeOffset generatedAt) => new("DocSet", generatedAt);

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Author} {GeneratedAt:O}");
}
