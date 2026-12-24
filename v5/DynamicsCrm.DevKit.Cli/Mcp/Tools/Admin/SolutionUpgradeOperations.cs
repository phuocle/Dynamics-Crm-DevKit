#nullable enable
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
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class SolutionUpgradeOperations
    {
        private static readonly HashSet<string> ProtectedSystemSolutions = new(StringComparer.OrdinalIgnoreCase)
        {
            "Default", "Active", "Basic", "System"
        };

        internal static CallToolResult HandlePreflightUpgrade(ConnectionBundle conn, string? target, McpPayload payload)
        {
            var uniqueName = ResolveSelector(target, payload);
            if (string.IsNullOrWhiteSpace(uniqueName))
                return McpToolResults.Error("target (or payload.unique_name) is required for preflight_upgrade.");

            var baseSol = FindSolutionByUniqueName(conn.OrgService, uniqueName);
            if (baseSol == null)
                return McpToolResults.Error($"Solution '{uniqueName}' was not found.");

            var isManaged = baseSol.GetAttributeValue<bool?>("ismanaged") == true;
            var installedVersion = baseSol.GetAttributeValue<string>("version") ?? "";
            var holdingName = uniqueName + "_Upgrade";
            var holdingSol = FindSolutionByUniqueName(conn.OrgService, holdingName);
            var holdingVersion = holdingSol?.GetAttributeValue<string>("version");

            var versionValid = false;
            string? versionNote = null;
            if (holdingSol == null)
            {
                versionNote = $"No holding upgrade solution '{holdingName}' is currently staged. Import with holding_solution=true first, or use action='stage_and_upgrade' with a ZIP package.";
            }
            else if (Version.TryParse(installedVersion, out var vBase) && Version.TryParse(holdingVersion, out var vHold))
            {
                versionValid = vHold > vBase;
                if (!versionValid)
                    versionNote = $"Holding version '{holdingVersion}' is not greater than installed version '{installedVersion}'.";
            }
            else
            {
                versionNote = $"Could not compare versions (installed='{installedVersion}', holding='{holdingVersion}').";
            }

            var dependencies = RetrieveUninstallDependencies(conn.OrgService, uniqueName);
            var ready = isManaged && holdingSol != null && versionValid && dependencies.Count == 0;

            return McpToolResults.Success(
                $"Preflight upgrade for '{uniqueName}' ({conn.EnvFolderName}): managed={isManaged}, installed={installedVersion}, holding={(holdingSol != null ? holdingVersion : "missing")}, dependencies={dependencies.Count}, ready={ready}.",
                new
                {
                    action = "preflight_upgrade",
                    status = ready ? "ready" : "blocked",
                    environment = conn.EnvFolderName,
                    uniqueName,
                    isManaged,
                    installedVersion,
                    holdingSolutionName = holdingName,
                    holdingFound = holdingSol != null,
                    holdingVersion,
                    versionValid,
                    versionNote,
                    dependencyCount = dependencies.Count,
                    dependencies,
                    readyToApplyUpgrade = ready,
                    dataLossWarning = "Applying an upgrade removes components deleted between the installed and target versions and cannot be undone."
                });
        }

        internal static async Task<CallToolResult> HandleApplyUpgradeAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var uniqueName = ResolveSelector(target, payload);
            if (string.IsNullOrWhiteSpace(uniqueName))
                return McpToolResults.Error("target (or payload.unique_name) is required for apply_upgrade.");

            var baseSol = FindSolutionByUniqueName(conn.OrgService, uniqueName);
            if (baseSol == null)
                return McpToolResults.Error($"Solution '{uniqueName}' was not found.");

            if (baseSol.GetAttributeValue<bool?>("ismanaged") != true)
                return McpToolResults.Error($"Solution '{uniqueName}' is unmanaged. DeleteAndPromote applies only to managed solutions with a staged holding upgrade.");

            var installedVersion = baseSol.GetAttributeValue<string>("version") ?? "";
            var holdingName = uniqueName + "_Upgrade";
            var holdingSol = FindSolutionByUniqueName(conn.OrgService, holdingName);
            if (holdingSol == null)
                return McpToolResults.Error(
                    $"Holding upgrade solution '{holdingName}' was not found.",
                    "Import the upgrade package with holding_solution=true first, or use action='stage_and_upgrade' with payload.file_path.");

            var holdingVersion = holdingSol.GetAttributeValue<string>("version") ?? "";
            if (Version.TryParse(installedVersion, out var vBase) && Version.TryParse(holdingVersion, out var vHold) && vHold <= vBase)
                return McpToolResults.Error(
                    $"Cannot apply upgrade: holding version '{holdingVersion}' must be greater than installed version '{installedVersion}'.");

            var dependencies = RetrieveUninstallDependencies(conn.OrgService, uniqueName);
            if (dependencies.Count > 0)
                return McpToolResults.Error(
                    $"Cannot apply upgrade for '{uniqueName}': {dependencies.Count} blocking dependency(ies) reported by RetrieveDependenciesForUninstall.",
                    "Resolve dependencies before applying upgrade.",
                    new { action = "apply_upgrade", status = "blocked_dependencies", uniqueName, installedVersion, holdingVersion, dependencyCount = dependencies.Count, dependencies });

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would execute DeleteAndPromote for '{uniqueName}' ({installedVersion} -> {holdingVersion}) in '{conn.EnvFolderName}'. This cannot be undone.",
                    new { action = "apply_upgrade", status = "not_executed", environment = conn.EnvFolderName, uniqueName, installedVersion, holdingVersion });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                conn.Context.BypassElicitation,
                $"Apply managed solution upgrade (DeleteAndPromote) for \"{uniqueName}\" ({installedVersion} -> {holdingVersion}) in {conn.EnvFolderName}?\n" +
                "Removed components and their data will be permanently deleted. Cannot be undone.",
                "confirmApplySolutionUpgrade",
                "Yes, apply upgrade",
                $"Applying upgrade for '{uniqueName}'",
                cancelledResult: new { action = "apply_upgrade", status = "not_confirmed", uniqueName, installedVersion, holdingVersion },
                requiredTextField: "confirmSolutionUniqueName",
                requiredTextTitle: $"Type '{uniqueName}' to confirm",
                expectedTextValue: uniqueName,
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;
            cancellationToken.ThrowIfCancellationRequested();

            var response = DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new DeleteAndPromoteRequest { UniqueName = uniqueName });
            var promotedId = (response as DeleteAndPromoteResponse)?.SolutionId ?? Guid.Empty;

            return McpToolResults.Success(
                $"Applied upgrade (DeleteAndPromote) for '{uniqueName}' ({installedVersion} -> {holdingVersion}).",
                new
                {
                    action = "apply_upgrade",
                    status = "upgraded",
                    environment = conn.EnvFolderName,
                    uniqueName,
                    solutionId = promotedId == Guid.Empty ? (Guid?)null : promotedId,
                    previousVersion = installedVersion,
                    newVersion = holdingVersion
                });
        }

        internal static async Task<CallToolResult> HandleStageAndUpgradeAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var filePath = payload.GetNullableString("file_path")?.Trim();
            if (string.IsNullOrWhiteSpace(filePath))
                return McpToolResults.Error("payload.file_path (path to managed solution .zip) is required for stage_and_upgrade.");
            if (!File.Exists(filePath))
                return McpToolResults.Error($"Solution package file '{filePath}' was not found.");

            var useAsync = payload.GetBool("async", true);
            var fileBytes = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
            if (fileBytes.Length == 0)
                return McpToolResults.Error($"Solution package file '{filePath}' is empty.");

            var fileName = Path.GetFileName(filePath);
            var uniqueNameHint = ResolveSelector(target, payload);

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would execute {(useAsync ? "StageAndUpgradeAsync" : "StageAndUpgrade")} with '{fileName}' ({fileBytes.Length:N0} bytes) in '{conn.EnvFolderName}'.",
                    new { action = "stage_and_upgrade", status = "not_executed", environment = conn.EnvFolderName, filePath, fileName, sizeBytes = fileBytes.Length, asyncMode = useAsync, uniqueName = uniqueNameHint });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                conn.Context.BypassElicitation,
                $"Run {(useAsync ? "StageAndUpgradeAsync" : "StageAndUpgrade")} using \"{fileName}\" in {conn.EnvFolderName}?\n" +
                "This stages the package and promotes the upgrade in one step. Removed components and data cannot be undone.",
                "confirmStageAndUpgrade",
                "Yes, stage and upgrade",
                $"Staging and upgrading from '{fileName}'",
                cancelledResult: new { action = "stage_and_upgrade", status = "not_confirmed", filePath, fileName, asyncMode = useAsync },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;
            cancellationToken.ThrowIfCancellationRequested();

            if (useAsync)
            {
                var req = new StageAndUpgradeAsyncRequest { CustomizationFile = fileBytes };
                var resp = DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, req) as StageAndUpgradeAsyncResponse;
                return McpToolResults.Success(
                    $"Started StageAndUpgradeAsync for '{fileName}' in '{conn.EnvFolderName}'. Track progress via inspect_diagnostics(resource='system_jobs').",
                    new
                    {
                        action = "stage_and_upgrade",
                        status = "queued",
                        environment = conn.EnvFolderName,
                        fileName,
                        asyncMode = true,
                        asyncOperationId = resp?.AsyncOperationId,
                        importJobKey = resp?.ImportJobKey,
                        trackingHint = "Use inspect_diagnostics(resource='system_jobs') with asyncOperationId to monitor completion."
                    });
            }
            else
            {
                var req = new StageAndUpgradeRequest { CustomizationFile = fileBytes };
                var resp = DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, req) as StageAndUpgradeResponse;
                return McpToolResults.Success(
                    $"Completed StageAndUpgrade for '{fileName}' in '{conn.EnvFolderName}'.",
                    new
                    {
                        action = "stage_and_upgrade",
                        status = "upgraded",
                        environment = conn.EnvFolderName,
                        fileName,
                        asyncMode = false,
                        hasResults = resp?.Results?.Count > 0
                    });
            }
        }

        internal static async Task<CallToolResult> HandleUninstallAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var uniqueName = ResolveSelector(target, payload);
            if (string.IsNullOrWhiteSpace(uniqueName))
                return McpToolResults.Error("target (or payload.unique_name) is required for uninstall.");

            if (ProtectedSystemSolutions.Contains(uniqueName))
                return McpToolResults.Error($"System solution '{uniqueName}' is protected and cannot be uninstalled.");

            var sol = FindSolutionByUniqueName(conn.OrgService, uniqueName);
            if (sol == null)
                return McpToolResults.Error($"Solution '{uniqueName}' was not found.");

            if (sol.GetAttributeValue<bool?>("ismanaged") != true)
                return McpToolResults.Error(
                    $"Solution '{uniqueName}' is unmanaged. UninstallSolutionAsync applies only to managed solutions.",
                    "Use action='delete' for unmanaged solutions (which removes only the container, not components).");

            var version = sol.GetAttributeValue<string>("version") ?? "";
            var friendlyName = sol.GetAttributeValue<string>("friendlyname") ?? uniqueName;
            var dependencies = RetrieveUninstallDependencies(conn.OrgService, uniqueName);
            if (dependencies.Count > 0)
            {
                return McpToolResults.Error(
                    $"Cannot uninstall managed solution '{uniqueName}' ({version}): {dependencies.Count} blocking dependency(ies) found.",
                    "Remove or update dependent solutions/components before uninstalling.",
                    new { action = "uninstall", status = "blocked_dependencies", uniqueName, version, dependencyCount = dependencies.Count, dependencies });
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would UNINSTALL managed solution '{uniqueName}' v{version} from '{conn.EnvFolderName}' via UninstallSolutionAsync. Dependencies: 0. Warning: managed components and their data will be permanently deleted and cannot be undone.",
                    new { action = "uninstall", status = "not_executed", environment = conn.EnvFolderName, uniqueName, friendlyName, version, dependencyCount = 0 });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                conn.Context.BypassElicitation,
                $"UNINSTALL managed solution \"{friendlyName}\" ({uniqueName} v{version}) in {conn.EnvFolderName}?\n" +
                "• All components owned exclusively by this managed solution and their data will be PERMANENTLY DELETED.\n" +
                "• Cannot be undone (no backup/undo available for managed uninstall).",
                "confirmUninstallManagedSolution",
                "Yes, uninstall managed solution",
                $"Uninstalling managed solution '{uniqueName}'",
                cancelledResult: new { action = "uninstall", status = "not_confirmed", uniqueName, version },
                requiredTextField: "confirmSolutionUniqueName",
                requiredTextTitle: $"Type '{uniqueName}' to confirm uninstall",
                expectedTextValue: uniqueName,
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;
            cancellationToken.ThrowIfCancellationRequested();

            var resp = DataverseMutationExecutor.Execute(conn.Context, conn.OrgService,
                new UninstallSolutionAsyncRequest { SolutionUniqueName = uniqueName }) as UninstallSolutionAsyncResponse;

            return McpToolResults.Success(
                $"Started UninstallSolutionAsync for managed solution '{uniqueName}' (v{version}) in '{conn.EnvFolderName}'. Track completion via inspect_diagnostics(resource='system_jobs').",
                new
                {
                    action = "uninstall",
                    status = "uninstalling",
                    environment = conn.EnvFolderName,
                    uniqueName,
                    friendlyName,
                    version,
                    asyncOperationId = resp?.AsyncOperationId,
                    trackingHint = "Use inspect_diagnostics(resource='system_jobs') with asyncOperationId and re-check solution list to confirm removal."
                });
        }

        private static string? ResolveSelector(string? target, McpPayload payload)
        {
            var raw = !string.IsNullOrWhiteSpace(target) ? target.Trim() : payload.GetNullableString("unique_name")?.Trim();
            return string.IsNullOrWhiteSpace(raw) ? null : raw;
        }

        private static Entity? FindSolutionByUniqueName(IOrganizationService orgService, string uniqueName)
        {
            var query = new QueryExpression("solution")
            {
                ColumnSet = new ColumnSet("solutionid", "uniquename", "friendlyname", "version", "ismanaged"),
                TopCount = 1
            };
            query.Criteria.AddCondition("uniquename", ConditionOperator.Equal, uniqueName);
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }

        private static List<object> RetrieveUninstallDependencies(IOrganizationService orgService, string uniqueName)
        {
            var resp = orgService.Execute(new RetrieveDependenciesForUninstallRequest { SolutionUniqueName = uniqueName })
                as RetrieveDependenciesForUninstallResponse;
            var entities = resp?.EntityCollection?.Entities;
            if (entities == null || entities.Count == 0) return [];
            return entities.Select(e => (object)new
            {
                dependentComponentType = e.GetAttributeValue<OptionSetValue>("dependentcomponenttype")?.Value,
                dependentComponentObjectId = e.GetAttributeValue<Guid?>("dependentcomponentobjectid"),
                requiredComponentType = e.GetAttributeValue<OptionSetValue>("requiredcomponenttype")?.Value,
                requiredComponentObjectId = e.GetAttributeValue<Guid?>("requiredcomponentobjectid")
            }).ToList();
        }
    }
}
