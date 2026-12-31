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
        private const string StreamControlClassId = "{EE9078C8-6946-4E2C-B8F8-35E65F4BE6A8}";
        private const string WebResourceClassId = "{9FDF5F91-88B1-47f4-AD53-C11EFC01A01D}";
        private const string IframeClassId = "{FD2A7985-3187-444e-908D-6624B21F69C0}";

        internal static string Build(string layout, JsonElement? tilesElement, string kind = "standard", string? filterByColumn = null, string? timeframe = null, string? primaryEntityLogicalName = null)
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
            var totalColSpan = colSpans.Sum();
            var isInteractive = kind is "interactive_multi" or "interactive_single";

            if (isInteractive)
            {
                var isSingleStream = kind == "interactive_single";
                var visualFilterColSpans = isSingleStream ? new[] { 1, 1, 1, 1 } : colSpans;
                var visualFilterColCount = visualFilterColSpans.Length;
                var visualFilterSectionColumns = isSingleStream ? "1111" : sectionColumns;
                var visualFilterBuckets = CreateBuckets(visualFilterColCount);
                var singleChartTiles = new List<(JsonElement Tile, int Index)>();
                var streamViewTiles = new List<(string Entity, string ViewId)>();
                var counterTiles = new List<(string Entity, string ViewId)>();
                var otherBuckets = CreateBuckets(visualFilterColCount);
                var visualFilterIdx = 0;
                var otherIdx = 0;
                string? firstTileEntity = null;
                string? firstChartViewId = null;
                string? firstAnyViewId = null;

                if (tilesElement is { ValueKind: JsonValueKind.Array } tiles)
                {
                    var idx = 0;
                    foreach (var tile in tiles.EnumerateArray())
                    {
                        if (tile.ValueKind != JsonValueKind.Object)
                            throw new InvalidOperationException("Each entry in payload.tiles must be a JSON object.");

                        var tileKind = GetString(tile, "kind")?.ToLowerInvariant()
                            ?? throw new InvalidOperationException($"Tile #{idx + 1} requires 'kind' ('chart', 'view', 'tile', 'webresource', or 'iframe').");

                        var tileEntity = GetString(tile, "entity")?.ToLowerInvariant();
                        if (firstTileEntity == null && !string.IsNullOrWhiteSpace(tileEntity))
                            firstTileEntity = tileEntity;

                        if (tileKind == "chart")
                        {
                            var col = ResolveColumnIndex(tile, idx, visualFilterIdx++, visualFilterColCount, normalizedLayout);
                            if (isSingleStream)
                                singleChartTiles.Add((tile, idx));
                            else
                                visualFilterBuckets[col].Add(BuildTileCell(tile, idx, visualFilterColSpans[col], isInteractive: true));
                            var viewIdRaw = GetString(tile, "view_id");
                            if (!string.IsNullOrWhiteSpace(viewIdRaw))
                            {
                                var normalizedViewId = NormalizeGuid(viewIdRaw, "view_id");
                                firstChartViewId ??= normalizedViewId;
                                firstAnyViewId ??= normalizedViewId;
                            }
                        }
                        else if (tileKind is "view" or "tile")
                        {
                            var showAsTile = tileKind == "tile" || GetBool(tile, "show_as_tile", false);
                            if (showAsTile && !isSingleStream)
                                throw new InvalidOperationException(
                                    $"Tile #{idx + 1}: counter tiles (kind='tile' or show_as_tile=true) are only supported on kind='interactive_single' dashboards.");

                            var entity = tileEntity ?? throw new InvalidOperationException($"Tile #{idx + 1} requires 'entity'.");
                            var viewId = NormalizeGuid(GetString(tile, "view_id") ?? throw new InvalidOperationException($"Tile #{idx + 1} requires 'view_id'."), "view_id");
                            if (showAsTile)
                            {
                                counterTiles.Add((entity, viewId));
                            }
                            else
                            {
                                // Validate column if provided for consistency with layout presets
                                _ = ResolveColumnIndex(tile, idx, streamViewTiles.Count, isSingleStream ? Math.Max(colCount, 1) : colCount, normalizedLayout);
                                streamViewTiles.Add((entity, viewId));
                            }
                            firstAnyViewId ??= viewId;
                        }
                        else
                        {
                            var col = ResolveColumnIndex(tile, idx, otherIdx++, visualFilterColCount, normalizedLayout);
                            otherBuckets[col].Add(BuildTileCell(tile, idx, visualFilterColSpans[col], isInteractive: true));
                        }
                        idx++;
                    }
                }

                var visualFiltersSection = isSingleStream
                    ? BuildSingleStreamVisualFiltersSection(singleChartTiles)
                    : BuildSection("VisualFilters", "Visual Filters", visualFilterSectionColumns, visualFilterBuckets, visualFilterColSpans);
                XElement interactiveTabsEl;

                if (isSingleStream)
                {
                    var hasCounterTiles = counterTiles.Count > 0;
                    var streamsSection = BuildStreamObjectsSection("Streams", "Streams", "1", 1, "isstreamcell", showAsTiles: false, streamViewTiles);
                    var middleSections = new XElement("sections", visualFiltersSection);
                    if (otherIdx > 0)
                        middleSections.Add(BuildSection("AdditionalTiles", "Additional Tiles", visualFilterSectionColumns, otherBuckets, visualFilterColSpans));

                    var singleColumnsEl = new XElement("columns",
                        new XElement("column",
                            new XAttribute("width", "25%"),
                            new XElement("sections", streamsSection)),
                        new XElement("column",
                            new XAttribute("width", hasCounterTiles ? "50%" : "75%"),
                            middleSections));

                    if (hasCounterTiles)
                    {
                        var tilesSection = BuildCounterTilesSection(counterTiles);
                        singleColumnsEl.Add(new XElement("column",
                            new XAttribute("width", "25%"),
                            new XElement("sections", tilesSection)));
                    }

                    var singleTab = new XElement("tab",
                        new XAttribute("name", "StreamsContainer"),
                        new XAttribute("id", Guid.NewGuid().ToString("B").ToUpperInvariant()),
                        new XAttribute("showlabel", "true"),
                        new XAttribute("verticallayout", "true"),
                        new XAttribute("expanded", "true"),
                        new XElement("labels",
                            new XElement("label",
                                new XAttribute("description", "Streams"),
                                new XAttribute("languagecode", "1033"))),
                        singleColumnsEl);

                    interactiveTabsEl = new XElement("tabs", singleTab);
                }
                else
                {
                    var streamsSectionsEl = new XElement("sections",
                        BuildStreamObjectsSection("Streams", "Streams", sectionColumns, totalColSpan, "isstreamcell", showAsTiles: false, streamViewTiles));
                    if (otherIdx > 0)
                        streamsSectionsEl.Add(BuildSection("AdditionalTiles", "Additional Tiles", sectionColumns, otherBuckets, colSpans));

                    var visualFiltersTab = new XElement("tab",
                        new XAttribute("name", "VisualFiltersContainer"),
                        new XAttribute("id", Guid.NewGuid().ToString("B").ToUpperInvariant()),
                        new XAttribute("showlabel", "true"),
                        new XAttribute("verticallayout", "true"),
                        new XAttribute("collapsible", "true"),
                        new XAttribute("expanded", "true"),
                        new XElement("labels",
                            new XElement("label",
                                new XAttribute("description", "Visual Filters"),
                                new XAttribute("languagecode", "1033"))),
                        new XElement("columns",
                            new XElement("column",
                                new XAttribute("width", "100%"),
                                new XElement("sections", visualFiltersSection))));

                    var streamsTab = new XElement("tab",
                        new XAttribute("name", "StreamsContainer"),
                        new XAttribute("id", Guid.NewGuid().ToString("B").ToUpperInvariant()),
                        new XAttribute("showlabel", "true"),
                        new XAttribute("verticallayout", "true"),
                        new XElement("labels",
                            new XElement("label",
                                new XAttribute("description", "Streams"),
                                new XAttribute("languagecode", "1033"))),
                        new XElement("columns",
                            new XElement("column",
                                new XAttribute("width", "100%"),
                                streamsSectionsEl)));

                    interactiveTabsEl = new XElement("tabs", visualFiltersTab, streamsTab);
                }

                if (!string.IsNullOrWhiteSpace(filterByColumn))
                    interactiveTabsEl.SetAttributeValue("filterby", filterByColumn.Trim());
                if (!string.IsNullOrWhiteSpace(timeframe))
                    interactiveTabsEl.SetAttributeValue("timeframe", MapTimeFrame(timeframe));

                var effectivePrimaryEntity = !string.IsNullOrWhiteSpace(primaryEntityLogicalName) &&
                    !primaryEntityLogicalName.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)
                    ? primaryEntityLogicalName.Trim().ToLowerInvariant()
                    : firstTileEntity;
                if (!string.IsNullOrWhiteSpace(effectivePrimaryEntity))
                    interactiveTabsEl.SetAttributeValue("primaryentitylogicalname", effectivePrimaryEntity);

                var effectiveEntityView = firstChartViewId ?? firstAnyViewId;
                if (!string.IsNullOrWhiteSpace(effectiveEntityView))
                    interactiveTabsEl.SetAttributeValue("entityview", effectiveEntityView);

                interactiveTabsEl.SetAttributeValue("dashboardCategory", isSingleStream ? "2_0" : "1_0");
                interactiveTabsEl.SetAttributeValue("tilespresent", counterTiles.Count > 0 ? "true" : "false");

                var interactiveFormEl = new XElement("form",
                    interactiveTabsEl,
                    new XElement("DisplayConditions",
                        new XAttribute("FallbackForm", "true"),
                        new XElement("Everyone")));

                return new XDocument(interactiveFormEl).ToString(SaveOptions.DisableFormatting);
            }

            var colBuckets = CreateBuckets(colCount);

            if (tilesElement is { ValueKind: JsonValueKind.Array } stdTiles)
            {
                var idx = 0;
                foreach (var tile in stdTiles.EnumerateArray())
                {
                    if (tile.ValueKind != JsonValueKind.Object)
                        throw new InvalidOperationException("Each entry in payload.tiles must be a JSON object.");

                    var col = ResolveColumnIndex(tile, idx, idx, colCount, normalizedLayout);
                    colBuckets[col].Add(BuildTileCell(tile, idx, colSpans[col], isInteractive: false));
                    idx++;
                }
            }

            var sectionsEl = new XElement("sections",
                BuildSection("sec_dashboard", "Dashboard", sectionColumns, colBuckets, colSpans));

            var columnsEl = new XElement("columns",
                new XElement("column",
                    new XAttribute("width", "100%"),
                    sectionsEl));

            var tabsEl = new XElement("tabs",
                new XElement("tab",
                    new XAttribute("name", "tab_dashboard"),
                    new XAttribute("id", Guid.NewGuid().ToString("B")),
                    new XAttribute("showlabel", "false"),
                    new XAttribute("expanded", "true"),
                    new XElement("labels",
                        new XElement("label",
                            new XAttribute("description", "Dashboard"),
                            new XAttribute("languagecode", "1033"))),
                    columnsEl));

            var formEl = new XElement("form", tabsEl);
            return new XDocument(formEl).ToString(SaveOptions.DisableFormatting);
        }

        internal static readonly string[] ValidTimeFrames =
        [
            "Today", "Yesterday", "ThisWeek", "LastWeek", "ThisMonth", "LastMonth", "MonthToDate", "ThisQuarter", "LastQuarter"
        ];

        internal static string MapTimeFrame(string timeframe)
        {
            var trimmed = timeframe.Trim();
            var normalized = trimmed.Replace(" ", "").Replace("_", "").Replace("-", "").ToLowerInvariant();
            return normalized switch
            {
                "today" => "0",
                "yesterday" => "1",
                "thisweek" => "2",
                "lastweek" => "3",
                "thismonth" => "4",
                "lastmonth" => "5",
                "monthtodate" => "6",
                "thisquarter" => "7",
                "lastquarter" => "8",
                _ => throw new InvalidOperationException(
                    $"Invalid dashboard timeframe '{trimmed}'. Accepted values: {string.Join(", ", ValidTimeFrames)}.")
            };
        }

        private static XElement BuildSingleStreamVisualFiltersSection(List<(JsonElement Tile, int Index)> chartTiles)
        {
            var rowsEl = new XElement("rows");
            for (var i = 0; i < chartTiles.Count; i += 2)
            {
                if (i + 1 < chartTiles.Count)
                {
                    var (cell1, rowSpan1) = BuildTileCell(chartTiles[i].Tile, chartTiles[i].Index, colSpan: 2, isInteractive: true);
                    var (cell2, rowSpan2) = BuildTileCell(chartTiles[i + 1].Tile, chartTiles[i + 1].Index, colSpan: 2, isInteractive: true);
                    var bandRowSpan = Math.Max(rowSpan1, rowSpan2);
                    rowsEl.Add(new XElement("row", cell1, cell2));
                    for (var spacer = 1; spacer < bandRowSpan; spacer++)
                        rowsEl.Add(new XElement("row"));
                }
                else
                {
                    var (cell, rowSpan) = BuildTileCell(chartTiles[i].Tile, chartTiles[i].Index, colSpan: 4, isInteractive: true);
                    rowsEl.Add(new XElement("row", cell));
                    for (var spacer = 1; spacer < rowSpan; spacer++)
                        rowsEl.Add(new XElement("row"));
                }
            }

            return new XElement("section",
                new XAttribute("name", "VisualFilters"),
                new XAttribute("id", Guid.NewGuid().ToString("B").ToUpperInvariant()),
                new XAttribute("showlabel", "false"),
                new XAttribute("showbar", "false"),
                new XAttribute("columns", "1111"),
                new XElement("labels",
                    new XElement("label",
                        new XAttribute("description", "Visual Filters"),
                        new XAttribute("languagecode", "1033"))),
                rowsEl);
        }

        private static XElement BuildCounterTilesSection(List<(string Entity, string ViewId)> items)
        {
            const int tileRowSpan = 8;
            var rowsEl = new XElement("rows");
            foreach (var (entity, viewId) in items)
            {
                var streamObjectsEl = new XElement("StreamObjects",
                    new XElement("ShowAsTiles", "true"),
                    new XElement("StreamObject",
                        new XAttribute("type", "1"),
                        new XAttribute("id", Guid.NewGuid().ToString("B").ToUpperInvariant()),
                        new XElement("LogicalEntityName", entity),
                        new XElement("EntityViewId", viewId)));

                rowsEl.Add(new XElement("row",
                    new XElement("cell",
                        new XAttribute("id", Guid.NewGuid().ToString("B").ToUpperInvariant()),
                        new XAttribute("colspan", "1"),
                        new XAttribute("rowspan", tileRowSpan.ToString()),
                        new XAttribute("showlabel", "false"),
                        new XAttribute("istilecell", "true"),
                        new XElement("labels",
                            new XElement("label",
                                new XAttribute("description", "Tiles"),
                                new XAttribute("languagecode", "1033"))),
                        new XElement("control",
                            new XAttribute("id", $"Component{Guid.NewGuid().ToString("B").ToUpperInvariant()}"),
                            new XAttribute("classid", StreamControlClassId),
                            new XElement("parameters", streamObjectsEl))),
                    new XElement("cell",
                        new XAttribute("id", Guid.NewGuid().ToString("B").ToUpperInvariant()),
                        new XAttribute("colspan", "1"),
                        new XAttribute("rowspan", tileRowSpan.ToString()),
                        new XAttribute("showlabel", "false"),
                        new XAttribute("istilecell", "true"),
                        new XAttribute("ispreviewcell", "true"))));
                for (var spacer = 1; spacer < tileRowSpan; spacer++)
                    rowsEl.Add(new XElement("row"));
            }

            return new XElement("section",
                new XAttribute("name", "Tiles"),
                new XAttribute("id", Guid.NewGuid().ToString("B").ToUpperInvariant()),
                new XAttribute("showlabel", "false"),
                new XAttribute("showbar", "false"),
                new XAttribute("columns", "11"),
                new XElement("labels",
                    new XElement("label",
                        new XAttribute("description", "Tiles"),
                        new XAttribute("languagecode", "1033"))),
                rowsEl);
        }

        private static XElement BuildStreamObjectsSection(
            string name, string label, string sectionColumns, int colSpan, string cellFlagAttr, bool showAsTiles, List<(string Entity, string ViewId)> items)
        {
            var rowsEl = new XElement("rows");
            if (items.Count > 0)
            {
                var streamObjectsEl = new XElement("StreamObjects",
                    new XElement("ShowAsTiles", showAsTiles ? "true" : "false"));
                foreach (var (entity, viewId) in items)
                {
                    streamObjectsEl.Add(new XElement("StreamObject",
                        new XAttribute("type", "1"),
                        new XAttribute("id", Guid.NewGuid().ToString("B").ToUpperInvariant()),
                        new XElement("LogicalEntityName", entity),
                        new XElement("EntityViewId", viewId)));
                }

                const int streamRowSpan = 12;
                rowsEl.Add(new XElement("row",
                    new XElement("cell",
                        new XAttribute("id", Guid.NewGuid().ToString("B").ToUpperInvariant()),
                        new XAttribute("colspan", colSpan.ToString()),
                        new XAttribute("rowspan", streamRowSpan.ToString()),
                        new XAttribute("showlabel", "false"),
                        new XAttribute(cellFlagAttr, "true"),
                        new XElement("labels",
                            new XElement("label",
                                new XAttribute("description", label),
                                new XAttribute("languagecode", "1033"))),
                        new XElement("control",
                            new XAttribute("id", $"Component{Guid.NewGuid().ToString("B").ToUpperInvariant()}"),
                            new XAttribute("classid", StreamControlClassId),
                            new XElement("parameters", streamObjectsEl)))));
                for (var spacer = 1; spacer < streamRowSpan; spacer++)
                    rowsEl.Add(new XElement("row"));
            }

            return new XElement("section",
                new XAttribute("name", name),
                new XAttribute("id", Guid.NewGuid().ToString("B").ToUpperInvariant()),
                new XAttribute("showlabel", "false"),
                new XAttribute("showbar", "false"),
                new XAttribute("columns", sectionColumns),
                new XElement("labels",
                    new XElement("label",
                        new XAttribute("description", label),
                        new XAttribute("languagecode", "1033"))),
                rowsEl);
        }

        private static List<(XElement Cell, int RowSpan)>[] CreateBuckets(int colCount)
        {
            var buckets = new List<(XElement Cell, int RowSpan)>[colCount];
            for (var i = 0; i < colCount; i++)
                buckets[i] = [];
            return buckets;
        }

        private static int ResolveColumnIndex(JsonElement tile, int globalIndex, int sectionIndex, int colCount, string normalizedLayout)
        {
            if (tile.TryGetProperty("column", out var colProp) && colProp.ValueKind != JsonValueKind.Null)
            {
                if (colProp.ValueKind != JsonValueKind.Number || !colProp.TryGetInt32(out var c))
                    throw new InvalidOperationException(
                        $"Tile #{globalIndex + 1} has invalid 'column' value. 'column' must be a 1-based integer between 1 and {colCount}.");
                if (c < 1 || c > colCount)
                    throw new InvalidOperationException(
                        $"Tile #{globalIndex + 1} has out-of-range 'column' value {c} for layout '{normalizedLayout}'. 'column' is 1-based and must be between 1 and {colCount}.");
                return c - 1;
            }

            return sectionIndex % colCount;
        }

        private static XElement BuildSection(string name, string label, string sectionColumns, List<(XElement Cell, int RowSpan)>[] colBuckets, int[] colSpans)
        {
            var colCount = colSpans.Length;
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

            return new XElement("section",
                new XAttribute("name", name),
                new XAttribute("id", Guid.NewGuid().ToString("B")),
                new XAttribute("showlabel", "false"),
                new XAttribute("showbar", "false"),
                new XAttribute("columns", sectionColumns),
                new XElement("labels",
                    new XElement("label",
                        new XAttribute("description", label),
                        new XAttribute("languagecode", "1033"))),
                rowsEl);
        }

        private static (XElement Cell, int RowSpan) BuildTileCell(JsonElement tile, int index, int colSpan, bool isInteractive = false)
        {
            var kind = GetString(tile, "kind")?.ToLowerInvariant()
                ?? throw new InvalidOperationException($"Tile #{index + 1} requires 'kind' ('chart', 'view', 'webresource', or 'iframe').");
            var label = GetString(tile, "label") ?? $"Tile {index + 1}";
            var rowspan = tile.TryGetProperty("rowspan", out var rs) && rs.ValueKind == JsonValueKind.Number && rs.TryGetInt32(out var r) && r > 0 ? r : 12;
            var controlId = GetString(tile, "control_id") ?? $"tile_{kind}_{index + 1}";

            XElement controlEl = kind switch
            {
                "chart" => BuildChartControl(tile, controlId, index, isInteractive),
                "view" => BuildViewControl(tile, controlId, index, isInteractive),
                "webresource" => BuildWebResourceControl(tile, controlId, index),
                "iframe" => BuildIframeControl(tile, controlId, index),
                _ => throw new InvalidOperationException($"Tile #{index + 1} has invalid kind '{kind}'. Valid: chart, view, webresource, iframe.")
            };

            var cellEl = new XElement("cell",
                new XAttribute("id", Guid.NewGuid().ToString("B")),
                new XAttribute("showlabel", isInteractive && kind == "chart" ? "false" : "true"),
                new XAttribute("rowspan", rowspan.ToString()),
                new XAttribute("colspan", colSpan.ToString()),
                new XAttribute("auto", "false"),
                new XElement("labels",
                    new XElement("label",
                        new XAttribute("description", label),
                        new XAttribute("languagecode", "1033"))),
                controlEl);
            if (isInteractive && kind == "chart")
                cellEl.SetAttributeValue("ischartcell", "true");
            else if (isInteractive && kind == "view")
                cellEl.SetAttributeValue("isstreamcell", "true");
            return (cellEl, rowspan);
        }

        private static XElement BuildChartControl(JsonElement tile, string controlId, int index, bool isInteractive = false)
        {
            var entity = GetString(tile, "entity") ?? throw new InvalidOperationException($"Chart tile #{index + 1} requires 'entity'.");
            var viewId = NormalizeGuid(GetString(tile, "view_id") ?? throw new InvalidOperationException($"Chart tile #{index + 1} requires 'view_id'."), "view_id");
            var chartId = NormalizeGuid(GetString(tile, "chart_id") ?? GetString(tile, "visualization_id")
                ?? throw new InvalidOperationException($"Chart tile #{index + 1} requires 'chart_id'."), "chart_id");
            var viewPicker = GetBool(tile, "enable_view_picker", false);
            var chartPicker = GetBool(tile, "enable_chart_picker", true);

            var parameters = new XElement("parameters",
                new XElement("TargetEntityType", entity),
                new XElement("ViewId", viewId),
                isInteractive ? new XElement("ViewIds") : new XElement("ViewIds", viewId));
            if (isInteractive)
            {
                parameters.Add(new XElement("IsUserView", "false"));
                parameters.Add(new XElement("IsUserChart", "false"));
            }
            parameters.Add(
                new XElement("VisualizationId", chartId),
                new XElement("ChartGridMode", "Chart"),
                new XElement("EnableViewPicker", viewPicker ? "true" : "false"),
                new XElement("EnableChartPicker", chartPicker ? "true" : "false"),
                new XElement("AutoExpand", "Fixed"));

            return new XElement("control",
                new XAttribute("id", controlId),
                new XAttribute("classid", SubgridClassId),
                new XAttribute("indicationOfSubgrid", "true"),
                parameters);
        }

        private static XElement BuildViewControl(JsonElement tile, string controlId, int index, bool isInteractive = false)
        {
            var entity = GetString(tile, "entity") ?? throw new InvalidOperationException($"View tile #{index + 1} requires 'entity'.");
            var viewId = NormalizeGuid(GetString(tile, "view_id") ?? throw new InvalidOperationException($"View tile #{index + 1} requires 'view_id'."), "view_id");
            var rowsPerPage = tile.TryGetProperty("rows_per_page", out var rp) && rp.ValueKind == JsonValueKind.Number && rp.TryGetInt32(out var n) && n > 0 ? n : 10;
            var viewPicker = GetBool(tile, "enable_view_picker", true);
            var chartPicker = GetBool(tile, "enable_chart_picker", false);
            var quickFind = GetBool(tile, "enable_quick_find", true);

            var parameters = new XElement("parameters",
                new XElement("TargetEntityType", entity),
                new XElement("ViewId", viewId),
                isInteractive ? new XElement("ViewIds") : new XElement("ViewIds", viewId));
            if (isInteractive)
                parameters.Add(new XElement("IsUserView", "false"));
            parameters.Add(
                new XElement("ChartGridMode", "Grid"),
                new XElement("EnableViewPicker", viewPicker ? "true" : "false"),
                new XElement("EnableChartPicker", chartPicker ? "true" : "false"),
                new XElement("EnableQuickFind", quickFind ? "true" : "false"),
                new XElement("RecordsPerPage", rowsPerPage.ToString()),
                new XElement("AutoExpand", "Fixed"));

            return new XElement("control",
                new XAttribute("id", controlId),
                new XAttribute("classid", SubgridClassId),
                new XAttribute("indicationOfSubgrid", "true"),
                parameters);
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
