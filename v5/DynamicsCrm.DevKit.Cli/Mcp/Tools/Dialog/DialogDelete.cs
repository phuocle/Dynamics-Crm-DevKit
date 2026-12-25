#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using ModelContextProtocol.Protocol;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;

internal static class DialogDelete
{
    internal static async Task<CallToolResult> RunAsync(
        ConnectionBundle connection,
        Guid dialogId,
        bool publish,
        Func<Task<string>> resolveWorkspace,
        CancellationToken ct,
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser = null)
    {
        var orgService = connection.OrgService;
        var records = new DialogRecords(connection, ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            var rows = records.FindByIdRaw(dialogId, draft: false);
            var row = !rows.MoreRecords && rows.Entities.Count == 1 ? rows.Entities[0] : null;
            if (row == null || row.Id != dialogId)
                return McpToolResults.Error($"No dialog found with ID '{dialogId:D}'.", DialogOperations.Guide,
                    new { action = "delete", status = "not_found", formType = DialogRecords.Type, formId = dialogId });

            var actualType = row.GetAttributeValue<OptionSetValue>("type")?.Value ?? -1;
            var dialogName = row.GetAttributeValue<string>("name") ?? dialogId.ToString("D");
            var uniqueName = row.GetAttributeValue<string>("uniquename");
            var objectTypeCode = row.GetAttributeValue<string>("objecttypecode") ?? "none";
            var label = $"Dialog '{dialogName}' ({dialogId:D})";

            object Details(string status, string? backupPath = null, object? dependencyCheck = null) => new
            {
                action = "delete",
                status,
                formType = actualType,
                formId = dialogId,
                name = dialogName,
                uniqueName,
                objectTypeCode,
                backupPath,
                dependencyCheck,
                publishNotRequired = true
            };

            if (!DialogRecords.IsDialog(row))
                return McpToolResults.Error(
                    $"Form '{dialogId:D}' (type {actualType}) is not a dialog (type 8). Dialog delete only supports type 8.",
                    DialogOperations.Guide,
                    Details("blocked_form_type"));

            var isManaged = row.GetAttributeValue<bool?>("ismanaged");
            if (isManaged == true)
                return McpToolResults.Error($"Managed {label} cannot be deleted.", DialogOperations.Guide,
                    Details("blocked_managed"));
            if (isManaged == null)
                return McpToolResults.Error($"Could not verify that {label} is unmanaged. Deletion blocked.", DialogOperations.Guide,
                    Details("managed_status_unknown"));

            var canBeDeleted = ReadCanBeDeleted(row);
            if (canBeDeleted == false)
                return McpToolResults.Error($"{label} is protected (canbedeleted=false) and cannot be deleted.", DialogOperations.Guide,
                    Details("blocked_protected"));

            ct.ThrowIfCancellationRequested();
            var depCheck = McpDeletePipeline.CheckDependenciesForDelete(orgService, DialogRecords.Component, dialogId);
            if (depCheck.HasBlockers)
                return McpDeletePipeline.BuildDependencyBlockedError(
                    label,
                    depCheck,
                    Details("blocked_dependencies", dependencyCheck: depCheck.Structured));

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would back up and delete {label}. No deletion blockers found.",
                    Details("not_executed", dependencyCheck: depCheck.Structured));

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            var envName = string.IsNullOrWhiteSpace(connection.EnvFolderName) ? "default" : connection.EnvFolderName;
            var confirmBlocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                connection.Context.BypassElicitation,
                $"Delete Dialog \"{dialogName}\" ({dialogId:D}) in {envName}?\nBackup Envelope v2 will be saved automatically before deletion.",
                "confirmDeleteDialog",
                "Yes, delete dialog",
                $"Deleting {label}",
                cancelledResult: Details("not_confirmed", dependencyCheck: depCheck.Structured),
                cancellationToken: ct).ConfigureAwait(false);
            if (confirmBlocked != null)
                return confirmBlocked;

            var workspace = await resolveWorkspace().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var writer = new DialogWriter(connection, ct);
            var backupPath = writer.SaveDeleteBackup(workspace, row);

            ct.ThrowIfCancellationRequested();
            try
            {
                var targetRef = new EntityReference("systemform", dialogId);
                var rowVersion = row.RowVersion;
                if (!string.IsNullOrWhiteSpace(rowVersion))
                    targetRef.RowVersion = rowVersion;

                DataverseMutationExecutor.Execute(connection.Context, orgService, new DeleteRequest
                {
                    Target = targetRef,
                    ConcurrencyBehavior = !string.IsNullOrWhiteSpace(rowVersion)
                        ? ConcurrencyBehavior.IfRowVersionMatches
                        : ConcurrencyBehavior.Default
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Dataverse did not confirm deletion of {label}: {ex.Message}",
                    "The Envelope v2 backup was saved. Check whether the dialog still exists before retrying.",
                    Details("delete_unconfirmed", backupPath, depCheck.Structured));
            }

            return McpToolResults.Success(
                $"Deleted {label}. Envelope v2 backup saved to '{backupPath}'.",
                Details("deleted", backupPath, depCheck.Structured));
        }
        catch (InvalidDataException ex)
        {
            return McpToolResults.Error(ex.Message, DialogOperations.Guide);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return McpToolResults.ThrowExceptionFriendly(ex);
        }
    }

    private static bool? ReadCanBeDeleted(Entity row)
    {
        if (!row.Contains("canbedeleted") || row["canbedeleted"] == null)
            return null;
        return row["canbedeleted"] switch
        {
            BooleanManagedProperty bmp => bmp.Value,
            bool b => b,
            _ => null
        };
    }
}
