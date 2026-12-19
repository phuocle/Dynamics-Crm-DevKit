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

internal sealed class DialogPlan(ConnectionBundle connection, CancellationToken ct)
{
    private readonly DialogRecords records = new(connection, ct);
    internal readonly List<DialogIssue> Issues = [];
    internal readonly List<string> Dependencies = [];
    internal Entity? Solution;
    internal Entity? Existing;

    internal void Check(DialogSpec spec, string name, string solution, Guid? id = null, string? version = null, string? permittedDraft = null)
    {
        void Block(string code, string path, string message) => Issues.Add(new(code, path, message));
        ct.ThrowIfCancellationRequested();
        Solution = records.Solution(solution);
        if (Solution?.GetAttributeValue<bool?>("ismanaged") != false || Solution.Id == Guid.Empty ||
            string.IsNullOrWhiteSpace(Solution.GetAttributeValue<string>("uniquename")))
            Block("D8_SOLUTION", "/solution_name", "Select one unmanaged solution.");
        else
        {
            var q = new QueryExpression("publisher") { ColumnSet = new("customizationprefix"), TopCount = 2 };
            q.Criteria.AddCondition("publisherid", ConditionOperator.Equal, Solution.GetAttributeValue<EntityReference>("publisherid")?.Id ?? Guid.Empty);
            var prefix = records.Read(q).Entities.SingleOrDefault()?.GetAttributeValue<string>("customizationprefix");
            if (string.IsNullOrWhiteSpace(prefix) || !spec.UniqueName.StartsWith(prefix + "_", StringComparison.OrdinalIgnoreCase))
                Block("D8_PREFIX", "/spec/unique_name", "Use the solution publisher prefix.");
        }
        var lcid = records.Read(new QueryExpression("organization") { ColumnSet = new("languagecode"), TopCount = 1 }).Entities.SingleOrDefault()?.GetAttributeValue<int?>("languagecode");
        if (lcid != spec.Lcid) Block("D8_LANGUAGE", "/spec/lcid", "Use the organization's base LCID.");
        if (name.Length > 100 || spec.Description?.Length > 2000) Block("D8_LENGTH", "/name", "Name or description exceeds the authoring limit.");

        var published = records.Find(null, spec.UniqueName);
        var drafts = records.Find(null, spec.UniqueName, true);
        if (id == null)
        {
            if (published.Entities.Count != 0 || drafts.Entities.Count != 0 || published.MoreRecords || drafts.MoreRecords)
                Block("D8_CONFLICT", "/spec/unique_name", "Name is already used, including unpublished forms.");
        }
        else
        {
            if (!published.MoreRecords && !drafts.MoreRecords && published.Entities.Count == 1 && drafts.Entities.Count == 1)
            {
                Existing = published.Entities[0];
                var draft = drafts.Entities[0];
                if (Existing.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value != true ||
                    draft.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value != true ||
                    Existing.GetAttributeValue<string>("uniquename") != spec.UniqueName || Existing.Id != id || draft.Id != id || !DialogRecords.IsDialog(Existing) || !DialogRecords.IsDialog(draft) ||
                    Existing.GetAttributeValue<bool?>("ismanaged") != false || draft.GetAttributeValue<bool?>("ismanaged") != false ||
                    (permittedDraft == null ? string.IsNullOrWhiteSpace(Existing.RowVersion) || Existing.RowVersion != version ||
                        draft.RowVersion != version || DialogRecords.Digest(Existing) != DialogRecords.Digest(draft)
                    : DialogRecords.Version(draft) != version || DialogRecords.Digest(draft) != permittedDraft))
                    Block("D8_CONFLICT", "/id", "Form is managed, stale, or has unpublished changes.");
            }
            else Block("D8_CONFLICT", "/id", "Replacement requires a unique existing dialog and verifiable draft.");
        }
        var references = (spec.Events ?? []).Select((e, i) => (Name: e.Library, Path: $"/spec/events/{i}/library"))
            .Concat((spec.Includes ?? []).Select((s, i) => (Name: s, Path: $"/spec/includes/{i}")));
        foreach (var group in references.GroupBy(x => x.Name, StringComparer.Ordinal))
        {
            Dependencies.Add(group.Key);
            var query = new QueryExpression("webresource") { ColumnSet = new("name", "webresourcetype"), TopCount = 2 };
            query.Criteria.AddCondition("name", ConditionOperator.Equal, group.Key);
            var found = records.Read(query);
            var asset = !found.MoreRecords && found.Entities.Count == 1 ? found.Entities[0] : null;
            foreach (var item in group)
                if (asset == null || asset.GetAttributeValue<string>("name") != item.Name)
                    Block("D8_WEBRESOURCE_MISSING", item.Path, "Missing or ambiguous published JS: " + item.Name);
                else if (asset.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value != 3)
                    Block("D8_WEBRESOURCE_TYPE", item.Path, "Expected JavaScript.");
        }
        if (connection.Options.DryRun || connection.Context.MutationsBlocked) Block("D8_DRY_RUN", "/", "Startup policy blocks writes.");
        if (!RoleGateHelper.IsSystemAdministrator(connection.OrgService)) Block("D8_ROLE", "/", "Administrator role required for writes.");
    }

