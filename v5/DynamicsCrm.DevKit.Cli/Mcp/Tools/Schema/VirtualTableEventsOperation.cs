#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    internal static class VirtualTableEventsOperation
    {
        private const string MetadataTable = "virtualentitymetadata";
        private const string TableLookup = "extensionofrecordid";
        private static readonly Dictionary<string, string> Flags = new()
        {
            ["on_external_created"] = "isonexternalcreatedenabled",
            ["on_external_updated"] = "isonexternalupdatedenabled",
            ["on_external_deleted"] = "isonexternaldeletedenabled"
        };

        internal static readonly string[] AllowedKeys = [.. Flags.Keys, "publish"];

        internal static Entity? Find(IOrganizationService orgService, Guid tableId)
        {
            // ExtensionOfRecordId is the alternate key, referencing EntityMetadata.MetadataId.
            var query = new QueryExpression(MetadataTable) { ColumnSet = new ColumnSet(Flags.Values.ToArray()) };
            query.Criteria.AddCondition(TableLookup, ConditionOperator.Equal, tableId);
            return orgService.RetrieveMultiple(query).Entities.SingleOrDefault();
        }

        internal static JsonObject Describe(Entity row)
        {
            var result = new JsonObject { ["virtual_entity_metadata_id"] = row.Id };
            foreach (var (key, attribute) in Flags)
                result[key] = row.GetAttributeValue<bool>(attribute);
            return result;
        }

        internal static CallToolResult Run(ConnectionBundle connection, string? entityName, string? solutionName,
            McpPayload payload, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name (or name) is required for table virtual_events.");

            var requested = new Dictionary<string, bool>();
            foreach (var key in AllowedKeys)
            {
                if (!payload.HasKey(key)) continue;
                var value = payload.GetJsonElement(key);
                if (value?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return McpToolResults.Error($"payload.{key} must be a JSON Boolean.");
                if (key != "publish")
                    requested[key] = value.Value.GetBoolean();
            }
            if (requested.Count == 0)
                return McpToolResults.Error($"Specify at least one virtual event flag in payload: {string.Join(", ", Flags.Keys)}.");

            try
            {
                var orgService = connection.OrgService;
                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(),
                    "manage_schema(resource='table', action='virtual_events')", matchMode: EntityNameMatchMode.ExactLogicalNameFirst);
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error);

                var table = resolved.Value;
                var logicalName = table.LogicalName;
                var type = table.IsActivity == true ? "Activity" : GetTablesTool.ResolveTableType(table);
                if (type != "Virtual" || table.DataProviderId.GetValueOrDefault() == Guid.Empty)
                    return McpToolResults.Error($"virtual_events requires a Virtual table with a DataProviderId. '{logicalName}' has table type '{type}'.");
                if (table.MetadataId is not Guid tableId || tableId == Guid.Empty)
                    return McpToolResults.Error($"Table '{logicalName}' has no MetadataId.");

                var current = Find(orgService, tableId);
                if (current == null && string.IsNullOrWhiteSpace(solutionName))
                    return McpToolResults.Error("solution_name is required to create Virtual Entity Metadata.");

                string? solution = null;
                int componentType = 0;
                if (!string.IsNullOrWhiteSpace(solutionName))
                {
                    var resolvedSolution = SolutionResolverHelper.Resolve(orgService, solutionName, requireUnmanaged: true);
                    if (!resolvedSolution.IsSuccess)
                        return McpToolResults.Error(resolvedSolution.Error);
                    solution = resolvedSolution.UniqueName;
                    componentType = SolutionComponentDefinitions.ResolveType(orgService, MetadataTable).TypeId;
                    if (componentType <= 0)
                        return McpToolResults.Error($"Could not resolve the solution component type for '{MetadataTable}' from solutioncomponentdefinition.");
                }

                var changes = new Entity(MetadataTable, current?.Id ?? Guid.Empty);
                foreach (var (key, enabled) in requested)
                    if (current == null || current.GetAttributeValue<bool>(Flags[key]) != enabled)
                        changes[Flags[key]] = enabled;

                var addToSolution = solution != null && (current == null || !IsMember(orgService, current.Id, componentType, solution));
                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun($"Would configure virtual events for '{logicalName}'.",
                        new
                        {
                            action = "virtual_events", status = "not_executed", entity_name = logicalName,
                            solution_name = solution, create = current == null, add_to_solution = addToSolution,
                            publish = !PublishHelper.IsPublishSuppressed, flags = requested
                        });

                cancellationToken.ThrowIfCancellationRequested();
                var status = addToSolution ? "added_to_solution" : "no_changes";
                if (current == null)
                {
                    changes[TableLookup] = new EntityReference("entity", tableId);
                    changes["name"] = logicalName;
                    changes.Id = DataverseMutationExecutor.Create(connection.Context, orgService, changes);
                    status = "created";
                }
                else if (changes.Attributes.Count > 0)
                {
                    DataverseMutationExecutor.Update(connection.Context, orgService, changes);
                    status = "updated";
                }

                var issues = new List<string>();
                if (addToSolution)
                {
                    var added = SolutionComponentCreateHelper.AddExistingComponent(connection.Context, orgService, changes.Id, componentType, solution);
                    if (!added.IsAddToSolution)
                        issues.Add($"Could not add Virtual Entity Metadata to '{solution}': {added.AddToSolutionWarning}");
                }

                var published = PublishHelper.PublishEntity(connection.Context, orgService, logicalName);
                if (!published && !PublishHelper.IsPublishSuppressed)
                    issues.Add($"Could not publish '{logicalName}'.");

                Entity? actual = null;
                try
                {
                    actual = Find(orgService, tableId);
                    if (addToSolution && issues.Count == 0 && !IsMember(orgService, changes.Id, componentType, solution!))
                        issues.Add($"Could not verify Virtual Entity Metadata membership in '{solution}'.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    issues.Add($"Verification failed: {ex.Message}");
                }
                if (actual == null || actual.Id != changes.Id)
                    return McpToolResults.Partial($"Could not verify Virtual Entity Metadata for '{logicalName}'.",
                        new { action = "virtual_events", status = "partial", virtual_entity_metadata_id = changes.Id, published, issues });

                foreach (var (key, expected) in requested)
                    if (actual.GetAttributeValue<bool>(Flags[key]) != expected)
                        issues.Add($"Readback mismatch for {key}.");

                var result = Describe(actual);
                result["action"] = "virtual_events";
                result["status"] = issues.Count == 0 ? status : "partial";
                result["entity_name"] = logicalName;
                result["solution_name"] = solution;
                result["published"] = published;
                if (issues.Count > 0)
                    return McpToolResults.Partial(string.Join(" ", issues), result);
                return McpToolResults.Success($"Virtual events for '{logicalName}' verified ({status}).", result);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static bool IsMember(IOrganizationService orgService, Guid id, int componentType, string solution)
        {
            var query = new QueryExpression("solutioncomponent") { TopCount = 1, ColumnSet = new ColumnSet(false) };
            query.Criteria.AddCondition("objectid", ConditionOperator.Equal, id);
            query.Criteria.AddCondition("componenttype", ConditionOperator.Equal, componentType);
            query.AddLink("solution", "solutionid", "solutionid").LinkCriteria.AddCondition("uniquename", ConditionOperator.Equal, solution);
            return orgService.RetrieveMultiple(query).Entities.Count > 0;
        }
    }
}
