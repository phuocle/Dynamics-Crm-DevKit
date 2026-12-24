#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Form
{
    internal static class FormState
    {
        internal static CallToolResult Set(ConnectionBundle connection, Guid formId, bool activate, bool dryRun,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var lookup = new QueryExpression("systemform") { ColumnSet = new ColumnSet("objecttypecode", "type"), TopCount = 1 };
                lookup.Criteria.AddCondition("formid", ConditionOperator.Equal, formId);
                var record = orgService.RetrieveMultiple(lookup).Entities.FirstOrDefault();
                if (record == null)
                    return McpToolResults.Error($"No system form found with ID '{formId:D}'.");
                var actualType = record.GetAttributeValue<OptionSetValue>("type")?.Value ?? -1;
                if (actualType != MainFormRecords.FormTypeMain)
                    return McpToolResults.Error(
                        $"Form '{formId:D}' (type {actualType} - {MainFormRecords.GetFormTypeName(actualType)}) is not a Main Form (type 2). Only Main Forms (type 2) support 'set_state'.");
                var entity = record.GetAttributeValue<string>("objecttypecode");
                if (string.IsNullOrWhiteSpace(entity))
                    return McpToolResults.Error($"Main Form '{formId:D}' has no table logical name to publish.");

                var forms = MainFormRecords.ReadTable(orgService, entity, unpublished: false, cancellationToken);
                if (!forms.TryGetValue(formId, out var form))
                    return McpToolResults.Error($"No published Main Form '{formId:D}' found for '{entity}'.");
                var current = MainFormRecords.GetState(form);
                if (current is not (MainFormRecords.Active or MainFormRecords.Inactive))
                    return McpToolResults.Error($"Dataverse did not return a valid activation state for Main Form '{formId:D}'.");

                var config = FormSecurityRoles.ReadConfiguration(form, formId);
                var formName = form.GetAttributeValue<string>("name") ?? formId.ToString("D");
                var previousState = ToStateName(current.Value);
                var desired = activate ? MainFormRecords.Active : MainFormRecords.Inactive;
                var requestedState = ToStateName(desired);
                var target = $"Main Form '{formName}' ({formId:D}) on '{entity}'";
                object Details(string status, bool published = false) => new
                {
                    action = "set_state", status, formId, formName, entity, previousState, requestedState,
                    isFallback = config.IsFallback, published
                };
                if (current == desired)
                    return McpToolResults.Success($"{target} is already {requestedState}.", Details("no_changes"));
                if (form.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value == false)
                    return McpToolResults.Error($"{target} is protected from customization.", details: Details("blocked_protected"));

                var drafts = MainFormRecords.ReadTable(orgService, entity, unpublished: true, cancellationToken);
                if (MainFormRecords.HasUnpublishedChanges(forms, drafts))
                    return McpToolResults.Error("The table has unpublished Main Form changes. Resolve them before changing the state.",
                        details: Details("blocked_unpublished"));

                if (!activate)
                {
                    var remaining = forms.Values.Where(peer => peer.Id != formId && MainFormRecords.GetState(peer) == MainFormRecords.Active).ToArray();
                    if (remaining.Length == 0)
                        return McpToolResults.Error($"Cannot deactivate the last active Main Form for '{entity}'.",
                            "Activate another Main Form for this table first.", Details("blocked_last_active"));
                    if (config.IsFallback == true && !remaining.Any(peer => FormSecurityRoles.ReadConfiguration(peer, peer.Id).IsFallback == true))
                        return McpToolResults.Error($"Cannot deactivate the last active fallback Main Form for '{entity}'.",
                            "Keep another fallback Main Form active for this table.", Details("blocked_last_fallback"));
                }

                var version = FormSecurityRoles.GetFormRowVersion(drafts[formId]);
                if (version == null)
                    return McpToolResults.Error($"Dataverse did not return a usable row version for Main Form '{formId:D}'.",
                        details: Details("row_version_missing"));
                if (dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun($"Would change {target} from {previousState} to {requestedState}.", Details("not_executed"));
                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                    return gate;

                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Execute(connection.Context, orgService, new UpdateRequest
                {
                    Target = new Entity("systemform", formId)
                    {
                        RowVersion = version,
                        [MainFormRecords.ActivationState] = new OptionSetValue(desired)
                    },
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                });

                if (!PublishHelper.PublishEntity(connection.Context, orgService, entity))
                {
                    if (PublishHelper.IsPublishSuppressed)
                        return McpToolResults.Success($"Saved state '{requestedState}' for {target} (publish skipped; publish=false).",
                            Details("updated", published: false));
                    return McpToolResults.Partial($"Saved state '{requestedState}' for {target}. Publishing the table failed.",
                        Details("updated_publish_failed"));
                }
                try
                {
                    var published = MainFormRecords.ReadTable(orgService, entity, unpublished: false, cancellationToken);
                    if (published.TryGetValue(formId, out var after) && MainFormRecords.GetState(after) == desired &&
                        MainFormRecords.CanonicalXmlEquals(form.GetAttributeValue<string>("formxml"), after.GetAttributeValue<string>("formxml")))
                        return McpToolResults.Success($"Changed {target} from {previousState} to {requestedState} and verified the published form.",
                            Details("updated", published: true));
                    return McpToolResults.Partial($"Published {target}. The published state or FormXML did not match the expected result.",
                        Details("updated_readback_mismatch", published: true));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Partial($"Published {target}. Could not read back the form: {ex.Message}",
                        Details("updated_readback_failed", published: true));
                }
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

        private static string ToStateName(int state) => state == MainFormRecords.Active ? "active" : "inactive";
    }
}
