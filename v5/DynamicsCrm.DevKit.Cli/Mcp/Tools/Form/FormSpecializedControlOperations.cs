#nullable enable
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Form
{
    internal sealed class FormSpecializedControlOperations(IOrganizationService orgService, string? entityName = null)
    {
        private const string QuickViewClassId = "{5C5600E0-1D6E-4205-A272-BE80DA87FD42}";
        private const string TimelineClassId = "{06375649-C143-495E-A496-C962E5B4488E}";
        private const string IFrameClassId = "{FD2A7985-3187-444e-908D-6624B21F69C0}";
        private const string CustomControlHostClassId = "{F9A8A302-114E-466A-B582-6771B2AE0D92}";
        private const string FormComponentControlName = "MscrmControls.ModelForm.ModelFormControl";
        private const string StandardLookupClassId = "{270BD3DB-D9AF-4782-9025-509E298DEC0A}";
        private const string TimerClassId = "{9C5CA0A1-AB4D-4781-BE7E-89DF86AF5F51}";
        private const string KbSearchClassId = "{F093D5E1-76C1-43D9-82A1-493860514454}";

        public string ApplyQuickView(XDocument formDoc, JsonElement op, string verb)
        {
            ValidateVerbAndKeys(verb, op, "manage_quick_view",
                addKeys: ["tab", "section", "control_id", "lookup_field", "related_entity", "quick_form_id", "label", "show_label", "showlabel", "rowspan", "colspan", "visible", "position"],
                updateKeys: ["control_id", "related_entity", "quick_form_id", "label", "show_label", "showlabel", "rowspan", "colspan", "visible"],
                removeKeys: ["control_id"],
                moveKeys: ["control_id", "target_tab", "target_section", "position"]);

            if (verb == "add")
            {
                var section = FindSection(FindTab(formDoc, RequireString(op, "tab")), RequireString(op, "section"));
                var lookupField = RequireString(op, "lookup_field").ToLowerInvariant();
                var relatedEntity = RequireString(op, "related_entity").ToLowerInvariant();
                var quickFormInput = RequireString(op, "quick_form_id");
                var quickFormId = ResolveFormId(relatedEntity, quickFormInput, formType: 6, "Quick View");

                var existingIds = FormXmlHelpers.CollectExistingControlIds(formDoc);
                var controlId = GetOptionalString(op, "control_id") ?? MakeUniqueId($"qv_{lookupField}", existingIds);
                if (existingIds.Contains(controlId))
                    throw new InvalidOperationException($"Quick View control_id '{controlId}' already exists on the form.");

                var label = GetOptionalString(op, "label") ?? controlId;
                var quickFormsXml = $"<QuickFormIds><QuickFormId entityname=\"{relatedEntity}\">{quickFormId:B}</QuickFormId></QuickFormIds>";
                var control = new XElement("control",
                    new XAttribute("id", controlId),
                    new XAttribute("classid", QuickViewClassId),
                    new XAttribute("datafieldname", lookupField),
                    new XAttribute("disabled", "false"),
                    new XElement("parameters",
                        new XElement("QuickForms", quickFormsXml)));

                var cell = BuildCell(control, label, op, defaultShowLabel: false, defaultRowSpan: 4);
                PlaceCell(section, cell, GetOptionalString(op, "position") ?? "last");
                return $"manage_quick_view: add '{controlId}' ({relatedEntity} {quickFormId:D})";
            }

            var controlIdTarget = RequireString(op, "control_id");
            var existingControl = FindControlById(formDoc, controlIdTarget, QuickViewClassId, "Quick View");
            var existingCell = existingControl.Parent!;

            switch (verb)
            {
                case "update":
                    if (op.TryGetProperty("quick_form_id", out _))
                    {
                        var relatedEntity = GetOptionalString(op, "related_entity")?.ToLowerInvariant()
                            ?? ExtractQuickFormEntity(existingControl)
                            ?? throw new InvalidOperationException("Provide 'related_entity' when updating 'quick_form_id'.");
                        var quickFormId = ResolveFormId(relatedEntity, RequireString(op, "quick_form_id"), formType: 6, "Quick View");
                        var parameters = EnsureElement(existingControl, "parameters");
                        SetChildElement(parameters, "QuickForms",
                            $"<QuickFormIds><QuickFormId entityname=\"{relatedEntity}\">{quickFormId:B}</QuickFormId></QuickFormIds>");
                    }
                    PatchCellAttributes(existingCell, op);
                    return $"manage_quick_view: update '{controlIdTarget}'";

                case "move":
                    MoveCell(formDoc, existingCell, op);
                    return $"manage_quick_view: move '{controlIdTarget}'";

                default:
                    DetachCell(existingCell);
                    return $"manage_quick_view: remove '{controlIdTarget}'";
            }
        }

        public string ApplyFormComponent(XDocument formDoc, JsonElement op, string verb)
        {
            ValidateVerbAndKeys(verb, op, "manage_form_component",
                addKeys: ["tab", "section", "control_id", "lookup_field", "related_entity", "related_form_id", "related_forms", "label", "show_label", "showlabel", "rowspan", "colspan", "visible", "form_factors", "position"],
                updateKeys: ["control_id", "related_entity", "related_form_id", "related_forms", "label", "show_label", "showlabel", "rowspan", "colspan", "visible", "form_factors"],
                removeKeys: ["control_id"],
                moveKeys: ["control_id", "target_tab", "target_section", "position"]);

            if (verb == "add")
            {
                var section = FindSection(FindTab(formDoc, RequireString(op, "tab")), RequireString(op, "section"));
                var lookupField = RequireString(op, "lookup_field").ToLowerInvariant();
                var targetForms = ResolveFormComponentTargets(op, existingForms: null);

                var existingIds = FormXmlHelpers.CollectExistingControlIds(formDoc);
                var controlId = GetOptionalString(op, "control_id") ?? MakeUniqueId($"fc_{lookupField}", existingIds);
                if (existingIds.Contains(controlId))
                    throw new InvalidOperationException($"Form Component control_id '{controlId}' already exists on the form.");

                var uniqueId = Guid.NewGuid().ToString("B");
                var label = GetOptionalString(op, "label") ?? controlId;
                var formFactors = ReadFormFactors(op);

                var control = new XElement("control",
                    new XAttribute("id", controlId),
                    new XAttribute("classid", CustomControlHostClassId),
                    new XAttribute("uniqueid", uniqueId),
                    new XAttribute("datafieldname", lookupField),
                    new XAttribute("disabled", "false"));

                var cell = BuildCell(control, label, op, defaultShowLabel: false, defaultRowSpan: 10);
                PlaceCell(section, cell, GetOptionalString(op, "position") ?? "last");

                var lookupControlType = ResolveLookupControlType(lookupField, targetForms, existingType: null);
                UpsertFormComponentDescription(formDoc, uniqueId, lookupField, lookupControlType, targetForms, formFactors);
                var summaryTargets = string.Join(", ", targetForms.Select(t => $"{t.Entity} {t.FormId:D}"));
                return $"manage_form_component: add '{controlId}' ({summaryTargets})";
            }

            var controlIdTarget = RequireString(op, "control_id");
            var existingControl = FindControlById(formDoc, controlIdTarget, CustomControlHostClassId, "Form Component");
            var existingUniqueId = (string?)existingControl.Attribute("uniqueid");
            if (string.IsNullOrWhiteSpace(existingUniqueId) || !IsFormComponentDescription(formDoc, existingUniqueId))
                throw new InvalidOperationException($"Control '{controlIdTarget}' is not a Form Component control.");
            var existingCell = existingControl.Parent!;

            if (verb == "remove")
            {
                DetachCell(existingCell);
                return $"manage_form_component: remove '{controlIdTarget}'";
            }

            if (verb == "move")
            {
                MoveCell(formDoc, existingCell, op);
                return $"manage_form_component: move '{controlIdTarget}'";
            }

            PatchCellAttributes(existingCell, op);
            var existingLookup = (string?)existingControl.Attribute("datafieldname") ?? "";
            if (op.TryGetProperty("related_forms", out _) ||
                op.TryGetProperty("related_form_id", out _) ||
                op.TryGetProperty("related_entity", out _) ||
                op.TryGetProperty("form_factors", out _))
            {
                var currentForms = ExtractFormComponentForms(formDoc, existingUniqueId);
                var targetForms = ResolveFormComponentTargets(op, currentForms);
                var formFactors = op.TryGetProperty("form_factors", out _)
                    ? ReadFormFactors(op)
                    : ExtractFormComponentFactors(formDoc, existingUniqueId);
                var existingValueType = ExtractFormComponentValueType(formDoc, existingUniqueId);
                var lookupControlType = ResolveLookupControlType(existingLookup, targetForms, existingValueType);
                UpsertFormComponentDescription(formDoc, existingUniqueId, existingLookup, lookupControlType, targetForms, formFactors);
            }
            return $"manage_form_component: update '{controlIdTarget}'";
        }

        public List<string> OperationHints { get; } = new();
        public List<string> OperationWarnings { get; } = new();

        public string ApplyTimeline(XDocument formDoc, JsonElement op, string verb)
        {
            ValidateVerbAndKeys(verb, op, "manage_timeline",
                addKeys: ["tab", "section", "control_id", "label", "show_label", "showlabel", "rowspan", "colspan", "visible", "default_tab", "show_activities", "show_notes", "show_posts", "show_persona", "activities", "remove_activities", "record_sources", "custom_connectors", "position"],
                updateKeys: ["control_id", "label", "show_label", "showlabel", "rowspan", "colspan", "visible", "default_tab", "show_activities", "show_notes", "show_posts", "show_persona", "activities", "remove_activities", "record_sources", "custom_connectors"],
                removeKeys: ["control_id"],
                moveKeys: ["control_id", "target_tab", "target_section", "position"]);

            if (verb == "add")
            {
                var existingTimeline = formDoc.Descendants("control")
                    .FirstOrDefault(c => string.Equals((string?)c.Attribute("classid"), TimelineClassId, StringComparison.OrdinalIgnoreCase));
                if (existingTimeline != null)
                    throw new InvalidOperationException(
                        $"A Timeline control ('{(string?)existingTimeline.Attribute("id")}') already exists on this form. Dataverse allows only one Timeline per form.");

                var section = FindSection(FindTab(formDoc, RequireString(op, "tab")), RequireString(op, "section"));
                var controlId = GetOptionalString(op, "control_id") ?? "notescontrol";
                var label = GetOptionalString(op, "label") ?? "Timeline";
                var control = new XElement("control",
                    new XAttribute("id", controlId),
                    new XAttribute("classid", TimelineClassId),
                    new XAttribute("uniqueid", Guid.NewGuid().ToString("B")),
                    new XAttribute("disabled", "false"));

                ApplyTimelineParameters(control, op);
                var cell = BuildCell(control, label, op, defaultShowLabel: false, defaultRowSpan: 15);
                PlaceCell(section, cell, GetOptionalString(op, "position") ?? "last");
                return $"manage_timeline: add '{controlId}'";
            }

            var requestedId = GetOptionalString(op, "control_id");
            var existingControl = requestedId != null
                ? FindControlById(formDoc, requestedId, TimelineClassId, "Timeline")
                : formDoc.Descendants("control").FirstOrDefault(c => string.Equals((string?)c.Attribute("classid"), TimelineClassId, StringComparison.OrdinalIgnoreCase))
                  ?? throw new InvalidOperationException("No Timeline control found on this form.");
            var actualId = (string?)existingControl.Attribute("id") ?? "notescontrol";
            var existingCell = existingControl.Parent!;

            switch (verb)
            {
                case "update":
                    ApplyTimelineParameters(existingControl, op);
                    PatchCellAttributes(existingCell, op);
                    return $"manage_timeline: update '{actualId}'";
                case "move":
                    MoveCell(formDoc, existingCell, op);
                    return $"manage_timeline: move '{actualId}'";
                default:
                    DetachCell(existingCell);
                    return $"manage_timeline: remove '{actualId}'";
            }
        }

        public string ApplyIFrame(XDocument formDoc, JsonElement op, string verb)
        {
            ValidateVerbAndKeys(verb, op, "manage_iframe",
                addKeys: ["tab", "section", "control_id", "url", "label", "show_label", "showlabel", "rowspan", "colspan", "visible", "pass_parameters", "security", "scrolling", "border", "position"],
                updateKeys: ["control_id", "url", "label", "show_label", "showlabel", "rowspan", "colspan", "visible", "pass_parameters", "security", "scrolling", "border"],
                removeKeys: ["control_id"],
                moveKeys: ["control_id", "target_tab", "target_section", "position"]);

            if (verb == "add")
            {
                var section = FindSection(FindTab(formDoc, RequireString(op, "tab")), RequireString(op, "section"));
                var url = RequireString(op, "url");
                ValidateIFrameUrl(url);

                var existingIds = FormXmlHelpers.CollectExistingControlIds(formDoc);
                var rawId = GetOptionalString(op, "control_id");
                var controlId = rawId != null
                    ? (rawId.StartsWith("IFRAME_", StringComparison.OrdinalIgnoreCase) ? rawId : $"IFRAME_{rawId}")
                    : MakeUniqueId("IFRAME_external", existingIds);
                if (existingIds.Contains(controlId))
                    throw new InvalidOperationException($"IFRAME control_id '{controlId}' already exists on the form.");

                var label = GetOptionalString(op, "label") ?? controlId;
                var parameters = new XElement("parameters",
                    new XElement("Url", url),
                    new XElement("PassParameters", GetOptionalBool(op, "pass_parameters") == true ? "true" : "false"),
                    new XElement("Security", GetOptionalBool(op, "security") != false ? "true" : "false"),
                    new XElement("Scrolling", ReadScrolling(op) ?? "auto"),
                    new XElement("Border", GetOptionalBool(op, "border") != false ? "true" : "false"));

                var control = new XElement("control",
                    new XAttribute("id", controlId),
                    new XAttribute("classid", IFrameClassId),
                    new XAttribute("disabled", "false"),
                    parameters);

                var cell = BuildCell(control, label, op, defaultShowLabel: false, defaultRowSpan: 12);
                PlaceCell(section, cell, GetOptionalString(op, "position") ?? "last");
                return $"manage_iframe: add '{controlId}' ({url})";
            }

            var controlIdTarget = RequireString(op, "control_id");
            var existingControl = FindControlById(formDoc, controlIdTarget, IFrameClassId, "IFRAME");
            var existingCell = existingControl.Parent!;

            switch (verb)
            {
                case "update":
                    var parameters = EnsureElement(existingControl, "parameters");
                    if (op.TryGetProperty("url", out _))
                    {
                        var url = RequireString(op, "url");
                        ValidateIFrameUrl(url);
                        SetChildElement(parameters, "Url", url);
                    }
                    if (GetOptionalBool(op, "pass_parameters") is { } passParams)
                        SetChildElement(parameters, "PassParameters", passParams ? "true" : "false");
                    if (GetOptionalBool(op, "security") is { } sec)
                        SetChildElement(parameters, "Security", sec ? "true" : "false");
                    if (ReadScrolling(op) is { } scrolling)
                        SetChildElement(parameters, "Scrolling", scrolling);
                    if (GetOptionalBool(op, "border") is { } border)
                        SetChildElement(parameters, "Border", border ? "true" : "false");
                    PatchCellAttributes(existingCell, op);
                    return $"manage_iframe: update '{controlIdTarget}'";

                case "move":
                    MoveCell(formDoc, existingCell, op);
                    return $"manage_iframe: move '{controlIdTarget}'";

                default:
                    DetachCell(existingCell);
                    return $"manage_iframe: remove '{controlIdTarget}'";
            }
        }

        public string ApplyLookup(XDocument formDoc, JsonElement op, string verb)
        {
            ValidateVerbAndKeys(verb, op, "manage_lookup",
                addKeys: [],
                updateKeys:
                [
                    "control_id", "field", "default_view_id", "available_view_ids",
                    "disable_view_picker", "disable_mru", "disable_quick_find",
                    "filter_relationship_name", "dependent_attribute_name", "dependent_attribute_type",
                    "allow_filter_off", "clear_filter"
                ],
                removeKeys: [],
                moveKeys: null);

            if (verb != "update")
                throw new InvalidOperationException($"Unknown manage_action '{verb}' for manage_lookup. Valid: update.");

            var controlId = GetOptionalString(op, "control_id");
            var field = GetOptionalString(op, "field");
            if (controlId == null && field == null)
                throw new InvalidOperationException("manage_lookup requires 'control_id' or 'field'.");

            var matches = formDoc.Descendants("control").Where(c =>
                (controlId != null && string.Equals((string?)c.Attribute("id"), controlId, StringComparison.OrdinalIgnoreCase)) ||
                (controlId == null && field != null && string.Equals((string?)c.Attribute("datafieldname"), field, StringComparison.OrdinalIgnoreCase))).ToList();
            if (matches.Count == 0)
                throw new InvalidOperationException($"Lookup control '{controlId ?? field}' not found on the form.");
            if (matches.Count > 1)
                throw new InvalidOperationException($"Multiple controls match field '{field}'. Specify 'control_id' to select one.");

            var control = matches[0];
            var parameters = EnsureElement(control, "parameters");

            if (GetOptionalString(op, "default_view_id") is { } defaultView)
            {
                if (!Guid.TryParse(defaultView.Trim('{', '}'), out var gv) || gv == Guid.Empty)
                    throw new InvalidOperationException("default_view_id must be a valid GUID.");
                SetChildElement(parameters, "DefaultViewId", gv.ToString("B").ToUpperInvariant());
            }

            if (op.TryGetProperty("available_view_ids", out var availProp) && availProp.ValueKind != JsonValueKind.Null)
            {
                var viewGuids = new List<string>();
                if (availProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in availProp.EnumerateArray())
                    {
                        var s = item.ValueKind == JsonValueKind.String ? item.GetString()?.Trim().Trim('{', '}') : null;
                        if (!Guid.TryParse(s, out var g) || g == Guid.Empty)
                            throw new InvalidOperationException("available_view_ids must contain valid GUID strings.");
                        viewGuids.Add(g.ToString("B").ToUpperInvariant());
                    }
                }
                else
                    throw new InvalidOperationException("available_view_ids must be an array of GUID strings.");
                SetChildElement(parameters, "AvailableViewIds", string.Join(",", viewGuids));
            }

            if (GetOptionalBool(op, "disable_view_picker") is { } dvp)
                SetChildElement(parameters, "DisableViewPicker", dvp ? "true" : "false");
            if (GetOptionalBool(op, "disable_mru") is { } dmru)
                SetChildElement(parameters, "DisableMru", dmru ? "true" : "false");
            if (GetOptionalBool(op, "disable_quick_find") is { } dqf)
                SetChildElement(parameters, "DisableQuickFind", dqf ? "true" : "false");

            if (GetOptionalBool(op, "clear_filter") == true)
            {
                parameters.Element("FilterRelationshipName")?.Remove();
                parameters.Element("DependentAttributeName")?.Remove();
                parameters.Element("DependentAttributeType")?.Remove();
                parameters.Element("AllowFilterOff")?.Remove();
            }
            else
            {
                if (GetOptionalString(op, "filter_relationship_name") is { } relName)
                    SetChildElement(parameters, "FilterRelationshipName", relName);
                if (GetOptionalString(op, "dependent_attribute_name") is { } depAttr)
                    SetChildElement(parameters, "DependentAttributeName", depAttr);
                if (GetOptionalString(op, "dependent_attribute_type") is { } depType)
                    SetChildElement(parameters, "DependentAttributeType", depType);
                if (GetOptionalBool(op, "allow_filter_off") is { } afo)
                    SetChildElement(parameters, "AllowFilterOff", afo ? "true" : "false");
            }

            return $"manage_lookup: update '{(string?)control.Attribute("id")}'";
        }

        public string ApplyFormProperties(XDocument formDoc, JsonElement op, string verb)
        {
            ValidateVerbAndKeys(verb, op, "manage_form_properties",
                addKeys: [],
                updateKeys: ["header_density", "show_header_flyout", "show_image", "show_navigation_items", "show_navigation_bar", "max_width"],
                removeKeys: [],
                moveKeys: null);

            if (verb != "update")
                throw new InvalidOperationException($"Unknown manage_action '{verb}' for manage_form_properties. Valid: update.");

            var root = formDoc.Root ?? throw new InvalidOperationException("FormXML has no root <form> element.");
            var changed = new List<string>();

            ApplyHeaderDensity(root, op, changed);

            if (GetOptionalBool(op, "show_image") is { } showImage)
            {
                root.Attribute("showimage")?.Remove();
                root.SetAttributeValue("showImage", showImage ? "true" : "false");
                changed.Add($"showImage={showImage}");
            }

            var showNavItems = GetOptionalBool(op, "show_navigation_items");
            var showNavBar = GetOptionalBool(op, "show_navigation_bar");
            if (showNavItems.HasValue && showNavBar.HasValue && showNavItems.Value != showNavBar.Value)
                throw new InvalidOperationException("Specify either 'show_navigation_bar' or 'show_navigation_items', not conflicting values.");
            if ((showNavBar ?? showNavItems) is { } showNav)
            {
                root.Attribute("shownavigationitems")?.Remove();
                root.SetAttributeValue("shownavigationbar", showNav ? "true" : "false");
                changed.Add($"shownavigationbar={showNav}");
            }

            if (op.TryGetProperty("max_width", out var maxWidthProp))
            {
                if (maxWidthProp.ValueKind == JsonValueKind.Null || (maxWidthProp.ValueKind == JsonValueKind.Number && maxWidthProp.TryGetInt32(out var mw0) && mw0 == 0))
                {
                    root.Attribute("maxwidth")?.Remove();
                    root.Attribute("maxWidth")?.Remove();
                    changed.Add("maxWidth=(cleared)");
                }
                else if (maxWidthProp.ValueKind == JsonValueKind.Number && maxWidthProp.TryGetInt32(out var maxWidth))
                {
                    if (maxWidth < 320 || maxWidth > 4000)
                        throw new InvalidOperationException("max_width must be 0 (clear) or between 320 and 4000.");
                    root.Attribute("maxwidth")?.Remove();
                    root.SetAttributeValue("maxWidth", maxWidth);
                    changed.Add($"maxWidth={maxWidth}");
                }
                else
                {
                    throw new InvalidOperationException("max_width must be an integer (0 to clear, or 320–4000) or null.");
                }
            }

            if (changed.Count == 0)
                throw new InvalidOperationException("manage_form_properties requires at least one of: header_density, show_header_flyout, show_image, show_navigation_bar, show_navigation_items, max_width.");

            return $"manage_form_properties: update ({string.Join(", ", changed)})";
        }

        internal static bool ApplyHeaderDensity(XElement root, JsonElement op, List<string> changed)
        {
            var density = GetOptionalString(op, "header_density");
            var showFlyout = GetOptionalBool(op, "show_header_flyout");

            if (density != null && showFlyout.HasValue)
                throw new InvalidOperationException("Specify either 'header_density' or 'show_header_flyout', not both.");

            string? normalized = null;
            if (density != null)
            {
                normalized = density.Trim() switch
                {
                    var d when d.Equals("HighWithControls", StringComparison.OrdinalIgnoreCase) => "HighWithControls",
                    var d when d.Equals("HighReadOnlyValues", StringComparison.OrdinalIgnoreCase) => "HighReadOnlyValues",
                    var d when d.Equals("HighReadOnly", StringComparison.OrdinalIgnoreCase) => "HighReadOnlyValues",
                    var d when d.Equals("Low", StringComparison.OrdinalIgnoreCase) => "Low",
                    _ => throw new InvalidOperationException("header_density must be 'HighReadOnlyValues', 'HighWithControls', or 'Low'.")
                };
            }
            else if (showFlyout.HasValue)
            {
                normalized = showFlyout.Value ? "HighWithControls" : "HighReadOnlyValues";
            }

            if (normalized == null)
                return false;

            root.SetAttributeValue("headerdensity", normalized);
            changed?.Add($"headerdensity={normalized}");
            return true;
        }

        public string ApplySpacer(XDocument formDoc, JsonElement op, string verb)
        {
            ValidateVerbAndKeys(verb, op, "manage_spacer",
                addKeys: ["tab", "section", "cell_id", "colspan", "rowspan", "position"],
                updateKeys: [],
                removeKeys: ["tab", "section", "cell_id"],
                moveKeys: null);

            if (verb == "add")
            {
                var section = FindSection(FindTab(formDoc, RequireString(op, "tab")), RequireString(op, "section"));
                var colSpan = GetOptionalInt(op, "colspan") ?? 1;
                var rowSpan = GetOptionalInt(op, "rowspan") ?? 1;
                if (colSpan < 1 || rowSpan < 1)
                    throw new InvalidOperationException("colspan and rowspan must be positive integers.");

                var cellId = GetOptionalString(op, "cell_id") ?? Guid.NewGuid().ToString("B");
                var spacerCell = new XElement("cell",
                    new XAttribute("id", cellId),
                    new XAttribute("showlabel", "false"),
                    new XAttribute("colspan", colSpan),
                    new XAttribute("rowspan", rowSpan),
                    new XElement("labels",
                        new XElement("label",
                            new XAttribute("description", ""),
                            new XAttribute("languagecode", "1033"))));

                PlaceCell(section, spacerCell, GetOptionalString(op, "position") ?? "last");
                return $"manage_spacer: add '{cellId}'";
            }

            if (verb == "remove")
            {
                var cellId = GetOptionalString(op, "cell_id");
                XElement? spacer = null;
                if (cellId != null)
                {
                    spacer = formDoc.Descendants("cell").FirstOrDefault(c =>
                        c.Element("control") == null &&
                        string.Equals((string?)c.Attribute("id"), cellId, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    var section = FindSection(FindTab(formDoc, RequireString(op, "tab")), RequireString(op, "section"));
                    spacer = section.Descendants("cell").LastOrDefault(c => c.Element("control") == null);
                }
                if (spacer == null)
                    throw new InvalidOperationException($"Spacer cell '{cellId ?? "(last in section)"}' not found.");
                var removedId = (string?)spacer.Attribute("id") ?? "";
                DetachCell(spacer);
                return $"manage_spacer: remove '{removedId}'";
            }

            throw new InvalidOperationException($"Unknown manage_action '{verb}' for manage_spacer. Valid: add, remove, delete.");
        }

        public string ApplyTimer(XDocument formDoc, JsonElement op, string verb)
        {
            ValidateVerbAndKeys(verb, op, "manage_timer",
                addKeys:
                [
                    "tab", "section", "control_id", "label", "show_label", "showlabel", "rowspan", "colspan", "visible", "position",
                    "failure_time_field", "success_condition_name", "success_condition_value",
                    "failure_condition_name", "failure_condition_value", "warning_condition_name", "warning_condition_value",
                    "cancel_condition_name", "cancel_condition_value", "pause_condition_name", "pause_condition_value"
                ],
                updateKeys:
                [
                    "control_id", "label", "show_label", "showlabel", "rowspan", "colspan", "visible",
                    "failure_time_field", "success_condition_name", "success_condition_value",
                    "failure_condition_name", "failure_condition_value", "warning_condition_name", "warning_condition_value",
                    "cancel_condition_name", "cancel_condition_value", "pause_condition_name", "pause_condition_value"
                ],
                removeKeys: ["control_id"],
                moveKeys: ["control_id", "target_tab", "target_section", "position"]);

            if (verb == "add")
            {
                var section = FindSection(FindTab(formDoc, RequireString(op, "tab")), RequireString(op, "section"));
                var failureTimeField = RequireString(op, "failure_time_field").ToLowerInvariant();
                var existingIds = FormXmlHelpers.CollectExistingControlIds(formDoc);
                var controlId = GetOptionalString(op, "control_id") ?? MakeUniqueId("SLA_Timer", existingIds);
                if (existingIds.Contains(controlId))
                    throw new InvalidOperationException($"Timer control_id '{controlId}' already exists on the form.");

                var label = GetOptionalString(op, "label") ?? "SLA Timer";
                var control = new XElement("control",
                    new XAttribute("id", controlId),
                    new XAttribute("classid", TimerClassId),
                    new XAttribute("disabled", "false"));
                var parameters = EnsureElement(control, "parameters");
                SetChildElement(parameters, "FailureTimeField", failureTimeField);
                ApplyTimerParameters(parameters, op);

                var cell = BuildCell(control, label, op, defaultShowLabel: true, defaultRowSpan: 2);
                PlaceCell(section, cell, GetOptionalString(op, "position") ?? "last");
                return $"manage_timer: add '{controlId}' ({failureTimeField})";
            }

            var targetId = RequireString(op, "control_id");
            var existingControl = FindControlById(formDoc, targetId, TimerClassId, "Timer");
            var existingCell = existingControl.Parent!;

            switch (verb)
            {
                case "update":
                    var parameters = EnsureElement(existingControl, "parameters");
                    if (GetOptionalString(op, "failure_time_field") is { } ftf)
                        SetChildElement(parameters, "FailureTimeField", ftf.ToLowerInvariant());
                    ApplyTimerParameters(parameters, op);
                    PatchCellAttributes(existingCell, op);
                    return $"manage_timer: update '{targetId}'";
                case "move":
                    MoveCell(formDoc, existingCell, op);
                    return $"manage_timer: move '{targetId}'";
                default:
                    DetachCell(existingCell);
                    return $"manage_timer: remove '{targetId}'";
            }
        }

        public string ApplyKbSearch(XDocument formDoc, JsonElement op, string verb)
        {
            ValidateVerbAndKeys(verb, op, "manage_kb_search",
                addKeys:
                [
                    "tab", "section", "control_id", "label", "show_label", "showlabel", "rowspan", "colspan", "visible", "position",
                    "search_for_auto_suggestions_using", "auto_suggestion_source", "filter_results",
                    "allow_changing_filters_on_search", "show_contextual_actions", "number_of_results"
                ],
                updateKeys:
                [
                    "control_id", "label", "show_label", "showlabel", "rowspan", "colspan", "visible",
                    "search_for_auto_suggestions_using", "auto_suggestion_source", "filter_results",
                    "allow_changing_filters_on_search", "show_contextual_actions", "number_of_results"
                ],
                removeKeys: ["control_id"],
                moveKeys: ["control_id", "target_tab", "target_section", "position"]);

            if (verb == "add")
            {
                var section = FindSection(FindTab(formDoc, RequireString(op, "tab")), RequireString(op, "section"));
                var existingIds = FormXmlHelpers.CollectExistingControlIds(formDoc);
                var controlId = GetOptionalString(op, "control_id") ?? MakeUniqueId("kbsearch", existingIds);
                if (existingIds.Contains(controlId))
                    throw new InvalidOperationException($"Knowledge Base Search control_id '{controlId}' already exists on the form.");

                var label = GetOptionalString(op, "label") ?? "Knowledge Base Search";
                var control = new XElement("control",
                    new XAttribute("id", controlId),
                    new XAttribute("classid", KbSearchClassId),
                    new XAttribute("disabled", "false"));
                var parameters = EnsureElement(control, "parameters");
                ApplyKbSearchParameters(parameters, op);

                var cell = BuildCell(control, label, op, defaultShowLabel: false, defaultRowSpan: 10);
                PlaceCell(section, cell, GetOptionalString(op, "position") ?? "last");
                return $"manage_kb_search: add '{controlId}'";
            }

            var targetId = RequireString(op, "control_id");
            var existingControl = FindControlById(formDoc, targetId, KbSearchClassId, "Knowledge Base Search");
            var existingCell = existingControl.Parent!;

            switch (verb)
            {
                case "update":
                    ApplyKbSearchParameters(EnsureElement(existingControl, "parameters"), op);
                    PatchCellAttributes(existingCell, op);
                    return $"manage_kb_search: update '{targetId}'";
                case "move":
                    MoveCell(formDoc, existingCell, op);
                    return $"manage_kb_search: move '{targetId}'";
                default:
                    DetachCell(existingCell);
                    return $"manage_kb_search: remove '{targetId}'";
            }
        }

        private static void ApplyTimerParameters(XElement parameters, JsonElement op)
        {
            (string Key, string Xml)[] map =
            [
                ("success_condition_name", "SuccessConditionName"),
                ("success_condition_value", "SuccessConditionValue"),
                ("failure_condition_name", "FailureConditionName"),
                ("failure_condition_value", "FailureConditionValue"),
                ("warning_condition_name", "WarningConditionName"),
                ("warning_condition_value", "WarningConditionValue"),
                ("cancel_condition_name", "CancelConditionName"),
                ("cancel_condition_value", "CancelConditionValue"),
                ("pause_condition_name", "PauseConditionName"),
                ("pause_condition_value", "PauseConditionValue")
            ];
            foreach (var (key, xml) in map)
            {
                if (!op.TryGetProperty(key, out var prop) || prop.ValueKind == JsonValueKind.Null) continue;
                var val = prop.ValueKind == JsonValueKind.String ? prop.GetString()?.Trim() : prop.GetRawText();
                if (!string.IsNullOrWhiteSpace(val))
                    SetChildElement(parameters, xml, val);
            }
        }

        private static void ApplyKbSearchParameters(XElement parameters, JsonElement op)
        {
            if (GetOptionalString(op, "search_for_auto_suggestions_using") is { } suggest)
                SetChildElement(parameters, "SearchForAutoSuggestionsUsing", suggest);
            if (GetOptionalInt(op, "auto_suggestion_source") is { } source)
                SetChildElement(parameters, "AutoSuggestionSource", source.ToString());
            if (GetOptionalInt(op, "filter_results") is { } filter)
                SetChildElement(parameters, "FilterResults", filter.ToString());
            if (GetOptionalBool(op, "allow_changing_filters_on_search") is { } allow)
                SetChildElement(parameters, "AllowChangingFiltersOnSearch", allow ? "true" : "false");
            if (GetOptionalInt(op, "show_contextual_actions") is { } actions)
                SetChildElement(parameters, "ShowContextualActions", actions.ToString());
            if (GetOptionalInt(op, "number_of_results") is { } count)
            {
                if (count < 1 || count > 50) throw new InvalidOperationException("number_of_results must be between 1 and 50.");
                SetChildElement(parameters, "NumberOfResults", count.ToString());
            }
            if (!parameters.HasElements)
                parameters.Remove();
        }

        private Guid ResolveFormId(string relatedEntity, string input, int formType, string formKind)
        {
            var trimmed = input.Trim().Trim('{', '}');
            if (Guid.TryParse(trimmed, out var parsed) && parsed != Guid.Empty)
                return parsed;

            var query = new QueryExpression("systemform")
            {
                ColumnSet = new ColumnSet("formid", "name"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("objecttypecode", ConditionOperator.Equal, relatedEntity),
                        new ConditionExpression("type", ConditionOperator.Equal, formType),
                        new ConditionExpression("name", ConditionOperator.Equal, input.Trim())
                    }
                }
            };
            var matches = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            if (matches.Count == 1)
                return matches[0].Id;
            if (matches.Count > 1)
                throw new InvalidOperationException($"Multiple {formKind} forms named '{input.Trim()}' found on '{relatedEntity}'. Pass the exact form GUID.");
            throw new InvalidOperationException($"{formKind} form '{input.Trim()}' was not found on '{relatedEntity}'.");
        }

        private IReadOnlyList<(string Entity, Guid FormId)> ResolveFormComponentTargets(
            JsonElement op, List<(string Entity, Guid FormId)>? existingForms)
        {
            var hasRelatedForms = op.TryGetProperty("related_forms", out var relatedFormsProp) && relatedFormsProp.ValueKind != JsonValueKind.Null;
            var hasSingleEntity = op.TryGetProperty("related_entity", out var entityProp) && entityProp.ValueKind != JsonValueKind.Null;
            var hasSingleFormId = op.TryGetProperty("related_form_id", out var formIdProp) && formIdProp.ValueKind != JsonValueKind.Null;

            if (hasRelatedForms && (hasSingleEntity || hasSingleFormId))
                throw new InvalidOperationException("Specify either 'related_forms' or 'related_entity'/'related_form_id', not both.");

            if (hasRelatedForms)
            {
                if (relatedFormsProp.ValueKind != JsonValueKind.Array || relatedFormsProp.GetArrayLength() == 0)
                    throw new InvalidOperationException("'related_forms' must be a non-empty array of { \"entity\", \"form_id\" } objects.");

                var resolved = new List<(string Entity, Guid FormId)>();
                foreach (var item in relatedFormsProp.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                        throw new InvalidOperationException("Each entry in 'related_forms' must be an object with 'entity' and 'form_id'.");
                    var entity = RequireString(item, "entity").ToLowerInvariant();
                    var formInput = RequireString(item, "form_id");
                    var formId = ResolveFormId(entity, formInput, formType: 2, "Main");
                    resolved.Add((entity, formId));
                }
                return resolved;
            }

            if (existingForms == null)
            {
                var relatedEntity = RequireString(op, "related_entity").ToLowerInvariant();
                var relatedFormId = ResolveFormId(relatedEntity, RequireString(op, "related_form_id"), formType: 2, "Main");
                return [(relatedEntity, relatedFormId)];
            }

            if (hasSingleFormId)
            {
                var relatedEntity = GetOptionalString(op, "related_entity")?.ToLowerInvariant()
                    ?? (existingForms.Count == 1 ? existingForms[0].Entity : null)
                    ?? throw new InvalidOperationException("Provide 'related_entity' when updating 'related_form_id'.");
                var relatedFormId = ResolveFormId(relatedEntity, RequireString(op, "related_form_id"), formType: 2, "Main");
                return [(relatedEntity, relatedFormId)];
            }

            if (hasSingleEntity)
                throw new InvalidOperationException("Provide 'related_form_id' when changing 'related_entity'.");

            if (existingForms.Count == 0)
                throw new InvalidOperationException("Provide 'related_form_id' or 'related_forms' to update the Form Component binding.");

            return existingForms;
        }

        private string ResolveLookupControlType(string lookupField, IReadOnlyList<(string Entity, Guid FormId)> relatedForms, string? existingType)
        {
            if (!string.IsNullOrWhiteSpace(entityName) && !string.IsNullOrWhiteSpace(lookupField))
            {
                try
                {
                    var response = (RetrieveAttributeResponse)orgService.Execute(new RetrieveAttributeRequest
                    {
                        EntityLogicalName = entityName,
                        LogicalName = lookupField,
                        RetrieveAsIfPublished = true
                    });
                    switch (response.AttributeMetadata?.AttributeType)
                    {
                        case AttributeTypeCode.Customer:
                            return "Lookup.Customer";
                        case AttributeTypeCode.Owner:
                            return "Lookup.Owner";
                        case AttributeTypeCode.PartyList:
                            return "Lookup.PartyList";
                        case AttributeTypeCode.Lookup:
                            return string.Equals(lookupField, "regardingobjectid", StringComparison.OrdinalIgnoreCase)
                                ? "Lookup.Regarding"
                                : "Lookup.Simple";
                    }
                }
                catch
                {
                    // Fall back when running against minimal unit-test fakes or without attribute metadata access.
                }
            }

            if (!string.IsNullOrWhiteSpace(existingType))
                return existingType;
            if (string.Equals(lookupField, "ownerid", StringComparison.OrdinalIgnoreCase))
                return "Lookup.Owner";
            if (string.Equals(lookupField, "regardingobjectid", StringComparison.OrdinalIgnoreCase))
                return "Lookup.Regarding";
            if (relatedForms.Count > 1 || string.Equals(lookupField, "customerid", StringComparison.OrdinalIgnoreCase))
                return "Lookup.Customer";
            return "Lookup.Simple";
        }

        private static void UpsertFormComponentDescription(XDocument formDoc, string uniqueId, string lookupField,
            string lookupControlType, IReadOnlyList<(string Entity, Guid FormId)> relatedForms, int[] formFactors)
        {
            var root = formDoc.Root!;
            var descriptions = root.Element("controlDescriptions");
            if (descriptions == null)
            {
                descriptions = new XElement("controlDescriptions");
                root.Add(descriptions);
            }

            descriptions.Elements("controlDescription")
                .Where(e => string.Equals((string?)e.Attribute("forControl"), uniqueId, StringComparison.OrdinalIgnoreCase))
                .Remove();

            var quickFormsXml = new XElement("QuickForms",
                new XElement("QuickFormIds",
                    relatedForms.Select(f => new XElement("QuickFormId",
                        new XAttribute("entityname", f.Entity),
                        f.FormId.ToString("D"))))).ToString(SaveOptions.DisableFormatting);

            var desc = new XElement("controlDescription", new XAttribute("forControl", uniqueId));
            desc.Add(new XElement("customControl",
                new XAttribute("id", StandardLookupClassId),
                new XElement("parameters", new XElement("datafieldname", lookupField))));

            foreach (var factor in new[] { 0, 1, 2 })
            {
                if (formFactors.Contains(factor))
                {
                    desc.Add(new XElement("customControl",
                        new XAttribute("formFactor", factor),
                        new XAttribute("name", FormComponentControlName),
                        new XElement("parameters",
                            new XElement("value",
                                new XAttribute("type", lookupControlType),
                                lookupField),
                            new XElement("QuickForms",
                                new XAttribute("type", "SingleLine.Text"),
                                new XAttribute("static", "true"),
                                quickFormsXml))));
                }
                else
                {
                    desc.Add(new XElement("customControl",
                        new XAttribute("formFactor", factor),
                        new XAttribute("id", StandardLookupClassId),
                        new XElement("parameters", new XElement("datafieldname", lookupField))));
                }
            }
            descriptions.Add(desc);
        }

        private void ApplyTimelineParameters(XElement control, JsonElement op)
        {
            var parameters = EnsureElement(control, "parameters");
            if (GetOptionalString(op, "default_tab") is { } tab)
            {
                var normalized = tab.Trim();
                if (!normalized.Equals("Activities", StringComparison.OrdinalIgnoreCase) &&
                    !normalized.Equals("Notes", StringComparison.OrdinalIgnoreCase) &&
                    !normalized.Equals("Posts", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("default_tab must be 'Activities', 'Notes', or 'Posts'.");
                SetChildElement(parameters, "DefaultTabId", normalized + "Tab");
            }

            if (op.TryGetProperty("show_persona", out var personaElem))
            {
                if (personaElem.ValueKind == JsonValueKind.Null)
                {
                    parameters.Element("UClientShowPersona")?.Remove();
                }
                else if (personaElem.ValueKind == JsonValueKind.String)
                {
                    var normalizedPersona = (personaElem.GetString() ?? string.Empty).Trim().ToLowerInvariant();
                    if (normalizedPersona.Length == 0)
                    {
                        parameters.Element("UClientShowPersona")?.Remove();
                    }
                    else if (normalizedPersona is "default" or "show" or "hide")
                    {
                        SetChildElement(parameters, "UClientShowPersona", normalizedPersona);
                    }
                    else
                    {
                        throw new InvalidOperationException("show_persona must be 'default', 'show', or 'hide'.");
                    }
                }
                else
                {
                    throw new InvalidOperationException("show_persona must be 'default', 'show', 'hide', or null.");
                }
            }

            // Remove any legacy XSD-invalid ShowActivities / ShowNotes elements if present.
            parameters.Element("ShowActivities")?.Remove();
            parameters.Element("ShowNotes")?.Remove();

            var showAct = GetOptionalBool(op, "show_activities");
            var showNotes = GetOptionalBool(op, "show_notes");
            var showPosts = GetOptionalBool(op, "show_posts");
            if (showAct.HasValue || showNotes.HasValue || showPosts.HasValue)
            {
                var modules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var existingModules = parameters.Element("UClientModules")?.Value;
                if (!string.IsNullOrWhiteSpace(existingModules))
                {
                    foreach (var m in existingModules.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        modules.Add(m);
                }
                else
                {
                    var anyExplicitTrue = showAct == true || showNotes == true || showPosts == true;
                    if (!anyExplicitTrue)
                    {
                        // Caller only passed false flags (e.g. show_posts: false) without an existing UClientModules;
                        // start from all three default UCI Timeline modules and remove disabled ones.
                        modules.Add("Activities");
                        modules.Add("Notes");
                        modules.Add("Posts");
                    }
                }

                static void ApplyFlag(HashSet<string> set, string name, bool? flag)
                {
                    if (flag == true) set.Add(name);
                    else if (flag == false) set.Remove(name);
                }

                ApplyFlag(modules, "Activities", showAct);
                ApplyFlag(modules, "Notes", showNotes);
                ApplyFlag(modules, "Posts", showPosts);

                var ordered = new List<string>(3);
                if (modules.Contains("Activities")) ordered.Add("Activities");
                if (modules.Contains("Notes")) ordered.Add("Notes");
                if (modules.Contains("Posts")) ordered.Add("Posts");
                foreach (var extra in modules)
                {
                    if (!extra.Equals("Activities", StringComparison.OrdinalIgnoreCase) &&
                        !extra.Equals("Notes", StringComparison.OrdinalIgnoreCase) &&
                        !extra.Equals("Posts", StringComparison.OrdinalIgnoreCase))
                        ordered.Add(extra);
                }

                var modulesValue = string.Join(",", ordered);
                SetChildElement(parameters, "UClientModules", modulesValue);

                if (ordered.Count == 0)
                {
                    OperationWarnings.Add(
                        "Empty <UClientModules> detected (all Timeline modules disabled). Dataverse UCI treats empty <UClientModules> as unset and silently falls back to default 'Activities,Notes,Posts' (re-showing Notes). " +
                        "Proven best practice to show ONLY a custom connector without Notes or duplicate native activities: keep show_activities=true (<UClientModules>Activities</UClientModules>) and set activities=\"fax\" (unused OOB activity with 0 records).");
                }
            }

            if (op.TryGetProperty("activities", out var activitiesElem))
            {
                if (activitiesElem.ValueKind == JsonValueKind.Null)
                {
                    parameters.Element("UClientActivities")?.Remove();
                    parameters.Element("UClientActivityCardMap")?.Remove();
                }
                else
                {
                    var csv = ReadStringOrCsvArray(activitiesElem, "activities");
                    if (string.IsNullOrWhiteSpace(csv))
                    {
                        SetChildElement(parameters, "UClientActivities", string.Empty);
                        parameters.Element("UClientActivityCardMap")?.Remove();
                    }
                    else
                    {
                        SetChildElement(parameters, "UClientActivities", csv);
                    }
                }
            }

            if (op.TryGetProperty("remove_activities", out var removeActivitiesElem))
            {
                var toRemoveCsv = ReadStringOrCsvArray(removeActivitiesElem, "remove_activities");
                if (!string.IsNullOrWhiteSpace(toRemoveCsv))
                {
                    var removeSet = new HashSet<string>(
                        toRemoveCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                        StringComparer.OrdinalIgnoreCase);

                    var existingActivities = parameters.Element("UClientActivities")?.Value;
                    if (!string.IsNullOrWhiteSpace(existingActivities))
                    {
                        var remaining = existingActivities
                            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .Where(a => !removeSet.Contains(a))
                            .ToArray();
                        SetChildElement(parameters, "UClientActivities", string.Join(",", remaining));
                    }

                    var cardMapElem = parameters.Element("UClientActivityCardMap");
                    if (cardMapElem != null && !string.IsNullOrWhiteSpace(cardMapElem.Value))
                    {
                        var remainingCards = cardMapElem.Value
                            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .Where(entry =>
                            {
                                var colonIdx = entry.IndexOf(':');
                                var entityName = colonIdx > 0 ? entry.Substring(0, colonIdx).Trim() : entry.Trim();
                                return !removeSet.Contains(entityName);
                            })
                            .ToArray();
                        if (remainingCards.Length == 0)
                            cardMapElem.Remove();
                        else
                            cardMapElem.Value = string.Join(",", remainingCards);
                    }
                }
            }

            var hasCustomConnectorConfig = false;
            if (op.TryGetProperty("record_sources", out var recordSourcesElem))
            {
                var json = ReadStringOrJsonPayload(recordSourcesElem, "record_sources");
                if (string.IsNullOrWhiteSpace(json))
                {
                    parameters.Element("UClientRecordSourcesJSON")?.Remove();
                }
                else
                {
                    ValidateRecordSourcesJson(json);
                    SetChildElement(parameters, "UClientRecordSourcesJSON", json);
                    hasCustomConnectorConfig = true;
                }
            }

            if (op.TryGetProperty("custom_connectors", out var connectorsElem))
            {
                var value = ReadCustomConnectorsValue(connectorsElem);
                if (string.IsNullOrWhiteSpace(value))
                {
                    parameters.Element("UClientCustomConnectors")?.Remove();
                }
                else
                {
                    SetChildElement(parameters, "UClientCustomConnectors", value);
                    hasCustomConnectorConfig = true;
                }
            }

            if (hasCustomConnectorConfig)
            {
                const string modernizationHint =
                    "Verify/enable msdyn_TimelineModernization = true (\"Enable a modern Timeline control experience\") on the target Model-Driven App via " +
                    "manage_ui(resource=\"app\", action=\"set_setting\", name=\"<app_unique_name>\", payload={\"setting_name\": \"msdyn_TimelineModernization\", \"value\": true}); " +
                    "without this app setting enabled, modern Timeline / custom connectors may not render as expected.";
                if (!OperationHints.Contains(modernizationHint))
                    OperationHints.Add(modernizationHint);
            }

            var hasAnyCustomConnectorOnControl =
                !string.IsNullOrWhiteSpace(parameters.Element("UClientRecordSourcesJSON")?.Value) ||
                !string.IsNullOrWhiteSpace(parameters.Element("UClientCustomConnectors")?.Value);
            var currentModules = parameters.Element("UClientModules")?.Value;
            var activitiesModuleEnabled = string.IsNullOrWhiteSpace(currentModules) ||
                currentModules.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Any(m => m.Equals("Activities", StringComparison.OrdinalIgnoreCase));
            var activitiesElemAfter = parameters.Element("UClientActivities");
            var leftActivitiesEmpty = activitiesElemAfter != null && string.IsNullOrWhiteSpace(activitiesElemAfter.Value);

            if (hasAnyCustomConnectorOnControl && activitiesModuleEnabled && leftActivitiesEmpty)
            {
                const string emptyActivitiesHint =
                    "Empty <UClientActivities> causes Dataverse UCI Modern Timeline to fall back to ALL native activity tables enabled, re-showing native OOB cards and causing duplicate cards alongside Custom Connectors. " +
                    "Proven best practice to show ONLY Custom Connector cards without Notes or duplicate native activities: keep show_activities=true (<UClientModules>Activities</UClientModules>) and set activities=\"fax\" (unused OOB activity with 0 records).";
                if (!OperationHints.Contains(emptyActivitiesHint))
                    OperationHints.Add(emptyActivitiesHint);
            }

            if (!parameters.HasElements)
                parameters.Remove();
        }

        private void ValidateRecordSourcesJson(string json)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(json);
            }
            catch (JsonException)
            {
                return;
            }

            using (doc)
            {
                JsonElement items;
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    items = doc.RootElement;
                }
                else if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    JsonElement found = default;
                    var hasArray = false;
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        if (prop.Name.Equals("recordSources", StringComparison.OrdinalIgnoreCase) &&
                            prop.Value.ValueKind == JsonValueKind.Array)
                        {
                            found = prop.Value;
                            hasArray = true;
                            break;
                        }
                    }
                    if (!hasArray) return;
                    items = found;
                }
                else
                {
                    return;
                }

                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;

                    string? invalidKey = null;
                    string? configPathValue = null;
                    var hasConfigurationPath = false;

                    foreach (var prop in item.EnumerateObject())
                    {
                        if (prop.Name.Equals("configurationPath", StringComparison.OrdinalIgnoreCase))
                        {
                            hasConfigurationPath = true;
                            if (prop.Value.ValueKind == JsonValueKind.String)
                                configPathValue = prop.Value.GetString()?.Trim();
                        }
                        else if (prop.Name.Equals("config", StringComparison.OrdinalIgnoreCase) ||
                                 prop.Name.Equals("configPath", StringComparison.OrdinalIgnoreCase))
                        {
                            invalidKey = prop.Name;
                        }
                    }

                    if (invalidKey != null && !hasConfigurationPath)
                    {
                        throw new InvalidOperationException(
                            $"Invalid recordSources key '{invalidKey}'. Dataverse UCI silently ignores '{invalidKey}' and passes undefined to init(context, config). Use \"configurationPath\" (e.g., \"/WebResources/<prefix>_/js/<connector>_<entity>.config.js\").");
                    }

                    if (!string.IsNullOrEmpty(configPathValue) &&
                        !configPathValue.StartsWith("/WebResources/", StringComparison.OrdinalIgnoreCase))
                    {
                        var prefixHint =
                            $"recordSources.configurationPath ('{configPathValue}') does not start with '/WebResources/'. " +
                            "Prefix configurationPath with '/WebResources/' (e.g., '/WebResources/<prefix>_/js/<connector>_<entity>.config.js') to avoid a 404 when Dataverse UCI fetches the config JSON.";
                        if (!OperationHints.Contains(prefixHint))
                            OperationHints.Add(prefixHint);
                    }
                }
            }
        }

        private static string? ReadStringOrCsvArray(JsonElement elem, string key)
        {
            switch (elem.ValueKind)
            {
                case JsonValueKind.Null:
                    return null;
                case JsonValueKind.String:
                    var parts = (elem.GetString() ?? string.Empty)
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    return parts.Length == 0 ? null : string.Join(",", parts);
                case JsonValueKind.Array:
                    var list = new List<string>();
                    foreach (var item in elem.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String)
                            throw new InvalidOperationException($"{key} array items must be strings.");
                        var s = item.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(s)) list.Add(s);
                    }
                    return list.Count == 0 ? null : string.Join(",", list);
                default:
                    throw new InvalidOperationException($"{key} must be a comma-separated string, an array of strings, or null.");
            }
        }

        private static string? ReadStringOrJsonPayload(JsonElement elem, string key)
        {
            return elem.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => string.IsNullOrWhiteSpace(elem.GetString()) ? null : elem.GetString()!.Trim(),
                JsonValueKind.Object or JsonValueKind.Array => elem.GetRawText(),
                _ => throw new InvalidOperationException($"{key} must be a JSON string, object, array, or null.")
            };
        }

        private static string? ReadCustomConnectorsValue(JsonElement elem)
        {
            switch (elem.ValueKind)
            {
                case JsonValueKind.Null:
                    return null;
                case JsonValueKind.String:
                    return string.IsNullOrWhiteSpace(elem.GetString()) ? null : elem.GetString()!.Trim();
                case JsonValueKind.Object:
                    return elem.GetRawText();
                case JsonValueKind.Array:
                    if (elem.GetArrayLength() == 0) return null;
                    var allStrings = elem.EnumerateArray().All(i => i.ValueKind == JsonValueKind.String);
                    if (allStrings)
                    {
                        var names = elem.EnumerateArray()
                            .Select(i => i.GetString()?.Trim())
                            .Where(s => !string.IsNullOrEmpty(s))
                            .ToArray();
                        return names.Length == 0 ? null : string.Join(",", names);
                    }
                    return elem.GetRawText();
                default:
                    throw new InvalidOperationException("custom_connectors must be a string, array, object, or null.");
            }
        }

        private static int[] ReadFormFactors(JsonElement op)
        {
            if (!op.TryGetProperty("form_factors", out var elem))
                return [0, 1, 2];
            if (elem.ValueKind != JsonValueKind.Array || elem.GetArrayLength() == 0)
                throw new InvalidOperationException("form_factors must be a non-empty array containing 0 (Phone), 1 (Tablet), and/or 2 (Web).");
            var list = new List<int>();
            foreach (var item in elem.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var v) || v is < 0 or > 2)
                    throw new InvalidOperationException("form_factors values must be 0 (Phone), 1 (Tablet), or 2 (Web).");
                if (!list.Contains(v)) list.Add(v);
            }
            return list.ToArray();
        }

        private static void ValidateIFrameUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new InvalidOperationException($"Invalid IFRAME url '{url}'. Provide an absolute http:// or https:// URL.");
        }

        private static string? ReadScrolling(JsonElement op)
        {
            var val = GetOptionalString(op, "scrolling");
            if (val == null) return null;
            var lower = val.ToLowerInvariant();
            if (lower is not ("auto" or "yes" or "no"))
                throw new InvalidOperationException("scrolling must be 'auto', 'yes', or 'no'.");
            return lower;
        }

        private static XElement BuildCell(XElement control, string label, JsonElement op, bool defaultShowLabel, int defaultRowSpan)
        {
            var showLabel = GetOptionalBool(op, "show_label") ?? GetOptionalBool(op, "showlabel") ?? defaultShowLabel;
            var rowSpan = GetOptionalInt(op, "rowspan") ?? defaultRowSpan;
            var colSpan = GetOptionalInt(op, "colspan") ?? 1;
            var visible = GetOptionalBool(op, "visible") ?? true;
            if (rowSpan < 1 || colSpan < 1)
                throw new InvalidOperationException("rowspan and colspan must be positive integers.");

            var cell = new XElement("cell",
                new XAttribute("id", Guid.NewGuid().ToString("B")),
                new XAttribute("showlabel", showLabel ? "true" : "false"),
                new XAttribute("colspan", colSpan),
                new XAttribute("rowspan", rowSpan),
                new XAttribute("visible", visible ? "true" : "false"),
                new XElement("labels",
                    new XElement("label",
                        new XAttribute("description", label),
                        new XAttribute("languagecode", "1033"))),
                control);
            return cell;
        }

        private static void PatchCellAttributes(XElement cell, JsonElement op)
        {
            if (GetOptionalString(op, "label") is { } label)
            {
                var labels = EnsureElement(cell, "labels");
                var lbl = labels.Elements("label").FirstOrDefault(l => (string?)l.Attribute("languagecode") == "1033")
                    ?? labels.Elements("label").FirstOrDefault();
                if (lbl == null)
                    labels.Add(new XElement("label", new XAttribute("description", label), new XAttribute("languagecode", "1033")));
                else
                    lbl.SetAttributeValue("description", label);
            }
            if ((GetOptionalBool(op, "show_label") ?? GetOptionalBool(op, "showlabel")) is { } showLabel)
                cell.SetAttributeValue("showlabel", showLabel ? "true" : "false");
            if (GetOptionalInt(op, "rowspan") is { } rowSpan)
            {
                if (rowSpan < 1) throw new InvalidOperationException("rowspan must be a positive integer.");
                cell.SetAttributeValue("rowspan", rowSpan);
            }
            if (GetOptionalInt(op, "colspan") is { } colSpan)
            {
                if (colSpan < 1) throw new InvalidOperationException("colspan must be a positive integer.");
                cell.SetAttributeValue("colspan", colSpan);
            }
            if (GetOptionalBool(op, "visible") is { } visible)
                cell.SetAttributeValue("visible", visible ? "true" : "false");
        }

        private static void MoveCell(XDocument formDoc, XElement cell, JsonElement op)
        {
            var sourceSection = cell.Ancestors("section").First();
            var sourceTab = sourceSection.Ancestors("tab").First();
            var targetTabName = GetOptionalString(op, "target_tab");
            var targetSectionName = GetOptionalString(op, "target_section");
            var targetTab = targetTabName == null ? sourceTab : FindTab(formDoc, targetTabName);
            var targetSection = targetSectionName == null && targetTab == sourceTab
                ? sourceSection
                : FindSection(targetTab, targetSectionName ?? (string?)sourceSection.Attribute("name")
                    ?? throw new InvalidOperationException("Provide 'target_section' when moving to another tab."));
            DetachCell(cell);
            PlaceCell(targetSection, cell, GetOptionalString(op, "position") ?? "last");
        }

        private static void PlaceCell(XElement section, XElement cell, string position)
        {
            var rows = EnsureElement(section, "rows");
            var newRow = new XElement("row", cell);
            var normalized = position.Trim();
            if (normalized.Equals("first", StringComparison.OrdinalIgnoreCase))
            {
                rows.AddFirst(newRow);
                return;
            }
            if (normalized.Equals("last", StringComparison.OrdinalIgnoreCase))
            {
                rows.Add(newRow);
                return;
            }
            if (normalized.StartsWith("before:", StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith("after:", StringComparison.OrdinalIgnoreCase))
            {
                var isBefore = normalized.StartsWith("before:", StringComparison.OrdinalIgnoreCase);
                var anchorId = normalized[(isBefore ? 7 : 6)..].Trim();
                var anchorRow = rows.Elements("row").FirstOrDefault(r =>
                    r.Elements("cell").Elements("control").Any(c =>
                        string.Equals((string?)c.Attribute("id"), anchorId, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals((string?)c.Attribute("datafieldname"), anchorId, StringComparison.OrdinalIgnoreCase)));
                if (anchorRow == null)
                    throw new InvalidOperationException($"Position anchor '{anchorId}' not found in target section.");
                if (isBefore) anchorRow.AddBeforeSelf(newRow);
                else anchorRow.AddAfterSelf(newRow);
                return;
            }
            throw new InvalidOperationException($"Invalid position '{position}'. Valid: 'first', 'last', 'before:<id>', 'after:<id>'.");
        }

        private static void DetachCell(XElement cell)
        {
            var row = cell.Parent;
            cell.Remove();
            if (row != null && !row.Elements("cell").Any())
                row.Remove();
        }

        private static XElement FindTab(XDocument formDoc, string nameOrLabel)
        {
            var tab = formDoc.Descendants("tab").FirstOrDefault(t =>
                string.Equals((string?)t.Attribute("name"), nameOrLabel, StringComparison.OrdinalIgnoreCase) ||
                t.Element("labels")?.Elements("label").Any(l =>
                    string.Equals((string?)l.Attribute("description"), nameOrLabel, StringComparison.OrdinalIgnoreCase)) == true);
            return tab ?? throw new InvalidOperationException($"Tab '{nameOrLabel}' not found on the form.");
        }

        private static XElement FindSection(XElement tab, string nameOrLabel)
        {
            var section = tab.Descendants("section").FirstOrDefault(s =>
                string.Equals((string?)s.Attribute("name"), nameOrLabel, StringComparison.OrdinalIgnoreCase) ||
                s.Element("labels")?.Elements("label").Any(l =>
                    string.Equals((string?)l.Attribute("description"), nameOrLabel, StringComparison.OrdinalIgnoreCase)) == true);
            return section ?? throw new InvalidOperationException($"Section '{nameOrLabel}' not found in tab '{(string?)tab.Attribute("name")}'.");
        }

        private static XElement FindControlById(XDocument formDoc, string controlId, string expectedClassId, string kind)
        {
            var control = formDoc.Descendants("control").FirstOrDefault(c =>
                string.Equals((string?)c.Attribute("id"), controlId, StringComparison.OrdinalIgnoreCase));
            if (control == null)
                throw new InvalidOperationException($"{kind} control '{controlId}' not found on the form.");
            if (!string.Equals((string?)control.Attribute("classid"), expectedClassId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Control '{controlId}' is not a {kind} control.");
            return control;
        }

        private static string? ExtractQuickFormEntity(XElement control)
        {
            var xml = control.Element("parameters")?.Element("QuickForms")?.Value;
            if (string.IsNullOrWhiteSpace(xml)) return null;
            try { return (string?)XDocument.Parse(xml).Descendants("QuickFormId").FirstOrDefault()?.Attribute("entityname"); }
            catch { return null; }
        }

        private static bool IsFormComponentDescription(XDocument formDoc, string uniqueId)
        {
            var desc = formDoc.Root?.Element("controlDescriptions")?.Elements("controlDescription")
                .FirstOrDefault(d => string.Equals((string?)d.Attribute("forControl"), uniqueId, StringComparison.OrdinalIgnoreCase));
            return desc?.Elements("customControl").Any(cc =>
                string.Equals((string?)cc.Attribute("name"), FormComponentControlName, StringComparison.OrdinalIgnoreCase)) == true;
        }

        private static List<(string Entity, Guid FormId)> ExtractFormComponentForms(XDocument formDoc, string uniqueId)
        {
            var result = new List<(string Entity, Guid FormId)>();
            var desc = formDoc.Root?.Element("controlDescriptions")?.Elements("controlDescription")
                .FirstOrDefault(d => string.Equals((string?)d.Attribute("forControl"), uniqueId, StringComparison.OrdinalIgnoreCase));
            var xml = desc?.Elements("customControl")
                .Where(cc => string.Equals((string?)cc.Attribute("name"), FormComponentControlName, StringComparison.OrdinalIgnoreCase))
                .Select(cc => cc.Element("parameters")?.Element("QuickForms")?.Value)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))
                ?? desc?.Descendants("QuickForms").FirstOrDefault()?.Value;
            if (string.IsNullOrWhiteSpace(xml)) return result;
            try
            {
                foreach (var el in XDocument.Parse(xml).Descendants("QuickFormId"))
                {
                    var entity = ((string?)el.Attribute("entityname"))?.Trim().ToLowerInvariant();
                    var raw = el.Value.Trim().Trim('{', '}');
                    if (!string.IsNullOrWhiteSpace(entity) && Guid.TryParse(raw, out var g) && g != Guid.Empty)
                        result.Add((entity, g));
                }
            }
            catch { /* ignore malformed XML */ }
            return result;
        }

        private static int[] ExtractFormComponentFactors(XDocument formDoc, string uniqueId)
        {
            var desc = formDoc.Root?.Element("controlDescriptions")?.Elements("controlDescription")
                .FirstOrDefault(d => string.Equals((string?)d.Attribute("forControl"), uniqueId, StringComparison.OrdinalIgnoreCase));
            if (desc == null) return [0, 1, 2];

            var factors = desc.Elements("customControl")
                .Where(cc => string.Equals((string?)cc.Attribute("name"), FormComponentControlName, StringComparison.OrdinalIgnoreCase))
                .Select(cc => int.TryParse((string?)cc.Attribute("formFactor"), out var f) && f is >= 0 and <= 2 ? f : -1)
                .Where(f => f >= 0)
                .Distinct()
                .ToArray();
            return factors.Length > 0 ? factors : [0, 1, 2];
        }

        private static string? ExtractFormComponentValueType(XDocument formDoc, string uniqueId)
        {
            var desc = formDoc.Root?.Element("controlDescriptions")?.Elements("controlDescription")
                .FirstOrDefault(d => string.Equals((string?)d.Attribute("forControl"), uniqueId, StringComparison.OrdinalIgnoreCase));
            var type = desc?.Elements("customControl")
                .Where(cc => string.Equals((string?)cc.Attribute("name"), FormComponentControlName, StringComparison.OrdinalIgnoreCase))
                .Select(cc => (string?)cc.Element("parameters")?.Element("value")?.Attribute("type"))
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            return string.IsNullOrWhiteSpace(type) ? null : type.Trim();
        }

        private static void ValidateVerbAndKeys(string verb, JsonElement op, string family,
            string[] addKeys, string[] updateKeys, string[] removeKeys, string[]? moveKeys)
        {
            var validVerbs = moveKeys == null ? "add, update, remove, delete" : "add, update, remove, delete, move";
            var keys = verb switch
            {
                "add" => addKeys,
                "update" => updateKeys,
                "remove" => removeKeys,
                "move" when moveKeys != null => moveKeys,
                _ => throw new InvalidOperationException($"Unknown manage_action '{verb}' for {family}. Valid: {validVerbs}.")
            };
            var allowed = new[] { "action", "manage_action" }.Concat(keys).ToHashSet(StringComparer.Ordinal);
            foreach (var prop in op.EnumerateObject())
                if (!allowed.Contains(prop.Name))
                    throw new InvalidOperationException($"Unsupported key '{prop.Name}' for {family} {verb}. Valid keys: {string.Join(", ", allowed.Order())}.");
        }

        private static string MakeUniqueId(string baseId, HashSet<string> existing)
        {
            if (!existing.Contains(baseId)) return baseId;
            for (var i = 1; i < 1000; i++)
            {
                var candidate = $"{baseId}_{i}";
                if (!existing.Contains(candidate)) return candidate;
            }
            return $"{baseId}_{Guid.NewGuid():N}"[..32];
        }

        private static XElement EnsureElement(XElement parent, string name)
        {
            var el = parent.Element(name);
            if (el == null)
            {
                el = new XElement(name);
                parent.Add(el);
            }
            return el;
        }

        private static void SetChildElement(XElement parent, string name, string value)
        {
            var el = parent.Element(name);
            if (el == null) parent.Add(new XElement(name, value));
            else el.Value = value;
        }

        private static string RequireString(JsonElement op, string key)
        {
            var val = GetOptionalString(op, key);
            if (string.IsNullOrWhiteSpace(val))
                throw new InvalidOperationException($"Missing required string field '{key}'.");
            return val;
        }

        private static string? GetOptionalString(JsonElement op, string key)
        {
            if (!op.TryGetProperty(key, out var prop) || prop.ValueKind == JsonValueKind.Null) return null;
            if (prop.ValueKind != JsonValueKind.String)
                throw new InvalidOperationException($"Field '{key}' must be a string.");
            var s = prop.GetString()?.Trim();
            return string.IsNullOrEmpty(s) ? null : s;
        }

        private static bool? GetOptionalBool(JsonElement op, string key)
        {
            if (!op.TryGetProperty(key, out var prop) || prop.ValueKind == JsonValueKind.Null) return null;
            if (prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidOperationException($"Field '{key}' must be a boolean.");
            return prop.GetBoolean();
        }

        private static int? GetOptionalInt(JsonElement op, string key)
        {
            if (!op.TryGetProperty(key, out var prop) || prop.ValueKind == JsonValueKind.Null) return null;
            if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out var v))
                throw new InvalidOperationException($"Field '{key}' must be an integer.");
            return v;
        }
    }
}
