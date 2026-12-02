using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Form
{
    internal sealed class FormSubgridOperations
    {
        private readonly IOrganizationService _orgService;

        public FormSubgridOperations(IOrganizationService orgService)
        {
            _orgService = orgService;
        }

        public string ExecuteAddSubgrid(XDocument formDoc, JsonElement op)
        {
            var tabName = FormXmlHelpers.GetStringProp(op, "tab")
                ?? throw new InvalidOperationException("add_subgrid requires 'tab'.");
            var sectionName = FormXmlHelpers.GetStringProp(op, "section")
                ?? throw new InvalidOperationException("add_subgrid requires 'section'.");
            var label = FormXmlHelpers.GetStringProp(op, "label")
                ?? throw new InvalidOperationException("add_subgrid requires 'label'.");
            var controlId = FormXmlHelpers.GetStringProp(op, "control_id")
                ?? throw new InvalidOperationException("add_subgrid requires 'control_id'.");
            var relationshipName = FormXmlHelpers.GetStringProp(op, "relationship_name");
            var targetEntity = FormXmlHelpers.GetStringProp(op, "target_entity")
                ?? throw new InvalidOperationException("add_subgrid requires 'target_entity'.");
            var viewId = NormalizeViewId(FormXmlHelpers.GetStringProp(op, "view_id") ?? ResolveDefaultViewId(targetEntity));
            var viewIds = op.TryGetProperty("view_ids", out var viewIdsProp) && viewIdsProp.ValueKind != JsonValueKind.Null
                ? NormalizeViewIds(viewIdsProp)
                : viewId;
            var rowsPerPage = FormXmlHelpers.GetIntProp(op, "rows_per_page", 10);
            var rowspan = FormXmlHelpers.GetIntProp(op, "rowspan", 10);
            var colspan = FormXmlHelpers.GetIntProp(op, "colspan", 1);
            if (colspan < 1)
                throw new InvalidOperationException("add_subgrid 'colspan' must be >= 1.");
            var showLabel = FormXmlHelpers.GetBoolProp(op, "show_label", true);
            var enableViewPicker = FormXmlHelpers.GetBoolProp(op, "enable_view_picker", false);
            var enableQuickFind = FormXmlHelpers.GetBoolProp(op, "enable_quick_find", false);
            var autoExpand = NormalizeAutoExpand(FormXmlHelpers.GetStringProp(op, "auto_expand") ?? "Fixed");
            var chartGridMode = NormalizeChartGridMode(FormXmlHelpers.GetStringProp(op, "chart_grid_mode") ?? "Grid");
            var enableChartPicker = FormXmlHelpers.GetBoolProp(op, "enable_chart_picker");
            var visualizationId = FormXmlHelpers.GetStringProp(op, "visualization_id");
            if (!string.IsNullOrWhiteSpace(visualizationId))
                visualizationId = NormalizeViewId(visualizationId, "visualization_id").ToUpperInvariant();
            var teamTemplateId = FormXmlHelpers.GetStringProp(op, "team_template_id");
            if (!string.IsNullOrWhiteSpace(teamTemplateId))
                teamTemplateId = NormalizeViewId(teamTemplateId, "team_template_id").ToUpperInvariant();
            var position = FormXmlHelpers.GetStringProp(op, "position") ?? "last";

            if (FormXmlHelpers.CollectExistingControlIds(formDoc).Contains(controlId))
                throw new InvalidOperationException($"Subgrid control_id '{controlId}' already exists on the form.");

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
            {
                rowsElement = new XElement("rows");
                sectionElement.Add(rowsElement);
            }

            var row = new XElement("row",
                BuildSubgridCell(label, controlId, relationshipName, targetEntity, viewId, viewIds, rowsPerPage, rowspan, colspan, showLabel,
                    enableViewPicker, enableQuickFind, autoExpand, chartGridMode, enableChartPicker, visualizationId, teamTemplateId));
            InsertSubgridRow(rowsElement, row, position);

            return $"add_subgrid: \"{label}\" ({controlId}) in section \"{sectionName}\" in tab \"{tabName}\"";
        }

        public static string ExecuteUpdateSubgrid(XDocument formDoc, JsonElement op)
        {
            var controlId = FormXmlHelpers.GetStringProp(op, "control_id")
                ?? throw new InvalidOperationException("update_subgrid requires 'control_id'.");
            var control = FindSubgridControl(formDoc, controlId);
            var cell = control.Ancestors("cell").First();

            if (op.TryGetProperty("label", out var labelProp) && labelProp.ValueKind == JsonValueKind.String)
            {
                var labelEl = cell.Element("labels")?.Element("label");
                if (labelEl != null)
                    labelEl.SetAttributeValue("description", labelProp.GetString());
            }

            if (op.TryGetProperty("visible", out var visibleProp))
            {
                if (visibleProp.ValueKind == JsonValueKind.True)
                    cell.Attribute("visible")?.Remove();
                else if (visibleProp.ValueKind == JsonValueKind.False)
                    cell.SetAttributeValue("visible", "false");
            }

            if (FormXmlHelpers.GetBoolProp(op, "show_label") is bool showLabel)
                cell.SetAttributeValue("showlabel", showLabel ? "true" : "false");

            if (op.TryGetProperty("colspan", out var colspanProp) && colspanProp.ValueKind == JsonValueKind.Number)
            {
                var colspan = colspanProp.GetInt32();
                if (colspan < 1)
                    throw new InvalidOperationException("update_subgrid 'colspan' must be >= 1.");
                cell.SetAttributeValue("colspan", colspan.ToString());
            }

            if (op.TryGetProperty("rowspan", out var rowspanProp) && rowspanProp.ValueKind == JsonValueKind.Number)
            {
                var rowspan = rowspanProp.GetInt32();
                if (rowspan < 1)
                    throw new InvalidOperationException("update_subgrid 'rowspan' must be >= 1.");
                cell.SetAttributeValue("rowspan", rowspan.ToString());
            }

            var parameters = control.Element("parameters") ?? new XElement("parameters");
            if (parameters.Parent == null)
                control.Add(parameters);

            if (op.TryGetProperty("relationship_name", out var relProp))
            {
                if (relProp.ValueKind == JsonValueKind.Null || (relProp.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(relProp.GetString())))
                    parameters.Element("RelationshipName")?.Remove();
                else if (relProp.ValueKind == JsonValueKind.String)
                    SetParameter(parameters, "RelationshipName", relProp.GetString());
                else
                    throw new InvalidOperationException("update_subgrid 'relationship_name' must be a string or null.");
            }

            if (op.TryGetProperty("rows_per_page", out var rowsProp) && rowsProp.ValueKind == JsonValueKind.Number)
                SetParameter(parameters, "RecordsPerPage", rowsProp.GetInt32().ToString());
            UpdateViewParameters(parameters, op);
            if (op.TryGetProperty("enable_quick_find", out var quickFindProp))
                SetParameter(parameters, "EnableQuickFind", BoolToXml(quickFindProp.ValueKind == JsonValueKind.True));
            if (FormXmlHelpers.GetStringProp(op, "auto_expand") is string autoExpand)
                SetParameter(parameters, "AutoExpand", NormalizeAutoExpand(autoExpand));
            if (FormXmlHelpers.GetStringProp(op, "chart_grid_mode") is string chartGridMode)
                SetParameter(parameters, "ChartGridMode", NormalizeChartGridMode(chartGridMode));
            if (FormXmlHelpers.GetBoolProp(op, "enable_chart_picker") is bool enableChartPicker)
                SetParameter(parameters, "EnableChartPicker", BoolToXml(enableChartPicker));
            if (op.TryGetProperty("visualization_id", out var vizProp))
            {
                if (vizProp.ValueKind == JsonValueKind.Null || (vizProp.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(vizProp.GetString())))
                    parameters.Element("VisualizationId")?.Remove();
                else if (vizProp.ValueKind == JsonValueKind.String)
                    SetParameter(parameters, "VisualizationId", NormalizeViewId(vizProp.GetString(), "visualization_id").ToUpperInvariant());
                else
                    throw new InvalidOperationException("update_subgrid 'visualization_id' must be a GUID string or null.");
            }
            if (op.TryGetProperty("team_template_id", out var teamProp))
            {
                if (teamProp.ValueKind == JsonValueKind.Null || (teamProp.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(teamProp.GetString())))
                    parameters.Element("TeamTemplateId")?.Remove();
                else if (teamProp.ValueKind == JsonValueKind.String)
                    SetParameter(parameters, "TeamTemplateId", NormalizeViewId(teamProp.GetString(), "team_template_id").ToUpperInvariant());
                else
                    throw new InvalidOperationException("update_subgrid 'team_template_id' must be a GUID string or null.");
            }

            return $"update_subgrid: \"{controlId}\" updated";
        }

        private static void UpdateViewParameters(XElement parameters, JsonElement op)
        {
            var hasViewId = op.TryGetProperty("view_id", out var viewIdProp) && viewIdProp.ValueKind != JsonValueKind.Null;
            if (hasViewId)
            {
                if (viewIdProp.ValueKind != JsonValueKind.String)
                    throw new InvalidOperationException("view_id must be a GUID string.");
                SetParameter(parameters, "ViewId", NormalizeViewId(viewIdProp.GetString()).ToUpperInvariant());
            }

            var hasViewPicker = op.TryGetProperty("enable_view_picker", out var viewPickerProp);
            if (hasViewPicker)
                SetParameter(parameters, "EnableViewPicker", BoolToXml(viewPickerProp.ValueKind == JsonValueKind.True));

            if (op.TryGetProperty("view_ids", out var viewIdsProp) && viewIdsProp.ValueKind != JsonValueKind.Null)
            {
                SetParameter(parameters, "ViewIds", NormalizeViewIds(viewIdsProp));
                return;
            }

            var pickerValue = parameters.Element("EnableViewPicker")?.Value.Trim();
            if ((!hasViewId && !hasViewPicker) || pickerValue == "1" ||
                string.Equals(pickerValue, "true", StringComparison.OrdinalIgnoreCase))
                return;

            var effectiveViewId = parameters.Element("ViewId")?.Value;
            SetParameter(parameters, "ViewIds", string.IsNullOrWhiteSpace(effectiveViewId)
                ? ""
                : NormalizeViewId(effectiveViewId).ToUpperInvariant());
        }

        private static string NormalizeViewIds(JsonElement viewIds)
        {
            string[] ids = viewIds.ValueKind switch
            {
                JsonValueKind.Array => viewIds.EnumerateArray().Select(id => id.ValueKind == JsonValueKind.String
                    ? id.GetString()
                    : throw new InvalidOperationException("view_ids must contain GUID strings.")).ToArray(),
                JsonValueKind.String => string.IsNullOrWhiteSpace(viewIds.GetString()) ? [] : viewIds.GetString().Split(','),
                _ => throw new InvalidOperationException("view_ids must be an array of GUID strings or a comma-separated string.")
            };
            return string.Join(",", ids.Select(id => NormalizeViewId(id, "view_ids").ToUpperInvariant()));
        }

        public static string ExecuteMoveSubgrid(XDocument formDoc, JsonElement op)
        {
            var controlId = FormXmlHelpers.GetStringProp(op, "control_id")
                ?? throw new InvalidOperationException("move_subgrid requires 'control_id'.");
            var targetTabName = FormXmlHelpers.GetStringProp(op, "target_tab")
                ?? FormXmlHelpers.GetStringProp(op, "tab")
                ?? throw new InvalidOperationException("move_subgrid requires 'target_tab'.");
            var targetSectionName = FormXmlHelpers.GetStringProp(op, "target_section")
                ?? FormXmlHelpers.GetStringProp(op, "section")
                ?? throw new InvalidOperationException("move_subgrid requires 'target_section'.");
            var position = FormXmlHelpers.GetStringProp(op, "position") ?? "last";

            var control = FindSubgridControl(formDoc, controlId);
            var cell = control.Ancestors("cell").First();
            var oldRow = cell.Parent;

            var targetTab = FormXmlHelpers.FindTab(formDoc, targetTabName);
            if (targetTab == null)
                throw new InvalidOperationException(
                    $"Target tab '{targetTabName}' not found. Available tabs: {string.Join(", ", FormXmlHelpers.GetTabNames(formDoc))}");

            var targetSection = FormXmlHelpers.FindSection(targetTab, targetSectionName);
            if (targetSection == null)
                throw new InvalidOperationException(
                    $"Target section '{targetSectionName}' not found in tab '{targetTabName}'. Available sections: {string.Join(", ", FormXmlHelpers.GetSectionNames(targetTab))}");

            var rowsElement = targetSection.Element("rows");
            if (rowsElement == null)
            {
                rowsElement = new XElement("rows");
                targetSection.Add(rowsElement);
            }

            XElement rowToInsert;
            if (oldRow != null && oldRow.Name == "row" && oldRow.Elements("cell").Count() == 1)
            {
                oldRow.Remove();
                rowToInsert = oldRow;
            }
            else
            {
                cell.Remove();
                rowToInsert = new XElement("row", cell);
            }

            InsertSubgridRow(rowsElement, rowToInsert, position);
            return $"move_subgrid: \"{controlId}\" moved to section \"{targetSectionName}\" in tab \"{targetTabName}\"";
        }

        public static string ExecuteRemoveSubgrid(XDocument formDoc, JsonElement op)
        {
            var controlId = FormXmlHelpers.GetStringProp(op, "control_id")
                ?? throw new InvalidOperationException("remove_subgrid requires 'control_id'.");
            var control = FindSubgridControl(formDoc, controlId);
            var cell = control.Ancestors("cell").First();
            cell.Remove();

            return $"remove_subgrid: \"{controlId}\" removed";
        }

        private static XElement BuildSubgridCell(string label, string controlId, string relationshipName,
            string targetEntity, string viewId, string viewIds, int rowsPerPage, int rowspan, int colspan, bool showLabel,
            bool enableViewPicker, bool enableQuickFind, string autoExpand, string chartGridMode,
            bool? enableChartPicker, string visualizationId, string teamTemplateId)
        {
            var parameters = new XElement("parameters",
                new XElement("TargetEntityType", targetEntity),
                new XElement("ViewId", viewId),
                new XElement("ViewIds", viewIds));

            if (!string.IsNullOrWhiteSpace(relationshipName))
                parameters.Add(new XElement("RelationshipName", relationshipName));

            parameters.Add(
                new XElement("EnableViewPicker", BoolToXml(enableViewPicker)),
                new XElement("EnableQuickFind", BoolToXml(enableQuickFind)),
                new XElement("RecordsPerPage", rowsPerPage.ToString()),
                new XElement("AutoExpand", autoExpand),
                new XElement("ChartGridMode", chartGridMode));

            if (enableChartPicker.HasValue)
                parameters.Add(new XElement("EnableChartPicker", BoolToXml(enableChartPicker.Value)));
            if (!string.IsNullOrWhiteSpace(visualizationId))
                parameters.Add(new XElement("VisualizationId", visualizationId));
            if (!string.IsNullOrWhiteSpace(teamTemplateId))
                parameters.Add(new XElement("TeamTemplateId", teamTemplateId));

            return new XElement("cell",
                new XAttribute("id", FormXmlHelpers.NewGuid()),
                new XAttribute("showlabel", showLabel ? "true" : "false"),
                new XAttribute("locklevel", "0"),
                new XAttribute("rowspan", rowspan.ToString()),
                new XAttribute("colspan", colspan.ToString()),
                new XAttribute("auto", "false"),
                new XElement("labels",
                    new XElement("label",
                        new XAttribute("description", label),
                        new XAttribute("languagecode", "1033"))),
                new XElement("control",
                    new XAttribute("id", controlId),
                    new XAttribute("classid", $"{{{ControlClassId.SUB_GRID}}}"),
                    parameters));
        }

        private static string NormalizeAutoExpand(string value)
        {
            if (string.Equals(value, "Fixed", StringComparison.OrdinalIgnoreCase)) return "Fixed";
            if (string.Equals(value, "Auto", StringComparison.OrdinalIgnoreCase)) return "Auto";
            throw new InvalidOperationException($"Invalid auto_expand '{value}'. Valid: Fixed, Auto.");
        }

        private static string NormalizeChartGridMode(string value)
        {
            if (string.Equals(value, "Grid", StringComparison.OrdinalIgnoreCase)) return "Grid";
            if (string.Equals(value, "Chart", StringComparison.OrdinalIgnoreCase)) return "Chart";
            if (string.Equals(value, "All", StringComparison.OrdinalIgnoreCase)) return "All";
            throw new InvalidOperationException($"Invalid chart_grid_mode '{value}'. Valid: Grid, Chart, All.");
        }

        private string ResolveDefaultViewId(string targetEntity)
        {
            if (_orgService == null)
                throw new InvalidOperationException("view_id is required when no Dataverse service client is available.");

            var query = new QueryExpression("savedquery")
            {
                ColumnSet = new ColumnSet("savedqueryid", "name", "isdefault"),
                TopCount = 1
            };
            query.Criteria.AddCondition("returnedtypecode", ConditionOperator.Equal, targetEntity);
            query.Criteria.AddCondition("querytype", ConditionOperator.Equal, 0);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            query.AddOrder("isdefault", OrderType.Descending);
            query.AddOrder("name", OrderType.Ascending);

            var result = _orgService.RetrieveMultiple(query);
            var view = result.Entities.FirstOrDefault()
                ?? throw new InvalidOperationException($"No active public view found for target_entity '{targetEntity}'. Provide view_id explicitly.");

            return view.Id.ToString();
        }

        private static string NormalizeViewId(string viewId, string parameterName = "view_id")
        {
            var trimmed = viewId?.Trim().Trim('{', '}');
            if (!Guid.TryParse(trimmed, out var parsed))
                throw new InvalidOperationException($"{parameterName} '{viewId}' is not a valid GUID.");

            return $"{{{parsed}}}";
        }

        private static void InsertSubgridRow(XElement rowsElement, XElement row, string position)
        {
            if (position.StartsWith("after:", StringComparison.OrdinalIgnoreCase))
            {
                var target = FindRowByControlOrField(rowsElement, position.Substring(6).Trim());
                if (target != null) target.AddAfterSelf(row);
                else rowsElement.Add(row);
            }
            else if (position.StartsWith("before:", StringComparison.OrdinalIgnoreCase))
            {
                var target = FindRowByControlOrField(rowsElement, position.Substring(7).Trim());
                if (target != null) target.AddBeforeSelf(row);
                else rowsElement.Add(row);
            }
            else if (string.Equals(position, "first", StringComparison.OrdinalIgnoreCase))
            {
                var first = rowsElement.Elements("row").FirstOrDefault();
                if (first != null) first.AddBeforeSelf(row);
                else rowsElement.Add(row);
            }
            else
            {
                rowsElement.Add(row);
            }
        }

        private static XElement FindRowByControlOrField(XElement rowsElement, string id)
        {
            return rowsElement.Elements("row").FirstOrDefault(row =>
                row.Descendants("control").Any(c =>
                    string.Equals(c.Attribute("id")?.Value, id, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(c.Attribute("datafieldname")?.Value, id, StringComparison.OrdinalIgnoreCase)));
        }

        private static XElement FindSubgridControl(XDocument formDoc, string controlId)
        {
            var control = formDoc.Descendants("control").FirstOrDefault(c =>
                string.Equals(c.Attribute("id")?.Value, controlId, StringComparison.OrdinalIgnoreCase));
            if (control == null)
                throw new InvalidOperationException($"Subgrid control_id '{controlId}' not found.");

            return control;
        }

        private static void SetParameter(XElement parameters, string name, string value)
        {
            var el = parameters.Element(name);
            if (el == null)
                parameters.Add(new XElement(name, value));
            else
                el.Value = value;
        }

        private static string BoolToXml(bool value) => value ? "true" : "false";
    }
}
