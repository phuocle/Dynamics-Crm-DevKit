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
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata
{
    internal static class ImpactAnalysisTool
    {
        internal static CallToolResult Inspect(
            ConnectionBundle conn,
            string? entityName,
            string? columnFilter,
            McpPayload options,
            CancellationToken cancellationToken)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(entityName))
                    return McpToolResults.Error(
                        "name (entity Display Name or logical name) is required for inspect_metadata(resource='impact').",
                        "Pass name='<table_name>' and optionally filter='<column_logical_name>'.");

                var resolvedEntity = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName.Trim(), "inspect_metadata(impact)");
                if (!resolvedEntity.IsSuccess)
                    return McpToolResults.Error(
                        resolvedEntity.Error ?? $"Table '{entityName.Trim()}' was not found.",
                        "Use inspect_metadata(resource='tables') to verify the table name.");

                var logicalName = resolvedEntity.Value.LogicalName;
                var entityResponse = (RetrieveEntityResponse)conn.OrgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = logicalName,
                    EntityFilters = EntityFilters.All,
                    RetrieveAsIfPublished = true
                });
                var entityMeta = entityResponse.EntityMetadata;
                if (entityMeta == null)
                    return McpToolResults.Error($"Could not retrieve full metadata for table '{logicalName}'.");

                AttributeMetadata? targetAttribute = null;
                string? targetColumn = null;
                if (!string.IsNullOrWhiteSpace(columnFilter))
                {
                    var needle = columnFilter.Trim();
                    targetAttribute = entityMeta.Attributes?.FirstOrDefault(a =>
                        string.Equals(a.LogicalName, needle, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(a.SchemaName, needle, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(a.DisplayName?.UserLocalizedLabel?.Label, needle, StringComparison.OrdinalIgnoreCase));

                    if (targetAttribute == null)
                        return McpToolResults.Error(
                            $"Column '{needle}' was not found on table '{logicalName}'.",
                            $"Use inspect_metadata(resource='tables', name='{logicalName}') to list columns.");

                    targetColumn = targetAttribute.LogicalName;
                }

                var includeSdkDeps = options.GetBool("include_sdk_dependencies", true);
                var includeForms = options.GetBool("include_forms", true);
                var includeViews = options.GetBool("include_views", true);
                var includeFormulas = options.GetBool("include_formulas", true);
                var includePlugins = options.GetBool("include_plugins", true);
                var includeWorkflows = options.GetBool("include_workflows", true);
                var maxItems = Math.Clamp(options.GetInt("max_items_per_category", 50), 1, 200);

                var warnings = new List<string>();
                var reporter = McpProgressContext.Current;
                var targetLabel = targetColumn != null ? $"{logicalName}.{targetColumn}" : logicalName;

                reporter.Report(1, 8, $"Impact analysis '{targetLabel}': scanning forms...", force: true);
                var forms = includeForms ? ScanForms(conn.OrgService, logicalName, targetColumn, maxItems, warnings) : new List<object>();

                reporter.Report(2, 8, $"Impact analysis '{targetLabel}': scanning views...", force: true);
                var views = includeViews ? ScanViews(conn.OrgService, logicalName, targetColumn, maxItems, warnings) : new List<object>();

                reporter.Report(3, 8, $"Impact analysis '{targetLabel}': scanning charts...", force: true);
                var charts = includeViews ? ScanCharts(conn.OrgService, logicalName, targetColumn, maxItems, warnings) : new List<object>();

                reporter.Report(4, 8, $"Impact analysis '{targetLabel}': scanning formulas...", force: true);
                var formulas = includeFormulas ? ScanFormulas(entityMeta, targetColumn, maxItems) : new List<object>();

                reporter.Report(5, 8, $"Impact analysis '{targetLabel}': scanning plugin steps...", force: true);
                var plugins = includePlugins ? ScanPlugins(conn.OrgService, logicalName, targetColumn, maxItems, warnings) : new List<object>();

                reporter.Report(6, 8, $"Impact analysis '{targetLabel}': scanning workflows & automations...", force: true);
                var automations = includeWorkflows ? ScanAutomations(conn.OrgService, logicalName, targetColumn, maxItems, warnings) : new List<object>();
                var (relationships, alternateKeys) = ScanSchema(entityMeta, targetColumn, maxItems);

                reporter.Report(7, 8, $"Impact analysis '{targetLabel}': checking SDK dependencies...", force: true);
                var sdkDependencies = new List<object>();
                if (includeSdkDeps)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var componentType = targetAttribute != null ? 2 : 1;
                    var objectId = targetAttribute?.MetadataId ?? entityMeta.MetadataId ?? Guid.Empty;
                    if (objectId != Guid.Empty)
                    {
                        try
                        {
                            var depCollection = DependencyInspector.RetrieveForDelete(conn.OrgService, componentType, objectId);
                            sdkDependencies.AddRange(depCollection.Entities.Take(maxItems).Select(DependencyInspector.Describe));
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            warnings.Add($"SDK dependency check skipped: {ex.Message}");
                        }
                    }
                }
                reporter.Report(8, 8, $"Completed impact analysis for '{targetLabel}'.", force: true);

                var selfFormulaDeps = targetAttribute != null
                    ? FormulaReferenceHelper.ExtractDependencies(logicalName, targetAttribute, entityMeta.Attributes)
                    : null;

                var totalReferences = forms.Count + views.Count + charts.Count + formulas.Count +
                                      plugins.Count + automations.Count + relationships.Count +
                                      alternateKeys.Count + sdkDependencies.Count;

                var riskLevel = ComputeRiskLevel(totalReferences, alternateKeys.Count, relationships.Count, formulas.Count, plugins.Count);

                var scopeLabel = targetColumn != null ? $"{logicalName}.{targetColumn}" : logicalName;
                var summary = $"Impact analysis for '{scopeLabel}': {totalReferences} reference(s) found — risk={riskLevel} " +
                              $"(forms={forms.Count}, views={views.Count}, charts={charts.Count}, formulas={formulas.Count}, " +
                              $"plugins={plugins.Count}, automations={automations.Count}, relationships={relationships.Count}, " +
                              $"keys={alternateKeys.Count}, sdkDependencies={sdkDependencies.Count}).";

                return McpToolResults.Success(summary, new
                {
                    scope = targetColumn != null ? "column" : "table",
                    table = logicalName,
                    tableDisplayName = entityMeta.DisplayName?.UserLocalizedLabel?.Label,
                    column = targetColumn,
                    columnDisplayName = targetAttribute?.DisplayName?.UserLocalizedLabel?.Label,
                    columnType = targetAttribute?.AttributeTypeName?.Value ?? targetAttribute?.AttributeType?.ToString(),
                    selfFormulaDependencies = selfFormulaDeps,
                    riskSummary = new
                    {
                        level = riskLevel,
                        totalReferences,
                        counts = new
                        {
                            forms = forms.Count,
                            views = views.Count,
                            charts = charts.Count,
                            formulas = formulas.Count,
                            plugins = plugins.Count,
                            automations = automations.Count,
                            relationships = relationships.Count,
                            alternateKeys = alternateKeys.Count,
                            sdkDependencies = sdkDependencies.Count
                        }
                    },
                    forms,
                    views,
                    charts,
                    formulas,
                    plugins,
                    automations,
                    schema = new { relationships, alternateKeys },
                    sdkDependencies,
                    warnings = warnings.Count > 0 ? warnings : null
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

        private static string ComputeRiskLevel(int total, int keys, int relationships, int formulas, int plugins)
        {
            if (keys > 0 || total >= 10 || (plugins > 0 && formulas > 0))
                return "high";
            if (total >= 3 || relationships > 0 || plugins > 0 || formulas > 0)
                return "medium";
            return "low";
        }

        private static List<object> ScanForms(
            IOrganizationService orgService,
            string logicalName,
            string? targetColumn,
            int maxItems,
            List<string> warnings)
        {
            var results = new List<object>();
            try
            {
                var query = new QueryExpression("systemform")
                {
                    ColumnSet = new ColumnSet("formid", "name", "type", "formxml", "ismanaged"),
                    TopCount = 200
                };
                query.Criteria.AddCondition("objecttypecode", ConditionOperator.Equal, logicalName);
                var entities = orgService.RetrieveMultiple(query)?.Entities;
                if (entities == null) return results;

                foreach (var form in entities)
                {
                    if (results.Count >= maxItems) break;
                    var formXml = form.GetAttributeValue<string>("formxml");
                    var formType = form.GetAttributeValue<OptionSetValue>("type")?.Value;

                    if (targetColumn == null)
                    {
                        results.Add(new
                        {
                            formId = form.Id,
                            name = form.GetAttributeValue<string>("name"),
                            formType,
                            isManaged = form.GetAttributeValue<bool?>("ismanaged") ?? false
                        });
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(formXml)) continue;
                    var usages = new List<string>();
                    try
                    {
                        var doc = XDocument.Parse(formXml);
                        var hasControl = doc.Descendants("control").Any(c =>
                            string.Equals((string?)c.Attribute("datafieldname"), targetColumn, StringComparison.OrdinalIgnoreCase));
                        if (hasControl) usages.Add("control");

                        var hasEvent = doc.Descendants("event").Any(e =>
                            string.Equals((string?)e.Attribute("attribute"), targetColumn, StringComparison.OrdinalIgnoreCase));
                        if (hasEvent) usages.Add("js_event");
                    }
                    catch
                    {
                        if (ContainsWord(formXml, targetColumn))
                            usages.Add("xml_reference");
                    }

                    if (usages.Count > 0)
                    {
                        results.Add(new
                        {
                            formId = form.Id,
                            name = form.GetAttributeValue<string>("name"),
                            formType,
                            isManaged = form.GetAttributeValue<bool?>("ismanaged") ?? false,
                            usages
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Form scan skipped: {ex.Message}");
            }
            return results;
        }

        private static List<object> ScanViews(
            IOrganizationService orgService,
            string logicalName,
            string? targetColumn,
            int maxItems,
            List<string> warnings)
        {
            var results = new List<object>();
            try
            {
                var query = new QueryExpression("savedquery")
                {
                    ColumnSet = new ColumnSet("savedqueryid", "name", "querytype", "layoutxml", "fetchxml", "ismanaged"),
                    TopCount = 200
                };
                query.Criteria.AddCondition("returnedtypecode", ConditionOperator.Equal, logicalName);
                var entities = orgService.RetrieveMultiple(query)?.Entities;
                if (entities == null) return results;

                foreach (var view in entities)
                {
                    if (results.Count >= maxItems) break;
                    var queryType = view.GetAttributeValue<int?>("querytype");
                    if (targetColumn == null)
                    {
                        results.Add(new
                        {
                            viewId = view.Id,
                            name = view.GetAttributeValue<string>("name"),
                            queryType,
                            isManaged = view.GetAttributeValue<bool?>("ismanaged") ?? false
                        });
                        continue;
                    }

                    var usages = new List<string>();
                    var layoutXml = view.GetAttributeValue<string>("layoutxml");
                    var fetchXml = view.GetAttributeValue<string>("fetchxml");

                    if (!string.IsNullOrWhiteSpace(layoutXml))
                    {
                        try
                        {
                            var doc = XDocument.Parse(layoutXml);
                            if (doc.Descendants("cell").Any(c =>
                                string.Equals((string?)c.Attribute("name"), targetColumn, StringComparison.OrdinalIgnoreCase)))
                                usages.Add("column");
                        }
                        catch
                        {
                            if (ContainsWord(layoutXml, targetColumn)) usages.Add("column");
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(fetchXml))
                    {
                        try
                        {
                            var doc = XDocument.Parse(fetchXml);
                            if (doc.Descendants("condition").Any(c =>
                                string.Equals((string?)c.Attribute("attribute"), targetColumn, StringComparison.OrdinalIgnoreCase)))
                                usages.Add("filter");
                            if (doc.Descendants("order").Any(o =>
                                string.Equals((string?)o.Attribute("attribute"), targetColumn, StringComparison.OrdinalIgnoreCase)))
                                usages.Add("sort");
                        }
                        catch
                        {
                            if (ContainsWord(fetchXml, targetColumn)) usages.Add("fetchxml");
                        }
                    }

                    if (usages.Count > 0)
                    {
                        results.Add(new
                        {
                            viewId = view.Id,
                            name = view.GetAttributeValue<string>("name"),
                            queryType,
                            isManaged = view.GetAttributeValue<bool?>("ismanaged") ?? false,
                            usages
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"View scan skipped: {ex.Message}");
            }
            return results;
        }

        private static List<object> ScanCharts(
            IOrganizationService orgService,
            string logicalName,
            string? targetColumn,
            int maxItems,
            List<string> warnings)
        {
            var results = new List<object>();
            try
            {
                var query = new QueryExpression("savedqueryvisualization")
                {
                    ColumnSet = new ColumnSet("savedqueryvisualizationid", "name", "datadescription", "ismanaged"),
                    TopCount = 100
                };
                query.Criteria.AddCondition("primaryentitytypecode", ConditionOperator.Equal, logicalName);
                var entities = orgService.RetrieveMultiple(query)?.Entities;
                if (entities == null) return results;

                foreach (var chart in entities)
                {
                    if (results.Count >= maxItems) break;
                    var dataDesc = chart.GetAttributeValue<string>("datadescription") ?? "";
                    if (targetColumn == null || ContainsWord(dataDesc, targetColumn))
                    {
                        results.Add(new
                        {
                            chartId = chart.Id,
                            name = chart.GetAttributeValue<string>("name"),
                            isManaged = chart.GetAttributeValue<bool?>("ismanaged") ?? false
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Chart scan skipped: {ex.Message}");
            }
            return results;
        }

        private static List<object> ScanFormulas(EntityMetadata entityMeta, string? targetColumn, int maxItems)
        {
            var results = new List<object>();
            if (entityMeta.Attributes == null) return results;
            var logicalName = entityMeta.LogicalName;

            foreach (var attr in entityMeta.Attributes)
            {
                if (results.Count >= maxItems) break;
                if (attr.SourceType is not (1 or 2 or 3)) continue;

                var deps = FormulaReferenceHelper.ExtractDependencies(logicalName, attr, entityMeta.Attributes);
                if (deps == null) continue;

                if (targetColumn == null)
                {
                    results.Add(new
                    {
                        column = attr.LogicalName,
                        displayName = attr.DisplayName?.UserLocalizedLabel?.Label,
                        formulaKind = attr.SourceType switch { 1 => "calculated", 2 => "rollup", 3 => "powerfx", _ => "unknown" },
                        dependencies = deps
                    });
                    continue;
                }

                var dependsOnTarget = deps.ByTable.Any(t =>
                    string.Equals(t.Table, logicalName, StringComparison.OrdinalIgnoreCase) &&
                    t.Columns.Any(c => string.Equals(c, targetColumn, StringComparison.OrdinalIgnoreCase)));

                if (dependsOnTarget && !string.Equals(attr.LogicalName, targetColumn, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(new
                    {
                        column = attr.LogicalName,
                        displayName = attr.DisplayName?.UserLocalizedLabel?.Label,
                        formulaKind = attr.SourceType switch { 1 => "calculated", 2 => "rollup", 3 => "powerfx", _ => "unknown" },
                        timeDependent = deps.TimeDependent,
                        hasCrossTableDependencies = deps.HasCrossTableDependencies
                    });
                }
            }
            return results;
        }

        private static List<object> ScanPlugins(
            IOrganizationService orgService,
            string logicalName,
            string? targetColumn,
            int maxItems,
            List<string> warnings)
        {
            var results = new List<object>();
            try
            {
                var query = new QueryExpression("sdkmessageprocessingstep")
                {
                    ColumnSet = new ColumnSet("sdkmessageprocessingstepid", "name", "filteringattributes", "stage", "mode", "statecode"),
                    TopCount = 200
                };
                var filterLink = query.AddLink("sdkmessagefilter", "sdkmessagefilterid", "sdkmessagefilterid");
                filterLink.EntityAlias = "filter";
                filterLink.Columns = new ColumnSet("primaryobjecttypecode");
                filterLink.LinkCriteria.AddCondition("primaryobjecttypecode", ConditionOperator.Equal, logicalName);

                var msgLink = query.AddLink("sdkmessage", "sdkmessageid", "sdkmessageid", JoinOperator.LeftOuter);
                msgLink.EntityAlias = "msg";
                msgLink.Columns = new ColumnSet("name");

                var entities = orgService.RetrieveMultiple(query)?.Entities;
                if (entities == null) return results;

                foreach (var step in entities)
                {
                    if (results.Count >= maxItems) break;
                    var filteringRaw = step.GetAttributeValue<string>("filteringattributes") ?? "";
                    var filteringAttrs = filteringRaw
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var messageName = step.GetAttributeValue<AliasedValue>("msg.name")?.Value?.ToString() ?? "";
                    var isUpdate = string.Equals(messageName, "Update", StringComparison.OrdinalIgnoreCase);

                    if (targetColumn != null)
                    {
                        var explicitMatch = filteringAttrs.Any(a => string.Equals(a, targetColumn, StringComparison.OrdinalIgnoreCase));
                        var firesOnAllUpdates = isUpdate && filteringAttrs.Length == 0;
                        if (!explicitMatch && !firesOnAllUpdates) continue;

                        results.Add(new
                        {
                            stepId = step.Id,
                            name = step.GetAttributeValue<string>("name"),
                            message = messageName,
                            stage = step.GetAttributeValue<OptionSetValue>("stage")?.Value,
                            mode = step.GetAttributeValue<OptionSetValue>("mode")?.Value,
                            enabled = (step.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0) == 0,
                            matchType = explicitMatch ? "filtering_attribute" : "unfiltered_update_all_columns"
                        });
                    }
                    else
                    {
                        results.Add(new
                        {
                            stepId = step.Id,
                            name = step.GetAttributeValue<string>("name"),
                            message = messageName,
                            stage = step.GetAttributeValue<OptionSetValue>("stage")?.Value,
                            mode = step.GetAttributeValue<OptionSetValue>("mode")?.Value,
                            enabled = (step.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0) == 0,
                            filteringAttributes = filteringAttrs
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Plugin step scan skipped: {ex.Message}");
            }
            return results;
        }

        private static List<object> ScanAutomations(
            IOrganizationService orgService,
            string logicalName,
            string? targetColumn,
            int maxItems,
            List<string> warnings)
        {
            var results = new List<object>();
            try
            {
                var query = new QueryExpression("workflow")
                {
                    ColumnSet = new ColumnSet("workflowid", "name", "category", "statecode", "triggeronupdateattributelist", "xaml"),
                    TopCount = 200
                };
                query.Criteria.AddCondition("primaryentity", ConditionOperator.Equal, logicalName);
                query.Criteria.AddCondition("type", ConditionOperator.Equal, 1); // Definition
                var entities = orgService.RetrieveMultiple(query)?.Entities;
                if (entities == null) return results;

                foreach (var wf in entities)
                {
                    if (results.Count >= maxItems) break;
                    var category = wf.GetAttributeValue<OptionSetValue>("category")?.Value ?? -1;
                    var categoryName = category switch
                    {
                        0 => "workflow",
                        2 => "business_rule",
                        3 => "action",
                        4 => "bpf",
                        5 => "modern_flow",
                        _ => $"category_{category}"
                    };
                    var triggerList = (wf.GetAttributeValue<string>("triggeronupdateattributelist") ?? "")
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var xaml = wf.GetAttributeValue<string>("xaml") ?? "";

                    if (targetColumn != null)
                    {
                        var usages = new List<string>();
                        if (triggerList.Any(t => string.Equals(t, targetColumn, StringComparison.OrdinalIgnoreCase)))
                            usages.Add("trigger_on_update");
                        if (!string.IsNullOrWhiteSpace(xaml) && ContainsWord(xaml, targetColumn))
                            usages.Add("definition_reference");
                        if (usages.Count == 0) continue;

                        results.Add(new
                        {
                            workflowId = wf.Id,
                            name = wf.GetAttributeValue<string>("name"),
                            category = categoryName,
                            active = (wf.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0) == 1,
                            usages
                        });
                    }
                    else
                    {
                        results.Add(new
                        {
                            workflowId = wf.Id,
                            name = wf.GetAttributeValue<string>("name"),
                            category = categoryName,
                            active = (wf.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0) == 1
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Automation scan skipped: {ex.Message}");
            }
            return results;
        }

        private static (List<object> Relationships, List<object> Keys) ScanSchema(
            EntityMetadata entityMeta,
            string? targetColumn,
            int maxItems)
        {
            var relationships = new List<object>();
            var keys = new List<object>();

            if (entityMeta.ManyToOneRelationships != null)
            {
                foreach (var rel in entityMeta.ManyToOneRelationships)
                {
                    if (relationships.Count >= maxItems) break;
                    if (targetColumn != null && !string.Equals(rel.ReferencingAttribute, targetColumn, StringComparison.OrdinalIgnoreCase))
                        continue;
                    relationships.Add(new
                    {
                        kind = "N:1",
                        schemaName = rel.SchemaName,
                        referencingEntity = rel.ReferencingEntity,
                        referencingAttribute = rel.ReferencingAttribute,
                        referencedEntity = rel.ReferencedEntity,
                        referencedAttribute = rel.ReferencedAttribute
                    });
                }
            }

            if (entityMeta.OneToManyRelationships != null)
            {
                foreach (var rel in entityMeta.OneToManyRelationships)
                {
                    if (relationships.Count >= maxItems) break;
                    if (targetColumn != null && !string.Equals(rel.ReferencedAttribute, targetColumn, StringComparison.OrdinalIgnoreCase))
                        continue;
                    relationships.Add(new
                    {
                        kind = "1:N",
                        schemaName = rel.SchemaName,
                        referencingEntity = rel.ReferencingEntity,
                        referencingAttribute = rel.ReferencingAttribute,
                        referencedEntity = rel.ReferencedEntity,
                        referencedAttribute = rel.ReferencedAttribute
                    });
                }
            }

            if (targetColumn == null && entityMeta.ManyToManyRelationships != null)
            {
                foreach (var rel in entityMeta.ManyToManyRelationships)
                {
                    if (relationships.Count >= maxItems) break;
                    relationships.Add(new
                    {
                        kind = "N:N",
                        schemaName = rel.SchemaName,
                        entity1 = rel.Entity1LogicalName,
                        entity2 = rel.Entity2LogicalName,
                        intersectEntity = rel.IntersectEntityName
                    });
                }
            }

            if (entityMeta.Keys != null)
            {
                foreach (var key in entityMeta.Keys)
                {
                    if (keys.Count >= maxItems) break;
                    var keyAttrs = key.KeyAttributes ?? Array.Empty<string>();
                    if (targetColumn != null && !keyAttrs.Any(a => string.Equals(a, targetColumn, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    keys.Add(new
                    {
                        logicalName = key.LogicalName,
                        schemaName = key.SchemaName,
                        displayName = key.DisplayName?.UserLocalizedLabel?.Label,
                        keyAttributes = keyAttrs,
                        status = key.EntityKeyIndexStatus.ToString()
                    });
                }
            }

            return (relationships, keys);
        }

        private static bool ContainsWord(string text, string word)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(word)) return false;
            return Regex.IsMatch(text, $@"(?<![A-Za-z0-9_]){Regex.Escape(word)}(?![A-Za-z0-9_])", RegexOptions.IgnoreCase);
        }
    }
}
