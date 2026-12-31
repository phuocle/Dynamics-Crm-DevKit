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

    internal static bool TryParseBinaryDefault(string? text, out bool value)
    {
        if (string.IsNullOrWhiteSpace(text)) { value = false; return false; }
        var trimmed = text.Trim();
        if (trimmed == "0") { value = false; return true; }
        if (trimmed == "1") { value = true; return true; }
        return bool.TryParse(trimmed, out value);
    }

    private static DialogSource ResolveOptionSetSource(DialogRecords? records, string optName, string kind)
    {
        if (records == null) return new DialogSource("global", Name: optName);
        try
        {
            var meta = records.Metadata<Microsoft.Xrm.Sdk.Messages.RetrieveOptionSetResponse>(
                new Microsoft.Xrm.Sdk.Messages.RetrieveOptionSetRequest { Name = optName }).OptionSetMetadata;
            if (meta?.Name == optName && meta.IsGlobal == true)
                return new DialogSource("global", Name: optName);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { }

        bool binary = kind is "checkbox" or "boolean_select";
        for (int idx = optName.IndexOf('_'); idx > 0 && idx < optName.Length - 1; idx = optName.IndexOf('_', idx + 1))
        {
            var entity = optName[..idx];
            var column = optName[(idx + 1)..];
            try
            {
                var attr = records.Metadata<Microsoft.Xrm.Sdk.Messages.RetrieveAttributeResponse>(
                    new Microsoft.Xrm.Sdk.Messages.RetrieveAttributeRequest { EntityLogicalName = entity, LogicalName = column }).AttributeMetadata;
                if (attr == null || attr.LogicalName != column) continue;
                var typeMatch = binary
                    ? attr is Microsoft.Xrm.Sdk.Metadata.BooleanAttributeMetadata
                    : kind == "multi_choice"
                        ? attr is Microsoft.Xrm.Sdk.Metadata.MultiSelectPicklistAttributeMetadata
                        : attr is Microsoft.Xrm.Sdk.Metadata.PicklistAttributeMetadata;
                if (!typeMatch) continue;
                var optMeta = attr is Microsoft.Xrm.Sdk.Metadata.BooleanAttributeMetadata bit
                    ? (Microsoft.Xrm.Sdk.Metadata.OptionSetMetadataBase?)bit.OptionSet
                    : (attr as Microsoft.Xrm.Sdk.Metadata.EnumAttributeMetadata)?.OptionSet;
                if (optMeta?.IsGlobal == false && string.Equals(optMeta.Name, optName, StringComparison.OrdinalIgnoreCase))
                    return new DialogSource("local", Entity: entity, Column: column);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { }
        }

        return new DialogSource("global", Name: optName);
    }

    private static string? ResolveViewEntity(DialogRecords? records, string viewIdText)
    {
        if (records == null || !Guid.TryParse(viewIdText, out var viewId) || viewId == Guid.Empty) return null;
        try
        {
            var q = new QueryExpression("savedquery") { ColumnSet = new("returnedtypecode"), TopCount = 2 };
            q.Criteria.AddCondition("savedqueryid", ConditionOperator.Equal, viewId);
            var rows = records.Read(q);
            return !rows.MoreRecords && rows.Entities.Count == 1
                ? rows.Entities[0].GetAttributeValue<string>("returnedtypecode")
                : null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; }
    }

    internal static DialogSpec Project(Entity row, XElement form, DialogRecords? records = null)
    {
        string Text(XElement n, string key) => (string?)n.Attribute(key) ?? "";
        string Label(XElement n) => (string?)n.Element("labels")?.Element("label")?.Attribute("description") ?? "";
        string Lib(string value) => value.StartsWith("$webresource:", StringComparison.Ordinal) ? value[13..] : value;
        var tabElements = form.Elements("tabs").Elements("tab").ToList();
        var tabNames = new HashSet<string>(tabElements.Select(t => Text(t, "name")), StringComparer.Ordinal);
        DialogEvent ProjectHandler(XElement e, XElement h, bool isInternal)
        {
            var eventName = Text(e, "name");
            var rawParams = Text(h, "parameters");
            string[]? args = null;
            string? eventParameters = null;
            if (eventName == "onclick" && tabElements.Count > 1 &&
                rawParams is { Length: > 2 } && rawParams.StartsWith("'") && rawParams.EndsWith("'") &&
                tabNames.Contains(rawParams[1..^1]))
            {
                args = [rawParams[1..^1]];
            }
            else if (!string.IsNullOrEmpty(rawParams))
            {
                eventParameters = rawParams;
            }
            var passCtx = (bool?)h.Attribute("passExecutionContext") == false ? false : (bool?)null;
            return new DialogEvent(eventName, Lib(Text(h, "libraryName")), Text(h, "functionName"),
                (string?)e.Attribute("attribute"), args, passCtx, eventParameters, isInternal ? true : null);
        }
        var events = form.Elements("events").Elements("event").SelectMany(e =>
            e.Elements("Handlers").Elements("Handler").Select(h => ProjectHandler(e, h, false))
                .Concat(e.Elements("InternalHandlers").Elements("Handler").Select(h => ProjectHandler(e, h, true)))).ToArray();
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
                            var isStatic = string.Equals((string?)pe.Attribute("static"), "true", StringComparison.OrdinalIgnoreCase);
                            var propType = (string?)pe.Attribute("type");
                            if (pcfName == "MscrmControls.RichTextEditor.RichTextEditorControl" &&
                                pe.Name.LocalName == "configUrl" && isStatic)
                            {
                                var val = pe.Value;
                                configResource = val.StartsWith("/WebResources/", StringComparison.OrdinalIgnoreCase) ? val["/WebResources/".Length..] : val;
                            }
                            else
                            {
                                bindings.Add(new DialogBinding(pe.Name.LocalName, pe.Value, isStatic, string.IsNullOrWhiteSpace(propType) ? null : propType));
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
                            if (TryParseBinaryDefault(defaultText, out var bVal))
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
                        source = ResolveOptionSetSource(records, optName, kind);
                        if (binary && TryParseBinaryDefault(defaultText, out var bVal))
                            defaultValue = JsonSerializer.SerializeToElement(bVal);
                        else if (!binary && int.TryParse(defaultText, out var iVal))
                            defaultValue = JsonSerializer.SerializeToElement(iVal);
                    }
                }

                DialogTarget[]? targets = null;
                bool? disableViewPicker = null, disableQuickFind = null, disableMru = null, autoResolve = null,
                    useMainFormDialogForCreate = null, useMainFormDialogForEdit = null;
                if (kind is "lookup" or "regarding" && p != null)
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
                        if (rawTargets.Length == 1)
                        {
                            if (availableIds.Length > 1 ||
                                (availableIds.Length == 1 && !string.Equals(availableIds[0], rawTargets[0].DefaultView, StringComparison.OrdinalIgnoreCase)))
                            {
                                rawTargets[0] = rawTargets[0] with { AvailableViews = availableIds };
                            }
                        }
                        else if (availableIds.Length > 0)
                        {
                            var perTarget = rawTargets.Select(_ => new List<string>()).ToArray();
                            var defaultIndexByView = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                            var indexByEntity = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                            for (int i = 0; i < rawTargets.Length; i++)
                            {
                                defaultIndexByView.TryAdd(rawTargets[i].DefaultView, i);
                                indexByEntity.TryAdd(rawTargets[i].Entity, i);
                            }
                            foreach (var vid in availableIds)
                            {
                                if (defaultIndexByView.TryGetValue(vid, out var idx))
                                {
                                    perTarget[idx].Add(vid);
                                }
                                else if (ResolveViewEntity(records, vid) is { } ownerEntity &&
                                         indexByEntity.TryGetValue(ownerEntity, out var ownerIdx))
                                {
                                    perTarget[ownerIdx].Add(vid);
                                }
                                else
                                {
                                    perTarget[0].Add(vid);
                                }
                            }
                            for (int i = 0; i < rawTargets.Length; i++)
                            {
                                var list = perTarget[i];
                                if (list.Count > 1 ||
                                    (list.Count == 1 && !string.Equals(list[0], rawTargets[i].DefaultView, StringComparison.OrdinalIgnoreCase)))
                                {
                                    rawTargets[i] = rawTargets[i] with { AvailableViews = list.ToArray() };
                                }
                            }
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
                int? recordsPerPage = null;
                bool? enableQuickFind = null, enableViewPicker = null, enableJumpBar = null, enableChartPicker = null;
                string? relationshipName = null, autoExpand = null;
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
                    if (kind == "grid")
                    {
                        recordsPerPage = (int?)p.Element("RecordsPerPage");
                        enableQuickFind = (bool?)p.Element("EnableQuickFind");
                        enableViewPicker = (bool?)p.Element("EnableViewPicker");
                        enableJumpBar = (bool?)p.Element("EnableJumpBar");
                        enableChartPicker = (bool?)p.Element("EnableChartPicker");
                        relationshipName = (string?)p.Element("RelationshipName") is { Length: > 0 } rel ? rel : null;
                        autoExpand = (string?)p.Element("AutoExpand") is { Length: > 0 } ae && ae != "Fixed" ? ae : null;
                    }
                }

                string? resource = null;
                bool? passParameters = null, security = null, border = null;
                string? scrolling = null;
                if (kind == "iframe" && p != null)
                {
                    if (p.Element("Url")?.Value is { Length: > 0 } iframeUrl)
                    {
                        resource = iframeUrl.StartsWith("/WebResources/", StringComparison.OrdinalIgnoreCase)
                            ? iframeUrl["/WebResources/".Length..]
                            : iframeUrl;
                    }
                    passParameters = (bool?)p.Element("PassParameters") == true ? true : null;
                    security = (bool?)p.Element("Security") == false ? false : null;
                    border = (bool?)p.Element("Border");
                    scrolling = (string?)p.Element("Scrolling") is { Length: > 0 } scr ? scr : null;
                }

                return new DialogControl(kind, Text(c, "id"), Label(cell), (bool?)cell.Attribute("visible"),
                    (bool?)c.Attribute("disabled"), (bool?)c.Attribute("isrequired"), (bool?)p?.Element("IsTitle"),
                    (int?)p?.Element("MaxLength"), (decimal?)p?.Element("MinValue"), (decimal?)p?.Element("MaxValue"), rows,
                    (int?)p?.Element("Precision"), kind is "datetime" or "placeholder" ? (string?)p?.Element("Format") : null,
                    Source: source, DefaultValue: defaultValue, Targets: targets,
                    DisableViewPicker: disableViewPicker, DisableQuickFind: disableQuickFind, DisableMru: disableMru,
                    AutoResolve: autoResolve, UseMainFormDialogForCreate: useMainFormDialogForCreate,
                    UseMainFormDialogForEdit: useMainFormDialogForEdit,
                    Pcf: pcf, View: view, Visualization: visualization, Resource: resource,
                    RecordsPerPage: recordsPerPage, EnableQuickFind: enableQuickFind, EnableViewPicker: enableViewPicker,
                    EnableJumpBar: enableJumpBar, EnableChartPicker: enableChartPicker, RelationshipName: relationshipName,
                    AutoExpand: autoExpand, PassParameters: passParameters, Security: security, Border: border, Scrolling: scrolling);
            }).ToArray();
        }
        var tabs = tabElements.Select((t, tabIdx) =>
        {
            var cols = t.Elements("columns").Elements("column").ToList();
            var isDefaultSingleCol = cols.Count == 1 && ((string?)cols[0].Attribute("width") ?? "100%") == "100%";
            var multiSectionCol = !isDefaultSingleCol && cols.Any(col => col.Elements("sections").Elements("section").Count() > 1);
            var projectedSections = new List<DialogSection>();
            for (int colIdx = 0; colIdx < cols.Count; colIdx++)
            {
                var colWidth = (string?)cols[colIdx].Attribute("width");
                foreach (var s in cols[colIdx].Elements("sections").Elements("section"))
                {
                    var pos = (string?)s.Attribute("celllabelposition");
                    var align = (string?)s.Attribute("celllabelalignment");
                    var lw = (int?)s.Attribute("labelwidth");
                    var secVis = (bool?)s.Attribute("visible");
                    projectedSections.Add(new DialogSection(
                        Text(s, "name"),
                        Controls(s)!,
                        Label(s),
                        (bool?)s.Attribute("showlabel") == true ? true : null,
                        Width: isDefaultSingleCol ? null : colWidth,
                        Column: multiSectionCol ? colIdx : null,
                        CellLabelPosition: pos is { Length: > 0 } && !string.Equals(pos, "Top", StringComparison.OrdinalIgnoreCase) ? pos : null,
                        CellLabelAlignment: align is { Length: > 0 } && !string.Equals(align, "Left", StringComparison.OrdinalIgnoreCase) ? align : null,
                        LabelWidth: lw is { } w && w != 115 ? w : null,
                        Visible: secVis == false ? false : null));
                }
            }
            var tabVis = (bool?)t.Attribute("visible");
            return new DialogTab(Text(t, "name"), projectedSections.ToArray(), Label(t),
                Controls(t.Element("tabheader")), Controls(t.Element("tabfooter")),
                Visible: tabVis is { } tv && tv != (tabIdx == 0) ? tv : null);
        }).ToArray();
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
                    var projected = JsonSerializer.SerializeToNode(Project(row, form, records), DialogCompiler.Json)!.AsObject();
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
