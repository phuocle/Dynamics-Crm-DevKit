using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Form
{
    internal sealed class FormFieldEventOperations
    {
        private readonly IOrganizationService _orgService;
        private readonly FormXmlBuilder _builder;

        public FormFieldEventOperations(IOrganizationService orgService, FormXmlBuilder builder)
        {
            _orgService = orgService;
            _builder = builder;
        }

        private static readonly HashSet<string> ValidEventNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "onload", "onsave", "onchange", "ontabstatechange", "onrecordselect"
        };

        // ── Fields (body) ────────────────────────────────────────────────────────

        public string ExecuteAddFields(XDocument formDoc, JsonElement op,
            Dictionary<string, AttributeMetadata> attrMap, Dictionary<string, string> classIdMap)
        {
            var tabName = FormXmlHelpers.GetStringProp(op, "tab");
            var target = FormXmlHelpers.GetStringProp(op, "target");
            if (IsHeaderTarget(tabName) || IsHeaderTarget(target))
                return ExecuteAddHeaderFields(formDoc, op, attrMap, classIdMap);
            if (string.IsNullOrWhiteSpace(tabName))
                throw new InvalidOperationException("add_fields requires 'tab'. To add fields to the form header, use manage_action: \"add_header\" instead.");
            var sectionName = FormXmlHelpers.GetStringProp(op, "section")
                ?? throw new InvalidOperationException("add_fields requires 'section'.");
            var position = FormXmlHelpers.GetStringProp(op, "position") ?? "last";

            if (!op.TryGetProperty("fields", out var fieldsArray) || fieldsArray.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("add_fields requires 'fields' array.");

            var fields = fieldsArray.EnumerateArray().ToList();
            if (fields.Count == 0)
                throw new InvalidOperationException("add_fields requires at least one field.");

            var tabElement = FormXmlHelpers.FindTab(formDoc, tabName);
            if (tabElement == null)
                throw new InvalidOperationException(
                    $"Tab '{tabName}' not found. Available tabs: {string.Join(", ", FormXmlHelpers.GetTabNames(formDoc))}");

            var sectionElement = FormXmlHelpers.FindSection(tabElement, sectionName);
            if (sectionElement == null)
                throw new InvalidOperationException(
                    $"Section '{sectionName}' not found in tab '{tabName}'. Available sections: {string.Join(", ", FormXmlHelpers.GetSectionNames(tabElement))}");

            var secColumns = FormXmlHelpers.GetSectionColumnCount(sectionElement);

            var rowsElement = sectionElement.Element("rows");
            if (rowsElement == null)
            {
                rowsElement = new XElement("rows");
                sectionElement.Add(rowsElement);
            }

            var existingControlIds = FormXmlHelpers.CollectExistingControlIds(formDoc);
            var cells = new List<XElement>();
            foreach (var fieldEl in fields)
            {
                var (fieldName, fieldLabel, disabled, visible, colspan, rowspan, showlabel, hideOnPhone, lockLevel) = FormFieldMetadata.ParseFieldSpec(fieldEl);
                var attr = attrMap[fieldName];
                fieldName = FormXmlHelpers.CorrectFieldName(fieldName, attr);
                var classid = FormXmlHelpers.ResolveClassId(attr);
                classIdMap[fieldName] = classid;

                var resolvedLabel = fieldLabel
                    ?? attr.DisplayName?.UserLocalizedLabel?.Label
                    ?? fieldName;

                var controlId = FormXmlHelpers.DeduplicateControlId(fieldName, existingControlIds);
                var cell = _builder.BuildCellElement(controlId, fieldName, resolvedLabel, classid, disabled, visible, colspan, rowspan, showlabel, hideOnPhone, lockLevel);
                cells.Add(cell);
            }

            if (secColumns > 1 && string.Equals(position?.Trim(), "last", StringComparison.OrdinalIgnoreCase))
                cells = FormXmlHelpers.FillEmptyPlaceholderCells(rowsElement, cells);

            var newRows = FormXmlHelpers.BuildRows(cells, secColumns);
            FormXmlHelpers.InsertFieldRows(rowsElement, newRows, position);

            return $"add_fields: {fields.Count} field(s) to section \"{sectionName}\" in tab \"{tabName}\" (position: {position})";
        }

        public string ExecuteUpdateFields(XDocument formDoc, JsonElement op,
            Dictionary<string, AttributeMetadata> attrMap, Dictionary<string, string> classIdMap)
        {
            if (!op.TryGetProperty("fields", out var fieldsArray) || fieldsArray.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("update_fields requires 'fields' array.");

            var fields = fieldsArray.EnumerateArray().ToList();
            if (fields.Count == 0)
                throw new InvalidOperationException("update_fields requires at least one field.");

            ValidateFieldUpdates(fields, "update_fields");

            var tabName = FormXmlHelpers.GetStringProp(op, "tab");
            var sectionName = FormXmlHelpers.GetStringProp(op, "section");
            var tabsElement = formDoc.Root?.Element("tabs");

            XElement scopeElement;
            if (!string.IsNullOrWhiteSpace(tabName))
            {
                var tabElement = FormXmlHelpers.FindTab(formDoc, tabName);
                if (tabElement == null)
                    throw new InvalidOperationException(
                        $"Tab '{tabName}' not found. Available tabs: {string.Join(", ", FormXmlHelpers.GetTabNames(formDoc))}");

                if (!string.IsNullOrWhiteSpace(sectionName))
                {
                    var sectionElement = FormXmlHelpers.FindSection(tabElement, sectionName);
                    if (sectionElement == null)
                        throw new InvalidOperationException(
                            $"Section '{sectionName}' not found in tab '{tabName}'. Available sections: {string.Join(", ", FormXmlHelpers.GetSectionNames(tabElement))}");
                    scopeElement = sectionElement;
                }
                else
                {
                    scopeElement = tabElement;
                }
            }
            else if (!string.IsNullOrWhiteSpace(sectionName))
            {
                var sectionElement = tabsElement != null
                    ? FormXmlHelpers.FindSection(tabsElement, sectionName)
                    : null;
                if (sectionElement == null)
                {
                    var availableSections = tabsElement != null
                        ? FormXmlHelpers.GetSectionNames(tabsElement)
                        : new List<string>();
                    throw new InvalidOperationException(
                        $"Section '{sectionName}' not found. Available sections: {string.Join(", ", availableSections)}");
                }
                scopeElement = sectionElement;
            }
            else
            {
                scopeElement = tabsElement;
            }

            var allCells = scopeElement != null
                ? scopeElement.Descendants("cell")
                    .Where(c => c.Element("control") != null)
                    .ToList()
                : new List<XElement>();

            var updatedFields = UpdateFieldCells(fields, allCells, attrMap);
            return $"update_fields: {updatedFields.Count} field(s) updated ({string.Join(", ", updatedFields)})";
        }

        private static void ValidateFieldUpdates(List<JsonElement> fields, string action)
        {
            foreach (var field in fields.Where(field => field.ValueKind == JsonValueKind.Object))
            {
                var name = FormXmlHelpers.GetStringProp(field, "field");
                FormXmlHelpers.RejectUnknownProperties(field, $"{action} field '{name}'", "field", "label",
                    "visible", "disabled", "showlabel", "show_label", "showLabel", "locklevel",
                    "rowspan", "colspan", "hide_on_phone");
            }
        }

        private static List<string> UpdateFieldCells(List<JsonElement> fields, List<XElement> allCells,
            Dictionary<string, AttributeMetadata> attrMap)
        {
            var updatedFields = new List<string>();
            foreach (var fieldEl in fields)
            {
                var fieldName = FormXmlHelpers.GetStringProp(fieldEl, "field");
                if (fieldName == null) continue;

                if (attrMap.TryGetValue(fieldName, out var attr))
                    fieldName = FormXmlHelpers.CorrectFieldName(fieldName, attr);

                var matchingCells = allCells.Where(c =>
                {
                    var control = c.Element("control");
                    return control != null && string.Equals(control.Attribute("datafieldname")?.Value, fieldName, StringComparison.OrdinalIgnoreCase);
                }).ToList();

                foreach (var cellElement in matchingCells)
                {
                    if (fieldEl.TryGetProperty("label", out var labelProp) && labelProp.ValueKind == JsonValueKind.String)
                    {
                        var labelDesc = labelProp.GetString();
                        var labelEl = cellElement.Element("labels")?.Element("label");
                        if (labelEl != null)
                            labelEl.SetAttributeValue("description", labelDesc);
                    }

                    if (fieldEl.TryGetProperty("visible", out var visProp))
                    {
                        if (visProp.ValueKind == JsonValueKind.True)
                            cellElement.Attribute("visible")?.Remove();
                        else if (visProp.ValueKind == JsonValueKind.False)
                            cellElement.SetAttributeValue("visible", "false");
                    }

                    if (FormFieldMetadata.GetFieldShowLabel(fieldEl) is bool showLabel)
                        cellElement.SetAttributeValue("showlabel", showLabel);

                    if (fieldEl.TryGetProperty("locklevel", out var lockLevelProp) && lockLevelProp.ValueKind == JsonValueKind.Number)
                        cellElement.SetAttributeValue("locklevel", lockLevelProp.GetInt32());

                    if (fieldEl.TryGetProperty("hide_on_phone", out var hideOnPhoneProp))
                    {
                        if (hideOnPhoneProp.ValueKind == JsonValueKind.False)
                            cellElement.Attribute("availableforphone")?.Remove();
                        else if (hideOnPhoneProp.ValueKind == JsonValueKind.True)
                            cellElement.SetAttributeValue("availableforphone", "false");
                    }

                    if (fieldEl.TryGetProperty("disabled", out var disabledProp))
                    {
                        var controlEl = cellElement.Element("control");
                        if (controlEl != null)
                        {
                            if (disabledProp.ValueKind == JsonValueKind.False)
                                controlEl.Attribute("disabled")?.Remove();
                            else if (disabledProp.ValueKind == JsonValueKind.True)
                                controlEl.SetAttributeValue("disabled", "true");
                        }
                    }

                    if (fieldEl.TryGetProperty("colspan", out var colSpanProp) && colSpanProp.ValueKind == JsonValueKind.Number)
                    {
                        var colspan = colSpanProp.GetInt32();
                        if (colspan <= 1) cellElement.Attribute("colspan")?.Remove();
                        else cellElement.SetAttributeValue("colspan", colspan.ToString());
                    }

                    if (fieldEl.TryGetProperty("rowspan", out var rowSpanProp) && rowSpanProp.ValueKind == JsonValueKind.Number)
                    {
                        var rowspan = rowSpanProp.GetInt32();
                        if (rowspan <= 1) cellElement.Attribute("rowspan")?.Remove();
                        else cellElement.SetAttributeValue("rowspan", rowspan.ToString());
                    }
                }

                if (matchingCells.Count > 0)
                    updatedFields.Add(fieldName);
            }

            return updatedFields;
        }

        public static string ExecuteRemoveFields(XDocument formDoc, JsonElement op)
        {
            var tabName = FormXmlHelpers.GetStringProp(op, "tab")
                ?? throw new InvalidOperationException("remove_fields requires 'tab'.");
            var sectionName = FormXmlHelpers.GetStringProp(op, "section")
                ?? throw new InvalidOperationException("remove_fields requires 'section'.");

            if (!op.TryGetProperty("fields", out var fieldsArray) || fieldsArray.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("remove_fields requires 'fields' array.");

            var fieldNames = fieldsArray.EnumerateArray()
                .Where(f => f.ValueKind == JsonValueKind.String)
                .Select(f => f.GetString())
                .ToList();

            if (fieldNames.Count == 0)
                throw new InvalidOperationException("remove_fields requires at least one field name string.");

            var tabElement = FormXmlHelpers.FindTab(formDoc, tabName);
            if (tabElement == null)
                throw new InvalidOperationException(
                    $"Tab '{tabName}' not found. Available tabs: {string.Join(", ", FormXmlHelpers.GetTabNames(formDoc))}");

            var sectionElement = FormXmlHelpers.FindSection(tabElement, sectionName);
            if (sectionElement == null)
                throw new InvalidOperationException(
                    $"Section '{sectionName}' not found in tab '{tabName}'. Available sections: {string.Join(", ", FormXmlHelpers.GetSectionNames(tabElement))}");

            var rowsElement = sectionElement.Element("rows");
            if (rowsElement == null)
                return $"remove_fields: section \"{sectionName}\" has no rows — nothing to remove";

            var toRemove = new HashSet<string>(fieldNames, StringComparer.OrdinalIgnoreCase);
            var removed = new List<string>();
            var notFound = new List<string>(fieldNames);

            var rowsToDelete = new List<XElement>();
            foreach (var row in rowsElement.Elements("row").ToList())
            {
                var cells = row.Elements("cell").ToList();
                var cellsToReplace = new List<XElement>();

                foreach (var cell in cells)
                {
                    var control = cell.Element("control");
                    if (control == null) continue;

                    var dataFieldName = control.Attribute("datafieldname")?.Value;
                    if (dataFieldName != null && toRemove.Contains(dataFieldName))
                    {
                        cellsToReplace.Add(cell);
                        if (!removed.Any(r => string.Equals(r, dataFieldName, StringComparison.OrdinalIgnoreCase)))
                            removed.Add(dataFieldName);
                        notFound.RemoveAll(f => string.Equals(f, dataFieldName, StringComparison.OrdinalIgnoreCase));
                    }
                }

                if (cellsToReplace.Count == 0) continue;

                var nonSpacerCells = cells.Where(c => c.Element("control") != null).ToList();
                if (cellsToReplace.Count >= nonSpacerCells.Count)
                {
                    rowsToDelete.Add(row);
                }
                else
                {
                    foreach (var cell in cellsToReplace)
                    {
                        cell.AddAfterSelf(FormXmlHelpers.CreateSpacerCell());
                        cell.Remove();
                    }
                }
            }

            foreach (var row in rowsToDelete)
                row.Remove();

            var summary = new StringBuilder();
            summary.Append($"remove_fields: {removed.Count} field(s) removed from \"{sectionName}\" in \"{tabName}\"");
            if (removed.Count > 0)
                summary.Append($" [{string.Join(", ", removed)}]");
            if (notFound.Count > 0)
                summary.Append($" | not found: [{string.Join(", ", notFound)}]");

            return summary.ToString();
        }

        public static string ExecuteMoveFields(XDocument formDoc, JsonElement op,
            Dictionary<string, AttributeMetadata> attrMap = null, Dictionary<string, string> classIdMap = null)
        {
            var tabName = FormXmlHelpers.GetStringProp(op, "tab")
                ?? throw new InvalidOperationException("move_fields requires 'tab'.");
            var sectionName = FormXmlHelpers.GetStringProp(op, "section")
                ?? throw new InvalidOperationException("move_fields requires 'section'.");
            var targetTabName = FormXmlHelpers.GetStringProp(op, "target_tab") ?? tabName;
            var targetSectionName = FormXmlHelpers.GetStringProp(op, "target_section") ?? sectionName;
            var position = FormXmlHelpers.GetStringProp(op, "position") ?? "last";

            if (!op.TryGetProperty("fields", out var fieldsArray) || fieldsArray.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("move_fields requires 'fields' array.");

            var fieldNames = fieldsArray.EnumerateArray()
                .Select(GetFieldNameFromSpec)
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .ToList();

            if (fieldNames.Count == 0)
                throw new InvalidOperationException("move_fields requires at least one field name.");

            var sourceTab = FormXmlHelpers.FindTab(formDoc, tabName);
            if (sourceTab == null)
                throw new InvalidOperationException(
                    $"Tab '{tabName}' not found. Available tabs: {string.Join(", ", FormXmlHelpers.GetTabNames(formDoc))}");

            var sourceSection = FormXmlHelpers.FindSection(sourceTab, sectionName);
            if (sourceSection == null)
                throw new InvalidOperationException(
                    $"Section '{sectionName}' not found in tab '{tabName}'. Available sections: {string.Join(", ", FormXmlHelpers.GetSectionNames(sourceTab))}");

            var targetTab = FormXmlHelpers.FindTab(formDoc, targetTabName);
            if (targetTab == null)
                throw new InvalidOperationException(
                    $"Target tab '{targetTabName}' not found. Available tabs: {string.Join(", ", FormXmlHelpers.GetTabNames(formDoc))}");

            var targetSection = FormXmlHelpers.FindSection(targetTab, targetSectionName);
            if (targetSection == null)
                throw new InvalidOperationException(
                    $"Target section '{targetSectionName}' not found in tab '{targetTabName}'. Available sections: {string.Join(", ", FormXmlHelpers.GetSectionNames(targetTab))}");

            var sourceRows = sourceSection.Element("rows");
            if (sourceRows == null)
                return $"move_fields: section \"{sectionName}\" has no rows -- nothing to move";

            var toMove = new HashSet<string>(fieldNames, StringComparer.OrdinalIgnoreCase);
            var cellsByField = new Dictionary<string, List<XElement>>(StringComparer.OrdinalIgnoreCase);
            var rowsToDelete = new List<XElement>();

            foreach (var row in sourceRows.Elements("row").ToList())
            {
                var cells = row.Elements("cell").ToList();
                var cellsToMove = new List<XElement>();

                foreach (var cell in cells)
                {
                    var control = cell.Element("control");
                    var dataFieldName = control?.Attribute("datafieldname")?.Value;
                    if (dataFieldName != null && toMove.Contains(dataFieldName))
                    {
                        cellsToMove.Add(cell);
                        if (!cellsByField.TryGetValue(dataFieldName, out var list))
                        {
                            list = [];
                            cellsByField[dataFieldName] = list;
                        }
                        list.Add(cell);

                        if (classIdMap != null)
                        {
                            var classId = control.Attribute("classid")?.Value;
                            if (string.IsNullOrWhiteSpace(classId) && attrMap != null && attrMap.TryGetValue(dataFieldName, out var attr))
                                classId = FormXmlHelpers.ResolveClassId(attr);
                            classIdMap[dataFieldName] = classId ?? "";
                        }
                    }
                }

                if (cellsToMove.Count == 0) continue;

                var nonSpacerCells = cells.Where(c => c.Element("control") != null).ToList();
                if (cellsToMove.Count >= nonSpacerCells.Count)
                {
                    foreach (var cell in cellsToMove)
                        cell.Remove();
                    rowsToDelete.Add(row);
                }
                else
                {
                    foreach (var cell in cellsToMove)
                    {
                        cell.AddAfterSelf(FormXmlHelpers.CreateSpacerCell());
                        cell.Remove();
                    }
                }
            }

            foreach (var row in rowsToDelete)
                row.Remove();

            var movedCells = new List<XElement>();
            var movedFields = new List<string>();
            var seenRequested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var requestedName in fieldNames)
            {
                if (!seenRequested.Add(requestedName))
                    continue;
                if (cellsByField.TryGetValue(requestedName, out var matchedCells))
                {
                    movedCells.AddRange(matchedCells);
                    var canonicalName = matchedCells[0].Element("control")?.Attribute("datafieldname")?.Value ?? requestedName;
                    movedFields.Add(canonicalName);
                }
            }

            if (movedCells.Count == 0)
                return $"move_fields: 0 field(s) moved from \"{sectionName}\" in \"{tabName}\" | not found: [{string.Join(", ", fieldNames)}]";

            var targetRows = targetSection.Element("rows");
            if (targetRows == null)
            {
                targetRows = new XElement("rows");
                targetSection.Add(targetRows);
            }

            var secColumns = FormXmlHelpers.GetSectionColumnCount(targetSection);

            var newRows = FormXmlHelpers.BuildRows(movedCells, secColumns);
            FormXmlHelpers.InsertFieldRows(targetRows, newRows, position);

            var notFound = fieldNames
                .Where(f => !movedFields.Any(m => string.Equals(m, f, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            var summary = new StringBuilder();
            summary.Append($"move_fields: {movedFields.Count} field(s) moved from \"{sectionName}\" in \"{tabName}\" to \"{targetSectionName}\" in \"{targetTabName}\" (position: {position})");
            summary.Append($" [{string.Join(", ", movedFields)}]");
            if (notFound.Count > 0)
                summary.Append($" | not found: [{string.Join(", ", notFound)}]");

            return summary.ToString();
        }

        private static string GetFieldNameFromSpec(JsonElement fieldEl)
        {
            if (fieldEl.ValueKind == JsonValueKind.String)
                return fieldEl.GetString();
            return FormXmlHelpers.GetStringProp(fieldEl, "field");
        }

        private static bool IsHeaderTarget(string value)
            => string.Equals(value?.Trim(), "header", StringComparison.OrdinalIgnoreCase);

        // ── Header ───────────────────────────────────────────────────────────────

        public string ExecuteAddHeaderFields(XDocument formDoc, JsonElement op,
            Dictionary<string, AttributeMetadata> attrMap, Dictionary<string, string> classIdMap)
        {
            RejectHeaderDensityOnManageFields(op, "add_header");

            if (!op.TryGetProperty("fields", out var fieldsArray) || fieldsArray.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("add_header_fields requires 'fields' array.");

            var fields = fieldsArray.EnumerateArray().ToList();
            if (fields.Count == 0)
                throw new InvalidOperationException("add_header_fields requires at least one field.");

            var header = formDoc.Root.Element("header");
            if (header == null)
            {
                header = new XElement("header",
                    new XAttribute("id", FormXmlHelpers.NewGuid()),
                    new XAttribute("celllabelposition", "Top"),
                    new XAttribute("columns", "111"),
                    new XAttribute("labelwidth", "115"),
                    new XAttribute("celllabelalignment", "Left"),
                    new XElement("rows",
                        new XElement("row")));

                var tabs = formDoc.Root.Element("tabs");
                if (tabs != null)
                    tabs.AddAfterSelf(header);
                else
                    formDoc.Root.Add(header);
            }

            var rowsElement = header.Element("rows");
            if (rowsElement == null)
            {
                rowsElement = new XElement("rows", new XElement("row"));
                header.Add(rowsElement);
            }

            var firstRow = rowsElement.Elements("row").FirstOrDefault();
            if (firstRow == null)
            {
                firstRow = new XElement("row");
                rowsElement.Add(firstRow);
            }

            var existingControlIds = FormXmlHelpers.CollectExistingControlIds(formDoc);
            var addedFields = new List<string>();

            foreach (var fieldEl in fields)
            {
                var (fieldName, fieldLabel, disabled, visible, colspan, rowspan, showlabel, hideOnPhone, lockLevel) = FormFieldMetadata.ParseFieldSpec(fieldEl);

                if (!attrMap.TryGetValue(fieldName, out var attr))
                    throw new InvalidOperationException(
                        $"add_header_fields: field '{fieldName}' not found in entity metadata.");

                fieldName = FormXmlHelpers.CorrectFieldName(fieldName, attr);
                var classid = FormXmlHelpers.ResolveClassId(attr);
                classIdMap[fieldName] = classid;

                var resolvedLabel = fieldLabel
                    ?? attr.DisplayName?.UserLocalizedLabel?.Label
                    ?? fieldName;

                var headerControlId = $"header_{fieldName}";
                var controlId = FormXmlHelpers.DeduplicateControlId(headerControlId, existingControlIds);

                var newCell = _builder.BuildCellElement(controlId, fieldName, resolvedLabel, classid,
                    disabled, visible, colspan, rowspan, showlabel, hideOnPhone, lockLevel);

                var spacerCell = firstRow.Elements("cell")
                    .FirstOrDefault(c => c.Element("control") == null);

                if (spacerCell != null)
                {
                    spacerCell.AddAfterSelf(newCell);
                    spacerCell.Remove();
                }
                else
                {
                    firstRow.Add(newCell);
                }

                addedFields.Add(fieldName);
            }

            return $"add_header_fields: {addedFields.Count} field(s) added to header ({string.Join(", ", addedFields)})";
        }

        public string ExecuteUpdateHeaderFields(XDocument formDoc, JsonElement op,
            Dictionary<string, AttributeMetadata> attrMap, Dictionary<string, string> classIdMap)
        {
            RejectHeaderDensityOnManageFields(op, "update_header");

            if (!op.TryGetProperty("fields", out var fieldsArray) || fieldsArray.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("update_header requires 'fields' array.");

            var fields = fieldsArray.EnumerateArray().ToList();
            if (fields.Count == 0)
                throw new InvalidOperationException("update_header requires at least one field.");

            ValidateFieldUpdates(fields, "update_header");

            var header = formDoc.Root.Element("header");
            if (header == null) return "update_header: form has no header elements to update.";

            var allCells = header.Descendants("cell")
                .Where(c => c.Element("control") != null)
                .ToList();

            var updatedFields = UpdateFieldCells(fields, allCells, attrMap);

            return $"update_header: {updatedFields.Count} field(s) updated ({string.Join(", ", updatedFields)})";
        }

        private static void RejectHeaderDensityOnManageFields(JsonElement op, string manageAction)
        {
            if (op.TryGetProperty("header_density", out _) || op.TryGetProperty("show_header_flyout", out _))
                throw new InvalidOperationException(
                    $"'header_density' and 'show_header_flyout' are not supported on manage_fields ({manageAction}). " +
                    "Use {\"action\":\"manage_form_properties\",\"manage_action\":\"update\",\"header_density\":\"HighReadOnlyValues\"} " +
                    "(or \"show_header_flyout\":false) instead.");
        }

        public static string ExecuteRemoveHeaderFields(XDocument formDoc, JsonElement op)
        {
            if (!op.TryGetProperty("fields", out var fieldsArray) || fieldsArray.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("remove_header_fields requires 'fields' array.");

            var fieldNames = fieldsArray.EnumerateArray()
                .Where(f => f.ValueKind == JsonValueKind.String)
                .Select(f => f.GetString())
                .ToList();

            if (fieldNames.Count == 0)
                throw new InvalidOperationException("remove_header_fields requires at least one field name string.");

            var header = formDoc.Root.Element("header");
            if (header == null)
                return "remove_header_fields: no <header> element found — nothing to remove";

            var rowsElement = header.Element("rows");
            if (rowsElement == null)
                return "remove_header_fields: header has no rows — nothing to remove";

            var toRemove = new HashSet<string>(fieldNames, StringComparer.OrdinalIgnoreCase);
            var removed = new List<string>();

            foreach (var row in rowsElement.Elements("row").ToList())
            {
                foreach (var cell in row.Elements("cell").ToList())
                {
                    var control = cell.Element("control");
                    if (control == null) continue;

                    var dataFieldName = control.Attribute("datafieldname")?.Value;
                    if (dataFieldName != null && toRemove.Contains(dataFieldName))
                    {
                        cell.AddAfterSelf(FormXmlHelpers.CreateSpacerCell());
                        cell.Remove();
                        if (!removed.Any(r => string.Equals(r, dataFieldName, StringComparison.OrdinalIgnoreCase)))
                            removed.Add(dataFieldName);
                    }
                }
            }

            var notFound = fieldNames
                .Where(f => !removed.Any(r => string.Equals(r, f, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            var summary = new StringBuilder();
            summary.Append($"remove_header_fields: {removed.Count} field(s) removed from header");
            if (removed.Count > 0)
                summary.Append($" ({string.Join(", ", removed)})");
            if (notFound.Count > 0)
                summary.Append($". Not found: {string.Join(", ", notFound)}");
            return summary.ToString();
        }

        // ── Library ──────────────────────────────────────────────────────────────

        public static string ExecuteAddLibrary(XDocument formDoc, JsonElement op)
        {
            var libraryName = GetRequiredStringProp(op, "add_library", "library_name", "library", "libraryName");

            var (added, _) = EnsureLibrary(formDoc, libraryName);
            return added
                ? $"add_library: \"{libraryName}\" added to formLibraries"
                : $"add_library: \"{libraryName}\" already exists in formLibraries (skipped)";
        }

        public static string ExecuteRemoveLibrary(XDocument formDoc, JsonElement op)
        {
            var libraryName = GetRequiredStringProp(op, "remove_library", "library_name", "library", "libraryName");

            var formLibraries = formDoc.Root.Element("formLibraries");
            if (formLibraries == null)
                return $"remove_library: no formLibraries element found — nothing to remove";

            var existingLib = formLibraries.Elements("Library")
                .FirstOrDefault(lib =>
                    string.Equals(lib.Attribute("name")?.Value, libraryName, StringComparison.OrdinalIgnoreCase));

            if (existingLib == null)
            {
                var available = formLibraries.Elements("Library")
                    .Select(lib => lib.Attribute("name")?.Value)
                    .Where(n => n != null)
                    .ToList();
                var availableStr = available.Count > 0 ? string.Join(", ", available) : "(none)";
                return $"remove_library: \"{libraryName}\" not found. Available: {availableStr}";
            }

            var libraryUniqueId = existingLib.Attribute("libraryUniqueId")?.Value;

            if (!string.IsNullOrEmpty(libraryUniqueId))
            {
                foreach (var dep in formDoc.Descendants("dependency").ToList())
                {
                    if (string.Equals(dep.Attribute("id")?.Value, libraryUniqueId, StringComparison.OrdinalIgnoreCase))
                        dep.Remove();
                }
            }

            var removedHandlers = 0;
            foreach (var handler in formDoc.Descendants("Handler").ToList())
            {
                if (string.Equals(handler.Attribute("libraryName")?.Value, libraryName, StringComparison.OrdinalIgnoreCase))
                {
                    handler.Remove();
                    removedHandlers++;
                }
            }

            existingLib.Remove();

            if (formLibraries.Element("Library") == null)
                formLibraries.Remove();

            var summary = $"remove_library: \"{libraryName}\" removed";
            if (removedHandlers > 0)
                summary += $" (also removed {removedHandlers} handler(s) referencing it)";
            return summary;
        }

        // ── Event ────────────────────────────────────────────────────────────────

        public static string ExecuteAddEvent(XDocument formDoc, JsonElement op)
        {
            var eventName = GetRequiredStringProp(op, "add_event", "event_name", "event", "eventName");
            eventName = NormalizeEventName(eventName);
            var functionName = GetRequiredStringProp(op, "add_event", "function_name", "function", "functionName");
            var libraryName = GetRequiredStringProp(op, "add_event", "library_name", "library", "libraryName");
            var passExecutionContext = FormXmlHelpers.GetBoolProp(op, "pass_execution_context", "passExecutionContext") ?? true;
            var parameters = FormXmlHelpers.GetStringProp(op, "parameters") ?? "";
            var enabled = FormXmlHelpers.GetBoolProp(op, "enabled", true);
            var target = FormXmlHelpers.GetStringProp(op, "target") ?? "form";

            var (_, libraryUniqueId) = EnsureLibrary(formDoc, libraryName);

            XElement targetElement;
            string eventType;
            string attributeName = null;

            if (target.StartsWith("field:", StringComparison.OrdinalIgnoreCase))
            {
                var fieldName = target.Substring(6).Trim();
                eventType = "DataEvent";
                attributeName = fieldName;
                targetElement = formDoc.Root;
            }
            else if (target.StartsWith("tab:", StringComparison.OrdinalIgnoreCase))
            {
                var tabName = target.Substring(4).Trim();
                targetElement = FormXmlHelpers.FindTab(formDoc, tabName)
                    ?? throw new InvalidOperationException(
                        $"Tab '{tabName}' not found. Available tabs: {string.Join(", ", FormXmlHelpers.GetTabNames(formDoc))}");
                eventType = "ControlEvent";
            }
            else
            {
                targetElement = formDoc.Root;
                eventType = "ControlEvent";
            }

            var eventsElement = EnsureEventsElement(formDoc, targetElement);

            var eventElement = FormXmlHelpers.FindEvent(eventsElement, eventName, attributeName);
            if (eventElement == null)
            {
                eventElement = new XElement("event",
                    new XAttribute("name", eventName),
                    new XAttribute("application", "false"),
                    new XAttribute("active", "true"),
                    new XAttribute("eventType", eventType));

                if (attributeName != null)
                    eventElement.Add(new XAttribute("attribute", attributeName));

                eventsElement.Add(eventElement);
            }
            else if (!string.Equals(eventElement.Attribute("name")?.Value, eventName, StringComparison.Ordinal))
            {
                eventElement.SetAttributeValue("name", eventName);
            }

            var handlersElement = eventElement.Element("Handlers");
            if (handlersElement == null)
            {
                handlersElement = new XElement("Handlers");
                eventElement.Add(handlersElement);
            }

            var existingHandler = handlersElement.Elements("Handler")
                .FirstOrDefault(h =>
                    string.Equals(h.Attribute("functionName")?.Value, functionName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(h.Attribute("libraryName")?.Value, libraryName, StringComparison.OrdinalIgnoreCase));

            if (existingHandler != null)
            {
                var updated = UpdateExistingHandler(existingHandler, enabled, passExecutionContext, parameters, libraryUniqueId);
                var targetDesc = target == "form" ? "form" : target;
                return updated
                    ? $"add_event: handler \"{functionName}\" on \"{eventName}\" ({targetDesc}) already exists (updated)"
                    : $"add_event: handler \"{functionName}\" on \"{eventName}\" ({targetDesc}) already exists (skipped)";
            }

            var handlerUniqueId = FormXmlHelpers.NewGuid();
            var handler = new XElement("Handler",
                new XAttribute("functionName", functionName),
                new XAttribute("libraryName", libraryName),
                new XAttribute("handlerUniqueId", handlerUniqueId),
                new XAttribute("enabled", enabled ? "true" : "false"),
                new XAttribute("passExecutionContext", passExecutionContext ? "true" : "false"));

            if (!string.IsNullOrEmpty(parameters))
                handler.Add(new XAttribute("parameters", parameters));

            handler.Add(new XElement("dependencies",
                new XElement("dependency",
                    new XAttribute("id", libraryUniqueId))));

            handlersElement.Add(handler);

            var targetDescription = target == "form" ? "form" : target;
            return $"add_event: \"{eventName}\" -> \"{functionName}\" from \"{libraryName}\" ({targetDescription})";
        }

        public static string ExecuteRemoveEvent(XDocument formDoc, JsonElement op)
        {
            var eventName = GetRequiredStringProp(op, "remove_event", "event_name", "event", "eventName");
            eventName = NormalizeEventName(eventName);
            var functionName = GetStringProp(op, "function_name", "function", "functionName");
            var libraryName = GetStringProp(op, "library_name", "library", "libraryName");
            var target = FormXmlHelpers.GetStringProp(op, "target") ?? "form";

            var attributeName = target.StartsWith("field:", StringComparison.OrdinalIgnoreCase)
                ? target.Substring(6).Trim()
                : null;
            var targetElement = formDoc.Root;
            if (target.StartsWith("tab:", StringComparison.OrdinalIgnoreCase))
            {
                var tabName = target.Substring(4).Trim();
                targetElement = FormXmlHelpers.FindTab(formDoc, tabName)
                    ?? throw new InvalidOperationException(
                        $"Tab '{tabName}' not found. Available tabs: {string.Join(", ", FormXmlHelpers.GetTabNames(formDoc))}");
            }

            var eventsElement = targetElement.Element("events");
            var eventElement = eventsElement == null ? null : FormXmlHelpers.FindEvent(eventsElement, eventName, attributeName);
            if (eventElement == null && attributeName != null)
                eventElement = FindNestedFieldEvent(formDoc, eventName, attributeName);

            if (eventElement == null)
            {
                if (eventsElement == null)
                    return $"remove_event: no events element found on {target} — nothing to remove";

                var targetDesc = target == "form" ? "form" : target;
                return $"remove_event: event \"{eventName}\" not found on {targetDesc}";
            }

            if (!string.IsNullOrEmpty(functionName))
            {
                var handlersElement = eventElement.Element("Handlers");
                if (handlersElement == null)
                    return $"remove_event: event \"{eventName}\" has no handlers";

                var matchingHandler = handlersElement.Elements("Handler")
                    .FirstOrDefault(h =>
                    {
                        var fnMatch = string.Equals(h.Attribute("functionName")?.Value, functionName, StringComparison.OrdinalIgnoreCase);
                        if (!fnMatch) return false;
                        if (!string.IsNullOrEmpty(libraryName))
                            return string.Equals(h.Attribute("libraryName")?.Value, libraryName, StringComparison.OrdinalIgnoreCase);
                        return true;
                    });

                if (matchingHandler == null)
                {
                    var available = handlersElement.Elements("Handler")
                        .Select(h => $"{h.Attribute("functionName")?.Value} ({h.Attribute("libraryName")?.Value})")
                        .ToList();
                    var availableStr = available.Count > 0 ? string.Join(", ", available) : "(none)";
                    return $"remove_event: handler \"{functionName}\" not found on \"{eventName}\". Available: {availableStr}";
                }

                matchingHandler.Remove();

                if (handlersElement.Element("Handler") == null)
                {
                    handlersElement.Remove();
                    RemoveEventElement(eventElement);
                }

                var targetDescription = target == "form" ? "form" : target;
                return $"remove_event: handler \"{functionName}\" removed from \"{eventName}\" ({targetDescription})";
            }

            RemoveEventElement(eventElement);

            var desc = target == "form" ? "form" : target;
            return $"remove_event: entire \"{eventName}\" event removed from {desc}";
        }

        // ── Internal Helpers ─────────────────────────────────────────────────────

        private static void RemoveEventElement(XElement eventElement)
        {
            var eventsElement = eventElement.Parent;
            eventElement.Remove();
            if (eventsElement.Element("event") == null)
                eventsElement.Remove();
        }

        private static XElement FindNestedFieldEvent(XDocument formDoc, string eventName, string attributeName)
        {
            var controls = formDoc.Descendants("control").Where(control =>
                string.Equals(control.Attribute("datafieldname")?.Value, attributeName, StringComparison.OrdinalIgnoreCase));

            foreach (var control in controls)
            {
                var cell = control.Parent?.Name == "cell" ? control.Parent : null;
                foreach (var eventsElement in control.Elements("events").Concat(cell?.Elements("events") ?? []))
                {
                    var eventElement = FormXmlHelpers.FindEvent(eventsElement, eventName, attributeName)
                        ?? FormXmlHelpers.FindEvent(eventsElement, eventName, null);
                    if (eventElement != null)
                        return eventElement;
                }
            }

            return null;
        }

        private static (bool added, string libraryUniqueId) EnsureLibrary(XDocument formDoc, string libraryName)
        {
            var formLibraries = formDoc.Root.Element("formLibraries");
            if (formLibraries == null)
            {
                formLibraries = new XElement("formLibraries");
                var insertBefore = formDoc.Root.Elements()
                    .FirstOrDefault(e => IsRootElementAfterFormLibraries(e.Name.LocalName));
                var insertAfter = formDoc.Root.Element("events")
                    ?? formDoc.Root.Element("footer")
                    ?? formDoc.Root.Element("header")
                    ?? formDoc.Root.Element("tabs");
                if (insertBefore != null)
                    insertBefore.AddBeforeSelf(formLibraries);
                else if (insertAfter != null)
                    insertAfter.AddAfterSelf(formLibraries);
                else
                    formDoc.Root.Add(formLibraries);
            }
            else
            {
                MoveRootFormLibrariesIntoSchemaOrder(formDoc.Root, formLibraries);
            }

            var existingLib = formLibraries.Elements("Library")
                .FirstOrDefault(lib =>
                    string.Equals(lib.Attribute("name")?.Value, libraryName, StringComparison.OrdinalIgnoreCase));

            if (existingLib != null)
            {
                var existingId = existingLib.Attribute("libraryUniqueId")?.Value;
                if (string.IsNullOrWhiteSpace(existingId))
                {
                    existingId = FormXmlHelpers.NewGuid();
                    existingLib.SetAttributeValue("libraryUniqueId", existingId);
                }
                MoveRootFormLibrariesIntoSchemaOrder(formDoc.Root, formLibraries);
                return (false, existingId);
            }

            var libraryUniqueId = FormXmlHelpers.NewGuid();
            formLibraries.Add(new XElement("Library",
                new XAttribute("name", libraryName),
                new XAttribute("libraryUniqueId", libraryUniqueId)));
            MoveRootFormLibrariesIntoSchemaOrder(formDoc.Root, formLibraries);

            return (true, libraryUniqueId);
        }

        private static XElement EnsureEventsElement(XDocument formDoc, XElement targetElement)
        {
            var eventsElement = targetElement.Element("events");
            if (eventsElement != null)
            {
                if (targetElement == formDoc.Root)
                    MoveRootEventsBeforeFollowingElements(targetElement, eventsElement);
                return eventsElement;
            }

            eventsElement = new XElement("events");

            if (targetElement == formDoc.Root)
            {
                var insertBefore = targetElement.Elements()
                    .FirstOrDefault(e => IsRootElementAfterEvents(e.Name.LocalName));
                if (insertBefore != null)
                    insertBefore.AddBeforeSelf(eventsElement);
                else
                    targetElement.Add(eventsElement);
                return eventsElement;
            }

            var childInsertBefore = targetElement.Element("externaldependencies")
                ?? targetElement.Element("formparameters");
            if (childInsertBefore != null)
                childInsertBefore.AddBeforeSelf(eventsElement);
            else
                targetElement.Add(eventsElement);

            return eventsElement;
        }

        private static void MoveRootEventsBeforeFollowingElements(XElement root, XElement eventsElement)
        {
            var insertBefore = root.Elements()
                .FirstOrDefault(e => e != eventsElement && IsRootElementAfterEvents(e.Name.LocalName));
            if (insertBefore == null || insertBefore.ElementsBeforeSelf().Contains(eventsElement))
                return;

            eventsElement.Remove();
            insertBefore.AddBeforeSelf(eventsElement);
        }

        private static bool IsRootElementAfterEvents(string elementName)
            => elementName is "formLibraries" or "externaldependencies" or "formparameters" or
                "clientresources" or "Navigation" or "DisplayConditions";

        private static bool IsRootElementAfterFormLibraries(string elementName)
            => elementName is "externaldependencies" or "formparameters" or "clientresources" or
                "Navigation" or "DisplayConditions";

        private static void MoveRootFormLibrariesIntoSchemaOrder(XElement root, XElement formLibraries)
        {
            var insertBefore = root.Elements()
                .FirstOrDefault(e => e != formLibraries && IsRootElementAfterFormLibraries(e.Name.LocalName));
            if (insertBefore != null && !insertBefore.ElementsBeforeSelf().Contains(formLibraries))
            {
                formLibraries.Remove();
                insertBefore.AddBeforeSelf(formLibraries);
            }

            var eventsElement = root.Element("events");
            if (eventsElement == null || formLibraries.ElementsBeforeSelf().Contains(eventsElement))
                return;

            formLibraries.Remove();
            eventsElement.AddAfterSelf(formLibraries);
        }

        private static string NormalizeEventName(string eventName)
        {
            var normalized = eventName.Trim().ToLowerInvariant();
            if (!ValidEventNames.Contains(normalized))
                throw new InvalidOperationException(
                    $"Invalid event_name '{eventName}'. Valid values: {string.Join(", ", ValidEventNames.Order())}");
            return normalized;
        }

        private static string GetRequiredStringProp(JsonElement op, string actionName, params string[] names)
            => GetStringProp(op, names)
               ?? throw new InvalidOperationException($"{actionName} requires '{names[0]}'.");

        private static string GetStringProp(JsonElement op, params string[] names)
        {
            foreach (var name in names)
            {
                var value = FormXmlHelpers.GetStringProp(op, name);
                if (!string.IsNullOrWhiteSpace(value))
                    return value.Trim();
            }

            return null;
        }

        private static bool UpdateExistingHandler(XElement handler, bool enabled, bool passExecutionContext,
            string parameters, string libraryUniqueId)
        {
            var changed = false;
            changed |= SetAttributeIfDifferent(handler, "enabled", enabled ? "true" : "false");
            changed |= SetAttributeIfDifferent(handler, "passExecutionContext", passExecutionContext ? "true" : "false");

            if (!string.IsNullOrEmpty(parameters))
                changed |= SetAttributeIfDifferent(handler, "parameters", parameters);

            var dependencies = handler.Element("dependencies");
            if (dependencies == null)
            {
                handler.Add(new XElement("dependencies",
                    new XElement("dependency", new XAttribute("id", libraryUniqueId))));
                return true;
            }

            var dependency = dependencies.Elements("dependency")
                .FirstOrDefault(d => string.Equals(d.Attribute("id")?.Value, libraryUniqueId, StringComparison.OrdinalIgnoreCase));
            if (dependency != null)
                return changed;

            dependencies.Add(new XElement("dependency", new XAttribute("id", libraryUniqueId)));
            return true;
        }

        private static bool SetAttributeIfDifferent(XElement element, string name, string value)
        {
            if (string.Equals(element.Attribute(name)?.Value, value, StringComparison.Ordinal))
                return false;

            element.SetAttributeValue(name, value);
            return true;
        }
    }
}
