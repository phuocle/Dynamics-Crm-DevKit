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
    private static Dictionary<string, Guid> Identities(XElement? form)
    {
        var map = new Dictionary<string, Guid>(StringComparer.Ordinal);
        if (form == null) return map;
        string Attr(XElement n, string attr) => (string?)n.Attribute(attr) ?? "";
        foreach (var n in form.Descendants())
        {
            var tag = n.Name.LocalName;
            var attribute = "id";
            string key;
            switch (tag)
            {
                case "header": case "footer": key = tag; break;
                case "tabheader": case "tabfooter": key = Attr(n.Parent!, "name") + "/" + tag; break;
                case "tab": case "section": key = tag + "/" + Attr(n, "name"); break;
                case "cell":
                    key = n.Element("control") is { } ctrl
                        ? "cell/" + Attr(ctrl, "id")
                        : "spacer/" + Attr(n, "id");
                    break;
                case "control": key = "control/" + Attr(n, "id"); attribute = "uniqueid"; break;
                case "Handler":
                    var evt = n.Ancestors("event").First();
                    var prefix = n.Parent?.Name.LocalName == "InternalHandlers" ? "internal" : "handler";
                    key = string.Join("/", prefix, Attr(evt, "name"), Attr(evt, "attribute"), Attr(n, "libraryName"), Attr(n, "functionName"), n.ElementsBeforeSelf().Count());
                    attribute = "handlerUniqueId";
                    break;
                default: continue;
            }
            if (!Guid.TryParse(Attr(n, attribute), out var id) || !map.TryAdd(key, id))
                throw new DialogException("/form", "Cannot retain ambiguous structural identifiers.", "D8_MERGE");
        }
        return map;
    }

    internal static DialogSpec Lossless(Microsoft.Xrm.Sdk.Entity current, XElement prior, DialogRecords? records = null)
    {
        DialogException Unsafe() => new("/form", "This dialog cannot be edited without losing information.", "D8_MERGE");
        if (DialogSchema.Validate(prior).Count != 0 || DialogSchema.Semantics(prior).Count != 0) throw Unsafe();
        var projected = DialogXmlReader.Project(current, prior, records);
        var built = records != null ? ResolveAndBuild(projected, records) : Build(projected);
        if (!Equivalent(prior, built)) throw Unsafe();
        return projected;
    }

    internal static XElement Replacement(Microsoft.Xrm.Sdk.Entity current, DialogSpec spec, DialogRecords records)
    {
        var prior = DialogXmlReader.Parse(current.GetAttributeValue<string>("formxml"));
        var model = Lossless(current, prior, records);
        if (model.UniqueName != spec.UniqueName || (model.Parameters ?? []).Any(p => !(spec.Parameters ?? []).Any(x => x.Name == p.Name && x.Type == p.Type)))
            throw new DialogException("/spec", "Dialog identity and existing parameter contracts must be retained.", "D8_MERGE");
        var next = ResolveAndBuild(spec, records, prior);
        var keys = Identities(next);
        if (Identities(prior).Any(item => !keys.TryGetValue(item.Key, out var id) || id != item.Value))
            throw new DialogException("/spec", "An existing node or handler would be lost. Explicit migrations are unsupported.", "D8_MERGE");
        foreach (var c in prior.Descendants("control"))
        {
            var updated = next.Descendants("control").Single(x => x.Attribute("id")!.Value == c.Attribute("id")!.Value);
            if (DialogSchema.Kind(c) != DialogSchema.Kind(updated))
                throw new DialogException("/spec", "Changing an existing control type requires a migration.", "D8_MERGE");
        }
        // A replacement must itself be editable to support a verified undo.
        Lossless(current, next, records);
        return next;
    }
}
