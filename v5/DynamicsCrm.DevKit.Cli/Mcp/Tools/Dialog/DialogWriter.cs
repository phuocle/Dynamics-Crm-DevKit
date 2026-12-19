using Microsoft.Crm.Sdk.Messages;
#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;

/// <summary>Not exposed by the router until targeted publishing and draft reads are verified on a sandbox.</summary>
internal sealed partial class DialogWriter(ConnectionBundle connection, CancellationToken ct)
{
    private readonly DialogRecords records = new(connection, ct);
    private readonly IOrganizationService orgService = connection.OrgService;
    private static readonly object[] Locks = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();
    private static object Gate(string name) => Locks[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(name) % Locks.Length];

    private CallToolResult? Policy(string action)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Options.DryRun || connection.Context.MutationsBlocked)
            return McpToolResults.DryRun("Dialog write suppressed.", new { action, status = "not_executed", formType = 8 });
        if (RoleGateHelper.EnsureSystemAdministrator(orgService) != null) return Block(action, "Administrator role required.");
        return null;
    }

    private static CallToolResult Block(string action, string message, object? diagnostics = null) =>
        McpToolResults.Blocked(message, details: new { action, status = "blocked", formType = 8, diagnostics });

    internal CallToolResult Create(JsonObject input, string name, string solution, bool publish)
    {
        var spec = DialogCompiler.Parse(input);
        lock (Gate(spec.UniqueName))
        {
            if (Policy("create") is { } denied) return denied;
            var xml = DialogCompiler.ResolveAndBuild(spec, records);
            var plan = new DialogPlan(connection, ct);
            plan.Check(spec, name, solution);
            if (plan.Issues.Count > 0) return Block("create", "Dialog preflight failed.", plan.Issues);
            var target = plan.Solution!;
            var row = new Entity("systemform")
            {
                ["type"] = new OptionSetValue(DialogRecords.Type),
                ["name"] = name,
                ["uniquename"] = spec.UniqueName,
                ["formxml"] = xml.ToString(SaveOptions.DisableFormatting),
                ["introducedversion"] = "1.0.0.0"
            };
            if (spec.Description != null) row["description"] = spec.Description;
            ct.ThrowIfCancellationRequested();
            var receipt = new Receipt("create", row, publish);
            try
            {
                receipt.Id = DataverseMutationExecutor.Create(connection.Context, orgService, row);
                if (receipt.Id == Guid.Empty) return Unknown(receipt, spec.UniqueName);
            }
            catch (Exception) { return Unknown(receipt, spec.UniqueName); }
            try
            {
                ct.ThrowIfCancellationRequested();
                var link = SolutionComponentCreateHelper.AddExistingComponent(connection.Context, orgService,
                    receipt.Id, DialogRecords.Component, target.GetAttributeValue<string>("uniquename"));
                receipt.SolutionId = target.Id;
                receipt.Method = link.AddToSolutionMethod;
                receipt.Linked = Member(receipt.Id, target.Id);
                if (!receipt.Linked || !string.IsNullOrEmpty(link.AddToSolutionWarning))
                    return receipt.Result("created_solution_failed", "Verify component 60 membership before publishing.", true);
            }
            catch (Exception) { return receipt.Result("created_solution_failed", "Recheck solution membership by ID.", true); }
            return Finish(receipt, "created");
        }
    }

    private CallToolResult Unknown(Receipt receipt, string unique)
    {
        // A matching row after timeout may belong to another writer. Never adopt or publish it.
        var candidates = new HashSet<Guid>();
        foreach (var draft in new[] { false, true })
        {
            try { foreach (var row in records.Find(null, unique, draft).Entities) candidates.Add(row.Id); }
            catch (Exception) { break; }
        }
        return McpToolResults.Partial("Unconfirmed create. Inspect published and draft rows before retrying.",
            new { action = receipt.Action, status = "write_unknown", writeState = "unknown", uniqueName = unique, formType = 8, candidates, published = false, runtimeVerified = false });
    }

    private bool Member(Guid id, Guid? solution)
    {
        var q = new QueryExpression("solutioncomponent") { ColumnSet = new("objectid", "solutionid"), TopCount = 1 };
        q.Criteria.AddCondition("componenttype", ConditionOperator.Equal, 60);
        q.Criteria.AddCondition("objectid", ConditionOperator.Equal, id);
        if (solution.HasValue) q.Criteria.AddCondition("solutionid", ConditionOperator.Equal, solution.Value);
        else
        {
            var link = q.AddLink("solution", "solutionid", "solutionid");
            link.LinkCriteria.AddCondition("ismanaged", ConditionOperator.Equal, false);
            link.LinkCriteria.AddCondition("uniquename", ConditionOperator.NotIn, "Default", "Active");
        }
        return records.Read(q).Entities.Any(e => e.GetAttributeValue<Guid>("objectid") == id &&
            (!solution.HasValue || e.GetAttributeValue<Guid>("solutionid") == solution.Value));
    }

    private Entity? Single(Guid id, bool draft)
    {
        var found = records.Find(id, null, draft);
        return !found.MoreRecords && found.Entities.Count == 1 ? found.Entities[0] : null;
    }

    private static bool Eligible(Entity? row, Guid id) => id != Guid.Empty && row != null && row.Id == id && DialogRecords.IsDialog(row)
        && row.GetAttributeValue<bool?>("ismanaged") == false && row.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value == true;

    internal CallToolResult Publish(Guid id, string version, string digest)
    {
        if (Policy("publish") is { } denied) return denied;
        if (PublishHelper.IsPublishSuppressed) return Block("publish", "Publishing suppressed.");
        var row = Single(id, true);
        if (!Eligible(row, id) || string.IsNullOrWhiteSpace(version) || DialogRecords.Version(row!) != version ||
            DialogRecords.Digest(row!) != digest || !Member(id, null)) return Block("publish", "Draft, version or solution mismatch.");
        var form = DialogXmlReader.Parse(row!.GetAttributeValue<string>("formxml"));
        if (DialogSchema.Validate(form).Count > 0 || DialogSchema.Semantics(form).Count > 0 ||
            !DialogCompiler.Equivalent(form, DialogCompiler.Build(DialogXmlReader.Project(row, form))))
            return Block("publish", "Unsupported draft.");
        return Finish(new Receipt("publish", row, true) { Id = id, Linked = true }, "published");
    }

    private CallToolResult Finish(Receipt receipt, string state)
    {
        try
        {
            var draft = Single(receipt.Id, true);
            if (!Matches(receipt, draft) || !Eligible(draft, receipt.Id) || string.IsNullOrEmpty(DialogRecords.Version(draft!)) ||
                receipt.Action == "publish" && (DialogRecords.Version(draft!) != DialogRecords.Version(receipt.Row) ||
                    DialogRecords.Digest(draft!) != DialogRecords.Digest(receipt.Row)))
            {
                receipt.Readback = "mismatch";
                return receipt.Result(state + "_readback_mismatch", "Draft mismatch. Inspect by ID.", true);
            }
            receipt.Verified = draft;
            receipt.Readback = "draft_match";
            if (!receipt.Requested || PublishHelper.IsPublishSuppressed) return receipt.Result(state + "_unpublished", "Verified draft.");
            ct.ThrowIfCancellationRequested();
            var xml = new XElement("importexportxml", new XElement("dialogs", new XElement("dialog", receipt.Id.ToString("D"))));
            try
            {
                DataverseMutationExecutor.Execute(connection.Context, orgService, new PublishXmlRequest { ParameterXml = xml.ToString(SaveOptions.DisableFormatting) });
            }
            catch (Exception) { return receipt.Result(state + "_publish_failed", "Check publish state by ID before retrying.", true); }
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0 && ct.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(10 * attempt * MetadataOperationWaitHelper.WaitScalePercent)))
                    ct.ThrowIfCancellationRequested();
                var published = Single(receipt.Id, false);
                if (!Matches(receipt, published) || !Eligible(published, receipt.Id) || string.IsNullOrEmpty(DialogRecords.Version(published!)) ||
                    !Member(receipt.Id, receipt.SolutionId)) continue;
                receipt.Verified = published;
                receipt.Readback = "published_match";
                return receipt.Result(state, "Verified published dialog.");
            }
            receipt.Readback = "mismatch";
            return receipt.Result(state + "_readback_mismatch", "Publish returned but published data did not match.", true);
        }
        catch (Exception)
        {
            receipt.Readback = "failed";
            return receipt.Result(state + "_readback_failed", "Unable to verify the dialog. Inspect the existing ID.", true);
        }
    }

    private static bool Matches(Receipt receipt, Entity? actual)
    {
        if (actual == null || actual.Id != receipt.Id || !DialogRecords.IsDialog(actual) || actual.GetAttributeValue<bool?>("ismanaged") != false) return false;
        foreach (var key in new[] { "name", "uniquename", "description" })
            if ((actual.GetAttributeValue<string>(key) ?? "") != (receipt.Row.GetAttributeValue<string>(key) ?? "")) return false;
        XElement Xml(Entity row) => DialogXmlReader.Parse(row.GetAttributeValue<string>("formxml"));
        return DialogCompiler.Equivalent(Xml(actual), Xml(receipt.Row), false);
    }

    private sealed class Receipt(string action, Entity row, bool publish)
    {
        internal string Action => action;
        internal Entity Row => row;
        internal bool Requested => publish;
        internal Guid Id;
        internal Guid? SolutionId;
        internal bool Linked;
        internal string? Method;
        internal string Readback = "unknown";
        internal Entity? Verified;
        internal string? BackupPath;
        internal CallToolResult Result(string status, string summary, bool partial = false)
        {
            var data = new
            {
                action,
                status,
                backupPath = BackupPath,
                formType = 8,
                formId = Id,
                uniqueName = row.GetAttributeValue<string>("uniquename"),
                name = row.GetAttributeValue<string>("name"),
                writeState = status.EndsWith("_unknown", StringComparison.Ordinal) ? "unknown" : action == "publish" ? "existing" : "written",
                isAddToSolution = Linked,
                addToSolutionMethod = Method,
                publishRequested = publish,
                published = Readback == "published_match",
                readback = Readback,
                runtimeVerified = false,
                version = Verified == null ? null : DialogRecords.Version(Verified),
                digest = Verified == null ? null : DialogRecords.Digest(Verified)
            };
            return partial ? McpToolResults.Partial(summary, data) : McpToolResults.Success(summary, data);
        }
    }
}
