#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui;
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
    internal static class ViewCustomControlOperations
    {
        internal const string PowerAppsOneGridName = PowerAppsGridControlBuilder.PowerAppsOneGridName;
        private const int SavedQueryComponentType = 26;

        internal static Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string action,
            Guid viewId,
            McpPayload payload,
            string? solutionName,
            Func<Task<string>> resolveWorkspace,
            CancellationToken cancellationToken) =>
            RunAsync(connection, action, viewId, entityName: null, viewName: null, payload, solutionName, resolveWorkspace, cancellationToken);

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string action,
            Guid? viewId,
            string? entityName,
            string? viewName,
            McpPayload payload,
            string? solutionName,
            Func<Task<string>> resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (payload.GetBool("is_personal_view", false) ||
                    string.Equals(payload.GetNullableString("scope")?.Trim(), "personal", StringComparison.OrdinalIgnoreCase))
                {
                    return McpToolResults.Error(
                        $"Action '{action}' is not supported on Personal Views (userquery) because Dataverse customcontroldefaultconfig has no userquery lookup. Never pass a userqueryid as savedqueryid.",
                        "Use custom control actions only on System Views (savedquery).");
                }

                var (view, resolveError) = ResolveView(orgService, action, viewId, entityName, viewName, payload);
                if (resolveError != null || view == null)
                    return resolveError!;

                if (string.Equals(view.LogicalName, "userquery", StringComparison.OrdinalIgnoreCase))
                {
                    return McpToolResults.Error(
                        $"View '{view.Id:D}' is a Personal View (userquery). Action '{action}' is not supported on Personal Views because Dataverse customcontroldefaultconfig has no userquery lookup — never use userqueryid as savedqueryid.",
                        "Use custom control actions only on System Views (savedquery).");
                }

                var resolvedViewId = view.Id;
                var resolvedViewName = view.GetAttributeValue<string>("name") ?? resolvedViewId.ToString("D");
                var entity = view.GetAttributeValue<string>("returnedtypecode");
                var layoutXml = view.GetAttributeValue<string>("layoutxml");
                var fetchXml = view.GetAttributeValue<string>("fetchxml");
                var queryType = view.GetAttributeValue<int?>("querytype");

                if (view.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value == false)
                    return McpToolResults.Error($"System view '{resolvedViewName}' ({resolvedViewId:D}) is protected from customization.");
                if (string.IsNullOrWhiteSpace(entity))
                    return McpToolResults.Error($"System view '{resolvedViewId:D}' has no table logical name.");
                if (string.IsNullOrWhiteSpace(layoutXml))
                    return McpToolResults.Error($"System view '{resolvedViewName}' ({resolvedViewId:D}) has no LayoutXML.");

                var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
                var publish = payload.GetBool("publish", true);

                XDocument doc;
                try
                {
                    doc = XDocument.Parse(layoutXml, LoadOptions.PreserveWhitespace);
                }
                catch (Exception ex)
                {
                    return McpToolResults.Error($"Failed to parse LayoutXML for view '{resolvedViewName}': {ex.Message}");
                }

                var grid = doc.Root;
                if (grid == null || !string.Equals(grid.Name.LocalName, "grid", StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error($"LayoutXML for view '{resolvedViewName}' does not have a <grid> root element.");

                string summary;
                string? effectiveControlName;
                int[] effectiveFormFactors;

                if (action == "unbind_control")
                {
                    var factors = PowerAppsGridControlBuilder.ParseFormFactors(payload, defaultAll: false);
                    var existingDescriptions = grid.Element("controlDescriptions");
                    if (existingDescriptions == null)
                        return McpToolResults.Success(
                            $"No custom control bindings exist on view '{resolvedViewName}' ({resolvedViewId:D}).",
                            new { action, status = "no_changes", viewId = resolvedViewId, viewName = resolvedViewName, entity, queryType, customControls = Array.Empty<object>() });

                    var (changed, unboundFactors) = PowerAppsGridControlBuilder.UnbindControlDescriptions(existingDescriptions, factors, keepEmptyRoot: false);
                    if (!changed)
                        return McpToolResults.Success(
                            $"No custom control bindings exist on the selected form factors of view '{resolvedViewName}' ({resolvedViewId:D}).",
                            new { action, status = "no_changes", viewId = resolvedViewId, viewName = resolvedViewName, entity, queryType, customControls = ExtractCustomControls(layoutXml) });

                    effectiveControlName = null;
                    effectiveFormFactors = unboundFactors;
                    summary = $"unbound custom control from view '{resolvedViewName}' ({resolvedViewId:D}) on '{entity}'";
                }
                else
                {
                    var factors = PowerAppsGridControlBuilder.ParseFormFactors(payload, defaultAll: true)!;
                    var controlName = payload.GetNullableString("custom_control_name")?.Trim();

                    if (action == "update_control")
                    {
                        var existing = grid.Element("controlDescriptions")?.Descendants("customControl")
                            .FirstOrDefault(c => c.Attribute("name") != null);
                        if (existing == null)
                            return McpToolResults.Error(
                                $"View '{resolvedViewName}' ({resolvedViewId:D}) has no bound custom control to update. Use action='bind_control' first.");
                        controlName ??= existing.Attribute("name")?.Value;
                    }

                    effectiveControlName = string.IsNullOrWhiteSpace(controlName) ? PowerAppsOneGridName : controlName!;
                    effectiveFormFactors = factors;

                    var descriptions = grid.Element("controlDescriptions");
                    if (descriptions == null)
                    {
                        descriptions = new XElement("controlDescriptions");
                        grid.Add(descriptions);
                    }

                    var manifest = PowerAppsGridControlBuilder.TryResolveManifest(orgService, effectiveControlName);
                    var newParams = PowerAppsGridControlBuilder.BuildParameterElements(payload, manifest);
                    PowerAppsGridControlBuilder.ApplyControlDescriptionsBinding(
                        descriptions,
                        effectiveControlName,
                        effectiveFormFactors,
                        newParams,
                        mergeExisting: action == "update_control");

                    summary = $"{(action == "bind_control" ? "bound" : "updated")} '{effectiveControlName}' (form_factors=[{string.Join(",", effectiveFormFactors)}]) on view '{resolvedViewName}' ({resolvedViewId:D}) of '{entity}'";
                }

                var updatedLayoutXml = doc.ToString(SaveOptions.DisableFormatting);
                var boundControls = ExtractCustomControls(updatedLayoutXml);

                if (dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun(
                        $"Would {summary}.",
                        new
                        {
                            action,
                            status = "not_executed",
                            viewId = resolvedViewId,
                            viewName = resolvedViewName,
                            entity,
                            queryType,
                            customControlName = effectiveControlName,
                            formFactors = effectiveFormFactors,
                            customControls = boundControls
                        });

                var workspaceFolder = await resolveWorkspace().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                var (fetchBackupPath, layoutBackupPath) = ViewBackupHelper.SaveBackup(
                    entity,
                    resolvedViewId,
                    resolvedViewName,
                    fetchXml ?? "",
                    layoutXml,
                    workspaceFolder,
                    connection.EnvFolderName,
                    action,
                    McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost));

                var update = new Entity("savedquery", resolvedViewId) { ["layoutxml"] = updatedLayoutXml };
                DataverseMutationExecutor.Update(connection.Context, orgService, update);

                var addedToSolution = false;
                string? solutionWarning = null;
                if (!string.IsNullOrWhiteSpace(solutionName))
                {
                    var assoc = SolutionComponentCreateHelper.AddExistingComponent(
                        connection.Context, orgService, resolvedViewId, SavedQueryComponentType, solutionName.Trim());
                    addedToSolution = assoc.IsAddToSolution;
                    solutionWarning = assoc.AddToSolutionWarning;
                }

                var published = publish && PublishHelper.PublishEntity(connection.Context, orgService, entity);
                var status = publish ? PublishHelper.Status(published, "updated") : "updated";
                var details = new
                {
                    action,
                    status,
                    viewId = resolvedViewId,
                    viewName = resolvedViewName,
                    entity,
                    queryType,
                    customControlName = effectiveControlName,
                    formFactors = effectiveFormFactors,
                    customControls = boundControls,
                    published,
                    isAddToSolution = addedToSolution,
                    solutionWarning,
                    layoutBackupPath,
                    fetchBackupPath
                };

                if (publish && PublishHelper.Failed(published))
                    return McpToolResults.Partial($"Saved changes ({summary}), but publishing table '{entity}' failed.", details);

                return McpToolResults.Success($"Successfully {summary}{(published ? " and published." : ". " + PublishHelper.Skipped)}", details);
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

        private static (Entity? View, CallToolResult? Error) ResolveView(
            IOrganizationService orgService,
            string action,
            Guid? viewId,
            string? entityName,
            string? viewName,
            McpPayload payload)
        {
            var viewTypeRaw = payload.GetNullableString("view_type")?.Trim();
            int? queryType = null;
            if (!string.IsNullOrWhiteSpace(viewTypeRaw))
            {
                queryType = viewTypeRaw.ToLowerInvariant() switch
                {
                    "public" => 0,
                    "advanced_find" => 1,
                    "associated" => 2,
                    "quick_find" => 4,
                    "lookup" => 64,
                    _ => null
                };
                if (!queryType.HasValue)
                {
                    return (null, McpToolResults.Error(
                        $"Invalid payload.view_type '{viewTypeRaw}'.",
                        "Valid values: 'public', 'associated', 'quick_find', 'lookup', 'advanced_find'."));
                }
            }

            var columns = new ColumnSet("name", "returnedtypecode", "layoutxml", "fetchxml", "querytype", "isdefault", "statecode", "ismanaged", "iscustomizable");

            if (viewId.HasValue && viewId.Value != Guid.Empty)
            {
                if (!string.IsNullOrWhiteSpace(viewName) || queryType.HasValue)
                    return (null, McpToolResults.Error($"View {action} selects by GUID in id. Omit name and payload.view_type."));

                var query = new QueryExpression("savedquery") { ColumnSet = columns, TopCount = 1 };
                query.Criteria.AddCondition("savedqueryid", ConditionOperator.Equal, viewId.Value);
                var found = DraftReader.Read(orgService, query)?.Entities?.FirstOrDefault();
                if (found == null)
                {
                    var personalQuery = new QueryExpression("userquery")
                    {
                        ColumnSet = new ColumnSet("userqueryid", "name"),
                        TopCount = 1
                    };
                    personalQuery.Criteria.AddCondition("userqueryid", ConditionOperator.Equal, viewId.Value);
                    var personalView = orgService.RetrieveMultiple(personalQuery)?.Entities?.FirstOrDefault();
                    if (personalView != null)
                    {
                        var personalName = personalView.GetAttributeValue<string>("name") ?? viewId.Value.ToString("D");
                        return (null, McpToolResults.Error(
                            $"View '{personalName}' ({viewId.Value:D}) is a Personal View (userquery). Action '{action}' is not supported on Personal Views because Dataverse customcontroldefaultconfig has no userquery lookup — never use userqueryid as savedqueryid.",
                            "Use custom control actions only on System Views (savedquery)."));
                    }
                    return (null, McpToolResults.Error($"No system view found with ID '{viewId.Value:D}'."));
                }
                return (found, null);
            }

            if (string.IsNullOrWhiteSpace(entityName) || (!queryType.HasValue && string.IsNullOrWhiteSpace(viewName)))
            {
                return (null, McpToolResults.Error(
                    $"View {action} requires either a System View GUID in id, or entity_name with name or payload.view_type.",
                    "Pass id='<view GUID>', or pass entity_name='<table>' with name='<view name>' or payload.view_type='associated'."));
            }

            var entityLogical = entityName.Trim().ToLowerInvariant();
            var listQuery = new QueryExpression("savedquery") { ColumnSet = columns };
            listQuery.Criteria.AddCondition("returnedtypecode", ConditionOperator.Equal, entityLogical);
            if (queryType.HasValue)
                listQuery.Criteria.AddCondition("querytype", ConditionOperator.Equal, queryType.Value);
            if (!string.IsNullOrWhiteSpace(viewName))
                listQuery.Criteria.AddCondition("name", ConditionOperator.Equal, viewName.Trim());

            var matches = DraftReader.Read(orgService, listQuery)?.Entities?.ToList() ?? [];
            if (matches.Count == 0)
            {
                var scope = queryType.HasValue ? $"view_type='{viewTypeRaw}'" : $"name='{viewName}'";
                return (null, McpToolResults.Error($"No system view found on '{entityLogical}' matching {scope}."));
            }

            if (matches.Count > 1 && queryType.HasValue && string.IsNullOrWhiteSpace(viewName))
            {
                var active = matches.Where(m => m.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0).ToList();
                if (active.Count > 0)
                    matches = active;
                if (matches.Count > 1)
                {
                    var defaults = matches.Where(m => m.GetAttributeValue<bool?>("isdefault") == true).ToList();
                    if (defaults.Count == 1)
                        matches = defaults;
                }
            }

            if (matches.Count > 1)
            {
                var candidates = string.Join(", ", matches.Select(m => $"'{m.GetAttributeValue<string>("name")}' ({m.Id:D})"));
                return (null, McpToolResults.Error(
                    $"Multiple system views matched on '{entityLogical}': {candidates}.",
                    "Specify the exact view GUID in id or pass name to disambiguate."));
            }

            return (matches[0], null);
        }

        internal static List<object> ExtractCustomControls(string? layoutXml) =>
            PowerAppsGridControlBuilder.ExtractCustomControls(layoutXml);
    }
}
