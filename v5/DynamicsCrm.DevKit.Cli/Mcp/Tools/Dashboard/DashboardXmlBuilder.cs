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
            var colWidths = normalizedLayout switch
            {
                "2_column_regular" => new[] { "50%", "50%" },
                "3_column_regular" => new[] { "33%", "33%", "34%" },
                "3_column_overview" => new[] { "33%", "33%", "34%" },
                "4_column_overview" => new[] { "50%", "50%" },
                "focal_left" => new[] { "67%", "33%" },
                _ => throw new InvalidOperationException(
                    $"Invalid dashboard layout '{layout}'. Valid: 2_column_regular, 3_column_regular, 3_column_overview, 4_column_overview, focal_left.")
            };

            var colBuckets = new List<XElement>[colWidths.Length];
            for (var i = 0; i < colWidths.Length; i++)
                colBuckets[i] = [];

            if (tilesElement is { ValueKind: JsonValueKind.Array } tiles)
            {
                var idx = 0;
                foreach (var tile in tiles.EnumerateArray())
                {
                    if (tile.ValueKind != JsonValueKind.Object)
                        throw new InvalidOperationException("Each entry in payload.tiles must be a JSON object.");

                    var col = tile.TryGetProperty("column", out var colProp) && colProp.ValueKind == JsonValueKind.Number && colProp.TryGetInt32(out var c)
                        ? Math.Clamp(c - 1, 0, colWidths.Length - 1)
                        : idx % colWidths.Length;

                    colBuckets[col].Add(BuildTileRow(tile, idx));
                    idx++;
                }
            }

            var columnsEl = new XElement("columns");
            for (var i = 0; i < colWidths.Length; i++)
            {
                var rowsEl = new XElement("rows");
                foreach (var row in colBuckets[i])
                    rowsEl.Add(row);

                columnsEl.Add(new XElement("column",
                    new XAttribute("width", colWidths[i]),
                    new XElement("sections",
                        new XElement("section",
                            new XAttribute("name", $"sec_col_{i + 1}"),
                            new XAttribute("id", Guid.NewGuid().ToString("B")),
                            new XAttribute("showlabel", "false"),
                            new XAttribute("showbar", "false"),
                            new XAttribute("columns", "1"),
                            new XElement("labels",
                                new XElement("label",
                                    new XAttribute("description", $"Column {i + 1}"),
                                    new XAttribute("languagecode", "1033"))),
                            rowsEl))));
            }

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

        private static XElement BuildTileRow(JsonElement tile, int index)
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

            return new XElement("row",
                new XElement("cell",
                    new XAttribute("id", Guid.NewGuid().ToString("B")),
                    new XAttribute("showlabel", "true"),
                    new XAttribute("rowspan", rowspan.ToString()),
                    new XAttribute("colspan", "1"),
                    new XAttribute("auto", "false"),
                    new XElement("labels",
                        new XElement("label",
                            new XAttribute("description", label),
                            new XAttribute("languagecode", "1033"))),
                    controlEl));
        }

        private static XElement BuildChartControl(JsonElement tile, string controlId, int index)
        {
            var entity = GetString(tile, "entity") ?? throw new InvalidOperationException($"Chart tile #{index + 1} requires 'entity'.");
            var viewId = NormalizeGuid(GetString(tile, "view_id") ?? throw new InvalidOperationException($"Chart tile #{index + 1} requires 'view_id'."), "view_id");
            var chartId = NormalizeGuid(GetString(tile, "chart_id") ?? GetString(tile, "visualization_id")
                ?? throw new InvalidOperationException($"Chart tile #{index + 1} requires 'chart_id'."), "chart_id");

            return new XElement("control",
                new XAttribute("id", controlId),
                new XAttribute("classid", SubgridClassId),
                new XElement("parameters",
                    new XElement("TargetEntityType", entity),
                    new XElement("ViewId", viewId),
                    new XElement("ViewIds", viewId),
                    new XElement("VisualizationId", chartId),
                    new XElement("ChartGridMode", "Chart"),
                    new XElement("EnableViewPicker", "false"),
                    new XElement("EnableChartPicker", "true"),
                    new XElement("AutoExpand", "Fixed")));
        }

        private static XElement BuildViewControl(JsonElement tile, string controlId, int index)
        {
            var entity = GetString(tile, "entity") ?? throw new InvalidOperationException($"View tile #{index + 1} requires 'entity'.");
            var viewId = NormalizeGuid(GetString(tile, "view_id") ?? throw new InvalidOperationException($"View tile #{index + 1} requires 'view_id'."), "view_id");
            var rowsPerPage = tile.TryGetProperty("rows_per_page", out var rp) && rp.ValueKind == JsonValueKind.Number && rp.TryGetInt32(out var n) && n > 0 ? n : 10;
            var viewPicker = GetBool(tile, "enable_view_picker", true);
            var quickFind = GetBool(tile, "enable_quick_find", true);

            return new XElement("control",
                new XAttribute("id", controlId),
                new XAttribute("classid", SubgridClassId),
                new XElement("parameters",
                    new XElement("TargetEntityType", entity),
                    new XElement("ViewId", viewId),
                    new XElement("ViewIds", viewId),
                    new XElement("ChartGridMode", "Grid"),
                    new XElement("EnableViewPicker", viewPicker ? "true" : "false"),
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