    internal CallToolResult Preview(JsonObject input, string name, string solution, Guid? id, string? version, bool xml)
    {
        DialogSpec? spec = null;
        XElement? form = null;
        try
        {
            spec = DialogCompiler.Parse(input);
            if (id.HasValue)
            {
                DialogCompiler.Validate(spec);
                Check(spec, name, solution, id, version);
                if (Issues.Count == 0 && !records.Member(id.Value, Solution!.Id))
                    Issues.Add(new("D8_SOLUTION", "/solution_name", "The dialog is not a member of the selected solution."));
                if (Existing != null && !Issues.Any(i => i.Code == "D8_CONFLICT"))
                    form = DialogCompiler.Replacement(Existing, spec, records);
            }
            else
            {
                form = DialogCompiler.ResolveAndBuild(spec, records);
                Check(spec, name, solution);
            }
        }
        catch (DialogException e) { Issues.Add(e.Issue); }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { Issues.Add(new("D8_UNAVAILABLE", "/", "Could not verify dependencies in the selected environment.")); }
        var output = new JsonObject
        {
            ["action"] = "validate",
            ["formType"] = 8,
            ["name"] = name,
            ["uniqueName"] = spec?.UniqueName,
            ["status"] = form == null ? "invalid" : "preview",
            ["valid"] = form != null,
            ["canApply"] = form != null && Issues.Count == 0,
            ["diagnostics"] = JsonSerializer.SerializeToNode(Issues.Take(100), DialogCompiler.Output),
            ["truncated"] = Issues.Count > 100,
            ["dependencies"] = JsonSerializer.SerializeToNode(Dependencies),
            ["unresolved"] = JsonSerializer.SerializeToNode(Issues.Where(i => i.Severity == "error").Select(i => i.Code).Distinct())
        };
        if (form != null)
        {
            output["preview"] = new JsonObject
            {
                ["tabs"] = form.Descendants("tab").Count(),
                ["controls"] = form.Descendants("control").Count(),
                ["events"] = form.Descendants("event").Count(),
                ["parameters"] = form.Descendants("querystringparameter").Count(),
                ["layout"] = JsonSerializer.SerializeToNode(spec!.Tabs, DialogCompiler.Json)
            };
            output["changes"] = new JsonObject { ["operation"] = id == null ? "create" : "update", ["rename"] = Existing != null && Existing.GetAttributeValue<string>("name") != name };
            if (xml) output["formXml"] = form.ToString();
        }
        return McpToolResults.Success(form == null ? "Invalid dialog specification." : "Dialog preview only. No writes.", output);
    }
}
