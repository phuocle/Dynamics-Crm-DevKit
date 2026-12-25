using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Ids = DynamicsCrm.DevKit.Shared.Models.ControlDialogClassId;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;


internal static partial class DialogCompiler
{
    private static void CheckWizard(DialogSpec spec)
    {
        Check(spec.Footer == null, "/footer", "Use tab footers for wizard navigation.");
        var edges = new List<(string From, string To)>();
        var exits = new HashSet<string>();
        foreach (var tab in spec.Tabs)
        {
            foreach (var button in tab.Footer ?? [])
            {
                if (button.Disabled == true || button.Visible == false) continue;
                var actions = (spec.Events ?? []).Where(e => e.Name == "onclick" && e.Target == button.Id).ToArray();
                if (actions.Length == 0) continue;
                var jumps = actions.Where(e => e.Args != null).ToList();
                if (jumps.Count == 0) exits.Add(tab.Name);
                else
                {
                    Check(jumps.Count == 1 && jumps[0] == actions.Last(), "/events", "A single navigation handler must run last.");
                    edges.Add((tab.Name, jumps[0].Args![0]));
                }
            }
        }
        var reached = new HashSet<string> { spec.Tabs[0].Name };
        for (int i = 0; i < spec.Tabs.Length; i++)
            foreach (var edge in edges)
            {
                if (reached.Contains(edge.From)) reached.Add(edge.To);
                if (exits.Contains(edge.To)) exits.Add(edge.From);
            }
        Check(reached.Count == spec.Tabs.Length && exits.Count == spec.Tabs.Length, "/tabs", "Every step needs a path from the start and to an exit.");
    }

    private static void CheckValue(DialogSpec spec, DialogControl c, string path)
    {
        var valid = c.Kind switch
        {
            "integer" => c.Precision == null && c.Min >= int.MinValue && c.Max <= int.MaxValue && c.Min <= c.Max && c.Min % 1 == 0 && c.Max % 1 == 0,
            "decimal" or "currency" or "float" => c.Min <= c.Max && c.Precision >= 0 &&
                c.Precision <= (c.Kind == "decimal" ? 10 : c.Kind == "float" ? 5 : 4) &&
                decimal.Round(c.Min!.Value, c.Precision.Value) == c.Min && decimal.Round(c.Max!.Value, c.Precision.Value) == c.Max,
            _ => c.Min == null && c.Max == null && c.Precision == null
        };
        Check(valid, path, "Invalid numeric bounds or precision.");
        Check(c.Kind switch
        {
            "datetime" => c.Format is "Date" or "DateAndTime",
            "placeholder" => c.Format == null || c.Format is "SingleLineOfText" or "TextArea",
            _ => c.Format == null
        }, path + "/format", "Invalid date format.");
        Check(c.Kind switch
        {
            "lookup" => c.Targets?.Length is >= 1 and <= 10 && c.Targets.DistinctBy(t => t.Entity).Count() == c.Targets.Length,
            "regarding" => c.Targets == null || c.Targets.Length is >= 1 and <= 10 && c.Targets.DistinctBy(t => t.Entity).Count() == c.Targets.Length,
            _ => c.Targets == null && c.DisableViewPicker == null && c.DisableQuickFind == null && c.DisableMru == null && c.AutoResolve == null &&
                 c.UseMainFormDialogForCreate == null && c.UseMainFormDialogForEdit == null
        }, path + "/targets", "Supply unique lookup targets only for lookup or regarding.");
        var choice = c.Kind is "choice" or "multi_choice" or "checkbox" or "boolean_select";
        Check(choice ? c.Source != null : c.Source == null && c.DefaultValue == null, path + "/source", "Only choice controls require an option source.");
        if (c.Source is not { } source) return;
        Check(source.Mode switch
        {
            "local" => LogicalPart(source.Entity) && LogicalPart(source.Column) && source.Name == null && source.Options == null && source.Initializer == null,
            "global" => LogicalPart(source.Name) && source.Entity == null && source.Column == null && source.Options == null && source.Initializer == null,
            "dynamic" => source.Name == null && source.Entity == null && source.Column == null && source.Options?.Length is > 0 and <= 1000 &&
                source.Options.All(o => !string.IsNullOrWhiteSpace(o.Label)) && source.Options.DistinctBy(o => o.Value).Count() == source.Options.Length &&
                (spec.Events ?? []).Count(e => e.Name == "onload" && e.Function == source.Initializer) == 1,
            _ => false
        }, path + "/source", "Expected local metadata, global metadata or distinct dynamic options with one matching onload initializer.");
    }

    private static bool LogicalPart(string? value) => value is { Length: > 0 and <= 200 } && Matches(value, @"\A[a-z][a-z0-9_]*\z");
    private static string Braces(Guid id) => id.ToString("B").ToUpperInvariant();

