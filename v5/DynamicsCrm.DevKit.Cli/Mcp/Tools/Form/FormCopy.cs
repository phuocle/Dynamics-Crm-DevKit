#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Linq;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Form
{
    internal static class FormCopy
    {
        internal static CallToolResult Run(
            ConnectionBundle connection,
            Guid sourceFormId,
            string newName,
            string? description,
            string? solutionName,
            bool dryRun,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var query = new QueryExpression("systemform")
                {
                    ColumnSet = new ColumnSet("name", "description", "objecttypecode", "type", "formxml"),
                    TopCount = 1
                };
                query.Criteria.AddCondition("formid", ConditionOperator.Equal, sourceFormId);
                var source = orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
                if (source == null)
                    return McpToolResults.Error($"No system form found with ID '{sourceFormId:D}'.");

                var sourceName = source.GetAttributeValue<string>("name") ?? sourceFormId.ToString("D");
                var entity = source.GetAttributeValue<string>("objecttypecode");
                var formType = source.GetAttributeValue<OptionSetValue>("type")?.Value ?? -1;
                var formXml = source.GetAttributeValue<string>("formxml");

                if (!MainFormRecords.IsWritableEntityFormType(formType))
                {
                    var readOnlyNote = MainFormRecords.IsReadOnlyEntityFormType(formType)
                        ? $" (type {formType} - {MainFormRecords.GetFormTypeName(formType)}) is read-only and"
                        : $" (type {formType})";
                    return McpToolResults.Error(
                        $"Form '{sourceFormId:D}'{readOnlyNote} is not a copyable table form. Supported types: 2 (Main), 6 (Quick View), 7 (Quick Create), 11 (Card).");
                }
                if (string.IsNullOrWhiteSpace(entity))
                    return McpToolResults.Error($"Source form '{sourceFormId:D}' has no table logical name.");
                if (string.IsNullOrWhiteSpace(formXml))
                    return McpToolResults.Error($"Source form '{sourceFormId:D}' has no FormXML to copy.");

                var formKind = formType switch
                {
                    2 => "Main Form",
                    6 => "Quick View Form",
                    7 => "Quick Create Form",
                    11 => "Card Form",
                    _ => "System Form"
                };

                var trimmedName = newName.Trim();
                var dupQuery = new QueryExpression("systemform")
                {
                    ColumnSet = new ColumnSet("formid", "name"),
                    TopCount = 1
                };
                dupQuery.Criteria.AddCondition("objecttypecode", ConditionOperator.Equal, entity);
                dupQuery.Criteria.AddCondition("type", ConditionOperator.Equal, formType);
                dupQuery.Criteria.AddCondition("name", ConditionOperator.Equal, trimmedName);
                var existing = orgService.RetrieveMultiple(dupQuery)?.Entities?.FirstOrDefault();
                if (existing != null)
                    return McpToolResults.Error($"A {formKind} named '{trimmedName}' already exists on table '{entity}'.");

                if (dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun(
                        $"Would copy {formKind} '{sourceName}' ({sourceFormId:D}) on '{entity}' to new form '{trimmedName}'.",
                        new
                        {
                            action = "copy",
                            status = "not_executed",
                            sourceFormId,
                            sourceFormName = sourceName,
                            newName = trimmedName,
                            entity,
                            formType,
                            solutionName = string.IsNullOrWhiteSpace(solutionName) ? null : solutionName.Trim()
                        });

                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                    return gate;

                var newForm = new Entity("systemform")
                {
                    ["name"] = trimmedName,
                    ["objecttypecode"] = entity,
                    ["type"] = new OptionSetValue(formType),
                    ["formactivationstate"] = new OptionSetValue(1),
                    ["formxml"] = formXml,
                    ["description"] = description ?? source.GetAttributeValue<string>("description") ?? ""
                };

                var newFormId = DataverseMutationExecutor.Create(connection.Context, orgService, newForm);

                var addedToSolution = false;
                string? solutionWarning = null;
                if (!string.IsNullOrWhiteSpace(solutionName))
                {
                    var association = SolutionComponentCreateHelper.AddExistingComponent(
                        connection.Context, orgService, newFormId, ManageFormTool.SystemFormComponentType, solutionName.Trim());
                    addedToSolution = association.IsAddToSolution;
                    solutionWarning = association.AddToSolutionWarning;
                }

                var published = PublishHelper.PublishEntity(connection.Context, orgService, entity);
                var publishSuppressed = PublishHelper.IsPublishSuppressed;
                var details = new
                {
                    action = "copy",
                    status = published || publishSuppressed ? "created" : "created_publish_failed",
                    sourceFormId,
                    sourceFormName = sourceName,
                    formId = newFormId,
                    formName = trimmedName,
                    entity,
                    formType,
                    published,
                    isAddToSolution = addedToSolution,
                    solutionWarning
                };

                if (!published && !publishSuppressed)
                    return McpToolResults.Partial(
                        $"Copied {formKind} '{sourceName}' to '{trimmedName}' ({newFormId:D}) on '{entity}', but publishing the table failed.",
                        details);

                return McpToolResults.Success(
                    $"Copied {formKind} '{sourceName}' ({sourceFormId:D}) to '{trimmedName}' ({newFormId:D}) on '{entity}'{(published ? " and published" : " (publish skipped; publish=false)")}.",
                    details);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }
    }
}
