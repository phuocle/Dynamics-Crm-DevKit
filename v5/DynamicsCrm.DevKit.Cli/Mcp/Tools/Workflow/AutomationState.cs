#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Globalization;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow
{
    internal static class AutomationState
    {
        private const int Definition = 1;
        private const int Draft = 0;
        private const int Activated = 1;
        private const int Suspended = 2;

        internal static CallToolResult Set(ConnectionBundle connection, string resource, Guid id, string action,
            bool dryRun, CancellationToken cancellationToken)
        {
            var expectedCategory = resource switch
            {
                "workflow" => 0,
                "business_rule" => 2,
                "bpf" => 4,
                "flow" => 5,
                _ => throw new ArgumentOutOfRangeException(nameof(resource))
            };
            var requestedState = action == "activate" ? Activated : Draft;
            var requestedStatus = requestedState == Activated ? 2 : 1;
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var process = orgService.Retrieve("workflow", id,
                    new ColumnSet("name", "category", "type", "ismanaged", "primaryentity", "statecode", "statuscode", "versionnumber"));
                var category = Option(process, "category");
                if (category != expectedCategory)
                    return McpToolResults.Error($"Process '{id:D}' has category {category?.ToString() ?? "unknown"}. '{resource}' requires category {expectedCategory}.");
                if (Option(process, "type") != Definition)
                    return McpToolResults.Error($"Process '{id:D}' must be a definition (type 1).",
                        "Use the definition workflowid for the selected automation.");

                var originalState = Option(process, "statecode");
                var originalStatus = Option(process, "statuscode");
                var name = process.GetAttributeValue<string>("name") ?? id.ToString("D");
                var target = $"{resource} '{name}' ({id:D})";
                object Details(string status, int? state, int? statusCode) => new
                {
                    resource, action, status, id, name, env = connection.EnvFolderName,
                    isManaged = process.GetAttributeValue<bool?>("ismanaged"),
                    primaryEntity = process.GetAttributeValue<string>("primaryentity"),
                    previousState = StateName(originalState), previousStatusCode = originalStatus,
                    requestedState = StateName(requestedState), requestedStatusCode = requestedStatus,
                    currentState = StateName(state), currentStatusCode = statusCode
                };

                if (originalState == Suspended)
                    return McpToolResults.Error($"{target} is suspended. Resolve the suspension in Dataverse first.",
                        details: Details("blocked_suspended", originalState, originalStatus));
                if (originalState is not (Draft or Activated) || originalStatus != originalState + 1)
                    return McpToolResults.Error($"Dataverse returned an unexpected state or status reason for {target}.",
                        details: Details("unexpected_state", originalState, originalStatus));
                if (originalState == requestedState)
                    return McpToolResults.Success($"{target} is already {StateName(requestedState)}.",
                        Details("no_changes", originalState, originalStatus));

                var change = $"{target} from {StateName(originalState)} to {StateName(requestedState)}";
                if (dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun($"Would change {change}.", Details("not_executed", originalState, originalStatus));

                var rowVersion = process.RowVersion ?? process.GetAttributeValue<long?>("versionnumber")?.ToString(CultureInfo.InvariantCulture);
                if (!long.TryParse(rowVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version <= 0)
                    return McpToolResults.Error($"Dataverse did not return a usable row version for {target}.",
                        details: Details("row_version_missing", originalState, originalStatus));

                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Execute(connection.Context, orgService, new UpdateRequest
                {
                    Target = new Entity("workflow", id)
                    {
                        RowVersion = rowVersion,
                        ["statecode"] = new OptionSetValue(requestedState),
                        ["statuscode"] = new OptionSetValue(requestedStatus)
                    },
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                });

                try
                {
                    var after = orgService.Retrieve("workflow", id, new ColumnSet("statecode", "statuscode"));
                    var state = Option(after, "statecode");
                    var statusCode = Option(after, "statuscode");
                    if (state == requestedState && statusCode == requestedStatus)
                        return McpToolResults.Success($"Changed {change} and verified the state.",
                            Details("updated", state, statusCode));
                    return McpToolResults.Partial($"Dataverse accepted the update for {target}. The state or status reason read back differed from the request.",
                        Details("updated_readback_mismatch", state, statusCode));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Partial($"Dataverse accepted the update for {target}. Could not read back the state: {ex.Message}",
                        Details("updated_readback_failed", null, null));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Could not {action} {resource} '{id:D}': {ex.Message}",
                    "Inspect the process and rerun a dry-run before retrying.");
            }
        }

        private static int? Option(Entity row, string attribute) => row.GetAttributeValue<OptionSetValue>(attribute)?.Value;
        private static string? StateName(int? state) => state switch
        {
            Draft => "draft",
            Activated => "active",
            Suspended => "suspended",
            _ => null
        };
    }
}
