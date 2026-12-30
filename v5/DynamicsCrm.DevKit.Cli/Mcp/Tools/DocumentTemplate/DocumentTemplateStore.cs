#nullable enable
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate
{
    internal sealed record DocumentTemplateItem(
        Guid Id,
        string Name,
        string? DocumentType,
        int? RawDocumentType,
        string? EntityName,
        int? LanguageCode,
        string? TemplateStatus,
        string? ModifiedOn,
        string? Description,
        string? Version,
        string? OwnerId,
        string? OwnerType,
        string? Warning);

    internal sealed record DocumentTemplateSnapshot(
        DocumentTemplateItem Item,
        string? ContentBase64,
        string? ClientData);

    internal sealed record ViewDefinitionInfo(
        Guid ViewId,
        string Name,
        string EntityName,
        bool IsPersonalView,
        string? FetchXml,
        string? LayoutXml);

    internal sealed class DocumentTemplateStore(
        IOrganizationServiceAsync2 orgServiceAsync,
        MetadataService? metadataService)
    {
        private readonly IOrganizationServiceAsync2 _orgServiceAsync = orgServiceAsync ?? throw new ArgumentNullException(nameof(orgServiceAsync));
        private readonly MetadataService? _metadataService = metadataService;

        internal static ColumnSet ListColumns(DocumentTemplateScopeDescriptor scope) =>
            new(scope.PrimaryIdAttribute, "name", "documenttype", "associatedentitytypecode", "languagecode", "status", "modifiedon");

        internal static ColumnSet DetailColumns(DocumentTemplateScopeDescriptor scope) =>
            scope.IsPersonal
                ? new(scope.PrimaryIdAttribute, "name", "documenttype", "associatedentitytypecode", "languagecode", "status", "modifiedon", "description", "versionnumber", "ownerid")
                : new(scope.PrimaryIdAttribute, "name", "documenttype", "associatedentitytypecode", "languagecode", "status", "modifiedon", "description", "versionnumber");

        internal static ColumnSet DownloadColumns(DocumentTemplateScopeDescriptor scope) =>
            scope.IsPersonal
                ? new(scope.PrimaryIdAttribute, "name", "documenttype", "associatedentitytypecode", "languagecode", "status", "modifiedon", "description", "versionnumber", "ownerid", "content")
                : new(scope.PrimaryIdAttribute, "name", "documenttype", "associatedentitytypecode", "languagecode", "status", "modifiedon", "description", "versionnumber", "content");

        internal static ColumnSet SnapshotColumns(DocumentTemplateScopeDescriptor scope) =>
            scope.IsPersonal
                ? new(scope.PrimaryIdAttribute, "name", "documenttype", "associatedentitytypecode", "languagecode", "status", "modifiedon", "description", "versionnumber", "ownerid", "content", "clientdata")
                : new(scope.PrimaryIdAttribute, "name", "documenttype", "associatedentitytypecode", "languagecode", "status", "modifiedon", "description", "versionnumber", "content", "clientdata");

        internal static string EscapeDataverseLike(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            var sb = new StringBuilder(value.Length + 8);
            foreach (var ch in value)
            {
                if (ch is '[' or '%' or '_' or ']')
                    sb.Append('[').Append(ch).Append(']');
                else
                    sb.Append(ch);
            }
            return sb.ToString();
        }

        internal async Task<(List<DocumentTemplateItem> Items, bool Truncated)> ListAsync(
            DocumentTemplateScopeDescriptor scope,
            string? nameSubstring,
            DocumentTemplateType? documentType,
            string? entityName,
            int? languageCode,
            int maxRecords,
            CancellationToken cancellationToken)
        {
            var query = new QueryExpression(scope.LogicalName)
            {
                ColumnSet = ListColumns(scope),
                TopCount = maxRecords + 1
            };

            if (!string.IsNullOrWhiteSpace(nameSubstring))
                query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{EscapeDataverseLike(nameSubstring.Trim())}%");

            if (documentType.HasValue)
                query.Criteria.AddCondition("documenttype", ConditionOperator.Equal, (int)documentType.Value);

            if (!string.IsNullOrWhiteSpace(entityName))
                query.Criteria.AddCondition("associatedentitytypecode", ConditionOperator.Equal, entityName.Trim().ToLowerInvariant());

            if (languageCode.HasValue)
                query.Criteria.AddCondition("languagecode", ConditionOperator.Equal, languageCode.Value);

            query.AddOrder("name", OrderType.Ascending);
            query.AddOrder(scope.PrimaryIdAttribute, OrderType.Ascending);

            var result = await _orgServiceAsync.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
            var entities = (IList<Entity>?)result?.Entities ?? Array.Empty<Entity>();
            var truncated = result?.MoreRecords == true || entities.Count > maxRecords;

            var items = new List<DocumentTemplateItem>(Math.Min(entities.Count, maxRecords));
            for (var i = 0; i < entities.Count && i < maxRecords; i++)
                items.Add(MapItem(entities[i], scope, includeDetail: false));

            return (items, truncated);
        }

        internal async Task<DocumentTemplateItem> GetDetailAsync(
            DocumentTemplateScopeDescriptor scope,
            Guid id,
            CancellationToken cancellationToken)
        {
            var entity = await _orgServiceAsync.RetrieveAsync(scope.LogicalName, id, DetailColumns(scope), cancellationToken).ConfigureAwait(false);
            return MapItem(entity, scope, includeDetail: true);
        }

        internal async Task<DocumentTemplateSnapshot> GetDownloadSnapshotAsync(
            DocumentTemplateScopeDescriptor scope,
            Guid id,
            CancellationToken cancellationToken)
        {
            var entity = await _orgServiceAsync.RetrieveAsync(scope.LogicalName, id, DownloadColumns(scope), cancellationToken).ConfigureAwait(false);
            var item = MapItem(entity, scope, includeDetail: true);
            var content = entity.Contains("content") ? entity.GetAttributeValue<string>("content") : null;
            return new DocumentTemplateSnapshot(item, content, null);
        }

        internal async Task<DocumentTemplateSnapshot> GetFullSnapshotAsync(
            DocumentTemplateScopeDescriptor scope,
            Guid id,
            CancellationToken cancellationToken)
        {
            var entity = await _orgServiceAsync.RetrieveAsync(scope.LogicalName, id, SnapshotColumns(scope), cancellationToken).ConfigureAwait(false);
            var item = MapItem(entity, scope, includeDetail: true);
            var content = entity.Contains("content") ? entity.GetAttributeValue<string>("content") : null;
            var clientData = entity.Contains("clientdata") ? entity.GetAttributeValue<string>("clientdata") : null;
            return new DocumentTemplateSnapshot(item, content, clientData);
        }

        internal async Task<Guid?> FindDuplicateAsync(
            DocumentTemplateScopeDescriptor scope,
            string name,
            DocumentTemplateType documentType,
            string? entityName,
            int? languageCode,
            Guid? excludeId,
            Guid? ownerId,
            CancellationToken cancellationToken)
        {
            var query = new QueryExpression(scope.LogicalName)
            {
                ColumnSet = new ColumnSet(scope.PrimaryIdAttribute),
                TopCount = 2
            };
            query.Criteria.AddCondition("name", ConditionOperator.Equal, name);
            query.Criteria.AddCondition("documenttype", ConditionOperator.Equal, (int)documentType);
            if (!string.IsNullOrWhiteSpace(entityName))
                query.Criteria.AddCondition("associatedentitytypecode", ConditionOperator.Equal, entityName);
            if (languageCode.HasValue)
                query.Criteria.AddCondition("languagecode", ConditionOperator.Equal, languageCode.Value);
            if (scope.IsPersonal && ownerId.HasValue && ownerId.Value != Guid.Empty)
                query.Criteria.AddCondition("ownerid", ConditionOperator.Equal, ownerId.Value);

            var result = await _orgServiceAsync.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
            foreach (var e in (IEnumerable<Entity>?)result?.Entities ?? Array.Empty<Entity>())
            {
                if (excludeId.HasValue && e.Id == excludeId.Value)
                    continue;
                return e.Id;
            }
            return null;
        }

        internal async Task<Guid?> GetCurrentUserIdAsync(CancellationToken cancellationToken)
        {
            var response = await _orgServiceAsync.ExecuteAsync(new WhoAmIRequest(), cancellationToken).ConfigureAwait(false);
            if (response is WhoAmIResponse who && who.UserId != Guid.Empty)
                return who.UserId;
            return null;
        }

        internal async Task<int[]?> TryGetProvisionedLanguagesAsync(CancellationToken cancellationToken)
        {
            try
            {
                var response = await _orgServiceAsync.ExecuteAsync(new RetrieveProvisionedLanguagesRequest(), cancellationToken).ConfigureAwait(false);
                if (response is RetrieveProvisionedLanguagesResponse langResp && langResp.RetrieveProvisionedLanguages is { Length: > 0 } langs)
                    return langs;
            }
            catch
            {
                // Some unit-test fakes or restricted environments may not implement RetrieveProvisionedLanguagesRequest.
            }
            return null;
        }

        internal async Task<EntityMetadata> GetEntityMetadataAsync(string logicalName, CancellationToken cancellationToken)
        {
            if (_metadataService != null)
                return await _metadataService.FetchEntityMetadataAsync(logicalName).ConfigureAwait(false);

            var req = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest
            {
                LogicalName = logicalName,
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes | EntityFilters.Relationships,
                RetrieveAsIfPublished = false
            };
            var resp = (Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse)await _orgServiceAsync.ExecuteAsync(req, cancellationToken).ConfigureAwait(false);
            return resp.EntityMetadata;
        }

        internal async Task<ViewDefinitionInfo> GetViewInfoAsync(Guid viewId, bool isPersonalView, CancellationToken cancellationToken)
        {
            var table = isPersonalView ? "userquery" : "savedquery";
            var cols = new ColumnSet("name", "returnedtypecode", "fetchxml", "layoutxml");
            var entity = await _orgServiceAsync.RetrieveAsync(table, viewId, cols, cancellationToken).ConfigureAwait(false);
            var viewName = entity.GetAttributeValue<string>("name") ?? "";
            var returnedType = entity.GetAttributeValue<string>("returnedtypecode")?.Trim().ToLowerInvariant() ?? "";
            var fetchXml = entity.GetAttributeValue<string>("fetchxml");
            var layoutXml = entity.GetAttributeValue<string>("layoutxml");
            return new ViewDefinitionInfo(viewId, viewName, returnedType, isPersonalView, fetchXml, layoutXml);
        }

        internal async Task<(byte[]? Bytes, string? Warning)> TryExportExcelSeedAsync(
            EntityMetadata entityMetadata,
            ViewDefinitionInfo view,
            string[]? columns,
            CancellationToken cancellationToken)
        {
            var logicalName = entityMetadata.LogicalName?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(logicalName))
                return (null, "Entity logical name is missing; cannot call ExportToExcel.");

            var primaryId = !string.IsNullOrWhiteSpace(entityMetadata.PrimaryIdAttribute)
                ? entityMetadata.PrimaryIdAttribute!
                : $"{logicalName}id";
            var primaryName = !string.IsNullOrWhiteSpace(entityMetadata.PrimaryNameAttribute)
                ? entityMetadata.PrimaryNameAttribute!
                : "name";
            var otc = entityMetadata.ObjectTypeCode ?? 0;

            var effectiveCols = (columns ?? Array.Empty<string>())
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim().ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            string fetchXml;
            string layoutXml;
            if (effectiveCols.Length > 0)
            {
                var attrs = new StringBuilder();
                foreach (var col in effectiveCols)
                    attrs.Append($"<attribute name='{System.Security.SecurityElement.Escape(col)}' />");
                fetchXml =
                    $"<fetch version='1.0' output-format='xml-platform' mapping='logical' top='1' no-lock='true'>" +
                    $"<entity name='{System.Security.SecurityElement.Escape(logicalName)}'>" +
                    attrs +
                    $"<filter type='and'><condition attribute='{System.Security.SecurityElement.Escape(primaryId)}' operator='eq' value='00000000-0000-0000-0000-000000000000' /></filter>" +
                    "</entity></fetch>";

                var cells = new StringBuilder();
                foreach (var col in effectiveCols)
                    cells.Append($"<cell name='{System.Security.SecurityElement.Escape(col)}' width='150' />");
                layoutXml =
                    $"<grid name='resultset' object='{otc}' jump='{System.Security.SecurityElement.Escape(primaryName)}' select='1' icon='1' preview='1'>" +
                    $"<row name='result' id='{System.Security.SecurityElement.Escape(primaryId)}'>" +
                    cells +
                    "</row></grid>";
            }
            else
            {
                fetchXml = !string.IsNullOrWhiteSpace(view.FetchXml)
                    ? view.FetchXml!
                    : $"<fetch version='1.0' mapping='logical' top='1'><entity name='{System.Security.SecurityElement.Escape(logicalName)}'><attribute name='{System.Security.SecurityElement.Escape(primaryName)}' /></entity></fetch>";
                layoutXml = !string.IsNullOrWhiteSpace(view.LayoutXml)
                    ? view.LayoutXml!
                    : $"<grid name='resultset' object='{otc}' jump='{System.Security.SecurityElement.Escape(primaryName)}' select='1' icon='1' preview='1'><row name='result' id='{System.Security.SecurityElement.Escape(primaryId)}'><cell name='{System.Security.SecurityElement.Escape(primaryName)}' width='150' /></row></grid>";
            }

            try
            {
                var req = new OrganizationRequest("ExportToExcel")
                {
                    ["View"] = new EntityReference(view.IsPersonalView ? "userquery" : "savedquery", view.ViewId),
                    ["FetchXml"] = fetchXml,
                    ["LayoutXml"] = layoutXml
                };

                var resp = await _orgServiceAsync.ExecuteAsync(req, cancellationToken).ConfigureAwait(false);
                if (resp?.Results == null || !resp.Results.Contains("ExcelFile"))
                    return (null, "Dataverse ExportToExcel did not return an ExcelFile payload.");

                byte[]? bytes = resp.Results["ExcelFile"] switch
                {
                    byte[] raw when raw.Length > 0 => raw,
                    string b64 when !string.IsNullOrWhiteSpace(b64) => Convert.FromBase64String(b64.Trim()),
                    _ => null
                };
                if (bytes is not { Length: > 0 })
                    return (null, "Dataverse ExportToExcel returned an empty ExcelFile payload.");

                var check = OfficePackageValidator.ValidatePackage(bytes, DocumentTemplateType.Excel, requireCrmBinding: false);
                if (!check.Safe)
                    return (null, "Dataverse ExportToExcel returned an invalid Excel package.");

                return (bytes, null);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (null, $"Native ExportToExcel seed unavailable ({ex.Message}).");
            }
        }

        internal async Task<Entity?> FindPrincipalAsync(EntityReference principal, CancellationToken cancellationToken)
        {
            var isUser = string.Equals(principal.LogicalName, "systemuser", StringComparison.OrdinalIgnoreCase);
            var query = new QueryExpression(principal.LogicalName)
            {
                ColumnSet = new ColumnSet(isUser ? "fullname" : "name"),
                TopCount = 1
            };
            query.Criteria.AddCondition(isUser ? "systemuserid" : "teamid", ConditionOperator.Equal, principal.Id);
            var result = await _orgServiceAsync.RetrieveMultipleAsync(query, cancellationToken).ConfigureAwait(false);
            return result?.Entities?.FirstOrDefault();
        }

        internal async Task<AccessRights> ReadDirectAccessAsync(
            EntityReference target,
            EntityReference principal,
            CancellationToken cancellationToken)
        {
            var response = (RetrieveSharedPrincipalsAndAccessResponse)await _orgServiceAsync
                .ExecuteAsync(new RetrieveSharedPrincipalsAndAccessRequest { Target = target }, cancellationToken)
                .ConfigureAwait(false);
            var accesses = response.PrincipalAccesses
                ?? throw new InvalidOperationException("Dataverse did not return sharing permissions.");
            return accesses.FirstOrDefault(a =>
                a.Principal != null &&
                a.Principal.Id == principal.Id &&
                string.Equals(a.Principal.LogicalName, principal.LogicalName, StringComparison.OrdinalIgnoreCase))?.AccessMask
                ?? AccessRights.None;
        }

        internal async Task<AccessRights?> TryReadEffectiveAccessAsync(
            EntityReference target,
            EntityReference principal,
            CancellationToken cancellationToken)
        {
            try
            {
                var response = await _orgServiceAsync
                    .ExecuteAsync(new RetrievePrincipalAccessRequest { Target = target, Principal = principal }, cancellationToken)
                    .ConfigureAwait(false);
                if (response is RetrievePrincipalAccessResponse accessResp)
                    return accessResp.AccessRights;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Effective access lookup is advisory; direct share outcome still stands.
            }
            return null;
        }

        internal static DocumentTemplateItem MapItem(Entity entity, DocumentTemplateScopeDescriptor scope, bool includeDetail)
        {
            var id = entity.Id != Guid.Empty
                ? entity.Id
                : (entity.Contains(scope.PrimaryIdAttribute) ? entity.GetAttributeValue<Guid>(scope.PrimaryIdAttribute) : Guid.Empty);
            var name = entity.GetAttributeValue<string>("name") ?? "";

            int? rawDocType = entity.Contains("documenttype") && entity["documenttype"] is OptionSetValue osv
                ? osv.Value
                : null;
            var mappedType = DocumentTemplateRequest.FromOptionValue(rawDocType);
            string? docTypeStr = mappedType.HasValue ? DocumentTemplateRequest.GetTypeName(mappedType.Value) : null;
            string? warning = rawDocType.HasValue && !mappedType.HasValue
                ? $"Unknown documenttype choice value '{rawDocType.Value}'; file extension cannot be inferred."
                : null;

            string? entityName = null;
            if (entity.Contains("associatedentitytypecode") && entity["associatedentitytypecode"] != null)
                entityName = entity["associatedentitytypecode"].ToString()?.Trim().ToLowerInvariant();

            int? langCode = entity.Contains("languagecode") && entity["languagecode"] is int lcid ? lcid : null;

            string? templateStatus = null;
            if (entity.Contains("status") && entity["status"] is bool statusBool)
                templateStatus = statusBool ? "draft" : "activated";

            string? modifiedOn = null;
            if (entity.Contains("modifiedon") && entity["modifiedon"] is DateTime dt)
                modifiedOn = dt.ToUniversalTime().ToString("O");

            string? description = null;
            string? version = null;
            string? ownerId = null;
            string? ownerType = null;

            if (includeDetail)
            {
                description = entity.Contains("description") ? entity.GetAttributeValue<string>("description") : null;
                if (entity.Contains("versionnumber") && entity["versionnumber"] != null)
                {
                    version = entity["versionnumber"] is long vn
                        ? vn.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        : entity["versionnumber"].ToString();
                }
                if (scope.IsPersonal && entity.Contains("ownerid") && entity["ownerid"] is EntityReference ownerRef)
                {
                    ownerId = ownerRef.Id != Guid.Empty ? ownerRef.Id.ToString("D") : null;
                    ownerType = ownerRef.LogicalName;
                }
            }

            return new DocumentTemplateItem(
                id, name, docTypeStr, rawDocType, entityName, langCode, templateStatus, modifiedOn,
                description, version, ownerId, ownerType, warning);
        }
    }
}
