#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow
{
    internal static class AutomationDelete
    {
        private const int WorkflowComponentType = 29;
        private const int DefinitionType = 1;
        private const int DraftState = 0;
        private const int ActivatedState = 1;
        private const int SuspendedState = 2;

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string resource,
            Guid id,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var expectedCategory = resource switch
            {
                "workflow" => 0,
                "business_rule" => 2,
                "bpf" => 4,
                "flow" => 5,
                _ => throw new ArgumentOutOfRangeException(nameof(resource))
            };

            var orgService = connection.OrgService;
            var progress = McpProgressContext.Current;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await McpDeletePipeline.ReportStageAsync(progress, 10, $"Loading {resource} '{id:D}'...", cancellationToken).ConfigureAwait(false);

                Entity process;
                try
                {
                    process = orgService.Retrieve("workflow", id, new ColumnSet(
                        "name", "uniquename", "category", "type", "ismanaged", "canbedeleted",
                        "primaryentity", "statecode", "statuscode", "description",
                        "clientdata", "xaml", "mode", "scope", "subprocess", "ondemand"));
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    return McpToolResults.Error(
                        $"{resource} '{id:D}' was not found.",
                        $"Use inspect_automation to verify the definition workflowid for '{resource}'.");
                }

                var category = Option(process, "category");
                if (category != expectedCategory)
                    return McpToolResults.Error(
                        $"Process '{id:D}' has category {category?.ToString() ?? "unknown"}. '{resource}' requires category {expectedCategory}.");

                if (Option(process, "type") != DefinitionType)
                    return McpToolResults.Error(
                        $"Process '{id:D}' must be a definition (type 1).",
                        "Use the definition workflowid for the selected automation.");

                var name = process.GetAttributeValue<string>("name") ?? id.ToString("D");
                var uniqueName = process.GetAttributeValue<string>("uniquename");
                var primaryEntity = process.GetAttributeValue<string>("primaryentity");
                var isManaged = process.GetAttributeValue<bool?>("ismanaged");
                var stateCode = Option(process, "statecode");
                var statusCode = Option(process, "statuscode");
                var target = $"{resource} '{name}' ({id:D})";

                if (isManaged != false)
                    return McpToolResults.Error(
                        $"{target} is managed (or ismanaged could not be verified as unmanaged) and cannot be deleted.");

                if (IsCanBeDeletedFalse(process))
                    return McpToolResults.Error(
                        $"{target} cannot be deleted because canbedeleted=false.");

                if (stateCode != DraftState)
                    return McpToolResults.Error(
                        $"{target} is currently '{StateName(stateCode) ?? stateCode?.ToString() ?? "unknown"}' and must be Draft (deactivated) before deletion.",
                        $"Run manage_logic(resource='{resource}', action='deactivate', id='{id:D}') first, then retry delete.",
                        new
                        {
                            resource,
                            action = "delete",
                            status = "blocked_not_draft",
                            id,
                            name,
                            uniqueName,
                            primaryEntity,
                            currentState = StateName(stateCode),
                            currentStatusCode = statusCode
                        });

                await McpDeletePipeline.ReportStageAsync(progress, 30, $"Checking deletion dependencies for {target}...", cancellationToken).ConfigureAwait(false);

                var depCheck = McpDeletePipeline.CheckDependenciesForDelete(orgService, WorkflowComponentType, id);
                if (depCheck.HasBlockers)
                    return McpDeletePipeline.BuildDependencyBlockedError(target, depCheck);

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would DELETE {target} (primaryEntity: '{primaryEntity ?? "none"}', state: draft). Dependencies: 0 blocker(s).",
                        new
                        {
                            resource,
                            action = "delete",
                            status = "not_executed",
                            id,
                            name,
                            uniqueName,
                            primaryEntity,
                            state = "draft",
                            env = connection.EnvFolderName
                        });
                }

                await McpDeletePipeline.ReportStageAsync(progress, 50, $"Requesting confirmation to delete {target}...", cancellationToken).ConfigureAwait(false);

                var envName = string.IsNullOrWhiteSpace(connection.EnvFolderName) ? "default" : connection.EnvFolderName;
                var isBpf = resource == "bpf";
                var confirmToken = !string.IsNullOrWhiteSpace(uniqueName) ? uniqueName : name;
                var promptMessage = isBpf
                    ? $"Permanently delete Business Process Flow '{name}' (uniqueName: '{confirmToken}', id: {id:D}, primaryEntity: '{primaryEntity ?? "none"}') in '{envName}'?\n" +
                      $"WARNING: Deleting a BPF also permanently destroys its BPF stage tracking entity/table and all existing process instance history!\n" +
                      $"Deletion dependencies verified: 0 blocker(s). A full JSON backup (including XAML definition) will be saved first.\n" +
                      $"To confirm, check the box and type '{confirmToken}' exactly."
                    : $"Permanently delete {resource} '{name}' (id: {id:D}, primaryEntity: '{primaryEntity ?? "none"}') in '{envName}'?\n" +
                      $"State verified: draft. Deletion dependencies verified: 0 blocker(s).\n" +
                      $"A full JSON backup (including definition payload) will be saved before deletion. This action is irreversible.";

                var blocked = await InteractiveConfirmation.ConfirmAsync(
                    askUser,
                    connection.Context.BypassElicitation,
                    promptMessage,
                    isBpf ? "confirmDeleteBpf" : "confirmDeleteAutomation",
                    $"Confirm permanent deletion of {resource} '{name}'",
                    $"Deleting {target}",
                    cancelledResult: new
                    {
                        resource,
                        action = "delete",
                        status = "not_confirmed",
                        id,
                        name,
                        uniqueName,
                        primaryEntity,
                        env = envName
                    },
                    requiredTextField: isBpf ? "confirmProcessName" : null,
                    requiredTextTitle: isBpf ? $"Type '{confirmToken}' to confirm" : null,
                    expectedTextValue: isBpf ? confirmToken : null,
                    treatFalseAsDeclined: true,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (blocked != null) return blocked;
                cancellationToken.ThrowIfCancellationRequested();

                await McpDeletePipeline.ReportStageAsync(progress, 65, $"Saving backup of {target}...", cancellationToken).ConfigureAwait(false);

                var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
                var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                    workspace,
                    connection.EnvFolderName,
                    McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost),
                    tool: "manage_logic",
                    resource: resource,
                    action: "delete",
                    objectId: id,
                    objectName: name,
                    undoSupported: !isBpf,
                    suffixWithExt: $"delete.{resource}.json",
                    data: new
                    {
                        backedUpAtUtc = DateTime.UtcNow,
                        resource,
                        workflowId = id,
                        name,
                        uniqueName,
                        category,
                        type = Option(process, "type"),
                        stateCode,
                        statusCode,
                        primaryEntity,
                        description = process.GetAttributeValue<string>("description"),
                        mode = Option(process, "mode"),
                        scope = Option(process, "scope"),
                        subprocess = process.GetAttributeValue<bool?>("subprocess"),
                        onDemand = process.GetAttributeValue<bool?>("ondemand"),
                        isManaged,
                        clientData = process.GetAttributeValue<string>("clientdata"),
                        xaml = process.GetAttributeValue<string>("xaml")
                    });

                await McpDeletePipeline.ReportStageAsync(progress, 80, $"Deleting {target} from Dataverse...", cancellationToken).ConfigureAwait(false);

                using (progress.StartHeartbeat($"Deleting {target}", 85, 100))
                {
                    DataverseMutationExecutor.Delete(connection.Context, orgService, "workflow", id);
                }

                await McpDeletePipeline.ReportStageAsync(progress, 100, $"Deleted {target}.", cancellationToken).ConfigureAwait(false);

                return McpToolResults.Success(
                    $"Deleted {target}. Backup: {backupPath}",
                    new
                    {
                        resource,
                        action = "delete",
                        status = "deleted",
                        id,
                        name,
                        uniqueName,
                        primaryEntity,
                        backupPath,
                        env = envName
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Could not delete {resource} '{id:D}': {ex.Message}",
                    "Inspect the process and rerun a dry-run before retrying.");
            }
        }

        internal static async Task<CallToolResult> UndoAsync(
            ConnectionBundle connection,
            string resource,
            string? backupPathInput,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            if (string.Equals(resource, "bpf", StringComparison.OrdinalIgnoreCase))
            {
                return McpToolResults.Error(
                    "Undo is intentionally NOT supported for Business Process Flows (resource='bpf').",
                    "Deleting a BPF also deletes its backing BPF tracking entity and process instance data, which cannot be safely recreated via workflow entity Create alone. Re-import the BPF from a solution ZIP or recreate it in Power Apps Maker Portal using the saved JSON backup as reference.");
            }

            var expectedCategory = resource switch
            {
                "workflow" => 0,
                "business_rule" => 2,
                "flow" => 5,
                _ => -1
            };
            if (expectedCategory < 0)
                return McpToolResults.Error($"Unsupported automation resource '{resource}' for undo.");

            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
                var currentHost = McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost);
                var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                    backupPathInput,
                    workspace,
                    expectedResource: resource,
                    currentEnvironmentHost: currentHost,
                    requiredExtension: $".{resource}.json");
                if (loadError != null || loaded == null)
                    return loadError!;

                var data = loaded.Envelope.Data;
                var backupId = McpUndoPipeline.GetGuid(data, "workflowId") ?? Guid.Empty;
                var name = McpUndoPipeline.GetString(data, "name") ?? $"Restored {resource}";
                var uniqueName = McpUndoPipeline.GetString(data, "uniqueName");
                var category = McpUndoPipeline.GetInt(data, "category") ?? expectedCategory;
                if (category != expectedCategory)
                    return McpToolResults.Error($"Backup category ({category}) does not match resource '{resource}' (expected {expectedCategory}).");

                var primaryEntity = McpUndoPipeline.GetString(data, "primaryEntity") ?? "none";
                var description = McpUndoPipeline.GetString(data, "description");
                var mode = McpUndoPipeline.GetInt(data, "mode");
                var scope = McpUndoPipeline.GetInt(data, "scope");
                var subprocess = McpUndoPipeline.GetBool(data, "subprocess");
                var onDemand = McpUndoPipeline.GetBool(data, "onDemand");
                var clientData = McpUndoPipeline.GetString(data, "clientData");
                var xaml = McpUndoPipeline.GetString(data, "xaml");

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun(
                        $"Would UNDO delete (re-create in Draft state) {resource} '{name}' ({backupId:D}, primaryEntity='{primaryEntity}') from '{loaded.ResolvedPath}'.",
                        new
                        {
                            resource,
                            action = "undo",
                            status = "not_executed",
                            id = backupId,
                            name,
                            uniqueName,
                            primaryEntity,
                            state = "draft",
                            restoredFromBackup = loaded.ResolvedPath
                        });

                var entity = new Entity("workflow")
                {
                    ["name"] = name,
                    ["category"] = new OptionSetValue(expectedCategory),
                    ["type"] = new OptionSetValue(DefinitionType),
                    ["primaryentity"] = primaryEntity,
                    ["statecode"] = new OptionSetValue(DraftState),
                    ["statuscode"] = new OptionSetValue(1)
                };
                if (!string.IsNullOrWhiteSpace(uniqueName)) entity["uniquename"] = uniqueName;
                if (!string.IsNullOrEmpty(description)) entity["description"] = description;
                if (mode.HasValue) entity["mode"] = new OptionSetValue(mode.Value);
                if (scope.HasValue) entity["scope"] = new OptionSetValue(scope.Value);
                if (subprocess.HasValue) entity["subprocess"] = subprocess.Value;
                if (onDemand.HasValue) entity["ondemand"] = onDemand.Value;
                if (!string.IsNullOrEmpty(clientData)) entity["clientdata"] = clientData;
                if (!string.IsNullOrEmpty(xaml)) entity["xaml"] = xaml;

                var createdId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                    connection.Context, orgService, entity, backupId,
                    out var reusedOriginalGuid, out var fallbackWarning);

                var guidSummary = reusedOriginalGuid
                    ? $"original ID ({createdId:D}) preserved"
                    : $"assigned NEW ID ({createdId:D}; original {backupId:D} fallback)";
                return McpToolResults.Success(
                    $"Undid delete — re-created {resource} '{name}' in Draft state ({guidSummary}) from '{loaded.ResolvedPath}'. Run manage_logic(resource='{resource}', action='activate', id='{createdId:D}') after verifying connections/references.",
                    new
                    {
                        resource,
                        action = "undo",
                        status = "undone",
                        id = createdId,
                        originalId = backupId,
                        reusedOriginalGuid,
                        fallbackWarning,
                        name,
                        uniqueName,
                        primaryEntity,
                        state = "draft",
                        restoredFromBackup = loaded.ResolvedPath
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Could not undo {resource} backup: {ex.Message}");
            }
        }

        private static bool IsCanBeDeletedFalse(Entity row)
        {
            if (!row.Attributes.TryGetValue("canbedeleted", out var raw) || raw == null)
                return false;
            return raw switch
            {
                BooleanManagedProperty bmp => !bmp.Value,
                bool b => !b,
                _ => false
            };
        }

        private static int? Option(Entity row, string attribute) => row.GetAttributeValue<OptionSetValue>(attribute)?.Value;

        private static string? StateName(int? state) => state switch
        {
            DraftState => "draft",
            ActivatedState => "active",
            SuspendedState => "suspended",
            _ => null
        };
    }
}
