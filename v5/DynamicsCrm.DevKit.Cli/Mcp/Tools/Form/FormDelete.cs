#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Form
{
    internal static class FormDelete
    {
        internal static async Task<CallToolResult> RunAsync(ConnectionBundle connection, Guid formId, bool dryRun,
            Func<Task<string>> resolveWorkspace, CancellationToken cancellationToken,
            Func<ModelContextProtocol.Protocol.ElicitRequestParams, CancellationToken, Task<ModelContextProtocol.Protocol.ElicitResult>>? askUser = null)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var record = FindPublished(orgService, formId,
                    "name", "type", "objecttypecode", "ismanaged", "isdefault", "canbedeleted",
                    "description", "formactivationstate", "isdesktopenabled", "istabletenabled", "formjson");
                if (record == null)
                    return McpToolResults.Error($"No system form found with ID '{formId:D}'.");

                var entity = record.GetAttributeValue<string>("objecttypecode");
                var formName = record.GetAttributeValue<string>("name") ?? formId.ToString("D");
                var formType = record.GetAttributeValue<OptionSetValue>("type")?.Value ?? -1;
                var isMainForm = formType == (int)DynamicsCrm.DevKit.Shared.FormType.Main;
                var formKind = formType switch
                {
                    2 => "Main Form",
                    6 => "Quick View Form",
                    7 => "Quick Create Form",
                    11 => "Card Form",
                    _ => "System Form"
                };
                var label = $"{formKind} '{formName}' ({formId:D})";
                object Details(string status, string? backupPath = null, bool published = false, object? dependencyCheck = null) => new
                {
                    action = "delete", status, formId, formName, formType, entity, backupPath, published, dependencyCheck
                };
                CallToolResult? CheckProtection(Entity candidate) => candidate.GetAttributeValue<bool?>("ismanaged") switch
                {
                    true => McpToolResults.Error($"Managed {formKind} '{formId:D}' cannot be deleted.", details: Details("blocked_managed")),
                    null => McpToolResults.Error($"Could not verify that form '{formId:D}' is unmanaged. Deletion blocked.",
                        details: Details("managed_status_unknown")),
                    _ when candidate.GetAttributeValue<OptionSetValue>("type")?.Value is not (2 or 6 or 7 or 11) =>
                        McpToolResults.Error(
                            candidate.GetAttributeValue<OptionSetValue>("type")?.Value is int candidateType && MainFormRecords.IsReadOnlyEntityFormType(candidateType)
                                ? $"Form '{formId:D}' (type {candidateType} - {MainFormRecords.GetFormTypeName(candidateType)}) is read-only and is not a deletable table form (supported types: 2 Main, 6 Quick View, 7 Quick Create, 11 Card)."
                                : $"Form '{formId:D}' is not a deletable table form (supported types: 2 Main, 6 Quick View, 7 Quick Create, 11 Card).",
                            details: Details("blocked_form_type")),
                    _ when candidate.GetAttributeValue<bool?>("isdefault") == true =>
                        McpToolResults.Error($"The system default {label} cannot be deleted.", details: Details("blocked_default")),
                    _ when candidate.GetAttributeValue<bool?>("isdefault") == null ||
                        candidate.GetAttributeValue<BooleanManagedProperty>("canbedeleted")?.Value != true =>
                        McpToolResults.Error($"{label} is protected or could not be verified as deletable.", details: Details("blocked_protected")),
                    _ => null
                };

                if (CheckProtection(record) is { } blocked)
                    return blocked;
                if (string.IsNullOrWhiteSpace(entity) || !Regex.IsMatch(entity, @"\A[a-zA-Z0-9_]+\z"))
                    return McpToolResults.Error($"Could not verify the table for {label}. Deletion blocked.");

                var forms = MainFormRecords.ReadTable(orgService, entity, unpublished: false, formType, cancellationToken);
                if (!forms.TryGetValue(formId, out var form))
                    return McpToolResults.Error($"No published {label} found for '{entity}'.");
                var drafts = MainFormRecords.ReadTable(orgService, entity, unpublished: true, formType, cancellationToken,
                    "componentstate", "ismanaged", "isdefault", "canbedeleted");
                if (MainFormRecords.HasUnpublishedChanges(forms, drafts) ||
                    drafts.Values.Any(draft => draft.GetAttributeValue<OptionSetValue>("componentstate")?.Value is > 0))
                    return McpToolResults.Error($"The table has unpublished {formKind} changes. Resolve them before deleting the form.",
                        details: Details("blocked_unpublished"));
                var target = drafts[formId];
                if (CheckProtection(target) is { } blockedDraft)
                    return blockedDraft;

                if (isMainForm)
                {
                    var config = FormSecurityRoles.ReadConfiguration(form, formId);
                    var state = MainFormRecords.GetState(form);
                    if (state is not (MainFormRecords.Active or MainFormRecords.Inactive))
                        return McpToolResults.Error($"Dataverse did not return a valid activation state for {label}.");
                    if (forms.Count == 1)
                        return McpToolResults.Error($"Cannot delete the last Main Form for '{entity}'.", details: Details("blocked_last_form"));
                    var remaining = forms.Values.Where(peer => peer.Id != formId).ToArray();
                    if (state == MainFormRecords.Active && !remaining.Any(peer => MainFormRecords.GetState(peer) == MainFormRecords.Active))
                        return McpToolResults.Error($"Cannot delete the last active Main Form for '{entity}'.", details: Details("blocked_last_active"));
                    if (config.IsFallback == true && !remaining.Any(peer =>
                            (state != MainFormRecords.Active || MainFormRecords.GetState(peer) == MainFormRecords.Active) &&
                            FormSecurityRoles.ReadConfiguration(peer, peer.Id).IsFallback == true))
                        return McpToolResults.Error($"Cannot delete the last {(state == MainFormRecords.Active ? "active " : "")}fallback Main Form for '{entity}'.",
                            details: Details("blocked_last_fallback"));
                }

                const int componentType = ManageFormTool.SystemFormComponentType;
                cancellationToken.ThrowIfCancellationRequested();
                var dependencies = DependencyInspector.RetrieveForDelete(orgService, componentType, formId);
                var dependencyCheck = new
                {
                    componentType, count = dependencies.Entities.Count, hasMore = dependencies.MoreRecords,
                    dependencies = dependencies.Entities.Select(DependencyInspector.Describe).ToArray()
                };
                if (dependencyCheck.count != 0 || dependencyCheck.hasMore)
                    return McpToolResults.Error($"{label} has deletion dependencies or the dependency result is incomplete.",
                        "Use inspect_metadata(resource='dependencies') with options.component_type=60, options.object_id set to the form GUID, and options.mode='for_delete'.",
                        Details("blocked_dependencies", dependencyCheck: dependencyCheck));

                var version = FormSecurityRoles.GetFormRowVersion(target);
                if (version == null)
                    return McpToolResults.Error($"Dataverse did not return a usable row version for {label}.",
                        details: Details("row_version_missing"));
                if (dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun($"Would back up and delete {label}, then publish table '{entity}'. No deletion blockers found.",
                        Details("not_executed", dependencyCheck: dependencyCheck));
                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                    return gate;

                var envName = string.IsNullOrWhiteSpace(connection.EnvFolderName) ? "default" : connection.EnvFolderName;
                var confirmBlocked = await InteractiveConfirmation.ConfirmAsync(
                    askUser, connection.Context.BypassElicitation,
                    $"Delete {formKind} \"{formName}\" on \"{entity}\" in {envName}?\n" +
                    "Backup saved automatically; table will be published.",
                    "confirmDeleteForm",
                    "Yes, delete form",
                    $"Deleting {label}",
                    cancelledResult: Details("not_confirmed", dependencyCheck: dependencyCheck),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (confirmBlocked != null) return confirmBlocked;

                var reporter = McpProgressContext.Current;
                await McpDeletePipeline.ReportStageAsync(reporter, 15, $"Backing up {label}...", cancellationToken).ConfigureAwait(false);
                var workspace = await resolveWorkspace().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                var backupPath = ManageFormTool.WriteBackup(workspace, connection.EnvFolderName, entity,
                    formId, form.GetAttributeValue<string>("name") ?? formName, form.GetAttributeValue<string>("formxml"), "delete",
                    environmentHost: connection.EnvironmentHost,
                    formType: formType,
                    description: record.GetAttributeValue<string>("description"),
                    formActivationState: record.GetAttributeValue<OptionSetValue>("formactivationstate")?.Value ?? MainFormRecords.GetState(form),
                    isDesktopEnabled: record.GetAttributeValue<bool?>("isdesktopenabled"),
                    isTabletEnabled: record.GetAttributeValue<bool?>("istabletenabled"),
                    formJson: record.GetAttributeValue<string>("formjson"));
                cancellationToken.ThrowIfCancellationRequested();
                await McpDeletePipeline.ReportStageAsync(reporter, 40, $"Deleting {label}...", cancellationToken).ConfigureAwait(false);
                try
                {
                    using (reporter.StartHeartbeat($"Deleting {label}", 45, 100))
                    {
                        DataverseMutationExecutor.Execute(connection.Context, orgService, new DeleteRequest
                        {
                            Target = new EntityReference("systemform", formId) { RowVersion = version },
                            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                        });
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Error($"Dataverse did not confirm deletion of {label}: {ex.Message}",
                        "The backup was saved. Check whether the form still exists before retrying.",
                        Details("delete_unconfirmed", backupPath, dependencyCheck: dependencyCheck));
                }

                await McpDeletePipeline.ReportStageAsync(reporter, 70, $"Publishing table '{entity}'...", cancellationToken).ConfigureAwait(false);
                bool published;
                using (reporter.StartHeartbeat($"Publishing table '{entity}'", 75, 100))
                {
                    published = PublishHelper.PublishEntity(connection.Context, orgService, entity);
                }
                if (!published)
                {
                    if (PublishHelper.IsPublishSuppressed)
                        return McpToolResults.Success($"Deleted {label} (publish skipped; publish=false). Backup saved to '{backupPath}'.",
                            Details("deleted", backupPath, published: false, dependencyCheck: dependencyCheck));
                    return McpToolResults.Partial($"Dataverse accepted deletion of {label}. Publishing the table failed.",
                        Details("deleted_publish_failed", backupPath, dependencyCheck: dependencyCheck));
                }
                await McpDeletePipeline.ReportStageAsync(reporter, 90, $"Verifying deletion of {label}...", cancellationToken).ConfigureAwait(false);
                try
                {
                    if (FindPublished(orgService, formId, "formid") != null)
                        return McpToolResults.Partial($"Published table '{entity}', but {label} is still visible.",
                            Details("delete_readback_mismatch", backupPath, published: true, dependencyCheck: dependencyCheck));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Partial($"Published table '{entity}', but could not verify deletion of {label}: {ex.Message}",
                        Details("delete_readback_failed", backupPath, published: true, dependencyCheck: dependencyCheck));
                }

                await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted {label} and published '{entity}'.", cancellationToken).ConfigureAwait(false);
                return McpToolResults.Success($"Deleted {label} and verified its absence after publishing '{entity}'. Backup saved to '{backupPath}'.",
                    Details("deleted", backupPath, published: true, dependencyCheck: dependencyCheck));
            }
            catch (InvalidDataException ex)
            {
                return McpToolResults.Error(ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static Entity? FindPublished(IOrganizationService orgService, Guid formId, params string[] columns)
        {
            var query = new QueryExpression("systemform") { ColumnSet = new ColumnSet(columns), TopCount = 1 };
            query.Criteria.AddCondition("formid", ConditionOperator.Equal, formId);
            return orgService.RetrieveMultiple(query).Entities.FirstOrDefault();
        }
    }
}
