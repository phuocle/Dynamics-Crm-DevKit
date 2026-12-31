using System.Xml;
using System.Xml.Schema;
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Ids = DynamicsCrm.DevKit.Shared.Models.ControlDialogClassId;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;

internal static class DialogSchema
{
    private static readonly Lazy<XmlSchemaSet> Schemas = new(() =>
    {
        using var stream = typeof(DialogSchema).Assembly.GetManifestResourceStream("DynamicsCrm.DevKit.Cli.Mcp.Resources.DialogType8.xsd")
            ?? throw new InvalidOperationException("Missing dialog schema.");
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit });
        var set = new XmlSchemaSet { XmlResolver = null };
        set.Add(null, reader);
        set.Compile();
        return set;
    });

    internal static List<DialogIssue> Validate(XElement form)
    {
        var errors = new List<DialogIssue>();
        var document = new XDocument(new XElement(form));
        document.Validate(Schemas.Value, (source, e) =>
        {
            if (errors.Count >= 100) return;
            var element = source as XElement ?? (source as XAttribute)?.Parent;
            errors.Add(new("D8_SCHEMA", element == null ? "/" : Path(element), "Dialog XML violates the structural schema.",
                Line: e.Exception.LineNumber, Column: e.Exception.LinePosition));
        });
        return errors;
    }

    internal static string Path(XElement node) => "/" + string.Join("/", node.AncestorsAndSelf().Reverse()
        .Select(n => n.Name.LocalName + "[" + (n.ElementsBeforeSelf(n.Name).Count() + 1) + "]"));

    internal static List<DialogIssue> Semantics(XElement form)
    {
        var errors = new List<DialogIssue>();
        void Add(XElement node, string message)
        {
            if (errors.Count < 100) errors.Add(new("D8_REFERENCE", Path(node), message));
        }
        var controls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<Guid>();
        var controlIds = new HashSet<Guid>();
        var handlers = form.Descendants("event").ToList();
        bool init = handlers.Any(e => (string?)e.Attribute("name") == "onload" && e.Descendants("Handler").Any(h => (string?)h.Attribute("enabled") == "true"));
        foreach (var n in form.Descendants())
        {
            var a = n.Name.LocalName switch
            {
                "control" => "uniqueid",
                "Handler" => "handlerUniqueId",
                "cell" or "header" or "footer" or "section" or "tab" or "tabheader" or "tabfooter" => "id",
                _ => null
            };
            if (a != null && n.Attribute(a) is { } attr)
            {
                if (!Guid.TryParse(attr.Value, out var id) || id == Guid.Empty || !ids.Add(id)) Add(n, "Invalid or repeated node GUID.");
                if (n.Name == "control") controlIds.Add(id);
            }
            if (n.Name != "control") continue;
            var kind = Kind(n);
            if (!controls.TryAdd((string?)n.Attribute("id") ?? "", kind)) Add(n, "Duplicate control ID.");
            if (kind == "unknown") Add(n, "Unrecognized class ID.");
            var p = n.Element("parameters");
            if (p?.Element("OptionSetId") is { } opt && Guid.TryParse(opt.Value, out var option) && option == Guid.Empty && !init)
                Add(n, "Dynamic choice needs an initializer.");
            if (kind is "label" or "button" or "integer" or "text" or "textarea" && p != null)
                foreach (var item in p.Elements())
                    if (!(kind switch
                    {
                        "label" => item.Name == "IsTitle",
                        "text" or "textarea" => item.Name.LocalName is "MaxLength" or "Format",
                        "integer" => item.Name.LocalName is "MinValue" or "MaxValue",
                        _ => false
                    })) Add(item, "Unexpected parameter for this class.");
        }
        foreach (var e in handlers)
        {
            var key = (string?)e.Attribute("attribute");
            if (key != null && (!controls.TryGetValue(key, out var kind) || (string?)e.Attribute("name") == "onclick" && kind != "button"))
                Add(e, "Event target mismatch.");
        }
        var factors = new HashSet<(Guid, int)>();
        foreach (var d in form.Descendants("controlDescription"))
        {
            if (!Guid.TryParse((string?)d.Attribute("forControl"), out var id) || !controlIds.Contains(id)) Add(d, "Orphan PCF binding.");
            foreach (var pcf in d.Elements("customControl"))
            {
                var factor = int.TryParse((string?)pcf.Attribute("formFactor"), out var value) ? value : -1;
                if (!factors.Add((id, factor))) Add(pcf, "Duplicate PCF target and form factor.");
            }
        }
        return errors;
    }

    internal static string Kind(XElement control)
    {
        if (!Guid.TryParse((string?)control.Attribute("classid"), out var id)) return "unknown";
        if (id == Guid.Parse(Ids.SUBGRID_CHART) && control.Element("parameters")?.Element("ChartGridMode")?.Value == "Chart") return "chart";
        return DialogCompiler.Classes.FirstOrDefault(k => Guid.Parse(k.Value) == id).Key ?? "unknown";
    }
}
