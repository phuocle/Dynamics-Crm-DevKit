#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class SearchIndexOperations
    {
        private const int QuickFindQueryType = 4;

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? target,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                var effectiveAction = string.IsNullOrWhiteSpace(action) ? "status" : action.Trim().ToLowerInvariant();
                if (effectiveAction is not ("status" or "search_status" or "index_status" or "reindex" or "trigger_reindex" or "set_org" or "set_table" or "set_find_columns"))
                    return McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='search_index').",
                        "Valid actions: 'status' (default), 'search_status', 'reindex', 'set_org', 'set_table', 'set_find_columns'.");

                var tableSelector = !string.IsNullOrWhiteSpace(entityName) ? entityName.Trim() : (target ?? "").Trim();

                return effectiveAction switch
                {
                    "status" => HandleStatus(conn.OrgService, tableSelector, payload),
                    "search_status" or "index_status" => HandleSearchStatus(conn, tableSelector),
                    "reindex" or "trigger_reindex" => HandleReindex(conn, tableSelector),
                    "set_org" => await HandleSetOrgAsync(conn, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "set_table" => HandleSetTable(conn, tableSelector, payload),
                    "set_find_columns" => HandleSetFindColumns(conn, tableSelector, payload),
                    _ => McpToolResults.Error($"Unsupported search_index action '{effectiveAction}'.")
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult HandleStatus(IOrganizationService orgService, string tableSelector, McpPayload payload)
        {
            var org = ReadOrganization(orgService);
            var orgSearchEnabled = org?.GetAttributeValue<bool?>("isexternalsearchindexenabled") ?? false;

            if (!string.IsNullOrWhiteSpace(tableSelector))
            {
                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, tableSelector, "manage_admin(search_index)");
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error ?? $"Table '{tableSelector}' not found.");

                var metaResp = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = resolved.Value.LogicalName,
                    EntityFilters = EntityFilters.Entity,
                    RetrieveAsIfPublished = true
                });
                var meta = metaResp.EntityMetadata;
                var syncEnabled = meta.SyncToExternalSearchIndex ?? false;
                var canEnable = meta.CanEnableSyncToExternalSearchIndex?.Value ?? true;

                var qfView = FindQuickFindView(orgService, meta.LogicalName);
                var findColumns = qfView != null
                    ? ExtractQuickFindColumns(qfView.GetAttributeValue<string>("fetchxml"))
                    : Array.Empty<string>();

                var summary = $"Dataverse Search status for '{meta.LogicalName}': orgEnabled={orgSearchEnabled}, tableIndexed={syncEnabled}, findColumns={findColumns.Length}.";
                return McpToolResults.Success(summary, new
                {
                    action = "status",
                    organization = new { isExternalSearchIndexEnabled = orgSearchEnabled },
                    table = new
                    {
                        logicalName = meta.LogicalName,
                        displayName = meta.DisplayName?.UserLocalizedLabel?.Label,
                        syncToExternalSearchIndex = syncEnabled,
                        canEnableSyncToExternalSearchIndex = canEnable,
                        quickFindViewId = qfView?.Id,
                        quickFindViewName = qfView?.GetAttributeValue<string>("name"),
                        findColumns
                    }
                });
            }

            var customOnly = payload.GetBool("custom_only", false);
            var allResp = (RetrieveAllEntitiesResponse)orgService.Execute(new RetrieveAllEntitiesRequest
            {
                EntityFilters = EntityFilters.Entity,
                RetrieveAsIfPublished = true
            });
            var indexedTables = (allResp.EntityMetadata ?? Array.Empty<EntityMetadata>())
                .Where(e => e.SyncToExternalSearchIndex == true && (!customOnly || e.IsCustomEntity == true))
                .OrderBy(e => e.LogicalName, StringComparer.OrdinalIgnoreCase)
                .Select(e => new
                {
                    logicalName = e.LogicalName,
                    displayName = e.DisplayName?.UserLocalizedLabel?.Label,
                    isCustomEntity = e.IsCustomEntity ?? false
                })
                .ToArray();

            var orgSummary = $"Dataverse Search status: orgEnabled={orgSearchEnabled}, indexedTables={indexedTables.Length}{(customOnly ? " (custom_only)" : "")}.";
            return McpToolResults.Success(orgSummary, new
            {
                action = "status",
                organization = new { isExternalSearchIndexEnabled = orgSearchEnabled },
                customOnly,
                indexedTableCount = indexedTables.Length,
                indexedTables
            });
        }

        private static async Task<CallToolResult> HandleSetOrgAsync(
            ConnectionBundle conn,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!payload.HasKey("enabled"))
                return McpToolResults.Error("payload.enabled (Boolean) is required for search_index set_org.");

            var desired = payload.GetBool("enabled", false);
            var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;

            var org = ReadOrganization(conn.OrgService);
            if (org == null)
                return McpToolResults.Error("Unable to read organization record.");

            var current = org.GetAttributeValue<bool?>("isexternalsearchindexenabled") ?? false;
            if (current == desired)
            {
                return McpToolResults.Success(
                    $"Organization Dataverse Search is already {(desired ? "enabled" : "disabled")} (no changes).",
                    new { action = "set_org", status = "no_changes", isExternalSearchIndexEnabled = current });
            }

            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would {(desired ? "enable" : "disable")} organization Dataverse Search (isexternalsearchindexenabled: {current} -> {desired}).",
                    new { action = "set_org", status = "not_executed", previous = current, requested = desired });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            // Disabling Dataverse Search drops the external search index across the org — require Elicitation.
            if (!desired)
            {
                var outcome = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    $"Disable Dataverse Search in {conn.EnvFolderName}?\nThe external search index will be removed until re-enabled.",
                    "confirm_disable_org_search",
                    "Yes, disable Dataverse Search",
                    cancellationToken,
                    conn.Context.ElicitationPolicy).ConfigureAwait(false);
                if (outcome.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(outcome, "Disabling Dataverse Search", new { action = "set_org" });
            }

            var update = new Entity("organization", org.Id)
            {
                ["isexternalsearchindexenabled"] = desired
            };
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, update);

            return McpToolResults.Success(
                $"Organization Dataverse Search {(desired ? "enabled" : "disabled")} (isexternalsearchindexenabled={desired}).",
                new { action = "set_org", status = "updated", previous = current, isExternalSearchIndexEnabled = desired });
        }

        private static CallToolResult HandleSetTable(ConnectionBundle conn, string tableSelector, McpPayload payload)
        {
            if (string.IsNullOrWhiteSpace(tableSelector))
                return McpToolResults.Error("entity_name (or target) is required for search_index set_table.");
            if (!payload.HasKey("enabled"))
                return McpToolResults.Error("payload.enabled (Boolean) is required for search_index set_table.");

            var desired = payload.GetBool("enabled", false);
            var publish = payload.GetBool("publish", true);
            var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;

            var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, tableSelector, "manage_admin(search_index)");
            if (!resolved.IsSuccess)
                return McpToolResults.Error(resolved.Error ?? $"Table '{tableSelector}' not found.");

            var metaResp = (RetrieveEntityResponse)conn.OrgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = resolved.Value.LogicalName,
                EntityFilters = EntityFilters.Entity,
                RetrieveAsIfPublished = true
            });
            var meta = metaResp.EntityMetadata;
            var current = meta.SyncToExternalSearchIndex ?? false;

            if (desired && meta.CanEnableSyncToExternalSearchIndex?.Value == false)
                return McpToolResults.Error(
                    $"Table '{meta.LogicalName}' cannot be enabled for Dataverse Search (CanEnableSyncToExternalSearchIndex=false).");

            if (current == desired)
            {
                return McpToolResults.Success(
                    $"Table '{meta.LogicalName}' SyncToExternalSearchIndex is already {desired} (no changes).",
                    new { action = "set_table", status = "no_changes", entity = meta.LogicalName, syncToExternalSearchIndex = current });
            }

            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would set SyncToExternalSearchIndex={desired} on table '{meta.LogicalName}' (currently {current}) and {(publish ? "publish" : "skip publish")}.",
                    new { action = "set_table", status = "not_executed", entity = meta.LogicalName, previous = current, requested = desired, publish });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            if (desired)
            {
                var publishedMetadata = ((RetrieveEntityResponse)conn.OrgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = meta.LogicalName,
                    EntityFilters = EntityFilters.Entity,
                    RetrieveAsIfPublished = false
                })).EntityMetadata;
                if (TablePublishGuard.IdentityError(publishedMetadata, meta.LogicalName, meta.MetadataId.GetValueOrDefault()) != null ||
                    publishedMetadata.ChangeTrackingEnabled != true)
                    return McpToolResults.Error($"Enabling Dataverse Search on table '{meta.LogicalName}' requires Change Tracking to be already enabled in published metadata.");
            }

            var change = new EntityMetadata
            {
                LogicalName = meta.LogicalName, MetadataId = meta.MetadataId,
                SyncToExternalSearchIndex = desired
            };
            if (GetTablesTool.ResolveTableType(meta) == "Virtual" && !TableMetadataUpdate.PreserveVirtualSource(change, meta))
                return McpToolResults.Error(TableMetadataUpdate.MissingVirtualSource(meta.LogicalName));
            DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new UpdateEntityRequest
            {
                Entity = change,
                MergeLabels = true
            });

            var published = publish && PublishHelper.PublishEntity(conn.Context, conn.OrgService, meta.LogicalName, waitSeconds: 0);

            return McpToolResults.Success(
                $"Table '{meta.LogicalName}' SyncToExternalSearchIndex set to {desired}{(published ? " and published" : publish ? " (publish deferred or failed, inspect pending capabilities)" : "")}.",
                new { action = "set_table", status = "updated", entity = meta.LogicalName, previous = current, syncToExternalSearchIndex = desired, published });
        }

        private static CallToolResult HandleSetFindColumns(ConnectionBundle conn, string tableSelector, McpPayload payload)
        {
            if (string.IsNullOrWhiteSpace(tableSelector))
                return McpToolResults.Error("entity_name (or target) is required for search_index set_find_columns.");

            var replaceCols = payload.GetStringArray("columns") ?? Array.Empty<string>();
            var addCols = payload.GetStringArray("add_columns") ?? Array.Empty<string>();
            var removeCols = payload.GetStringArray("remove_columns") ?? Array.Empty<string>();

            var hasReplace = replaceCols.Length > 0;
            var hasDelta = addCols.Length > 0 || removeCols.Length > 0;
            if (!hasReplace && !hasDelta)
                return McpToolResults.Error(
                    "Provide payload.columns (full replacement) or payload.add_columns / payload.remove_columns.",
                    "Example: {\"add_columns\": [\"emailaddress1\", \"telephone1\"]}");
            if (hasReplace && hasDelta)
                return McpToolResults.Error("Do not combine payload.columns with payload.add_columns or payload.remove_columns.");

            var publish = payload.GetBool("publish", true);
            var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;

            var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, tableSelector, "manage_admin(search_index)");
            if (!resolved.IsSuccess)
                return McpToolResults.Error(resolved.Error ?? $"Table '{tableSelector}' not found.");

            var metaResp = (RetrieveEntityResponse)conn.OrgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = resolved.Value.LogicalName,
                EntityFilters = EntityFilters.Attributes,
                RetrieveAsIfPublished = true
            });
            var meta = metaResp.EntityMetadata;
            var validAttrs = new HashSet<string>(
                (meta.Attributes ?? Array.Empty<AttributeMetadata>())
                    .Where(a => !string.IsNullOrWhiteSpace(a.LogicalName))
                    .Select(a => a.LogicalName),
                StringComparer.OrdinalIgnoreCase);

            var qfView = FindQuickFindView(conn.OrgService, meta.LogicalName);
            if (qfView == null)
                return McpToolResults.Error($"No active Quick Find View (querytype=4) found for table '{meta.LogicalName}'.");

            var fetchXml = qfView.GetAttributeValue<string>("fetchxml") ?? "";
            var currentColumns = ExtractQuickFindColumns(fetchXml);

            List<string> desiredColumns;
            if (hasReplace)
            {
                desiredColumns = replaceCols.Select(c => c.Trim().ToLowerInvariant()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            else
            {
                desiredColumns = new List<string>(currentColumns);
                foreach (var c in addCols.Select(x => x.Trim().ToLowerInvariant()).Where(x => x.Length > 0))
                {
                    if (!desiredColumns.Contains(c, StringComparer.OrdinalIgnoreCase))
                        desiredColumns.Add(c);
                }
                var toRemove = new HashSet<string>(removeCols.Select(x => x.Trim().ToLowerInvariant()), StringComparer.OrdinalIgnoreCase);
                desiredColumns = desiredColumns.Where(c => !toRemove.Contains(c)).ToList();
            }

            if (desiredColumns.Count == 0)
                return McpToolResults.Error("Quick Find View must retain at least 1 Find Column inside <filter isquickfindfields=\"1\">.");

            var unknownCols = desiredColumns.Where(c => !validAttrs.Contains(c)).ToArray();
            if (unknownCols.Length > 0)
                return McpToolResults.Error(
                    $"Column(s) not found on '{meta.LogicalName}': {string.Join(", ", unknownCols)}.",
                    $"Call inspect_metadata(resource='tables', name='{meta.LogicalName}') to verify logical column names.");

            var added = desiredColumns.Except(currentColumns, StringComparer.OrdinalIgnoreCase).ToArray();
            var removed = currentColumns.Except(desiredColumns, StringComparer.OrdinalIgnoreCase).ToArray();
            if (added.Length == 0 && removed.Length == 0)
            {
                return McpToolResults.Success(
                    $"Quick Find View for '{meta.LogicalName}' already has the requested Find Columns (no changes).",
                    new { action = "set_find_columns", status = "no_changes", entity = meta.LogicalName, quickFindViewId = qfView.Id, findColumns = currentColumns });
            }

            var updatedFetchXml = RewriteQuickFindFetchXml(fetchXml, desiredColumns);

            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would update Quick Find View '{qfView.GetAttributeValue<string>("name")}' on '{meta.LogicalName}' (+{added.Length}/-{removed.Length} Find Columns).",
                    new
                    {
                        action = "set_find_columns",
                        status = "not_executed",
                        entity = meta.LogicalName,
                        quickFindViewId = qfView.Id,
                        previousFindColumns = currentColumns,
                        requestedFindColumns = desiredColumns,
                        added,
                        removed,
                        publish
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var updateView = new Entity("savedquery", qfView.Id)
            {
                ["returnedtypecode"] = meta.LogicalName,
                ["fetchxml"] = updatedFetchXml
            };
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, updateView);

            var published = publish && PublishHelper.PublishEntity(conn.Context, conn.OrgService, meta.LogicalName, waitSeconds: 0);

            return McpToolResults.Success(
                $"Updated Quick Find View Find Columns on '{meta.LogicalName}' (+{added.Length}/-{removed.Length}){(published ? " and published" : publish ? " (publish deferred or failed, inspect pending capabilities)" : "")}.",
                new
                {
                    action = "set_find_columns",
                    status = "updated",
                    entity = meta.LogicalName,
                    quickFindViewId = qfView.Id,
                    findColumns = desiredColumns,
                    added,
                    removed,
                    published
                });
        }

        private static Entity? ReadOrganization(IOrganizationService orgService)
        {
            var query = new QueryExpression("organization")
            {
                ColumnSet = new ColumnSet("organizationid", "isexternalsearchindexenabled"),
                TopCount = 1
            };
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }

        private static Entity? FindQuickFindView(IOrganizationService orgService, string entityLogicalName)
        {
            var query = new QueryExpression("savedquery")
            {
                ColumnSet = new ColumnSet("savedqueryid", "name", "fetchxml", "isdefault", "statecode"),
                TopCount = 10
            };
            query.Criteria.AddCondition("returnedtypecode", ConditionOperator.Equal, entityLogicalName);
            query.Criteria.AddCondition("querytype", ConditionOperator.Equal, QuickFindQueryType);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);

            var views = DraftReader.Read(orgService, query)?.Entities?.ToList() ?? [];
            return views.FirstOrDefault(v => v.GetAttributeValue<bool?>("isdefault") == true) ?? views.FirstOrDefault();
        }

        internal static string[] ExtractQuickFindColumns(string? fetchXml)
        {
            if (string.IsNullOrWhiteSpace(fetchXml))
                return Array.Empty<string>();
            try
            {
                var doc = XDocument.Parse(fetchXml);
                var qfFilter = doc.Descendants("filter")
                    .FirstOrDefault(f => string.Equals(f.Attribute("isquickfindfields")?.Value, "1", StringComparison.OrdinalIgnoreCase)
                                      || string.Equals(f.Attribute("isquickfindfields")?.Value, "true", StringComparison.OrdinalIgnoreCase));
                if (qfFilter == null)
                    return Array.Empty<string>();

                return qfFilter.Elements("condition")
                    .Select(c => c.Attribute("attribute")?.Value?.Trim())
                    .Where(a => !string.IsNullOrEmpty(a))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray()!;
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        internal static string RewriteQuickFindFetchXml(string fetchXml, IReadOnlyList<string> desiredColumns)
        {
            var doc = XDocument.Parse(fetchXml);
            var entityEl = doc.Root?.Element("entity")
                ?? throw new InvalidOperationException("Quick Find View FetchXML is missing <entity>.");

            var qfFilter = doc.Descendants("filter")
                .FirstOrDefault(f => string.Equals(f.Attribute("isquickfindfields")?.Value, "1", StringComparison.OrdinalIgnoreCase)
                                  || string.Equals(f.Attribute("isquickfindfields")?.Value, "true", StringComparison.OrdinalIgnoreCase));

            if (qfFilter == null)
            {
                qfFilter = new XElement("filter",
                    new XAttribute("type", "or"),
                    new XAttribute("isquickfindfields", "1"));
                entityEl.Add(qfFilter);
            }
            else
            {
                qfFilter.SetAttributeValue("type", "or");
                qfFilter.SetAttributeValue("isquickfindfields", "1");
                qfFilter.Elements("condition").Remove();
            }

            foreach (var col in desiredColumns)
            {
                qfFilter.Add(new XElement("condition",
                    new XAttribute("attribute", col),
                    new XAttribute("operator", "like"),
                    new XAttribute("value", "{0}")));
            }

            return doc.ToString(SaveOptions.DisableFormatting);
        }

        // ── L509.2: searchstatus read & reindex guard (0 writes) ───────────

        private static CallToolResult HandleSearchStatus(ConnectionBundle conn, string tableSelector)
        {
            var (probe, scopeLogicalName, scopeError) = ProbeSearchStatus(conn, tableSelector);
            if (scopeError != null)
                return scopeError;

            if (!probe.ApiAvailable)
            {
                return McpToolResults.Success(
                    $"Dataverse Search status API is unavailable on this environment ({probe.UnavailableReason}). Re-index trigger is not supported.",
                    new
                    {
                        action = "search_status",
                        scope = scopeLogicalName ?? "organization",
                        status = "api_unavailable",
                        provisioningState = "unknown",
                        apiAvailable = false,
                        unavailableReason = probe.UnavailableReason,
                        reindexSupported = false,
                        isIndexing = false,
                        jobId = (string?)null,
                        writesPerformed = 0
                    });
            }

            if (scopeLogicalName != null)
            {
                var entry = probe.EntityStatuses.FirstOrDefault(e =>
                    string.Equals(e.EntityLogicalName, scopeLogicalName, StringComparison.OrdinalIgnoreCase));
                var tableIndexing = entry?.IsIndexing ?? probe.OrgIsIndexing;
                var tableStatusText = entry?.EntityStatus ?? (probe.ProvisioningState == "not_provisioned" ? "NotProvisioned" : "NotInSearchIndex");
                return McpToolResults.Success(
                    $"Dataverse Search status for '{scopeLogicalName}': provisioningState={probe.ProvisioningState}, entityStatus={tableStatusText}, isIndexing={tableIndexing}, reindexSupported=false.",
                    new
                    {
                        action = "search_status",
                        scope = scopeLogicalName,
                        status = probe.ProvisioningState,
                        provisioningState = probe.ProvisioningState,
                        apiAvailable = true,
                        searchStatusSource = probe.Source,
                        lockboxStatus = probe.LockboxStatus,
                        cmkStatus = probe.CmkStatus,
                        reindexSupported = false,
                        isIndexing = tableIndexing,
                        jobId = (string?)null,
                        tableStatus = entry == null ? null : new
                        {
                            entityLogicalName = entry.EntityLogicalName,
                            primaryName = entry.PrimaryName,
                            entityStatus = entry.EntityStatus,
                            isIndexing = entry.IsIndexing,
                            lastDataSyncTimestamp = entry.LastDataSyncTimestamp,
                            lastPrincipalObjectAccessSyncTimestamp = entry.LastPrincipalObjectAccessSyncTimestamp
                        },
                        writesPerformed = 0
                    });
            }

            var indexingTables = probe.EntityStatuses.Where(e => e.IsIndexing).Select(e => e.EntityLogicalName).ToArray();
            return McpToolResults.Success(
                $"Dataverse Search status: provisioningState={probe.ProvisioningState}, entities={probe.EntityStatuses.Count}, indexingInProgress={indexingTables.Length}, reindexSupported=false.",
                new
                {
                    action = "search_status",
                    scope = "organization",
                    status = probe.ProvisioningState,
                    provisioningState = probe.ProvisioningState,
                    apiAvailable = true,
                    searchStatusSource = probe.Source,
                    lockboxStatus = probe.LockboxStatus,
                    cmkStatus = probe.CmkStatus,
                    reindexSupported = false,
                    isIndexing = probe.OrgIsIndexing || indexingTables.Length > 0,
                    jobId = (string?)null,
                    entityCount = probe.EntityStatuses.Count,
                    indexingInProgressCount = indexingTables.Length,
                    indexingTables,
                    entityStatuses = probe.EntityStatuses.Select(e => new
                    {
                        entityLogicalName = e.EntityLogicalName,
                        primaryName = e.PrimaryName,
                        entityStatus = e.EntityStatus,
                        isIndexing = e.IsIndexing,
                        lastDataSyncTimestamp = e.LastDataSyncTimestamp
                    }).ToArray(),
                    writesPerformed = 0
                });
        }

        private static CallToolResult HandleReindex(ConnectionBundle conn, string tableSelector)
        {
            var (probe, scopeLogicalName, scopeError) = ProbeSearchStatus(conn, tableSelector);
            if (scopeError != null)
                return scopeError;

            var scopeLabel = scopeLogicalName ?? "organization";
            var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            const string docsUrl = "https://learn.microsoft.com/en-us/power-apps/developer/data-platform/search/statistics-status";
            const string noWorkaroundNote = "DevKit MCP does not simulate re-indexing by toggling organization Search, modifying table SyncToExternalSearchIndex, editing Quick Find views, or invoking unrelated ingestion services.";

            if (!probe.ApiAvailable)
            {
                return McpToolResults.Blocked(
                    $"Re-index is not supported for '{scopeLabel}', and the searchstatus API is unavailable ({probe.UnavailableReason}).",
                    $"Public Dataverse Search APIs do not provide a force re-index command or re-index job ID. {noWorkaroundNote} See {docsUrl}.",
                    new
                    {
                        action = "reindex",
                        scope = scopeLabel,
                        status = "unsupported",
                        reason = "api_unavailable",
                        provisioningState = "unknown",
                        apiAvailable = false,
                        unavailableReason = probe.UnavailableReason,
                        reindexSupported = false,
                        isIndexing = false,
                        jobId = (string?)null,
                        executed = false,
                        dryRun,
                        writesPerformed = 0,
                        docsUrl
                    });
            }

            if (probe.ProvisioningState == "not_provisioned")
            {
                return McpToolResults.Blocked(
                    $"Dataverse Search is not provisioned for '{scopeLabel}'; re-index cannot be triggered.",
                    $"Enable Dataverse Search first via manage_admin(resource='search_index', action='set_org', payload={{\"enabled\":true}}). Note that public Dataverse Search APIs do not expose a standalone force re-index command. {noWorkaroundNote}",
                    new
                    {
                        action = "reindex",
                        scope = scopeLabel,
                        status = "not_provisioned",
                        provisioningState = probe.ProvisioningState,
                        apiAvailable = true,
                        searchStatusSource = probe.Source,
                        reindexSupported = false,
                        isIndexing = false,
                        jobId = (string?)null,
                        executed = false,
                        dryRun,
                        writesPerformed = 0,
                        docsUrl
                    });
            }

            var tableEntry = scopeLogicalName != null
                ? probe.EntityStatuses.FirstOrDefault(e => string.Equals(e.EntityLogicalName, scopeLogicalName, StringComparison.OrdinalIgnoreCase))
                : null;
            var isIndexing = tableEntry?.IsIndexing ?? (scopeLogicalName == null && (probe.OrgIsIndexing || probe.EntityStatuses.Any(e => e.IsIndexing)));

            if (isIndexing)
            {
                var activeStatus = tableEntry?.EntityStatus ?? probe.RawStatus ?? "Indexing";
                return McpToolResults.Blocked(
                    $"Dataverse Search indexing is already in progress for '{scopeLabel}' ({activeStatus}); no duplicate request was sent.",
                    $"Monitor progress with manage_admin(resource='search_index', action='search_status') or query_data(mode='search_status'). Public Dataverse Search APIs do not expose a force re-index command or job ID. {noWorkaroundNote}",
                    new
                    {
                        action = "reindex",
                        scope = scopeLabel,
                        status = "already_indexing",
                        provisioningState = probe.ProvisioningState,
                        entityStatus = tableEntry?.EntityStatus,
                        lastDataSyncTimestamp = tableEntry?.LastDataSyncTimestamp,
                        apiAvailable = true,
                        searchStatusSource = probe.Source,
                        reindexSupported = false,
                        isIndexing = true,
                        jobId = (string?)null,
                        executed = false,
                        dryRun,
                        writesPerformed = 0,
                        docsUrl
                    });
            }

            return McpToolResults.Blocked(
                $"Force re-index is not supported by the public Dataverse Search API (scope='{scopeLabel}', provisioningState={probe.ProvisioningState}{(tableEntry != null ? $", entityStatus={tableEntry.EntityStatus}" : "")}).",
                $"Dataverse Search automatically synchronizes indexed tables and does not expose a public force re-index action or job ID. {noWorkaroundNote} Use manage_admin(resource='search_index', action='search_status') or query_data(mode='search_status') to monitor status. See {docsUrl}.",
                new
                {
                    action = "reindex",
                    scope = scopeLabel,
                    status = "unsupported",
                    provisioningState = probe.ProvisioningState,
                    entityStatus = tableEntry?.EntityStatus,
                    lastDataSyncTimestamp = tableEntry?.LastDataSyncTimestamp,
                    apiAvailable = true,
                    searchStatusSource = probe.Source,
                    reindexSupported = false,
                    isIndexing = false,
                    jobId = (string?)null,
                    executed = false,
                    dryRun,
                    writesPerformed = 0,
                    docsUrl
                });
        }

        private sealed record SearchEntityStatusInfo(
            string EntityLogicalName,
            string? PrimaryName,
            string EntityStatus,
            bool IsIndexing,
            string? LastDataSyncTimestamp,
            string? LastPrincipalObjectAccessSyncTimestamp);

        private sealed record SearchStatusProbe(
            bool ApiAvailable,
            string? UnavailableReason,
            string Source,
            string ProvisioningState,
            string? RawStatus,
            string? LockboxStatus,
            string? CmkStatus,
            bool OrgIsIndexing,
            IReadOnlyList<SearchEntityStatusInfo> EntityStatuses);

        private static (SearchStatusProbe Probe, string? ScopeLogicalName, CallToolResult? ScopeError) ProbeSearchStatus(
            ConnectionBundle conn,
            string tableSelector)
        {
            string? scopeLogicalName = null;
            if (!string.IsNullOrWhiteSpace(tableSelector))
            {
                var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, tableSelector, "manage_admin(search_index)");
                if (!resolved.IsSuccess)
                    return (default!, null, McpToolResults.Error(resolved.Error ?? $"Table '{tableSelector}' not found."));
                scopeLogicalName = resolved.Value.LogicalName;
            }

            // 1. Prefer SDK OrganizationRequest("searchstatus")
            string? rawJson = null;
            string source = "sdk:searchstatus";
            string? sdkError = null;
            try
            {
                var resp = conn.OrgService.Execute(new OrganizationRequest("searchstatus"));
                if (resp?.Results != null)
                {
                    if (resp.Results.TryGetValue("response", out var rVal) && rVal is string s1 && !string.IsNullOrWhiteSpace(s1))
                        rawJson = s1;
                    else if (resp.Results.TryGetValue("Response", out var rVal2) && rVal2 is string s2 && !string.IsNullOrWhiteSpace(s2))
                        rawJson = s2;
                }
            }
            catch (Exception ex)
            {
                sdkError = ex.Message;
            }

            // 2. Fallback to Web API GET searchstatus if available
            if (string.IsNullOrWhiteSpace(rawJson) && conn.WebApi != null)
            {
                try
                {
                    var http = conn.WebApi.ExecuteWebRequest(HttpMethod.Get, "searchstatus", null, null, "application/json");
                    if (http != null && http.IsSuccessStatusCode)
                    {
                        var body = http.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
                        if (!string.IsNullOrWhiteSpace(body))
                        {
                            rawJson = body;
                            source = "webapi:searchstatus";
                        }
                    }
                    else if (http != null)
                    {
                        sdkError = $"HTTP {(int)http.StatusCode} ({http.StatusCode})";
                    }
                }
                catch (Exception ex)
                {
                    sdkError = ex.Message;
                }
            }

            if (string.IsNullOrWhiteSpace(rawJson))
            {
                return (new SearchStatusProbe(
                    ApiAvailable: false,
                    UnavailableReason: sdkError ?? "searchstatus returned an empty response",
                    Source: source,
                    ProvisioningState: "unknown",
                    RawStatus: null,
                    LockboxStatus: null,
                    CmkStatus: null,
                    OrgIsIndexing: false,
                    EntityStatuses: Array.Empty<SearchEntityStatusInfo>()), scopeLogicalName, null);
            }

            return (ParseSearchStatusJson(rawJson, source), scopeLogicalName, null);
        }

        private static SearchStatusProbe ParseSearchStatusJson(string rawJson, string source)
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("value", out var inner) && inner.ValueKind == JsonValueKind.Object)
                root = inner;
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("response", out var respProp) && respProp.ValueKind == JsonValueKind.String)
            {
                var nested = respProp.GetString();
                if (!string.IsNullOrWhiteSpace(nested))
                    return ParseSearchStatusJson(nested, source);
            }

            var rawStatus = TryReadString(root, "status");
            var lockbox = TryReadString(root, "lockboxstatus");
            var cmk = TryReadString(root, "cmkstatus");
            var (provState, orgIndexing) = ClassifyProvisioningStatus(rawStatus);

            var entities = new List<SearchEntityStatusInfo>();
            if (root.ValueKind == JsonValueKind.Object &&
                TryGetPropertyCaseInsensitive(root, "entitystatusinfo", out var arr) &&
                arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var logical = TryReadString(item, "entitylogicalname");
                    if (string.IsNullOrWhiteSpace(logical)) continue;
                    var primaryName = TryReadString(item, "primaryname");
                    var entityStatus = TryReadString(item, "entitystatus") ?? "Unknown";
                    var lastSync = TryReadString(item, "lastdatasynctimestamp");
                    var lastPoa = TryReadString(item, "lastprincipalobjectaccesssynctimestamp");
                    entities.Add(new SearchEntityStatusInfo(
                        logical,
                        primaryName,
                        entityStatus,
                        IsEntityStatusIndexing(entityStatus),
                        lastSync,
                        lastPoa));
                }
            }

            return new SearchStatusProbe(
                ApiAvailable: true,
                UnavailableReason: null,
                Source: source,
                ProvisioningState: provState,
                RawStatus: rawStatus,
                LockboxStatus: lockbox,
                CmkStatus: cmk,
                OrgIsIndexing: orgIndexing,
                EntityStatuses: entities);
        }

        private static (string State, bool IsIndexing) ClassifyProvisioningStatus(string? rawStatus)
        {
            if (string.IsNullOrWhiteSpace(rawStatus))
                return ("unknown", false);
            var s = rawStatus.Trim().ToLowerInvariant();
            if (s.Contains("notprovisioned") || s.Contains("not_provisioned") || s.Contains("disabled") || s.Contains("deprovisioned"))
                return ("not_provisioned", false);
            if (s.Contains("provisioning") || s.Contains("inprogress") || s.Contains("in_progress") || s.Contains("indexing"))
                return ("provisioning", true);
            if (s.Contains("provisioned") || s.Contains("ready") || s.Contains("complete"))
                return ("provisioned", false);
            return (s, false);
        }

        private static bool IsEntityStatusIndexing(string? entityStatus)
        {
            if (string.IsNullOrWhiteSpace(entityStatus))
                return false;
            var s = entityStatus.Trim().ToLowerInvariant();
            if (s.Contains("complete") || s.Contains("failed") || s.Contains("error") || s.Contains("disabled"))
                return false;
            return s.Contains("inprogress") || s.Contains("in_progress") || s.Contains("indexing") ||
                   s.Contains("syncing") || s.Contains("provisioning") || s.Contains("queued") || s.Contains("pending");
        }

        private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
        {
            if (obj.ValueKind == JsonValueKind.Object)
            {
                if (obj.TryGetProperty(name, out value))
                    return true;
                foreach (var prop in obj.EnumerateObject())
                {
                    if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = prop.Value;
                        return true;
                    }
                }
            }
            value = default;
            return false;
        }

        private static string? TryReadString(JsonElement obj, string name) =>
            TryGetPropertyCaseInsensitive(obj, name, out var val) && val.ValueKind == JsonValueKind.String
                ? val.GetString()
                : null;
    }
}
