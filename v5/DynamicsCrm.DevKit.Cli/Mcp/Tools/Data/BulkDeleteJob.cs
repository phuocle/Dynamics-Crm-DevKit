#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Data
{
    internal static class BulkDeleteJob
    {
        internal static Task<CallToolResult> SubmitAsync(ConnectionBundle connection, McpServer? server,
            string? entityName, string? fetchXml, string? jobName, bool preview, bool sendEmail,
            CancellationToken cancellationToken, bool bypassRecycleBin = false)
            => SubmitAsync(connection, entityName, fetchXml, jobName, preview, sendEmail,
                InteractiveConfirmation.FormHandler(server), cancellationToken, bypassRecycleBin);

        internal static async Task<CallToolResult> SubmitAsync(ConnectionBundle connection,
            string? entityName, string? fetchXml, string? jobName, bool preview, bool sendEmail,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken, bool bypassRecycleBin = false)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("An exact entity_name table logical name is required for a bulk delete job.");

            var logicalName = entityName.Trim();
            if (!string.Equals(logicalName, logicalName.ToLowerInvariant(), StringComparison.Ordinal) ||
                logicalName.Any(character => !(char.IsAsciiLetterOrDigit(character) || character == '_')))
                return McpToolResults.Error("entity_name must be an exact lowercase Dataverse table logical name.");
            if (string.IsNullOrWhiteSpace(jobName) == false && jobName.Trim().Length > 256)
                return McpToolResults.Error("payload.job_name must be 256 characters or fewer.");

            var systemBlock = ProtectedSystemTables.CheckRecordMutation(logicalName, "bulk delete");
            if (systemBlock != null)
                return McpToolResults.Error(systemBlock.Value.Message, systemBlock.Value.Hint);

            var orgService = connection.OrgService;
            var environment = connection.EnvFolderName;
            var environmentHost = connection.ConnectionInfo.ConnectedOrgUri?.Host;
            var isDryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            var previewOnly = preview || isDryRun;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var metadata = ((RetrieveEntityResponse)DataverseMutationExecutor.ExecuteReadOnly(orgService, new RetrieveEntityRequest
                {
                    LogicalName = logicalName,
                    EntityFilters = EntityFilters.Entity | EntityFilters.Relationships,
                    RetrieveAsIfPublished = false
                })).EntityMetadata;
                if (metadata == null || !string.Equals(logicalName, metadata.LogicalName, StringComparison.Ordinal) ||
                    string.IsNullOrEmpty(metadata.PrimaryIdAttribute))
                    return McpToolResults.Error($"No table with exact logical name '{logicalName}' was found.");

                var query = string.IsNullOrWhiteSpace(fetchXml)
                    ? new QueryExpression(logicalName)
                    : ConvertFetchXml(orgService, fetchXml, logicalName);
                var cascadeRelationships = metadata.OneToManyRelationships?
                    .Where(relationship => relationship.CascadeConfiguration?.Delete is CascadeType.Cascade or CascadeType.Active or CascadeType.UserOwned)
                    .Select(relationship => relationship.SchemaName)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .OrderBy(name => name, StringComparer.Ordinal).ToArray() ?? [];

                if (previewOnly)
                {
                    var (estimatedCount, countExceeded5000) = EstimateCount(orgService, logicalName, fetchXml);
                    var samples = ReadSamples(orgService, logicalName, metadata, fetchXml);
                    var details = new
                    {
                        status = "preview", entityName = logicalName, estimatedCount, countExceeded5000,
                        sampleRecords = samples.Select(record => new { id = record.Id, name = record.Name }).ToArray(),
                        cascadeRelationships, confirmationRequired = true, jobName = ResolveJobName(logicalName, jobName),
                        bypassRecycleBin = bypassRecycleBin ? (bool?)true : null
                    };
                    var bypassPreviewNote = bypassRecycleBin
                        ? " PERMANENT DELETE MODE: Recycle Bin will be bypassed (CanRecoverDeletedRecords=false); records cannot be restored."
                        : "";
                    var summary = $"Bulk delete job preview for '{logicalName}': approximately {FormatCount(estimatedCount, countExceeded5000)} record(s) match.{bypassPreviewNote} No job was submitted.";
                    return isDryRun ? McpToolResults.DryRun(summary, details) : McpToolResults.Success(summary, details);
                }

                if (bypassRecycleBin && !RoleGateHelper.IsSystemAdministrator(orgService))
                    return McpToolResults.Error(
                        "System Administrator role is required when payload.bypass_recycle_bin=true.",
                        "Bypassing the Recycle Bin (CanRecoverDeletedRecords=false) permanently destroys matching records without recovery.");

                var (estimate, exceeded5000) = EstimateCount(orgService, logicalName, fetchXml);
                if (estimate == 0 && !exceeded5000)
                {
                    return McpToolResults.Success(
                        $"No records matched bulk delete job for '{logicalName}'. No job was submitted.",
                        new
                        {
                            status = "no_matches",
                            entityName = logicalName,
                            estimatedCount = 0L,
                            countExceeded5000 = false,
                            confirmationRequired = false,
                            executed = false,
                            jobId = (Guid?)null
                        });
                }
                if (askUser == null && !connection.Context.BypassElicitation)
                    return ConfirmationResult("elicitation_unsupported", logicalName, estimate, exceeded5000,
                        "Bulk delete job submission requires MCP Elicitation confirmation, which is not supported by the current MCP client. No job was submitted.",
                        InteractiveConfirmation.UnsupportedDiagnostic());
                if (string.IsNullOrWhiteSpace(environmentHost))
                    return ConfirmationResult("confirmation_unavailable", logicalName, estimate, exceeded5000,
                        "The Dataverse environment host could not be identified for the confirmation request. No job was submitted.");

                var resolvedJobName = ResolveJobName(logicalName, jobName);
                var isFullTable = string.IsNullOrWhiteSpace(fetchXml) || !HasFilterConditions(fetchXml);
                var filterSummary = isFullTable
                    ? "ALL RECORDS IN TABLE (no filter conditions)"
                    : "the supplied FetchXML filter";
                SampleRecord[] confirmSamples = [];
                try { confirmSamples = ReadSamples(orgService, logicalName, metadata, fetchXml); }
                catch { /* best-effort samples */ }
                var sampleLines = confirmSamples.Length == 0
                    ? ""
                    : "\nSample matching records:\n" + string.Join("\n", confirmSamples.Select(s =>
                        string.IsNullOrWhiteSpace(s.Name) ? $"- {s.Id:D}" : $"- {s.Name} ({s.Id:D})"));
                var requires2fa = isFullTable || bypassRecycleBin;
                var fullTableWarning = isFullTable
                    ? $"\nWARNING: This job targets ALL RECORDS in table '{logicalName}'."
                    : "";
                var bypassWarning = bypassRecycleBin
                    ? "\nPERMANENT DELETE: Recycle Bin will be BYPASSED (BulkDeleteOptions.CanRecoverDeletedRecords=false). Deleted records CANNOT be restored."
                    : "";
                var twoFactorPrompt = requires2fa
                    ? $"\nType '{logicalName}' in the confirmation form to confirm."
                    : "";
                var message = $"Submit asynchronous bulk deletion?\nEnvironment: {environment}\nHost: {environmentHost}\nTable: {logicalName}\n" +
                    $"Filter: {filterSummary}\nEstimated matches: {FormatCount(estimate, exceeded5000)}\nJob: {resolvedJobName}\n" +
                    $"Cascade relationships: {(cascadeRelationships.Length == 0 ? "none identified" : string.Join(", ", cascadeRelationships))}." +
                    sampleLines + fullTableWarning + bypassWarning + twoFactorPrompt +
                    "\nDataverse cascade rules and delete plug-ins may affect related records outside the table. This starts a server-side job; confirm only if you intend this deletion.";
                var confirmation = await InteractiveConfirmation.RequestAsync(askUser, message, "confirmDeleteJob",
                    "Submit asynchronous bulk delete job", cancellationToken, connection.Context.BypassElicitation,
                    requiredTextField: requires2fa ? "confirmTableName" : null,
                    requiredTextTitle: requires2fa ? $"Type '{logicalName}' to confirm bulk deletion" : null,
                    expectedTextValue: requires2fa ? logicalName : null).ConfigureAwait(false);
                if (confirmation.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirmation,
                        $"Submitting asynchronous bulk delete job on '{logicalName}'",
                        new
                        {
                            entityName = logicalName,
                            estimatedCount = estimate,
                            countExceeded5000 = exceeded5000,
                            confirmationRequired = true,
                            bypassRecycleBin = bypassRecycleBin ? (bool?)true : null,
                            jobId = (Guid?)null
                        });

                cancellationToken.ThrowIfCancellationRequested();
                Guid jobId;
                if (bypassRecycleBin)
                {
                    if (connection.WebApi == null)
                        return McpToolResults.Error("Bypassing the Recycle Bin on BulkDelete requires a Web API connection.");
                    jobId = ExecuteBulkDeleteWithOptionsViaWebApi(connection, query, resolvedJobName, sendEmail, canRecoverDeletedRecords: false);
                }
                else
                {
                    var response = (BulkDeleteResponse)DataverseMutationExecutor.Execute(connection.Context, orgService, new BulkDeleteRequest
                    {
                        QuerySet = [query],
                        JobName = resolvedJobName,
                        SendEmailNotification = sendEmail,
                        ToRecipients = Array.Empty<Guid>(),
                        CCRecipients = Array.Empty<Guid>(),
                        RecurrencePattern = string.Empty,
                        StartDateTime = DateTime.UtcNow
                    });
                    jobId = response.JobId;
                }
                var submitted = new
                {
                    status = "submitted", jobId, jobName = resolvedJobName,
                    entityName = logicalName, estimatedCount = estimate, confirmationRequired = false,
                    bypassRecycleBin = bypassRecycleBin ? (bool?)true : null
                };
                var modeSummary = bypassRecycleBin ? " (Recycle Bin bypassed: CanRecoverDeletedRecords=false)" : "";
                return McpToolResults.Success($"Submitted asynchronous bulk delete job '{resolvedJobName}' for '{logicalName}'{modeSummary}. Job ID: {jobId:D}.", submitted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static CallToolResult GetStatus(IOrganizationService orgService, string? jobId)
        {
            if (!Guid.TryParse(jobId, out var id) || id == Guid.Empty)
                return McpToolResults.Error("job_id or record_id must be a non-empty asyncoperation GUID.");
            try
            {
                var asyncOperation = orgService.Retrieve("asyncoperation", id,
                    new ColumnSet("statecode", "statuscode", "startedon", "completedon", "message", "errorcode"));
                var query = new QueryExpression("bulkdeleteoperation")
                {
                    ColumnSet = new ColumnSet("asyncoperationid", "name", "statecode", "statuscode", "successcount", "failurecount")
                };
                query.Criteria.AddCondition("asyncoperationid", ConditionOperator.Equal, id);
                var operation = orgService.RetrieveMultiple(query).Entities.FirstOrDefault();
                var statusSource = operation ?? asyncOperation;
                var statusReason = GetFormattedOption(statusSource, "statuscode") ?? GetStatusReason(statusSource.GetAttributeValue<OptionSetValue>("statuscode")?.Value);
                var state = GetFormattedOption(statusSource, "statecode") ?? GetState(statusSource.GetAttributeValue<OptionSetValue>("statecode")?.Value);
                var status = NormalizeStatus(statusReason ?? state);
                var message = asyncOperation.GetAttributeValue<string>("message");
                var errorCode = asyncOperation.GetAttributeValue<int?>("errorcode");
                var errorMessage = !string.IsNullOrWhiteSpace(message) && (errorCode.GetValueOrDefault() != 0 ||
                    string.Equals(statusReason, "Failed", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(statusReason, "Canceled", StringComparison.OrdinalIgnoreCase)) ? message : null;
                var result = new
                {
                    status,
                    statusReason,
                    successCount = operation?.GetAttributeValue<int?>("successcount"),
                    failureCount = operation?.GetAttributeValue<int?>("failurecount"),
                    startedOn = asyncOperation.GetAttributeValue<DateTime?>("startedon"),
                    completedOn = asyncOperation.GetAttributeValue<DateTime?>("completedon"),
                    errorMessage,
                    jobId = id
                };
                return McpToolResults.Success($"Bulk delete job {id:D} status: {status}.", result);
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static bool HasFilterConditions(string fetchXml)
        {
            try
            {
                var doc = System.Xml.Linq.XDocument.Parse(fetchXml);
                return doc.Descendants()
                    .Where(e => string.Equals(e.Name.LocalName, "condition", StringComparison.OrdinalIgnoreCase))
                    .Any(c => !c.Ancestors().Any(a =>
                        string.Equals(a.Name.LocalName, "link-entity", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(a.Attribute("link-type")?.Value?.Trim(), "outer", StringComparison.OrdinalIgnoreCase)));
            }
            catch
            {
                return false;
            }
        }

        private static QueryExpression ConvertFetchXml(IOrganizationService orgService, string fetchXml, string logicalName)
        {
            var response = (FetchXmlToQueryExpressionResponse)DataverseMutationExecutor.ExecuteReadOnly(orgService,
                new FetchXmlToQueryExpressionRequest { FetchXml = fetchXml });
            var query = response.Query ?? throw new InvalidOperationException("FetchXML did not produce a query.");
            if (!string.Equals(query.EntityName, logicalName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"FetchXML targets '{query.EntityName}', but entity_name is '{logicalName}'.");
            return query;
        }

        private static (long? Count, bool Exceeded5000) EstimateCount(IOrganizationService orgService,
            string logicalName, string? fetchXml)
        {
            if (string.IsNullOrWhiteSpace(fetchXml))
            {
                var response = (RetrieveTotalRecordCountResponse)DataverseMutationExecutor.ExecuteReadOnly(orgService,
                    new RetrieveTotalRecordCountRequest { EntityNames = [logicalName] });
                if (!response.EntityRecordCountCollection.TryGetValue(logicalName, out var count))
                    return (null, false);
                if (count > 0)
                    return (count, false);

                // RetrieveTotalRecordCountRequest uses a cached Dataverse statistic that can return 0
                // for recently populated tables; fall back to a live query before reporting no_matches.
                var liveQuery = new QueryExpression(logicalName)
                {
                    ColumnSet = new ColumnSet(false),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 5, ReturnTotalRecordCount = true }
                };
                var liveMatches = orgService.RetrieveMultiple(liveQuery);
                var liveCount = liveMatches.TotalRecordCount > 0
                    ? liveMatches.TotalRecordCount
                    : liveMatches.Entities.Count;
                return (liveCount, liveMatches.TotalRecordCountLimitExceeded);
            }

            var countQuery = ConvertFetchXml(orgService, fetchXml, logicalName);
            countQuery.ColumnSet = new ColumnSet(false);
            countQuery.TopCount = null;
            countQuery.PageInfo = new PagingInfo { PageNumber = 1, Count = 5, ReturnTotalRecordCount = true };
            var matches = orgService.RetrieveMultiple(countQuery);
            return (matches.TotalRecordCount, matches.TotalRecordCountLimitExceeded);
        }

        private static SampleRecord[] ReadSamples(IOrganizationService orgService, string logicalName,
            EntityMetadata metadata, string? fetchXml)
        {
            var sampleQuery = string.IsNullOrWhiteSpace(fetchXml) ? new QueryExpression(logicalName) : ConvertFetchXml(orgService, fetchXml, logicalName);
            sampleQuery.ColumnSet = new ColumnSet(metadata.PrimaryIdAttribute);
            if (!string.IsNullOrWhiteSpace(metadata.PrimaryNameAttribute))
                sampleQuery.ColumnSet.AddColumn(metadata.PrimaryNameAttribute);
            sampleQuery.TopCount = 5;
            sampleQuery.PageInfo = null;
            return orgService.RetrieveMultiple(sampleQuery).Entities.Take(5)
                .Select(entity => new SampleRecord(entity.Id,
                    string.IsNullOrWhiteSpace(metadata.PrimaryNameAttribute) ? null : entity.GetAttributeValue<string>(metadata.PrimaryNameAttribute)))
                .ToArray();
        }

        private static CallToolResult ConfirmationResult(string status, string entityName, long? estimate,
            bool exceeded5000, string message, object? elicitationDetail = null)
        {
            var details = new
            {
                status,
                executed = false,
                reason = "safety_guard_elicitation_unavailable",
                entityName,
                estimatedCount = estimate,
                countExceeded5000 = exceeded5000,
                confirmationRequired = true,
                jobId = (Guid?)null,
                elicitation = elicitationDetail,
                elicitationDetail
            };
            return McpToolResults.Blocked(message, InteractiveConfirmation.AntiWorkaroundHint, details);
        }

        private static string ResolveJobName(string entityName, string? jobName)
            => string.IsNullOrWhiteSpace(jobName)
                ? $"MCP Bulk Delete - {entityName} - {DateTime.UtcNow:yyyyMMdd-HHmmss}"
                : jobName.Trim();

        private static string FormatCount(long? count, bool exceeded5000)
            => count.HasValue ? $"{count.Value}{(exceeded5000 ? "+ (count limit exceeded)" : "")}" : "unknown";

        private static string? GetFormattedOption(Entity entity, string name)
            => entity.FormattedValues.TryGetValue(name, out var formatted) ? formatted : null;

        private static string NormalizeStatus(string? status) => status?.Trim().ToLowerInvariant() switch
        {
            "in progress" or "in_progress" => "in_progress",
            "waiting for resources" or "waiting_for_resources" => "waiting_for_resources",
            "cancelled" or "canceled" => "cancelled",
            "succeeded" or "success" => "succeeded",
            "failed" => "failed",
            "retrying" => "retrying",
            "paused" => "paused",
            "waiting" => "waiting",
            "pausing" => "pausing",
            "canceling" => "canceling",
            "ready" => "ready",
            "suspended" => "suspended",
            "completed" => "completed",
            null or "" => "unknown",
            _ => status.Trim().ToLowerInvariant().Replace(' ', '_')
        };

        private static string? GetState(int? value) => value switch
        {
            0 => "Ready",
            1 => "Suspended",
            2 => "In Progress",
            3 => "Completed",
            _ => null
        };

        private static string? GetStatusReason(int? value) => value switch
        {
            0 => "Waiting For Resources",
            10 => "Waiting",
            11 => "Retrying",
            12 => "Paused",
            20 => "In Progress",
            21 => "Pausing",
            22 => "Canceling",
            30 => "Succeeded",
            31 => "Failed",
            32 => "Canceled",
            _ => null
        };

        private static Guid ExecuteBulkDeleteWithOptionsViaWebApi(
            ConnectionBundle connection, QueryExpression query, string jobName, bool sendEmail, bool canRecoverDeletedRecords)
        {
            var body = new JsonObject
            {
                ["QuerySet"] = new JsonArray(SerializeQueryExpression(query)),
                ["JobName"] = jobName,
                ["SendEmailNotification"] = sendEmail,
                ["ToRecipients"] = new JsonArray(),
                ["CCRecipients"] = new JsonArray(),
                ["RecurrencePattern"] = string.Empty,
                ["StartDateTime"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                ["Options"] = new JsonObject
                {
                    ["CanRecoverDeletedRecords"] = canRecoverDeletedRecords
                }
            };
            var headers = new Dictionary<string, List<string>>
            {
                ["Accept"] = ["application/json"],
                ["OData-MaxVersion"] = ["4.0"],
                ["OData-Version"] = ["4.0"]
            };
            using var resp = DataverseWebApiMutationExecutor.Execute(
                connection.Context,
                connection.WebApi!,
                HttpMethod.Post,
                "BulkDelete",
                body.ToJsonString(),
                headers,
                "application/json");
            var responseText = resp.Content != null ? resp.Content.ReadAsStringAsync().GetAwaiter().GetResult() : "";
            var code = (int)resp.StatusCode;
            if (code < 200 || code >= 300)
                throw new InvalidOperationException($"POST /BulkDelete returned HTTP {code}: {responseText}");

            if (!string.IsNullOrWhiteSpace(responseText))
            {
                using var doc = JsonDocument.Parse(responseText);
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "JobId", StringComparison.OrdinalIgnoreCase)
                        && prop.Value.ValueKind == JsonValueKind.String
                        && Guid.TryParse(prop.Value.GetString(), out var parsedId))
                    {
                        return parsedId;
                    }
                }
            }
            return Guid.Empty;
        }

        private static JsonObject SerializeQueryExpression(QueryExpression query)
        {
            var obj = new JsonObject
            {
                ["@odata.type"] = "Microsoft.Dynamics.CRM.QueryExpression",
                ["EntityName"] = query.EntityName,
                ["ColumnSet"] = new JsonObject { ["AllColumns"] = true }
            };
            if (query.Criteria != null && (query.Criteria.Conditions.Count > 0 || query.Criteria.Filters.Count > 0))
                obj["Criteria"] = SerializeFilterExpression(query.Criteria);
            if (query.LinkEntities != null && query.LinkEntities.Count > 0)
            {
                var links = new JsonArray();
                foreach (var link in query.LinkEntities)
                    links.Add(SerializeLinkEntity(link));
                obj["LinkEntities"] = links;
            }
            return obj;
        }

        private static JsonObject SerializeFilterExpression(FilterExpression filter)
        {
            var obj = new JsonObject
            {
                ["FilterOperator"] = filter.FilterOperator.ToString()
            };
            if (filter.Conditions != null && filter.Conditions.Count > 0)
            {
                var conds = new JsonArray();
                foreach (var cond in filter.Conditions)
                {
                    var condObj = new JsonObject
                    {
                        ["AttributeName"] = cond.AttributeName,
                        ["Operator"] = cond.Operator.ToString()
                    };
                    if (!string.IsNullOrWhiteSpace(cond.EntityName))
                        condObj["EntityName"] = cond.EntityName;
                    if (cond.Values != null && cond.Values.Count > 0)
                    {
                        var vals = new JsonArray();
                        foreach (var v in cond.Values)
                        {
                            var (typeName, strVal) = FormatConditionValue(v);
                            vals.Add(new JsonObject { ["Type"] = typeName, ["Value"] = strVal });
                        }
                        condObj["Values"] = vals;
                    }
                    conds.Add(condObj);
                }
                obj["Conditions"] = conds;
            }
            if (filter.Filters != null && filter.Filters.Count > 0)
            {
                var nested = new JsonArray();
                foreach (var child in filter.Filters)
                    nested.Add(SerializeFilterExpression(child));
                obj["Filters"] = nested;
            }
            return obj;
        }

        private static JsonObject SerializeLinkEntity(LinkEntity link)
        {
            var obj = new JsonObject
            {
                ["LinkFromEntityName"] = link.LinkFromEntityName,
                ["LinkFromAttributeName"] = link.LinkFromAttributeName,
                ["LinkToEntityName"] = link.LinkToEntityName,
                ["LinkToAttributeName"] = link.LinkToAttributeName,
                ["JoinOperator"] = link.JoinOperator.ToString()
            };
            if (!string.IsNullOrWhiteSpace(link.EntityAlias))
                obj["EntityAlias"] = link.EntityAlias;
            if (link.LinkCriteria != null && (link.LinkCriteria.Conditions.Count > 0 || link.LinkCriteria.Filters.Count > 0))
                obj["LinkCriteria"] = SerializeFilterExpression(link.LinkCriteria);
            if (link.LinkEntities != null && link.LinkEntities.Count > 0)
            {
                var children = new JsonArray();
                foreach (var child in link.LinkEntities)
                    children.Add(SerializeLinkEntity(child));
                obj["LinkEntities"] = children;
            }
            return obj;
        }

        private static (string TypeName, string Value) FormatConditionValue(object? val) => val switch
        {
            null => ("System.String", ""),
            int i => ("System.Int32", i.ToString(CultureInfo.InvariantCulture)),
            long l => ("System.Int64", l.ToString(CultureInfo.InvariantCulture)),
            decimal dec => ("System.Decimal", dec.ToString(CultureInfo.InvariantCulture)),
            double d => ("System.Double", d.ToString(CultureInfo.InvariantCulture)),
            bool b => ("System.Boolean", b ? "true" : "false"),
            Guid g => ("System.Guid", g.ToString("D")),
            DateTime dt => ("System.DateTime", dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)),
            OptionSetValue osv => ("System.Int32", osv.Value.ToString(CultureInfo.InvariantCulture)),
            EntityReference er => ("System.Guid", er.Id.ToString("D")),
            Money m => ("System.Decimal", m.Value.ToString(CultureInfo.InvariantCulture)),
            _ => ("System.String", val.ToString() ?? "")
        };

        private sealed record SampleRecord(Guid Id, string? Name);
    }
}
