#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Dashboard
{
    internal static class DashboardXmlBuilder
    {
        private const string SubgridClassId = "{E7A81278-8635-4d9e-8D4D-59480B391C5B}";
        private const string WebResourceClassId = "{9FDF5F91-88B1-47f4-AD53-C11EFC01A01D}";
        private const string IframeClassId = "{FD2A7985-3187-444e-908D-6624B21F69C0}";

        internal static string Build(string layout, JsonElement? tilesElement, string kind = "standard", string? filterByColumn = null, string? timeframe = null)
        {
            var normalizedLayout = string.IsNullOrWhiteSpace(layout) ? "2_column_regular" : layout.Trim().ToLowerInvariant();
            var (sectionColumns, colSpans) = normalizedLayout switch
            {
                "2_column_regular" => ("11", new[] { 1, 1 }),
                "3_column_regular" => ("111", new[] { 1, 1, 1 }),
                "3_column_overview" => ("111", new[] { 1, 1, 1 }),
                "4_column_overview" => ("1111", new[] { 1, 1, 1, 1 }),
                "focal_left" => ("111", new[] { 2, 1 }),
                _ => throw new InvalidOperationException(
                    $"Invalid dashboard layout '{layout}'. Valid: 2_column_regular, 3_column_regular, 3_column_overview, 4_column_overview, focal_left.")
            };

            var colCount = colSpans.Length;
            var colBuckets = new List<(XElement Cell, int RowSpan)>[colCount];
            for (var i = 0; i < colCount; i++)
                colBuckets[i] = [];

            if (tilesElement is { ValueKind: JsonValueKind.Array } tiles)
            {
                var idx = 0;
                foreach (var tile in tiles.EnumerateArray())
                {
                    if (tile.ValueKind != JsonValueKind.Object)
                        throw new InvalidOperationException("Each entry in payload.tiles must be a JSON object.");

                    int col;
                    if (tile.TryGetProperty("column", out var colProp) && colProp.ValueKind != JsonValueKind.Null)
                    {
                        if (colProp.ValueKind != JsonValueKind.Number || !colProp.TryGetInt32(out var c))
                            throw new InvalidOperationException(
                                $"Tile #{idx + 1} has invalid 'column' value. 'column' must be a 1-based integer between 1 and {colCount}.");
                        if (c < 1 || c > colCount)
                            throw new InvalidOperationException(
                                $"Tile #{idx + 1} has out-of-range 'column' value {c} for layout '{normalizedLayout}'. 'column' is 1-based and must be between 1 and {colCount}.");
                        col = c - 1;
                    }
                    else
                    {
                        col = idx % colCount;
                    }

                    colBuckets[col].Add(BuildTileCell(tile, idx, colSpans[col]));
                    idx++;
                }
            }

            var rowsEl = new XElement("rows");
            var maxBands = colBuckets.Max(b => b.Count);
            for (var band = 0; band < maxBands; band++)
            {
                var bandRowSpan = 1;
                for (var c = 0; c < colCount; c++)
                {
                    if (band < colBuckets[c].Count && colBuckets[c][band].RowSpan > bandRowSpan)
                        bandRowSpan = colBuckets[c][band].RowSpan;
                }

                var rowEl = new XElement("row");
                for (var c = 0; c < colCount; c++)
                {
                    if (band < colBuckets[c].Count)
                    {
                        rowEl.Add(colBuckets[c][band].Cell);
                    }
                    else
                    {
                        rowEl.Add(new XElement("cell",
                            new XAttribute("id", Guid.NewGuid().ToString("B")),
                            new XAttribute("showlabel", "false"),
                            new XAttribute("rowspan", bandRowSpan.ToString()),
                            new XAttribute("colspan", colSpans[c].ToString()),
                            new XAttribute("auto", "false"),
                            new XElement("labels",
                                new XElement("label",
                                    new XAttribute("description", ""),
                                    new XAttribute("languagecode", "1033")))));
                    }
                }
                rowsEl.Add(rowEl);

                for (var spacer = 1; spacer < bandRowSpan; spacer++)
                    rowsEl.Add(new XElement("row"));
            }

            var columnsEl = new XElement("columns",
                new XElement("column",
                    new XAttribute("width", "100%"),
                    new XElement("sections",
                        new XElement("section",
                            new XAttribute("name", "sec_dashboard"),
                            new XAttribute("id", Guid.NewGuid().ToString("B")),
                            new XAttribute("showlabel", "false"),
                            new XAttribute("showbar", "false"),
                            new XAttribute("columns", sectionColumns),
                            new XElement("labels",
                                new XElement("label",
                                    new XAttribute("description", "Dashboard"),
                                    new XAttribute("languagecode", "1033"))),
                            rowsEl))));

            var formEl = new XElement("form",
                new XElement("tabs",
                    new XElement("tab",
                        new XAttribute("name", "tab_dashboard"),
                        new XAttribute("id", Guid.NewGuid().ToString("B")),
                        new XAttribute("showlabel", "false"),
                        new XAttribute("expanded", "true"),
                        new XElement("labels",
                            new XElement("label",
                                new XAttribute("description", "Dashboard"),
                                new XAttribute("languagecode", "1033"))),
                        columnsEl)));

            if (kind is "interactive_multi" or "interactive_single")
            {
                var displayCond = new XElement("DisplayConditions",
                    new XAttribute("FallbackForm", "true"),
                    new XElement("Everyone"));
                formEl.Add(displayCond);
                if (!string.IsNullOrWhiteSpace(filterByColumn))
                    formEl.SetAttributeValue("filterbycolumn", filterByColumn.Trim());
                if (!string.IsNullOrWhiteSpace(timeframe))
                    formEl.SetAttributeValue("timeframe", timeframe.Trim());
            }

            return new XDocument(formEl).ToString(SaveOptions.DisableFormatting);
        }

        private static (XElement Cell, int RowSpan) BuildTileCell(JsonElement tile, int index, int colSpan)
        {
            var kind = GetString(tile, "kind")?.ToLowerInvariant()
                ?? throw new InvalidOperationException($"Tile #{index + 1} requires 'kind' ('chart', 'view', 'webresource', or 'iframe').");
            var label = GetString(tile, "label") ?? $"Tile {index + 1}";
            var rowspan = tile.TryGetProperty("rowspan", out var rs) && rs.ValueKind == JsonValueKind.Number && rs.TryGetInt32(out var r) && r > 0 ? r : 12;
            var controlId = GetString(tile, "control_id") ?? $"tile_{kind}_{index + 1}";

            XElement controlEl = kind switch
            {
                "chart" => BuildChartControl(tile, controlId, index),
                "view" => BuildViewControl(tile, controlId, index),
                "webresource" => BuildWebResourceControl(tile, controlId, index),
                "iframe" => BuildIframeControl(tile, controlId, index),
                _ => throw new InvalidOperationException($"Tile #{index + 1} has invalid kind '{kind}'. Valid: chart, view, webresource, iframe.")
            };

            var cellEl = new XElement("cell",
                new XAttribute("id", Guid.NewGuid().ToString("B")),
                new XAttribute("showlabel", "true"),
                new XAttribute("rowspan", rowspan.ToString()),
                new XAttribute("colspan", colSpan.ToString()),
                new XAttribute("auto", "false"),
                new XElement("labels",
                    new XElement("label",
                        new XAttribute("description", label),
                        new XAttribute("languagecode", "1033"))),
                controlEl);
            return (cellEl, rowspan);
        }

        private static XElement BuildChartControl(JsonElement tile, string controlId, int index)
        {
            var entity = GetString(tile, "entity") ?? throw new InvalidOperationException($"Chart tile #{index + 1} requires 'entity'.");
            var viewId = NormalizeGuid(GetString(tile, "view_id") ?? throw new InvalidOperationException($"Chart tile #{index + 1} requires 'view_id'."), "view_id");
            var chartId = NormalizeGuid(GetString(tile, "chart_id") ?? GetString(tile, "visualization_id")
                ?? throw new InvalidOperationException($"Chart tile #{index + 1} requires 'chart_id'."), "chart_id");
            var viewPicker = GetBool(tile, "enable_view_picker", false);
            var chartPicker = GetBool(tile, "enable_chart_picker", true);

            return new XElement("control",
                new XAttribute("id", controlId),
                new XAttribute("classid", SubgridClassId),
                new XAttribute("indicationOfSubgrid", "true"),
                new XElement("parameters",
                    new XElement("TargetEntityType", entity),
                    new XElement("ViewId", viewId),
                    new XElement("ViewIds", viewId),
                    new XElement("VisualizationId", chartId),
                    new XElement("ChartGridMode", "Chart"),
                    new XElement("EnableViewPicker", viewPicker ? "true" : "false"),
                    new XElement("EnableChartPicker", chartPicker ? "true" : "false"),
                    new XElement("AutoExpand", "Fixed")));
        }

        private static XElement BuildViewControl(JsonElement tile, string controlId, int index)
        {
            var entity = GetString(tile, "entity") ?? throw new InvalidOperationException($"View tile #{index + 1} requires 'entity'.");
            var viewId = NormalizeGuid(GetString(tile, "view_id") ?? throw new InvalidOperationException($"View tile #{index + 1} requires 'view_id'."), "view_id");
            var rowsPerPage = tile.TryGetProperty("rows_per_page", out var rp) && rp.ValueKind == JsonValueKind.Number && rp.TryGetInt32(out var n) && n > 0 ? n : 10;
            var viewPicker = GetBool(tile, "enable_view_picker", true);
            var chartPicker = GetBool(tile, "enable_chart_picker", false);
            var quickFind = GetBool(tile, "enable_quick_find", true);

            return new XElement("control",
                new XAttribute("id", controlId),
                new XAttribute("classid", SubgridClassId),
                new XAttribute("indicationOfSubgrid", "true"),
                new XElement("parameters",
                    new XElement("TargetEntityType", entity),
                    new XElement("ViewId", viewId),
                    new XElement("ViewIds", viewId),
                    new XElement("ChartGridMode", "Grid"),
                    new XElement("EnableViewPicker", viewPicker ? "true" : "false"),
                    new XElement("EnableChartPicker", chartPicker ? "true" : "false"),
                    new XElement("EnableQuickFind", quickFind ? "true" : "false"),
                    new XElement("RecordsPerPage", rowsPerPage.ToString()),
                    new XElement("AutoExpand", "Fixed")));
        }

        private static XElement BuildWebResourceControl(JsonElement tile, string controlId, int index)
        {
            var webResource = GetString(tile, "webresource") ?? throw new InvalidOperationException($"WebResource tile #{index + 1} requires 'webresource'.");
            var passParams = GetBool(tile, "pass_parameters", false);
            var border = GetBool(tile, "border", false);
            var id = controlId.StartsWith("WebResource_", StringComparison.OrdinalIgnoreCase) ? controlId : $"WebResource_{controlId}";

            return new XElement("control",
                new XAttribute("id", id),
                new XAttribute("classid", WebResourceClassId),
                new XElement("parameters",
                    new XElement("Url", webResource),
                    new XElement("PassParameters", passParams ? "true" : "false"),
                    new XElement("Security", "false"),
                    new XElement("Scrolling", "auto"),
                    new XElement("Border", border ? "true" : "false")));
        }

        private static XElement BuildIframeControl(JsonElement tile, string controlId, int index)
        {
            var url = GetString(tile, "url") ?? throw new InvalidOperationException($"IFRAME tile #{index + 1} requires 'url'.");
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"IFRAME tile #{index + 1} url must start with http:// or https://.");
            var security = GetBool(tile, "security", true);
            var border = GetBool(tile, "border", true);
            var scrolling = GetString(tile, "scrolling") ?? "auto";
            var id = controlId.StartsWith("IFRAME_", StringComparison.OrdinalIgnoreCase) ? controlId : $"IFRAME_{controlId}";

            return new XElement("control",
                new XAttribute("id", id),
                new XAttribute("classid", IframeClassId),
                new XElement("parameters",
                    new XElement("Url", url),
                    new XElement("PassParameters", "false"),
                    new XElement("Security", security ? "true" : "false"),
                    new XElement("Scrolling", scrolling),
                    new XElement("Border", border ? "true" : "false")));
        }

        private static string? GetString(JsonElement el, string name) =>
            el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString())
                ? p.GetString()!.Trim()
                : null;

        private static bool GetBool(JsonElement el, string name, bool defaultValue) =>
            el.TryGetProperty(name, out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? p.GetBoolean()
                : defaultValue;

        private static string NormalizeGuid(string raw, string paramName)
        {
            if (!Guid.TryParse(raw.Trim('{', '}'), out var g) || g == Guid.Empty)
                throw new InvalidOperationException($"'{paramName}' value '{raw}' is not a valid GUID.");
            return g.ToString("B").ToUpperInvariant();
        }
    }
}
