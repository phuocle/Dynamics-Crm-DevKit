#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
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

                var customLayoutXml = payload.GetNullableString("layoutxml")?.Trim();
                string layoutXml;
                if (!string.IsNullOrWhiteSpace(customLayoutXml))
                {
                    layoutXml = ViewXmlHelper.StripXmlDeclaration(customLayoutXml);
                    var (layoutErrors, _) = ViewXmlHelper.ValidateLayoutXml(layoutXml);
                    if (layoutErrors.Count > 0)
                        return McpToolResults.Error($"Personal View LayoutXML failed validation: {layoutErrors[0]}");
                    var syncErrors = ViewXmlHelper.ValidateSync(fetchXml, layoutXml);
                    if (syncErrors.Count > 0)
                        return McpToolResults.Error($"Personal View LayoutXML failed FetchXML sync check: {syncErrors[0]}");
                }
                else
                {
                    layoutXml = BuildLayoutFromFetch(fetchXml, entity.PrimaryIdAttribute ?? $"{logicalName}id", entity.ObjectTypeCode ?? 0);
                }

                var cellUpdatesJson = payload.GetJsonString("cell_updates_json");
                if (!string.IsNullOrWhiteSpace(cellUpdatesJson))
                {
                    var viewHelper = new ManageViewTool(connection.OrgService, connection.Options, connection.Context, connection.WebApi);
                    var (patchedLayout, patchError, _) = viewHelper.ApplyCellUpdatesForCreate(
                        logicalName, viewName.Trim(), fetchXml, layoutXml, cellUpdatesJson, !string.IsNullOrWhiteSpace(customLayoutXml));
                    if (patchError != null)
                        return patchError;

                    layoutXml = patchedLayout;
                }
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
            CancellationToken cancellationToken,
            Func<Task<string>>? resolveWorkspace = null)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var q = new QueryExpression("userquery")
                {
                    ColumnSet = new ColumnSet("userqueryid", "name", "returnedtypecode", "description", "querytype", "fetchxml", "layoutxml"),
                    TopCount = 1
                };
                q.Criteria.AddCondition("userqueryid", ConditionOperator.Equal, viewId);
                var view = orgService.RetrieveMultiple(q)?.Entities?.FirstOrDefault();
                if (view == null)
                    return McpToolResults.Error($"Personal View '{viewId:D}' was not found.");

                var viewName = view.GetAttributeValue<string>("name") ?? viewId.ToString("D");
                var entity = view.GetAttributeValue<string>("returnedtypecode") ?? "";
                var envHost = connection.ConnectionInfo.ConnectedOrgUri?.Host;

                int sharedCount = 0;
                var sharedPrincipals = new List<object>();
                try
                {
                    var shareQuery = new QueryExpression("principalobjectaccess")
                    {
                        ColumnSet = new ColumnSet("principalobjectaccessid", "principalid", "principaltypecode", "accessrightsmask"),
                        TopCount = 50
                    };
                    shareQuery.Criteria.AddCondition("objectid", ConditionOperator.Equal, viewId);
                    var poaRows = orgService.RetrieveMultiple(shareQuery)?.Entities;
                    if (poaRows != null)
                    {
                        sharedCount = poaRows.Count;
                        foreach (var poa in poaRows)
                        {
                            sharedPrincipals.Add(new
                            {
                                principalId = poa.GetAttributeValue<Guid?>("principalid"),
                                principalType = poa.GetAttributeValue<string>("principaltypecode") ?? poa.GetAttributeValue<int?>("principaltypecode")?.ToString(),
                                accessRightsMask = poa.GetAttributeValue<int?>("accessrightsmask")
                            });
                        }
                    }
                }
                catch
                {
                    // Best-effort share inspection (principalobjectaccess may not be queryable for non-admins)
                }

                var shareWarning = sharedCount > 0
                    ? $" WARNING: This Personal View is currently shared with {sharedCount} user(s)/team(s)."
                    : "";

                object Details(string status, string? backupPath = null) => new
                {
                    action = "delete",
                    isPersonalView = true,
                    status,
                    viewId,
                    name = viewName,
                    entity,
                    sharedPrincipalCount = sharedCount,
                    backupPath,
                    environment = connection.EnvFolderName,
                    environmentHost = envHost
                };

                var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
                if (dryRun)
                    return McpToolResults.DryRun(
                        $"Would back up and permanently delete Personal View '{viewName}' ({viewId:D}) on '{entity}'.{shareWarning}",
                        Details("not_executed"));

                if ((askUser == null && !connection.Context.ElicitationPolicy.AllowsWhenUnsupported) ||
                    (!connection.Context.ElicitationPolicy.BypassAll && string.IsNullOrWhiteSpace(envHost)))
                    return InteractiveConfirmation.BuildUnavailableResult($"Deleting Personal View '{viewName}'", Details("confirmation_unavailable"));

                var shortShare = sharedCount > 0 ? $"Shared with {sharedCount} user(s)/team(s). " : "";
                var confirmation = await InteractiveConfirmation.RequestAsync(askUser,
                    $"Delete Personal View \"{viewName}\" on \"{entity}\" in {connection.EnvFolderName}?\n" +
                    $"{shortShare}Backup saved automatically.",
                    "confirmDeletePersonalView", "Yes, delete Personal View", cancellationToken,
                    connection.Context.ElicitationPolicy).ConfigureAwait(false);

                if (confirmation.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(confirmation, $"Deleting Personal View '{viewName}'", Details("confirmation_unavailable"));

                cancellationToken.ThrowIfCancellationRequested();
                var reporter = McpProgressContext.Current;
                await McpDeletePipeline.ReportStageAsync(reporter, 20, $"Backing up Personal View '{viewName}'...", cancellationToken).ConfigureAwait(false);
                var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
                var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                    workspace,
                    connection.EnvFolderName,
                    McpUndoPipeline.ResolveHost(orgService, envHost),
                    tool: "manage_ui",
                    resource: "view",
                    action: "delete",
                    objectId: viewId,
                    objectName: viewName,
                    undoSupported: true,
                    suffixWithExt: "delete.personal-view.json",
                    data: new
                    {
                        backedUpAtUtc = DateTime.UtcNow,
                        isPersonalView = true,
                        viewId,
                        name = viewName,
                        entity,
                        description = view.GetAttributeValue<string>("description"),
                        queryType = view.GetAttributeValue<int?>("querytype") ?? 0,
                        fetchXml = view.GetAttributeValue<string>("fetchxml"),
                        layoutXml = view.GetAttributeValue<string>("layoutxml"),
                        sharedPrincipalCount = sharedCount,
                        sharedPrincipals
                    });

                await McpDeletePipeline.ReportStageAsync(reporter, 55, $"Deleting Personal View '{viewName}'...", cancellationToken).ConfigureAwait(false);
                DataverseMutationExecutor.Delete(connection.Context, orgService, "userquery", viewId);
                await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted Personal View '{viewName}'.", cancellationToken).ConfigureAwait(false);
                return McpToolResults.Success($"Deleted Personal View '{viewName}' ({viewId:D}) on '{entity}'. Backup saved to '{backupPath}'.", Details("deleted", backupPath));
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
                var source = DraftReader.Read(orgService, q)?.Entities?.FirstOrDefault();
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
                var published = false;
                if (!isPersonalView)
                {
                    if (!string.IsNullOrWhiteSpace(solutionName))
                        addedToSolution = SolutionComponentCreateHelper.AddExistingComponent(
                            connection.Context, orgService, createdId, SavedQueryComponentType, solutionName.Trim()).IsAddToSolution;
                    published = PublishHelper.PublishEntity(connection.Context, orgService, entity);
                }

                return McpToolResults.Success(
                    $"Copied {kind} '{sourceName}' ({sourceViewId:D}) to '{trimmedName}' ({createdId:D}) on '{entity}'{(isPersonalView ? "." : PublishHelper.Suffix(published))}",
                    new { action = "copy", isPersonalView, status = isPersonalView ? "created" : PublishHelper.Status(published, "created"), sourceViewId, sourceName, viewId = createdId, name = trimmedName, entity, published, isAddToSolution = addedToSolution });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static CallToolResult SetPersonalViewState(
            ConnectionBundle connection,
            Guid viewId,
            string? entityName,
            McpPayload payload,
            string? solutionName,
            CancellationToken cancellationToken = default)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!string.IsNullOrWhiteSpace(solutionName))
                    return McpToolResults.Error("solution_name is not supported for Personal Views (userquery).");

                if (viewId == Guid.Empty)
                    return McpToolResults.Error(
                        "A valid Personal View (userquery) GUID is required for action='set_state'.",
                        "Use manage_ui(resource='view', action='list') with payload.is_personal_view=true, then pass its GUID as id.");

                var requestedState = payload.GetNullableString("state")?.Trim().ToLowerInvariant();
                if (requestedState is not ("active" or "inactive"))
                    return McpToolResults.Error("payload.state must be 'active' or 'inactive' for action='set_state'.");

                var activate = requestedState == "active";
                var targetState = activate ? 0 : 1;

                int targetStatus;
                if (payload.HasKey("status_code") || payload.HasKey("statuscode"))
                {
                    var key = payload.HasKey("status_code") ? "status_code" : "statuscode";
                    var rawStatus = payload.GetNullableLong(key);
                    if (!rawStatus.HasValue || rawStatus.Value is not (1 or 2 or 3))
                        return McpToolResults.Error($"payload.{key} must be 1 (Active), 2 (Inactive), or 3 (All) for Personal View (userquery) set_state.");
                    targetStatus = checked((int)rawStatus.Value);
                    if (activate && targetStatus == 2)
                        return McpToolResults.Error($"payload.{key}=2 (Inactive) is not compatible with payload.state='active'. Use 1 (Active) or 3 (All).");
                    if (!activate && targetStatus != 2)
                        return McpToolResults.Error($"payload.{key}={targetStatus} is not compatible with payload.state='inactive'. Use 2 (Inactive).");
                }
                else
                {
                    targetStatus = activate ? 1 : 2;
                }

                var query = new QueryExpression("userquery")
                {
                    ColumnSet = new ColumnSet("userqueryid", "name", "returnedtypecode", "statecode", "statuscode", "querytype"),
                    TopCount = 1
                };
                query.Criteria.AddCondition("userqueryid", ConditionOperator.Equal, viewId);
                var view = orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
                if (view == null)
                {
                    var sysCheck = new QueryExpression("savedquery")
                    {
                        ColumnSet = new ColumnSet("savedqueryid"),
                        TopCount = 1
                    };
                    sysCheck.Criteria.AddCondition("savedqueryid", ConditionOperator.Equal, viewId);
                    if (orgService.RetrieveMultiple(sysCheck)?.Entities?.Count > 0)
                        return McpToolResults.Error(
                            $"View '{viewId:D}' is a System View (savedquery), not a Personal View (userquery).",
                            "Omit is_personal_view / scope='personal' to change state of a Public System View.");

                    return McpToolResults.Error(
                        $"Personal View '{viewId:D}' was not found.",
                        "Use manage_ui(resource='view', action='list') with payload.is_personal_view=true to find valid Personal View IDs.");
                }

                var actualEntity = view.GetAttributeValue<string>("returnedtypecode") ?? "";
                if (!string.IsNullOrWhiteSpace(entityName))
                {
                    var resolvedEntity = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), "manage_ui(resource='view')");
                    if (!resolvedEntity.IsSuccess || !string.Equals(resolvedEntity.Value.LogicalName, actualEntity, StringComparison.OrdinalIgnoreCase))
                        return McpToolResults.Error(
                            $"Personal View '{viewId:D}' belongs to table '{actualEntity}', not '{entityName.Trim()}'.",
                            "Pass the view's table in entity_name or omit it to select by GUID.");
                }

                var viewName = view.GetAttributeValue<string>("name") ?? viewId.ToString("D");
                var currentState = view.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var currentStatus = view.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                var queryType = view.GetAttributeValue<int?>("querytype") ?? 0;
                var label = $"Personal View '{viewName}' ({viewId:D})";

                object BuildDetails(string status, int? stateVal, int? statusVal, bool? isActiveVal) => new
                {
                    action = "set_state",
                    status,
                    entity = actualEntity,
                    viewId = viewId.ToString("D"),
                    viewName,
                    queryType,
                    source = "personal",
                    isPersonalView = true,
                    requestedState,
                    stateCode = stateVal,
                    statusCode = statusVal,
                    isActive = isActiveVal,
                    published = false
                };

                if (currentState == targetState && (!currentStatus.HasValue || currentStatus.Value == targetStatus))
                {
                    var unchanged = $"{label} is already {requestedState} (statecode={targetState}, statuscode={targetStatus}).";
                    var details = BuildDetails("no_changes", currentState, currentStatus ?? targetStatus, currentState == 0);
                    return (connection.Options.DryRun || connection.Context.MutationsBlocked)
                        ? McpToolResults.DryRun(unchanged, details)
                        : McpToolResults.Success(unchanged, details);
                }

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would set {label} to {requestedState} (statecode={targetState}, statuscode={targetStatus}) on userquery.",
                        BuildDetails("not_executed", currentState, currentStatus, currentState.HasValue ? currentState == 0 : null));
                }

                var updateRequest = new UpdateRequest
                {
                    Target = new Entity("userquery", viewId)
                    {
                        ["statecode"] = new OptionSetValue(targetState),
                        ["statuscode"] = new OptionSetValue(targetStatus)
                    }
                };
                DataverseMutationExecutor.Execute(connection.Context, orgService, updateRequest);

                // Read back updated state from userquery to confirm persisted values
                var verifyQuery = new QueryExpression("userquery")
                {
                    ColumnSet = new ColumnSet("userqueryid", "statecode", "statuscode"),
                    TopCount = 1
                };
                verifyQuery.Criteria.AddCondition("userqueryid", ConditionOperator.Equal, viewId);
                var updated = orgService.RetrieveMultiple(verifyQuery)?.Entities?.FirstOrDefault();
                var persistedState = updated?.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? targetState;
                var persistedStatus = updated?.GetAttributeValue<OptionSetValue>("statuscode")?.Value ?? targetStatus;

                return McpToolResults.Success(
                    $"Set {label} to {requestedState} (statecode={persistedState}, statuscode={persistedStatus}).",
                    BuildDetails("state_changed", persistedState, persistedStatus, persistedState == 0));
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message);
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
