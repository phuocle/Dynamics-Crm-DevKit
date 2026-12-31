#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Automation
{
    internal static class EnterpriseRulesInspector
    {
        internal static CallToolResult InspectSlas(
            IOrganizationService orgService,
            string? id,
            string? entityName,
            string? name,
            string? status,
            int maxRecords)
        {
            try
            {
                var limit = Math.Clamp(maxRecords <= 0 ? 50 : maxRecords, 1, 500);
                var cols = new ColumnSet("slaid", "name", "description", "objecttypecode", "applicablefrom", "isdefault", "statecode", "statuscode", "slatype", "businesshoursid");

                if (!string.IsNullOrWhiteSpace(id))
                {
                    if (!Guid.TryParse(id.Trim(), out var slaId) || slaId == Guid.Empty)
                        return McpToolResults.Error($"'{id}' is not a valid SLA GUID.");

                    var q = new QueryExpression("sla") { ColumnSet = cols, TopCount = 1 };
                    q.Criteria.AddCondition("slaid", ConditionOperator.Equal, slaId);
                    var sla = orgService.RetrieveMultiple(q)?.Entities?.FirstOrDefault();
                    if (sla == null)
                        return McpToolResults.Error($"SLA '{slaId:D}' not found.");

                    var itemQuery = new QueryExpression("slaitem")
                    {
                        ColumnSet = new ColumnSet("slaitemid", "name", "sequencenumber", "failureafter", "warnafter", "relatedfield", "applicablewhenxml", "successconditionsxml")
                    };
                    itemQuery.Criteria.AddCondition("slaid", ConditionOperator.Equal, slaId);
                    itemQuery.AddOrder("sequencenumber", OrderType.Ascending);
                    var items = (orgService.RetrieveMultiple(itemQuery)?.Entities?.ToList() ?? [])
                        .Select(i => new
                        {
                            slaItemId = i.Id,
                            name = i.GetAttributeValue<string>("name"),
                            sequence = i.GetAttributeValue<int?>("sequencenumber"),
                            relatedField = i.GetAttributeValue<string>("relatedfield"),
                            warnAfterMinutes = i.GetAttributeValue<int?>("warnafter"),
                            failureAfterMinutes = i.GetAttributeValue<int?>("failureafter"),
                            hasApplicableWhen = !string.IsNullOrWhiteSpace(i.GetAttributeValue<string>("applicablewhenxml")),
                            hasSuccessConditions = !string.IsNullOrWhiteSpace(i.GetAttributeValue<string>("successconditionsxml"))
                        })
                        .ToArray();

                    var slaName = sla.GetAttributeValue<string>("name") ?? slaId.ToString("D");
                    return McpToolResults.Success(
                        $"SLA '{slaName}' ({slaId:D}) — {items.Length} SLA item(s).",
                        new { resource = "slas", mode = "detail", sla = FormatSla(sla), items });
                }

                var listQuery = new QueryExpression("sla") { ColumnSet = cols };
                if (!string.IsNullOrWhiteSpace(entityName))
                {
                    var resolved = Helper.DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), "inspect_automation(resource='slas')");
                    if (resolved.Status is Helper.ResolveStatus.Ambiguous or Helper.ResolveStatus.NotFound)
                        return McpToolResults.Error(resolved.Error);
                    var logicalEntity = resolved.IsSuccess ? resolved.Value.LogicalName : entityName.Trim().ToLowerInvariant();
                    listQuery.Criteria.AddCondition("objecttypecode", ConditionOperator.Equal, logicalEntity);
                }
                if (!string.IsNullOrWhiteSpace(name))
                    listQuery.Criteria.AddCondition("name", ConditionOperator.Like, $"%{name.Trim()}%");

                var st = (status ?? "all").Trim().ToLowerInvariant();
                if (st == "active")
                    listQuery.Criteria.AddCondition("statecode", ConditionOperator.Equal, 1); // SLA Active=1, Draft=0
                else if (st is "draft" or "inactive")
                    listQuery.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);

                listQuery.AddOrder("name", OrderType.Ascending);

                var all = orgService.RetrieveMultiple(listQuery)?.Entities?.ToList() ?? [];
                var slas = all.Take(limit).Select(FormatSla).ToArray();

                return McpToolResults.Success(
                    $"Found {all.Count} SLA(s)" + (all.Count > slas.Length ? $" (showing {slas.Length})." : "."),
                    new { resource = "slas", mode = "list", totalCount = all.Count, truncated = all.Count > slas.Length, slas });
            }
            catch (FaultException<OrganizationServiceFault> ex) when (IsMissingEntityFault(ex))
            {
                return McpToolResults.Success(
                    "Found 0 SLA(s) (SLA entity is not provisioned in this environment).",
                    new { resource = "slas", mode = "list", totalCount = 0, truncated = false, slas = Array.Empty<object>(), note = "SLA entity ('sla') is not installed in this environment." });
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static CallToolResult InspectDuplicateRules(
            IOrganizationService orgService,
            string? id,
            string? entityName,
            string? name,
            string? status,
            int maxRecords)
        {
            try
            {
                var limit = Math.Clamp(maxRecords <= 0 ? 50 : maxRecords, 1, 500);
                var cols = new ColumnSet("duplicateruleid", "name", "description", "baseentityname", "matchingentityname", "iscasesensitive", "excludeinactiverecords", "statecode", "statuscode");

                if (!string.IsNullOrWhiteSpace(id))
                {
                    if (!Guid.TryParse(id.Trim(), out var ruleId) || ruleId == Guid.Empty)
                        return McpToolResults.Error($"'{id}' is not a valid Duplicate Detection Rule GUID.");

                    var q = new QueryExpression("duplicaterule") { ColumnSet = cols, TopCount = 1 };
                    q.Criteria.AddCondition("duplicateruleid", ConditionOperator.Equal, ruleId);
                    var rule = orgService.RetrieveMultiple(q)?.Entities?.FirstOrDefault();
                    if (rule == null)
                        return McpToolResults.Error($"Duplicate Detection Rule '{ruleId:D}' not found.");

                    var condQuery = new QueryExpression("duplicaterulecondition")
                    {
                        ColumnSet = new ColumnSet("duplicateruleconditionid", "baseattributename", "matchingattributename", "operatorcode", "operatorparam", "ignoreblankvalues")
                    };
                    condQuery.Criteria.AddCondition("regardingobjectid", ConditionOperator.Equal, ruleId);
                    var conditions = (orgService.RetrieveMultiple(condQuery)?.Entities?.ToList() ?? [])
                        .Select(c => new
                        {
                            conditionId = c.Id,
                            baseAttribute = c.GetAttributeValue<string>("baseattributename"),
                            matchingAttribute = c.GetAttributeValue<string>("matchingattributename"),
                            operatorCode = MapDuplicateOperator(c.GetAttributeValue<OptionSetValue>("operatorcode")?.Value),
                            operatorParam = c.GetAttributeValue<int?>("operatorparam"),
                            ignoreBlankValues = c.GetAttributeValue<bool?>("ignoreblankvalues") ?? false
                        })
                        .ToArray();

                    var ruleName = rule.GetAttributeValue<string>("name") ?? ruleId.ToString("D");
                    return McpToolResults.Success(
                        $"Duplicate Detection Rule '{ruleName}' ({ruleId:D}) — {conditions.Length} condition(s).",
                        new { resource = "duplicate_rules", mode = "detail", duplicateRule = FormatDuplicateRule(rule), conditions });
                }

                var listQuery = new QueryExpression("duplicaterule") { ColumnSet = cols };
                if (!string.IsNullOrWhiteSpace(entityName))
                {
                    var resolved = Helper.DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), "inspect_automation(resource='duplicate_rules')");
                    if (resolved.Status is Helper.ResolveStatus.Ambiguous or Helper.ResolveStatus.NotFound)
                        return McpToolResults.Error(resolved.Error);
                    var logicalEntity = resolved.IsSuccess ? resolved.Value.LogicalName : entityName.Trim().ToLowerInvariant();
                    listQuery.Criteria.AddCondition("baseentityname", ConditionOperator.Equal, logicalEntity);
                }
                if (!string.IsNullOrWhiteSpace(name))
                    listQuery.Criteria.AddCondition("name", ConditionOperator.Like, $"%{name.Trim()}%");

                var st = (status ?? "all").Trim().ToLowerInvariant();
                if (st is "active" or "published")
                    listQuery.Criteria.AddCondition("statecode", ConditionOperator.Equal, 1); // Published=1, Unpublished=0
                else if (st is "draft" or "inactive" or "unpublished")
                    listQuery.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);

                listQuery.AddOrder("name", OrderType.Ascending);

                var all = orgService.RetrieveMultiple(listQuery)?.Entities?.ToList() ?? [];
                var rules = all.Take(limit).Select(FormatDuplicateRule).ToArray();

                return McpToolResults.Success(
                    $"Found {all.Count} duplicate detection rule(s)" + (all.Count > rules.Length ? $" (showing {rules.Length})." : "."),
                    new { resource = "duplicate_rules", mode = "list", totalCount = all.Count, truncated = all.Count > rules.Length, duplicateRules = rules });
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static object FormatSla(Entity e) => new
        {
            slaId = e.Id,
            name = e.GetAttributeValue<string>("name"),
            description = e.GetAttributeValue<string>("description"),
            entity = e.GetAttributeValue<string>("objecttypecode"),
            applicableFrom = e.GetAttributeValue<string>("applicablefrom"),
            isDefault = e.GetAttributeValue<bool?>("isdefault") ?? false,
            state = e.GetAttributeValue<OptionSetValue>("statecode")?.Value == 1 ? "Active" : "Draft",
            slaType = e.GetAttributeValue<OptionSetValue>("slatype")?.Value == 1 ? "Enhanced" : "Standard",
            businessHoursId = e.GetAttributeValue<EntityReference>("businesshoursid")?.Id
        };

        private static object FormatDuplicateRule(Entity e) => new
        {
            ruleId = e.Id,
            name = e.GetAttributeValue<string>("name"),
            description = e.GetAttributeValue<string>("description"),
            baseEntity = e.GetAttributeValue<string>("baseentityname"),
            matchingEntity = e.GetAttributeValue<string>("matchingentityname"),
            isCaseSensitive = e.GetAttributeValue<bool?>("iscasesensitive") ?? false,
            excludeInactiveRecords = e.GetAttributeValue<bool?>("excludeinactiverecords") ?? false,
            state = e.GetAttributeValue<OptionSetValue>("statecode")?.Value == 1 ? "Published" : "Unpublished",
            statusCode = e.GetAttributeValue<OptionSetValue>("statuscode")?.Value
        };

        private static string MapDuplicateOperator(int? op) => op switch
        {
            0 => "ExactMatch",
            1 => "SameFirstCharacters",
            2 => "SameLastCharacters",
            3 => "SameDate",
            4 => "SameDateAndTime",
            5 => "ExactMatchPicklistLabel",
            6 => "ExactMatchPicklistValue",
            _ => op?.ToString() ?? "Unknown"
        };

        private static bool IsMissingEntityFault(FaultException<OrganizationServiceFault> ex) =>
            ex.Detail != null && (ex.Detail.ErrorCode == unchecked((int)0x80041102) || ex.Detail.ErrorCode == unchecked((int)0x80040800));
    }
}
