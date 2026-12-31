using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml;
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Ids = DynamicsCrm.DevKit.Shared.Models.ControlDialogClassId;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;

internal sealed record DialogIssue(string Code, string Path, string Message, string Severity = "error",
    string Hint = "See docs://instructions_for_dialogxml", int? Line = null, int? Column = null);

internal sealed class DialogException(DialogIssue issue) : Exception(issue.Message)
{
    internal DialogIssue Issue { get; } = issue;
    internal DialogException(string path, string message, string code = "D8_SPEC") : this(new DialogIssue(code, path, message)) { }
}

internal sealed record DialogSpec(int Version, string UniqueName, int Lcid, DialogTab[] Tabs,
    string? Description = null, DialogParameter[]? Parameters = null, DialogControl[]? Header = null, DialogControl[]? Footer = null,
    DialogEvent[]? Events = null, string[]? Includes = null);

internal sealed record DialogParameter(string Name, string Type, string? Direction = null);
internal sealed record DialogTab(string Name, DialogSection[] Sections, string? Label = null, DialogControl[]? Header = null, DialogControl[]? Footer = null,
    bool? Visible = null);
internal sealed record DialogSection(string Name, DialogControl[] Controls, string? Label = null, bool? ShowLabel = null,
    string? Width = null, int? Column = null, string? CellLabelPosition = null, string? CellLabelAlignment = null,
    int? LabelWidth = null, bool? Visible = null);
internal sealed record DialogControl(string Kind, string Id, string Label, bool? Visible = null, bool? Disabled = null, bool? Required = null,
    bool? Title = null, int? MaxLength = null, decimal? Min = null, decimal? Max = null, int? Rows = null,
    int? Precision = null, string? Format = null, DialogSource? Source = null, JsonElement? DefaultValue = null,
    DialogTarget[]? Targets = null, bool? DisableViewPicker = null, bool? DisableQuickFind = null, bool? DisableMru = null,
    bool? AutoResolve = null, bool? UseMainFormDialogForCreate = null, bool? UseMainFormDialogForEdit = null,
    DialogPcf? Pcf = null, DialogTarget? View = null, string? Visualization = null, string? Resource = null,
    int? RecordsPerPage = null, bool? EnableQuickFind = null, bool? EnableViewPicker = null, bool? EnableJumpBar = null,
    bool? EnableChartPicker = null, string? RelationshipName = null, string? AutoExpand = null,
    bool? PassParameters = null, bool? Security = null, bool? Border = null, string? Scrolling = null);
internal sealed record DialogPcf(string Name, int[] Factors, DialogBinding[] Bindings, string? ConfigResource = null);
internal sealed record DialogBinding(
    string Property,
    string Target,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Static = false,
    string? Type = null);
internal sealed record DialogTarget(string Entity, string DefaultView, string[]? AvailableViews = null);
internal sealed record DialogSource(string Mode, string? Entity = null, string? Column = null, string? Name = null, DialogOption[]? Options = null, string? Initializer = null);
internal sealed record DialogOption(int Value, string Label);
internal sealed record DialogEvent(string Name, string Library, string Function, string? Target = null, string[]? Args = null,
    bool? PassExecutionContext = null, string? Parameters = null, bool? Internal = null);

