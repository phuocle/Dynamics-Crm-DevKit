#nullable enable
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
                if (effectiveAction is not ("status" or "set_org" or "set_table" or "set_find_columns"))
                    return McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='search_index').",
                        "Valid actions: 'status' (default), 'set_org', 'set_table', 'set_find_columns'.");

                var tableSelector = !string.IsNullOrWhiteSpace(entityName) ? entityName.Trim() : (target ?? "").Trim();

                return effectiveAction switch
                {
                    "status" => HandleStatus(conn.OrgService, tableSelector, payload),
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
                    $"Disable Dataverse Search (Relevance Search) for the entire organization '{conn.EnvFolderName}'? This removes the external search index until re-enabled.",
                    "confirm_disable_org_search",
                    "Disable organization Dataverse Search",
                    cancellationToken,
                    conn.Context.BypassElicitation).ConfigureAwait(false);
                if (outcome.Decision is ConfirmationDecision.Unsupported or ConfirmationDecision.Unavailable)
                    return McpToolResults.Error(
                        $"Disabling Dataverse Search requires interactive MCP Elicitation confirmation (decision: {outcome.Decision}). No changes were applied.",
                        InteractiveConfirmation.AntiWorkaroundHint,
                        new { action = "set_org", status = "confirmation_unavailable", elicitation = outcome.Diagnostic });
                if (outcome.Decision != ConfirmationDecision.Accepted)
                    return McpToolResults.Success(
                        $"Disabling Dataverse Search was not confirmed (decision: {outcome.Decision}). {InteractiveConfirmation.UserCancelledNote}",
                        new { action = "set_org", status = "not_confirmed", elicitation = outcome.Diagnostic });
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

            meta.SyncToExternalSearchIndex = desired;
            DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new UpdateEntityRequest
            {
                Entity = meta,
                MergeLabels = true
            });

            var published = false;
            if (publish)
            {
                var reporter = McpProgressContext.Current;
                reporter.Report(1, 2, $"Publishing search index changes for '{meta.LogicalName}'...", force: true);
                using (reporter.StartHeartbeat($"Publishing '{meta.LogicalName}'", 1, 2))
                {
                    DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new PublishXmlRequest
                    {
                        ParameterXml = $"<importexportxml><entities><entity>{meta.LogicalName}</entity></entities></importexportxml>"
                    });
                }
                reporter.Report(2, 2, $"Published search index changes for '{meta.LogicalName}'.", force: true);
                published = true;
            }

            return McpToolResults.Success(
                $"Table '{meta.LogicalName}' SyncToExternalSearchIndex set to {desired}{(published ? " and published" : "")}.",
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

            var published = false;
            if (publish)
            {
                var reporter = McpProgressContext.Current;
                reporter.Report(1, 2, $"Publishing search index changes for '{meta.LogicalName}'...", force: true);
                using (reporter.StartHeartbeat($"Publishing '{meta.LogicalName}'", 1, 2))
                {
                    DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new PublishXmlRequest
                    {
                        ParameterXml = $"<importexportxml><entities><entity>{meta.LogicalName}</entity></entities></importexportxml>"
                    });
                }
                reporter.Report(2, 2, $"Published search index changes for '{meta.LogicalName}'.", force: true);
                published = true;
            }

            return McpToolResults.Success(
                $"Updated Quick Find View Find Columns on '{meta.LogicalName}' (+{added.Length}/-{removed.Length}){(published ? " and published" : "")}.",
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

            var views = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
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
    }
}
