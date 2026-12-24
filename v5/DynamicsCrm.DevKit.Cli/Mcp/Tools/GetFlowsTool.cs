using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Text.Json;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class GetFlowsTool : McpToolBase
    {
        internal const int InlineDefinitionByteLimit = 24 * 1024;

        private readonly IOrganizationService _orgService;

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;
        internal string EnvironmentLabel { get; init; }
        internal string WorkspaceFolder { get; init; }
        internal ICloudFlowManagementClient FlowManagementClient { get; init; }

        public GetFlowsTool(IOrganizationService orgService) : this(orgService, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public GetFlowsTool(IOrganizationService orgService, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
        }

        private const int PagingPageSize = 5000;

        private static readonly Dictionary<int, string> FlowSessionStatusMap = new()
        {
            [0] = "NotSpecified",
            [1] = "Paused",
            [2] = "Running",
            [3] = "Waiting",
            [4] = "Succeeded",
            [5] = "Skipped",
            [6] = "Suspended",
            [7] = "Cancelled",
            [8] = "Failed"
        };

        
        [Description(
            "Power Automate cloud flows + run history. Modes: no flow_id = list (filtered); flow_id + action='list' = detail + last 5 runs; flow_id + action='runs' = extended run history. For classic (category=0) workflows use inspect_automation(resource='workflows').\n\n" +

            "WHEN TO USE:\n" +
            "- List flows by name/owner/status\n" +
            "- Inspect a specific flow + recent runs\n" +
            "- Drill into run history with status_filter (debug failures)\n\n" +
            "For cloud-flow list/detail/run modes and filters, read docs://server_logic_guide.\n\n" +
            "RELATED TOOLS:\n" +
            "- inspect_automation(resource='workflows') → classic workflows (category=0)\n" +
            "- inspect_automation(resource='bpfs') → BPF definitions + stages\n" +
            "- inspect_automation(resource='business_rules') → client-side business rules")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            [Description("GUID. Empty = list. Set: action determines detail vs runs.")] string flow_id = "",
            [Description("'list' or 'runs'. 'runs' needs flow_id.")] string action = "list",
            [Description("list only. Name contains.")] string name_filter = "",
            [Description("list only. Owner contains.")] string owner_filter = "",
            [Description("'active' / 'draft' / 'suspended' / 'all'.")] string status = "active",
            [Description("runs only: succeeded/failed/running/cancelled/waiting/paused/skipped/suspended.")] string status_filter = "",
            [Description("runs only. Default 1440 (last 24h). Max 43200.")] int minutes_ago = 1440,
            [Description("1–250.")] int max_records = 50,
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new GetFlowsTool(conn.OrgService);
                return System.Threading.Tasks.Task.FromResult(worker.get_flows(flow_id, action, name_filter, owner_filter, status, status_filter, minutes_ago, max_records));
            }, cancellationToken);
        }

        public CallToolResult get_flows(
            [Description("GUID. Empty = list. Set: action determines detail vs runs.")] string flow_id = "",
            [Description("'list', 'runs', or 'action_io'. 'runs' and 'action_io' need flow_id.")] string action = "list",
            [Description("list only. Name contains.")] string name_filter = "",
            [Description("list only. Owner contains.")] string owner_filter = "",
            [Description("'active' / 'draft' / 'suspended' / 'all'.")] string status = "active",
            [Description("runs only: succeeded/failed/running/cancelled/waiting/paused/skipped/suspended.")] string status_filter = "",
            [Description("runs only. Default 1440 (last 24h). Max 43200.")] int minutes_ago = 1440,
            [Description("1–250.")] int max_records = 50,
            bool include_definition = false,
            string run_id = "",
            string action_name = "")
        {
            try
            {
            var normalizedAction = (action ?? "list").Trim().ToLowerInvariant();
            if (normalizedAction != "list" && normalizedAction != "runs" && normalizedAction != "action_io")
                return Error($"Invalid action '{action?.Trim()}'.",
                    "Use 'list', 'runs', or 'action_io'.");

            if (normalizedAction == "runs" && string.IsNullOrWhiteSpace(flow_id))
                return Error("action='runs' requires flow_id.",
                    "Provide a valid flow GUID as flow_id.");

            if (normalizedAction == "action_io")
            {
                if (include_definition)
                    return Error("options.include_definition=true requires a Cloud Flow definition GUID in id and the default action ('list').");
                return CloudFlowRunControlOperations.GetActionIoAsync(
                    _orgService,
                    flow_id,
                    run_id,
                    action_name,
                    FlowManagementClient).GetAwaiter().GetResult();
            }

            if (include_definition && (normalizedAction != "list" || !Guid.TryParse(flow_id, out var definitionId) || definitionId == Guid.Empty))
                return Error("options.include_definition=true requires a Cloud Flow definition GUID in id and the default action ('list').");

            if (!string.IsNullOrWhiteSpace(status))
            {
                var s = status.Trim().ToLowerInvariant();
                if (s != "active" && s != "draft" && s != "suspended" && s != "all")
                    return Error($"Invalid status '{status.Trim()}'.",
                        "Use 'active', 'draft', 'suspended', or 'all'.");
            }

            if (max_records <= 0) max_records = 50;
            if (max_records > 250) max_records = 250;

            if (minutes_ago <= 0) minutes_ago = 1440;
            if (minutes_ago > 43200) minutes_ago = 43200;

                if (!string.IsNullOrWhiteSpace(flow_id))
                {
                    if (!Guid.TryParse(flow_id.Trim(), out _))
                        return Error($"'{flow_id.Trim()}' is not a valid GUID.",
                            "GUID format: xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx.");

                    if (normalizedAction == "runs")
                    {
                        if (!string.IsNullOrWhiteSpace(status_filter) && !ValidStatusFilters.Contains(status_filter.Trim()))
                            return Error($"Invalid status_filter '{status_filter.Trim()}'.",
                                "Use 'succeeded', 'failed', 'running', 'cancelled', 'waiting', 'paused', 'skipped', or 'suspended'.");
                        return GetRuns(flow_id.Trim(), status_filter, minutes_ago, max_records);
                    }
                    else
                        return GetDetail(flow_id.Trim(), include_definition);
                }
                else
                {
                    return GetList(name_filter, owner_filter, status, max_records);
                }
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private CallToolResult GetList(string nameFilter, string ownerFilter, string status, int maxRecords)
        {
            var filters = new StringBuilder();
            filters.AppendLine("      <condition attribute='category' operator='eq' value='5'/>");
            filters.AppendLine("      <condition attribute='type' operator='eq' value='1'/>");

            var normalizedStatus = (status ?? "active").Trim().ToLowerInvariant();
            if (normalizedStatus == "active")
                filters.AppendLine("      <condition attribute='statecode' operator='eq' value='1'/>");
            else if (normalizedStatus == "draft")
                filters.AppendLine("      <condition attribute='statecode' operator='eq' value='0'/>");
            else if (normalizedStatus == "suspended")
                filters.AppendLine("      <condition attribute='statecode' operator='eq' value='2'/>");

            if (!string.IsNullOrWhiteSpace(nameFilter))
                filters.AppendLine($"      <condition attribute='name' operator='like' value='%{EscapeXml(nameFilter.Trim())}%'/>");

            // Owner is polymorphic (user/team), so apply that filter client-side.
            // Do not cap the server result before filtering or a valid owner match can be lost.
            var topAttribute = string.IsNullOrWhiteSpace(ownerFilter) ? $" top='{maxRecords}'" : "";
            var fetchXml = $@"<fetch{topAttribute}>
  <entity name='workflow'>
    <attribute name='workflowid'/>
    <attribute name='name'/>
    <attribute name='description'/>
    <attribute name='statecode'/>
    <attribute name='statuscode'/>
    <attribute name='ownerid'/>
    <attribute name='ismanaged'/>
    <attribute name='createdon'/>
    <attribute name='modifiedon'/>
    <attribute name='modifiedby'/>
    <attribute name='uniquename'/>
    <filter type='and'>
{filters}    </filter>
    <order attribute='name'/>
  </entity>
</fetch>";

            List<Entity> entities;
            if (!string.IsNullOrWhiteSpace(ownerFilter))
            {
                // A single RetrieveMultiple only returns one page; page through every
                // page so owner matches on later pages are not dropped (false zero).
                var filter = ownerFilter.Trim();
                var matched = new List<Entity>();
                var page = 1;
                string pagingCookie = null;
                while (matched.Count < maxRecords)
                {
                    var pagedFetchXml = FetchXmlPagingHelper.ApplyPaging(fetchXml, page, PagingPageSize, pagingCookie);
                    var pageResult = _orgService.RetrieveMultiple(new FetchExpression(pagedFetchXml));

                    foreach (var e in pageResult.Entities)
                    {
                        var owner = e.GetAttributeValue<EntityReference>("ownerid")?.Name;
                        if (owner != null && owner.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                            matched.Add(e);
                    }

                    if (!pageResult.MoreRecords || pageResult.Entities.Count == 0)
                        break;

                    pagingCookie = pageResult.PagingCookie;
                    page++;
                }
                entities = matched;
            }
            else
            {
                var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
                entities = result.Entities.ToList();
            }

            if (entities.Count == 0)
            {
                return Success("0 cloud flows found.", new GetFlowsResult
                {
                    TotalCount = 0,
                    Action = "list"
                });
            }

            var flows = entities.Select(MapFlowEntry).ToList();

            var statusLabel = normalizedStatus == "all" ? "" : $" {normalizedStatus}";
            var countWord = entities.Count == 1 ? "flow" : "flows";

            var structured = new GetFlowsResult
            {
                TotalCount = flows.Count,
                Action = "list",
                Flows = flows
            };

            return Success($"{entities.Count}{statusLabel} {countWord} found.", structured);
        }

        private CallToolResult GetDetail(string flowId, bool includeDefinition)
        {
            var definitionColumns = includeDefinition ? "<attribute name='clientdata'/><attribute name='clientdataiscompressed'/>" : "";
            var definitionFilter = includeDefinition ? "<condition attribute='type' operator='eq' value='1'/>" : "";
            var fetchXml = $@"<fetch>
  <entity name='workflow'>
    <attribute name='workflowid'/>
    <attribute name='name'/>
    <attribute name='statecode'/>
    <attribute name='ownerid'/>
    <attribute name='ismanaged'/>
    <attribute name='modifiedon'/>
    <attribute name='description'/>
    <attribute name='createdon'/>
    <attribute name='uniquename'/>
    <attribute name='modifiedby'/>
    {definitionColumns}
    <filter>
      <condition attribute='workflowid' operator='eq' value='{EscapeXml(flowId)}'/>
      <condition attribute='category' operator='eq' value='5'/>
      {definitionFilter}
    </filter>
  </entity>
</fetch>";

            var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            if (result.Entities.Count == 0)
                return Error($"Cloud flow '{flowId}' not found (or not a cloud flow).",
                    "Use inspect_automation(resource='flows') without flow_id to list available flows.");
            var entity = result.Entities[0];
            var entry = MapFlowEntry(entity);
            entry.Description = NullIfEmpty(entity.GetAttributeValue<string>("description"));
            entry.CreatedOn = entity.GetAttributeValue<DateTime?>("createdon")?.ToString("yyyy-MM-dd");
            entry.UniqueName = NullIfEmpty(entity.GetAttributeValue<string>("uniquename"));
            entry.ModifiedBy = entity.GetAttributeValue<EntityReference>("modifiedby")?.Name;
            string offloadHint = null;
            if (includeDefinition)
            {
                (entry.DefinitionStatus, entry.Definition) = CloudFlowDefinition.Read(
                    entity.GetAttributeValue<string>("clientdata"), entity.GetAttributeValue<bool>("clientdataiscompressed"));
                if (entry.Definition != null)
                {
                    var defJson = entry.Definition.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
                    if (Encoding.UTF8.GetByteCount(defJson) > InlineDefinitionByteLimit)
                    {
                        var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(WorkspaceFolder, EnvironmentLabel, "flows");
                        var flowGuid = Guid.TryParse(flowId, out var parsedFlowId) ? parsedFlowId : Guid.NewGuid();
                        var filePath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, flowGuid, "definition.json", defJson);
                        entry.DefinitionFilePath = filePath;
                        entry.Definition = null;
                        entry.DefinitionStatus = "offloaded_to_file";
                        offloadHint = McpFileOffloadHint.InspectFile(filePath);
                    }
                }
            }

            // Get last 5 runs
            var runs = GetRecentRuns(flowId, 5);

            var structured = new GetFlowsResult
            {
                TotalCount = 1,
                Action = "detail",
                Flows = [entry],
                Runs = runs.Count > 0 ? runs : null
            };

            var runWord = runs.Count == 1 ? "run" : "runs";
            var summary = offloadHint != null
                ? $"{entry.Name}: detail + {runs.Count} recent {runWord} (large definition written to file)."
                : $"{entry.Name}: detail + {runs.Count} recent {runWord}.";
            return Success(summary, structured, hint: offloadHint);
        }

        private CallToolResult GetRuns(string flowId, string statusFilter, int minutesAgo, int maxRecords)
        {
            var flowName = GetFlowName(flowId);
            if (flowName == null)
                return Error($"Cloud flow '{flowId}' not found (or not a cloud flow).",
                    "Use inspect_automation(resource='flows') without flow_id to list available flows.");

            var fromDate = DateTime.UtcNow.AddMinutes(-minutesAgo).ToString("o");
            var statusCondition = BuildFlowRunStatusFilter(statusFilter);

            var fetchXml = $@"<fetch top='{maxRecords}'>
  <entity name='flowrun'>
    <attribute name='flowrunid'/>
    <attribute name='name'/>
    <attribute name='starttime'/>
    <attribute name='endtime'/>
    <attribute name='status'/>
    <attribute name='errorcode'/>
    <attribute name='errormessage'/>
    <attribute name='duration'/>
    <attribute name='triggertype'/>
    <filter type='and'>
      <condition attribute='workflow' operator='eq' value='{EscapeXml(flowId)}'/>
      <condition attribute='starttime' operator='ge' value='{fromDate}'/>
      {statusCondition}
    </filter>
    <order attribute='starttime' descending='true'/>
  </entity>
</fetch>";

            var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            var runs = result.Entities.Select(MapFlowRunEntry).ToList();

            var summary = new FlowRunSummary
            {
                Succeeded = runs.Count(r => string.Equals(r.Status, "Succeeded", StringComparison.OrdinalIgnoreCase)),
                Failed = runs.Count(r => string.Equals(r.Status, "Failed", StringComparison.OrdinalIgnoreCase)),
                Running = runs.Count(r => string.Equals(r.Status, "Running", StringComparison.OrdinalIgnoreCase)),
                Cancelled = runs.Count(r => string.Equals(r.Status, "Cancelled", StringComparison.OrdinalIgnoreCase)),
                Waiting = runs.Count(r => string.Equals(r.Status, "Waiting", StringComparison.OrdinalIgnoreCase)),
                Paused = runs.Count(r => string.Equals(r.Status, "Paused", StringComparison.OrdinalIgnoreCase)),
                Skipped = runs.Count(r => string.Equals(r.Status, "Skipped", StringComparison.OrdinalIgnoreCase)),
                Suspended = runs.Count(r => string.Equals(r.Status, "Suspended", StringComparison.OrdinalIgnoreCase)),
                NotSpecified = runs.Count(r => string.Equals(r.Status, "NotSpecified", StringComparison.OrdinalIgnoreCase))
            };

            var timeLabel = minutesAgo switch
            {
                <= 60 => $"last {minutesAgo}m",
                <= 1440 => $"last {minutesAgo / 60}h",
                _ => $"last {minutesAgo / 1440}d"
            };

            var runHistoryNote = runs.Count == 0
                ? $"Queried 'flowrun' (UTC window from {fromDate}). An empty result does not prove the cloud flow never ran: check flow_run_ttl_seconds retention, read permissions (prvReadflowrun), and sync delay; desktop flows use 'flowsession' and are not merged."
                : $"Queried 'flowrun' (UTC window from {fromDate}).";

            var structured = new GetFlowsResult
            {
                TotalCount = runs.Count,
                Action = "runs",
                Runs = runs.Count > 0 ? runs : null,
                RunSummary = summary,
                SourceEntity = "flowrun",
                RunHistoryNote = runHistoryNote
            };

            var runWord = runs.Count == 1 ? "run" : "runs";
            return Success($"{flowName} ({timeLabel}): {runs.Count} {runWord}.", structured);
        }

        private List<FlowRunEntry> GetRecentRuns(string flowId, int count)
        {
            var fetchXml = $@"<fetch top='{count}'>
  <entity name='flowrun'>
    <attribute name='flowrunid'/>
    <attribute name='name'/>
    <attribute name='starttime'/>
    <attribute name='endtime'/>
    <attribute name='status'/>
    <attribute name='errorcode'/>
    <attribute name='errormessage'/>
    <attribute name='duration'/>
    <attribute name='triggertype'/>
    <filter>
      <condition attribute='workflow' operator='eq' value='{EscapeXml(flowId)}'/>
    </filter>
    <order attribute='starttime' descending='true'/>
  </entity>
</fetch>";

            var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            return result.Entities.Select(MapFlowRunEntry).ToList();
        }

        private string GetFlowName(string flowId)
        {
            var fetchXml = $@"<fetch>
  <entity name='workflow'>
    <attribute name='name'/>
    <filter>
      <condition attribute='workflowid' operator='eq' value='{EscapeXml(flowId)}'/>
      <condition attribute='category' operator='eq' value='5'/>
    </filter>
  </entity>
</fetch>";

            var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            return result.Entities.Count > 0
                ? result.Entities[0].GetAttributeValue<string>("name")
                : null;
        }

        private static CloudFlowEntry MapFlowEntry(Entity e)
        {
            var stateValue = e.GetAttributeValue<OptionSetValue>("statecode")?.Value;

            return new CloudFlowEntry
            {
                WorkflowId = e.Id.ToString(),
                Name = e.GetAttributeValue<string>("name") ?? "",
                Status = stateValue switch
                {
                    0 => "Draft",
                    1 => "Active",
                    2 => "Suspended",
                    _ => "Unknown"
                },
                Owner = e.GetAttributeValue<EntityReference>("ownerid")?.Name,
                IsManaged = e.GetAttributeValue<bool>("ismanaged"),
                ModifiedOn = e.GetAttributeValue<DateTime?>("modifiedon")?.ToString("yyyy-MM-dd")
            };
        }

        private static FlowRunEntry MapFlowRunEntry(Entity e)
        {
            var startedOn = e.GetAttributeValue<DateTime?>("starttime");
            var completedOn = e.GetAttributeValue<DateTime?>("endtime");
            var status = NullIfEmpty(e.GetAttributeValue<string>("status")) ?? "NotSpecified";
            var durationMs = e.GetAttributeValue<long?>("duration");
            var durationText = durationMs.HasValue
                ? FormatDurationMs(durationMs.Value)
                : FormatDuration(startedOn, completedOn);

            return new FlowRunEntry
            {
                FlowSessionId = e.Id.ToString(),
                RunId = NullIfEmpty(e.GetAttributeValue<string>("name")),
                StartedOn = startedOn?.ToString("yyyy-MM-dd HH:mm:ss"),
                CompletedOn = completedOn?.ToString("yyyy-MM-dd HH:mm:ss"),
                Status = status,
                Duration = durationText,
                ErrorCode = NullIfEmpty(e.GetAttributeValue<string>("errorcode")),
                ErrorMessage = NullIfEmpty(e.GetAttributeValue<string>("errormessage")),
                TriggerType = NullIfEmpty(e.GetAttributeValue<string>("triggertype"))
            };
        }

        private static string FormatDurationMs(long ms)
        {
            if (ms < 1000) return "<1s";
            var ts = TimeSpan.FromMilliseconds(ms);
            if (ts.TotalMinutes < 1) return $"{(int)ts.TotalSeconds}s";
            if (ts.TotalHours < 1) return $"{(int)ts.TotalMinutes}m {ts.Seconds}s";
            return $"{(int)ts.TotalHours}h {ts.Minutes}m";
        }

        private static string BuildFlowRunStatusFilter(string statusFilter)
        {
            if (string.IsNullOrWhiteSpace(statusFilter)) return "";
            var canonical = statusFilter.Trim().ToLowerInvariant() switch
            {
                "succeeded" => "Succeeded",
                "failed" => "Failed",
                "running" => "Running",
                "cancelled" => "Cancelled",
                "waiting" => "Waiting",
                "paused" => "Paused",
                "skipped" => "Skipped",
                "suspended" => "Suspended",
                _ => ""
            };
            return string.IsNullOrEmpty(canonical) ? "" : $"<condition attribute='status' operator='eq' value='{canonical}'/>";
        }

        private static FlowRunEntry MapRunEntry(Entity e)
        {
            var statusValue = e.GetAttributeValue<OptionSetValue>("statuscode")?.Value ?? 0;
            var startedOn = e.GetAttributeValue<DateTime?>("startedon");
            var completedOn = e.GetAttributeValue<DateTime?>("completedon");

            return new FlowRunEntry
            {
                FlowSessionId = e.Id.ToString(),
                StartedOn = startedOn?.ToString("yyyy-MM-dd HH:mm:ss"),
                CompletedOn = completedOn?.ToString("yyyy-MM-dd HH:mm:ss"),
                Status = FlowSessionStatusMap.TryGetValue(statusValue, out var s) ? s : statusValue.ToString(),
                Duration = FormatDuration(startedOn, completedOn),
                ErrorCode = NullIfEmpty(e.GetAttributeValue<string>("errorcode")),
                ErrorMessage = NullIfEmpty(e.GetAttributeValue<string>("errormessage")),
                TriggerType = NullIfEmpty(e.GetAttributeValue<string>("triggertype"))
            };
        }

        private static string FormatDuration(DateTime? started, DateTime? completed)
        {
            if (started == null || completed == null) return null;
            var duration = completed.Value - started.Value;
            if (duration.TotalSeconds < 1) return "<1s";
            if (duration.TotalMinutes < 1) return $"{(int)duration.TotalSeconds}s";
            if (duration.TotalHours < 1) return $"{(int)duration.TotalMinutes}m {duration.Seconds}s";
            return $"{(int)duration.TotalHours}h {duration.Minutes}m";
        }

        private static readonly HashSet<string> ValidStatusFilters = new(StringComparer.OrdinalIgnoreCase)
        {
            "succeeded", "failed", "running", "cancelled", "waiting", "paused", "skipped", "suspended"
        };

        private static string BuildStatusFilter(string statusFilter)
        {
            if (string.IsNullOrWhiteSpace(statusFilter)) return "";
            return statusFilter.Trim().ToLowerInvariant() switch
            {
                "succeeded" => "<condition attribute='statuscode' operator='eq' value='4'/>",
                "failed" => "<condition attribute='statuscode' operator='eq' value='8'/>",
                "running" => "<condition attribute='statuscode' operator='eq' value='2'/>",
                "cancelled" => "<condition attribute='statuscode' operator='eq' value='7'/>",
                "waiting" => "<condition attribute='statuscode' operator='eq' value='3'/>",
                "paused" => "<condition attribute='statuscode' operator='eq' value='1'/>",
                "skipped" => "<condition attribute='statuscode' operator='eq' value='5'/>",
                "suspended" => "<condition attribute='statuscode' operator='eq' value='6'/>",
                _ => ""
            };
        }

        private static string NullIfEmpty(string value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static string EscapeXml(string value) =>
            value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("'", "&apos;").Replace("\"", "&quot;");
    }
}
