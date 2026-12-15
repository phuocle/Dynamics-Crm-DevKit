#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class OrgDbSettings
    {
        private const string RawTargetName = "orgdb_raw";
        internal const string OrgDbColumn = "orgdborgsettings";
        private static readonly JsonSerializerOptions BackupJsonOptions = new() { WriteIndented = true };

        internal sealed record OrgDbSetting(
            string Name,
            string XmlKey,
            string Label,
            bool DefaultValue,
            string? BehaviorHint = null,
            bool IsInteger = false,
            int DefaultInt = 0,
            int? Min = null,
            int? Max = null);

        internal static readonly OrgDbSetting[] CuratedSettings =
        [
            new("disable_empty_address_record_creation", "CreateOnlyNonEmptyAddressRecordsForEligibleEntities",
                "Disable empty address record creation (Account, Contact, Lead)", false,
                "Prevents Dataverse from creating empty customeraddress rows when Account, Contact, or Lead create payloads have no address data."),
            new("enable_deletion_of_address_records", "EnableDeleteAddressRecords",
                "Enable deletion of CustomerAddress records", false,
                "Allows deleting embedded customeraddress records created for Account or Contact via UI, SDK, or Bulk Delete."),
            new("block_deletion_of_oob_attribute_maps", "BlockDeleteManagedAttributeMap",
                "Block deletion of out-of-the-box attribute maps", true,
                "Recommended to keep enabled. Disabling allows deleting Microsoft first-party attribute mappings, which may be reintroduced by solution updates."),
            new("enable_tds_endpoint", "EnableTDSEndpoint",
                "Enable Tabular Data Stream (TDS) endpoint", true,
                "Controls read-only SQL/TDS connectivity for Power BI and SQL clients."),
            new("enable_attachment_security", "EnableAttachmentSecurity",
                "Enable security on Attachment entity", false,
                "Enforces security checks on the Attachment entity."),
            new("always_move_record_to_owner_business_unit", "AlwaysMoveRecordToOwnerBusinessUnit",
                "Always move record to owner's Business Unit", true,
                "Set to false to keep a record's owning Business Unit when record ownership changes across Business Units."),
            new("enable_ownership_across_business_units", "EnableOwnershipAcrossBusinessUnits",
                "Enable modernized Business Unit record ownership across Business Units", false,
                "After changing this setting, publish customizations so cross-Business-Unit record ownership takes effect."),
            new("search_and_copilot_index_mode", "SearchAndCopilotIndexMode",
                "Dataverse Search and Copilot indexing mode", false,
                "Integer mode stored in OrgDBOrgSettings (e.g. 0 = default/off, 1 = Dataverse Search & Copilot indexing enabled, 2 = extended). Verify environment behavior after changing.",
                IsInteger: true, DefaultInt: 0, Min: 0, Max: 2)
        ];

        internal static bool IsRawTarget(string? target) =>
            string.Equals(target?.Trim(), RawTargetName, StringComparison.OrdinalIgnoreCase);

        internal static OrgDbSetting? FindCurated(string? target)
        {
            var trimmed = target?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed)) return null;
            return CuratedSettings.FirstOrDefault(item => string.Equals(item.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        }

        internal static Dictionary<string, string> ParseEntries(string? xml)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(xml))
                return result;

            var doc = XDocument.Parse(xml, LoadOptions.None);
            if (doc.Root == null || !string.Equals(doc.Root.Name.LocalName, "OrgSettings", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("organization.orgdborgsettings root element must be <OrgSettings>.");

            foreach (var element in doc.Root.Elements())
                result[element.Name.LocalName] = element.Value;
            return result;
        }

        internal static string UpsertBoolean(string? xml, string xmlKey, bool value) =>
            UpsertRaw(xml, xmlKey, value ? "true" : "false");

        internal static string UpsertRaw(string? xml, string xmlKey, string wireValue)
        {
            XDocument doc;
            if (string.IsNullOrWhiteSpace(xml))
            {
                doc = new XDocument(new XElement("OrgSettings"));
            }
            else
            {
                doc = XDocument.Parse(xml, LoadOptions.None);
                if (doc.Root == null || !string.Equals(doc.Root.Name.LocalName, "OrgSettings", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("organization.orgdborgsettings root element must be <OrgSettings>.");
            }

            var existing = doc.Root!.Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, xmlKey, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
                existing.Value = wireValue;
            else
                doc.Root.Add(new XElement(xmlKey, wireValue));

            return doc.ToString(SaveOptions.DisableFormatting);
        }

        internal static int? TryReadInteger(IReadOnlyDictionary<string, string> entries, string xmlKey)
        {
            if (!entries.TryGetValue(xmlKey, out var raw) || string.IsNullOrWhiteSpace(raw))
                return null;
            return int.TryParse(raw.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : null;
        }

        internal static bool? TryReadBoolean(IReadOnlyDictionary<string, string> entries, string xmlKey)
        {
            if (!entries.TryGetValue(xmlKey, out var raw) || string.IsNullOrWhiteSpace(raw))
                return null;
            var trimmed = raw.Trim();
            if (bool.TryParse(trimmed, out var parsed))
                return parsed;
            if (trimmed == "1") return true;
            if (trimmed == "0") return false;
            return null;
        }

        internal static object FormatCatalogEntry(OrgDbSetting item, IReadOnlyDictionary<string, string> entries)
        {
            if (item.IsInteger)
            {
                var explicitInt = TryReadInteger(entries, item.XmlKey);
                return new
                {
                    name = item.Name,
                    label = item.Label,
                    type = "integer",
                    source = "orgdborgsettings",
                    xmlKey = item.XmlKey,
                    value = explicitInt ?? item.DefaultInt,
                    explicitlySet = explicitInt.HasValue,
                    defaultValue = item.DefaultInt,
                    min = item.Min,
                    max = item.Max
                };
            }

            var explicitValue = TryReadBoolean(entries, item.XmlKey);
            return new
            {
                name = item.Name,
                label = item.Label,
                type = "boolean",
                source = "orgdborgsettings",
                xmlKey = item.XmlKey,
                value = explicitValue ?? item.DefaultValue,
                explicitlySet = explicitValue.HasValue,
                defaultValue = item.DefaultValue
            };
        }

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string action,
            string? target,
            JsonElement? value,
            bool dryRun,
            Func<Task<string>>? getWorkspace,
            CancellationToken cancellationToken)
        {
            if (IsRawTarget(target))
            {
                if (action == "set")
                    return McpToolResults.Error(
                        "'orgdb_raw' is read-only. Direct arbitrary XML writes to orgdborgsettings are blocked to prevent invalid tags.",
                        "Use a curated OrgDB setting key from manage_admin(resource='env_setting', action='list').");

                return ReadRaw(connection, cancellationToken);
            }

            var setting = FindCurated(target);
            if (setting == null)
                return McpToolResults.Error($"Unsupported OrgDB setting '{target?.Trim()}'.");

            object desired = false;
            string wireValue = "false";
            if (action == "set")
            {
                if (setting.IsInteger)
                {
                    if (value is not { ValueKind: JsonValueKind.Number } num || !num.TryGetInt32(out var parsedInt))
                        return McpToolResults.Error($"payload.value for '{setting.Name}' must be a JSON integer" +
                            (setting.Min.HasValue && setting.Max.HasValue ? $" ({setting.Min}..{setting.Max})." : "."));
                    if ((setting.Min.HasValue && parsedInt < setting.Min.Value) || (setting.Max.HasValue && parsedInt > setting.Max.Value))
                        return McpToolResults.Error($"payload.value for '{setting.Name}' must be between {setting.Min} and {setting.Max}.");
                    desired = parsedInt;
                    wireValue = parsedInt.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                else
                {
                    if (value is not { ValueKind: JsonValueKind.True or JsonValueKind.False } flag)
                        return McpToolResults.Error($"payload.value for '{setting.Name}' must be a JSON Boolean (true or false).");
                    var flagVal = flag.GetBoolean();
                    desired = flagVal;
                    wireValue = flagVal ? "true" : "false";
                }
            }

            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var organizationId = ((WhoAmIResponse)orgService.Execute(new WhoAmIRequest())).OrganizationId;
                if (organizationId == Guid.Empty)
                    return McpToolResults.Error("Dataverse did not return an organization ID for this connection.");

                var org = orgService.Retrieve("organization", organizationId, new ColumnSet(OrgDbColumn));
                var rawXml = org.GetAttributeValue<string>(OrgDbColumn);
                var entries = ParseEntries(rawXml);

                if (action != "set")
                {
                    return McpToolResults.Success($"Read OrgDB environment setting '{setting.Name}'.", new
                    {
                        action,
                        status = "success",
                        organizationId,
                        env = connection.EnvFolderName,
                        settings = new[] { FormatCatalogEntry(setting, entries) }
                    }, setting.BehaviorHint);
                }

                object? explicitBefore = setting.IsInteger
                    ? (object?)TryReadInteger(entries, setting.XmlKey)
                    : (object?)TryReadBoolean(entries, setting.XmlKey);
                object effectiveBefore = explicitBefore ?? (setting.IsInteger ? (object)setting.DefaultInt : setting.DefaultValue);

                object Details(string status, object? current = null, string? backupPath = null) => new
                {
                    action,
                    status,
                    organizationId,
                    env = connection.EnvFolderName,
                    name = setting.Name,
                    source = "orgdborgsettings",
                    xmlKey = setting.XmlKey,
                    previousValue = effectiveBefore,
                    wasExplicitlySet = explicitBefore != null,
                    requestedValue = desired,
                    currentValue = current,
                    backupPath
                };

                if (explicitBefore != null && Equals(explicitBefore, desired))
                    return McpToolResults.Success(
                        $"Environment setting '{setting.Name}' already has the requested value.",
                        Details("no_changes", effectiveBefore), setting.BehaviorHint);

                var updatedXml = UpsertRaw(rawXml, setting.XmlKey, wireValue);

                if (dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun(
                        $"Would change OrgDB setting '{setting.Name}' ({setting.XmlKey}) from {JsonSerializer.Serialize(effectiveBefore)} to {JsonSerializer.Serialize(desired)} on '{connection.EnvFolderName}'.",
                        Details("not_executed", effectiveBefore));

                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                    return gate;

                cancellationToken.ThrowIfCancellationRequested();
                var workspace = getWorkspace != null
                    ? await getWorkspace().ConfigureAwait(false)
                    : WorkspaceFolderHelper.ResolveFallbackDirectory(WorkspaceFolderHelper.GetCurrentDirectory());
                var backupPath = WriteBackup(workspace, connection.EnvFolderName,
                    McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost),
                    organizationId, setting, effectiveBefore, desired, rawXml, updatedXml);

                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Update(connection.Context, orgService,
                    new Entity("organization", organizationId) { [OrgDbColumn] = updatedXml });

                try
                {
                    var readbackOrg = orgService.Retrieve("organization", organizationId, new ColumnSet(OrgDbColumn));
                    var readbackEntries = ParseEntries(readbackOrg.GetAttributeValue<string>(OrgDbColumn));
                    object? current = setting.IsInteger
                        ? (object?)TryReadInteger(readbackEntries, setting.XmlKey)
                        : (object?)TryReadBoolean(readbackEntries, setting.XmlKey);
                    if (!Equals(current, desired))
                        return McpToolResults.Partial(
                            $"Dataverse accepted the update for '{setting.Name}', but the requested XML value could not be verified.",
                            Details("updated_readback_mismatch", current, backupPath));

                    return McpToolResults.Success(
                        $"Updated and verified OrgDB environment setting '{setting.Name}'.",
                        Details("updated", current, backupPath), setting.BehaviorHint);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Partial(
                        $"Dataverse accepted the update for '{setting.Name}', but reading it back failed: {ex.Message}",
                        Details("updated_readback_failed", backupPath: backupPath));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult ReadRaw(ConnectionBundle connection, CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var organizationId = ((WhoAmIResponse)connection.OrgService.Execute(new WhoAmIRequest())).OrganizationId;
                if (organizationId == Guid.Empty)
                    return McpToolResults.Error("Dataverse did not return an organization ID for this connection.");

                var org = connection.OrgService.Retrieve("organization", organizationId, new ColumnSet(OrgDbColumn));
                var rawXml = org.GetAttributeValue<string>(OrgDbColumn);
                var entries = ParseEntries(rawXml);

                return McpToolResults.Success($"Read {entries.Count} existing OrgDBOrgSettings key(s) (read-only).", new
                {
                    action = "detail",
                    status = "success",
                    organizationId,
                    env = connection.EnvFolderName,
                    name = RawTargetName,
                    source = "orgdborgsettings",
                    readOnly = true,
                    count = entries.Count,
                    entries
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static CallToolResult Undo(
            ConnectionBundle connection,
            LoadedBackupEnvelope loaded,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            var data = loaded.Envelope.Data;
            var settingName = McpUndoPipeline.GetString(data, "settingName") ?? "orgdb_setting";
            var xmlKey = McpUndoPipeline.GetString(data, "xmlKey");
            var previousXml = McpUndoPipeline.GetString(data, "previousXml");
            object? previousValue = McpUndoPipeline.GetBool(data, "previousValue") is { } prevBool
                ? prevBool
                : McpUndoPipeline.GetInt(data, "previousValue");

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would UNDO OrgDB setting '{settingName}' ({xmlKey}) back to {JsonSerializer.Serialize(previousValue)} from '{loaded.ResolvedPath}'.",
                    new { action = "undo", status = "not_executed", source = "orgdborgsettings", name = settingName, xmlKey, restoredValue = previousValue, backupPath = loaded.ResolvedPath });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            cancellationToken.ThrowIfCancellationRequested();
            var orgQuery = new QueryExpression("organization") { ColumnSet = new ColumnSet(OrgDbColumn), TopCount = 1 };
            var organization = orgService.RetrieveMultiple(orgQuery).Entities.FirstOrDefault();
            if (organization == null)
                return McpToolResults.Error("Could not read the Dataverse organization record.");

            var restoredXml = previousXml ?? (previousValue != null && !string.IsNullOrWhiteSpace(xmlKey)
                ? UpsertRaw(organization.GetAttributeValue<string>(OrgDbColumn), xmlKey, previousValue is bool b ? (b ? "true" : "false") : previousValue.ToString()!)
                : null);

            DataverseMutationExecutor.Update(connection.Context, orgService,
                new Entity("organization", organization.Id) { [OrgDbColumn] = restoredXml });

            return McpToolResults.Success(
                $"Undid OrgDB setting '{settingName}' ({xmlKey}) from '{loaded.ResolvedPath}'.",
                new { action = "undo", status = "undone", organizationId = organization.Id, source = "orgdborgsettings", name = settingName, xmlKey, restoredValue = previousValue, backupPath = loaded.ResolvedPath });
        }

        private static string WriteBackup(
            string workspace,
            string envFolder,
            string? environmentHost,
            Guid organizationId,
            OrgDbSetting setting,
            object previousValue,
            object requestedValue,
            string? previousXml,
            string requestedXml)
        {
            return McpUndoPipeline.SaveEnvelopeBackup(
                workspaceFolder: workspace,
                envFolder: envFolder,
                environmentHost: environmentHost,
                tool: "manage_admin",
                resource: "env_setting",
                action: "set",
                objectId: organizationId,
                objectName: setting.Name,
                undoSupported: true,
                suffixWithExt: $"{setting.Name}.json",
                data: new
                {
                    source = "orgdborgsettings",
                    organizationId,
                    env = envFolder,
                    settingName = setting.Name,
                    xmlKey = setting.XmlKey,
                    previousValue,
                    requestedValue,
                    previousXml,
                    requestedXml
                });
        }
    }
}
