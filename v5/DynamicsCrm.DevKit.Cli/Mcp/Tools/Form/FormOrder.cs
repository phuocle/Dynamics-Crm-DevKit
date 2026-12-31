#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Form
{
    internal static class FormOrder
    {
        internal static Task<CallToolResult> SetAsync(ConnectionBundle connection, string entity,
            IReadOnlyList<Guid>? desiredIds, bool dryRun, Func<Task<string>> resolveWorkspace, CancellationToken cancellationToken) =>
            SetAsync(connection, entity, desiredIds, dryRun, resolveWorkspace, cancellationToken, (int)DynamicsCrm.DevKit.Shared.FormType.Main);

        internal static async Task<CallToolResult> SetAsync(ConnectionBundle connection, string entity,
            IReadOnlyList<Guid>? desiredIds, bool dryRun, Func<Task<string>> resolveWorkspace, CancellationToken cancellationToken, int formType)
        {
            if (!MainFormRecords.IsWritableEntityFormType(formType))
            {
                var prefix = MainFormRecords.IsReadOnlyEntityFormType(formType)
                    ? $"Form type {formType} ({MainFormRecords.GetFormTypeName(formType)}) is read-only and does not support 'set_order'. "
                    : "";
                return McpToolResults.Error($"{prefix}Unsupported form_type '{formType}' for form set_order.",
                    "Valid values: 2 (Main, default), 6 (Quick View), 7 (Quick Create), 11 (Card).");
            }

            var formKind = MainFormRecords.GetFormKindLabel(formType);
            var orgService = connection.OrgService;
            try
            {
                var records = MainFormRecords.ReadTable(orgService, entity, unpublished: false, formType, cancellationToken);
                var forms = records
                    .Values.Select(form => new MainForm(form, FormSecurityRoles.ReadConfiguration(form, form.Id, formType)))
                    .ToDictionary(form => form.Id);
                var currentOrder = forms.Values.OrderBy(form => form.Order == null).ThenBy(form => form.Order)
                    .ThenBy(form => form.Id).Select(form => form.Describe(form.Order)).ToArray();
                object Details(string status, FormEntry[]? desiredOrder = null, int changedCount = 0,
                    bool published = false, object? backups = null, object? unpublishedForms = null) => new
                {
                    action = "set_order", status, entity, formType, currentOrder, desiredOrder, changedCount, published, backups, unpublishedForms
                };
                if (desiredIds == null)
                    return McpToolResults.Success($"Found {forms.Count} {formKind}(s) for '{entity}'.", Details("current_order"));
                if (desiredIds.Count != forms.Count || desiredIds.Any(id => !forms.ContainsKey(id)))
                    return McpToolResults.Error($"payload.form_ids must include every {formKind} GUID for this table exactly once, including inactive forms.",
                        "Omit payload.form_ids to discover the current list.", Details("invalid_form_set"));

                var desiredOrder = desiredIds.Select((id, index) => forms[id].Describe(index + 1)).ToArray();
                var changes = desiredOrder.Where(target => forms[target.formId].Order != target.order).ToArray();
                var change = $"the {formKind} order for '{entity}' ({changes.Length} changed).";
                if (changes.Length == 0)
                    return McpToolResults.Success($"No changes to {change}", Details("no_changes", desiredOrder));

                var drafts = MainFormRecords.ReadTable(orgService, entity, unpublished: true, formType, cancellationToken);
                var unpublishedForms = MainFormRecords.FindUnpublishedChanges(records, drafts);
                if (unpublishedForms.Count > 0)
                {
                    var summaryList = string.Join(", ", unpublishedForms.Select(f => $"'{f.name}' ({f.formId:D}, {f.reason})"));
                    return McpToolResults.Error($"The table has unpublished {formKind} changes ({summaryList}). Resolve them before setting the order.",
                        details: Details("blocked_unpublished", desiredOrder, changes.Length, unpublishedForms: unpublishedForms));
                }

                var requests = new OrganizationRequestCollection();
                foreach (var target in changes)
                {
                    var form = forms[target.formId];
                    if (form.Record.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value == false)
                        return McpToolResults.Error($"{formKind} '{form.Id:D}' is protected from customization.",
                            details: Details("blocked_protected", desiredOrder, changes.Length));
                    var version = FormSecurityRoles.GetFormRowVersion(drafts[form.Id]);
                    if (version == null)
                        return McpToolResults.Error($"Dataverse did not return a usable row version for {formKind} '{form.Id:D}'.",
                            details: Details("row_version_missing", desiredOrder, changes.Length));
                    form.Configuration.GetOrCreateDisplayConditions().SetAttributeValue("Order", target.order);
                    var xml = form.Configuration.Root.ToString(SaveOptions.DisableFormatting);
                    var (errors, _) = ManageFormTool.ValidateFormXml(xml);
                    if (errors.Count > 0)
                        return McpToolResults.Error($"FormXML validation failed for {formKind} '{form.Id:D}': {errors[0]}",
                            details: Details("blocked_validation", desiredOrder, changes.Length));
                    requests.Add(new UpdateRequest
                    {
                        Target = new Entity("systemform", form.Id) { RowVersion = version, ["formxml"] = xml },
                        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                    });
                }

                if (dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun($"Would update {change}", Details("not_executed", desiredOrder, changes.Length));
                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                    return gate;
                var workspace = await resolveWorkspace().ConfigureAwait(false);
                var backups = new List<object>();
                foreach (var target in changes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var form = forms[target.formId];
                    var path = ManageFormTool.WriteBackup(workspace, connection.EnvFolderName, entity, form.Id, form.Name, form.Xml, "set_order",
                        environmentHost: connection.EnvironmentHost);
                    backups.Add(new { formId = form.Id, backupPath = path });
                }

                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    DataverseMutationExecutor.Execute(connection.Context, orgService,
                        new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false });
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Error($"Could not complete the {formKind} order transaction for '{entity}': {ex.Message}",
                        details: Details("transaction_failed", desiredOrder, changes.Length, backups: backups));
                }
                if (!PublishHelper.PublishEntity(connection.Context, orgService, entity))
                {
                    if (PublishHelper.IsPublishSuppressed)
                        return McpToolResults.Success($"Saved {change} Publish skipped (publish=false).",
                            Details("updated", desiredOrder, changes.Length, published: false, backups: backups));
                    return McpToolResults.Partial($"Saved {change} Publishing the table failed.",
                        Details("updated_publish_failed", desiredOrder, changes.Length, backups: backups));
                }
                try
                {
                    var published = MainFormRecords.ReadTable(orgService, entity, unpublished: false, formType, cancellationToken);
                    if (published.Count == desiredOrder.Length && desiredOrder.All(target =>
                        published.TryGetValue(target.formId, out var form) && Matches(form, target, forms[target.formId].Configuration, formType)))
                        return McpToolResults.Success($"Updated and verified {change}",
                            Details("updated", desiredOrder, changes.Length, published: true, backups: backups));
                    return McpToolResults.Partial($"Published {change} The published forms did not match the expected order, roles, or fallback.",
                        Details("updated_readback_mismatch", desiredOrder, changes.Length, published: true, backups: backups));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Partial($"Published {change} Could not read back the forms: {ex.Message}",
                        Details("updated_readback_failed", desiredOrder, changes.Length, published: true, backups: backups));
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

        private static bool Matches(Entity form, FormEntry target, FormSecurityRoles.FormConfiguration original, int formType)
        {
            var current = FormSecurityRoles.ReadConfiguration(form, form.Id, formType);
            return ParseOrder(current.Order) == target.order && current.IsFallback == original.IsFallback &&
                current.AccessMode == original.AccessMode && current.RoleIds.SetEquals(original.RoleIds);
        }

        private static decimal? ParseOrder(string? order) =>
            decimal.TryParse(order, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

        private sealed record MainForm(Entity Record, FormSecurityRoles.FormConfiguration Configuration)
        {
            internal Guid Id => Record.Id;
            internal string Name => Record.GetAttributeValue<string>("name") ?? Id.ToString("D");
            internal string Xml => Record.GetAttributeValue<string>("formxml");
            internal decimal? Order { get; } = ParseOrder(Configuration.Order);

            internal FormEntry Describe(decimal? order) => new(Id, Name, order,
                MainFormRecords.GetState(Record) switch { MainFormRecords.Inactive => false, MainFormRecords.Active => true, _ => null });
        }

        private sealed record FormEntry(Guid formId, string name, decimal? order, bool? isActive);
    }
}
