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
    internal static readonly IReadOnlyDictionary<string, string> Classes = new Dictionary<string, string>
    {
        ["label"] = Ids.LABEL,
        ["button"] = Ids.BUTTON,
        ["text"] = Ids.SLT_TEXT,
        ["textarea"] = Ids.SLT_TEXT_AREA,
        ["integer"] = Ids.NUMBER_WHOLE_NUMBER,
        ["email"] = Ids.SLT_EMAIL,
        ["url"] = Ids.SLT_URL,
        ["ticker"] = Ids.SLT_TICKER_SYMBOL,
        ["datetime"] = Ids.DATETIME,
        ["decimal"] = Ids.NUMBER_DECIMAL_NUMBER,
        ["float"] = Ids.NUMBER_FLOATING_POINT_NUMBER,
        ["currency"] = Ids.NUMBER_CURRENCY,
        ["language"] = Ids.DROPDOWN_LANGUAGE,
        ["timezone"] = Ids.DROPDOWN_TIMEZONE,
        ["duration"] = Ids.DROPDOWN_DURATION,
        ["lookup"] = Ids.LOOKUP,
        ["choice"] = Ids.OPTIONSET_OPTIONSET,
        ["multi_choice"] = Ids.OPTIONSET_MULTISELECT_OPTIONSET,
        ["checkbox"] = Ids.TWOOPTIONS_CHECKBOX,
        ["boolean_select"] = Ids.TWOOPTIONS_DROPDOWN,
        ["placeholder"] = Ids.PLACE_HOLDER_CONTROL,
        ["grid"] = Ids.SUBGRID_CHART,
        ["chart"] = Ids.SUBGRID_CHART,
        ["iframe"] = Ids.IFRAME,
        ["regarding"] = Ids.REGARDING
    };

    internal static XElement Build(DialogSpec spec, Func<Guid>? allocate = null, XElement? prior = null) =>
        Render(spec, Resolve(spec, null), allocate, prior);

    private static XElement Render(DialogSpec spec, Dictionary<string, ResolvedControl> resolved, Func<Guid>? allocate, XElement? prior)
    {
        allocate ??= Guid.NewGuid;
        var existing = Identities(prior);
        var ids = new HashSet<Guid>();
        string New(string key)
        {
            Guid id = existing.TryGetValue(key, out var retained) ? retained : allocate();
            if (id == Guid.Empty || !ids.Add(id)) throw new DialogException("/spec", "Empty or duplicate generated identifier.");
            return id.ToString("B").ToUpperInvariant();
        }
        XElement Labels(string? text) => new("labels", new XElement("label", A("description", text ?? ""), A("languagecode", spec.Lcid)));
        var descriptions = new XElement("controlDescriptions");
        XElement Cell(DialogControl c)
        {
            var cell = new XElement("cell", A("id", New("cell/" + c.Id)), A("visible", c.Visible ?? true), Labels(c.Label));
            if (c.Rows.HasValue && (c.Kind == "textarea" || c.Rows.Value > 1)) cell.SetAttributeValue("rowspan", c.Rows);
            var node = new XElement("control", A("uniqueid", New("control/" + c.Id)), A("id", c.Id), A("classid", "{" + Classes[c.Kind] + "}"), A("isunbound", true));
            if (c.Kind != "label") node.SetAttributeValue("disabled", c.Disabled ?? false);
            if (c.Kind is not ("label" or "button")) node.SetAttributeValue("isrequired", c.Required ?? false);
            var parameters = new XElement("parameters");
            switch (c.Kind)
            {
                case "button": break;
                case "label": parameters.Add(new XElement("IsTitle", c.Title ?? false)); break;
                case "text": case "textarea": parameters.Add(new XElement("MaxLength", c.MaxLength), new XElement("Format", c.Kind == "text" ? "SingleLineOfText" : "TextArea")); break;
                default: parameters.Add(resolved[c.Id].Parameters.Elements()); break;
            }
            if (parameters.HasElements) node.Add(parameters);
            if (resolved.TryGetValue(c.Id, out var extras) && extras.Description is { } description)
            {
                var binding = new XElement(description);
                binding.SetAttributeValue("forControl", node.Attribute("uniqueid")!.Value);
                descriptions.Add(binding);
            }
            cell.Add(node);
            return cell;
        }
        XElement? Band(string name, DialogControl[]? controls, string scope = "")
        {
            if (controls is not { Length: > 0 }) return null;
            var rows = new XElement("rows");
            var band = new XElement(name, A("id", New(scope + name)), rows);
            if (name.EndsWith("footer", StringComparison.Ordinal)) rows.Add(new XElement("row", controls.Select(Cell)));
            else foreach (var c in controls) rows.Add(new XElement("row", Cell(c)));
            return band;
        }
        XElement RenderSection(DialogSection s)
        {
            var sectionId = New("section/" + s.Name);
            var rows = new XElement("rows");
            foreach (var c in s.Controls)
            {
                rows.Add(new XElement("row", Cell(c)));
                for (int i = 1; i < (c.Rows ?? 1); i++) rows.Add(new XElement("row"));
            }
            return new XElement("section", A("id", sectionId), A("name", s.Name),
                A("labelwidth", s.LabelWidth ?? 115), A("showlabel", s.ShowLabel ?? false),
                A("visible", s.Visible ?? true), A("celllabelalignment", s.CellLabelAlignment ?? "Left"),
                A("celllabelposition", s.CellLabelPosition ?? "Top"), Labels(s.Label), rows);
        }
        var form = new XElement("form");
        if (spec.Parameters is { Length: > 0 }) form.Add(new XElement("formparameters",
            spec.Parameters.Select(p => new XElement("querystringparameter", A("name", p.Name), A("type", p.Type)))));
        var events = new XElement("events");
        foreach (var group in (spec.Events ?? []).GroupBy(e => (e.Name, e.Target)))
        {
            var evt = new XElement("event", A("name", group.Key.Name), A("application", false), A("active", false));
            evt.SetAttributeValue("attribute", group.Key.Target);
            var handlers = new XElement("Handlers");
            var internalHandlers = new XElement("InternalHandlers");
            foreach (var e in group)
            {
                var lib = "$webresource:" + e.Library;
                var container = e.Internal == true ? internalHandlers : handlers;
                var prefix = e.Internal == true ? "internal" : "handler";
                var eventParams = e.Parameters ?? (e.Args == null ? "" : "'" + e.Args[0] + "'");
                container.Add(new XElement("Handler", A("functionName", e.Function), A("libraryName", lib),
                    A("handlerUniqueId", New($"{prefix}/{e.Name}/{e.Target}/{lib}/{e.Function}/{container.Elements().Count()}")),
                    A("enabled", true), A("parameters", eventParams), A("passExecutionContext", e.PassExecutionContext ?? true)));
            }
            if (handlers.HasElements) evt.Add(handlers);
            if (internalHandlers.HasElements) evt.Add(internalHandlers);
            events.Add(evt);
        }
        if (events.HasElements) form.Add(events);
        if (spec.Includes is { Length: > 0 }) form.Add(new XElement("clientresources", new XElement("internalresources",
            new XElement("clientincludes", spec.Includes.Select(i => new XElement("internaljscriptfile", A("src", "$webresource:" + i)))))));
        form.Add(Band("header", spec.Header));
        var tabs = new XElement("tabs");
        foreach (var t in spec.Tabs)
        {
            var tab = new XElement("tab", A("id", New("tab/" + t.Name)), A("name", t.Name), A("visible", t.Visible ?? (t == spec.Tabs[0])), A("expanded", true),
                A("verticallayout", true), A("locklevel", 0), Labels(t.Label));
            var columns = new XElement("columns");
            if (t.Sections.Any(sec => sec.Column.HasValue))
            {
                foreach (var colGroup in t.Sections.GroupBy(sec => sec.Column!.Value).OrderBy(g => g.Key))
                {
                    var width = colGroup.Select(sec => sec.Width).First(w => w != null)!;
                    columns.Add(new XElement("column", A("width", width), new XElement("sections", colGroup.Select(RenderSection))));
                }
            }
            else if (t.Sections.Any(sec => sec.Width != null))
            {
                foreach (var s in t.Sections)
                    columns.Add(new XElement("column", A("width", s.Width!), new XElement("sections", RenderSection(s))));
            }
            else
            {
                columns.Add(new XElement("column", A("width", "100%"), new XElement("sections", t.Sections.Select(RenderSection))));
            }
            tab.Add(Band("tabheader", t.Header, t.Name + "/"), columns, Band("tabfooter", t.Footer, t.Name + "/"));
            tabs.Add(tab);
        }
        form.Add(tabs, Band("footer", spec.Footer));
        if (descriptions.HasElements) form.Add(descriptions);
        if (form.ToString(SaveOptions.DisableFormatting).Length > DialogXmlReader.Limit) throw new DialogException("/spec", "Generated XML too large.");
        if (DialogSchema.Validate(form).Concat(DialogSchema.Semantics(form)).FirstOrDefault() is { } issue) throw new DialogException(issue);
        return form;
    }

    internal static bool Equivalent(XElement a, XElement b, bool ignoreIds = true) =>
        XNode.DeepEquals(Normalize(a, ignoreIds), Normalize(b, ignoreIds));

    internal static (string Path, string Message)? FindFirstDiff(XElement actual, XElement expected, bool ignoreIds = true)
    {
        var na = Normalize(actual, ignoreIds);
        var nb = Normalize(expected, ignoreIds);
        if (XNode.DeepEquals(na, nb)) return null;
        return DiffNodes(na, nb) ?? ("/form", "Unmodeled content must be preserved.");
    }

    private static (string Path, string Message)? DiffNodes(XElement a, XElement b)
    {
        var path = DialogSchema.Path(a);
        if (a.Name != b.Name)
            return (path, $"Unexpected element <{a.Name.LocalName}> (expected <{b.Name.LocalName}>).");

        var aAttrs = a.Attributes().ToDictionary(x => x.Name.LocalName, x => x.Value, StringComparer.Ordinal);
        var bAttrs = b.Attributes().ToDictionary(x => x.Name.LocalName, x => x.Value, StringComparer.Ordinal);
        foreach (var kv in aAttrs)
        {
            if (!bAttrs.TryGetValue(kv.Key, out var bVal))
                return ($"{path}/@{kv.Key}", $"Unmodeled attribute '{kv.Key}'='{kv.Value}' on <{a.Name.LocalName}>.");
            if (kv.Value != bVal)
                return ($"{path}/@{kv.Key}", $"Attribute '{kv.Key}' differs (actual='{kv.Value}', rebuilt='{bVal}') on <{a.Name.LocalName}>.");
        }
        foreach (var kv in bAttrs)
        {
            if (!aAttrs.ContainsKey(kv.Key))
                return ($"{path}/@{kv.Key}", $"Missing expected attribute '{kv.Key}'='{kv.Value}' on <{a.Name.LocalName}>.");
        }

        var aKids = a.Elements().ToList();
        var bKids = b.Elements().ToList();
        if (aKids.Count == 0 && bKids.Count == 0)
        {
            if (a.Value != b.Value)
                return (path, $"Text value differs on <{a.Name.LocalName}>.");
            return null;
        }

        var min = Math.Min(aKids.Count, bKids.Count);
        for (int i = 0; i < min; i++)
        {
            if (DiffNodes(aKids[i], bKids[i]) is { } childDiff)
                return childDiff;
        }
        if (aKids.Count > bKids.Count)
            return (DialogSchema.Path(aKids[min]), $"Unmodeled element <{aKids[min].Name.LocalName}> must be preserved.");
        if (bKids.Count > aKids.Count)
            return ($"{path}/{bKids[min].Name.LocalName}", $"Missing expected element <{bKids[min].Name.LocalName}>.");
        return null;
    }

    internal static XElement Normalize(XElement root, bool ignoreIds)
    {
        var map = new Dictionary<Guid, int>();
        var copy = new XElement(root);
        // Sort unordered <xs:all> child blocks before assigning positional GUID indices so block order does not affect comparison.
        foreach (var n in copy.DescendantsAndSelf().ToList())
        {
            if (n.Name == "event")
                n.Elements("dependencies").Where(d => !d.HasElements && !d.HasAttributes).Remove();
            if (n.Name.LocalName is "form" or "tab" or "section" or "event" ||
                (n.Name == "parameters" && n.Parent?.Name.LocalName is "control" or "customControl"))
            {
                var ordered = n.Elements().OrderBy(e => e.Name.LocalName, StringComparer.Ordinal).ToList();
                if (ordered.Count > 1)
                {
                    n.Elements().Remove();
                    n.Add(ordered);
                }
            }
        }
        foreach (var n in copy.DescendantsAndSelf())
        {
            // Ignore indentation between elements. Preserve whitespace in leaf values.
            if (n.HasElements && n.Attribute(XNamespace.Xml + "space") == null)
                n.Nodes().OfType<XText>().Where(text => text is not XCData && string.IsNullOrWhiteSpace(text.Value)).Remove();
            if (n.Name == "DefaultValue" && !n.HasElements && n.Parent?.Name == "parameters" &&
                n.Parent.Parent is { Name.LocalName: "control" } ctrl &&
                DialogSchema.Kind(ctrl) is "checkbox" or "boolean_select" &&
                DialogXmlReader.TryParseBinaryDefault(n.Value, out var normalizedBinary))
            {
                n.Value = normalizedBinary ? "true" : "false";
            }
            NormalizeDefaultAttributes(n);
            foreach (var attr in n.Attributes())
            {
                var identity = attr.Name.LocalName is "handlerUniqueId" or "uniqueid" or "forControl" ||
                    attr.Name == "id" && n.Name != "control" && n.Name != "data";
                if ((identity || attr.Name == "classid") && Guid.TryParse(attr.Value, out var id))
                {
                    map.TryAdd(id, map.Count);
                    attr.Value = ignoreIds && identity ? "#" + map[id] : id.ToString("D");
                }
            }
            n.ReplaceAttributes(n.Attributes().OrderBy(x => x.Name.ToString(), StringComparer.Ordinal).ToArray());
        }
        return copy;
    }

    private static void NormalizeDefaultAttributes(XElement n)
    {
        static void RemoveIf(XElement el, string name, params string[] defaults)
        {
            if (el.Attribute(name) is { } attr && defaults.Any(d => string.Equals(attr.Value, d, StringComparison.OrdinalIgnoreCase)))
                attr.Remove();
        }

        switch (n.Name.LocalName)
        {
            case "cell":
                if ((string?)n.Attribute("rowspan") == "1" && n.Element("control") is { } ctrl && DialogSchema.Kind(ctrl) != "textarea")
                    n.Attribute("rowspan")?.Remove();
                RemoveIf(n, "colspan", "1");
                RemoveIf(n, "locklevel", "0");
                RemoveIf(n, "visible", "true");
                break;
            case "control":
                RemoveIf(n, "disabled", "false");
                RemoveIf(n, "isrequired", "false");
                break;
            case "tab":
                RemoveIf(n, "showlabel", "false");
                RemoveIf(n, "IsUserDefined", "0", "false");
                RemoveIf(n, "locklevel", "0");
                RemoveIf(n, "expanded", "true");
                RemoveIf(n, "verticallayout", "true");
                break;
            case "section":
                RemoveIf(n, "showbar", "false");
                RemoveIf(n, "locklevel", "0");
                RemoveIf(n, "IsUserDefined", "0", "false");
                RemoveIf(n, "columns", "1");
                RemoveIf(n, "visible", "true");
                RemoveIf(n, "labelwidth", "115");
                RemoveIf(n, "celllabelalignment", "Left");
                RemoveIf(n, "celllabelposition", "Top");
                break;
            case "event":
                RemoveIf(n, "active", "false");
                break;
            case "Handler":
                RemoveIf(n, "parameters", "");
                RemoveIf(n, "enabled", "true");
                RemoveIf(n, "passExecutionContext", "true");
                break;
        }
    }
    private static XAttribute A(string name, object value) => new(name, value);
}