    private static Guid View(DialogRecords? records, string entity, string selector, string path, bool grid = false)
    {
        var q = new QueryExpression("savedquery") { ColumnSet = new("savedqueryid", "returnedtypecode", "statecode", "querytype"), TopCount = 2 };
        q.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        q.Criteria.AddCondition("returnedtypecode", ConditionOperator.Equal, entity);
        if (Guid.TryParse(selector, out var id)) q.Criteria.AddCondition("savedqueryid", ConditionOperator.Equal, id);
        else q.Criteria.AddCondition("name", ConditionOperator.Equal, selector);
        var rows = LogicalPart(entity) && !string.IsNullOrWhiteSpace(selector) ? records?.Read(q) : null;
        var view = rows is { MoreRecords: false, Entities.Count: 1 } ? rows.Entities[0] : null;
        if (view == null || view.Id == Guid.Empty || (id != Guid.Empty && id != view.Id) || view.GetAttributeValue<string>("returnedtypecode") != entity ||
            view.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 || !(view.GetAttributeValue<int?>("querytype") is int type && (type == 0 || !grid && type == 64)))
            throw new DialogException(path, "Expected one active public view for the target table.", "D8_VIEW");
        return view.Id;
    }

    private static string[] ResolveViews(DialogRecords? records, DialogTarget t, string path, bool grid = false)
    {
        var first = Braces(View(records, t.Entity, t.DefaultView, path, grid));
        if (t.AvailableViews == null) return [first];
        Check(t.AvailableViews.Length is > 0 and <= 50, path, "Expected 1 to 50 views.");
        var ids = t.AvailableViews.Select(name => name == t.DefaultView ? first : Braces(View(records, t.Entity, name, path, grid))).ToArray();
        Check(ids.Distinct().Count() == ids.Length && ids.Contains(first), path, "Available views must be unique and include the default.");
        return ids.OrderByDescending(x => x == first).ToArray();
    }

    private sealed record ResolvedControl(XElement Parameters, XElement? Description);

    internal static XElement ResolveAndBuild(DialogSpec spec, DialogRecords records, XElement? prior = null) =>
        Render(spec, Resolve(spec, records), null, prior);

    // Complete all metadata reads before allocating structural GUIDs. Render has no connection.
    private static Dictionary<string, ResolvedControl> Resolve(DialogSpec spec, DialogRecords? records)
    {
        Validate(spec);
        var result = new Dictionary<string, ResolvedControl>();
        for (int i = 0; i < spec.Tabs.Length; i++)
            for (int j = 0; j < spec.Tabs[i].Sections.Length; j++)
            {
                var controls = spec.Tabs[i].Sections[j].Controls;
                for (int k = 0; k < controls.Length; k++)
                {
                    var c = controls[k];
                    var path = $"/tabs/{i}/sections/{j}/controls/{k}";
                    var parameters = new XElement("parameters");
                    try
                    {
                        AddValues(c, parameters, records, path);
                        result.Add(c.Id, new(parameters, c.Pcf == null ? null : Description(spec, c, records, path)));
                    }
                    catch (DialogException e) when (!e.Issue.Path.StartsWith("/spec", StringComparison.Ordinal))
                    {
                        throw new DialogException(e.Issue with { Path = "/spec" + e.Issue.Path });
                    }
                }
            }
        return result;
    }

