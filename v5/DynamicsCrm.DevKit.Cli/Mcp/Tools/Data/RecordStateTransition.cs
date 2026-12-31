#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Data
{
    internal static class RecordStateTransition
    {
        internal static CallToolResult Apply(
            ConnectionBundle conn,
            string? entityName,
            string? recordIdInput,
            McpPayload payload)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(entityName))
                    return McpToolResults.Error("entity_name is required for manage_data(resource='record', action='set_state').");

                if (!Guid.TryParse(recordIdInput?.Trim(), out var recordId) || recordId == Guid.Empty)
                    return McpToolResults.Error("record_id must be a non-empty GUID for action='set_state'.");

                var stateEl = payload.GetJsonElement("state");
                var statusEl = payload.GetJsonElement("status");
                if (stateEl == null && statusEl == null)
                    return McpToolResults.Error(
                        "Provide payload.state and/or payload.status (integer value or label).",
                        "Example: payload={state:'Inactive'} or payload={state:1, status:2}.");

                var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
                var bypassCustomLogic = payload.GetBool("bypass_custom_logic", false);

                var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName.Trim(), "manage_data(record, set_state)");
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error ?? $"Table '{entityName.Trim()}' was not found.");

                var logicalName = resolved.Value.LogicalName;
                var entityResp = (RetrieveEntityResponse)conn.OrgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = logicalName,
                    EntityFilters = EntityFilters.Attributes,
                    RetrieveAsIfPublished = true
                });
                var entityMeta = entityResp.EntityMetadata;

                var stateMeta = entityMeta.Attributes?.OfType<StateAttributeMetadata>()
                    .FirstOrDefault(a => string.Equals(a.LogicalName, "statecode", StringComparison.OrdinalIgnoreCase));
                var statusMeta = entityMeta.Attributes?.OfType<StatusAttributeMetadata>()
                    .FirstOrDefault(a => string.Equals(a.LogicalName, "statuscode", StringComparison.OrdinalIgnoreCase));

                if (stateMeta?.OptionSet?.Options == null || statusMeta?.OptionSet?.Options == null)
                    return McpToolResults.Error($"Table '{logicalName}' does not expose statecode/statuscode metadata.");

                var stateOptions = stateMeta.OptionSet.Options.OfType<StateOptionMetadata>().Where(o => o.Value.HasValue).ToList();
                var statusOptions = statusMeta.OptionSet.Options.OfType<StatusOptionMetadata>().Where(o => o.Value.HasValue).ToList();

                StateOptionMetadata? targetStateOpt = null;
                StatusOptionMetadata? targetStatusOpt = null;

                if (stateEl != null)
                {
                    targetStateOpt = ResolveStateOption(stateOptions, stateEl.Value);
                    if (targetStateOpt == null)
                        return McpToolResults.Error(
                            $"State '{FormatElement(stateEl.Value)}' is not valid on '{logicalName}'.",
                            "Valid states: " + string.Join(", ", stateOptions.Select(s => $"{s.Value} ({LabelOf(s)})")));
                }

                if (statusEl != null)
                {
                    targetStatusOpt = ResolveStatusOption(statusOptions, statusEl.Value, targetStateOpt?.Value);
                    if (targetStatusOpt == null)
                    {
                        var candidates = targetStateOpt != null
                            ? statusOptions.Where(s => s.State == targetStateOpt.Value)
                            : statusOptions;
                        return McpToolResults.Error(
                            $"Status '{FormatElement(statusEl.Value)}' is not valid{(targetStateOpt != null ? $" for state '{LabelOf(targetStateOpt)}'" : "")} on '{logicalName}'.",
                            "Valid statuses: " + string.Join(", ", candidates.Select(s => $"{s.Value} ({LabelOf(s)})")));
                    }
                    targetStateOpt ??= stateOptions.FirstOrDefault(s => s.Value == targetStatusOpt.State);
                }

                if (targetStateOpt == null)
                    return McpToolResults.Error($"Could not determine target statecode for '{logicalName}'.");

                if (targetStatusOpt == null)
                {
                    targetStatusOpt = (targetStateOpt.DefaultStatus.HasValue
                        ? statusOptions.FirstOrDefault(s => s.Value == targetStateOpt.DefaultStatus.Value)
                        : null) ?? statusOptions.FirstOrDefault(s => s.State == targetStateOpt.Value);

                    if (targetStatusOpt == null)
                        return McpToolResults.Error($"No statuscode option is defined for state '{LabelOf(targetStateOpt)}' ({targetStateOpt.Value}).");
                }

                if (targetStatusOpt.State != targetStateOpt.Value)
                {
                    var expectedState = stateOptions.FirstOrDefault(s => s.Value == targetStatusOpt.State);
                    return McpToolResults.Error(
                        $"Status '{LabelOf(targetStatusOpt)}' ({targetStatusOpt.Value}) belongs to state '{LabelOf(expectedState)}' ({targetStatusOpt.State}), not '{LabelOf(targetStateOpt)}' ({targetStateOpt.Value}).");
                }

                var currentRecord = conn.OrgService.Retrieve(logicalName, recordId, new ColumnSet("statecode", "statuscode"));
                var currentStateVal = currentRecord.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var currentStatusVal = currentRecord.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                var currentStateOpt = stateOptions.FirstOrDefault(s => s.Value == currentStateVal);
                var currentStatusOpt = statusOptions.FirstOrDefault(s => s.Value == currentStatusVal);

                var enforceTransitions = entityMeta.EnforceStateTransitions == true;
                var allowedStatusIds = ParseAllowedTransitions(currentStatusOpt?.TransitionData);
                var allowedTransitions = allowedStatusIds
                    .Select(id => statusOptions.FirstOrDefault(s => s.Value == id))
                    .Where(s => s != null)
                    .Select(s => new
                    {
                        status = s!.Value!.Value,
                        statusLabel = LabelOf(s),
                        state = s.State,
                        stateLabel = LabelOf(stateOptions.FirstOrDefault(st => st.Value == s.State))
                    })
                    .ToArray();

                var targetStateVal = targetStateOpt.Value!.Value;
                var targetStatusVal = targetStatusOpt.Value!.Value;

                if (currentStateVal == targetStateVal && currentStatusVal == targetStatusVal)
                {
                    return McpToolResults.Success(
                        $"No changes required: '{logicalName}' ({recordId:D}) is already in state '{LabelOf(targetStateOpt)}' ({targetStateVal}) / status '{LabelOf(targetStatusOpt)}' ({targetStatusVal}).",
                        new
                        {
                            status = "no_changes",
                            table = logicalName,
                            recordId,
                            state = targetStateVal,
                            stateLabel = LabelOf(targetStateOpt),
                            statusCode = targetStatusVal,
                            statusLabel = LabelOf(targetStatusOpt)
                        });
                }

                if (enforceTransitions && allowedStatusIds.Count > 0 && !allowedStatusIds.Contains(targetStatusVal))
                {
                    var allowedText = string.Join(", ", allowedTransitions.Select(t => $"{t.status} ({t.statusLabel})"));
                    return McpToolResults.Error(
                        $"Invalid status transition on '{logicalName}': cannot transition from '{LabelOf(currentStatusOpt)}' ({currentStatusVal}) to '{LabelOf(targetStatusOpt)}' ({targetStatusVal}) because EnforceStateTransitions is enabled.",
                        $"Allowed transitions from current status: {allowedText}.",
                        new
                        {
                            table = logicalName,
                            recordId,
                            enforceStateTransitions = true,
                            current = new { state = currentStateVal, stateLabel = LabelOf(currentStateOpt), status = currentStatusVal, statusLabel = LabelOf(currentStatusOpt) },
                            requested = new { state = targetStateVal, stateLabel = LabelOf(targetStateOpt), status = targetStatusVal, statusLabel = LabelOf(targetStatusOpt) },
                            allowedTransitions
                        });
                }

                if (bypassCustomLogic && RoleGateHelper.EnsureBypassCustomLogicAllowed(conn.OrgService) is { } gateError)
                    return gateError;

                if (dryRun || conn.Options.DryRun)
                {
                    return McpToolResults.DryRun(
                        $"DRY-RUN preview: '{logicalName}' ({recordId:D}) transition '{LabelOf(currentStateOpt)}/{LabelOf(currentStatusOpt)}' -> '{LabelOf(targetStateOpt)}/{LabelOf(targetStatusOpt)}'.",
                        new
                        {
                            status = "not_executed",
                            dryRun = true,
                            table = logicalName,
                            recordId,
                            enforceStateTransitions = enforceTransitions,
                            current = new { state = currentStateVal, stateLabel = LabelOf(currentStateOpt), status = currentStatusVal, statusLabel = LabelOf(currentStatusOpt) },
                            requested = new { state = targetStateVal, stateLabel = LabelOf(targetStateOpt), status = targetStatusVal, statusLabel = LabelOf(targetStatusOpt) },
                            allowedTransitions = allowedTransitions.Length > 0 ? allowedTransitions : null
                        });
                }

                var updateEntity = new Entity(logicalName, recordId)
                {
                    ["statecode"] = new OptionSetValue(targetStateVal),
                    ["statuscode"] = new OptionSetValue(targetStatusVal)
                };

                if (bypassCustomLogic)
                {
                    var req = new UpdateRequest { Target = updateEntity };
                    req.Parameters["BypassCustomPluginExecution"] = true;
                    DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, req);
                }
                else
                {
                    DataverseMutationExecutor.Update(conn.Context, conn.OrgService, updateEntity);
                }

                return McpToolResults.Success(
                    $"Updated '{logicalName}' ({recordId:D}) state to '{LabelOf(targetStateOpt)}' ({targetStateVal}) / status '{LabelOf(targetStatusOpt)}' ({targetStatusVal}).",
                    new
                    {
                        status = "updated",
                        table = logicalName,
                        recordId,
                        previous = new { state = currentStateVal, stateLabel = LabelOf(currentStateOpt), status = currentStatusVal, statusLabel = LabelOf(currentStatusOpt) },
                        current = new { state = targetStateVal, stateLabel = LabelOf(targetStateOpt), status = targetStatusVal, statusLabel = LabelOf(targetStatusOpt) },
                        enforceStateTransitions = enforceTransitions
                    });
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

        internal static List<int> ParseAllowedTransitions(string? transitionDataXml)
        {
            var ids = new List<int>();
            if (string.IsNullOrWhiteSpace(transitionDataXml)) return ids;
            try
            {
                var doc = XDocument.Parse(transitionDataXml);
                foreach (var el in doc.Descendants().Where(e => string.Equals(e.Name.LocalName, "allowedtransition", StringComparison.OrdinalIgnoreCase)))
                {
                    var toAttr = el.Attributes().FirstOrDefault(a => string.Equals(a.Name.LocalName, "tostatusid", StringComparison.OrdinalIgnoreCase))?.Value;
                    if (int.TryParse(toAttr, out var toId) && !ids.Contains(toId))
                        ids.Add(toId);
                }
            }
            catch
            {
                // Ignore malformed TransitionData XML
            }
            return ids;
        }

        private static StateOptionMetadata? ResolveStateOption(List<StateOptionMetadata> options, JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var intVal))
                return options.FirstOrDefault(o => o.Value == intVal);
            if (el.ValueKind == JsonValueKind.String)
            {
                var text = el.GetString()?.Trim() ?? "";
                if (int.TryParse(text, out var parsed))
                    return options.FirstOrDefault(o => o.Value == parsed);
                return options.FirstOrDefault(o =>
                    string.Equals(LabelOf(o), text, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(o.InvariantName, text, StringComparison.OrdinalIgnoreCase));
            }
            return null;
        }

        private static StatusOptionMetadata? ResolveStatusOption(List<StatusOptionMetadata> options, JsonElement el, int? preferredState)
        {
            var scoped = preferredState.HasValue ? options.Where(o => o.State == preferredState.Value).ToList() : options;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var intVal))
                return scoped.FirstOrDefault(o => o.Value == intVal) ?? options.FirstOrDefault(o => o.Value == intVal);
            if (el.ValueKind == JsonValueKind.String)
            {
                var text = el.GetString()?.Trim() ?? "";
                if (int.TryParse(text, out var parsed))
                    return scoped.FirstOrDefault(o => o.Value == parsed) ?? options.FirstOrDefault(o => o.Value == parsed);
                return scoped.FirstOrDefault(o => string.Equals(LabelOf(o), text, StringComparison.OrdinalIgnoreCase))
                       ?? options.FirstOrDefault(o => string.Equals(LabelOf(o), text, StringComparison.OrdinalIgnoreCase));
            }
            return null;
        }

        private static string LabelOf(OptionMetadata? opt) =>
            opt?.Label?.UserLocalizedLabel?.Label
            ?? opt?.Label?.LocalizedLabels?.FirstOrDefault()?.Label
            ?? opt?.Value?.ToString()
            ?? "";

        private static string FormatElement(JsonElement el) =>
            el.ValueKind == JsonValueKind.String ? el.GetString() ?? "" : el.ToString();
    }
}
