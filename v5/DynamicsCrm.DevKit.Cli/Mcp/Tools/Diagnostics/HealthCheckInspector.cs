#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics
{
    internal static class HealthCheckInspector
    {
        private static readonly string[] AllChecks =
        [
            "active_layers", "missing_dependencies", "plugin_filtering", "env_vars", "audit_summary"
        ];

        private sealed record HealthFinding(
            string Check,
            string Severity,
            string Title,
            string Detail,
            object? Metadata = null);

        internal static CallToolResult Inspect(
            IOrganizationService orgService,
            McpPayload options,
            CancellationToken cancellationToken)
        {
            var includeFindings = options.GetBool("include_findings", true);
            try
            {
                var solutionInput = options.GetString("solution_name").Trim();
                var severityFilter = options.GetString("severity_filter", "all").Trim().ToLowerInvariant();
                if (severityFilter is not ("all" or "warning" or "error"))
                    return McpToolResults.Error(
                        $"Invalid options.severity_filter '{severityFilter}'.",
                        "Valid values: 'all' (default), 'warning', 'error'.");

                var requestedChecks = options.GetStringArray("checks");
                var activeChecks = requestedChecks is { Length: > 0 }
                    ? requestedChecks.Select(c => c.Trim().ToLowerInvariant()).Where(c => c.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase)
                    : AllChecks.ToHashSet(StringComparer.OrdinalIgnoreCase);

                var invalidChecks = activeChecks.Except(AllChecks, StringComparer.OrdinalIgnoreCase).ToArray();
                if (invalidChecks.Length > 0)
                    return McpToolResults.Error(
                        $"Unknown health check(s): {string.Join(", ", invalidChecks)}.",
                        $"Valid checks: {string.Join(", ", AllChecks)}.");

                Entity? solution = null;
                string? solutionUniqueName = null;
                if (!string.IsNullOrWhiteSpace(solutionInput))
                {
                    solution = FindSolution(orgService, solutionInput);
                    if (solution == null)
                        return McpToolResults.Error(
                            $"Solution '{solutionInput}' was not found.",
                            "Use manage_admin(resource='solution', action='list') to find available solutions.");
                    solutionUniqueName = solution.GetAttributeValue<string>("uniquename");
                }

                var findings = new List<HealthFinding>();
                var skipped = new List<string>();
                var reporter = McpProgressContext.Current;
                var totalChecks = Math.Max(1, activeChecks.Count);
                var completedChecks = 0;

                if (activeChecks.Contains("active_layers"))
                {
                    var sliceStart = (completedChecks * 100.0) / totalChecks;
                    var sliceEnd = ((completedChecks + 1) * 100.0) / totalChecks;
                    if (solution != null)
                        CheckActiveLayers(orgService, solution, findings, skipped, cancellationToken, reporter.CreateSubScope(sliceStart, sliceEnd, 100));
                    else
                        skipped.Add("active_layers requires options.solution_name.");
                    completedChecks++;
                }

                if (activeChecks.Contains("missing_dependencies"))
                {
                    reporter.Report((completedChecks * 100.0) / totalChecks, 100, "Health check: inspecting missing dependencies...", force: true);
                    if (!string.IsNullOrWhiteSpace(solutionUniqueName))
                        CheckMissingDependencies(orgService, solutionUniqueName!, findings, skipped);
                    else
                        skipped.Add("missing_dependencies requires options.solution_name.");
                    completedChecks++;
                }

                if (activeChecks.Contains("plugin_filtering"))
                {
                    reporter.Report((completedChecks * 100.0) / totalChecks, 100, "Health check: auditing unfiltered Update plugin steps...", force: true);
                    CheckUnfilteredUpdatePlugins(orgService, findings, skipped);
                    completedChecks++;
                }

                if (activeChecks.Contains("env_vars"))
                {
                    reporter.Report((completedChecks * 100.0) / totalChecks, 100, "Health check: inspecting environment variables...", force: true);
                    CheckEnvironmentVariables(orgService, findings, skipped);
                    completedChecks++;
                }

                if (activeChecks.Contains("audit_summary"))
                {
                    reporter.Report((completedChecks * 100.0) / totalChecks, 100, "Health check: summarizing audit & recent plugin traces...", force: true);
                    CheckAuditAndRecentTraces(orgService, findings, skipped);
                    completedChecks++;
                }

                reporter.Report(100, 100, $"Health check completed ({activeChecks.Count} check(s)).", force: true);

                var filtered = findings.Where(f => severityFilter switch
                {
                    "error" => f.Severity == "error",
                    "warning" => f.Severity is "warning" or "error",
                    _ => true
                }).ToList();

                var errorCount = findings.Count(f => f.Severity == "error");
                var warningCount = findings.Count(f => f.Severity == "warning");
                var infoCount = findings.Count(f => f.Severity == "info");
                var healthStatus = errorCount > 0 ? "critical" : (warningCount > 0 ? "warnings" : "healthy");

                var scopeText = solutionUniqueName != null ? $"solution '{solutionUniqueName}'" : "organization";
                var executedCount = Math.Max(0, activeChecks.Count - skipped.Count);
                var skippedSuffix = skipped.Count > 0 ? $", skipped={skipped.Count}" : "";
                var summary = $"Health check for {scopeText}: status={healthStatus} " +
                              $"(errors={errorCount}, warnings={warningCount}, info={infoCount}, checksRun={executedCount}{skippedSuffix}).";

                if (!includeFindings) summary += " Findings omitted (include_findings=false).";

                var recommendations = new Dictionary<string, string>(StringComparer.Ordinal);
                if (includeFindings && filtered.Any(f => f.Check == "plugin_filtering"))
                    recommendations["plugin_filtering"] = "Set filteringattributes on active Update plugin steps to avoid firing on every column update. Use inspect_metadata(resource='tables', name='<entity>', detail_level='full') for formulaDependencies if targeting calculated/rollup/Power Fx fields.";

                return McpToolResults.Success(summary, new
                {
                    scope = solutionUniqueName != null ? "solution" : "organization",
                    solutionName = solutionUniqueName,
                    healthStatus,
                    counts = new { errors = errorCount, warnings = warningCount, info = infoCount, total = findings.Count },
                    checksRun = activeChecks.OrderBy(c => c).ToArray(),
                    severityFilter,
                    recommendations = recommendations.Count > 0 ? recommendations : null,
                    findings = !includeFindings ? null : filtered.Select(f => new
                    {
                        check = f.Check,
                        severity = f.Severity,
                        title = f.Title,
                        detail = f.Detail,
                        metadata = f.Metadata
                    }).ToArray(),
                    skipped = skipped.Count > 0 ? skipped : null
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

        private static void CheckActiveLayers(
            IOrganizationService orgService,
            Entity solution,
            List<HealthFinding> findings,
            List<string> skipped,
            CancellationToken cancellationToken,
            McpProgressSubScope? progressScope = null)
        {
            try
            {
                var isManaged = solution.GetAttributeValue<bool?>("ismanaged") ?? false;
                var compQuery = new QueryExpression("solutioncomponent")
                {
                    ColumnSet = new ColumnSet("componenttype", "objectid"),
                    TopCount = 100
                };
                compQuery.Criteria.AddCondition("solutionid", ConditionOperator.Equal, solution.Id);
                var comps = ((IEnumerable<Entity>?)orgService.RetrieveMultiple(compQuery)?.Entities ?? Array.Empty<Entity>()).ToList();

                progressScope?.ReportStep(0, comps.Count, $"Health check: scanning active layers on {comps.Count} component(s)...", force: true);
                var checkedCount = 0;
                foreach (var comp in comps)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var type = comp.GetAttributeValue<OptionSetValue>("componenttype")?.Value ?? 0;
                    var objId = comp.GetAttributeValue<Guid?>("objectid") ?? Guid.Empty;
                    checkedCount++;
                    if (type <= 0 || objId == Guid.Empty) continue;

                    try
                    {
                        var layerName = SolutionLayerInspector.GetLayerComponentName(orgService, type);
                        var layers = SolutionLayerInspector.ReadLayers(orgService, layerName, objId, cancellationToken);
                        if (layers.Any(l => string.Equals(l.GetAttributeValue<string>("msdyn_solutionname"), "Active", StringComparison.OrdinalIgnoreCase)))
                        {
                            var typeName = SolutionComponentDefinitions.FixedTypeNames.GetValueOrDefault(type) ?? $"Type {type}";
                            findings.Add(new HealthFinding(
                                "active_layers",
                                isManaged ? "error" : "warning",
                                $"Active unmanaged layer on {typeName}",
                                $"Component {objId:D} (type {type}) has an Active unmanaged layer that can override managed updates.",
                                new { componentType = type, componentTypeName = typeName, objectId = objId }));
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        skipped.Add($"active_layers skipped for {objId:D}: {ex.Message}");
                        break;
                    }
                    progressScope?.ReportStep(checkedCount, comps.Count, $"Health check: scanned active layers {checkedCount}/{comps.Count}...");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                skipped.Add($"active_layers skipped: {ex.Message}");
            }
        }

        private static void CheckMissingDependencies(
            IOrganizationService orgService,
            string solutionUniqueName,
            List<HealthFinding> findings,
            List<string> skipped)
        {
            try
            {
                var resp = (RetrieveMissingDependenciesResponse)orgService.Execute(new RetrieveMissingDependenciesRequest
                {
                    SolutionUniqueName = solutionUniqueName
                });
                var rows = ((IEnumerable<Entity>?)resp.EntityCollection?.Entities ?? Array.Empty<Entity>()).Take(50).ToList();
                var resolved = MissingDependencyResolver.Resolve(orgService, rows);
                foreach (var row in rows)
                {
                    var reqType = row.GetAttributeValue<OptionSetValue>("requiredcomponenttype")?.Value;
                    var reqId = row.GetAttributeValue<Guid?>("requiredcomponentobjectid");
                    var reqInfo = resolved.GetComponent(reqType, reqId);
                    var reqTypeName = resolved.ResolveTypeName(row, "requiredcomponenttype", reqType);
                    var reqDisplayName = reqInfo?.DisplayName;
                    var reqSchema = NullIfWhiteSpace(row.GetAttributeValue<string>("requiredcomponentschemaname")) ?? reqInfo?.SchemaName;

                    var depType = row.GetAttributeValue<OptionSetValue>("dependentcomponenttype")?.Value;
                    var depId = row.GetAttributeValue<Guid?>("dependentcomponentobjectid");
                    var depInfo = resolved.GetComponent(depType, depId);
                    var depTypeName = resolved.ResolveTypeName(row, "dependentcomponenttype", depType);
                    var depDisplayName = depInfo?.DisplayName;
                    var depSchema = NullIfWhiteSpace(row.GetAttributeValue<string>("dependentcomponentschemaname")) ?? depInfo?.SchemaName;

                    var isManaged = reqInfo?.IsManaged ?? resolved.GetBaseSolutionManaged(row, "requiredcomponentbasesolutionid");

                    var reqLabel = FormatComponentLabel(reqDisplayName, reqSchema, reqId?.ToString("D") ?? "unknown");
                    var depLabel = FormatComponentLabel(depDisplayName, depSchema, depId?.ToString("D") ?? "solution component");
                    var typeLabel = reqTypeName != null ? $"{reqTypeName} ({reqType})" : $"type {reqType}";
                    var managedSuffix = isManaged.HasValue ? (isManaged.Value ? ", managed" : ", unmanaged") : "";

                    findings.Add(new HealthFinding(
                        "missing_dependencies",
                        "error",
                        $"Missing dependency: {reqLabel}",
                        $"Required by '{depLabel}' ({typeLabel}{managedSuffix}).",
                        new
                        {
                            requiredComponentType = reqType,
                            requiredComponentTypeName = reqTypeName,
                            requiredObjectId = reqId,
                            requiredDisplayName = reqDisplayName,
                            requiredSchemaName = reqSchema,
                            dependentComponentType = depType,
                            dependentComponentTypeName = depTypeName,
                            dependentObjectId = depId,
                            dependentDisplayName = depDisplayName,
                            dependentSchemaName = depSchema,
                            isManaged
                        }));
                }
            }
            catch (Exception ex)
            {
                skipped.Add($"missing_dependencies skipped: {ex.Message}");
            }
        }

        private static void CheckUnfilteredUpdatePlugins(
            IOrganizationService orgService,
            List<HealthFinding> findings,
            List<string> skipped)
        {
            try
            {
                var query = new QueryExpression("sdkmessageprocessingstep")
                {
                    ColumnSet = new ColumnSet("sdkmessageprocessingstepid", "name", "filteringattributes", "stage", "mode"),
                    TopCount = 200
                };
                query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0); // Enabled
                query.Criteria.AddCondition("ishidden", ConditionOperator.Equal, false);

                var msgLink = query.AddLink("sdkmessage", "sdkmessageid", "sdkmessageid");
                msgLink.EntityAlias = "msg";
                msgLink.Columns = new ColumnSet("name");
                msgLink.LinkCriteria.AddCondition("name", ConditionOperator.Equal, "Update");

                var filterLink = query.AddLink("sdkmessagefilter", "sdkmessagefilterid", "sdkmessagefilterid", JoinOperator.LeftOuter);
                filterLink.EntityAlias = "flt";
                filterLink.Columns = new ColumnSet("primaryobjecttypecode");

                var steps = (IEnumerable<Entity>?)orgService.RetrieveMultiple(query)?.Entities ?? Array.Empty<Entity>();
                foreach (var step in steps)
                {
                    var filtering = step.GetAttributeValue<string>("filteringattributes");
                    if (!string.IsNullOrWhiteSpace(filtering)) continue;

                    var entityCode = step.GetAttributeValue<AliasedValue>("flt.primaryobjecttypecode")?.Value?.ToString();
                    var stepName = step.GetAttributeValue<string>("name") ?? step.Id.ToString("D");
                    findings.Add(new HealthFinding(
                        "plugin_filtering",
                        "warning",
                        $"Unfiltered Update plugin step: {stepName}",
                        $"Active Update step on '{entityCode ?? "unknown"}' has empty filteringattributes.",
                        new { stepId = step.Id, stepName, entity = entityCode }));
                }
            }
            catch (Exception ex)
            {
                skipped.Add($"plugin_filtering skipped: {ex.Message}");
            }
        }

        private static void CheckEnvironmentVariables(
            IOrganizationService orgService,
            List<HealthFinding> findings,
            List<string> skipped)
        {
            try
            {
                var defQuery = new QueryExpression("environmentvariabledefinition")
                {
                    ColumnSet = new ColumnSet("environmentvariabledefinitionid", "schemaname", "displayname", "defaultvalue", "secretstore", "isrequired"),
                    TopCount = 500
                };
                var defs = (IEnumerable<Entity>?)orgService.RetrieveMultiple(defQuery)?.Entities ?? Array.Empty<Entity>();

                var valQuery = new QueryExpression("environmentvariablevalue")
                {
                    ColumnSet = new ColumnSet("environmentvariabledefinitionid", "value"),
                    TopCount = 500
                };
                var vals = (IEnumerable<Entity>?)orgService.RetrieveMultiple(valQuery)?.Entities ?? Array.Empty<Entity>();
                var nonEmptyValIds = vals
                    .Where(v => !string.IsNullOrWhiteSpace(v.GetAttributeValue<string>("value")))
                    .Select(v => v.GetAttributeValue<EntityReference>("environmentvariabledefinitionid")?.Id ?? Guid.Empty)
                    .Where(id => id != Guid.Empty)
                    .ToHashSet();

                foreach (var d in defs)
                {
                    if (d.GetAttributeValue<OptionSetValue>("secretstore") != null) continue;
                    var hasDefault = !string.IsNullOrWhiteSpace(d.GetAttributeValue<string>("defaultvalue"));
                    var hasCurrent = nonEmptyValIds.Contains(d.Id);
                    if (!hasDefault && !hasCurrent)
                    {
                        var schema = d.GetAttributeValue<string>("schemaname") ?? d.Id.ToString("D");
                        var isRequired = d.GetAttributeValue<bool?>("isrequired") == true;
                        findings.Add(new HealthFinding(
                            "env_vars",
                            isRequired ? "error" : "warning",
                            isRequired ? $"Required environment variable without value: {schema}" : $"Environment variable without value: {schema}",
                            isRequired
                                ? $"'{d.GetAttributeValue<string>("displayname") ?? schema}' is marked required (isrequired=true) and has neither defaultvalue nor current environmentvariablevalue."
                                : $"'{d.GetAttributeValue<string>("displayname") ?? schema}' has neither defaultvalue nor current environmentvariablevalue.",
                            new { definitionId = d.Id, schemaName = schema, isRequired }));
                    }
                }
            }
            catch (Exception ex)
            {
                skipped.Add($"env_vars skipped: {ex.Message}");
            }
        }

        private static void CheckAuditAndRecentTraces(
            IOrganizationService orgService,
            List<HealthFinding> findings,
            List<string> skipped)
        {
            try
            {
                var orgQuery = new QueryExpression("organization")
                {
                    ColumnSet = new ColumnSet("isauditenabled", "isuseraccessauditenabled"),
                    TopCount = 1
                };
                var org = orgService.RetrieveMultiple(orgQuery)?.Entities?.FirstOrDefault();
                if (org != null)
                {
                    var auditEnabled = org.GetAttributeValue<bool?>("isauditenabled") ?? false;
                    findings.Add(new HealthFinding(
                        "audit_summary",
                        auditEnabled ? "info" : "warning",
                        auditEnabled ? "Organization auditing is enabled" : "Organization auditing is disabled",
                        auditEnabled
                            ? "Dataverse org-level auditing is currently active."
                            : "Organization-level auditing (isauditenabled) is off; no audit history is being recorded.",
                        new { isAuditEnabled = auditEnabled, isUserAccessAuditEnabled = org.GetAttributeValue<bool?>("isuseraccessauditenabled") ?? false }));
                }
            }
            catch (Exception ex)
            {
                skipped.Add($"audit_summary (organization) skipped: {ex.Message}");
            }

            try
            {
                var traceQuery = new QueryExpression("plugintracelog")
                {
                    ColumnSet = new ColumnSet("plugintracelogid", "typename", "exceptiondetails"),
                    TopCount = 50
                };
                traceQuery.Criteria.AddCondition("createdon", ConditionOperator.OnOrAfter, DateTime.UtcNow.AddHours(-24));
                var traces = (IEnumerable<Entity>?)orgService.RetrieveMultiple(traceQuery)?.Entities ?? Array.Empty<Entity>();
                var errorTraces = traces.Where(t => !string.IsNullOrWhiteSpace(t.GetAttributeValue<string>("exceptiondetails"))).ToList();
                if (errorTraces.Count > 0)
                {
                    findings.Add(new HealthFinding(
                        "audit_summary",
                        "warning",
                        $"Recent plugin trace exceptions ({errorTraces.Count} in last 24h)",
                        $"Found {errorTraces.Count} plugin trace log(s) with exceptiondetails in the last 24 hours. Use inspect_diagnostics(resource='plugin_traces') to inspect.",
                        new { errorTraceCount = errorTraces.Count }));
                }
            }
            catch (Exception ex)
            {
                skipped.Add($"audit_summary (plugintracelog) skipped: {ex.Message}");
            }
        }

        private static Entity? FindSolution(IOrganizationService orgService, string name)
        {
            var query = new QueryExpression("solution")
            {
                ColumnSet = new ColumnSet("solutionid", "uniquename", "friendlyname", "ismanaged"),
                TopCount = 5
            };
            var or = new FilterExpression(LogicalOperator.Or);
            or.AddCondition("uniquename", ConditionOperator.Equal, name);
            or.AddCondition("friendlyname", ConditionOperator.Equal, name);
            query.Criteria.AddFilter(or);
            var list = orgService.RetrieveMultiple(query)?.Entities;
            return list?.FirstOrDefault(e => string.Equals(e.GetAttributeValue<string>("uniquename"), name, StringComparison.OrdinalIgnoreCase))
                   ?? list?.FirstOrDefault();
        }

        private static string FormatComponentLabel(string? displayName, string? schemaName, string fallback)
        {
            if (displayName != null && schemaName != null && !string.Equals(displayName, schemaName, StringComparison.OrdinalIgnoreCase))
                return $"{displayName} ({schemaName})";
            return displayName ?? schemaName ?? fallback;
        }

        private static string? NullIfWhiteSpace(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
