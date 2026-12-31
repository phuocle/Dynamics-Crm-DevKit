using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class GetBusinessRulesTool : McpToolBase
    {
        private readonly IOrganizationService _orgService;

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;

        public GetBusinessRulesTool(IOrganizationService orgService) : this(orgService, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public GetBusinessRulesTool(IOrganizationService orgService, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
        }

        
        [Description(
            "Business rules (client-side logic) for an entity. rule_id empty = list; set = detail (DSL steps decompiled from XAML). " +
            "Rules run BEFORE form JS. Scope 'Entity' = all forms.\n\n" +
            "WHEN TO USE:\n" +
            "- Inspect a business rule's conditions and actions before refactoring or disabling it\n" +
            "- Find business rules bound to an entity (entity_name filter)\n" +
            "- Check if a field is referenced in any client-side rule logic\n\n" +
            "For business-rule and related server-logic inspection modes, read docs://server_logic_guide.\n\n" +
            "RELATED TOOLS:\n" +
            "- inspect_automation(resource='workflows') → classic workflow definitions (background async + realtime sync)\n" +
            "- inspect_automation(resource='messages') → legacy workflow Custom Actions (category=3) + SDK messages\n" +
            "- manage_logic(resource='custom_api') → modern Custom API definitions\n" +
            "- inspect_automation(resource='bpfs') → BPF definitions + stages\n" +
            "- manage_logic(resource='business_rule') → author, validate, update, or toggle business rules from JSON")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            [Description("Entity display name, logical name, or schema name.")] string entity_name = "",
            [Description("GUID. Empty = list mode; set with entity_name = detail mode.")] string rule_id = "",
            [Description("Lifecycle filter: active, draft, inactivedraft, or canceled. Empty = all.")] string status = "",
            [Description("Default 50. <=0 falls back to 50. Ignored in detail mode.")] int max_records = 50,
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new GetBusinessRulesTool(conn.OrgService);
                return System.Threading.Tasks.Task.FromResult(worker.get_business_rules(entity_name, rule_id, status, max_records));
            }, cancellationToken);
        }

        public CallToolResult get_business_rules(
            [Description("Entity display name, logical name, or schema name.")] string entity_name = "",
            [Description("GUID. Empty = list mode; set with entity_name = detail mode.")] string rule_id = "",
            [Description("Lifecycle filter: active, draft, inactivedraft, or canceled. Empty = all.")] string status = "",
            [Description("Default 50. <=0 falls back to 50. Ignored in detail mode.")] int max_records = 50)
        {
            try
            {
                var normalizedStatus = (status ?? "").Trim().ToLowerInvariant();
                if (normalizedStatus == "all")
                    normalizedStatus = "";
                if (normalizedStatus != "" && normalizedStatus != "active" && normalizedStatus != "draft"
                    && normalizedStatus != "inactivedraft" && normalizedStatus != "canceled")
                    return Error($"Invalid status '{status.Trim()}'.",
                        "Use 'all', 'active', 'draft', 'inactivedraft', or 'canceled'. Omit status to return all.");

                if (!string.IsNullOrWhiteSpace(rule_id) && !Guid.TryParse(rule_id.Trim(), out _))
                    return Error($"'{rule_id.Trim()}' is not a valid GUID.",
                        "GUID format: xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx.");

                if (max_records <= 0) max_records = 50;

                if (string.IsNullOrWhiteSpace(entity_name))
                    return Error("entity_name is required for list and detail modes.",
                        "Use inspect_metadata(resource='tables') to discover names.");

                var entityResult = DisplayNameFirstResolver.ResolveEntity(_orgService, entity_name.Trim(), "inspect_automation(resource='business_rules')");
                if (!entityResult.IsSuccess)
                    return Error(
                        entityResult.Error.Split("\r\n")[0],
                        "Use inspect_metadata(resource='tables') to list entities before calling inspect_automation(resource='business_rules').");
                var logicalEntityName = entityResult.Value.LogicalName;

                if (!string.IsNullOrWhiteSpace(rule_id))
                {
                    Guid.TryParse(rule_id.Trim(), out var id);
                    return BuildDetail(logicalEntityName, id);
                }

                return BuildList(logicalEntityName, normalizedStatus, max_records);
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private CallToolResult BuildList(string entityName, string status, int maxRecords)
        {
            var objectTypeCode = GetObjectTypeCode(entityName);

            var filterStatus = "";
            switch (status)
            {
                case "active":
                    filterStatus = "<condition attribute='statecode' operator='eq' value='1' />";
                    break;
                case "draft":
                    filterStatus = "<condition attribute='statecode' operator='eq' value='0' />" +
                                   "<condition attribute='statuscode' operator='ne' value='1' />";
                    break;
                case "inactivedraft":
                    filterStatus = "<condition attribute='statecode' operator='eq' value='0' />" +
                                   "<condition attribute='statuscode' operator='eq' value='1' />";
                    break;
                case "canceled":
                    filterStatus = "<condition attribute='statecode' operator='eq' value='2' />";
                    break;
            }

            var fetchXml = $@"<fetch top='{maxRecords}'>
  <entity name='workflow'>
    <attribute name='workflowid' />
    <attribute name='name' />
    <attribute name='primaryentity' />
    <attribute name='scope' />
    <attribute name='statecode' />
    <attribute name='statuscode' />
    <attribute name='modifiedon' />
    <filter type='and'>
      <condition attribute='category' operator='eq' value='2' />
      <condition attribute='primaryentity' operator='eq' value='{objectTypeCode}' />
      {filterStatus}
    </filter>
    <order attribute='name' />
  </entity>
</fetch>";

            var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            var rules = result.Entities.Select(e => new BusinessRuleSummaryEntry
            {
                RuleId = e.Id.ToString(),
                Name = e.GetAttributeValue<string>("name") ?? "",
                Scope = e.FormattedValues.TryGetValue("scope", out var scopeText) ? scopeText : null,
                Status = e.FormattedValues.TryGetValue("statuscode", out var statusText) ? statusText : null,
                ModifiedOn = e.GetAttributeValue<DateTime?>("modifiedon")?.ToString("yyyy-MM-dd")
            }).ToList();

            var statusLabel = status == "" ? "" : $" {status}";
            return Success(
                $"{statusLabel} business rules for '{entityName}': {rules.Count} found.",
                new GetBusinessRulesResult
                {
                    Mode = "list",
                    EntityName = entityName,
                    Count = rules.Count,
                    Rules = rules.Count > 0 ? rules : null
                });
        }

        private CallToolResult BuildDetail(string entityName, Guid ruleId)
        {
            var query = new QueryExpression("workflow")
            {
                TopCount = 1,
                ColumnSet = new ColumnSet("name", "primaryentity", "scope", "processtriggerscope", "processtriggerformid", "statecode", "statuscode",
                    "xaml", "modifiedon", "modifiedby", "createdon", "createdby",
                    "description", "category")
            };
            query.Criteria.AddCondition("workflowid", ConditionOperator.Equal, ruleId);
            var result = _orgService.RetrieveMultiple(query);
            if (result.Entities.Count == 0)
                return Error($"Business rule '{ruleId}' not found.",
                    "Use inspect_automation(resource='business_rules') in list mode to find a valid ruleId.");
            var entity = result.Entities[0];

            var category = entity.GetAttributeValue<OptionSetValue>("category")?.Value;
            if (category != 2)
                return Error($"Record {ruleId} is not a business rule (category={category}, expected 2).",
                    "Use inspect_automation(resource='workflows') to inspect classic workflows (category=0).");

            var primary = entity.GetAttributeValue<string>("primaryentity") ?? "";
            if (!string.IsNullOrEmpty(entityName) && !primary.Equals(entityName, StringComparison.OrdinalIgnoreCase))
                return Error($"Business rule {ruleId} belongs to entity '{primary}', not '{entityName}'.",
                    $"Pass entity_name '{primary}' - this rule's primary entity.");

            var xaml = entity.GetAttributeValue<string>("xaml");
            var triggerScopeValue = entity.GetAttributeValue<OptionSetValue>("processtriggerscope")?.Value;
            var triggerScope = triggerScopeValue switch
            {
                1 => "form",
                2 => "all_forms",
                3 => "entity",
                _ => null
            };
            var formId = entity.GetAttributeValue<Guid?>("processtriggerformid");
            if (formId.HasValue && formId.Value == Guid.Empty) formId = null;
            string formName = null;
            if (formId.HasValue)
            {
                try
                {
                    var form = _orgService.Retrieve("systemform", formId.Value, new ColumnSet("name"));
                    formName = form?.GetAttributeValue<string>("name");
                }
                catch
                {
                    // Best-effort lookup; keep formId even if systemform is inaccessible or mocked.
                }
            }
            var detail = new BusinessRuleDetailEntry
            {
                RuleId = ruleId.ToString(),
                Name = entity.GetAttributeValue<string>("name") ?? "",
                EntityName = primary,
                Scope = entity.FormattedValues.TryGetValue("scope", out var scopeText) ? scopeText : null,
                TriggerScope = triggerScope,
                FormId = formId,
                FormName = formName,
                Status = entity.FormattedValues.TryGetValue("statuscode", out var statusText) ? statusText : null,
                Description = SanitizeDescription(entity.GetAttributeValue<string>("description")),
                CreatedOn = entity.GetAttributeValue<DateTime?>("createdon")?.ToString("yyyy-MM-dd HH:mm:ss"),
                CreatedBy = entity.GetAttributeValue<EntityReference>("createdby")?.Name,
                ModifiedOn = entity.GetAttributeValue<DateTime?>("modifiedon")?.ToString("yyyy-MM-dd HH:mm:ss"),
                ModifiedBy = entity.GetAttributeValue<EntityReference>("modifiedby")?.Name
            };
            BusinessRuleXamlDecompiler.Decompile(xaml, detail, _orgService);
            detail.RuleText = BusinessRuleTextRenderer.Render(detail.Steps);

            var stepCount = CountSteps(detail.Steps);
            var detailMsg = $"Business rule '{detail.Name}': {stepCount} steps [xamlParseStatus={detail.XamlParseStatus}].";

            return Success(
                detailMsg,
                new GetBusinessRulesResult
                {
                    Mode = "detail",
                    EntityName = primary,
                    Count = 1,
                    Rule = detail
                });
        }

        private int? GetObjectTypeCode(string entityName)
        {
            var request = new RetrieveEntityRequest
            {
                LogicalName = entityName,
                EntityFilters = EntityFilters.Entity
            };
            var response = (RetrieveEntityResponse)_orgService.Execute(request);
            return response.EntityMetadata.ObjectTypeCode;
        }

        private static string SanitizeDescription(string description)
        {
            if (string.IsNullOrWhiteSpace(description)) return null;
            var trimmed = description.Trim();
            if (trimmed.Equals("Click to add description", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("Click to add description.", StringComparison.OrdinalIgnoreCase))
                return null;
            return trimmed;
        }

        private static int CountSteps(List<WorkflowStepNode> steps)
        {
            var count = 0;
            foreach (var step in steps ?? new List<WorkflowStepNode>())
            {
                count++;
                count += CountSteps(step.Steps);
                count += (step.Branches ?? new List<WorkflowConditionBranch>()).Sum(b => CountSteps(b.Steps));
            }
            return count;
        }
    }
}

