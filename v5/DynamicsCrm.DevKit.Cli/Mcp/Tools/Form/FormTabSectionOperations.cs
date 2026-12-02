using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Form
{
    internal sealed class FormTabSectionOperations
    {
        private readonly IOrganizationService _orgService;
        private readonly FormXmlBuilder _builder;

        public FormTabSectionOperations(IOrganizationService orgService, FormXmlBuilder builder)
        {
            _orgService = orgService;
            _builder = builder;
        }

        internal static void ValidateTabProperties(JsonElement op, string manageAction)
        {
            string[] actionKeys;
            switch (manageAction)
            {
                case "add":
                    actionKeys = ["position", "reference_tab", "sections"];
                    break;
                case "update":
                    actionKeys = ["tab", "new_name"];
                    break;
                case "move":
                    actionKeys = ["tab", "position", "reference_tab"];
                    break;
                case "remove":
                    actionKeys = ["tab"];
                    break;
                default:
                    // Let FormXmlOperationsRunner report the unknown manage_action error.
                    return;
            }
            RejectUnknownTabProperties(op, $"manage_tab {manageAction}", actionKeys);
        }

        public string ExecuteAddTab(XDocument formDoc, JsonElement op,
            Dictionary<string, AttributeMetadata> attrMap, Dictionary<string, string> classIdMap)
        {
            RejectUnknownTabProperties(op, "add_tab", "position", "reference_tab", "sections");
            var label = FormXmlHelpers.GetStringProp(op, "label")
                ?? throw new InvalidOperationException("add_tab requires 'label'.");
            var tabName = FormXmlHelpers.GetStringProp(op, "name") ?? FormXmlHelpers.AutoTabName(label);
            var columnWidths = ReadTabColumnWidths(op);
            var tabColumns = columnWidths.Length;
            var expanded = FormXmlHelpers.GetBoolProp(op, "expanded", true);
            var position = FormXmlHelpers.ResolvePosition(op, "position", "reference_tab");
            var visible = FormXmlHelpers.GetBoolProp(op, "visible", true);
            var showLabel = FormXmlHelpers.GetBoolProp(op, "show_label", true);
            var hideOnPhone = FormXmlHelpers.GetBoolProp(op, "hide_on_phone", false);

            var sections = new List<(string name, string label, int sectionColumns, int tabColumn, bool showLabel, bool visible, bool hideOnPhone, List<JsonElement> fields)>();
            if (op.TryGetProperty("sections", out var secArray) && secArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var sec in secArray.EnumerateArray())
                {
                    var secLabel = FormXmlHelpers.GetStringProp(sec, "label") ?? "Section";
                    var secName = FormXmlHelpers.GetStringProp(sec, "name") ?? FormXmlHelpers.AutoSectionName(tabName, secLabel);
                    var secColumns = FormXmlHelpers.GetIntProp(sec, "section_columns", 1);
                    var secTabColumn = ReadTabColumn(sec, 1, $"Section '{secName}'");
                    var secShowLabel = FormXmlHelpers.GetBoolProp(sec, "show_label", true);
                    var secVisible = FormXmlHelpers.GetBoolProp(sec, "visible", true);
                    var secHideOnPhone = FormXmlHelpers.GetBoolProp(sec, "hide_on_phone", false);
                    var fields = new List<JsonElement>();
                    if (sec.TryGetProperty("fields", out var fieldsArray) && fieldsArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var f in fieldsArray.EnumerateArray())
                            fields.Add(f);
                    }
                    sections.Add((secName, secLabel, secColumns, secTabColumn, secShowLabel, secVisible, secHideOnPhone, fields));
                }
            }

            var tabId = FormXmlHelpers.NewGuid();
            var tabElement = new XElement("tab",
                new XAttribute("name", tabName),
                new XAttribute("id", tabId),
                new XAttribute("showlabel", showLabel ? "true" : "false"),
                new XAttribute("locklevel", "0"),
                new XAttribute("expanded", expanded ? "true" : "false"));

            if (!visible) tabElement.Add(new XAttribute("visible", "false"));
            if (hideOnPhone) tabElement.Add(new XAttribute("availableforphone", "false"));
            ApplyTabContentType(tabElement, op);

            tabElement.Add(new XElement("labels",
                new XElement("label",
                    new XAttribute("description", label),
                    new XAttribute("languagecode", McpHelper.GetBaseLanguageCode(_orgService).ToString()))));

            var columnsElement = new XElement("columns");
            var columnElements = new List<XElement>();
            for (var i = 0; i < tabColumns; i++)
            {
                var col = new XElement("column",
                    new XAttribute("width", columnWidths[i]),
                    new XElement("sections"));
                columnsElement.Add(col);
                columnElements.Add(col);
            }

            var existingControlIds = FormXmlHelpers.CollectExistingControlIds(formDoc);

            foreach (var section in sections)
            {
                var (secName, secLabel, secColumns, tabColumn, secShowLabel, secVisible, secHideOnPhone, fields) = section;
                ValidateTabColumn(tabColumn, tabColumns, $"Section '{secName}'");
                var targetColIdx = tabColumn - 1;
                var targetSections = columnElements[targetColIdx].Element("sections");

                var sectionElement = _builder.BuildSectionElement(secName, secLabel, secColumns, fields, attrMap, classIdMap, secShowLabel, secVisible, secHideOnPhone, existingControlIds);
                targetSections.Add(sectionElement);
            }

            tabElement.Add(columnsElement);

            var tabsElement = formDoc.Root.Element("tabs");
            if (tabsElement == null)
            {
                tabsElement = new XElement("tabs");
                formDoc.Root.Add(tabsElement);
            }

            FormXmlHelpers.InsertElement(tabsElement, tabElement, position, "tab", "name");

            var totalFields = sections.Sum(s => s.fields.Count);
            return $"add_tab: \"{label}\" ({tabColumns} column(s), {sections.Count} section(s), {totalFields} field(s))";
        }

        public string ExecuteUpdateTab(XDocument formDoc, JsonElement op)
        {
            RejectUnknownTabProperties(op, "update_tab", "tab", "new_name", "label", "visible", "show_label", "hide_on_phone", "expanded");
            var tabName = FormXmlHelpers.GetStringProp(op, "tab")
                ?? FormXmlHelpers.GetStringProp(op, "name")
                ?? throw new InvalidOperationException(
                    $"update_tab requires 'tab' or 'name'. {FormXmlHelpers.BuildProvidedKeysHint(op, "tab", "name")}");

            var tabElement = FormXmlHelpers.FindTab(formDoc, tabName);
            if (tabElement == null)
                throw new InvalidOperationException($"Tab '{tabName}' not found.");

            if (op.TryGetProperty("columns", out _) || op.TryGetProperty("tab_columns", out _))
                UpdateTabColumns(tabElement, ReadTabColumnWidths(op), tabName);

            if (op.TryGetProperty("new_name", out var newNameProp) && newNameProp.ValueKind == JsonValueKind.String)
            {
                var newName = newNameProp.GetString();
                if (string.IsNullOrWhiteSpace(newName))
                    throw new InvalidOperationException("update_tab 'new_name' cannot be empty.");

                var existingTab = FormXmlHelpers.FindTab(formDoc, newName);
                if (existingTab != null && existingTab != tabElement)
                    throw new InvalidOperationException($"Tab '{newName}' already exists.");

                tabElement.SetAttributeValue("name", newName);
            }

            if (op.TryGetProperty("label", out var labelProp) && labelProp.ValueKind == JsonValueKind.String)
            {
                var labelDesc = labelProp.GetString();
                var labelEl = tabElement.Element("labels")?.Element("label");
                if (labelEl != null)
                    labelEl.SetAttributeValue("description", labelDesc);
            }

            if (op.TryGetProperty("visible", out var visProp))
            {
                if (visProp.ValueKind == JsonValueKind.True)
                    tabElement.Attribute("visible")?.Remove();
                else if (visProp.ValueKind == JsonValueKind.False)
                    tabElement.SetAttributeValue("visible", "false");
            }

            if (op.TryGetProperty("show_label", out var showLabelProp))
            {
                if (showLabelProp.ValueKind == JsonValueKind.True)
                    tabElement.SetAttributeValue("showlabel", "true");
                else if (showLabelProp.ValueKind == JsonValueKind.False)
                    tabElement.SetAttributeValue("showlabel", "false");
            }

            if (op.TryGetProperty("hide_on_phone", out var hideOnPhoneProp))
            {
                if (hideOnPhoneProp.ValueKind == JsonValueKind.False)
                    tabElement.Attribute("availableforphone")?.Remove();
                else if (hideOnPhoneProp.ValueKind == JsonValueKind.True)
                    tabElement.SetAttributeValue("availableforphone", "false");
            }

            if (op.TryGetProperty("expanded", out var expandedProp))
            {
                if (expandedProp.ValueKind == JsonValueKind.True)
                    tabElement.SetAttributeValue("expanded", "true");
                else if (expandedProp.ValueKind == JsonValueKind.False)
                    tabElement.SetAttributeValue("expanded", "false");
            }

            ApplyTabContentType(tabElement, op);

            var finalName = tabElement.Attribute("name")?.Value ?? tabName;
            return string.Equals(finalName, tabName, StringComparison.OrdinalIgnoreCase)
                ? $"update_tab: \"{tabName}\" updated"
                : $"update_tab: \"{tabName}\" renamed to \"{finalName}\"";
        }

        public static string ExecuteMoveTab(XDocument formDoc, JsonElement op)
        {
            var tabName = FormXmlHelpers.GetStringProp(op, "tab")
                ?? throw new InvalidOperationException("move_tab requires 'tab'.");
            var position = FormXmlHelpers.ResolvePosition(op, "position", "reference_tab");
            if (position == "last" && !op.TryGetProperty("position", out _))
                throw new InvalidOperationException("move_tab requires 'position'. Valid values: 'first', 'last', 'before:<tab_name>', 'after:<tab_name>'.");

            var tabElement = FormXmlHelpers.FindTab(formDoc, tabName);
            if (tabElement == null)
                throw new InvalidOperationException(
                    $"Tab '{tabName}' not found. Available tabs: {string.Join(", ", FormXmlHelpers.GetTabNames(formDoc))}");

            var tabsElement = tabElement.Parent;
            if (tabsElement == null)
                throw new InvalidOperationException("Tab has no parent <tabs> element.");

            tabElement.Remove();
            FormXmlHelpers.InsertElement(tabsElement, tabElement, position, "tab", "name");

            return $"move_tab: \"{tabName}\" moved to position \"{position}\"";
        }

        public static string ExecuteRemoveTab(XDocument formDoc, JsonElement op)
        {
            var tabName = FormXmlHelpers.GetStringProp(op, "tab")
                ?? throw new InvalidOperationException("remove_tab requires 'tab'.");

            var tabElement = FormXmlHelpers.FindTab(formDoc, tabName);
            if (tabElement == null)
                throw new InvalidOperationException(
                    $"Tab '{tabName}' not found. Available tabs: {string.Join(", ", FormXmlHelpers.GetTabNames(formDoc))}");

            tabElement.Remove();
            return $"remove_tab: \"{tabName}\" removed";
        }

        public string ExecuteAddSection(XDocument formDoc, JsonElement op,
            Dictionary<string, AttributeMetadata> attrMap, Dictionary<string, string> classIdMap)
        {
            RejectUnknownSectionProperties(op, "add_section", "section_columns", "tab_column", "fields",
                "position", "reference_section", "reference_tab", "reference", "before_tab", "after_tab",
                "before_section", "after_section");
            var tabName = FormXmlHelpers.GetStringProp(op, "tab")
                ?? throw new InvalidOperationException("add_section requires 'tab'.");
            var label = FormXmlHelpers.GetStringProp(op, "label")
                ?? throw new InvalidOperationException("add_section requires 'label'.");
            var secName = FormXmlHelpers.GetStringProp(op, "name") ?? FormXmlHelpers.AutoSectionName(tabName, label);
            var columnCount = ReadSectionColumns(op);
            var secColumns = columnCount ?? FormXmlHelpers.GetIntProp(op, "section_columns", 1);
            var tabColumn = FormXmlHelpers.GetIntProp(op, "tab_column", 1);
            var visible = FormXmlHelpers.GetBoolProp(op, "visible", true);
            var hideOnPhone = FormXmlHelpers.GetBoolProp(op, "hide_on_phone", false);
            var position = FormXmlHelpers.ResolvePosition(op, "position", "reference_section");

            var fields = new List<JsonElement>();
            if (op.TryGetProperty("fields", out var fieldsArray) && fieldsArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in fieldsArray.EnumerateArray())
                    fields.Add(f);
            }

            var tabElement = FormXmlHelpers.FindTab(formDoc, tabName);
            if (tabElement == null)
                throw new InvalidOperationException(
                    $"Tab '{tabName}' not found. Available tabs: {string.Join(", ", FormXmlHelpers.GetTabNames(formDoc))}");

            var columns = tabElement.Element("columns")?.Elements("column").ToList();
            if (columns == null || columns.Count == 0)
                throw new InvalidOperationException($"Tab '{tabName}' has no columns.");

            var targetColIdx = Math.Min(tabColumn - 1, columns.Count - 1);
            targetColIdx = Math.Max(0, targetColIdx);
            var sectionsElement = columns[targetColIdx].Element("sections");
            if (sectionsElement == null)
            {
                sectionsElement = new XElement("sections");
                columns[targetColIdx].Add(sectionsElement);
            }

            var sectionElement = _builder.BuildSectionElement(secName, label, secColumns, fields, attrMap, classIdMap, true, visible, hideOnPhone, FormXmlHelpers.CollectExistingControlIds(formDoc));
            ApplySectionAttributes(sectionElement, op, columnCount);
            FormXmlHelpers.InsertElement(sectionsElement, sectionElement, position, "section", "name");

            return $"add_section: \"{label}\" in tab \"{tabName}\" ({secColumns} column(s), {fields.Count} field(s))";
        }

        public string ExecuteUpdateSection(XDocument formDoc, JsonElement op)
        {
            RejectUnknownSectionProperties(op, "update_section", "section", "new_name");
            var tabName = FormXmlHelpers.GetStringProp(op, "tab")
                ?? throw new InvalidOperationException("update_section requires 'tab'.");
            var secName = FormXmlHelpers.GetStringProp(op, "section")
                ?? FormXmlHelpers.GetStringProp(op, "name")
                ?? throw new InvalidOperationException("update_section requires 'section' or 'name'.");

            var tabElement = FormXmlHelpers.FindTab(formDoc, tabName);
            if (tabElement == null)
                throw new InvalidOperationException($"Tab '{tabName}' not found.");

            var sectionElement = FormXmlHelpers.FindSection(tabElement, secName);
            if (sectionElement == null)
                throw new InvalidOperationException($"Section '{secName}' not found in tab '{tabName}'.");

            if (op.TryGetProperty("new_name", out var newNameProp) && newNameProp.ValueKind == JsonValueKind.String)
            {
                var newName = newNameProp.GetString();
                if (string.IsNullOrWhiteSpace(newName))
                    throw new InvalidOperationException("update_section 'new_name' cannot be empty.");

                var existingSection = FormXmlHelpers.FindSection(tabElement, newName);
                if (existingSection != null && existingSection != sectionElement)
                    throw new InvalidOperationException($"Section '{newName}' already exists in tab '{tabName}'.");

                sectionElement.SetAttributeValue("name", newName);
            }

            if (op.TryGetProperty("label", out var labelProp) && labelProp.ValueKind == JsonValueKind.String)
            {
                var labelDesc = labelProp.GetString();
                var labelEl = sectionElement.Element("labels")?.Element("label");
                if (labelEl != null)
                    labelEl.SetAttributeValue("description", labelDesc);
            }

            if (op.TryGetProperty("visible", out var visProp))
            {
                if (visProp.ValueKind == JsonValueKind.True)
                    sectionElement.Attribute("visible")?.Remove();
                else if (visProp.ValueKind == JsonValueKind.False)
                    sectionElement.SetAttributeValue("visible", "false");
            }

            ApplySectionAttributes(sectionElement, op, ReadSectionColumns(op));

            if (op.TryGetProperty("hide_on_phone", out var hideOnPhoneProp))
            {
                if (hideOnPhoneProp.ValueKind == JsonValueKind.False)
                    sectionElement.Attribute("availableforphone")?.Remove();
                else if (hideOnPhoneProp.ValueKind == JsonValueKind.True)
                    sectionElement.SetAttributeValue("availableforphone", "false");
            }

            var finalName = sectionElement.Attribute("name")?.Value ?? secName;
            return string.Equals(finalName, secName, StringComparison.OrdinalIgnoreCase)
                ? $"update_section: \"{secName}\" in tab \"{tabName}\" updated"
                : $"update_section: \"{secName}\" in tab \"{tabName}\" renamed to \"{finalName}\"";
        }

        private static void RejectUnknownSectionProperties(JsonElement op, string action, params string[] actionKeys)
        {
            FormXmlHelpers.RejectUnknownProperties(op, action,
                ["action", "manage_action", "tab", "name", "label", "visible", "hide_on_phone",
                    "showlabel", "show_label", "showbar", "show_bar", "columns", "celllabelposition",
                    "cell_label_position", "celllabelalignment", "cell_label_alignment", "is_reference_panel",
                    "labelwidth", "label_width", .. actionKeys]);
        }

        private static void RejectUnknownTabProperties(JsonElement op, string action, params string[] actionKeys)
        {
            FormXmlHelpers.RejectUnknownProperties(op, action,
                ["action", "manage_action", "name", "label", "columns", "tab_columns", "expanded", "visible",
                    "show_label", "hide_on_phone", "content_type", "contenttype", .. actionKeys]);
        }

        private static void ApplyTabContentType(XElement tabElement, JsonElement op)
        {
            if (!op.TryGetProperty("content_type", out var prop) && !op.TryGetProperty("contenttype", out prop))
                return;

            if (prop.ValueKind != JsonValueKind.String)
                throw new InvalidOperationException("Tab 'content_type' must be 'singleComponent' or 'default'.");

            var value = prop.GetString()?.Trim();
            if (string.Equals(value, "singleComponent", StringComparison.OrdinalIgnoreCase))
                tabElement.SetAttributeValue("contenttype", "singleComponent");
            else if (string.Equals(value, "default", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(value))
                tabElement.Attribute("contenttype")?.Remove();
            else
                throw new InvalidOperationException("Tab 'content_type' must be 'singleComponent' or 'default'.");
        }

        private static string[] ReadTabColumnWidths(JsonElement op)
        {
            if (op.TryGetProperty("columns", out var columns))
            {
                if (columns.ValueKind == JsonValueKind.Number && columns.TryGetInt32(out var count) && count is >= 1 and <= 3)
                    return FormXmlHelpers.GetTabColumnWidths(count);

                if (columns.ValueKind == JsonValueKind.Array)
                {
                    var widths = columns.EnumerateArray().ToArray();
                    if (widths.Length is < 1 or > 3 || widths.Any(width => width.ValueKind != JsonValueKind.String ||
                        !System.Text.RegularExpressions.Regex.IsMatch(width.GetString() ?? "", @"^(100|[1-9][0-9]?)%$")))
                        throw new InvalidOperationException("Tab 'columns' must be an integer (1, 2, 3) or an array of 1 to 3 percentage width strings.");
                    return widths.Select(width => width.GetString()).ToArray();
                }

                throw new InvalidOperationException("Tab 'columns' must be an integer (1, 2, 3) or an array of percentage width strings.");
            }

            var legacyCount = FormXmlHelpers.GetIntProp(op, "tab_columns", 1);
            if (legacyCount is < 1 or > 3)
                throw new InvalidOperationException("Tab 'tab_columns' must be an integer (1, 2, 3).");
            return FormXmlHelpers.GetTabColumnWidths(legacyCount);
        }

        private static void UpdateTabColumns(XElement tabElement, string[] widths, string tabName)
        {
            var columnsElement = tabElement.Element("columns");
            if (columnsElement == null)
            {
                columnsElement = new XElement("columns");
                tabElement.Add(columnsElement);
            }

            var existing = columnsElement.Elements("column").ToList();
            if (existing.Count > widths.Length && existing.Skip(widths.Length).Any(column => column.Descendants("section").Any()))
                throw new InvalidOperationException($"Cannot shrink tab '{tabName}' to {widths.Length} column(s) because removed columns still contain sections.");

            while (existing.Count > widths.Length)
            {
                existing[^1].Remove();
                existing.RemoveAt(existing.Count - 1);
            }
            while (existing.Count < widths.Length)
            {
                var column = new XElement("column", new XElement("sections"));
                columnsElement.Add(column);
                existing.Add(column);
            }
            for (var i = 0; i < widths.Length; i++)
                existing[i].SetAttributeValue("width", widths[i]);
        }

        private static void ValidateTabColumn(int tabColumn, int columnCount, string context)
        {
            if (tabColumn < 1 || tabColumn > columnCount)
                throw new InvalidOperationException($"{context} tab_column must be between 1 and {columnCount}; received {tabColumn}.");
        }

        private static int ReadTabColumn(JsonElement element, int defaultValue, string context)
        {
            if (!element.TryGetProperty("tab_column", out var value))
                return defaultValue;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var tabColumn))
                throw new InvalidOperationException($"{context} tab_column must be a 1-based integer.");
            return tabColumn;
        }

        private static int? ReadSectionColumns(JsonElement op)
        {
            if (!op.TryGetProperty("columns", out var columns))
                return null;

            if (columns.ValueKind == JsonValueKind.Number && columns.TryGetInt32(out var count) && count is >= 1 and <= 3)
                return count;

            return (columns.ValueKind == JsonValueKind.String ? columns.GetString() : null) switch
            {
                "1" => 1,
                "11" => 2,
                "111" => 3,
                _ => throw new InvalidOperationException(
                    "Section 'columns' must be an integer (1, 2, 3) or a FormXML string (\"1\", \"11\", \"111\").")
            };
        }

        private static void ApplySectionAttributes(XElement section, JsonElement op, int? columnCount)
        {
            if (FormXmlHelpers.GetBoolProp(op, "show_label", "showlabel") is bool showLabel)
                section.SetAttributeValue("showlabel", showLabel);

            if (FormXmlHelpers.GetBoolProp(op, "showbar", "show_bar") is bool showBar)
                section.SetAttributeValue("showbar", showBar);

            if (columnCount is int count)
                section.SetAttributeValue("columns", new string('1', count));

            if (op.TryGetProperty("celllabelposition", out var position) || op.TryGetProperty("cell_label_position", out position))
            {
                if (position.ValueKind != JsonValueKind.String || position.GetString() is not ("Top" or "Left"))
                    throw new InvalidOperationException("Section 'celllabelposition' or 'cell_label_position' must be 'Top' or 'Left'.");

                section.SetAttributeValue("celllabelposition", position.GetString());
            }

            if (op.TryGetProperty("labelwidth", out var width) || op.TryGetProperty("label_width", out width))
            {
                if (width.ValueKind != JsonValueKind.Number || !width.TryGetInt32(out var labelWidth) || labelWidth < 0)
                    throw new InvalidOperationException("Section 'labelwidth' or 'label_width' must be a non-negative integer.");

                section.SetAttributeValue("labelwidth", labelWidth);
            }

            if (op.TryGetProperty("celllabelalignment", out var alignment) || op.TryGetProperty("cell_label_alignment", out alignment))
            {
                if (alignment.ValueKind != JsonValueKind.String || alignment.GetString() is not ("Left" or "Right" or "Center"))
                    throw new InvalidOperationException("Section 'celllabelalignment' or 'cell_label_alignment' must be 'Left', 'Right', or 'Center'.");

                section.SetAttributeValue("celllabelalignment", alignment.GetString());
            }

            if (op.TryGetProperty("is_reference_panel", out var refPanel))
            {
                if (refPanel.ValueKind == JsonValueKind.True)
                {
                    section.SetAttributeValue("IsReferencePanel", "true");
                    section.SetAttributeValue("layout", "varwidth");
                }
                else if (refPanel.ValueKind == JsonValueKind.False)
                {
                    section.Attribute("IsReferencePanel")?.Remove();
                }
                else
                {
                    throw new InvalidOperationException("Section 'is_reference_panel' must be a boolean.");
                }
            }
        }

        public static string ExecuteMoveSection(XDocument formDoc, JsonElement op)
        {
            var tabName = FormXmlHelpers.GetStringProp(op, "tab")
                ?? throw new InvalidOperationException("move_section requires 'tab'.");
            var sectionName = FormXmlHelpers.GetStringProp(op, "section")
                ?? throw new InvalidOperationException("move_section requires 'section'.");
            var position = FormXmlHelpers.ResolvePosition(op, "position", "reference_section");
            if (position == "last" && !op.TryGetProperty("position", out _))
                throw new InvalidOperationException("move_section requires 'position'. Valid values: 'first', 'last', 'before:<section_name>', 'after:<section_name>'.");
            var targetTabName = FormXmlHelpers.GetStringProp(op, "target_tab");
            var targetTabColumn = ReadTabColumn(op, 0, "move_section");

            var sourceTab = FormXmlHelpers.FindTab(formDoc, tabName);
            if (sourceTab == null)
                throw new InvalidOperationException(
                    $"Tab '{tabName}' not found. Available tabs: {string.Join(", ", FormXmlHelpers.GetTabNames(formDoc))}");

            var sectionElement = FormXmlHelpers.FindSection(sourceTab, sectionName);
            if (sectionElement == null)
                throw new InvalidOperationException(
                    $"Section '{sectionName}' not found in tab '{tabName}'. Available sections: {string.Join(", ", FormXmlHelpers.GetSectionNames(sourceTab))}");

            XElement targetTab;
            if (!string.IsNullOrEmpty(targetTabName))
            {
                targetTab = FormXmlHelpers.FindTab(formDoc, targetTabName);
                if (targetTab == null)
                    throw new InvalidOperationException(
                        $"Target tab '{targetTabName}' not found. Available tabs: {string.Join(", ", FormXmlHelpers.GetTabNames(formDoc))}");
            }
            else
            {
                targetTab = sourceTab;
            }

            var targetColumns = targetTab.Element("columns")?.Elements("column").ToList();
            if (targetColumns == null || targetColumns.Count == 0)
                throw new InvalidOperationException($"Target tab '{targetTabName ?? tabName}' has no columns.");

            if (op.TryGetProperty("tab_column", out _) && (targetTabColumn < 1 || targetTabColumn > targetColumns.Count))
                throw new InvalidOperationException($"move_section tab_column must be between 1 and {targetColumns.Count}; received {targetTabColumn}.");

            int targetColIdx;
            if (targetTabColumn > 0)
            {
                targetColIdx = targetTabColumn - 1;
            }
            else if (targetTab == sourceTab)
            {
                targetColIdx = 0;
                for (var i = 0; i < targetColumns.Count; i++)
                {
                    if (targetColumns[i].Descendants("section").Any(s =>
                        string.Equals(s.Attribute("name")?.Value, sectionElement.Attribute("name")?.Value, StringComparison.OrdinalIgnoreCase)))
                    {
                        targetColIdx = i;
                        break;
                    }
                }
            }
            else
            {
                targetColIdx = 0;
            }
            targetColIdx = Math.Max(0, targetColIdx);

            var targetSections = targetColumns[targetColIdx].Element("sections");
            if (targetSections == null)
            {
                targetSections = new XElement("sections");
                targetColumns[targetColIdx].Add(targetSections);
            }

            sectionElement.Remove();
            FormXmlHelpers.InsertElement(targetSections, sectionElement, position, "section", "name");

            var targetDesc = !string.IsNullOrEmpty(targetTabName) && !string.Equals(targetTabName, tabName, StringComparison.OrdinalIgnoreCase)
                ? $" (moved to tab \"{targetTabName}\")"
                : "";
            return $"move_section: \"{sectionName}\" moved to position \"{position}\"{targetDesc}";
        }

        public static string ExecuteRemoveSection(XDocument formDoc, JsonElement op)
        {
            var tabName = FormXmlHelpers.GetStringProp(op, "tab")
                ?? throw new InvalidOperationException("remove_section requires 'tab'.");
            var sectionName = FormXmlHelpers.GetStringProp(op, "section")
                ?? throw new InvalidOperationException("remove_section requires 'section'.");

            var tabElement = FormXmlHelpers.FindTab(formDoc, tabName);
            if (tabElement == null)
                throw new InvalidOperationException(
                    $"Tab '{tabName}' not found. Available tabs: {string.Join(", ", FormXmlHelpers.GetTabNames(formDoc))}");

            var sectionElement = FormXmlHelpers.FindSection(tabElement, sectionName);
            if (sectionElement == null)
                throw new InvalidOperationException(
                    $"Section '{sectionName}' not found in tab '{tabName}'. Available sections: {string.Join(", ", FormXmlHelpers.GetSectionNames(tabElement))}");

            sectionElement.Remove();
            return $"remove_section: \"{sectionName}\" from tab \"{tabName}\"";
        }
    }
}