internal static partial class DialogCompiler
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 64
    };
    internal static readonly JsonSerializerOptions Output = new(JsonSerializerDefaults.Web)
    { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    internal static DialogSpec Parse(JsonObject node)
    {
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(node);
            if (bytes.Length > 1048576) throw new DialogException("/spec", "Maximum spec size is 1 MiB.");
            RejectNulls(node, "/spec");
            var spec = JsonSerializer.Deserialize<DialogSpec>(bytes, Json)!;
            // Querystringparameter stores only name and type. Default omitted caller metadata
            // on import, keeping the exported JSON unchanged. RejectNulls excludes explicit null.
            var parameters = spec.Parameters ?? [];
            for (int i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].Direction is null)
                    parameters[i] = parameters[i] with { Direction = "inout" };
                else if (parameters[i].Direction is not ("in" or "out" or "inout"))
                    throw new DialogException($"/spec/parameters/{i}/direction", "Specify in, out or inout.");
            }
            return spec;
        }
        catch (JsonException e)
        {
            var path = (e.Path ?? "$").Replace("$", "/spec").Replace('.', '/').Replace('[', '/').Replace("]", "");
            throw new DialogException(path, "Invalid property, shape or value in dialog spec.");
        }
    }

    private static void RejectNulls(JsonNode? value, string path)
    {
        if (value == null) throw new DialogException(path, "Omit unused keys instead of null.");
        if (value is JsonArray a) for (int i = 0; i < a.Count; i++) RejectNulls(a[i], path + "/" + i);
        if (value is JsonObject obj) foreach (var (key, item) in obj) RejectNulls(item, path + "/" + key);
        if (value is JsonValue v && v.TryGetValue<string>(out var s))
        {
            try { XmlConvert.VerifyXmlChars(s); }
            catch (XmlException) { throw new DialogException(path, "Invalid XML character."); }
        }
    }

    private static bool Matches(string value, string pattern) =>
        Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    internal static bool Library(string value) => value.Length <= 300 && Matches(value, @"\A[a-zA-Z][a-zA-Z0-9]*_[a-zA-Z0-9_./-]+\.js\z")
        && !value.Contains("..") && !value.Contains("//");
    private static void Check(bool condition, string path, string message)
    {
        if (!condition) throw new DialogException("/spec" + path, message);
    }

    internal static void Validate(DialogSpec s)
    {
        bool Logical(string name) => name.Length <= 200 && name.Contains('_') && Matches(name, @"\A[a-z][a-z0-9_]+\z");
        Check(s.Version == 1, "/version", "Only version 1 is supported.");
        Check(Logical(s.UniqueName), "/unique_name", "Use lowercase publisher_prefix and a logical name.");
        Check(s.Lcid > 0, "/lcid", "Expected positive LCID.");
        Check(s.Tabs.Length is >= 1 and <= 64, "/tabs", "Expected 1 to 64 tabs.");
        Check(s.Parameters?.Length is not > 256 && s.Events?.Length is not > 512, "", "Too many parameters or handlers.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var controls = new Dictionary<string, string>(StringComparer.Ordinal);
        int index = 0;
        foreach (var p in s.Parameters ?? [])
        {
            var path = $"/parameters/{index++}";
            Check(Logical(p.Name) && names.Add(p.Name), path + "/name", "Invalid or duplicate parameter.");
            Check(p.Type is "SafeString" or "Integer" or "Boolean" or "UniqueId" or "PositiveInteger" or "EntityType" or "Object" or "Long" or "DateTime", path + "/type", "Unsupported parameter type.");
        }
        void Group(DialogControl[]? group, string path, string? only)
        {
            int j = 0;
            foreach (var c in group ?? [])
            {
                var cp = path + "/" + j++;
                Check(Logical(c.Id) && names.Add(c.Id), cp + "/id", "Duplicate or invalid control ID.");
                Check(controls.Count < 1000 && Classes.ContainsKey(c.Kind) && (only == null ? c.Kind != "button" : c.Kind == only), cp + "/kind", "Unsupported control or placement.");
                controls.Add(c.Id, c.Kind);
                Check(c.Label != null && (c.Kind is not ("label" or "button") || !string.IsNullOrWhiteSpace(c.Label)), cp + "/label", "A label is required.");
                Check(c.Title == null || c.Kind == "label", cp + "/title", "Only labels take title.");
                Check((c.Kind != "label" || c.Disabled == null) && (c.Kind is not ("label" or "button") || c.Required == null), cp, "Unsupported control flags.");
                Check(c.Required != true || c.Visible != false && c.Disabled != true, cp, "Required input is inaccessible.");
                Check(c.Kind switch
                {
                    "text" or "textarea" or "email" or "ticker" or "url" => c.MaxLength is > 0 and <= 10485760,
                    "placeholder" => c.MaxLength == null || c.MaxLength is > 0 and <= 10485760,
                    _ => c.MaxLength == null
                }, cp + "/max_length", "Invalid max_length.");
                Check(c.Rows == null || only == null && c.Kind is "textarea" or "grid" or "chart" or "iframe" or "placeholder" or "label" && c.Rows is >= 1 and <= 100, cp + "/rows", "Invalid rows.");
                Check(c.Pcf == null || only == null, cp + "/pcf", "PCF requires a body field.");
                CheckValue(s, c, cp);
                Check(c.Kind is "grid" or "chart" ? c.View != null : c.View == null, cp + "/view", "Grid and chart require a view.");
                Check(c.Kind == "chart" ? !string.IsNullOrWhiteSpace(c.Visualization) : c.Visualization == null, cp + "/visualization", "Chart requires a visualization.");
                Check(c.Kind == "iframe" ? c.Resource != null : c.Resource == null, cp + "/resource", "Only iframe can use an HTML resource.");
                Check(c.Kind == "grid"
                    ? (c.RecordsPerPage == null || c.RecordsPerPage > 0) &&
                      (c.RelationshipName == null || !string.IsNullOrWhiteSpace(c.RelationshipName)) &&
                      (c.AutoExpand == null || c.AutoExpand is "Fixed" or "Auto")
                    : c.RecordsPerPage == null && c.EnableQuickFind == null && c.EnableViewPicker == null &&
                      c.EnableJumpBar == null && c.EnableChartPicker == null && c.RelationshipName == null && c.AutoExpand == null,
                    cp, "Invalid grid parameters.");
                Check(c.Kind == "iframe"
                    ? c.Scrolling == null || c.Scrolling is "auto" or "yes" or "no"
                    : c.PassParameters == null && c.Security == null && c.Border == null && c.Scrolling == null,
                    cp, "Invalid iframe parameters.");
                Check(c.Kind != "placeholder" || c.Pcf != null, cp + "/pcf", "A placeholder requires a supported PCF.");
            }
        }
        static bool TryParsePercent(string? value, out int pct)
        {
            pct = 0;
            return value != null && Matches(value, @"\A[1-9][0-9]*%\z") && int.TryParse(value[..^1], out pct) && pct is >= 1 and <= 100;
        }
        Check(s.Header?.Length is not > 2, "/header", "At most two labels.");
        Group(s.Header, "/header", "label");
        foreach (var (tab, i) in s.Tabs.Select((item, i) => (item, i)))
        {
            var path = $"/tabs/{i}";
            Check(Logical(tab.Name) && names.Add(tab.Name) && tab.Sections.Length is >= 1 and <= 12, path, "Use a unique tab with 1–12 sections.");
            Group(tab.Header, path + "/header", "label");
            bool hasColumn = tab.Sections.Any(sec => sec.Column.HasValue);
            bool hasWidth = tab.Sections.Any(sec => sec.Width != null);
            foreach (var (section, j) in tab.Sections.Select((item, j) => (item, j)))
            {
                var sp = path + "/sections/" + j;
                Check(Logical(section.Name) && names.Add(section.Name) && section.Controls.Length > 0, sp, "Use a unique nonempty section.");
                Check(section.CellLabelPosition == null || section.CellLabelPosition is "Top" or "Left", sp + "/cell_label_position", "Use Top or Left.");
                Check(section.CellLabelAlignment == null || section.CellLabelAlignment is "Left" or "Center" or "Right", sp + "/cell_label_alignment", "Use Left, Center or Right.");
                Check(section.LabelWidth == null || section.LabelWidth > 0, sp + "/label_width", "Expected positive label_width.");
                if (section.Width != null)
                    Check(TryParsePercent(section.Width, out _), sp + "/width", "Expected percentage width 1%–100%.");
                if (hasColumn)
                    Check(section.Column is >= 0, sp + "/column", "Specify non-negative column index on all sections when using column layout.");
                Group(section.Controls, sp + "/controls", null);
            }
            if (hasColumn)
            {
                var groups = tab.Sections.GroupBy(sec => sec.Column!.Value).OrderBy(g => g.Key).ToList();
                Check(groups.Select(g => g.Key).SequenceEqual(Enumerable.Range(0, groups.Count)), path + "/sections", "Column indices must be contiguous starting at 0.");
                int sum = 0;
                foreach (var g in groups)
                {
                    var widths = g.Select(sec => sec.Width).Where(w => w != null).Distinct(StringComparer.Ordinal).ToList();
                    int pct = 0;
                    Check(widths.Count == 1 && TryParsePercent(widths[0], out pct), path + "/sections", "Each column must have a single consistent percentage width.");
                    sum += pct;
                }
                Check(sum == 100, path + "/sections", "Column widths must sum to 100%.");
            }
            else if (hasWidth)
            {
                int sum = 0;
                foreach (var (section, j) in tab.Sections.Select((item, j) => (item, j)))
                {
                    Check(TryParsePercent(section.Width, out var pct), $"{path}/sections/{j}/width", "Specify percentage width on all sections in a multi-column tab.");
                    sum += pct;
                }
                Check(sum == 100, path + "/sections", "Column widths must sum to 100%.");
            }
            Group(tab.Footer, path + "/footer", "button");
        }
        Group(s.Footer, "/footer", "button");
        index = 0;
        foreach (var e in s.Events ?? [])
        {
            var path = $"/events/{index++}";
            Check(Library(e.Library), path + "/library", "Expected a JS web resource name without prefix $webresource:.");
            Check(Matches(e.Function, @"\A[A-Za-z_$][A-Za-z0-9_$]*(\.[A-Za-z_$][A-Za-z0-9_$]*)*\z")
                && !e.Function.Split('.').Any(x => x is "constructor" or "__proto__" or "prototype"), path + "/function", "Invalid handler path.");
            Check(e.Args == null || e.Parameters == null, path + "/parameters", "Cannot specify both args and parameters.");
            Check(e.Args == null || e.Name == "onclick" && e.Args.Length == 1 && s.Tabs.Length > 1 && s.Tabs.Any(t => t.Name == e.Args[0]), path + "/args", "Expected a single destination tab.");
            var kind = controls.GetValueOrDefault(e.Target ?? "");
            Check(e.Name switch { "onload" => e.Target == null, "onclick" => kind == "button", "onchange" => kind is not (null or "label" or "button"), _ => false }, path + "/target", "Event target does not match its kind.");
        }
        if (s.Tabs.Length > 1) CheckWizard(s);
        Check((s.Includes ?? []).All(Library) && (s.Includes ?? []).Distinct().Count() == (s.Includes?.Length ?? 0), "/includes", "Invalid or duplicate JS include.");
    }
}