    private static void AddValues(DialogControl c, XElement p, DialogRecords? records, string path)
    {
        if (c.MaxLength != null) p.Add(new XElement("MaxLength", c.MaxLength));
        if (c.Format != null) p.Add(new XElement("Format", c.Format));
        if (c.Min != null) p.Add(new XElement("MinValue", c.Min));
        if (c.Max != null) p.Add(new XElement("MaxValue", c.Max));
        if (c.Precision != null) p.Add(new XElement("Precision", c.Precision));
        if (c.Kind is "lookup" or "regarding")
        {
            if (c.Targets is { Length: > 0 })
            {
                var targets = new XElement("TargetEntities");
                var picker = new List<string>();
                var seenViews = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var t in c.Targets)
                {
                    var views = ResolveViews(records, t, path + "/targets");
                    foreach (var viewId in views)
                        if (seenViews.Add(viewId)) picker.Add(viewId);
                    targets.Add(new XElement("TargetEntity", new XElement("DefaultViewId", views[0]), new XElement("EntityLogicalName", t.Entity)));
                }
                p.Add(targets);
                if (c.Kind == "lookup")
                {
                    p.Add(new XElement("DisableViewPicker", c.DisableViewPicker ?? false), new XElement("DisableQuickFind", c.DisableQuickFind ?? false),
                        new XElement("DisableMru", c.DisableMru ?? false), new XElement("AutoResolve", c.AutoResolve ?? false),
                        new XElement("useMainFormDialogForCreate", c.UseMainFormDialogForCreate ?? false),
                        new XElement("useMainFormDialogForEdit", c.UseMainFormDialogForEdit ?? false), new XElement("AvailableViewIds", string.Join(",", picker)));
                }
                else
                {
                    if (c.DisableViewPicker.HasValue) p.Add(new XElement("DisableViewPicker", c.DisableViewPicker.Value));
                    if (c.DisableQuickFind.HasValue) p.Add(new XElement("DisableQuickFind", c.DisableQuickFind.Value));
                    if (c.DisableMru.HasValue) p.Add(new XElement("DisableMru", c.DisableMru.Value));
                    if (c.AutoResolve.HasValue) p.Add(new XElement("AutoResolve", c.AutoResolve.Value));
                    if (c.UseMainFormDialogForCreate.HasValue) p.Add(new XElement("useMainFormDialogForCreate", c.UseMainFormDialogForCreate.Value));
                    if (c.UseMainFormDialogForEdit.HasValue) p.Add(new XElement("useMainFormDialogForEdit", c.UseMainFormDialogForEdit.Value));
                    p.Add(new XElement("AvailableViewIds", string.Join(",", picker)));
                }
            }
            else if (c.Kind == "regarding")
            {
                if (c.DisableViewPicker.HasValue) p.Add(new XElement("DisableViewPicker", c.DisableViewPicker.Value));
                if (c.DisableQuickFind.HasValue) p.Add(new XElement("DisableQuickFind", c.DisableQuickFind.Value));
                if (c.DisableMru.HasValue) p.Add(new XElement("DisableMru", c.DisableMru.Value));
                if (c.AutoResolve.HasValue) p.Add(new XElement("AutoResolve", c.AutoResolve.Value));
                if (c.UseMainFormDialogForCreate.HasValue) p.Add(new XElement("useMainFormDialogForCreate", c.UseMainFormDialogForCreate.Value));
                if (c.UseMainFormDialogForEdit.HasValue) p.Add(new XElement("useMainFormDialogForEdit", c.UseMainFormDialogForEdit.Value));
            }
        }
        if (c.Kind is "grid" or "chart" or "iframe") Specialized(c, p, records, path);
        if (c.Source != null) AddOptions(c, p, records, path + "/source");
    }

    private static void AddOptions(DialogControl c, XElement p, DialogRecords? records, string path)
    {
        var source = c.Source!;
        bool binary = c.Kind is "checkbox" or "boolean_select";
        HashSet<int> allowed;
        if (source.Mode == "dynamic")
        {
            allowed = source.Options!.Select(o => o.Value).ToHashSet();
            p.Add(new XElement("OptionSetId", Ids.EMPTY));
        }
        else
        {
            OptionSetMetadataBase? metadata;
            if (source.Mode == "global")
            {
                metadata = records?.Metadata<RetrieveOptionSetResponse>(new RetrieveOptionSetRequest { Name = source.Name }).OptionSetMetadata;
                Check(metadata?.Name == source.Name && metadata?.IsGlobal == true, path, "Unknown global choice.");
            }
            else
            {
                var attr = records?.Metadata<RetrieveAttributeResponse>(new RetrieveAttributeRequest { EntityLogicalName = source.Entity, LogicalName = source.Column }).AttributeMetadata;
                Check((attr?.EntityLogicalName == null || attr.EntityLogicalName == source.Entity) && attr?.LogicalName == source.Column &&
                    (binary ? attr is BooleanAttributeMetadata : c.Kind == "multi_choice" ? attr is MultiSelectPicklistAttributeMetadata : attr is PicklistAttributeMetadata),
                    path, "Choice column metadata mismatch.");
                metadata = attr is BooleanAttributeMetadata bit ? bit.OptionSet : (attr as EnumAttributeMetadata)?.OptionSet;
                Check(metadata?.IsGlobal == false, path, "Expected a local choice.");
            }
            Check(!string.IsNullOrWhiteSpace(metadata?.Name), path, "Option set name unavailable.");
            allowed = metadata switch
            {
                BooleanOptionSetMetadata b when binary && b.FalseOption?.Value == 0 && b.TrueOption?.Value == 1 => [0, 1],
                OptionSetMetadata set when !binary && set.OptionSetType == OptionSetType.Picklist => set.Options.Where(o => o.Value.HasValue).Select(o => o.Value!.Value).ToHashSet(),
                _ => []
            };
            p.Add(new XElement("OptionSetName", metadata!.Name));
        }
        Check(allowed.Count > 0 && (!binary || allowed.SetEquals([0, 1])), path, "Incompatible option metadata.");
        if (c.DefaultValue is not { } value) return;
        if (c.Kind == "multi_choice") throw new DialogException(path, "Multi-choice defaults require a client initializer.");
        if (binary && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            p.Add(new XElement("DefaultValue", value.GetBoolean()));
        else if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && allowed.Contains(n))
            p.Add(new XElement("DefaultValue", binary ? n == 1 : n));
        else throw new DialogException(path, "Unknown option value.");
    }
}
