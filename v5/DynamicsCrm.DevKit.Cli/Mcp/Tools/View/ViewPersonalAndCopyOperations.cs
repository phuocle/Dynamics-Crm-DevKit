#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.View
{
    internal static class ViewPersonalAndCopyOperations
    {
        private const int SavedQueryComponentType = 26;

        internal static CallToolResult CreatePersonalView(
            ConnectionBundle connection,
            string? entityName,
            string? viewName,
            McpPayload payload)
        {
            var orgService = connection.OrgService;
            try
            {
                if (string.IsNullOrWhiteSpace(entityName))
                    return McpToolResults.Error("entity_name is required to create a Personal View.");
                if (string.IsNullOrWhiteSpace(viewName))
                    return McpToolResults.Error("name is required to create a Personal View.");

                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), "manage_ui(resource='view')");
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error);
                var entity = resolved.Value;
                var logicalName = entity.LogicalName;

                var fetchXml = payload.GetNullableString("fetchxml")?.Trim();
                if (string.IsNullOrWhiteSpace(fetchXml))
                {
                    fetchXml = $"<fetch><entity name='{logicalName}'><attribute name='{entity.PrimaryIdAttribute}'/><attribute name='{entity.PrimaryNameAttribute}'/></entity></fetch>";
                }

                var layoutXml = BuildLayoutFromFetch(fetchXml, entity.PrimaryIdAttribute ?? $"{logicalName}id", entity.ObjectTypeCode ?? 0);
                var description = payload.GetNullableString("description");

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun(
                        $"Would create Personal View '{viewName.Trim()}' on '{logicalName}'.",
                        new { action = "create", isPersonalView = true, status = "not_executed", entity = logicalName, name = viewName.Trim(), fetchXml, layoutXml });

                var record = new Entity("userquery")
                {
                    ["name"] = viewName.Trim(),
                    ["returnedtypecode"] = logicalName,
                    ["querytype"] = 0,
                    ["fetchxml"] = fetchXml,
                    ["layoutxml"] = layoutXml
                };
                if (description != null)
                    record["description"] = description;

                var createdId = DataverseMutationExecutor.Create(connection.Context, orgService, record);
                return McpToolResults.Success(
                    $"Created Personal View '{viewName.Trim()}' ({createdId:D}) on '{logicalName}'.",
                    new { action = "create", isPersonalView = true, status = "created", viewId = createdId, name = viewName.Trim(), entity = logicalName });
            }
            catch (InvalidOperationException ex)
            {
                return McpToolResults.Error(ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static async Task<CallToolResult> DeletePersonalViewAsync(
            ConnectionBundle connection,
            Guid viewId,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var q = new QueryExpression("userquery")
                {
                    ColumnSet = new ColumnSet("userqueryid", "name", "returnedtypecode"),
                    TopCount = 1
                };
                q.Criteria.AddCondition("userqueryid", ConditionOperator.Equal, viewId);
                var view = orgService.RetrieveMultiple(q)?.Entities?.FirstOrDefault();
                if (view == null)
                    return McpToolResults.Error($"Personal View '{viewId:D}' was not found.");

                var viewName = view.GetAttributeValue<string>("name") ?? viewId.ToString("D");
                var entity = view.GetAttributeValue<string>("returnedtypecode") ?? "";
                var envHost = connection.ConnectionInfo.ConnectedOrgUri?.Host;

                object Details(string status) => new
                {
                    action = "delete",
                    isPersonalView = true,
                    status,
                    viewId,
                    name = viewName,
                    entity,
                    environment = connection.EnvFolderName,
                    environmentHost = envHost
                };

                var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
                if (dryRun)
                    return McpToolResults.DryRun(
                        $"Would permanently delete Personal View '{viewName}' ({viewId:D}) on '{entity}'.",
                        Details("not_executed"));

                if ((askUser == null && !connection.Context.BypassElicitation) || string.IsNullOrWhiteSpace(envHost))
                    return McpToolResults.Error(
                        "Deleting a Personal View requires interactive MCP form confirmation.",
                        InteractiveConfirmation.AntiWorkaroundHint,
                        Details("confirmation_unavailable"));

                var confirmation = await InteractiveConfirmation.RequestAsync(askUser,
                    $"Permanently delete Personal View '{viewName}' ({viewId:D}) on '{entity}' in '{connection.EnvFolderName}' ({envHost})?",
                    "confirmDeletePersonalView", "Confirm permanent deletion of the Personal View", cancellationToken,
                    connection.Context.BypassElicitation).ConfigureAwait(false);

                if (confirmation.Decision is ConfirmationDecision.Unavailable or ConfirmationDecision.Unsupported)
                    return McpToolResults.Error("Interactive confirmation did not complete. No delete request was sent.",
                        InteractiveConfirmation.AntiWorkaroundHint, Details("confirmation_unavailable"));
                if (confirmation.Decision != ConfirmationDecision.Accepted)
                    return McpToolResults.Success($"Deletion of Personal View '{viewName}' cancelled by user. {InteractiveConfirmation.UserCancelledNote}", Details("cancelled"));

                DataverseMutationExecutor.Delete(connection.Context, orgService, "userquery", viewId);
                return McpToolResults.Success($"Deleted Personal View '{viewName}' ({viewId:D}) on '{entity}'.", Details("deleted"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static CallToolResult CopyView(
            ConnectionBundle connection,
            Guid sourceViewId,
            string newName,
            string? description,
            bool isPersonalView,
            string? solutionName,
            bool dryRun,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tableName = isPersonalView ? "userquery" : "savedquery";
                var idAttr = isPersonalView ? "userqueryid" : "savedqueryid";
                var q = new QueryExpression(tableName)
                {
                    ColumnSet = new ColumnSet(idAttr, "name", "description", "returnedtypecode", "querytype", "fetchxml", "layoutxml"),
                    TopCount = 1
                };
                q.Criteria.AddCondition(idAttr, ConditionOperator.Equal, sourceViewId);
                var source = orgService.RetrieveMultiple(q)?.Entities?.FirstOrDefault();
                if (source == null)
                    return McpToolResults.Error($"{(isPersonalView ? "Personal" : "System")} View '{sourceViewId:D}' was not found.");

                var sourceName = source.GetAttributeValue<string>("name") ?? sourceViewId.ToString("D");
                var entity = source.GetAttributeValue<string>("returnedtypecode") ?? "";
                var fetchXml = source.GetAttributeValue<string>("fetchxml");
                var layoutXml = source.GetAttributeValue<string>("layoutxml");
                var queryType = source.GetAttributeValue<int?>("querytype") ?? 0;

                if (string.IsNullOrWhiteSpace(fetchXml) || string.IsNullOrWhiteSpace(layoutXml))
                    return McpToolResults.Error($"Source view '{sourceName}' has missing FetchXML or LayoutXML.");

                var trimmedName = newName.Trim();
                var kind = isPersonalView ? "Personal View" : "System View";
                if (dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun(
                        $"Would copy {kind} '{sourceName}' ({sourceViewId:D}) on '{entity}' to '{trimmedName}'.",
                        new { action = "copy", isPersonalView, status = "not_executed", sourceViewId, sourceName, newName = trimmedName, entity });

                var newView = new Entity(tableName)
                {
                    ["name"] = trimmedName,
                    ["returnedtypecode"] = entity,
                    ["querytype"] = isPersonalView ? queryType : 0, // Copied system views are Public Views
                    ["fetchxml"] = fetchXml,
                    ["layoutxml"] = layoutXml,
                    ["description"] = description ?? source.GetAttributeValue<string>("description") ?? ""
                };

                var createdId = DataverseMutationExecutor.Create(connection.Context, orgService, newView);
                var addedToSolution = false;
                var published = true;
                if (!isPersonalView)
                {
                    if (!string.IsNullOrWhiteSpace(solutionName))
                        addedToSolution = SolutionComponentCreateHelper.AddExistingComponent(
                            connection.Context, orgService, createdId, SavedQueryComponentType, solutionName.Trim()).IsAddToSolution;
                    published = PublishHelper.PublishEntity(connection.Context, orgService, entity);
                }

                return McpToolResults.Success(
                    $"Copied {kind} '{sourceName}' ({sourceViewId:D}) to '{trimmedName}' ({createdId:D}) on '{entity}'{(!isPersonalView && published ? " and published" : "")}.",
                    new { action = "copy", isPersonalView, status = published ? "created" : "created_publish_failed", sourceViewId, sourceName, viewId = createdId, name = trimmedName, entity, published, isAddToSolution = addedToSolution });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static string BuildLayoutFromFetch(string fetchXml, string primaryIdAttr, int objectTypeCode)
        {
            XDocument doc;
            try
            {
                doc = XDocument.Parse(fetchXml);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Invalid FetchXML: {ex.Message}");
            }

            var entityEl = doc.Root?.Element("entity")
                ?? throw new InvalidOperationException("FetchXML must contain an <entity> element.");

            var attrs = entityEl.Elements("attribute")
                .Select(a => a.Attribute("name")?.Value?.Trim())
                .Where(n => !string.IsNullOrWhiteSpace(n) && !string.Equals(n, primaryIdAttr, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var row = new XElement("row", new XAttribute("name", "result"), new XAttribute("id", primaryIdAttr));
            foreach (var attr in attrs)
                row.Add(new XElement("cell", new XAttribute("name", attr!), new XAttribute("width", "150")));

            var grid = new XElement("grid",
                new XAttribute("name", "resultset"),
                new XAttribute("object", objectTypeCode.ToString()),
                new XAttribute("jump", attrs.FirstOrDefault() ?? primaryIdAttr),
                new XAttribute("select", "1"),
                new XAttribute("icon", "1"),
                new XAttribute("preview", "1"),
                row);

            return new XDocument(grid).ToString(SaveOptions.DisableFormatting);
        }
    }
}
