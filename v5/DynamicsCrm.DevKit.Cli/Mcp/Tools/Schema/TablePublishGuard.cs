#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    // PublishXml commits the whole table. An approval is passed only to the one SDK call
    // it covers. It is never stored on the connection, in a cache, or in the audit log.
    internal static class TablePublishGuard
    {
        internal sealed class BlockedException(string reason, string message) : InvalidOperationException(message)
        {
            internal string Reason { get; } = reason;
        }

        internal sealed record Scope(string Name, Guid Id, string[] Pending, string[]? Expected = null);
        internal sealed class Approval(IOrganizationService orgService, bool all, Scope[] tables, CancellationToken token)
        {
            private int _used;
            internal Scope[] Tables { get; } = tables;
            internal CancellationToken Token { get; } = token;

            internal void Consume(IOrganizationService service, bool publishAll)
            {
                Token.ThrowIfCancellationRequested();
                if (Interlocked.Exchange(ref _used, 1) != 0 || service != orgService || publishAll != all)
                    throw Changed("publish target");
            }
        }

        internal static Approval ForChange(IOrganizationService orgService, string name, Guid id,
            IEnumerable<string> approved, IEnumerable<string> expected, CancellationToken token) =>
            new(orgService, false, [new Scope(name, id, approved.ToArray(), expected.ToArray())], token);

        internal static string? IdentityError(EntityMetadata? actual, string name, Guid id)
        {
            if (actual == null) return "metadata_missing";
            if (actual.MetadataId.GetValueOrDefault() == Guid.Empty) return "metadata_id_missing";
            return actual.MetadataId != id || !name.Equals(actual.LogicalName, StringComparison.OrdinalIgnoreCase)
                ? "metadata_id_mismatch" : null;
        }

        internal static bool SamePending(EntityMetadata draft, EntityMetadata? published, IEnumerable<string> pending) =>
            IdentityError(published, draft.LogicalName, draft.MetadataId.GetValueOrDefault()) == null &&
            pending.ToHashSet().SetEquals(TableCapabilitiesOperation.PendingPublish(draft, published));

        private static BlockedException Changed(string table, string reason = "publish_scope_changed") =>
            new(reason, $"Publish withheld. Check the identity and pending irreversible settings of '{table}' before requesting explicit publish approval.");

        private static string[] Targets(PublishXmlRequest request)
        {
            var xml = XElement.Parse(request.ParameterXml);
            if (xml.Name != "importexportxml") throw Changed("unknown publish target");
            var entities = xml.Descendants().Where(e => e.Name.LocalName.Equals("entity", StringComparison.OrdinalIgnoreCase));
            return entities.Select(e => e.Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private static Scope[] Inspect(IOrganizationService orgService, IReadOnlyCollection<string> names,
            bool all, Approval? approval = null)
        {
            EntityMetadata[] Catalog(bool draft) =>
                ((RetrieveAllEntitiesResponse)orgService.Execute(new RetrieveAllEntitiesRequest
                {
                    EntityFilters = EntityFilters.Entity, RetrieveAsIfPublished = draft
                })).EntityMetadata ?? throw Changed("all tables");

            EntityMetadata Read(string name, bool draft) =>
                ((RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = name, EntityFilters = EntityFilters.Entity, RetrieveAsIfPublished = draft
                })).EntityMetadata ?? throw Changed(name, "metadata_missing");

            var drafts = all ? Catalog(true) : null;
            if (drafts != null && (drafts.Length == 0 ||
                drafts.Select(m => m.LogicalName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != drafts.Length ||
                drafts.Select(m => m.MetadataId).Distinct().Count() != drafts.Length))
                throw Changed("all tables");
            var published = all ? Catalog(false).ToDictionary(m => m.LogicalName, StringComparer.OrdinalIgnoreCase) : null;
            if (published != null && (published.Count == 0 ||
                published.Keys.Except(drafts!.Select(m => m.LogicalName), StringComparer.OrdinalIgnoreCase).Any()))
                throw Changed("all tables");
            var result = new List<Scope>();
            var targets = drafts?.Select(m => m.LogicalName).ToArray() ?? names;
            var index = 0;
            foreach (var name in targets)
            {
                if (string.IsNullOrWhiteSpace(name)) throw Changed("unknown table");
                var draft = drafts == null ? Read(name, true) : drafts[index++];
                var id = draft.MetadataId.GetValueOrDefault();
                if (IdentityError(draft, name, id) is { } error) throw Changed(name, error);

                var prior = approval?.Tables.SingleOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (prior != null && prior.Id != id) throw Changed(name, "metadata_id_mismatch");
                var enabled = TableCapabilitiesOperation.Enabled(draft);
                if (prior?.Expected != null && !prior.Expected.ToHashSet().SetEquals(enabled))
                    throw Changed(name, "capability_mismatch");

                if (enabled.Length == 0) continue;
                // Newly created tables may not have a published version yet. If the form
                // covered every enabled flag, identity and the exact draft set suffice.
                if (prior?.Expected != null && !enabled.Except(prior.Pending).Any()) continue;
                var live = published == null ? Read(name, false) : published.GetValueOrDefault(name);
                if (IdentityError(live, name, id) is { } liveError) throw Changed(name, liveError);
                var pending = TableCapabilitiesOperation.PendingPublish(draft, live);
                if (pending.Length > 0) result.Add(new Scope(name, id, pending));
            }
            return result.ToArray();
        }

        internal static async Task<(Approval? Approval, CallToolResult? Blocked)> ConfirmAsync(
            ConnectionBundle connection, IReadOnlyCollection<string> names, bool all,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Scope[] pending;
            try { pending = Inspect(connection.OrgService, names, all); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return (null, McpToolResults.Error("Cannot verify pending table capabilities. Publish was not submitted.",
                    "Check published and draft metadata before publishing."));
            }
            // Keep a one-use check even for a clean manual publish. A flag may appear before dispatch.
            if (pending.Length == 0) return (new Approval(connection.OrgService, all, [], token), null);

            var host = TableCapabilitiesOperation.Host(connection);
            var target = $"Publish {(all ? "ALL customizations" : string.Join(", ", names))} in {connection.EnvFolderName} ({host})";
            var changes = string.Join("\n", pending.Select(t => $"• {t.Name}: {string.Join(", ", t.Pending)}"));
            var bypassPolicy = connection.Context.ElicitationPolicy;
            var confirmation = !bypassPolicy.BypassAll && !(bypassPolicy.BypassWhenUnsupported && askUser == null) && string.IsNullOrWhiteSpace(host)
                ? new ConfirmationOutcome(ConfirmationDecision.Unavailable, InteractiveConfirmation.UnsupportedDiagnostic("environment_host_missing"))
                : await InteractiveConfirmation.RequestAsync(askUser,
                    $"{target}?\nThis includes the following irreversible table capabilities:\n{changes}\nThese settings cannot be turned off.",
                    "confirmPublishTableCapabilities", "Yes, publish these irreversible settings", token,
                    bypassPolicy, treatFalseAsDeclined: true, actionDescription: target).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (confirmation.Decision != ConfirmationDecision.Accepted)
                return (null, InteractiveConfirmation.BuildBlockedResult(confirmation, target,
                    new { action = "publish", published = false, pending }, InteractiveConfirmation.MandatoryFormHint));
            return (new Approval(connection.OrgService, all, pending, token), null);
        }

        // Called at dispatch for both manual and automatic publish, including ribbon and Admin.
        internal static void Validate(IOrganizationService orgService, OrganizationRequest request, Approval? approval = null)
        {
            if (request is not (PublishXmlRequest or PublishAllXmlRequest or PublishAllXmlAsyncRequest)) return;
            try { ValidateScope(orgService, request, approval); }
            catch (Exception ex) when (ex is not (OperationCanceledException or BlockedException))
            {
                throw new BlockedException("metadata_unavailable", "Publish withheld. Unable to verify table metadata.");
            }
        }

        private static void ValidateScope(IOrganizationService orgService, OrganizationRequest request, Approval? approval)
        {
            var all = request is not PublishXmlRequest;
            approval?.Consume(orgService, all);
            var names = request is PublishXmlRequest xml ? Targets(xml) : [];
            var pending = Inspect(orgService, names, all, approval);
            if (approval != null && !all && approval.Tables.Any(t => !names.Contains(t.Name, StringComparer.OrdinalIgnoreCase)))
                throw Changed("publish target");
            foreach (var table in pending)
            {
                var approved = approval?.Tables.SingleOrDefault(t => t.Id == table.Id && t.Name == table.Name);
                if (approved == null || table.Pending.Except(approved.Pending).Any())
                    throw Changed(table.Name);
            }
            if (approval != null && approval.Tables.Any(t => t.Expected == null &&
                !pending.Any(p => p.Id == t.Id && p.Name == t.Name && p.Pending.SequenceEqual(t.Pending))))
                throw Changed("pending table settings");
            approval?.Token.ThrowIfCancellationRequested();
        }
    }
}
