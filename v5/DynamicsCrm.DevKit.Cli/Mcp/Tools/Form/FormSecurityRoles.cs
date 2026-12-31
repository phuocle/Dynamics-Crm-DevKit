#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Form
{
    internal static class FormSecurityRoles
    {
        internal static CallToolResult Read(IOrganizationService orgService, Guid formId, CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var form = ReadPublishedForm(orgService, formId);
                var config = ReadConfiguration(form, formId);
                var names = ReadRoleNames(orgService, config.RoleIds, cancellationToken);
                var roles = DescribeRoles(config.RoleIds, names);
                var formName = form!.GetAttributeValue<string>("name");
                var entity = form.GetAttributeValue<string>("objecttypecode");
                var isFallback = config.IsFallback;
                return McpToolResults.Success(
                    $"Main Form '{formName ?? formId.ToString("D")}' has {roles.Length} assigned security role(s) and fallback " +
                    $"{(isFallback == null ? "unset" : isFallback.Value ? "enabled" : "disabled")}.",
                    new { action = "get_roles", status = "success", formId, formName, entity, accessMode = config.AccessMode, isFallback, roles });
            }
            catch (InvalidDataException ex)
            {
                return McpToolResults.Error(ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static async Task<CallToolResult> SetAsync(ConnectionBundle connection, Guid formId, HashSet<Guid>? desiredIds,
            bool dryRun, Func<Task<string>> resolveWorkspace, CancellationToken cancellationToken, bool? isFallbackDesired = null)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var form = ReadPublishedForm(orgService, formId, includeCustomizability: true);
                var config = ReadConfiguration(form, formId);
                if (form!.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value == false)
                    return McpToolResults.Error($"Main Form '{formId:D}' is protected from customization.");
                var entity = form.GetAttributeValue<string>("objecttypecode");
                if (string.IsNullOrWhiteSpace(entity))
                    return McpToolResults.Error($"Main Form '{formId:D}' has no table logical name to publish.");
                var formName = form.GetAttributeValue<string>("name") ?? formId.ToString("D");

                var effectiveDesiredIds = desiredIds ?? config.RoleIds;
                var names = ReadRoleNames(orgService, config.RoleIds.Union(effectiveDesiredIds), cancellationToken);
                var missing = effectiveDesiredIds.Where(id => !names.ContainsKey(id)).ToArray();
                if (missing.Length > 0)
                    return McpToolResults.Error($"Security role(s) not found: {string.Join(", ", missing)}.",
                        "Use manage_admin(resource='role', action='list') to find available role GUIDs.");

                var rolesBefore = DescribeRoles(config.RoleIds, names);
                var rolesDesired = DescribeRoles(effectiveDesiredIds, names);
                var rolesAdded = rolesDesired.Where(role => !config.RoleIds.Contains(role.roleId)).ToArray();
                var rolesRemoved = rolesBefore.Where(role => !effectiveDesiredIds.Contains(role.roleId)).ToArray();
                var accessModeBefore = config.AccessMode;
                var accessModeDesired = desiredIds == null
                    ? config.AccessMode
                    : (desiredIds.Count == 0 ? "everyone" : "specific_roles");
                var isFallbackBefore = config.IsFallback;
                var isFallback = isFallbackDesired ?? config.IsFallback;
                var fallbackDesc = isFallbackBefore == isFallback
                    ? ""
                    : $", fallback {(isFallbackBefore == null ? "unset" : isFallbackBefore.Value ? "true" : "false")} → {(isFallback == true ? "true" : "false")}";
                var change = $"role configuration for Main Form '{formName}' ({formId:D}) on '{entity}': " +
                    $"{rolesAdded.Length} added, {rolesRemoved.Length} removed, access mode {accessModeBefore} → {accessModeDesired}{fallbackDesc}.";
                object Details(string status, bool published = false, string? backupPath = null, object? unpublishedForms = null) => new
                {
                    action = "set_roles", status, formId, formName, entity, accessModeBefore, accessModeDesired,
                    isFallbackBefore, isFallback, rolesBefore, rolesDesired, rolesAdded, rolesRemoved, published, backupPath, unpublishedForms
                };

                if (accessModeBefore == accessModeDesired && config.RoleIds.SetEquals(effectiveDesiredIds) && isFallbackBefore == isFallback)
                    return McpToolResults.Success($"No changes to {change}", Details("no_changes"));

                if (isFallbackDesired == false && config.IsFallback == true)
                {
                    var allForms = MainFormRecords.ReadTable(orgService, entity, unpublished: false, 2, cancellationToken);
                    var hasOtherActiveFallback = allForms.Values.Any(peer =>
                        peer.Id != formId &&
                        MainFormRecords.GetState(peer) == MainFormRecords.Active &&
                        ReadConfiguration(peer, peer.Id).IsFallback == true);
                    if (!hasOtherActiveFallback)
                        return McpToolResults.Error($"Cannot disable fallback on the last active fallback Main Form for '{entity}'.",
                            details: Details("blocked_last_fallback"));
                }

                var currentXml = form.GetAttributeValue<string>("formxml");
                var draft = (RetrieveUnpublishedResponse)orgService.Execute(new RetrieveUnpublishedRequest
                {
                    Target = new EntityReference("systemform", formId),
                    ColumnSet = new ColumnSet("formxml", "versionnumber", "componentstate", MainFormRecords.ActivationState)
                });
                if (MainFormRecords.HasUnpublishedFormChange(form, draft.Entity, out var unpublishedReason))
                    return McpToolResults.Error(
                        $"The Main Form '{formName}' ({formId:D}) has unpublished FormXML changes ({unpublishedReason}). Resolve them before setting roles.",
                        details: Details("blocked_unpublished", unpublishedForms: new[] { new MainFormRecords.UnpublishedFormInfo(formId, formName, unpublishedReason) }));
                var version = GetFormRowVersion(draft.Entity);
                if (version == null)
                    return McpToolResults.Error("Dataverse did not return a usable row version for the Main Form.",
                        details: Details("row_version_missing"));

                var updatedXml = ReplaceRoleSelectors(config, desiredIds, isFallbackDesired);
                var (errors, _) = ManageFormTool.ValidateFormXml(updatedXml);
                if (errors.Count > 0)
                    return McpToolResults.Error($"FormXML validation failed: {errors[0]}", details: Details("blocked_validation"));
                if (dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun($"Would update {change}", Details("not_executed"));

                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                    return gate;
                var workspaceFolder = await resolveWorkspace().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                var backupPath = ManageFormTool.WriteBackup(workspaceFolder, connection.EnvFolderName, entity,
                    formId, formName, currentXml, "set_roles", environmentHost: connection.EnvironmentHost);
                var update = new Entity("systemform", formId) { RowVersion = version, ["formxml"] = updatedXml };
                DataverseMutationExecutor.Execute(connection.Context, orgService, new UpdateRequest
                {
                    Target = update,
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                });

                if (!PublishHelper.PublishEntity(connection.Context, orgService, entity))
                {
                    if (PublishHelper.IsPublishSuppressed)
                        return McpToolResults.Success($"Saved {change} Publish skipped (publish=false).",
                            Details("updated", published: false, backupPath: backupPath));
                    return McpToolResults.Partial($"Saved {change} Publishing the table failed.",
                        Details("updated_publish_failed", backupPath: backupPath));
                }

                try
                {
                    var published = ReadConfiguration(ReadPublishedForm(orgService, formId), formId);
                    if (published.AccessMode == accessModeDesired && published.RoleIds.SetEquals(effectiveDesiredIds) &&
                        published.IsFallback == isFallback && published.Order == config.Order)
                        return McpToolResults.Success($"Updated and verified {change}",
                            Details("updated", published: true, backupPath: backupPath));
                    return McpToolResults.Partial($"Published {change} The published configuration did not match the expected roles, fallback, or order.",
                        Details("updated_readback_mismatch", published: true, backupPath: backupPath));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Partial($"Published {change} Could not read back the form: {ex.Message}",
                        Details("updated_readback_failed", published: true, backupPath: backupPath));
                }
            }
            catch (InvalidDataException ex)
            {
                return McpToolResults.Error(ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static Entity? ReadPublishedForm(IOrganizationService orgService, Guid formId, bool includeCustomizability = false)
        {
            var query = new QueryExpression("systemform")
            {
                ColumnSet = new ColumnSet("name", "objecttypecode", "type", "formxml", "versionnumber", "componentstate", MainFormRecords.ActivationState),
                TopCount = 1
            };
            if (includeCustomizability)
                query.ColumnSet.AddColumn("iscustomizable");
            query.Criteria.AddCondition("formid", ConditionOperator.Equal, formId);
            return orgService.RetrieveMultiple(query).Entities.FirstOrDefault();
        }

        internal static string? GetFormRowVersion(Entity? form)
        {
            var version = form?.RowVersion ??
                form?.GetAttributeValue<long?>("versionnumber")?.ToString(CultureInfo.InvariantCulture);
            return long.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var rowVersion) && rowVersion > 0
                ? version : null;
        }

        internal static FormConfiguration ReadConfiguration(Entity? form, Guid formId) =>
            ReadConfiguration(form, formId, MainFormRecords.FormTypeMain);

        internal static FormConfiguration ReadConfiguration(Entity? form, Guid formId, int expectedFormType)
        {
            if (form == null)
                throw new InvalidDataException($"No system form found with ID '{formId:D}'.");
            var actualType = form.GetAttributeValue<OptionSetValue>("type")?.Value ?? -1;
            if (actualType != expectedFormType)
            {
                if (expectedFormType == MainFormRecords.FormTypeMain)
                    throw new InvalidDataException(
                        $"Form '{formId:D}' (type {actualType} - {MainFormRecords.GetFormTypeName(actualType)}) is not a Main Form (type 2). Only Main Forms (type 2) support security roles (get_roles/set_roles).");
                throw new InvalidDataException(
                    $"Form '{formId:D}' (type {actualType} - {MainFormRecords.GetFormTypeName(actualType)}) does not match expected form type {expectedFormType} ({MainFormRecords.GetFormTypeName(expectedFormType)}).");
            }

            var kindLabel = MainFormRecords.GetFormKindLabel(expectedFormType);
            var xml = form.GetAttributeValue<string>("formxml");
            if (string.IsNullOrWhiteSpace(xml))
                throw new InvalidDataException($"Dataverse returned no FormXML for {kindLabel} '{formId:D}'.");

            XElement? root;
            try
            {
                using var input = new StringReader(xml);
                using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
                root = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root;
            }
            catch (XmlException ex)
            {
                throw new InvalidDataException($"The FormXML for {kindLabel} '{formId:D}' is invalid.", ex);
            }
            if (root?.Name.LocalName != "form")
                throw new InvalidDataException($"The FormXML for {kindLabel} '{formId:D}' has an unexpected root element.");

            var ns = root.Name.Namespace;
            var conditions = root.Elements(ns + "DisplayConditions").ToArray();
            if (conditions.Length > 1)
                throw new InvalidDataException($"The FormXML for {kindLabel} '{formId:D}' contains multiple DisplayConditions elements.");

            var displayConditions = conditions.FirstOrDefault();
            var fallback = displayConditions?.Attribute("FallbackForm")?.Value.Trim();
            bool? isFallback = fallback switch { "true" or "1" => true, "false" or "0" => false, _ => null };
            if (fallback != null && isFallback == null)
                throw new InvalidDataException($"The FormXML for {kindLabel} '{formId:D}' specifies an invalid FallbackForm Boolean.");

            var everyone = displayConditions?.Element(ns + "Everyone") != null;
            var roleIds = new HashSet<Guid>();
            foreach (var role in displayConditions?.Elements(ns + "Role") ?? [])
            {
                if (!Guid.TryParse(role.Attribute("Id")?.Value, out var roleId) || roleId == Guid.Empty)
                    throw new InvalidDataException($"The FormXML for {kindLabel} '{formId:D}' contains an invalid security role GUID.");
                roleIds.Add(roleId);
            }
            if (everyone && roleIds.Count > 0)
                throw new InvalidDataException($"The FormXML for {kindLabel} '{formId:D}' specifies both Everyone and security roles.");

            var accessMode = everyone ? "everyone" : roleIds.Count > 0 ? "specific_roles" : "unspecified";
            return new(root, roleIds, accessMode, isFallback, displayConditions?.Attribute("Order")?.Value);
        }

        private static string ReplaceRoleSelectors(FormConfiguration config, HashSet<Guid>? desiredIds, bool? isFallbackDesired)
        {
            var ns = config.Root.Name.Namespace;
            var displayConditions = config.GetOrCreateDisplayConditions();
            if (desiredIds != null)
            {
                displayConditions.Elements(ns + "Role").Remove();
                displayConditions.Elements(ns + "Everyone").Remove();
                if (desiredIds.Count == 0)
                    displayConditions.Add(new XElement(ns + "Everyone"));
                else
                    displayConditions.Add(desiredIds.Order().Select(id => new XElement(ns + "Role", new XAttribute("Id", id.ToString("B")))));
            }
            if (isFallbackDesired.HasValue)
                displayConditions.SetAttributeValue("FallbackForm", isFallbackDesired.Value ? "true" : "false");
            return config.Root.ToString(SaveOptions.DisableFormatting);
        }

        private static Dictionary<Guid, string?> ReadRoleNames(IOrganizationService orgService, IEnumerable<Guid> roleIds,
            CancellationToken cancellationToken)
        {
            var names = new Dictionary<Guid, string?>();
            foreach (var batch in roleIds.Chunk(500))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var query = new QueryExpression("role") { ColumnSet = new ColumnSet("name") };
                query.Criteria.AddCondition("roleid", ConditionOperator.In, batch.Cast<object>().ToArray());
                foreach (var role in orgService.RetrieveMultiple(query).Entities)
                    names[role.Id] = role.GetAttributeValue<string>("name");
            }
            return names;
        }

        private static RoleEntry[] DescribeRoles(IEnumerable<Guid> ids, Dictionary<Guid, string?> names) =>
            ids.Order().Select(id => new RoleEntry(id, names.GetValueOrDefault(id))).ToArray();

        private sealed record RoleEntry(Guid roleId, string? name);

        internal sealed record FormConfiguration(XElement Root, HashSet<Guid> RoleIds, string AccessMode, bool? IsFallback, string? Order)
        {
            internal XElement GetOrCreateDisplayConditions()
            {
                var conditions = Root.Element(Root.Name.Namespace + "DisplayConditions");
                if (conditions != null)
                    return conditions;

                conditions = new XElement(Root.Name.Namespace + "DisplayConditions");
                Root.Add(conditions);
                return conditions;
            }
        }
    }
}
