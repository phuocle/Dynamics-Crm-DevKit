#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class SolutionManagement
    {
        internal static readonly string[] AdditionalSolutionKeys =
        [
            "settings_file", "settings_json", "export_settings",
            "import_job_id", "async_operation_id",
            "from_date", "to_date", "status", "operation", "page", "cursor"
        ];

        private static readonly Dictionary<string, string> ExportSettingCanonicalNames = new(StringComparer.OrdinalIgnoreCase)
        {
            [McpPayload.NormalizeKey("ExportAutoNumberingSettings")] = "ExportAutoNumberingSettings",
            [McpPayload.NormalizeKey("ExportCalendarSettings")] = "ExportCalendarSettings",
            [McpPayload.NormalizeKey("ExportCustomizationSettings")] = "ExportCustomizationSettings",
            [McpPayload.NormalizeKey("ExportEmailTrackingSettings")] = "ExportEmailTrackingSettings",
            [McpPayload.NormalizeKey("ExportGeneralSettings")] = "ExportGeneralSettings",
            [McpPayload.NormalizeKey("ExportMarketingSettings")] = "ExportMarketingSettings",
            [McpPayload.NormalizeKey("ExportOutlookSynchronizationSettings")] = "ExportOutlookSynchronizationSettings",
            [McpPayload.NormalizeKey("ExportRelationshipRoles")] = "ExportRelationshipRoles",
            [McpPayload.NormalizeKey("ExportIsvConfig")] = "ExportIsvConfig",
            [McpPayload.NormalizeKey("ExportSales")] = "ExportSales",
            [McpPayload.NormalizeKey("ExportExternalApplications")] = "ExportExternalApplications"
        };

        private static readonly Regex VersionPattern = new(@"^\d+\.\d+\.\d+\.\d+$", RegexOptions.CultureInvariant);
        private static readonly Regex UniqueNamePattern = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);
        private static readonly HashSet<string> ProtectedSystemSolutions = new(StringComparer.OrdinalIgnoreCase)
        {
            "Default", "Active", "Basic", "System"
        };

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string action,
            string? target,
            McpPayload payload,
            Func<Task<string?>> getWorkspaceFolder,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var normalizedAction = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();
            if (normalizedAction is not ("list" or "detail" or "create" or "update" or "export" or "import" or "clone_patch" or "clone_solution" or "delete" or "undo" or "add_component" or "remove_component" or "preflight_upgrade" or "apply_upgrade" or "stage_and_upgrade" or "uninstall" or "history" or "import_log" or "validate_settings"))
                return McpToolResults.Error($"Invalid action '{action?.Trim()}' for resource 'solution'.",
                    "Valid actions: 'list' (default), 'detail', 'create', 'update', 'add_component', 'remove_component', 'export', 'import', 'validate_settings', 'history', 'import_log', 'clone_patch', 'clone_solution', 'preflight_upgrade', 'apply_upgrade', 'stage_and_upgrade', 'uninstall', 'delete', 'undo', 'remove_active_layer'.");

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return normalizedAction switch
                {
                    "list" => HandleList(connection.OrgService, payload),
                    "detail" => HandleDetail(connection.OrgService, target, payload),
                    "create" => HandleCreate(connection, payload),
                    "update" => HandleUpdate(connection, target, payload),
                    "add_component" => HandleAddComponent(connection, target, payload),
                    "remove_component" => HandleRemoveComponent(connection, target, payload),
                    "export" => await HandleExportAsync(connection, target, payload, getWorkspaceFolder, cancellationToken).ConfigureAwait(false),
                    "import" => await SolutionImportOperations.HandleImportAsync(connection, payload, getWorkspaceFolder, askUser, cancellationToken).ConfigureAwait(false),
                    "validate_settings" => await SolutionImportOperations.HandleValidateSettingsAsync(payload, getWorkspaceFolder, cancellationToken).ConfigureAwait(false),
                    "history" => SolutionHistoryInspector.InspectHistory(connection.OrgService, target, payload, cancellationToken),
                    "import_log" => SolutionHistoryInspector.InspectImportLog(connection.OrgService, target, payload, cancellationToken),
                    "clone_patch" => await HandleCloneAsync(connection, target, payload, isPatch: true, askUser, cancellationToken).ConfigureAwait(false),
                    "clone_solution" => await HandleCloneAsync(connection, target, payload, isPatch: false, askUser, cancellationToken).ConfigureAwait(false),
                    "preflight_upgrade" => SolutionUpgradeOperations.HandlePreflightUpgrade(connection, target, payload),
                    "apply_upgrade" => await SolutionUpgradeOperations.HandleApplyUpgradeAsync(connection, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "stage_and_upgrade" => await SolutionUpgradeOperations.HandleStageAndUpgradeAsync(connection, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "uninstall" => await SolutionUpgradeOperations.HandleUninstallAsync(connection, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "undo" => await HandleUndoAsync(connection, payload, getWorkspaceFolder, cancellationToken).ConfigureAwait(false),
                    _ => await HandleDeleteAsync(connection, target, payload, getWorkspaceFolder, askUser, cancellationToken).ConfigureAwait(false)
                };
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message, "Check payload types and retry. Call read_instruction(name='docs://instructions_for_manage_admin', section='solution_lifecycle') for the solution fields and examples.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult HandleList(IOrganizationService orgService, McpPayload payload)
        {
            var includeManaged = payload.GetBool("include_managed", false);
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 50), 1, 500);

            var query = new QueryExpression("solution")
            {
                ColumnSet = new ColumnSet("solutionid", "uniquename", "friendlyname", "description", "version", "ismanaged", "publisherid", "installedon"),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("isvisible", ConditionOperator.Equal, true) }
                },
                Orders = { new OrderExpression("friendlyname", OrderType.Ascending) }
            };
            if (!includeManaged)
                query.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, false);

            var pubLink = query.AddLink("publisher", "publisherid", "publisherid", JoinOperator.LeftOuter);
            pubLink.EntityAlias = "pub";
            pubLink.Columns = new ColumnSet("uniquename", "friendlyname", "customizationprefix");

            var rows = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            var items = rows.Take(maxRecords).Select(FormatSolution).ToArray();

            return McpToolResults.Success(
                $"Found {rows.Count} solution(s)" + (rows.Count > items.Length ? $" (showing {items.Length})." : "."),
                new
                {
                    action = "list",
                    status = "success",
                    includeManaged,
                    totalCount = rows.Count,
                    truncated = rows.Count > items.Length,
                    solutions = items
                });
        }

        private static CallToolResult HandleDetail(IOrganizationService orgService, string? target, McpPayload payload)
        {
            var selector = !string.IsNullOrWhiteSpace(target) ? target.Trim() : payload.GetString("unique_name");
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("target is required for solution detail.",
                    "Pass the solution GUID, unique name, or display name in target.");

            var (solution, error) = ResolveSolution(orgService, selector);
            if (error != null)
                return error;

            var compQuery = new QueryExpression("solutioncomponent")
            {
                ColumnSet = new ColumnSet("componenttype"),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("solutionid", ConditionOperator.Equal, solution!.Id) }
                }
            };
            var components = orgService.RetrieveMultiple(compQuery)?.Entities?.ToList() ?? [];
            var byType = components
                .GroupBy(c => c.GetAttributeValue<OptionSetValue>("componenttype")?.Value ?? 0)
                .OrderBy(g => g.Key)
                .Select(g => new { componentType = g.Key, count = g.Count() })
                .ToArray();

            return McpToolResults.Success(
                $"Solution '{solution.GetAttributeValue<string>("friendlyname")}' ({solution.GetAttributeValue<string>("uniquename")}) v{solution.GetAttributeValue<string>("version")} — {components.Count} component(s).",
                new
                {
                    action = "detail",
                    status = "success",
                    solution = FormatSolution(solution),
                    componentCount = components.Count,
                    componentsByType = byType
                });
        }

        private static CallToolResult HandleCreate(ConnectionBundle connection, McpPayload payload)
        {
            var displayName = payload.GetString("display_name");
            if (string.IsNullOrWhiteSpace(displayName))
                return McpToolResults.Error("payload.display_name is required for solution create.");

            var publisherInput = payload.GetString("publisher");
            if (string.IsNullOrWhiteSpace(publisherInput))
                return McpToolResults.Error("payload.publisher is required for solution create.",
                    "Pass a publisher GUID, unique name, display name, or prefix. Call manage_admin(resource='publisher', action='list') to discover publishers.");

            var (publisher, pubError) = PublisherManagement.ResolvePublisher(connection.OrgService, publisherInput);
            if (pubError != null)
                return pubError;

            var uniqueName = payload.GetString("unique_name");
            if (string.IsNullOrWhiteSpace(uniqueName))
                uniqueName = DeriveUniqueName(displayName);
            else if (!UniqueNamePattern.IsMatch(uniqueName))
                return McpToolResults.Error($"Invalid payload.unique_name '{uniqueName}'.",
                    "unique_name must start with an ASCII letter or underscore and contain only ASCII letters, digits, and underscores.");

            var version = payload.GetString("version", "1.0.0.0");
            if (!VersionPattern.IsMatch(version))
                return McpToolResults.Error($"Invalid payload.version '{version}'.",
                    "Version must follow four-part numeric format 'major.minor.build.revision' (e.g. '1.0.0.0').");

            var description = payload.GetString("description");

            var existing = connection.OrgService.RetrieveMultiple(new QueryExpression("solution")
            {
                ColumnSet = new ColumnSet("solutionid", "uniquename"),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("uniquename", ConditionOperator.Equal, uniqueName) }
                },
                TopCount = 1
            })?.Entities;
            if (existing is { Count: > 0 })
                return McpToolResults.Error($"A solution with unique name '{uniqueName}' already exists.");

            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            var publisherPrefix = publisher!.GetAttributeValue<string>("customizationprefix");
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would create unmanaged solution '{displayName}' (uniqueName='{uniqueName}', version='{version}', publisher='{publisher.GetAttributeValue<string>("uniquename")}', prefix='{publisherPrefix}').",
                    new
                    {
                        action = "create",
                        status = "not_executed",
                        uniqueName,
                        displayName,
                        description = string.IsNullOrWhiteSpace(description) ? null : description,
                        version,
                        publisherId = publisher.Id,
                        publisherUniqueName = publisher.GetAttributeValue<string>("uniquename"),
                        publisherPrefix
                    });
            }

            var entity = new Entity("solution")
            {
                ["uniquename"] = uniqueName,
                ["friendlyname"] = displayName,
                ["version"] = version,
                ["publisherid"] = new EntityReference("publisher", publisher.Id)
            };
            if (!string.IsNullOrWhiteSpace(description))
                entity["description"] = description;

            var id = DataverseMutationExecutor.Create(connection.Context, connection.OrgService, entity);
            return McpToolResults.Success(
                $"Created unmanaged solution '{displayName}' (uniqueName='{uniqueName}', prefix='{publisherPrefix}', id={id:D}).",
                new
                {
                    action = "create",
                    status = "created",
                    solutionId = id,
                    uniqueName,
                    displayName,
                    description = string.IsNullOrWhiteSpace(description) ? null : description,
                    version,
                    publisherId = publisher.Id,
                    publisherUniqueName = publisher.GetAttributeValue<string>("uniquename"),
                    publisherPrefix
                });
        }

        private static CallToolResult HandleUpdate(ConnectionBundle connection, string? target, McpPayload payload)
        {
            var selector = !string.IsNullOrWhiteSpace(target) ? target.Trim() : payload.GetString("unique_name");
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("target is required for solution update.",
                    "Pass the solution GUID, unique name, or display name in target.");

            var (solution, error) = ResolveSolution(connection.OrgService, selector);
            if (error != null)
                return error;

            var guardError = EnsureMutableUnmanagedCustomSolution(solution!, "update");
            if (guardError != null)
                return guardError;

            var update = new Entity("solution", solution!.Id);
            var changes = new Dictionary<string, object?>();

            if (payload.HasKey("display_name"))
            {
                var displayName = payload.GetString("display_name");
                if (string.IsNullOrWhiteSpace(displayName))
                    return McpToolResults.Error("payload.display_name cannot be empty.");
                if (!string.Equals(displayName, solution.GetAttributeValue<string>("friendlyname"), StringComparison.Ordinal))
                {
                    update["friendlyname"] = displayName;
                    changes["displayName"] = displayName;
                }
            }

            if (payload.HasKey("description"))
            {
                var desc = payload.GetNullableString("description") ?? "";
                if (!string.Equals(desc, solution.GetAttributeValue<string>("description") ?? "", StringComparison.Ordinal))
                {
                    update["description"] = desc;
                    changes["description"] = desc;
                }
            }

            if (payload.HasKey("version"))
            {
                var version = payload.GetString("version");
                if (!VersionPattern.IsMatch(version))
                    return McpToolResults.Error($"Invalid payload.version '{version}'.",
                        "Version must follow four-part numeric format 'major.minor.build.revision' (e.g. '1.0.1.0').");
                if (!string.Equals(version, solution.GetAttributeValue<string>("version"), StringComparison.Ordinal))
                {
                    update["version"] = version;
                    changes["version"] = version;
                }
            }

            if (changes.Count == 0)
                return McpToolResults.Success("Solution already matches the requested values.", new
                {
                    action = "update",
                    status = "no_changes",
                    solutionId = solution.Id,
                    uniqueName = solution.GetAttributeValue<string>("uniquename")
                });

            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would update solution '{solution.GetAttributeValue<string>("uniquename")}' ({string.Join(", ", changes.Keys)}).",
                    new
                    {
                        action = "update",
                        status = "not_executed",
                        solutionId = solution.Id,
                        uniqueName = solution.GetAttributeValue<string>("uniquename"),
                        changes
                    });
            }

            DataverseMutationExecutor.Update(connection.Context, connection.OrgService, update);
            return McpToolResults.Success(
                $"Updated solution '{solution.GetAttributeValue<string>("uniquename")}'.",
                new
                {
                    action = "update",
                    status = "updated",
                    solutionId = solution.Id,
                    uniqueName = solution.GetAttributeValue<string>("uniquename"),
                    changes
                });
        }

        private static CallToolResult HandleAddComponent(ConnectionBundle connection, string? target, McpPayload payload)
        {
            var selector = target?.Trim();
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("target (or solution_name) is required for solution add_component.",
                    "Pass the unmanaged solution GUID, unique name, or display name in target or solution_name.");

            var componentIdRaw = payload.GetJsonElement("component_id");
            if (componentIdRaw is not { ValueKind: JsonValueKind.String } ||
                !Guid.TryParse(componentIdRaw.Value.GetString(), out var componentId) || componentId == Guid.Empty)
                return McpToolResults.Error("payload.component_id must be a non-empty GUID string.");

            var componentTypeRaw = payload.GetJsonElement("component_type");
            if (componentTypeRaw is not { ValueKind: JsonValueKind.Number } ||
                !componentTypeRaw.Value.TryGetInt32(out var componentType) || componentType <= 0)
                return McpToolResults.Error("payload.component_type must be a positive 32-bit integer.");

            var addRequiredComponents = payload.GetBool("add_required_components", false);
            var doNotIncludeSubcomponents = payload.GetBool("do_not_include_subcomponents", componentType == 1);
            var includedComponentSettingsValues = payload.GetStringArray("included_component_settings_values");

            var (solution, error) = ResolveSolution(connection.OrgService, selector);
            if (error != null)
                return error;

            var guardError = EnsureMutableUnmanagedCustomSolution(solution!, "add_component");
            if (guardError != null)
                return guardError;

            var uniqueName = solution!.GetAttributeValue<string>("uniquename") ?? "";
            if (SolutionComponentCreateHelper.IsComponentInSolution(connection.OrgService, solution.Id, componentId, componentType))
            {
                return McpToolResults.Success(
                    $"Component {componentId:D} (type {componentType}) is already in solution '{uniqueName}'.",
                    new
                    {
                        action = "add_component",
                        status = "no_changes",
                        solutionId = solution.Id,
                        solutionUniqueName = uniqueName,
                        componentId,
                        componentType,
                        addedToSolution = false
                    });
            }

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would add component {componentId:D} (type {componentType}) to unmanaged solution '{uniqueName}'.",
                    new
                    {
                        action = "add_component",
                        status = "not_executed",
                        solutionId = solution.Id,
                        solutionUniqueName = uniqueName,
                        componentId,
                        componentType,
                        addRequiredComponents,
                        doNotIncludeSubcomponents,
                        includedComponentSettingsValues,
                        addedToSolution = false
                    });
            }

            var addResult = SolutionComponentCreateHelper.AddExistingComponent(
                connection.Context,
                connection.OrgService,
                componentId,
                componentType,
                uniqueName,
                addRequiredComponents,
                doNotIncludeSubcomponents,
                includedComponentSettingsValues);

            if (!addResult.IsAddToSolution)
                return McpToolResults.Error(
                    $"Failed to add component {componentId:D} (type {componentType}) to solution '{uniqueName}': {addResult.AddToSolutionWarning}",
                    BuildAddComponentFailureHint(componentType, addResult.AddToSolutionWarning));

            return McpToolResults.Success(
                $"Added component {componentId:D} (type {componentType}) to solution '{uniqueName}'.",
                new
                {
                    action = "add_component",
                    status = "added",
                    solutionId = solution.Id,
                    solutionUniqueName = uniqueName,
                    componentId,
                    componentType,
                    addRequiredComponents,
                    doNotIncludeSubcomponents,
                    includedComponentSettingsValues,
                    addedToSolution = true
                });
        }

        internal static string? BuildAddComponentFailureHint(int componentType, string? warning)
        {
            var isInvalidComponentType = !string.IsNullOrWhiteSpace(warning) &&
                warning.Contains("Invalid component type provided", StringComparison.OrdinalIgnoreCase);

            if (componentType == 44)
            {
                return "Component type 44 (Duplicate Rule / duplicaterule) is not a solution-aware component in Dataverse and cannot be added via AddSolutionComponent. Migrate Duplicate Detection Rules across environments via Data Migration / Configuration Migration Tool (CMT) instead.";
            }

            if (isInvalidComponentType)
            {
                return $"Component type {componentType} is not a solution-aware component in Dataverse and cannot be added via AddSolutionComponent. Environment-level records (such as Duplicate Detection Rules or Access Team Templates) must be migrated via Data Migration / Configuration Migration Tool (CMT) instead.";
            }

            return null;
        }

        private static CallToolResult HandleRemoveComponent(ConnectionBundle connection, string? target, McpPayload payload)
        {
            var selector = target?.Trim();
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("target (or solution_name) is required for solution remove_component.",
                    "Pass the unmanaged solution GUID, unique name, or display name in target or solution_name.");

            var componentIdRaw = payload.GetJsonElement("component_id");
            if (componentIdRaw is not { ValueKind: JsonValueKind.String } ||
                !Guid.TryParse(componentIdRaw.Value.GetString(), out var componentId) || componentId == Guid.Empty)
                return McpToolResults.Error("payload.component_id must be a non-empty GUID string.");

            var componentTypeRaw = payload.GetJsonElement("component_type");
            if (componentTypeRaw is not { ValueKind: JsonValueKind.Number } ||
                !componentTypeRaw.Value.TryGetInt32(out var componentType) || componentType <= 0)
                return McpToolResults.Error("payload.component_type must be a positive 32-bit integer.");

            var (solution, error) = ResolveSolution(connection.OrgService, selector);
            if (error != null)
                return error;

            var guardError = EnsureMutableUnmanagedCustomSolution(solution!, "remove_component");
            if (guardError != null)
                return guardError;

            var uniqueName = solution!.GetAttributeValue<string>("uniquename") ?? "";
            var existingComponent = SolutionComponentCreateHelper.GetSolutionComponent(
                connection.OrgService, solution.Id, componentId, componentType);
            if (existingComponent == null)
            {
                return McpToolResults.Success(
                    $"Component {componentId:D} (type {componentType}) is not in solution '{uniqueName}'.",
                    new
                    {
                        action = "remove_component",
                        status = "no_changes",
                        solutionId = solution.Id,
                        solutionUniqueName = uniqueName,
                        componentId,
                        componentType,
                        removedFromSolution = false
                    });
            }

            var rootComponentBehavior = existingComponent.GetAttributeValue<OptionSetValue>("rootcomponentbehavior")?.Value;
            var undoDoNotIncludeSubcomponents = rootComponentBehavior.HasValue
                ? rootComponentBehavior.Value is 1 or 2
                : componentType == 1;
            var undoMetadata = new
            {
                tool = "manage_admin",
                resource = "solution",
                action = "add_component",
                target = uniqueName,
                payload = new
                {
                    component_id = componentId.ToString("D"),
                    component_type = componentType,
                    do_not_include_subcomponents = undoDoNotIncludeSubcomponents
                }
            };

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would remove component {componentId:D} (type {componentType}) from unmanaged solution '{uniqueName}' (underlying component remains in the Default solution).",
                    new
                    {
                        action = "remove_component",
                        status = "not_executed",
                        solutionId = solution.Id,
                        solutionUniqueName = uniqueName,
                        solutionComponentId = existingComponent.Id,
                        componentId,
                        componentType,
                        rootComponentBehavior,
                        removedFromSolution = false,
                        undo = undoMetadata
                    });
            }

            try
            {
                SolutionComponentCreateHelper.RemoveExistingComponent(
                    connection.Context,
                    connection.OrgService,
                    componentId,
                    componentType,
                    uniqueName);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Failed to remove component {componentId:D} (type {componentType}) from solution '{uniqueName}': {ex.Message}");
            }

            return McpToolResults.Success(
                $"Removed component {componentId:D} (type {componentType}) from solution '{uniqueName}'. Underlying component remains in the Default solution; re-add via action='add_component' to undo.",
                new
                {
                    action = "remove_component",
                    status = "removed",
                    solutionId = solution.Id,
                    solutionUniqueName = uniqueName,
                    solutionComponentId = existingComponent.Id,
                    componentId,
                    componentType,
                    rootComponentBehavior,
                    removedFromSolution = true,
                    undo = undoMetadata
                });
        }

        private static async Task<CallToolResult> HandleExportAsync(
            ConnectionBundle connection,
            string? target,
            McpPayload payload,
            Func<Task<string?>> getWorkspaceFolder,
            CancellationToken cancellationToken)
        {
            var selector = !string.IsNullOrWhiteSpace(target) ? target.Trim() : payload.GetString("unique_name");
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("target is required for solution export.",
                    "Pass the solution GUID, unique name, or display name in target.");

            var (exportSettings, exportSettingsError) = ParseExportSettings(payload);
            if (exportSettingsError != null)
                return exportSettingsError;

            var (solution, error) = ResolveSolution(connection.OrgService, selector);
            if (error != null)
                return error;

            var uniqueName = solution!.GetAttributeValue<string>("uniquename") ?? "";
            if (ProtectedSystemSolutions.Contains(uniqueName))
                return McpToolResults.Error($"System solution '{uniqueName}' cannot be exported via MCP.");
            if (solution.GetAttributeValue<bool>("ismanaged"))
                return McpToolResults.Error($"Solution '{uniqueName}' is managed and cannot be exported.");

            var managed = payload.GetBool("managed", false);
            var version = solution.GetAttributeValue<string>("version") ?? "1.0.0.0";
            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would export solution '{uniqueName}' v{version} as {(managed ? "managed" : "unmanaged")} zip.",
                    new
                    {
                        action = "export",
                        status = "not_executed",
                        solutionId = solution.Id,
                        uniqueName,
                        version,
                        managed,
                        exportSettings = exportSettings is { Count: > 0 } ? exportSettings : null
                    });
            }

            var workspace = await getWorkspaceFolder().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(workspace))
                workspace = WorkspaceFolderHelper.ResolveFallbackDirectory(WorkspaceFolderHelper.GetCurrentDirectory());

            var requestedOutput = payload.GetString("output_path");
            string filePath;
            if (!string.IsNullOrWhiteSpace(requestedOutput))
            {
                var fullWorkspace = Path.GetFullPath(workspace);
                var candidate = Path.IsPathRooted(requestedOutput)
                    ? Path.GetFullPath(requestedOutput)
                    : Path.GetFullPath(Path.Combine(fullWorkspace, requestedOutput));
                if (!candidate.StartsWith(fullWorkspace, StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error("payload.output_path must stay inside the active workspace directory.");
                filePath = candidate;
            }
            else
            {
                var folder = Path.Combine(workspace, ".devkit", connection.EnvFolderName, "solution");
                Directory.CreateDirectory(folder);
                var safeName = SanitizeFileName(uniqueName);
                var safeVersion = version.Replace('.', '_');
                var kind = managed ? "managed" : "unmanaged";
                var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                filePath = Path.Combine(folder, $"{safeName}_{safeVersion}_{kind}_{stamp}.zip");
            }

            cancellationToken.ThrowIfCancellationRequested();
            var reporter = McpProgressContext.Current;
            await reporter.ReportAsync(
                1, 3,
                $"Exporting {(managed ? "managed" : "unmanaged")} solution '{uniqueName}' v{version} from Dataverse...",
                force: true,
                cancellationToken).ConfigureAwait(false);

            var exportReq = new ExportSolutionRequest
            {
                SolutionName = uniqueName,
                Managed = managed
            };
            ApplyExportSettings(exportReq, exportSettings);

            ExportSolutionResponse response;
            using (reporter.StartHeartbeat($"Exporting solution '{uniqueName}' v{version}", 1, 3))
            {
                response = (ExportSolutionResponse)connection.OrgService.Execute(exportReq);
            }
            var bytes = response.ExportSolutionFile ?? Array.Empty<byte>();
            if (bytes.Length == 0)
                return McpToolResults.Error($"Dataverse returned an empty archive for solution '{uniqueName}'.");

            await reporter.ReportAsync(
                2, 3,
                $"Writing solution archive '{Path.GetFileName(filePath)}' ({bytes.Length:N0} bytes) to disk...",
                force: true,
                cancellationToken).ConfigureAwait(false);

            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllBytes(filePath, bytes);

            await reporter.ReportAsync(
                3, 3,
                $"Exported solution '{uniqueName}' v{version} ({bytes.Length:N0} bytes).",
                force: true,
                cancellationToken).ConfigureAwait(false);

            var sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            return McpToolResults.Success(
                $"Exported solution '{uniqueName}' v{version} ({(managed ? "managed" : "unmanaged")}, {bytes.Length:N0} bytes) to {filePath}.",
                new
                {
                    action = "export",
                    status = "exported",
                    solutionId = solution.Id,
                    uniqueName,
                    version,
                    managed,
                    exportSettings = exportSettings is { Count: > 0 } ? exportSettings : null,
                    savedPath = filePath,
                    fileName = Path.GetFileName(filePath),
                    sizeBytes = bytes.Length,
                    sha256
                });
        }

        private static async Task<CallToolResult> HandleCloneAsync(
            ConnectionBundle connection,
            string? target,
            McpPayload payload,
            bool isPatch,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var actionName = isPatch ? "clone_patch" : "clone_solution";
            var selector = !string.IsNullOrWhiteSpace(target) ? target.Trim() : payload.GetString("unique_name");
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error($"target is required for solution {actionName}.");

            var (solution, error) = ResolveSolution(connection.OrgService, selector);
            if (error != null)
                return error;

            var guardError = EnsureMutableUnmanagedCustomSolution(solution!, actionName);
            if (guardError != null)
                return guardError;

            var uniqueName = solution!.GetAttributeValue<string>("uniquename") ?? "";
            var currentDisplay = solution.GetAttributeValue<string>("friendlyname") ?? uniqueName;
            var currentVersion = solution.GetAttributeValue<string>("version") ?? "1.0.0.0";
            var displayName = payload.GetString("display_name", isPatch ? $"{currentDisplay} Patch" : currentDisplay);
            var targetVersion = payload.GetString("target_version", BumpVersion(currentVersion, isPatch));
            if (!VersionPattern.IsMatch(targetVersion))
                return McpToolResults.Error($"Invalid payload.target_version '{targetVersion}'.",
                    "Version must follow four-part numeric format 'major.minor.build.revision'.");

            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would run {actionName} on '{uniqueName}' (v{currentVersion} -> v{targetVersion}, displayName='{displayName}').",
                    new
                    {
                        action = actionName,
                        status = "not_executed",
                        sourceSolutionId = solution.Id,
                        parentUniqueName = uniqueName,
                        currentVersion,
                        targetVersion,
                        displayName
                    });
            }

            if (!RoleGateHelper.IsSystemAdministrator(connection.OrgService))
                return McpToolResults.Error(
                    $"Solution '{actionName}' requires the System Administrator role.",
                    "Assign System Administrator before cloning a solution or creating a patch.");

            var envName = string.IsNullOrWhiteSpace(connection.EnvFolderName) ? "default" : connection.EnvFolderName;
            var actionTitle = isPatch ? "Create patch for" : "Clone";
            var warning = isPatch
                ? $"Locks base solution \"{uniqueName}\" read-only and creates patch v{targetVersion}. Cannot be undone."
                : $"Rolls up \"{uniqueName}\" into v{targetVersion} and deletes all existing patches. Cannot be undone.";
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser, connection.Context.ElicitationPolicy,
                $"{actionTitle} solution \"{uniqueName}\" (v{currentVersion} -> v{targetVersion}) in {envName}?\n{warning}",
                isPatch ? "confirmClonePatch" : "confirmCloneSolution",
                isPatch ? "Yes, create patch" : "Yes, clone solution",
                $"Solution {actionName} on '{uniqueName}'",
                cancelledResult: new { action = actionName, status = "not_confirmed", parentUniqueName = uniqueName, targetVersion },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;

            var reporter = McpProgressContext.Current;
            await reporter.ReportAsync(
                1, 2,
                $"Running {actionName} on '{uniqueName}' (v{currentVersion} -> v{targetVersion})...",
                force: true,
                cancellationToken).ConfigureAwait(false);

            if (isPatch)
            {
                CloneAsPatchResponse resp;
                using (reporter.StartHeartbeat($"Running {actionName} on '{uniqueName}'", 1, 2))
                {
                    resp = (CloneAsPatchResponse)DataverseMutationExecutor.Execute(connection.Context, connection.OrgService,
                        new CloneAsPatchRequest
                        {
                            ParentSolutionUniqueName = uniqueName,
                            DisplayName = displayName,
                            VersionNumber = targetVersion
                        });
                }
                await reporter.ReportAsync(
                    2, 2,
                    $"Created patch solution '{displayName}' v{targetVersion}.",
                    force: true,
                    cancellationToken).ConfigureAwait(false);
                return McpToolResults.Success(
                    $"Created patch solution '{displayName}' v{targetVersion} (id={resp.SolutionId:D}).",
                    new
                    {
                        action = actionName,
                        status = "cloned",
                        solutionId = resp.SolutionId,
                        parentUniqueName = uniqueName,
                        displayName,
                        version = targetVersion
                    });
            }
            else
            {
                CloneAsSolutionResponse resp;
                using (reporter.StartHeartbeat($"Running {actionName} on '{uniqueName}'", 1, 2))
                {
                    resp = (CloneAsSolutionResponse)DataverseMutationExecutor.Execute(connection.Context, connection.OrgService,
                        new CloneAsSolutionRequest
                        {
                            ParentSolutionUniqueName = uniqueName,
                            DisplayName = displayName,
                            VersionNumber = targetVersion
                        });
                }
                await reporter.ReportAsync(
                    2, 2,
                    $"Cloned solution '{displayName}' v{targetVersion}.",
                    force: true,
                    cancellationToken).ConfigureAwait(false);
                return McpToolResults.Success(
                    $"Cloned solution '{displayName}' v{targetVersion} (id={resp.SolutionId:D}).",
                    new
                    {
                        action = actionName,
                        status = "cloned",
                        solutionId = resp.SolutionId,
                        parentUniqueName = uniqueName,
                        displayName,
                        version = targetVersion
                    });
            }
        }

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle connection,
            string? target,
            McpPayload payload,
            Func<Task<string?>> getWorkspaceFolder,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var selector = !string.IsNullOrWhiteSpace(target) ? target.Trim() : payload.GetString("unique_name");
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("target is required for solution delete.");

            var (solution, error) = ResolveSolution(connection.OrgService, selector);
            if (error != null)
                return error;

            var guardError = EnsureMutableUnmanagedCustomSolution(solution!, "delete");
            if (guardError != null)
                return guardError;

            var uniqueName = solution!.GetAttributeValue<string>("uniquename") ?? "";
            var displayName = solution.GetAttributeValue<string>("friendlyname") ?? uniqueName;
            var environment = connection.EnvFolderName;
            var environmentHost = connection.ConnectionInfo.ConnectedOrgUri?.Host;

            // Fast-fail if child patches reference this solution as parentsolutionid.
            var patches = connection.OrgService.RetrieveMultiple(new QueryExpression("solution")
            {
                ColumnSet = new ColumnSet("solutionid", "uniquename", "friendlyname", "version"),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("parentsolutionid", ConditionOperator.Equal, solution.Id) }
                }
            })?.Entities?.Where(e => e.Id != solution.Id).ToList() ?? [];
            if (patches.Count > 0)
            {
                var patchNames = patches.Select(p => p.GetAttributeValue<string>("uniquename") ?? p.Id.ToString("D")).ToArray();
                return McpToolResults.Error(
                    $"Solution '{uniqueName}' cannot be deleted because {patches.Count} child patch(es) depend on it: {string.Join(", ", patchNames)}.",
                    "Delete or clone-merge all child patches first, then retry.");
            }

            var compEntities = connection.OrgService.RetrieveMultiple(new QueryExpression("solutioncomponent")
            {
                ColumnSet = new ColumnSet("solutioncomponentid", "componenttype", "objectid", "rootcomponentbehavior"),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("solutionid", ConditionOperator.Equal, solution.Id) }
                }
            })?.Entities?.ToList() ?? [];
            var compCount = compEntities.Count;

            object Details(string status, string? backupPath = null) => new
            {
                action = "delete",
                status,
                environment,
                environmentHost,
                solutionId = solution.Id,
                uniqueName,
                displayName,
                componentCount = compCount,
                backupPath
            };

            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would delete unmanaged solution container '{displayName}' ({uniqueName}, {compCount} component reference(s)) in '{environment}' ({environmentHost}). A component manifest backup would be saved first; underlying components remain in the Default solution.",
                    Details("not_executed"));
            }

            if ((askUser == null && !connection.Context.ElicitationPolicy.AllowsWhenUnsupported) ||
                (!connection.Context.ElicitationPolicy.BypassAll && string.IsNullOrWhiteSpace(environmentHost)))
                return InteractiveConfirmation.BuildUnavailableResult(
                    $"Deleting solution '{uniqueName}'",
                    Details("confirmation_unavailable"));

            if (RoleGateHelper.EnsureSystemAdministrator(connection.OrgService) is { } roleError)
                return roleError;

            var confirmation = await InteractiveConfirmation.RequestAsync(askUser,
                $"Delete unmanaged solution \"{displayName}\" ({uniqueName}, {compCount} component(s)) in {environment}?\n" +
                "Underlying components stay in the Default solution. Backup saved automatically.",
                "confirmDeleteSolution", "Yes, delete solution", cancellationToken,
                connection.Context.ElicitationPolicy,
                requiredTextField: "confirmSolutionName",
                requiredTextTitle: $"Type '{uniqueName}' to confirm",
                expectedTextValue: uniqueName).ConfigureAwait(false);

            if (confirmation.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(confirmation, $"Deleting solution '{uniqueName}'", Details("confirmation_unavailable"));

            cancellationToken.ThrowIfCancellationRequested();
            var workspace = await getWorkspaceFolder().ConfigureAwait(false);
            var backupPath = McpDeletePipeline.SaveJsonBackup(
                workspace,
                environment,
                "solution",
                solution.Id,
                "delete.solution-manifest.json",
                new
                {
                    action = "delete",
                    savedAtUtc = DateTimeOffset.UtcNow,
                    environment,
                    environmentHost,
                    solutionId = solution.Id,
                    uniqueName,
                    displayName,
                    version = solution.GetAttributeValue<string>("version"),
                    description = solution.GetAttributeValue<string>("description"),
                    publisherId = solution.GetAttributeValue<EntityReference>("publisherid")?.Id,
                    componentCount = compCount,
                    components = compEntities.Select(c => new
                    {
                        componentType = c.GetAttributeValue<OptionSetValue>("componenttype")?.Value,
                        objectId = c.GetAttributeValue<Guid?>("objectid"),
                        rootComponentBehavior = c.GetAttributeValue<OptionSetValue>("rootcomponentbehavior")?.Value
                    }).ToArray()
                });

            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 20, $"Deleting unmanaged solution container '{uniqueName}'...", cancellationToken).ConfigureAwait(false);
            using (reporter.StartHeartbeat($"Deleting solution '{uniqueName}'", 50, 100))
            {
                DataverseMutationExecutor.Delete(connection.Context, connection.OrgService, "solution", solution.Id);
            }
            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted unmanaged solution container '{uniqueName}'.", cancellationToken).ConfigureAwait(false);
            return McpToolResults.Success($"Deleted unmanaged solution container '{displayName}' ({uniqueName}). Manifest saved to '{backupPath}'.", Details("deleted", backupPath));
        }

        private static async Task<CallToolResult> HandleUndoAsync(
            ConnectionBundle connection,
            McpPayload payload,
            Func<Task<string?>> getWorkspaceFolder,
            CancellationToken cancellationToken)
        {
            var backupPathInput = payload.GetNullableString("backup_path");
            if (string.IsNullOrWhiteSpace(backupPathInput))
                return McpToolResults.Error("payload.backup_path is required for solution undo.",
                    "Pass the .solution-manifest.json backup path returned by a previous solution delete.");

            var workspace = await getWorkspaceFolder().ConfigureAwait(false);
            var currentHost = McpUndoPipeline.ResolveHost(connection.OrgService, connection.EnvironmentHost);
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupPathInput,
                workspace,
                expectedResource: "solution",
                currentEnvironmentHost: currentHost,
                requiredExtension: ".solution-manifest.json");
            if (loadError != null || loaded == null)
                return loadError!;

            var data = loaded.Envelope.Data;
            var backupSolutionId = McpUndoPipeline.GetGuid(data, "solutionId") ?? Guid.Empty;
            var uniqueName = McpUndoPipeline.GetString(data, "uniqueName");
            var displayName = McpUndoPipeline.GetString(data, "displayName") ?? uniqueName ?? "Restored Solution";
            var version = McpUndoPipeline.GetString(data, "version") ?? "1.0.0.0";
            var description = McpUndoPipeline.GetString(data, "description");
            var publisherId = McpUndoPipeline.GetGuid(data, "publisherId") ?? Guid.Empty;

            if (string.IsNullOrWhiteSpace(uniqueName) || publisherId == Guid.Empty)
                return McpToolResults.Error($"Solution backup '{loaded.ResolvedPath}' is missing required uniqueName or publisherId.");

            var components = new List<System.Text.Json.JsonElement>();
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "components", out var compsEl) &&
                compsEl.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var c in compsEl.EnumerateArray())
                    components.Add(c);
            }

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would UNDO delete (re-create) unmanaged solution '{displayName}' ({uniqueName}, v{version}) and re-add {components.Count} component reference(s) from '{loaded.ResolvedPath}'.",
                    new { action = "undo", status = "not_executed", solutionId = backupSolutionId, uniqueName, displayName, version, componentCount = components.Count, restoredFromBackup = loaded.ResolvedPath });

            if (RoleGateHelper.EnsureSystemAdministrator(connection.OrgService) is { } roleError)
                return roleError;

            cancellationToken.ThrowIfCancellationRequested();
            var solEntity = new Entity("solution")
            {
                ["uniquename"] = uniqueName,
                ["friendlyname"] = displayName,
                ["version"] = version,
                ["publisherid"] = new EntityReference("publisher", publisherId)
            };
            if (!string.IsNullOrEmpty(description))
                solEntity["description"] = description;

            var createdId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                connection.Context, connection.OrgService, solEntity, backupSolutionId,
                out var reusedOriginalGuid, out var fallbackWarning);

            var warnings = new List<string>();
            if (!string.IsNullOrWhiteSpace(fallbackWarning))
                warnings.Add(fallbackWarning);

            var addedCount = 0;
            foreach (var comp in components)
            {
                var compType = McpUndoPipeline.GetInt(comp, "componentType");
                var objectId = McpUndoPipeline.GetGuid(comp, "objectId");
                var rootBehavior = McpUndoPipeline.GetInt(comp, "rootComponentBehavior");
                if (!compType.HasValue || !objectId.HasValue || objectId.Value == Guid.Empty) continue;
                try
                {
                    DataverseMutationExecutor.Execute(connection.Context, connection.OrgService, new AddSolutionComponentRequest
                    {
                        ComponentType = compType.Value,
                        ComponentId = objectId.Value,
                        SolutionUniqueName = uniqueName,
                        AddRequiredComponents = false,
                        DoNotIncludeSubcomponents = rootBehavior is 1 or 2
                    });
                    addedCount++;
                }
                catch (Exception ex)
                {
                    warnings.Add($"Skipped component type={compType.Value} id={objectId.Value:D}: {ex.Message}");
                }
            }

            var guidSummary = reusedOriginalGuid
                ? $"original ID ({createdId:D}) preserved"
                : $"assigned NEW ID ({createdId:D}; original {backupSolutionId:D} fallback)";
            return McpToolResults.Success(
                $"Undid delete — re-created unmanaged solution '{displayName}' ({uniqueName}, {guidSummary}) and re-added {addedCount}/{components.Count} component reference(s) from '{loaded.ResolvedPath}'.",
                new
                {
                    action = "undo",
                    status = "undone",
                    solutionId = createdId,
                    originalSolutionId = backupSolutionId,
                    reusedOriginalGuid,
                    uniqueName,
                    displayName,
                    version,
                    componentsAdded = addedCount,
                    totalComponents = components.Count,
                    warnings = warnings.Count > 0 ? warnings : null,
                    restoredFromBackup = loaded.ResolvedPath
                });
        }

        private static (Dictionary<string, bool>? Settings, CallToolResult? Error) ParseExportSettings(McpPayload payload)
        {
            if (!payload.TryGetNode("export_settings", out var node) || node == null)
                return (null, null);

            JsonDocument doc;
            try
            {
                string rawJson;
                if (node is System.Text.Json.Nodes.JsonValue jv && jv.TryGetValue<string>(out var jsonStr))
                    rawJson = jsonStr;
                else
                    rawJson = node.ToJsonString();

                if (string.IsNullOrWhiteSpace(rawJson))
                    return (null, McpToolResults.Error("payload.export_settings cannot be empty."));

                doc = JsonDocument.Parse(rawJson);
            }
            catch (JsonException ex)
            {
                return (null, McpToolResults.Error($"Invalid payload.export_settings JSON: {ex.Message}"));
            }

            using (doc)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    return (null, McpToolResults.Error(
                        "payload.export_settings must be a JSON object of boolean Export* flags.",
                        $"Allowed keys: {string.Join(", ", ExportSettingCanonicalNames.Values)}."));

                var parsed = new Dictionary<string, bool>(StringComparer.Ordinal);
                var unknown = new List<string>();
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    var norm = McpPayload.NormalizeKey(prop.Name);
                    if (!ExportSettingCanonicalNames.TryGetValue(norm, out var canonical))
                    {
                        unknown.Add(prop.Name);
                        continue;
                    }
                    if (parsed.ContainsKey(canonical))
                        return (null, McpToolResults.Error($"Duplicate export_settings flag '{prop.Name}' (maps to '{canonical}')."));
                    if (prop.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return (null, McpToolResults.Error($"payload.export_settings.{prop.Name} must be a boolean (true or false)."));
                    parsed[canonical] = prop.Value.GetBoolean();
                }

                if (unknown.Count > 0)
                    return (null, McpToolResults.Error(
                        $"Unknown export_settings flag(s): {string.Join(", ", unknown)}.",
                        $"Keep the 'Export' prefix. Allowed keys: {string.Join(", ", ExportSettingCanonicalNames.Values)}."));

                return (parsed, null);
            }
        }

        private static void ApplyExportSettings(ExportSolutionRequest request, IReadOnlyDictionary<string, bool>? exportSettings)
        {
            if (exportSettings == null || exportSettings.Count == 0)
                return;

            foreach (var (key, value) in exportSettings)
            {
                switch (key)
                {
                    case "ExportAutoNumberingSettings": request.ExportAutoNumberingSettings = value; break;
                    case "ExportCalendarSettings": request.ExportCalendarSettings = value; break;
                    case "ExportCustomizationSettings": request.ExportCustomizationSettings = value; break;
                    case "ExportEmailTrackingSettings": request.ExportEmailTrackingSettings = value; break;
                    case "ExportGeneralSettings": request.ExportGeneralSettings = value; break;
                    case "ExportMarketingSettings": request.ExportMarketingSettings = value; break;
                    case "ExportOutlookSynchronizationSettings": request.ExportOutlookSynchronizationSettings = value; break;
                    case "ExportRelationshipRoles": request.ExportRelationshipRoles = value; break;
                    case "ExportIsvConfig": request.ExportIsvConfig = value; break;
                    case "ExportSales": request.ExportSales = value; break;
                    case "ExportExternalApplications": request.ExportExternalApplications = value; break;
                }
            }
        }

        private static CallToolResult? EnsureMutableUnmanagedCustomSolution(Entity solution, string action)
        {
            var uniqueName = solution.GetAttributeValue<string>("uniquename") ?? "";
            if (ProtectedSystemSolutions.Contains(uniqueName))
                return McpToolResults.Error($"System solution '{uniqueName}' cannot be modified with action '{action}'.");
            if (solution.GetAttributeValue<bool>("ismanaged"))
                return McpToolResults.Error($"Managed solution '{uniqueName}' cannot be modified with action '{action}'.");
            return null;
        }

        private static (Entity? Solution, CallToolResult? Error) ResolveSolution(IOrganizationService orgService, string selector)
        {
            var trimmed = selector.Trim();
            var cols = new ColumnSet("solutionid", "uniquename", "friendlyname", "description", "version", "ismanaged", "publisherid", "installedon");

            if (Guid.TryParse(trimmed, out var guid) && guid != Guid.Empty)
            {
                try
                {
                    var entity = orgService.Retrieve("solution", guid, cols);
                    return (entity, null);
                }
                catch
                {
                    return (null, McpToolResults.Error($"Solution '{guid:D}' was not found.",
                        "Call manage_admin(resource='solution', action='list') to discover available solutions."));
                }
            }

            var query = new QueryExpression("solution")
            {
                ColumnSet = cols,
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("isvisible", ConditionOperator.Equal, true) }
                }
            };
            var pubLink = query.AddLink("publisher", "publisherid", "publisherid", JoinOperator.LeftOuter);
            pubLink.EntityAlias = "pub";
            pubLink.Columns = new ColumnSet("uniquename", "friendlyname", "customizationprefix");

            var all = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            var exactUnique = all.Where(s => string.Equals(s.GetAttributeValue<string>("uniquename"), trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exactUnique.Count == 1) return (exactUnique[0], null);

            var exactFriendly = all.Where(s => string.Equals(s.GetAttributeValue<string>("friendlyname"), trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exactFriendly.Count == 1) return (exactFriendly[0], null);

            var matches = exactUnique.Count > 1 ? exactUnique : exactFriendly;
            if (matches.Count > 1)
                return (null, McpToolResults.Error($"Multiple solutions match '{trimmed}'. Specify the solution GUID or unique name.",
                    details: new { candidates = matches.Select(FormatSolution).ToArray() }));

            return (null, McpToolResults.Error($"Solution '{trimmed}' was not found.",
                "Call manage_admin(resource='solution', action='list') to discover available solutions."));
        }

        private static string BumpVersion(string current, bool isPatch)
        {
            var parts = current.Split('.');
            if (parts.Length == 4 &&
                int.TryParse(parts[0], out var major) &&
                int.TryParse(parts[1], out var minor) &&
                int.TryParse(parts[2], out var build))
            {
                return isPatch ? $"{major}.{minor}.{build + 1}.0" : $"{major}.{minor + 1}.0.0";
            }
            return isPatch ? "1.0.1.0" : "1.1.0.0";
        }

        private static string DeriveUniqueName(string displayName)
        {
            var chars = displayName.Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').ToArray();
            var stem = new string(chars);
            return string.IsNullOrWhiteSpace(stem) || !char.IsAsciiLetter(stem[0]) ? $"Solution_{stem}" : stem;
        }

        private static string SanitizeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            return new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        }

        private static object FormatSolution(Entity row)
        {
            var pubRef = row.GetAttributeValue<EntityReference>("publisherid");
            var pubUnique = row.GetAttributeValue<AliasedValue>("pub.uniquename")?.Value as string;
            var pubName = row.GetAttributeValue<AliasedValue>("pub.friendlyname")?.Value as string ?? pubRef?.Name;
            var pubPrefix = row.GetAttributeValue<AliasedValue>("pub.customizationprefix")?.Value as string;
            return new
            {
                solutionId = row.Id,
                uniqueName = row.GetAttributeValue<string>("uniquename"),
                displayName = row.GetAttributeValue<string>("friendlyname"),
                description = row.GetAttributeValue<string>("description"),
                version = row.GetAttributeValue<string>("version"),
                isManaged = row.GetAttributeValue<bool>("ismanaged"),
                publisherId = pubRef?.Id,
                publisherUniqueName = pubUnique,
                publisherName = pubName,
                publisherPrefix = pubPrefix,
                installedOn = row.GetAttributeValue<DateTime?>("installedon")?.ToString("o")
            };
        }
    }
}
