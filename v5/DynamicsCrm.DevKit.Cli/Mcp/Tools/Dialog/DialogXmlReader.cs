using System.IO;
using System.Xml;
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

internal static class DialogXmlReader
{
    internal const int Limit = 2 * 1024 * 1024;
    internal static XElement Parse(string xml)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = Limit };
        using var input = new StringReader(xml);
        using var reader = XmlReader.Create(input, settings);
        int count = 0;
        while (reader.Read())
            if (reader.Depth > 64 || reader.NodeType == XmlNodeType.Element && ++count > 50000) throw new XmlException("Dialog XML limit exceeded.");
        using var safe = XmlReader.Create(new StringReader(xml), settings);
        var root = XElement.Load(safe, LoadOptions.SetLineInfo);
        if (root.Name != "form") throw new XmlException("Expected an unqualified form.");
        return root;
    }

    internal static DialogSpec Project(Entity row, XElement form)
    {
        string Text(XElement n, string key) => (string?)n.Attribute(key) ?? "";
        string Label(XElement n) => (string?)n.Element("labels")?.Element("label")?.Attribute("description") ?? "";
        string Lib(string value) => value.StartsWith("$webresource:", StringComparison.Ordinal) ? value[13..] : value;
        var events = form.Elements("events").Elements("event").SelectMany(e => e.Elements("Handlers").Elements("Handler")
            .Select(h => new DialogEvent(Text(e, "name"), Lib(Text(h, "libraryName")), Text(h, "functionName"), (string?)e.Attribute("attribute"),
                Text(h, "parameters") is { Length: > 2 } arg && arg.StartsWith("'") && arg.EndsWith("'") ? [arg[1..^1]] : null))).ToArray();
        var dynamicInitializer = events
            .Where(e => e.Name == "onload" && !string.IsNullOrWhiteSpace(e.Function))
            .GroupBy(e => e.Function)
            .Where(g => g.Count() == 1)
            .Select(g => g.Key)
            .FirstOrDefault();
        var descByControl = form.Elements("controlDescriptions").Elements("controlDescription")
            .Where(d => Guid.TryParse((string?)d.Attribute("forControl"), out _))
            .GroupBy(d => Guid.Parse((string)d.Attribute("forControl")!))
            .ToDictionary(g => g.Key, g => g.First());
        DialogControl[]? Controls(XElement? band)
        {
            if (band == null) return null;
            return band.Elements("rows").Elements("row").Elements("cell").Select(cell =>
            {
                var c = cell.Element("control") ?? throw new DialogException("/form", "Unsupported spacer.");
                var p = c.Element("parameters");
                var kind = DialogSchema.Kind(c);
                var rowspan = (int?)cell.Attribute("rowspan");
                var rows = kind == "textarea" ? rowspan : (rowspan == 1 ? null : rowspan);
                DialogPcf? pcf = null;
                if (Guid.TryParse(Text(c, "uniqueid"), out var uid) && descByControl.TryGetValue(uid, out var desc))
                {
                    var customControls = desc.Elements("customControl").ToList();
                    var pcfName = (string?)customControls.FirstOrDefault()?.Attribute("name");
                    if (!string.IsNullOrWhiteSpace(pcfName))
                    {
                        var factors = customControls
                            .Select(cc => int.TryParse((string?)cc.Attribute("formFactor"), out var ff) ? ff : -1)
                            .Where(ff => ff >= 0)
                            .ToArray();
                        string? configResource = null;
                        var bindings = new List<DialogBinding>();
                        foreach (var pe in customControls[0].Element("parameters")?.Elements() ?? [])
                        {
                            if (pe.Name.LocalName == "configUrl" && (string?)pe.Attribute("static") == "true")
                            {
                                var val = pe.Value;
                                configResource = val.StartsWith("/WebResources/", StringComparison.OrdinalIgnoreCase) ? val["/WebResources/".Length..] : val;
                            }
                            else
                            {
                                bindings.Add(new DialogBinding(pe.Name.LocalName, pe.Value));
                            }
                        }
                        pcf = new DialogPcf(pcfName, factors, bindings.ToArray(), configResource);
                    }
                }
                DialogSource? source = null;
                JsonElement? defaultValue = null;
                if (kind is "choice" or "multi_choice" or "checkbox" or "boolean_select")
                {
                    bool binary = kind is "checkbox" or "boolean_select";
                    var defaultText = p?.Element("DefaultValue")?.Value;
                    if (p?.Element("OptionSetId") is { } optEl &&
                        Guid.TryParse(optEl.Value, out var optId) && optId == Guid.Empty)
                    {
                        DialogOption[] options;
                        if (binary)
                        {
                            options = [new DialogOption(0, "No"), new DialogOption(1, "Yes")];
                            if (bool.TryParse(defaultText, out var bVal))
                                defaultValue = JsonSerializer.SerializeToElement(bVal);
                        }
                        else if (int.TryParse(defaultText, out var iVal))
                        {
                            options = [new DialogOption(iVal, "Default")];
                            defaultValue = JsonSerializer.SerializeToElement(iVal);
                        }
                        else
                        {
                            options = [new DialogOption(0, "Dynamic")];
                        }
                        source = new DialogSource("dynamic", Options: options, Initializer: dynamicInitializer);
                    }
                    else if (p?.Element("OptionSetName")?.Value is { Length: > 0 } optName)
                    {
                        source = new DialogSource("global", Name: optName);
                        if (binary && bool.TryParse(defaultText, out var bVal))
                            defaultValue = JsonSerializer.SerializeToElement(bVal);
                        else if (!binary && int.TryParse(defaultText, out var iVal))
                            defaultValue = JsonSerializer.SerializeToElement(iVal);
                    }
                }

                DialogTarget[]? targets = null;
                bool? disableViewPicker = null, disableQuickFind = null, disableMru = null, autoResolve = null,
                    useMainFormDialogForCreate = null, useMainFormDialogForEdit = null;
                if (kind == "lookup" && p != null)
                {
                    var availableIds = ((string?)p.Element("AvailableViewIds") ?? "")
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var rawTargets = p.Element("TargetEntities")?.Elements("TargetEntity")
                        .Select(te => new DialogTarget(
                            (string?)te.Element("EntityLogicalName") ?? "",
                            (string?)te.Element("DefaultViewId") ?? ""))
                        .Where(t => !string.IsNullOrWhiteSpace(t.Entity) && !string.IsNullOrWhiteSpace(t.DefaultView))
                        .ToArray();
                    if (rawTargets is { Length: > 0 })
                    {
                        if (availableIds.Length > 1 ||
                            (availableIds.Length == 1 && !string.Equals(availableIds[0], rawTargets[0].DefaultView, StringComparison.OrdinalIgnoreCase)))
                        {
                            rawTargets[0] = rawTargets[0] with { AvailableViews = availableIds };
                        }
                        targets = rawTargets;
                    }
                    disableViewPicker = (bool?)p.Element("DisableViewPicker");
                    disableQuickFind = (bool?)p.Element("DisableQuickFind");
                    disableMru = (bool?)p.Element("DisableMru");
                    autoResolve = (bool?)p.Element("AutoResolve");
                    useMainFormDialogForCreate = (bool?)p.Element("useMainFormDialogForCreate");
                    useMainFormDialogForEdit = (bool?)p.Element("useMainFormDialogForEdit");
                }

                DialogTarget? view = null;
                string? visualization = null;
                if (kind is "grid" or "chart" && p != null)
                {
                    var targetEntity = (string?)p.Element("TargetEntityType");
                    var viewId = (string?)p.Element("ViewId");
                    if (!string.IsNullOrWhiteSpace(targetEntity) && !string.IsNullOrWhiteSpace(viewId))
                    {
                        var viewIds = ((string?)p.Element("ViewIds") ?? "")
                            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        var availableViews = viewIds.Length > 1 ||
                            (viewIds.Length == 1 && !string.Equals(viewIds[0], viewId, StringComparison.OrdinalIgnoreCase))
                            ? viewIds
                            : null;
                        view = new DialogTarget(targetEntity, viewId, availableViews);
                    }
                    if (kind == "chart")
                        visualization = (string?)p.Element("VisualizationId");
                }

                string? resource = null;
                if (kind == "iframe" && p?.Element("Url")?.Value is { Length: > 0 } iframeUrl)
                {
                    resource = iframeUrl.StartsWith("/WebResources/", StringComparison.OrdinalIgnoreCase)
                        ? iframeUrl["/WebResources/".Length..]
                        : iframeUrl;
                }

                return new DialogControl(kind, Text(c, "id"), Label(cell), (bool?)cell.Attribute("visible"),
                    (bool?)c.Attribute("disabled"), (bool?)c.Attribute("isrequired"), (bool?)p?.Element("IsTitle"),
                    (int?)p?.Element("MaxLength"), (decimal?)p?.Element("MinValue"), (decimal?)p?.Element("MaxValue"), rows,
                    (int?)p?.Element("Precision"), kind is "datetime" or "placeholder" ? (string?)p?.Element("Format") : null,
                    Source: source, DefaultValue: defaultValue, Targets: targets,
                    DisableViewPicker: disableViewPicker, DisableQuickFind: disableQuickFind, DisableMru: disableMru,
                    AutoResolve: autoResolve, UseMainFormDialogForCreate: useMainFormDialogForCreate,
                    UseMainFormDialogForEdit: useMainFormDialogForEdit,
                    Pcf: pcf, View: view, Visualization: visualization, Resource: resource);
            }).ToArray();
        }
        var tabs = form.Elements("tabs").Elements("tab").Select(t => new DialogTab(Text(t, "name"),
            t.Elements("columns").Elements("column").Elements("sections").Elements("section")
                .Select(s => new DialogSection(Text(s, "name"), Controls(s)!, Label(s), (bool?)s.Attribute("showlabel") == true ? true : null)).ToArray(),
            Label(t), Controls(t.Element("tabheader")), Controls(t.Element("tabfooter")))).ToArray();
        var parameters = form.Elements("formparameters").Elements("querystringparameter").Select(p => new DialogParameter(Text(p, "name"), Text(p, "type"))).ToArray();
        return new DialogSpec(1, row.GetAttributeValue<string>("uniquename") ?? "", (int?)form.Descendants("label").FirstOrDefault()?.Attribute("languagecode") ?? 0,
            tabs, row.GetAttributeValue<string>("description"), parameters, Controls(form.Element("header")), Controls(form.Element("footer")), events,
            form.Elements("clientresources").Descendants("internaljscriptfile").Select(n => Lib(Text(n, "src"))).ToArray());
    }
    internal static void Describe(Entity row, JsonObject output, bool includeXml, bool includeSpec, DialogRecords? records = null)
    {
        var xml = row.GetAttributeValue<string>("formxml") ?? "";
        var issues = new JsonArray();
        output["diagnostics"] = issues;
        output["roundTripSafe"] = false;
        if (xml.Length > Limit)
        {
            issues.Add(new JsonObject { ["code"] = "D8_XML_LIMIT", ["path"] = "/" });
            return;
        }
        if (includeXml) output["formXml"] = xml;
        try
        {
            var form = Parse(xml);
            string[] known = ["tabs", "events", "formparameters", "header", "footer", "clientresources", "controlDescriptions", "formLibraries", "hiddencontrols"];
            var unsupported = form.Elements().Where(e => !known.Contains(e.Name.ToString())).Take(100).Select(e => "/form/" + e.Name).ToArray();
            output["unsupportedPaths"] = JsonSerializer.SerializeToNode(unsupported);
            if (unsupported.Length > 0 || form.Element("tabs") == null) issues.Add(new JsonObject { ["code"] = "D8_UNSUPPORTED", ["path"] = "/form" });
            var diagnostics = DialogSchema.Validate(form).Concat(DialogSchema.Semantics(form)).Take(100).ToList();
            if (diagnostics.Count == 0)
            {
                try
                {
                    var projected = JsonSerializer.SerializeToNode(Project(row, form), DialogCompiler.Json)!.AsObject();
                    var model = DialogCompiler.Parse(projected);
                    var built = records != null ? DialogCompiler.ResolveAndBuild(model, records) : DialogCompiler.Build(model);
                    if (DialogCompiler.FindFirstDiff(form, built) is not { } diff)
                    {
                        output["roundTripSafe"] = true;
                        if (includeSpec) output["spec"] = projected;
                    }
                    else diagnostics.Add(new("D8_UNSUPPORTED", diff.Path, diff.Message));
                }
                catch (DialogException e) { diagnostics.Add(e.Issue); }
                catch (Exception e) when (e is OverflowException or FormatException) { diagnostics.Add(new("D8_VALUE", "/form", "Unsupported attribute value.")); }
            }
            if (diagnostics.Count > 0)
            {
                output["diagnostics"] = JsonSerializer.SerializeToNode(diagnostics, DialogCompiler.Output);
                output["unsupportedPaths"] = JsonSerializer.SerializeToNode(diagnostics.Select(d => d.Path).Distinct());
            }
            if (includeSpec) output["preview"] = new JsonObject { ["tabs"] = form.Descendants("tab").Count(), ["controls"] = form.Descendants("control").Count(), ["events"] = form.Descendants("event").Count() };
        }
        catch (XmlException)
        {
            issues.Add(new JsonObject { ["code"] = "D8_INVALID_XML", ["path"] = "/" });
        }
    }
}
