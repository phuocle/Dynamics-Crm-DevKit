#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui
{
    internal static class MobileOfflineProfileOperations
    {
        internal static CallToolResult Run(
            ConnectionBundle conn,
            string action,
            string? entityName,
            string? id,
            string? name,
            McpPayload payload,
            CancellationToken cancellationToken,
            Func<ModelContextProtocol.Protocol.ElicitRequestParams, CancellationToken, Task<ModelContextProtocol.Protocol.ElicitResult>>? askUser = null) =>
            RunAsync(conn, action, entityName, id, name, payload, cancellationToken, askUser, resolveWorkspace: null).GetAwaiter().GetResult();

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? entityName,
            string? id,
            string? name,
            McpPayload payload,
            CancellationToken cancellationToken,
            Func<ModelContextProtocol.Protocol.ElicitRequestParams, CancellationToken, Task<ModelContextProtocol.Protocol.ElicitResult>>? askUser = null,
            Func<Task<string>>? resolveWorkspace = null)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var effectiveAction = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();
                if (effectiveAction is not ("list" or "detail" or "add_entity" or "remove_entity" or "publish" or "delete"))
                    return McpToolResults.Error(
                        $"Invalid action '{action}' for manage_ui(resource='offline_profile').",
                        "Valid actions: 'list' (default), 'detail', 'add_entity', 'remove_entity', 'publish', 'delete'.");

                return effectiveAction switch
                {
                    "list" => HandleList(conn.OrgService, name, payload),
                    "detail" => HandleDetail(conn.OrgService, id, name),
                    "add_entity" => HandleAddEntity(conn, id, name, entityName, payload),
                    "remove_entity" => await HandleRemoveEntityAsync(conn, id, name, entityName, payload, askUser, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "publish" => HandlePublish(conn, id, name, payload),
                    "delete" => await HandleDeleteAsync(conn, id, name, askUser, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error($"Unsupported offline_profile action '{effectiveAction}'.")
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult HandleList(IOrganizationService orgService, string? nameFilter, McpPayload payload)
        {
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 50), 1, 500);
            var query = new QueryExpression("mobileofflineprofile")
            {
                ColumnSet = new ColumnSet("mobileofflineprofileid", "name", "description", "ismanaged", "isvalidated", "publishedon")
            };
            if (!string.IsNullOrWhiteSpace(nameFilter))
                query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{nameFilter.Trim()}%");
            query.AddOrder("name", OrderType.Ascending);

            var all = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            var profiles = all.Take(maxRecords).Select(FormatProfile).ToArray();

            return McpToolResults.Success(
                $"Found {all.Count} mobile offline profile(s)" + (all.Count > profiles.Length ? $" (showing {profiles.Length})." : "."),
                new { action = "list", totalCount = all.Count, truncated = all.Count > profiles.Length, profiles });
        }

        private static CallToolResult HandleDetail(IOrganizationService orgService, string? id, string? name)
        {
            var (profile, error) = ResolveProfile(orgService, id, name);
            if (error != null || profile == null)
                return error!;

            var items = RetrieveProfileItems(orgService, profile.Id);
            var formattedItems = items.Select(i => new
            {
                itemId = i.Id,
                name = i.GetAttributeValue<string>("name"),
                entityTypeCode = i.GetAttributeValue<int?>("selectedentitytypecode"),
                criteria = MapCriteria(i.GetAttributeValue<OptionSetValue>("recorddistributioncriteria")?.Value),
                isVisibleInGrid = i.GetAttributeValue<bool?>("isvisibleingrid") ?? true,
                filterXml = i.GetAttributeValue<string>("profileitementityfilter")
            }).ToArray();

            var profileName = profile.GetAttributeValue<string>("name") ?? profile.Id.ToString("D");
            return McpToolResults.Success(
                $"Mobile Offline Profile '{profileName}' ({profile.Id:D}) — {formattedItems.Length} table item(s).",
                new { action = "detail", profile = FormatProfile(profile), items = formattedItems });
        }

        private static CallToolResult HandleAddEntity(ConnectionBundle conn, string? id, string? name, string? entityName, McpPayload payload)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name is required for offline_profile add_entity.");

            var (profile, error) = ResolveProfile(conn.OrgService, id, name);
            if (error != null || profile == null)
                return error!;

            var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName.Trim(), "manage_ui(offline_profile)");
            if (!resolved.IsSuccess)
                return McpToolResults.Error(resolved.Error ?? $"Table '{entityName}' not found.");

            var metaResp = (RetrieveEntityResponse)conn.OrgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = resolved.Value.LogicalName,
                EntityFilters = EntityFilters.Entity,
                RetrieveAsIfPublished = true
            });
            var meta = metaResp.EntityMetadata;
            if (!meta.ObjectTypeCode.HasValue)
                return McpToolResults.Error($"Table '{meta.LogicalName}' does not have an ObjectTypeCode.");

            var existingItems = RetrieveProfileItems(conn.OrgService, profile.Id);
            var existing = existingItems.FirstOrDefault(i => i.GetAttributeValue<int?>("selectedentitytypecode") == meta.ObjectTypeCode.Value);
            if (existing != null)
            {
                return McpToolResults.Success(
                    $"Table '{meta.LogicalName}' is already included in profile '{profile.GetAttributeValue<string>("name")}' (no changes).",
                    new { action = "add_entity", status = "no_changes", profileId = profile.Id, itemId = existing.Id, entity = meta.LogicalName });
            }

            var criteriaRaw = payload.GetNullableString("criteria") ?? "all_records";
            if (!TryParseCriteria(criteriaRaw, out var criteriaCode))
                return McpToolResults.Error(
                    $"Invalid payload.criteria '{criteriaRaw}'.",
                    "Valid values: 'related_only' (0), 'all_records' (1, default), 'other' (2), 'custom_filter' (3).");

            var filterXml = payload.GetNullableString("filter_xml");
            if (criteriaCode == 3 && string.IsNullOrWhiteSpace(filterXml))
                return McpToolResults.Error("payload.filter_xml (FetchXML) is required when criteria='custom_filter'.");

            var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would add table '{meta.LogicalName}' (typeCode={meta.ObjectTypeCode.Value}, criteria={MapCriteria(criteriaCode)}) to offline profile '{profile.GetAttributeValue<string>("name")}'.",
                    new { action = "add_entity", status = "not_executed", profileId = profile.Id, entity = meta.LogicalName, entityTypeCode = meta.ObjectTypeCode.Value, criteria = MapCriteria(criteriaCode) });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var item = new Entity("mobileofflineprofileitem")
            {
                ["name"] = meta.DisplayName?.UserLocalizedLabel?.Label ?? meta.LogicalName,
                ["regardingobjectid"] = new EntityReference("mobileofflineprofile", profile.Id),
                ["selectedentitytypecode"] = meta.ObjectTypeCode.Value,
                ["recorddistributioncriteria"] = new OptionSetValue(criteriaCode),
                ["isvisibleingrid"] = true
            };
            if (!string.IsNullOrWhiteSpace(filterXml))
                item["profileitementityfilter"] = filterXml;

            var itemId = DataverseMutationExecutor.Create(conn.Context, conn.OrgService, item);
            return McpToolResults.Success(
                $"Added table '{meta.LogicalName}' to Mobile Offline Profile '{profile.GetAttributeValue<string>("name")}' (itemId={itemId:D}).",
                new { action = "add_entity", status = "added", profileId = profile.Id, itemId, entity = meta.LogicalName, entityTypeCode = meta.ObjectTypeCode.Value, criteria = MapCriteria(criteriaCode) });
        }

        private static async Task<CallToolResult> HandleRemoveEntityAsync(
            ConnectionBundle conn, string? id, string? name, string? entityName, McpPayload payload,
            Func<ModelContextProtocol.Protocol.ElicitRequestParams, CancellationToken, Task<ModelContextProtocol.Protocol.ElicitResult>>? askUser,
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name is required for offline_profile remove_entity.");

            var (profile, error) = ResolveProfile(conn.OrgService, id, name);
            if (error != null || profile == null)
                return error!;

            var profileName = profile.GetAttributeValue<string>("name") ?? profile.Id.ToString("D");
            if (profile.GetAttributeValue<bool?>("ismanaged") == true)
                return McpToolResults.Error($"Managed Mobile Offline Profile '{profileName}' ({profile.Id:D}) cannot be modified.");

            var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName.Trim(), "manage_ui(offline_profile)");
            if (!resolved.IsSuccess)
                return McpToolResults.Error(resolved.Error ?? $"Table '{entityName}' not found.");

            var metaResp = (RetrieveEntityResponse)conn.OrgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = resolved.Value.LogicalName,
                EntityFilters = EntityFilters.Entity,
                RetrieveAsIfPublished = true
            });
            var meta = metaResp.EntityMetadata;

            var existingItems = RetrieveProfileItems(conn.OrgService, profile.Id);
            var existing = existingItems.FirstOrDefault(i => i.GetAttributeValue<int?>("selectedentitytypecode") == meta.ObjectTypeCode);
            if (existing == null)
            {
                return McpToolResults.Success(
                    $"Table '{meta.LogicalName}' is not in profile '{profileName}' (no changes).",
                    new { action = "remove_entity", status = "no_changes", profileId = profile.Id, entity = meta.LogicalName });
            }

            if (existing.GetAttributeValue<bool?>("ismanaged") == true)
                return McpToolResults.Error($"Managed Mobile Offline Profile Item for table '{meta.LogicalName}' ({existing.Id:D}) cannot be removed.");

            var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would back up and remove table '{meta.LogicalName}' (itemId={existing.Id:D}) from offline profile '{profileName}'.",
                    new { action = "remove_entity", status = "not_executed", profileId = profile.Id, itemId = existing.Id, entity = meta.LogicalName });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var envName = string.IsNullOrWhiteSpace(conn.EnvFolderName) ? "default" : conn.EnvFolderName;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser, conn.Context.BypassElicitation,
                $"Remove table '{meta.LogicalName}' from Mobile Offline Profile '{profileName}' in '{envName}'?\n" +
                "A JSON backup of the profile item filter will be saved before removal.",
                "confirmRemoveOfflineProfileEntity",
                $"Confirm removing '{meta.LogicalName}' from offline profile '{profileName}'",
                $"Removing '{meta.LogicalName}' from Mobile Offline Profile '{profileName}'",
                cancelledResult: new { action = "remove_entity", status = "not_confirmed", profileId = profile.Id, itemId = existing.Id, entity = meta.LogicalName },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;

            cancellationToken.ThrowIfCancellationRequested();
            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 20, $"Backing up offline profile item '{meta.LogicalName}'...", cancellationToken).ConfigureAwait(false);
            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var backupPath = McpDeletePipeline.SaveJsonBackup(
                workspace,
                conn.EnvFolderName,
                "offline_profile",
                existing.Id,
                "remove-entity.offline-item.json",
                new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    profileId = profile.Id,
                    profileName,
                    itemId = existing.Id,
                    itemName = existing.GetAttributeValue<string>("name"),
                    entity = meta.LogicalName,
                    entityTypeCode = existing.GetAttributeValue<int?>("selectedentitytypecode"),
                    criteria = MapCriteria(existing.GetAttributeValue<OptionSetValue>("recorddistributioncriteria")?.Value),
                    isVisibleInGrid = existing.GetAttributeValue<bool?>("isvisibleingrid") ?? true,
                    filterXml = existing.GetAttributeValue<string>("profileitementityfilter")
                });

            await McpDeletePipeline.ReportStageAsync(reporter, 55, $"Removing '{meta.LogicalName}' from offline profile '{profileName}'...", cancellationToken).ConfigureAwait(false);
            DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, "mobileofflineprofileitem", existing.Id);
            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Removed '{meta.LogicalName}' from offline profile '{profileName}'.", cancellationToken).ConfigureAwait(false);
            return McpToolResults.Success(
                $"Removed table '{meta.LogicalName}' from Mobile Offline Profile '{profileName}'. Backup saved to '{backupPath}'.",
                new { action = "remove_entity", status = "removed", profileId = profile.Id, itemId = existing.Id, entity = meta.LogicalName, backupPath });
        }

        private static CallToolResult HandlePublish(ConnectionBundle conn, string? id, string? name, McpPayload payload)
        {
            var (profile, error) = ResolveProfile(conn.OrgService, id, name);
            if (error != null || profile == null)
                return error!;

            var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            var profileName = profile.GetAttributeValue<string>("name") ?? profile.Id.ToString("D");

            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would publish Mobile Offline Profile '{profileName}' ({profile.Id:D}).",
                    new { action = "publish", status = "not_executed", profileId = profile.Id, name = profileName });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var reporter = McpProgressContext.Current;
            reporter.Report(1, 2, $"Publishing Mobile Offline Profile '{profileName}'...", force: true);
            using (reporter.StartHeartbeat($"Publishing Mobile Offline Profile '{profileName}'", 1, 2))
            {
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new PublishXmlRequest
                {
                    ParameterXml = $"<importexportxml><mobileofflineprofiles><mobileofflineprofile>{profile.Id:B}</mobileofflineprofile></mobileofflineprofiles></importexportxml>"
                });
            }
            reporter.Report(2, 2, $"Published Mobile Offline Profile '{profileName}'.", force: true);

            return McpToolResults.Success(
                $"Published Mobile Offline Profile '{profileName}' ({profile.Id:D}).",
                new { action = "publish", status = "published", profileId = profile.Id, name = profileName, published = true });
        }

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle conn,
            string? id,
            string? name,
            Func<ModelContextProtocol.Protocol.ElicitRequestParams, CancellationToken, Task<ModelContextProtocol.Protocol.ElicitResult>>? askUser,
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var progress = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(progress, 10, "Resolving Mobile Offline Profile...", cancellationToken).ConfigureAwait(false);

            var (profile, error) = ResolveProfile(conn.OrgService, id, name);
            if (error != null || profile == null)
                return error!;

            var profileName = profile.GetAttributeValue<string>("name") ?? profile.Id.ToString("D");
            var isManaged = profile.GetAttributeValue<bool?>("ismanaged");
            if (isManaged != false)
                return McpToolResults.Error(
                    $"Mobile Offline Profile '{profileName}' ({profile.Id:D}) is managed (or ismanaged could not be verified as unmanaged) and cannot be deleted.");

            await McpDeletePipeline.ReportStageAsync(progress, 30, $"Checking deletion dependencies for Mobile Offline Profile '{profileName}'...", cancellationToken).ConfigureAwait(false);

            var depCheck = McpDeletePipeline.CheckDependenciesForDelete(conn.OrgService, 161, profile.Id);
            if (depCheck.HasBlockers)
                return McpDeletePipeline.BuildDependencyBlockedError($"Mobile Offline Profile '{profileName}' ({profile.Id:D})", depCheck);

            var items = RetrieveProfileItems(conn.OrgService, profile.Id);
            var formattedItems = items.Select(i => new
            {
                itemId = i.Id,
                name = i.GetAttributeValue<string>("name"),
                entityTypeCode = i.GetAttributeValue<int?>("selectedentitytypecode"),
                criteria = MapCriteria(i.GetAttributeValue<OptionSetValue>("recorddistributioncriteria")?.Value),
                isVisibleInGrid = i.GetAttributeValue<bool?>("isvisibleingrid") ?? true,
                filterXml = i.GetAttributeValue<string>("profileitementityfilter")
            }).ToArray();

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would DELETE Mobile Offline Profile '{profileName}' ({profile.Id:D}) with {formattedItems.Length} table item(s). Dependencies: 0 blocker(s).",
                    new
                    {
                        action = "delete",
                        status = "not_executed",
                        profileId = profile.Id,
                        name = profileName,
                        itemCount = formattedItems.Length
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            await McpDeletePipeline.ReportStageAsync(progress, 50, $"Requesting confirmation to delete Mobile Offline Profile '{profileName}'...", cancellationToken).ConfigureAwait(false);

            var envName = string.IsNullOrWhiteSpace(conn.EnvFolderName) ? "default" : conn.EnvFolderName;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                conn.Context.BypassElicitation,
                $"Permanently delete Mobile Offline Profile '{profileName}' ({profile.Id:D}) in '{envName}'?\n" +
                $"Table items included: {formattedItems.Length}. Deletion dependencies verified: 0 blocker(s).\n" +
                $"A full JSON backup (profile metadata and all item filters) will be saved before deletion. This action is irreversible.",
                "confirmDeleteOfflineProfile",
                $"Confirm permanent deletion of Mobile Offline Profile '{profileName}'",
                $"Deleting Mobile Offline Profile '{profileName}'",
                cancelledResult: new
                {
                    action = "delete",
                    status = "not_confirmed",
                    profileId = profile.Id,
                    name = profileName,
                    itemCount = formattedItems.Length
                },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;
            cancellationToken.ThrowIfCancellationRequested();

            await McpDeletePipeline.ReportStageAsync(progress, 65, $"Saving backup of Mobile Offline Profile '{profileName}'...", cancellationToken).ConfigureAwait(false);

            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var backupPath = McpDeletePipeline.SaveJsonBackup(
                workspace,
                conn.EnvFolderName,
                "offline_profile",
                profile.Id,
                "delete.offline-profile.json",
                new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    profile = FormatProfile(profile),
                    items = formattedItems
                });

            await McpDeletePipeline.ReportStageAsync(progress, 80, $"Deleting Mobile Offline Profile '{profileName}' from Dataverse...", cancellationToken).ConfigureAwait(false);

            using (progress.StartHeartbeat($"Deleting Mobile Offline Profile '{profileName}'", 85, 100))
            {
                DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, "mobileofflineprofile", profile.Id);
            }

            await McpDeletePipeline.ReportStageAsync(progress, 100, $"Deleted Mobile Offline Profile '{profileName}'.", cancellationToken).ConfigureAwait(false);

            return McpToolResults.Success(
                $"Deleted Mobile Offline Profile '{profileName}' ({profile.Id:D}). Backup: {backupPath}",
                new
                {
                    action = "delete",
                    status = "deleted",
                    profileId = profile.Id,
                    name = profileName,
                    itemCount = formattedItems.Length,
                    backupPath
                });
        }

        private static (Entity? Profile, CallToolResult? Error) ResolveProfile(IOrganizationService orgService, string? id, string? name)
        {
            if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(name))
                return (null, McpToolResults.Error("id (GUID) or name is required to select a Mobile Offline Profile."));

            var cols = new ColumnSet("mobileofflineprofileid", "name", "description", "ismanaged", "isvalidated", "publishedon");
            var query = new QueryExpression("mobileofflineprofile") { ColumnSet = cols, TopCount = 2 };

            if (!string.IsNullOrWhiteSpace(id))
            {
                if (!Guid.TryParse(id.Trim(), out var guid) || guid == Guid.Empty)
                    return (null, McpToolResults.Error($"'{id}' is not a valid Mobile Offline Profile GUID."));
                query.Criteria.AddCondition("mobileofflineprofileid", ConditionOperator.Equal, guid);
            }
            else
            {
                query.Criteria.AddCondition("name", ConditionOperator.Equal, name!.Trim());
            }

            var matches = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            if (matches.Count == 0)
                return (null, McpToolResults.Error($"Mobile Offline Profile '{id ?? name}' not found."));
            if (matches.Count > 1)
                return (null, McpToolResults.Error($"Multiple Mobile Offline Profiles match '{name}'. Pass the exact GUID in id."));

            return (matches[0], null);
        }

        private static List<Entity> RetrieveProfileItems(IOrganizationService orgService, Guid profileId)
        {
            var query = new QueryExpression("mobileofflineprofileitem")
            {
                ColumnSet = new ColumnSet("mobileofflineprofileitemid", "name", "selectedentitytypecode", "recorddistributioncriteria", "isvisibleingrid", "profileitementityfilter", "ismanaged")
            };
            query.Criteria.AddCondition("regardingobjectid", ConditionOperator.Equal, profileId);
            query.AddOrder("name", OrderType.Ascending);
            return orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
        }

        private static object FormatProfile(Entity e) => new
        {
            profileId = e.Id,
            name = e.GetAttributeValue<string>("name"),
            description = e.GetAttributeValue<string>("description"),
            isManaged = e.GetAttributeValue<bool?>("ismanaged") ?? false,
            isValidated = e.GetAttributeValue<bool?>("isvalidated") ?? false,
            publishedOn = e.GetAttributeValue<DateTime?>("publishedon")
        };

        private static bool TryParseCriteria(string raw, out int code)
        {
            switch (raw.Trim().ToLowerInvariant())
            {
                case "0":
                case "related_only":
                case "downloadrelateddataonly":
                    code = 0; return true;
                case "1":
                case "all_records":
                case "allrecords":
                    code = 1; return true;
                case "2":
                case "other":
                case "otherdatafilter":
                    code = 2; return true;
                case "3":
                case "custom_filter":
                case "customdatafilter":
                    code = 3; return true;
                default:
                    code = 1; return false;
            }
        }

        private static string MapCriteria(int? value) => value switch
        {
            0 => "DownloadRelatedDataOnly",
            1 => "AllRecords",
            2 => "OtherDataFilter",
            3 => "CustomDataFilter",
            _ => value?.ToString() ?? "Unknown"
        };
    }
}
