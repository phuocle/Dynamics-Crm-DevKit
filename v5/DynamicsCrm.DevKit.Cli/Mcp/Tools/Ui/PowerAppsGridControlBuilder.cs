#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui
{
    /// <summary>
    /// Shared builder, option validator, manifest validator, and XML helper for
    /// Microsoft.PowerApps.PowerAppsOneGrid and general dataset PCF grid controls
    /// across all three Model-Driven App grid surfaces (table_grid, view, form subgrid).
    /// </summary>
    internal static class PowerAppsGridControlBuilder
    {
        internal const string PowerAppsOneGridName = "Microsoft.PowerApps.PowerAppsOneGrid";
        internal const string ReadOnlyGridControlId = "{E7A81278-8635-4d9e-8D4D-59480B391C5B}";
        internal const int CustomControlDefaultConfigComponentType = 68;
        internal static readonly int[] DefaultFormFactors = [0, 1, 2];

        internal static readonly string[] SharedGridOptionKeys =
        [
            "custom_control_name",
            "form_factors",
            "enable_dropdown_color",
            "enable_status_icons",
            "enable_type_icons",
            "enable_status_column",
            "enable_editing",
            "disable_child_items_editing",
            "enable_filtering",
            "enable_sorting",
            "enable_grouping",
            "enable_aggregation",
            "enable_column_moving",
            "enable_multiple_selection",
            "enable_range_selection",
            "enable_jump_bar",
            "enable_pagination",
            "navigation_types_allowed",
            "reflow_behavior",
            "show_avatar",
            "show_column_names_for_list_view",
            "enable_banded_rows_for_list_view",
            "number_of_list_columns",
            "show_footer",
            "show_column_headers",
            "date_time_format",
            "date_only_format",
            "grid_customizer_control_full_name",
            "nested_grid",
            "parameters"
        ];

        private static readonly (string PayloadKey, string XmlName)[] YesNoOptions =
        [
            ("enable_dropdown_color", "EnableDropdownColor"),
            ("enable_status_icons", "EnableStatusIcons"),
            ("enable_type_icons", "EnableTypeIcons"),
            ("enable_status_column", "EnableStatusColumn"),
            ("enable_editing", "EnableEditing"),
            ("disable_child_items_editing", "DisableChildItemsEditing"),
            ("enable_filtering", "EnableFiltering"),
            ("enable_sorting", "EnableSorting"),
            ("enable_grouping", "EnableGrouping"),
            ("enable_aggregation", "EnableAggregation"),
            ("enable_column_moving", "EnableColumnMoving"),
            ("enable_multiple_selection", "EnableMultipleSelection"),
            ("enable_range_selection", "EnableRangeSelection"),
            ("enable_pagination", "EnablePagination"),
            ("show_avatar", "ShowAvatar"),
            ("show_column_names_for_list_view", "ShowColumnNamesForListView"),
            ("enable_banded_rows_for_list_view", "EnableBandedRowsForListView"),
            ("show_footer", "ShowFooter"),
            ("show_column_headers", "ShowColumnHeaders")
        ];

        private static readonly (string PayloadKey, string XmlName, string[] AllowedValues)[] EnumOptions =
        [
            ("navigation_types_allowed", "NavigationTypesAllowed", ["all", "primaryOnly", "none"]),
            ("reflow_behavior", "ReflowBehavior", ["Reflow", "GridOnly", "ListOnly"]),
            ("date_time_format", "DateTimeFormat", ["longDate", "shortDate", "shortDateTime", "none"]),
            ("date_only_format", "DateOnlyFormat", ["longDate", "shortDate", "none"])
        ];

        private static readonly string[] JumpBarValues = ["yes", "auto", "no"];

        internal static Func<string, JsonElement?> FromPayload(McpPayload payload) => key =>
        {
            if (!payload.HasKey(key)) return null;
            return payload.GetJsonElement(key) ?? JsonSerializer.SerializeToElement<object?>(null);
        };

        internal static Func<string, JsonElement?> FromJsonElement(JsonElement obj) => key =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var val) ? val : null;

        internal static int[]? ParseFormFactors(McpPayload payload, bool defaultAll) =>
            ParseFormFactors(FromPayload(payload), defaultAll);

        internal static int[]? ParseFormFactors(Func<string, JsonElement?> tryGet, bool defaultAll)
        {
            var el = tryGet("form_factors");
            if (el == null)
                return defaultAll ? [.. DefaultFormFactors] : null;

            if (el.Value.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("payload.form_factors must be an array of integers (0, 1, 2).");

            var list = new List<int>();
            foreach (var item in el.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var ff) || ff is < 0 or > 2)
                    throw new InvalidOperationException("payload.form_factors values must be 0, 1, or 2.");
                if (!list.Contains(ff))
                    list.Add(ff);
            }

            if (list.Count == 0 && defaultAll)
                throw new InvalidOperationException("payload.form_factors cannot be empty.");
            return list.ToArray();
        }

        internal static CustomControlDefinition? TryResolveManifest(IOrganizationService? orgService, string controlName)
        {
            if (orgService == null || string.IsNullOrWhiteSpace(controlName))
                return null;

            var catalog = new CustomControlCatalog(orgService);
            var matches = catalog.Find(controlName, "exact")
                .Where(item => string.Equals(item.Name, controlName, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (matches.Length == 0)
                return null;
            if (matches.Length > 1)
                throw new InvalidOperationException($"Multiple installed controls match PCF '{controlName}'.");

            var component = matches[0];
            if (component.ManifestError != null)
                throw new InvalidOperationException($"Cannot bind PCF '{controlName}': {component.ManifestError}");
            if (!string.Equals(component.Kind, "dataset", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"PCF '{controlName}' is a {component.Kind} component and cannot be bound to a grid.");

            return component;
        }

        internal static List<XElement> BuildParameterElements(
            McpPayload payload,
            CustomControlDefinition? manifest = null) =>
            BuildParameterElements(FromPayload(payload), manifest);

        internal static List<XElement> BuildParameterElements(
            Func<string, JsonElement?> tryGet,
            CustomControlDefinition? manifest = null)
        {
            var elements = new List<XElement>();

            foreach (var (payloadKey, xmlName) in YesNoOptions)
            {
                var el = tryGet(payloadKey);
                if (el == null) continue;
                if (el.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidOperationException($"payload.{payloadKey} must be a JSON Boolean.");
                elements.Add(CreateStaticParam(xmlName, "Enum", el.Value.GetBoolean() ? "yes" : "no"));
            }

            if (tryGet("enable_jump_bar") is { } jumpBarEl)
            {
                string jumpVal;
                if (jumpBarEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    jumpVal = jumpBarEl.GetBoolean() ? "yes" : "no";
                }
                else if (jumpBarEl.ValueKind == JsonValueKind.String)
                {
                    var raw = jumpBarEl.GetString()?.Trim();
                    var matched = JumpBarValues.FirstOrDefault(v => string.Equals(v, raw, StringComparison.OrdinalIgnoreCase));
                    if (matched == null)
                        throw new InvalidOperationException("payload.enable_jump_bar must be a boolean or one of: yes, auto, no.");
                    jumpVal = matched;
                }
                else
                {
                    throw new InvalidOperationException("payload.enable_jump_bar must be a boolean or one of: yes, auto, no.");
                }
                elements.Add(CreateStaticParam("EnableJumpBar", "Enum", jumpVal));
            }

            foreach (var (payloadKey, xmlName, allowed) in EnumOptions)
            {
                var el = tryGet(payloadKey);
                if (el == null) continue;
                if (el.Value.ValueKind != JsonValueKind.String)
                    throw new InvalidOperationException($"payload.{payloadKey} must be one of: {string.Join(", ", allowed)}.");
                var raw = el.Value.GetString()?.Trim();
                var matched = allowed.FirstOrDefault(v => string.Equals(v, raw, StringComparison.OrdinalIgnoreCase));
                if (matched == null)
                    throw new InvalidOperationException($"payload.{payloadKey} must be one of: {string.Join(", ", allowed)}.");
                elements.Add(CreateStaticParam(xmlName, "Enum", matched));
            }

            if (tryGet("number_of_list_columns") is { } listColsEl)
            {
                if (listColsEl.ValueKind != JsonValueKind.Number || !listColsEl.TryGetInt32(out var cols) || cols < 1)
                    throw new InvalidOperationException("payload.number_of_list_columns must be an integer >= 1.");
                elements.Add(CreateStaticParam("NumberOfListColumns", "Whole.None", cols.ToString()));
            }

            if (tryGet("grid_customizer_control_full_name") is { } customizerEl)
            {
                if (customizerEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(customizerEl.GetString()))
                    throw new InvalidOperationException("payload.grid_customizer_control_full_name must be a non-empty string.");
                var val = customizerEl.GetString()!.Trim();
                XmlConvert.VerifyXmlChars(val);
                elements.Add(CreateStaticParam("GridCustomizerControlFullName", "SingleLine.Text", val));
            }

            if (tryGet("nested_grid") is { } nested)
            {
                if (nested.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException("payload.nested_grid must be a JSON object with target_entity, view_id, and relationship_name.");

                var targetEntity = nested.TryGetProperty("target_entity", out var te) && te.ValueKind == JsonValueKind.String ? te.GetString()?.Trim() : null;
                var viewIdRaw = nested.TryGetProperty("view_id", out var vi) && vi.ValueKind == JsonValueKind.String ? vi.GetString()?.Trim() : null;
                var relName = nested.TryGetProperty("relationship_name", out var rn) && rn.ValueKind == JsonValueKind.String ? rn.GetString()?.Trim() : null;
                var parentRef = nested.TryGetProperty("parent_entity_reference", out var pr) && pr.ValueKind == JsonValueKind.String
                    ? pr.GetString()?.Trim()
                    : (nested.TryGetProperty("parent_id", out var pi) && pi.ValueKind == JsonValueKind.String ? pi.GetString()?.Trim() : null);

                if (string.IsNullOrWhiteSpace(targetEntity) || string.IsNullOrWhiteSpace(viewIdRaw) || string.IsNullOrWhiteSpace(relName))
                    throw new InvalidOperationException("payload.nested_grid requires 'target_entity', 'view_id', and 'relationship_name'.");
                if (!Guid.TryParse(viewIdRaw.Trim('{', '}'), out var nestedViewGuid) || nestedViewGuid == Guid.Empty)
                    throw new InvalidOperationException($"payload.nested_grid.view_id '{viewIdRaw}' is not a valid GUID.");

                XmlConvert.VerifyXmlChars(targetEntity);
                XmlConvert.VerifyXmlChars(relName);

                var childItems = new XElement("data-set", new XAttribute("name", "ChildItems"),
                    new XElement("ViewId", nestedViewGuid.ToString("B").ToUpperInvariant()),
                    new XElement("TargetEntityType", targetEntity),
                    new XElement("IsUserView", "false"),
                    new XElement("EnableViewPicker", "false"),
                    new XElement("RelationshipName", relName));
                if (!string.IsNullOrWhiteSpace(parentRef))
                {
                    XmlConvert.VerifyXmlChars(parentRef);
                    childItems.Add(new XElement("ParentId", new XAttribute("type", "Lookup.Simple"), parentRef));
                }
                elements.Add(childItems);
            }

            if (tryGet("parameters") is { } extra)
            {
                if (extra.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException("payload.parameters must be a JSON object.");

                foreach (var prop in extra.EnumerateObject())
                {
                    var rawVal = prop.Value.ValueKind switch
                    {
                        JsonValueKind.String => prop.Value.GetString() ?? "",
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        JsonValueKind.Null => "",
                        _ => prop.Value.ToString()
                    };
                    XmlConvert.VerifyXmlChars(rawVal);

                    if (manifest != null)
                    {
                        var manifestProp = manifest.Properties.FirstOrDefault(p => p.Name == prop.Name)
                            ?? manifest.Properties.FirstOrDefault(p => string.Equals(p.Name, prop.Name, StringComparison.OrdinalIgnoreCase));
                        if (manifestProp == null)
                            throw new InvalidOperationException($"PCF '{manifest.Name}' has no configurable parameter '{prop.Name}'.");

                        var canonicalVal = rawVal;
                        if (manifestProp.Options.Length > 0)
                        {
                            var matchedOpt = manifestProp.Options.FirstOrDefault(o => string.Equals(o, rawVal, StringComparison.OrdinalIgnoreCase));
                            if (matchedOpt == null)
                                throw new InvalidOperationException(
                                    $"Parameter '{manifestProp.Name}' on PCF '{manifest.Name}' must be one of: {string.Join(", ", manifestProp.Options)}.");
                            canonicalVal = matchedOpt;
                        }

                        var xmlType = !string.IsNullOrWhiteSpace(manifestProp.OfType)
                            ? manifestProp.OfType
                            : (manifestProp.Types.FirstOrDefault() ?? "SingleLine.Text");
                        elements.Add(CreateStaticParam(manifestProp.Name, xmlType, canonicalVal));
                    }
                    else
                    {
                        XmlConvert.VerifyNCName(prop.Name);
                        elements.Add(CreateStaticParam(prop.Name, "SingleLine.Text", rawVal));
                    }
                }
            }

            return elements;
        }

        internal static void ApplyControlDescriptionsBinding(
            XElement descriptionsRoot,
            string controlName,
            int[] formFactors,
            List<XElement> newParams,
            bool mergeExisting)
        {
            var desc = descriptionsRoot.Element("controlDescription");
            if (desc == null)
            {
                desc = new XElement("controlDescription");
                descriptionsRoot.Add(desc);
            }

            // Ensure OOB ReadOnly Grid fallback exists first
            if (!desc.Elements("customControl").Any(c => string.Equals(c.Attribute("id")?.Value, ReadOnlyGridControlId, StringComparison.OrdinalIgnoreCase)))
            {
                desc.AddFirst(new XElement("customControl",
                    new XAttribute("id", ReadOnlyGridControlId),
                    new XElement("parameters")));
            }

            foreach (var ff in formFactors)
            {
                var ffStr = ff.ToString();
                var existing = desc.Elements("customControl")
                    .FirstOrDefault(c => c.Attribute("name") != null && c.Attribute("formFactor")?.Value == ffStr);

                if (existing != null && mergeExisting && string.Equals(existing.Attribute("name")?.Value, controlName, StringComparison.OrdinalIgnoreCase))
                {
                    var paramRoot = existing.Element("parameters");
                    if (paramRoot == null)
                    {
                        paramRoot = new XElement("parameters");
                        existing.Add(paramRoot);
                    }
                    EnsurePowerAppsOneGridItemsDataset(paramRoot, controlName);
                    MergeParameters(paramRoot, newParams);
                }
                else
                {
                    existing?.Remove();
                    var paramRoot = new XElement("parameters");
                    foreach (var p in newParams)
                        paramRoot.Add(new XElement(p));
                    EnsurePowerAppsOneGridItemsDataset(paramRoot, controlName);

                    desc.Add(new XElement("customControl",
                        new XAttribute("formFactor", ffStr),
                        new XAttribute("name", controlName),
                        paramRoot));
                }
            }
        }

        private static void EnsurePowerAppsOneGridItemsDataset(XElement paramRoot, string controlName)
        {
            if (!string.Equals(controlName, PowerAppsOneGridName, StringComparison.OrdinalIgnoreCase))
                return;

            if (paramRoot.Elements("data-set").Any(e => string.Equals(e.Attribute("name")?.Value, "Items", StringComparison.OrdinalIgnoreCase)))
                return;

            paramRoot.AddFirst(new XElement("data-set",
                new XAttribute("name", "Items"),
                new XElement("columnsDefaultView")));
        }

        internal static void MergeParameters(XElement paramRoot, IEnumerable<XElement> newParams)
        {
            foreach (var p in newParams)
            {
                if (string.Equals(p.Name.LocalName, "data-set", StringComparison.Ordinal) &&
                    p.Attribute("name")?.Value is { Length: > 0 } dsName)
                {
                    paramRoot.Elements("data-set")
                        .Where(e => string.Equals(e.Attribute("name")?.Value, dsName, StringComparison.OrdinalIgnoreCase))
                        .Remove();
                    paramRoot.Elements()
                        .Where(e => string.Equals(e.Name.LocalName, dsName, StringComparison.OrdinalIgnoreCase))
                        .Remove();
                    paramRoot.Add(new XElement(p));
                }
                else
                {
                    paramRoot.Element(p.Name)?.Remove();
                    paramRoot.Add(new XElement(p));
                }
            }
        }

        internal static (bool Changed, int[] UnboundFactors) UnbindControlDescriptions(
            XElement descriptionsRoot,
            int[]? formFactors,
            bool keepEmptyRoot)
        {
            if (!descriptionsRoot.Descendants("customControl").Any(c => c.Attribute("name") != null))
                return (false, []);

            if (formFactors == null || formFactors.Length == 0)
            {
                if (keepEmptyRoot)
                    descriptionsRoot.RemoveNodes();
                else
                    descriptionsRoot.Remove();
                return (true, [.. DefaultFormFactors]);
            }

            var factorStrings = formFactors.Select(f => f.ToString()).ToHashSet(StringComparer.Ordinal);
            var targets = descriptionsRoot.Descendants("customControl")
                .Where(c => c.Attribute("name") != null && factorStrings.Contains(c.Attribute("formFactor")?.Value ?? ""))
                .ToList();

            if (targets.Count == 0)
                return (false, []);

            foreach (var ctrl in targets)
                ctrl.Remove();

            if (!descriptionsRoot.Descendants("customControl").Any(c => c.Attribute("name") != null))
            {
                if (keepEmptyRoot)
                    descriptionsRoot.RemoveNodes();
                else
                    descriptionsRoot.Remove();
            }

            return (true, formFactors);
        }

        internal static List<object> ExtractCustomControls(string? xml)
        {
            var list = new List<object>();
            if (string.IsNullOrWhiteSpace(xml)) return list;
            try
            {
                var doc = XDocument.Parse(xml);
                foreach (var cc in doc.Descendants("customControl").Where(c => c.Attribute("name") != null))
                {
                    var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var e in cc.Element("parameters")?.Elements() ?? Enumerable.Empty<XElement>())
                    {
                        var key = string.Equals(e.Name.LocalName, "data-set", StringComparison.Ordinal) &&
                            e.Attribute("name")?.Value is { Length: > 0 } dsName
                            ? $"data-set:{dsName}"
                            : e.Name.LocalName;
                        parameters[key] = e.HasElements ? e.ToString(SaveOptions.DisableFormatting) : e.Value;
                    }

                    list.Add(new
                    {
                        name = cc.Attribute("name")?.Value,
                        formFactor = int.TryParse(cc.Attribute("formFactor")?.Value, out var ff) ? ff : (int?)null,
                        parameters
                    });
                }
            }
            catch
            {
                // Ignore malformed XML during inspection
            }
            return list;
        }

        private static XElement CreateStaticParam(string name, string type, string value) =>
            new(name,
                new XAttribute("type", type),
                new XAttribute("static", "true"),
                value);
    }
}
