using DynamicsCrm.DevKit.Cli.Mcp.Tools.Command;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon
{
    internal sealed class RibbonFlyoutOperations
    {
        private readonly IRibbonValidation _validation;
        private readonly int _lcid;

        public RibbonFlyoutOperations(IRibbonValidation validation, int lcid)
        {
            _validation = validation;
            _lcid = lcid;
        }

        public (string error, string hint, string summary) ExecuteAddSplitButton(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var surface = RibbonXmlHelpers.GetJsonString(op, "surface");
            var label = RibbonXmlHelpers.GetJsonString(op, "label");
            var library = RibbonXmlHelpers.GetJsonString(op, "library");
            var function = RibbonXmlHelpers.GetJsonString(op, "function");
            var enableLibrary = RibbonXmlHelpers.GetJsonString(op, "enable_library");
            var enableFunction = RibbonXmlHelpers.GetJsonString(op, "enable_function");

            var (mainMeta, mainMetaErr, mainMetaHint) = ReadRulesAndTranslations(op, entityName, scopePrefix: null);
            if (mainMetaErr != null) return (mainMetaErr, mainMetaHint, null);

            if (string.IsNullOrWhiteSpace(surface))
                return ("add_split_button requires 'surface' (form, main_grid, or sub_grid).",
                        "Add \"surface\":\"form\" (valid: form, main_grid, sub_grid).", null);
            if (string.IsNullOrWhiteSpace(label))
                return ("add_split_button requires 'label' (button display text).",
                        "Add \"label\":\"<split button display text>\".", null);
            if (string.IsNullOrWhiteSpace(library))
                return ("add_split_button requires 'library' (main button JS web resource).",
                        "Add \"library\":\"<web resource JS file>\". Use manage_assets(resource='webresource', action='list') to find valid names.", null);
            if (string.IsNullOrWhiteSpace(function))
                return ("add_split_button requires 'function' (main button JS function name).",
                        "Add \"function\":\"<JavaScript function name>\" defined in the library.", null);

            var hasMainEnableLib = !string.IsNullOrWhiteSpace(enableLibrary);
            var hasMainEnableFn = !string.IsNullOrWhiteSpace(enableFunction);
            if (!hasMainEnableLib && (!mainMeta.HasStructuredOrPlatformRules || hasMainEnableFn))
                return ("add_split_button requires 'enable_library' (main button enable JS web resource).",
                        "Add \"enable_library\":\"<web resource JS file>\" for the enable rule. Use manage_assets(resource='webresource', action='list') to find valid names.", null);
            if (!hasMainEnableFn && (!mainMeta.HasStructuredOrPlatformRules || hasMainEnableLib))
                return ("add_split_button requires 'enable_function' (main button enable JS function name).",
                        "Add \"enable_function\":\"<JavaScript function name>\" for the enable rule.", null);

            surface = surface.Trim().ToLowerInvariant();
            if (!RibbonXmlHelpers.SurfaceLocationMap.ContainsKey(surface))
                return ($"Invalid surface '{surface}'.", "Valid: form, main_grid, sub_grid.", null);

            if (!op.TryGetProperty("items", out var itemsProp) || itemsProp.ValueKind != JsonValueKind.Array)
                return ("add_split_button requires 'items' array with at least 1 item.",
                        "Add \"items\":[{\"label\":...,\"library\":...,\"function\":...,\"enable_library\":...,\"enable_function\":...}] with at least 1 item.", null);

            var items = itemsProp.EnumerateArray().ToList();
            if (items.Count == 0)
                return ("add_split_button requires 'items' array with at least 1 item.",
                        "Add \"items\":[{\"label\":...,\"library\":...,\"function\":...,\"enable_library\":...,\"enable_function\":...}] with at least 1 item.", null);

            var libErr = _validation.ValidateWebResourceExists(library);
            if (libErr != null) return (libErr, "Use manage_assets(resource='webresource', action='list') to find valid JS web resource names.", null);
            if (hasMainEnableLib)
            {
                var enLibErr = _validation.ValidateWebResourceExists(enableLibrary);
                if (enLibErr != null) return (enLibErr, "Use manage_assets(resource='webresource', action='list') to find valid JS web resource names.", null);
            }
            var (dependencies, dependencyError, dependencyHint) = RibbonJavaScript.ReadDependencies(op, _validation);
            if (dependencyError != null) return (dependencyError, dependencyHint, null);

            var dependenciesByItemSlug = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            var itemMetaBySlug = new Dictionary<string, ParsedRulesAndTranslations>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                var itemLabel = RibbonXmlHelpers.GetJsonString(item, "label");
                var itemLib = RibbonXmlHelpers.GetJsonString(item, "library");
                var itemFunc = RibbonXmlHelpers.GetJsonString(item, "function");
                var itemEnLib = RibbonXmlHelpers.GetJsonString(item, "enable_library");
                var itemEnFunc = RibbonXmlHelpers.GetJsonString(item, "enable_function");

                if (string.IsNullOrWhiteSpace(itemLabel))
                    return ("Each item requires 'label'.",
                            "Add \"label\":\"<item display text>\" to every item.", null);

                var (itemMeta, itemMetaErr, itemMetaHint) = ReadRulesAndTranslations(item, entityName, $"Item '{itemLabel}'");
                if (itemMetaErr != null) return (itemMetaErr, itemMetaHint, null);

                if (string.IsNullOrWhiteSpace(itemLib))
                    return ($"Item '{itemLabel}' requires 'library'.",
                            "Add \"library\":\"<web resource JS file>\" to the item. Use manage_assets(resource='webresource', action='list') to find valid names.", null);
                if (string.IsNullOrWhiteSpace(itemFunc))
                    return ($"Item '{itemLabel}' requires 'function'.",
                            "Add \"function\":\"<JavaScript function name>\" to the item.", null);

                var hasItemEnLib = !string.IsNullOrWhiteSpace(itemEnLib);
                var hasItemEnFn = !string.IsNullOrWhiteSpace(itemEnFunc);
                if (!hasItemEnLib && (!itemMeta.HasStructuredOrPlatformRules || hasItemEnFn))
                    return ($"Item '{itemLabel}' requires 'enable_library'.",
                            "Add \"enable_library\":\"<web resource JS file>\" to the item. Use manage_assets(resource='webresource', action='list') to find valid names.", null);
                if (!hasItemEnFn && (!itemMeta.HasStructuredOrPlatformRules || hasItemEnLib))
                    return ($"Item '{itemLabel}' requires 'enable_function'.",
                            "Add \"enable_function\":\"<JavaScript function name>\" to the item.", null);

                var itemLibErr2 = _validation.ValidateWebResourceExists(itemLib);
                if (itemLibErr2 != null) return (itemLibErr2, "Use manage_assets(resource='webresource', action='list') to find valid JS web resource names.", null);
                if (hasItemEnLib)
                {
                    var itemEnLibErr2 = _validation.ValidateWebResourceExists(itemEnLib);
                    if (itemEnLibErr2 != null) return (itemEnLibErr2, "Use manage_assets(resource='webresource', action='list') to find valid JS web resource names.", null);
                }

                var itemImage = RibbonXmlHelpers.GetJsonString(item, "modern_image");
                if (!string.IsNullOrWhiteSpace(itemImage))
                {
                    var imgErr = _validation.ValidateWebResourceExists(itemImage);
                    if (imgErr != null) return (imgErr, "Use manage_assets(resource='webresource', action='list') to find valid image web resources (e.g. svg).", null);
                }

                var (itemDependencies, itemDependencyError, itemDependencyHint) = RibbonJavaScript.ReadDependencies(item, _validation);
                if (itemDependencyError != null) return ($"Item '{itemLabel}': {itemDependencyError}", itemDependencyHint, null);
                var itemSlug = RibbonXmlHelpers.GenerateSlug(itemLabel);
                if (!dependenciesByItemSlug.TryAdd(itemSlug, itemDependencies))
                    return ($"Duplicate item slug '{itemSlug}' — two items resolve to the same ID.", "Use different labels.", null);
                itemMetaBySlug[itemSlug] = itemMeta;
            }

            var modernImage = RibbonXmlHelpers.GetJsonString(op, "modern_image");
            var tooltipTitle = RibbonXmlHelpers.GetJsonString(op, "tooltip_title");
            var tooltipDesc = RibbonXmlHelpers.GetJsonString(op, "tooltip_description");
            var sequence = RibbonXmlHelpers.GetJsonInt(op, "sequence", 85);

            if (!string.IsNullOrWhiteSpace(modernImage))
            {
                var imgErr = _validation.ValidateWebResourceExists(modernImage);
                if (imgErr != null) return (imgErr, "Use manage_assets(resource='webresource', action='list') to find valid image web resources (e.g. svg).", null);
            }

            var idScope = RibbonXmlHelpers.ResolveIdScope(entityName);
            var slug = RibbonXmlHelpers.GenerateSlug(label);
            var surfaceSuffix = surface == "form" ? "Form" : surface == "main_grid" ? "HomepageGrid" : "SubGrid";
            var customActionId = $"devkit.{idScope}.{slug}.{surfaceSuffix}.CustomAction";
            var splitButtonId = $"devkit.{idScope}.{slug}.{surfaceSuffix}.SplitButton";
            var mainCommandId = $"devkit.{idScope}.{slug}.{surfaceSuffix}.Command";
            var mainEnRuleId = $"devkit.{idScope}.{slug}.{surfaceSuffix}.EnableRule";
            var menuId = $"devkit.{idScope}.{slug}.{surfaceSuffix}.SplitButton.Menu";
            var menuSectionId = $"devkit.{idScope}.{slug}.{surfaceSuffix}.MenuSection";
            var controlsId = $"devkit.{idScope}.{slug}.{surfaceSuffix}.MenuSection.Controls";
            string selectionEnableRuleId = null;

            var location = RibbonXmlHelpers.ResolveLocation(entityName, surface, op);
            var templateAlias = RibbonXmlHelpers.ResolveTemplateAlias(op);

            RibbonXmlHelpers.RemoveCustomActionByInnerElementId(ribbonDoc.Root, splitButtonId);
            RibbonXmlHelpers.RemoveById(ribbonDoc.Root, "CommandDefinitions", "CommandDefinition", mainCommandId);
            var ruleDefsClean = ribbonDoc.Root.Element("RuleDefinitions");
            if (ruleDefsClean != null)
            {
                RibbonXmlHelpers.RemoveByIdInChild(ruleDefsClean, "EnableRules", "EnableRule", mainEnRuleId);
                if (selectionEnableRuleId != null)
                    RibbonXmlHelpers.RemoveByIdInChild(ruleDefsClean, "EnableRules", "EnableRule", selectionEnableRuleId);
            }

            foreach (var item in items)
            {
                var itemSlug = RibbonXmlHelpers.GenerateSlug(RibbonXmlHelpers.GetJsonString(item, "label"));
                var itemCommandId = $"devkit.{idScope}.{slug}.{surfaceSuffix}.{itemSlug}.Command";
                var itemEnRuleId = $"devkit.{idScope}.{slug}.{surfaceSuffix}.{itemSlug}.EnableRule";
                RibbonXmlHelpers.RemoveById(ribbonDoc.Root, "CommandDefinitions", "CommandDefinition", itemCommandId);
                if (ruleDefsClean != null)
                    RibbonXmlHelpers.RemoveByIdInChild(ruleDefsClean, "EnableRules", "EnableRule", itemEnRuleId);
            }

            var (mainClickParams, mainEnableParams, mainParamErr, mainParamHint) = RibbonJavaScript.ReadClickAndEnableParameters(op, surface);
            if (mainParamErr != null) return (mainParamErr, mainParamHint, null);

            var itemParamsBySlug = new Dictionary<string, (List<CommandParameterSpec> click, List<CommandParameterSpec> enable)>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                var itemSlug = RibbonXmlHelpers.GenerateSlug(RibbonXmlHelpers.GetJsonString(item, "label"));
                var (ic, ie, ipErr, ipHint) = RibbonJavaScript.ReadClickAndEnableParameters(item, surface);
                if (ipErr != null) return (ipErr, ipHint, null);
                itemParamsBySlug[itemSlug] = (ic, ie);
            }

            var customActionsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "CustomActions");
            var controlsEl = new XElement("Controls", new XAttribute("Id", controlsId));
            var autoSeq = 10;

            foreach (var item in items)
            {
                var itemLabel = RibbonXmlHelpers.GetJsonString(item, "label");
                var itemSlug = RibbonXmlHelpers.GenerateSlug(itemLabel);
                var itemBtnId = $"devkit.{idScope}.{slug}.{surfaceSuffix}.{itemSlug}.Button";
                var itemCmdId = $"devkit.{idScope}.{slug}.{surfaceSuffix}.{itemSlug}.Command";
                var itemSeq = RibbonXmlHelpers.GetJsonInt(item, "sequence", autoSeq);
                var itemImage = RibbonXmlHelpers.GetJsonString(item, "modern_image");

                var btnEl = new XElement("Button",
                    new XAttribute("Alt", $"$LocLabels:{itemBtnId}.Alt"),
                    new XAttribute("Command", itemCmdId),
                    new XAttribute("Id", itemBtnId),
                    new XAttribute("LabelText", $"$LocLabels:{itemBtnId}.LabelText"),
                    new XAttribute("Sequence", itemSeq));

                var itemTooltipTitle = RibbonXmlHelpers.GetJsonString(item, "tooltip_title");
                var itemTooltipDesc = RibbonXmlHelpers.GetJsonString(item, "tooltip_description");
                var itemMeta = itemMetaBySlug[itemSlug];
                if (!string.IsNullOrWhiteSpace(itemTooltipTitle) || (itemMeta.TooltipTitleTranslations?.Count > 0))
                    btnEl.Add(new XAttribute("ToolTipTitle", $"$LocLabels:{itemBtnId}.ToolTipTitle"));
                if (!string.IsNullOrWhiteSpace(itemTooltipDesc) || (itemMeta.TooltipDescriptionTranslations?.Count > 0))
                    btnEl.Add(new XAttribute("ToolTipDescription", $"$LocLabels:{itemBtnId}.ToolTipDescription"));

                if (!string.IsNullOrWhiteSpace(itemImage))
                {
                    btnEl.Add(new XAttribute("Image16by16", $"$webresource:{itemImage}"));
                    btnEl.Add(new XAttribute("Image32by32", $"$webresource:{itemImage}"));
                    btnEl.Add(new XAttribute("ModernImage", $"$webresource:{itemImage}"));
                }

                controlsEl.Add(btnEl);
                autoSeq += 10;
            }

            var menuSectionEl = new XElement("MenuSection",
                new XAttribute("Id", menuSectionId),
                new XAttribute("Sequence", "10"),
                new XAttribute("DisplayMode", "Menu16"),
                controlsEl);

            var menuEl = new XElement("Menu",
                new XAttribute("Id", menuId),
                menuSectionEl);

            var splitButtonEl = new XElement("SplitButton",
                new XAttribute("Alt", $"$LocLabels:{splitButtonId}.Alt"),
                new XAttribute("Command", mainCommandId),
                new XAttribute("Id", splitButtonId),
                new XAttribute("LabelText", $"$LocLabels:{splitButtonId}.LabelText"),
                new XAttribute("PopulateOnlyOnce", "true"),
                new XAttribute("Sequence", sequence),
                new XAttribute("TemplateAlias", templateAlias));

            if (!string.IsNullOrWhiteSpace(tooltipTitle) || (mainMeta.TooltipTitleTranslations?.Count > 0))
                splitButtonEl.Add(new XAttribute("ToolTipTitle", $"$LocLabels:{splitButtonId}.ToolTipTitle"));

            if (!string.IsNullOrWhiteSpace(tooltipDesc) || (mainMeta.TooltipDescriptionTranslations?.Count > 0))
                splitButtonEl.Add(new XAttribute("ToolTipDescription", $"$LocLabels:{splitButtonId}.ToolTipDescription"));

            if (!string.IsNullOrWhiteSpace(modernImage))
            {
                splitButtonEl.Add(new XAttribute("Image16by16", $"$webresource:{modernImage}"));
                splitButtonEl.Add(new XAttribute("Image32by32", $"$webresource:{modernImage}"));
                splitButtonEl.Add(new XAttribute("ModernImage", $"$webresource:{modernImage}"));
            }

            splitButtonEl.Add(menuEl);

            customActionsEl.Add(new XElement("CustomAction",
                new XAttribute("Id", customActionId),
                new XAttribute("Location", location),
                new XAttribute("Sequence", sequence),
                new XElement("CommandUIDefinition", splitButtonEl)));

            var commandDefsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "CommandDefinitions");
            var ruleDefsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "RuleDefinitions");
            var enableRulesEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "EnableRules");

            var mainEnableRulesEl = new XElement("EnableRules");
            var mainDisplayRulesEl = new XElement("DisplayRules");
            var mainNeedsJsRule = (hasMainEnableLib && hasMainEnableFn) || dependencies?.Count > 0;
            if (mainNeedsJsRule)
                mainEnableRulesEl.Add(new XElement("EnableRule", new XAttribute("Id", mainEnRuleId)));
            if (selectionEnableRuleId != null)
                mainEnableRulesEl.Add(new XElement("EnableRule", new XAttribute("Id", selectionEnableRuleId)));
            ApplyAddRulesToCommand(ruleDefsEl, mainEnableRulesEl, mainDisplayRulesEl, $"devkit.{idScope}.{slug}.{surfaceSuffix}", mainMeta);

            var mainJsFuncEl = new XElement("JavaScriptFunction",
                new XAttribute("FunctionName", function),
                new XAttribute("Library", $"$webresource:{library}"));
            foreach (var p in CommandParameterBuilder.ToRibbonXmlElements(mainClickParams)) mainJsFuncEl.Add(p);

            commandDefsEl.Add(new XElement("CommandDefinition",
                new XAttribute("Id", mainCommandId),
                mainEnableRulesEl,
                mainDisplayRulesEl,
                new XElement("Actions", RibbonJavaScript.DependencyActions(dependencies), mainJsFuncEl)));

            foreach (var item in items)
            {
                var itemLabel = RibbonXmlHelpers.GetJsonString(item, "label");
                var itemSlug = RibbonXmlHelpers.GenerateSlug(itemLabel);
                var itemRulePrefix = $"devkit.{idScope}.{slug}.{surfaceSuffix}.{itemSlug}";
                var itemCmdId = $"{itemRulePrefix}.Command";
                var itemEnRuleId = $"{itemRulePrefix}.EnableRule";
                var itemLib = RibbonXmlHelpers.GetJsonString(item, "library");
                var itemFunc = RibbonXmlHelpers.GetJsonString(item, "function");
                var itemEnLib = RibbonXmlHelpers.GetJsonString(item, "enable_library");
                var itemEnFunc = RibbonXmlHelpers.GetJsonString(item, "enable_function");
                var hasItemJsEnable = !string.IsNullOrWhiteSpace(itemEnLib) && !string.IsNullOrWhiteSpace(itemEnFunc);

                var jsFuncEl = new XElement("JavaScriptFunction",
                    new XAttribute("FunctionName", itemFunc),
                    new XAttribute("Library", $"$webresource:{itemLib}"));
                foreach (var p in CommandParameterBuilder.ToRibbonXmlElements(itemParamsBySlug[itemSlug].click)) jsFuncEl.Add(p);

                var itemEnableRulesEl = new XElement("EnableRules");
                var itemDisplayRulesEl = new XElement("DisplayRules");
                if (hasItemJsEnable || dependenciesByItemSlug[itemSlug]?.Count > 0)
                    itemEnableRulesEl.Add(new XElement("EnableRule", new XAttribute("Id", itemEnRuleId)));
                if (selectionEnableRuleId != null)
                    itemEnableRulesEl.Add(new XElement("EnableRule", new XAttribute("Id", selectionEnableRuleId)));
                ApplyAddRulesToCommand(ruleDefsEl, itemEnableRulesEl, itemDisplayRulesEl, itemRulePrefix, itemMetaBySlug[itemSlug]);

                commandDefsEl.Add(new XElement("CommandDefinition",
                    new XAttribute("Id", itemCmdId),
                    itemEnableRulesEl,
                    itemDisplayRulesEl,
                    new XElement("Actions", RibbonJavaScript.DependencyActions(dependenciesByItemSlug[itemSlug]), jsFuncEl)));
            }

            if (hasMainEnableLib && hasMainEnableFn)
            {
                var mainCustomRuleEl = new XElement("CustomRule",
                    new XAttribute("FunctionName", enableFunction),
                    new XAttribute("Library", $"$webresource:{enableLibrary}"));
                foreach (var p in CommandParameterBuilder.ToRibbonXmlElements(mainEnableParams)) mainCustomRuleEl.Add(p);

                enableRulesEl.Add(new XElement("EnableRule",
                    new XAttribute("Id", mainEnRuleId),
                    RibbonJavaScript.DependencyRules(dependencies),
                    mainCustomRuleEl));
            }
            else if (dependencies?.Count > 0)
            {
                enableRulesEl.Add(new XElement("EnableRule",
                    new XAttribute("Id", mainEnRuleId),
                    RibbonJavaScript.DependencyRules(dependencies)));
            }

            foreach (var item in items)
            {
                var itemLabel = RibbonXmlHelpers.GetJsonString(item, "label");
                var itemSlug = RibbonXmlHelpers.GenerateSlug(itemLabel);
                var itemEnRuleId = $"devkit.{idScope}.{slug}.{surfaceSuffix}.{itemSlug}.EnableRule";
                var itemEnLib = RibbonXmlHelpers.GetJsonString(item, "enable_library");
                var itemEnFunc = RibbonXmlHelpers.GetJsonString(item, "enable_function");

                RibbonXmlHelpers.RemoveByIdInChild(ruleDefsEl, "EnableRules", "EnableRule", itemEnRuleId);

                if (!string.IsNullOrWhiteSpace(itemEnLib) && !string.IsNullOrWhiteSpace(itemEnFunc))
                {
                    var customRuleEl = new XElement("CustomRule",
                        new XAttribute("FunctionName", itemEnFunc),
                        new XAttribute("Library", $"$webresource:{itemEnLib}"));
                    foreach (var p in CommandParameterBuilder.ToRibbonXmlElements(itemParamsBySlug[itemSlug].enable)) customRuleEl.Add(p);

                    enableRulesEl.Add(new XElement("EnableRule",
                        new XAttribute("Id", itemEnRuleId),
                        RibbonJavaScript.DependencyRules(dependenciesByItemSlug[itemSlug]),
                        customRuleEl));
                }
                else if (dependenciesByItemSlug[itemSlug]?.Count > 0)
                {
                    enableRulesEl.Add(new XElement("EnableRule",
                        new XAttribute("Id", itemEnRuleId),
                        RibbonJavaScript.DependencyRules(dependenciesByItemSlug[itemSlug])));
                }
            }

            if (selectionEnableRuleId != null)
            {
                enableRulesEl.Add(new XElement("EnableRule",
                    new XAttribute("Id", selectionEnableRuleId),
                    new XElement("SelectionCountRule", new XAttribute("Minimum", "1"))));
            }

            UpsertControlLocLabels(ribbonDoc.Root, splitButtonId, label, tooltipTitle, tooltipDesc, mainMeta, mergeExisting: false);

            foreach (var item in items)
            {
                var itemLabel = RibbonXmlHelpers.GetJsonString(item, "label");
                var itemSlug = RibbonXmlHelpers.GenerateSlug(itemLabel);
                var itemBtnId = $"devkit.{idScope}.{slug}.{surfaceSuffix}.{itemSlug}.Button";
                var itemTT = RibbonXmlHelpers.GetJsonString(item, "tooltip_title");
                var itemTD = RibbonXmlHelpers.GetJsonString(item, "tooltip_description");

                UpsertControlLocLabels(ribbonDoc.Root, itemBtnId, itemLabel, itemTT, itemTD, itemMetaBySlug[itemSlug], mergeExisting: false);
            }

            var itemLabels = string.Join(", ", items.Select(i => RibbonXmlHelpers.GetJsonString(i, "label")));
            return (null, null, $"add_split_button: '{label}' [{surface}] main_fn={function} items=[{itemLabels}]");
        }

        public (string error, string hint, string summary) ExecuteUpdateSplitButton(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var splitButtonId = RibbonXmlHelpers.GetJsonString(op, "split_button_id");
            var labelHint = RibbonXmlHelpers.GetJsonString(op, "label");

            XElement splitButtonEl = null;
            if (!string.IsNullOrWhiteSpace(splitButtonId))
            {
                splitButtonEl = ribbonDoc.Root
                    ?.Element("CustomActions")
                    ?.Descendants("SplitButton")
                    .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, splitButtonId, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                if (string.IsNullOrWhiteSpace(labelHint))
                    return ("update_split_button requires 'split_button_id' or 'label' to identify the split button.",
                            "Provide 'split_button_id' or 'label' of an existing split button; use manage_commanding(resource='ribbon', action='buttons') to list Ids.", null);
                var slug = RibbonXmlHelpers.GenerateSlug(labelHint);
                splitButtonEl = ribbonDoc.Root
                    ?.Element("CustomActions")
                    ?.Descendants("SplitButton")
                    .FirstOrDefault(e =>
                        string.Equals(e.Attribute("LabelText")?.Value, labelHint, StringComparison.OrdinalIgnoreCase) ||
                        (e.Attribute("Id")?.Value?.Contains($".{slug}.", StringComparison.OrdinalIgnoreCase) == true &&
                         e.Attribute("Id")?.Value?.EndsWith(".SplitButton", StringComparison.OrdinalIgnoreCase) == true));
                if (splitButtonEl != null)
                    splitButtonId = splitButtonEl.Attribute("Id")?.Value;
            }

            if (splitButtonEl == null)
                return ($"SplitButton '{splitButtonId ?? labelHint}' not found in existing RibbonDiffXml.",
                        "Use add_split_button to create it first.",
                        null);

            var idScope = RibbonXmlHelpers.ResolveIdScope(entityName);
            var splitPrefix = splitButtonId;
            var prefixStrip = $"devkit.{idScope}.";
            if (splitPrefix.StartsWith(prefixStrip, StringComparison.OrdinalIgnoreCase))
                splitPrefix = splitPrefix.Substring(prefixStrip.Length);
            if (splitPrefix.EndsWith(".SplitButton", StringComparison.OrdinalIgnoreCase))
                splitPrefix = splitPrefix.Substring(0, splitPrefix.Length - ".SplitButton".Length);

            var mainCommandId = $"devkit.{idScope}.{splitPrefix}.Command";
            var mainEnRuleId = $"devkit.{idScope}.{splitPrefix}.EnableRule";

            var updatedFields = new List<string>();

            var (mainMeta, mainMetaErr, mainMetaHint) = ReadRulesAndTranslations(op, entityName, scopePrefix: null);
            if (mainMetaErr != null) return (mainMetaErr, mainMetaHint, null);

            var newLabel = !string.IsNullOrWhiteSpace(RibbonXmlHelpers.GetJsonString(op, "split_button_id"))
                ? RibbonXmlHelpers.GetJsonString(op, "label")
                : RibbonXmlHelpers.GetJsonString(op, "new_label");
            var newTT = RibbonXmlHelpers.GetJsonString(op, "tooltip_title");
            var newTD = RibbonXmlHelpers.GetJsonString(op, "tooltip_description");
            UpsertControlLocLabels(ribbonDoc.Root, splitButtonId, newLabel, newTT, newTD, mainMeta, mergeExisting: true, splitButtonEl, updatedFields);

            var newImage = RibbonXmlHelpers.GetJsonString(op, "modern_image");
            if (!string.IsNullOrWhiteSpace(newImage))
            {
                var imgErr = _validation.ValidateWebResourceExists(newImage);
                if (imgErr != null) return (imgErr, "Use manage_assets(resource='webresource', action='list') to find valid image web resources (e.g. svg).", null);
                splitButtonEl.SetAttributeValue("Image16by16", $"$webresource:{newImage}");
                splitButtonEl.SetAttributeValue("Image32by32", $"$webresource:{newImage}");
                splitButtonEl.SetAttributeValue("ModernImage", $"$webresource:{newImage}");
                updatedFields.Add("modern_image");
            }

            if (op.TryGetProperty("sequence", out _))
            {
                var newSeq = RibbonXmlHelpers.GetJsonInt(op, "sequence", 85);
                splitButtonEl.SetAttributeValue("Sequence", newSeq);
                splitButtonEl.Parent?.Parent?.SetAttributeValue("Sequence", newSeq);
                updatedFields.Add($"sequence={newSeq}");
            }

            var (handlerError, handlerHint) = RibbonJavaScript.UpdateHandlers(ribbonDoc.Root, mainCommandId, mainEnRuleId, op, _validation, updatedFields);
            if (handlerError != null) return (handlerError, handlerHint, null);

            var (mainRuleErr, mainRuleHint) = UpdateStructuredAndPlatformRules(ribbonDoc.Root, $"devkit.{idScope}.{splitPrefix}", mainCommandId, mainMeta, updatedFields);
            if (mainRuleErr != null) return (mainRuleErr, mainRuleHint, null);

            if (op.TryGetProperty("items", out var itemsProp) && itemsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in itemsProp.EnumerateArray())
                {
                    var itemLabel = RibbonXmlHelpers.GetJsonString(item, "item_label");
                    if (string.IsNullOrWhiteSpace(itemLabel))
                        return ("Each item in update_split_button requires 'item_label' to identify which button to update.",
                                "Add \"item_label\":\"<existing item label>\" to each item to update.", null);

                    var itemSlug = RibbonXmlHelpers.GenerateSlug(itemLabel);
                    var itemBtnId = $"devkit.{idScope}.{splitPrefix}.{itemSlug}.Button";
                    var itemCmdId = $"devkit.{idScope}.{splitPrefix}.{itemSlug}.Command";
                    var itemEnRuleId = $"devkit.{idScope}.{splitPrefix}.{itemSlug}.EnableRule";

                    var btnEl = splitButtonEl.Descendants("Button")
                        .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, itemBtnId, StringComparison.OrdinalIgnoreCase));
                    if (btnEl == null)
                    {
                        var existing = string.Join(", ", splitButtonEl.Descendants("Button").Select(b => b.Attribute("Id")?.Value ?? "?"));
                        return ($"Item button '{itemBtnId}' not found in split button.\nExisting items: {existing}",
                                "Check item_label against the existing items listed above.", null);
                    }

                    var itemUpdated = new List<string>();
                    var (itemMeta, itemMetaErr, itemMetaHint) = ReadRulesAndTranslations(item, entityName, $"Item '{itemLabel}'");
                    if (itemMetaErr != null) return (itemMetaErr, itemMetaHint, null);

                    var newItemLabel = RibbonXmlHelpers.GetJsonString(item, "label");
                    var newItemTT = RibbonXmlHelpers.GetJsonString(item, "tooltip_title");
                    var newItemTD = RibbonXmlHelpers.GetJsonString(item, "tooltip_description");
                    UpsertControlLocLabels(ribbonDoc.Root, itemBtnId, newItemLabel, newItemTT, newItemTD, itemMeta, mergeExisting: true, btnEl, itemUpdated);

                    var newItemImage = RibbonXmlHelpers.GetJsonString(item, "modern_image");
                    if (!string.IsNullOrWhiteSpace(newItemImage))
                    {
                        var imgErr = _validation.ValidateWebResourceExists(newItemImage);
                        if (imgErr != null) return (imgErr, "Use manage_assets(resource='webresource', action='list') to find valid image web resources (e.g. svg).", null);
                        btnEl.SetAttributeValue("Image16by16", $"$webresource:{newItemImage}");
                        btnEl.SetAttributeValue("Image32by32", $"$webresource:{newItemImage}");
                        btnEl.SetAttributeValue("ModernImage", $"$webresource:{newItemImage}");
                        itemUpdated.Add("modern_image");
                    }

                    if (item.TryGetProperty("sequence", out _))
                    {
                        btnEl.SetAttributeValue("Sequence", RibbonXmlHelpers.GetJsonInt(item, "sequence", 10));
                        itemUpdated.Add("sequence");
                    }

                    var (itemHandlerError, itemHandlerHint) = RibbonJavaScript.UpdateHandlers(ribbonDoc.Root, itemCmdId, itemEnRuleId, item, _validation, itemUpdated);
                    if (itemHandlerError != null) return (itemHandlerError, itemHandlerHint, null);

                    var (itemRuleErr, itemRuleHint) = UpdateStructuredAndPlatformRules(ribbonDoc.Root, $"devkit.{idScope}.{splitPrefix}.{itemSlug}", itemCmdId, itemMeta, itemUpdated);
                    if (itemRuleErr != null) return (itemRuleErr, itemRuleHint, null);

                    if (itemUpdated.Count > 0)
                        updatedFields.Add($"item[{itemLabel}]: {string.Join(", ", itemUpdated)}");
                }
            }

            if (updatedFields.Count == 0)
                return ("No fields to update.", "Provide at least one field to change.", null);

            return (null, null, $"update_split_button: '{splitButtonId}' updated [{string.Join(", ", updatedFields)}]");
        }

        public (string error, string hint, string summary) ExecuteAddFlyoutStatic(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var surface = RibbonXmlHelpers.GetJsonString(op, "surface");
            var label = RibbonXmlHelpers.GetJsonString(op, "label");

            var (flyoutMeta, flyoutMetaErr, flyoutMetaHint) = ReadRulesAndTranslations(op, entityName, scopePrefix: null);
            if (flyoutMetaErr != null) return (flyoutMetaErr, flyoutMetaHint, null);

            if (string.IsNullOrWhiteSpace(surface))
                return ("add_flyout_static requires 'surface' (form, main_grid, or sub_grid).",
                        "Add \"surface\":\"form\" (valid: form, main_grid, sub_grid).", null);
            if (string.IsNullOrWhiteSpace(label))
                return ("add_flyout_static requires 'label' (flyout display text).",
                        "Add \"label\":\"<flyout display text>\".", null);

            surface = surface.Trim().ToLowerInvariant();
            if (!RibbonXmlHelpers.SurfaceLocationMap.ContainsKey(surface))
                return ($"Invalid surface '{surface}'.", "Valid: form, main_grid, sub_grid.", null);

            if (!op.TryGetProperty("items", out var itemsProp) || itemsProp.ValueKind != JsonValueKind.Array)
                return ("add_flyout_static requires 'items' array with at least 1 item.",
                        "Add \"items\":[{\"label\":...,\"library\":...,\"function\":...,\"enable_library\":...,\"enable_function\":...}] with at least 1 item.", null);

            var items = itemsProp.EnumerateArray().ToList();
            if (items.Count == 0)
                return ("add_flyout_static requires 'items' array with at least 1 item.",
                        "Add \"items\":[{\"label\":...,\"library\":...,\"function\":...,\"enable_library\":...,\"enable_function\":...}] with at least 1 item.", null);

            var dependenciesByItemSlug = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            var itemMetaBySlug = new Dictionary<string, ParsedRulesAndTranslations>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                var itemLabel = RibbonXmlHelpers.GetJsonString(item, "label");
                var itemLib = RibbonXmlHelpers.GetJsonString(item, "library");
                var itemFunc = RibbonXmlHelpers.GetJsonString(item, "function");
                var itemEnLib = RibbonXmlHelpers.GetJsonString(item, "enable_library");
                var itemEnFunc = RibbonXmlHelpers.GetJsonString(item, "enable_function");

                if (string.IsNullOrWhiteSpace(itemLabel))
                    return ("Each item requires 'label'.",
                            "Add \"label\":\"<item display text>\" to every item.", null);

                var (itemMeta, itemMetaErr, itemMetaHint) = ReadRulesAndTranslations(item, entityName, $"Item '{itemLabel}'");
                if (itemMetaErr != null) return (itemMetaErr, itemMetaHint, null);

                if (string.IsNullOrWhiteSpace(itemLib))
                    return ($"Item '{itemLabel}' requires 'library'.",
                            "Add \"library\":\"<web resource JS file>\" to the item. Use manage_assets(resource='webresource', action='list') to find valid names.", null);
                if (string.IsNullOrWhiteSpace(itemFunc))
                    return ($"Item '{itemLabel}' requires 'function'.",
                            "Add \"function\":\"<JavaScript function name>\" to the item.", null);

                var hasItemEnLib = !string.IsNullOrWhiteSpace(itemEnLib);
                var hasItemEnFn = !string.IsNullOrWhiteSpace(itemEnFunc);
                if (!hasItemEnLib && (!itemMeta.HasStructuredOrPlatformRules || hasItemEnFn))
                    return ($"Item '{itemLabel}' requires 'enable_library'.",
                            "Add \"enable_library\":\"<web resource JS file>\" to the item. Use manage_assets(resource='webresource', action='list') to find valid names.", null);
                if (!hasItemEnFn && (!itemMeta.HasStructuredOrPlatformRules || hasItemEnLib))
                    return ($"Item '{itemLabel}' requires 'enable_function'.",
                            "Add \"enable_function\":\"<JavaScript function name>\" to the item.", null);

                var libErr = _validation.ValidateWebResourceExists(itemLib);
                if (libErr != null) return (libErr, "Use manage_assets(resource='webresource', action='list') to find valid JS web resource names.", null);
                if (hasItemEnLib)
                {
                    var enLibErr = _validation.ValidateWebResourceExists(itemEnLib);
                    if (enLibErr != null) return (enLibErr, "Use manage_assets(resource='webresource', action='list') to find valid JS web resource names.", null);
                }

                var itemImage = RibbonXmlHelpers.GetJsonString(item, "modern_image");
                if (!string.IsNullOrWhiteSpace(itemImage))
                {
                    var imgErr = _validation.ValidateWebResourceExists(itemImage);
                    if (imgErr != null) return (imgErr, "Use manage_assets(resource='webresource', action='list') to find valid image web resources (e.g. svg).", null);
                }

                var (itemDependencies, itemDependencyError, itemDependencyHint) = RibbonJavaScript.ReadDependencies(item, _validation);
                if (itemDependencyError != null) return ($"Item '{itemLabel}': {itemDependencyError}", itemDependencyHint, null);
                var itemSlug = RibbonXmlHelpers.GenerateSlug(itemLabel);
                if (!dependenciesByItemSlug.TryAdd(itemSlug, itemDependencies))
                    return ($"Duplicate item slug '{itemSlug}' — two items resolve to the same ID.", "Use different labels.", null);
                itemMetaBySlug[itemSlug] = itemMeta;
            }

            var modernImage = RibbonXmlHelpers.GetJsonString(op, "modern_image");
            var tooltipTitle = RibbonXmlHelpers.GetJsonString(op, "tooltip_title");
            var tooltipDesc = RibbonXmlHelpers.GetJsonString(op, "tooltip_description");
            var sequence = RibbonXmlHelpers.GetJsonInt(op, "sequence", 85);

            if (!string.IsNullOrWhiteSpace(modernImage))
            {
                var imgErr = _validation.ValidateWebResourceExists(modernImage);
                if (imgErr != null) return (imgErr, "Use manage_assets(resource='webresource', action='list') to find valid image web resources (e.g. svg).", null);
            }

            var idScope = RibbonXmlHelpers.ResolveIdScope(entityName);
            var flyoutSlug = RibbonXmlHelpers.GenerateSlug(label);
            var surfaceSuffix = surface == "form" ? "Form" : surface == "main_grid" ? "HomepageGrid" : "SubGrid";
            var customActionId = $"devkit.{idScope}.{flyoutSlug}.{surfaceSuffix}.CustomAction";
            var flyoutAnchorId = $"devkit.{idScope}.{flyoutSlug}.{surfaceSuffix}.FlyoutAnchor";
            var flyoutCommandId = $"devkit.{idScope}.{flyoutSlug}.{surfaceSuffix}.Command";
            var menuId = $"devkit.{idScope}.{flyoutSlug}.{surfaceSuffix}.FlyoutAnchor.Menu";
            var menuSectionId = $"devkit.{idScope}.{flyoutSlug}.{surfaceSuffix}.MenuSection";
            var controlsId = $"devkit.{idScope}.{flyoutSlug}.{surfaceSuffix}.MenuSection.Controls";
            string selectionEnableRuleId = null;

            var location = RibbonXmlHelpers.ResolveLocation(entityName, surface, op);
            var templateAlias = RibbonXmlHelpers.ResolveTemplateAlias(op);

            RibbonXmlHelpers.RemoveCustomActionByInnerElementId(ribbonDoc.Root, flyoutAnchorId);
            RibbonXmlHelpers.RemoveById(ribbonDoc.Root, "CommandDefinitions", "CommandDefinition", flyoutCommandId);
            var ruleDefsClean = ribbonDoc.Root.Element("RuleDefinitions");
            if (ruleDefsClean != null && selectionEnableRuleId != null)
                RibbonXmlHelpers.RemoveByIdInChild(ruleDefsClean, "EnableRules", "EnableRule", selectionEnableRuleId);

            foreach (var item in items)
            {
                var itemSlug = RibbonXmlHelpers.GenerateSlug(RibbonXmlHelpers.GetJsonString(item, "label"));
                var itemCommandId = $"devkit.{idScope}.{flyoutSlug}.{surfaceSuffix}.{itemSlug}.Command";
                var itemEnRuleId = $"devkit.{idScope}.{flyoutSlug}.{surfaceSuffix}.{itemSlug}.EnableRule";

                RibbonXmlHelpers.RemoveById(ribbonDoc.Root, "CommandDefinitions", "CommandDefinition", itemCommandId);
                if (ruleDefsClean != null)
                    RibbonXmlHelpers.RemoveByIdInChild(ruleDefsClean, "EnableRules", "EnableRule", itemEnRuleId);
            }

            var (mainClickParams, mainEnableParams, mainParamErr, mainParamHint) = RibbonJavaScript.ReadClickAndEnableParameters(op, surface);
            if (mainParamErr != null) return (mainParamErr, mainParamHint, null);

            var itemParamsBySlug = new Dictionary<string, (List<CommandParameterSpec> click, List<CommandParameterSpec> enable)>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                var itemSlug = RibbonXmlHelpers.GenerateSlug(RibbonXmlHelpers.GetJsonString(item, "label"));
                var (ic, ie, ipErr, ipHint) = RibbonJavaScript.ReadClickAndEnableParameters(item, surface);
                if (ipErr != null) return (ipErr, ipHint, null);
                itemParamsBySlug[itemSlug] = (ic, ie);
            }

            var customActionsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "CustomActions");
            var controlsEl = new XElement("Controls", new XAttribute("Id", controlsId));
            var autoSeq = 10;

            foreach (var item in items)
            {
                var itemLabel = RibbonXmlHelpers.GetJsonString(item, "label");
                var itemSlug = RibbonXmlHelpers.GenerateSlug(itemLabel);
                var itemBtnId = $"devkit.{idScope}.{flyoutSlug}.{surfaceSuffix}.{itemSlug}.Button";
                var itemCmdId = $"devkit.{idScope}.{flyoutSlug}.{surfaceSuffix}.{itemSlug}.Command";
                var itemSeq = RibbonXmlHelpers.GetJsonInt(item, "sequence", autoSeq);
                var itemImage = RibbonXmlHelpers.GetJsonString(item, "modern_image");
                var itemTT = RibbonXmlHelpers.GetJsonString(item, "tooltip_title");
                var itemTD = RibbonXmlHelpers.GetJsonString(item, "tooltip_description");
                var itemMeta = itemMetaBySlug[itemSlug];

                var btnEl = new XElement("Button",
                    new XAttribute("Alt", $"$LocLabels:{itemBtnId}.Alt"),
                    new XAttribute("Command", itemCmdId),
                    new XAttribute("Id", itemBtnId),
                    new XAttribute("LabelText", $"$LocLabels:{itemBtnId}.LabelText"),
                    new XAttribute("Sequence", itemSeq));

                if (!string.IsNullOrWhiteSpace(itemTT) || (itemMeta.TooltipTitleTranslations?.Count > 0))
                    btnEl.Add(new XAttribute("ToolTipTitle", $"$LocLabels:{itemBtnId}.ToolTipTitle"));
                if (!string.IsNullOrWhiteSpace(itemTD) || (itemMeta.TooltipDescriptionTranslations?.Count > 0))
                    btnEl.Add(new XAttribute("ToolTipDescription", $"$LocLabels:{itemBtnId}.ToolTipDescription"));

                if (!string.IsNullOrWhiteSpace(itemImage))
                {
                    btnEl.Add(new XAttribute("Image16by16", $"$webresource:{itemImage}"));
                    btnEl.Add(new XAttribute("Image32by32", $"$webresource:{itemImage}"));
                    btnEl.Add(new XAttribute("ModernImage", $"$webresource:{itemImage}"));
                }

                controlsEl.Add(btnEl);
                autoSeq += 10;
            }

            var menuSectionEl = new XElement("MenuSection",
                new XAttribute("Id", menuSectionId),
                new XAttribute("Sequence", "10"),
                new XAttribute("DisplayMode", "Menu16"),
                controlsEl);

            var menuEl = new XElement("Menu",
                new XAttribute("Id", menuId),
                menuSectionEl);

            var flyoutEl = new XElement("FlyoutAnchor",
                new XAttribute("Alt", $"$LocLabels:{flyoutAnchorId}.Alt"),
                new XAttribute("Command", flyoutCommandId),
                new XAttribute("Id", flyoutAnchorId),
                new XAttribute("LabelText", $"$LocLabels:{flyoutAnchorId}.LabelText"),
                new XAttribute("PopulateOnlyOnce", "true"),
                new XAttribute("Sequence", sequence),
                new XAttribute("TemplateAlias", templateAlias));

            if (!string.IsNullOrWhiteSpace(tooltipTitle) || (flyoutMeta.TooltipTitleTranslations?.Count > 0))
                flyoutEl.Add(new XAttribute("ToolTipTitle", $"$LocLabels:{flyoutAnchorId}.ToolTipTitle"));

            if (!string.IsNullOrWhiteSpace(tooltipDesc) || (flyoutMeta.TooltipDescriptionTranslations?.Count > 0))
                flyoutEl.Add(new XAttribute("ToolTipDescription", $"$LocLabels:{flyoutAnchorId}.ToolTipDescription"));

            if (!string.IsNullOrWhiteSpace(modernImage))
            {
                flyoutEl.Add(new XAttribute("Image16by16", $"$webresource:{modernImage}"));
                flyoutEl.Add(new XAttribute("Image32by32", $"$webresource:{modernImage}"));
                flyoutEl.Add(new XAttribute("ModernImage", $"$webresource:{modernImage}"));
            }

            flyoutEl.Add(menuEl);

            customActionsEl.Add(new XElement("CustomAction",
                new XAttribute("Id", customActionId),
                new XAttribute("Location", location),
                new XAttribute("Sequence", sequence),
                new XElement("CommandUIDefinition", flyoutEl)));

            var commandDefsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "CommandDefinitions");
            var ruleDefsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "RuleDefinitions");
            var enableRulesEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "EnableRules");

            var flyoutEnableRulesEl = new XElement("EnableRules");
            var flyoutDisplayRulesEl = new XElement("DisplayRules");
            if (selectionEnableRuleId != null)
                flyoutEnableRulesEl.Add(new XElement("EnableRule", new XAttribute("Id", selectionEnableRuleId)));
            ApplyAddRulesToCommand(ruleDefsEl, flyoutEnableRulesEl, flyoutDisplayRulesEl, $"devkit.{idScope}.{flyoutSlug}.{surfaceSuffix}", flyoutMeta);

            commandDefsEl.Add(new XElement("CommandDefinition",
                new XAttribute("Id", flyoutCommandId),
                flyoutEnableRulesEl,
                flyoutDisplayRulesEl,
                new XElement("Actions")));

            foreach (var item in items)
            {
                var itemLabel = RibbonXmlHelpers.GetJsonString(item, "label");
                var itemSlug = RibbonXmlHelpers.GenerateSlug(itemLabel);
                var itemRulePrefix = $"devkit.{idScope}.{flyoutSlug}.{surfaceSuffix}.{itemSlug}";
                var itemCmdId = $"{itemRulePrefix}.Command";
                var itemEnRuleId = $"{itemRulePrefix}.EnableRule";
                var itemLib = RibbonXmlHelpers.GetJsonString(item, "library");
                var itemFunc = RibbonXmlHelpers.GetJsonString(item, "function");
                var itemEnLib = RibbonXmlHelpers.GetJsonString(item, "enable_library");
                var itemEnFunc = RibbonXmlHelpers.GetJsonString(item, "enable_function");
                var hasItemJsEnable = !string.IsNullOrWhiteSpace(itemEnLib) && !string.IsNullOrWhiteSpace(itemEnFunc);

                var jsFuncEl = new XElement("JavaScriptFunction",
                    new XAttribute("FunctionName", itemFunc),
                    new XAttribute("Library", $"$webresource:{itemLib}"));
                foreach (var p in CommandParameterBuilder.ToRibbonXmlElements(itemParamsBySlug[itemSlug].click)) jsFuncEl.Add(p);

                var itemEnableRulesEl = new XElement("EnableRules");
                var itemDisplayRulesEl = new XElement("DisplayRules");
                if (hasItemJsEnable || dependenciesByItemSlug[itemSlug]?.Count > 0)
                    itemEnableRulesEl.Add(new XElement("EnableRule", new XAttribute("Id", itemEnRuleId)));
                if (selectionEnableRuleId != null)
                    itemEnableRulesEl.Add(new XElement("EnableRule", new XAttribute("Id", selectionEnableRuleId)));
                ApplyAddRulesToCommand(ruleDefsEl, itemEnableRulesEl, itemDisplayRulesEl, itemRulePrefix, itemMetaBySlug[itemSlug]);

                commandDefsEl.Add(new XElement("CommandDefinition",
                    new XAttribute("Id", itemCmdId),
                    itemEnableRulesEl,
                    itemDisplayRulesEl,
                    new XElement("Actions", RibbonJavaScript.DependencyActions(dependenciesByItemSlug[itemSlug]), jsFuncEl)));
            }

            foreach (var item in items)
            {
                var itemLabel = RibbonXmlHelpers.GetJsonString(item, "label");
                var itemSlug = RibbonXmlHelpers.GenerateSlug(itemLabel);
                var itemEnRuleId = $"devkit.{idScope}.{flyoutSlug}.{surfaceSuffix}.{itemSlug}.EnableRule";
                var itemEnLib = RibbonXmlHelpers.GetJsonString(item, "enable_library");
                var itemEnFunc = RibbonXmlHelpers.GetJsonString(item, "enable_function");

                RibbonXmlHelpers.RemoveByIdInChild(ruleDefsEl, "EnableRules", "EnableRule", itemEnRuleId);

                if (!string.IsNullOrWhiteSpace(itemEnLib) && !string.IsNullOrWhiteSpace(itemEnFunc))
                {
                    var customRuleEl = new XElement("CustomRule",
                        new XAttribute("FunctionName", itemEnFunc),
                        new XAttribute("Library", $"$webresource:{itemEnLib}"));
                    foreach (var p in CommandParameterBuilder.ToRibbonXmlElements(itemParamsBySlug[itemSlug].enable)) customRuleEl.Add(p);

                    enableRulesEl.Add(new XElement("EnableRule",
                        new XAttribute("Id", itemEnRuleId),
                        RibbonJavaScript.DependencyRules(dependenciesByItemSlug[itemSlug]),
                        customRuleEl));
                }
                else if (dependenciesByItemSlug[itemSlug]?.Count > 0)
                {
                    enableRulesEl.Add(new XElement("EnableRule",
                        new XAttribute("Id", itemEnRuleId),
                        RibbonJavaScript.DependencyRules(dependenciesByItemSlug[itemSlug])));
                }
            }

            if (selectionEnableRuleId != null)
            {
                enableRulesEl.Add(new XElement("EnableRule",
                    new XAttribute("Id", selectionEnableRuleId),
                    new XElement("SelectionCountRule", new XAttribute("Minimum", "1"))));
            }

            UpsertControlLocLabels(ribbonDoc.Root, flyoutAnchorId, label, tooltipTitle, tooltipDesc, flyoutMeta, mergeExisting: false);

            foreach (var item in items)
            {
                var itemLabel = RibbonXmlHelpers.GetJsonString(item, "label");
                var itemSlug = RibbonXmlHelpers.GenerateSlug(itemLabel);
                var itemBtnId = $"devkit.{idScope}.{flyoutSlug}.{surfaceSuffix}.{itemSlug}.Button";
                var itemTT = RibbonXmlHelpers.GetJsonString(item, "tooltip_title");
                var itemTD = RibbonXmlHelpers.GetJsonString(item, "tooltip_description");

                UpsertControlLocLabels(ribbonDoc.Root, itemBtnId, itemLabel, itemTT, itemTD, itemMetaBySlug[itemSlug], mergeExisting: false);
            }

            var itemLabels = string.Join(", ", items.Select(i => RibbonXmlHelpers.GetJsonString(i, "label")));
            return (null, null, $"add_flyout_static: '{label}' [{surface}] items=[{itemLabels}]");
        }

        public (string error, string hint, string summary) ExecuteUpdateFlyoutStatic(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var flyoutId = RibbonXmlHelpers.GetJsonString(op, "flyout_id");
            var labelHint = RibbonXmlHelpers.GetJsonString(op, "label");

            XElement flyoutEl = null;
            if (!string.IsNullOrWhiteSpace(flyoutId))
            {
                flyoutEl = ribbonDoc.Root
                    ?.Element("CustomActions")
                    ?.Descendants("FlyoutAnchor")
                    .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, flyoutId, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                if (string.IsNullOrWhiteSpace(labelHint))
                    return ("update_flyout_static requires 'flyout_id' or 'label' to identify the flyout.",
                            "Provide 'flyout_id' or 'label' of an existing flyout; use manage_commanding(resource='ribbon', action='buttons') to list Ids.", null);
                var slug = RibbonXmlHelpers.GenerateSlug(labelHint);
                flyoutEl = ribbonDoc.Root
                    ?.Element("CustomActions")
                    ?.Descendants("FlyoutAnchor")
                    .FirstOrDefault(e =>
                        string.Equals(e.Attribute("LabelText")?.Value, labelHint, StringComparison.OrdinalIgnoreCase) ||
                        (e.Attribute("Id")?.Value?.Contains($".{slug}.", StringComparison.OrdinalIgnoreCase) == true &&
                         e.Attribute("Id")?.Value?.EndsWith(".FlyoutAnchor", StringComparison.OrdinalIgnoreCase) == true));
                if (flyoutEl != null)
                    flyoutId = flyoutEl.Attribute("Id")?.Value;
            }

            if (flyoutEl == null)
                return ($"FlyoutAnchor '{flyoutId}' not found in existing RibbonDiffXml.",
                        "Use add_flyout_static to create it first.",
                        null);

            var idScope = RibbonXmlHelpers.ResolveIdScope(entityName);
            var flyoutPrefix = flyoutId;
            var prefixStrip = $"devkit.{idScope}.";
            if (flyoutPrefix.StartsWith(prefixStrip, StringComparison.OrdinalIgnoreCase))
                flyoutPrefix = flyoutPrefix.Substring(prefixStrip.Length);
            if (flyoutPrefix.EndsWith(".FlyoutAnchor", StringComparison.OrdinalIgnoreCase))
                flyoutPrefix = flyoutPrefix.Substring(0, flyoutPrefix.Length - ".FlyoutAnchor".Length);
            var flyoutSlug = flyoutPrefix;

            var updatedFields = new List<string>();
            var (flyoutMeta, flyoutMetaErr, flyoutMetaHint) = ReadRulesAndTranslations(op, entityName, scopePrefix: null);
            if (flyoutMetaErr != null) return (flyoutMetaErr, flyoutMetaHint, null);

            var newLabel = !string.IsNullOrWhiteSpace(RibbonXmlHelpers.GetJsonString(op, "flyout_id"))
                ? labelHint
                : RibbonXmlHelpers.GetJsonString(op, "new_label");
            var newTT = RibbonXmlHelpers.GetJsonString(op, "tooltip_title");
            var newTD = RibbonXmlHelpers.GetJsonString(op, "tooltip_description");
            UpsertControlLocLabels(ribbonDoc.Root, flyoutId, newLabel, newTT, newTD, flyoutMeta, mergeExisting: true, flyoutEl, updatedFields);

            var newImage = RibbonXmlHelpers.GetJsonString(op, "modern_image");
            if (!string.IsNullOrWhiteSpace(newImage))
            {
                var imgErr = _validation.ValidateWebResourceExists(newImage);
                if (imgErr != null) return (imgErr, "Use manage_assets(resource='webresource', action='list') to find valid image web resources (e.g. svg).", null);
                flyoutEl.SetAttributeValue("Image16by16", $"$webresource:{newImage}");
                flyoutEl.SetAttributeValue("Image32by32", $"$webresource:{newImage}");
                flyoutEl.SetAttributeValue("ModernImage", $"$webresource:{newImage}");
                updatedFields.Add("modern_image");
            }

            if (op.TryGetProperty("sequence", out _))
            {
                var newSeq = RibbonXmlHelpers.GetJsonInt(op, "sequence", 85);
                flyoutEl.SetAttributeValue("Sequence", newSeq);
                flyoutEl.Parent?.Parent?.SetAttributeValue("Sequence", newSeq);
                updatedFields.Add($"sequence={newSeq}");
            }

            var flyoutCommandId = $"devkit.{idScope}.{flyoutSlug}.Command";
            var (flyoutRuleErr, flyoutRuleHint) = UpdateStructuredAndPlatformRules(ribbonDoc.Root, $"devkit.{idScope}.{flyoutSlug}", flyoutCommandId, flyoutMeta, updatedFields);
            if (flyoutRuleErr != null) return (flyoutRuleErr, flyoutRuleHint, null);

            if (op.TryGetProperty("items", out var itemsProp) && itemsProp.ValueKind == JsonValueKind.Array)
            {
                var items = itemsProp.EnumerateArray().ToList();
                foreach (var item in items)
                {
                    var itemLabel = RibbonXmlHelpers.GetJsonString(item, "item_label");
                    if (string.IsNullOrWhiteSpace(itemLabel))
                        return ("Each item in update_flyout_static requires 'item_label' to identify which button to update.",
                                "Add \"item_label\":\"<existing item label>\" to each item to update.", null);

                    var itemSlug = RibbonXmlHelpers.GenerateSlug(itemLabel);
                    var itemBtnId = $"devkit.{idScope}.{flyoutSlug}.{itemSlug}.Button";
                    var itemCmdId = $"devkit.{idScope}.{flyoutSlug}.{itemSlug}.Command";
                    var itemEnRuleId = $"devkit.{idScope}.{flyoutSlug}.{itemSlug}.EnableRule";

                    var btnEl = flyoutEl.Descendants("Button")
                        .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, itemBtnId, StringComparison.OrdinalIgnoreCase));

                    if (btnEl == null)
                        return ($"Item button '{itemBtnId}' not found in flyout.\nExisting items: {string.Join(", ", flyoutEl.Descendants("Button").Select(b => b.Attribute("LabelText")?.Value ?? b.Attribute("Id")?.Value))}",
                                "Check item_label matches an existing item.",
                                null);

                    var itemUpdated = new List<string>();
                    var (itemMeta, itemMetaErr, itemMetaHint) = ReadRulesAndTranslations(item, entityName, $"Item '{itemLabel}'");
                    if (itemMetaErr != null) return (itemMetaErr, itemMetaHint, null);

                    var newItemLabel = RibbonXmlHelpers.GetJsonString(item, "label");
                    var newItemTT = RibbonXmlHelpers.GetJsonString(item, "tooltip_title");
                    var newItemTD = RibbonXmlHelpers.GetJsonString(item, "tooltip_description");
                    UpsertControlLocLabels(ribbonDoc.Root, itemBtnId, newItemLabel, newItemTT, newItemTD, itemMeta, mergeExisting: true, btnEl, itemUpdated);

                    var newItemImage = RibbonXmlHelpers.GetJsonString(item, "modern_image");
                    if (!string.IsNullOrWhiteSpace(newItemImage))
                    {
                        var imgErr = _validation.ValidateWebResourceExists(newItemImage);
                        if (imgErr != null) return (imgErr, "Use manage_assets(resource='webresource', action='list') to find valid image web resources (e.g. svg).", null);
                        btnEl.SetAttributeValue("Image16by16", $"$webresource:{newItemImage}");
                        btnEl.SetAttributeValue("Image32by32", $"$webresource:{newItemImage}");
                        btnEl.SetAttributeValue("ModernImage", $"$webresource:{newItemImage}");
                        itemUpdated.Add("modern_image");
                    }

                    if (item.TryGetProperty("sequence", out _))
                    {
                        var newItemSeq = RibbonXmlHelpers.GetJsonInt(item, "sequence", 10);
                        btnEl.SetAttributeValue("Sequence", newItemSeq);
                        itemUpdated.Add($"sequence={newItemSeq}");
                    }

                    var (itemHandlerError, itemHandlerHint) = RibbonJavaScript.UpdateHandlers(ribbonDoc.Root, itemCmdId, itemEnRuleId, item, _validation, itemUpdated);
                    if (itemHandlerError != null) return (itemHandlerError, itemHandlerHint, null);

                    var (itemRuleErr, itemRuleHint) = UpdateStructuredAndPlatformRules(ribbonDoc.Root, $"devkit.{idScope}.{flyoutSlug}.{itemSlug}", itemCmdId, itemMeta, itemUpdated);
                    if (itemRuleErr != null) return (itemRuleErr, itemRuleHint, null);

                    if (itemUpdated.Count > 0)
                        updatedFields.Add($"item[{itemLabel}]: {string.Join(", ", itemUpdated)}");
                }
            }

            if (updatedFields.Count == 0)
                return ("No fields to update.", "Provide at least one field to change.", null);

            return (null, null, $"update_flyout_static: '{flyoutId}' updated [{string.Join(", ", updatedFields)}]");
        }

        public (string error, string hint, string summary) ExecuteAddFlyoutDynamic(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var surface = RibbonXmlHelpers.GetJsonString(op, "surface");
            var label = RibbonXmlHelpers.GetJsonString(op, "label");
            var populateLibrary = RibbonXmlHelpers.GetJsonString(op, "populate_library");
            var populateFunction = RibbonXmlHelpers.GetJsonString(op, "populate_function");
            var library = RibbonXmlHelpers.GetJsonString(op, "library");
            var function = RibbonXmlHelpers.GetJsonString(op, "function");
            var enableLibrary = RibbonXmlHelpers.GetJsonString(op, "enable_library");
            var enableFunction = RibbonXmlHelpers.GetJsonString(op, "enable_function");

            var (flyoutMeta, flyoutMetaErr, flyoutMetaHint) = ReadRulesAndTranslations(op, entityName, scopePrefix: null);
            if (flyoutMetaErr != null) return (flyoutMetaErr, flyoutMetaHint, null);

            if (string.IsNullOrWhiteSpace(surface))
                return ("add_flyout_dynamic requires 'surface' (form, main_grid, or sub_grid).",
                        "Add \"surface\":\"form\" (valid: form, main_grid, sub_grid).", null);
            if (string.IsNullOrWhiteSpace(label))
                return ("add_flyout_dynamic requires 'label' (flyout display text).",
                        "Add \"label\":\"<flyout display text>\".", null);
            if (string.IsNullOrWhiteSpace(populateLibrary))
                return ("add_flyout_dynamic requires 'populate_library' (JS web resource for PopulateQueryCommand).",
                        "Add \"populate_library\":\"<web resource JS file>\". Use manage_assets(resource='webresource', action='list') to find valid names.", null);
            if (string.IsNullOrWhiteSpace(populateFunction))
                return ("add_flyout_dynamic requires 'populate_function' (JS function that populates CommandProperties.PopulationXML).",
                        "Add \"populate_function\":\"<JavaScript function name>\".", null);
            if (string.IsNullOrWhiteSpace(library))
                return ("add_flyout_dynamic requires 'library' (JS web resource for clicking a dynamically populated menu item).",
                        "Add \"library\":\"<web resource JS file>\". Use manage_assets(resource='webresource', action='list') to find valid names.", null);
            if (string.IsNullOrWhiteSpace(function))
                return ("add_flyout_dynamic requires 'function' (JS function for clicking a dynamically populated menu item).",
                        "Add \"function\":\"<JavaScript function name>\".", null);

            var hasEnableLib = !string.IsNullOrWhiteSpace(enableLibrary);
            var hasEnableFn = !string.IsNullOrWhiteSpace(enableFunction);
            if (hasEnableLib != hasEnableFn)
                return ("add_flyout_dynamic requires both 'enable_library' and 'enable_function' when configuring a custom JS enable rule.",
                        "Provide both 'enable_library' and 'enable_function', or omit both.", null);

            surface = surface.Trim().ToLowerInvariant();
            if (!RibbonXmlHelpers.SurfaceLocationMap.ContainsKey(surface))
                return ($"Invalid surface '{surface}'.", "Valid: form, main_grid, sub_grid.", null);

            var popLibErr = _validation.ValidateWebResourceExists(populateLibrary);
            if (popLibErr != null) return (popLibErr, RibbonJavaScript.WebResourceHint, null);
            var libErr = _validation.ValidateWebResourceExists(library);
            if (libErr != null) return (libErr, RibbonJavaScript.WebResourceHint, null);
            if (hasEnableLib)
            {
                var enLibErr = _validation.ValidateWebResourceExists(enableLibrary);
                if (enLibErr != null) return (enLibErr, RibbonJavaScript.WebResourceHint, null);
            }

            var (dependencies, dependencyError, dependencyHint) = RibbonJavaScript.ReadDependencies(op, _validation);
            if (dependencyError != null) return (dependencyError, dependencyHint, null);

            var modernImage = RibbonXmlHelpers.GetJsonString(op, "modern_image");
            if (!string.IsNullOrWhiteSpace(modernImage))
            {
                var imgErr = _validation.ValidateWebResourceExists(modernImage);
                if (imgErr != null) return (imgErr, "Use manage_assets(resource='webresource', action='list') to find valid image web resources (e.g. svg).", null);
            }

            var (populateParams, popParamErr) = ReadOptionalCommandParameters(op, "populate_parameters", DefaultPopulateParameters(surface));
            if (popParamErr != null)
                return (popParamErr, "Pass populate_parameters as a JSON array of CrmParameter strings or typed static objects.", null);

            var (clickParams, clickParamErr) = ReadOptionalCommandParameters(op, "parameters", DefaultDynamicClickParameters(surface));
            if (clickParamErr != null)
                return (clickParamErr, "Pass parameters as a JSON array of CrmParameter strings or typed static objects.", null);

            var (enableParams, enableParamErr) = ReadOptionalCommandParameters(op, "enable_parameters", CommandParameterBuilder.DefaultForSurface(surface));
            if (enableParamErr != null)
                return (enableParamErr, "Pass enable_parameters as a JSON array of CrmParameter strings or typed static objects.", null);

            var tooltipTitle = RibbonXmlHelpers.GetJsonString(op, "tooltip_title");
            var tooltipDesc = RibbonXmlHelpers.GetJsonString(op, "tooltip_description");
            var sequence = RibbonXmlHelpers.GetJsonInt(op, "sequence", 85);
            var populateOnlyOnce = RibbonXmlHelpers.GetJsonBool(op, "populate_only_once", false);
            var customRunCommandId = RibbonXmlHelpers.GetJsonString(op, "run_command_id")?.Trim();

            var idScope = RibbonXmlHelpers.ResolveIdScope(entityName);
            var flyoutSlug = RibbonXmlHelpers.GenerateSlug(label);
            var surfaceSuffix = surface == "form" ? "Form" : surface == "main_grid" ? "HomepageGrid" : "SubGrid";
            var prefix = $"devkit.{idScope}.{flyoutSlug}.{surfaceSuffix}";
            var customActionId = $"{prefix}.CustomAction";
            var flyoutAnchorId = $"{prefix}.FlyoutAnchor";
            var flyoutCommandId = $"{prefix}.Command";
            var flyoutEnableRuleId = $"{prefix}.EnableRule";
            var populateCommandId = $"{prefix}.Populate.Command";
            var runCommandId = string.IsNullOrWhiteSpace(customRunCommandId) ? $"{prefix}.Run.Command" : customRunCommandId;
            var fallbackMenuId = $"{prefix}.Fallback.Menu";
            var fallbackSectionId = $"{prefix}.Fallback.MenuSection";
            var fallbackControlsId = $"{prefix}.Fallback.MenuSection.Controls";
            var fallbackButtonId = $"{prefix}.Fallback.Button";

            var location = RibbonXmlHelpers.ResolveLocation(entityName, surface, op);
            var templateAlias = RibbonXmlHelpers.ResolveTemplateAlias(op);

            // Clean up any prior definition of this dynamic flyout
            RibbonXmlHelpers.RemoveCustomActionByInnerElementId(ribbonDoc.Root, flyoutAnchorId);
            RibbonXmlHelpers.RemoveById(ribbonDoc.Root, "CommandDefinitions", "CommandDefinition", flyoutCommandId);
            RibbonXmlHelpers.RemoveById(ribbonDoc.Root, "CommandDefinitions", "CommandDefinition", populateCommandId);
            RibbonXmlHelpers.RemoveById(ribbonDoc.Root, "CommandDefinitions", "CommandDefinition", runCommandId);
            var ruleDefsClean = ribbonDoc.Root.Element("RuleDefinitions");
            if (ruleDefsClean != null)
                RibbonXmlHelpers.RemoveByIdInChild(ruleDefsClean, "EnableRules", "EnableRule", flyoutEnableRuleId);

            // Unified Interface requires a static fallback <Menu> button referencing runCommandId so UCI registers the command before dynamic PopulationXML runs.
            var fallbackMenuEl = new XElement("Menu",
                new XAttribute("Id", fallbackMenuId),
                new XElement("MenuSection",
                    new XAttribute("Id", fallbackSectionId),
                    new XAttribute("Sequence", "10"),
                    new XAttribute("DisplayMode", "Menu16"),
                    new XElement("Controls",
                        new XAttribute("Id", fallbackControlsId),
                        new XElement("Button",
                            new XAttribute("Alt", $"$LocLabels:{flyoutAnchorId}.Alt"),
                            new XAttribute("Command", runCommandId),
                            new XAttribute("Id", fallbackButtonId),
                            new XAttribute("LabelText", $"$LocLabels:{flyoutAnchorId}.LabelText"),
                            new XAttribute("Sequence", "10")))));

            var flyoutEl = new XElement("FlyoutAnchor",
                new XAttribute("Alt", $"$LocLabels:{flyoutAnchorId}.Alt"),
                new XAttribute("Command", flyoutCommandId),
                new XAttribute("Id", flyoutAnchorId),
                new XAttribute("LabelText", $"$LocLabels:{flyoutAnchorId}.LabelText"),
                new XAttribute("PopulateDynamically", "true"),
                new XAttribute("PopulateQueryCommand", populateCommandId),
                new XAttribute("Sequence", sequence),
                new XAttribute("TemplateAlias", templateAlias));

            if (populateOnlyOnce)
                flyoutEl.Add(new XAttribute("PopulateOnlyOnce", "true"));

            if (!string.IsNullOrWhiteSpace(tooltipTitle) || (flyoutMeta.TooltipTitleTranslations?.Count > 0))
                flyoutEl.Add(new XAttribute("ToolTipTitle", $"$LocLabels:{flyoutAnchorId}.ToolTipTitle"));

            if (!string.IsNullOrWhiteSpace(tooltipDesc) || (flyoutMeta.TooltipDescriptionTranslations?.Count > 0))
                flyoutEl.Add(new XAttribute("ToolTipDescription", $"$LocLabels:{flyoutAnchorId}.ToolTipDescription"));

            if (!string.IsNullOrWhiteSpace(modernImage))
            {
                flyoutEl.Add(new XAttribute("Image16by16", $"$webresource:{modernImage}"));
                flyoutEl.Add(new XAttribute("Image32by32", $"$webresource:{modernImage}"));
                flyoutEl.Add(new XAttribute("ModernImage", $"$webresource:{modernImage}"));
            }

            flyoutEl.Add(fallbackMenuEl);

            var customActionsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "CustomActions");
            customActionsEl.Add(new XElement("CustomAction",
                new XAttribute("Id", customActionId),
                new XAttribute("Location", location),
                new XAttribute("Sequence", sequence),
                new XElement("CommandUIDefinition", flyoutEl)));

            var commandDefsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "CommandDefinitions");
            var ruleDefsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "RuleDefinitions");
            var enableRulesEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "EnableRules");

            // 1. Parent Flyout CommandDefinition (synchronous structured/platform rules before async JS enable rule for fast short-circuit)
            var flyoutEnableRulesEl = new XElement("EnableRules");
            var flyoutDisplayRulesEl = new XElement("DisplayRules");
            ApplyAddRulesToCommand(ruleDefsEl, flyoutEnableRulesEl, flyoutDisplayRulesEl, prefix, flyoutMeta);
            var hasJsEnableOrDeps = (hasEnableLib && hasEnableFn) || (dependencies?.Count > 0);
            if (hasJsEnableOrDeps)
            {
                flyoutEnableRulesEl.Add(new XElement("EnableRule", new XAttribute("Id", flyoutEnableRuleId)));
                NormalizeEnableRuleOrders(flyoutEnableRulesEl);
            }

            commandDefsEl.Add(new XElement("CommandDefinition",
                new XAttribute("Id", flyoutCommandId),
                flyoutEnableRulesEl,
                flyoutDisplayRulesEl,
                new XElement("Actions")));

            if (hasEnableLib && hasEnableFn)
            {
                var enableCustomRuleEl = new XElement("CustomRule",
                    new XAttribute("FunctionName", enableFunction),
                    new XAttribute("Library", $"$webresource:{enableLibrary}"));
                if (op.TryGetProperty("enable_default", out var enDefProp) && enDefProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    enableCustomRuleEl.Add(new XAttribute("Default", enDefProp.GetBoolean() ? "true" : "false"));
                foreach (var p in CommandParameterBuilder.ToRibbonXmlElements(enableParams)) enableCustomRuleEl.Add(p);

                enableRulesEl.Add(new XElement("EnableRule",
                    new XAttribute("Id", flyoutEnableRuleId),
                    RibbonJavaScript.DependencyRules(dependencies),
                    enableCustomRuleEl));
            }
            else if (dependencies?.Count > 0)
            {
                enableRulesEl.Add(new XElement("EnableRule",
                    new XAttribute("Id", flyoutEnableRuleId),
                    RibbonJavaScript.DependencyRules(dependencies)));
            }

            // 2. PopulateQueryCommand CommandDefinition
            var populateJsEl = new XElement("JavaScriptFunction",
                new XAttribute("FunctionName", populateFunction),
                new XAttribute("Library", $"$webresource:{populateLibrary}"));
            foreach (var p in CommandParameterBuilder.ToRibbonXmlElements(populateParams)) populateJsEl.Add(p);

            commandDefsEl.Add(new XElement("CommandDefinition",
                new XAttribute("Id", populateCommandId),
                new XElement("EnableRules"),
                new XElement("DisplayRules"),
                new XElement("Actions", RibbonJavaScript.DependencyActions(dependencies), populateJsEl)));

            // 3. Dynamic item click Run CommandDefinition
            var runJsEl = new XElement("JavaScriptFunction",
                new XAttribute("FunctionName", function),
                new XAttribute("Library", $"$webresource:{library}"));
            foreach (var p in CommandParameterBuilder.ToRibbonXmlElements(clickParams)) runJsEl.Add(p);

            var runEnableRulesEl = new XElement("EnableRules");
            if (surface is "main_grid" or "sub_grid" && HasSelectionCountRule(flyoutMeta.EnableRules))
                runEnableRulesEl.Add(new XElement("EnableRule", new XAttribute("Id", $"{prefix}.StructuredEnableRule")));

            commandDefsEl.Add(new XElement("CommandDefinition",
                new XAttribute("Id", runCommandId),
                runEnableRulesEl,
                new XElement("DisplayRules"),
                new XElement("Actions", RibbonJavaScript.DependencyActions(dependencies), runJsEl)));

            UpsertControlLocLabels(ribbonDoc.Root, flyoutAnchorId, label, tooltipTitle, tooltipDesc, flyoutMeta, mergeExisting: false);

            var enableDesc = hasEnableFn ? enableFunction : (flyoutMeta.HasStructuredOrPlatformRules ? "structured" : "none");
            return (null, null, $"add_flyout_dynamic: '{label}' [{surface}] populate={populateFunction} click={function} enable={enableDesc} run_command_id={runCommandId}");
        }

        public (string error, string hint, string summary) ExecuteUpdateFlyoutDynamic(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var flyoutId = RibbonXmlHelpers.GetJsonString(op, "flyout_id");
            var labelHint = RibbonXmlHelpers.GetJsonString(op, "label");

            XElement flyoutEl = null;
            if (!string.IsNullOrWhiteSpace(flyoutId))
            {
                flyoutEl = ribbonDoc.Root
                    ?.Element("CustomActions")
                    ?.Descendants("FlyoutAnchor")
                    .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, flyoutId, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                if (string.IsNullOrWhiteSpace(labelHint))
                    return ("update_flyout_dynamic requires 'flyout_id' or 'label' to identify the dynamic flyout.",
                            "Provide 'flyout_id' or 'label' of an existing dynamic flyout; use manage_commanding(resource='ribbon', action='buttons') to list Ids.", null);
                var slug = RibbonXmlHelpers.GenerateSlug(labelHint);
                flyoutEl = ribbonDoc.Root
                    ?.Element("CustomActions")
                    ?.Descendants("FlyoutAnchor")
                    .FirstOrDefault(e =>
                        string.Equals((string)e.Attribute("PopulateDynamically"), "true", StringComparison.OrdinalIgnoreCase) &&
                        (string.Equals(e.Attribute("LabelText")?.Value, labelHint, StringComparison.OrdinalIgnoreCase) ||
                         (e.Attribute("Id")?.Value?.Contains($".{slug}.", StringComparison.OrdinalIgnoreCase) == true &&
                          e.Attribute("Id")?.Value?.EndsWith(".FlyoutAnchor", StringComparison.OrdinalIgnoreCase) == true)));
                if (flyoutEl != null)
                    flyoutId = flyoutEl.Attribute("Id")?.Value;
            }

            if (flyoutEl == null)
                return ($"Dynamic FlyoutAnchor '{flyoutId ?? labelHint}' not found in existing RibbonDiffXml.",
                        "Use add_flyout_dynamic to create it first.", null);

            if (!string.Equals((string)flyoutEl.Attribute("PopulateDynamically"), "true", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace((string)flyoutEl.Attribute("PopulateQueryCommand")))
                return ($"FlyoutAnchor '{flyoutId}' is not a dynamic flyout (PopulateDynamically is not true).",
                        "Use update_flyout_static for static flyouts.", null);

            var flyoutPrefix = flyoutId;
            if (flyoutPrefix.EndsWith(".FlyoutAnchor", StringComparison.OrdinalIgnoreCase))
                flyoutPrefix = flyoutPrefix.Substring(0, flyoutPrefix.Length - ".FlyoutAnchor".Length);
            else if (flyoutPrefix.EndsWith(".Flyout", StringComparison.OrdinalIgnoreCase))
                flyoutPrefix = flyoutPrefix.Substring(0, flyoutPrefix.Length - ".Flyout".Length);

            var flyoutCommandId = (string)flyoutEl.Attribute("Command") ?? $"{flyoutPrefix}.Command";
            var flyoutEnableRuleId = $"{flyoutPrefix}.EnableRule";
            var populateCommandId = (string)flyoutEl.Attribute("PopulateQueryCommand") ?? $"{flyoutPrefix}.Populate.Command";
            var runCommandId = (string)flyoutEl.Descendants("Button").FirstOrDefault()?.Attribute("Command") ?? $"{flyoutPrefix}.Run.Command";

            var updatedFields = new List<string>();
            var (flyoutMeta, flyoutMetaErr, flyoutMetaHint) = ReadRulesAndTranslations(op, entityName, scopePrefix: null);
            if (flyoutMetaErr != null) return (flyoutMetaErr, flyoutMetaHint, null);

            // Validate inputs before mutating
            var newImage = RibbonXmlHelpers.GetJsonString(op, "modern_image");
            if (!string.IsNullOrWhiteSpace(newImage))
            {
                var imgErr = _validation.ValidateWebResourceExists(newImage);
                if (imgErr != null) return (imgErr, "Use manage_assets(resource='webresource', action='list') to find valid image web resources (e.g. svg).", null);
            }

            var newPopLib = RibbonXmlHelpers.GetJsonString(op, "populate_library");
            var newPopFn = RibbonXmlHelpers.GetJsonString(op, "populate_function");
            if (!string.IsNullOrWhiteSpace(newPopLib))
            {
                var err = _validation.ValidateWebResourceExists(newPopLib);
                if (err != null) return (err, RibbonJavaScript.WebResourceHint, null);
            }
            List<CommandParameterSpec> parsedPopParams = null;
            if (op.TryGetProperty("populate_parameters", out var popProp))
            {
                var (parsed, err) = CommandParameterBuilder.Parse(popProp);
                if (err != null || parsed == null)
                    return (err ?? "Invalid populate_parameters.", "Pass populate_parameters as a JSON array of CrmParameter strings or typed static objects.", null);
                parsedPopParams = parsed;
            }

            var newRunLib = RibbonXmlHelpers.GetJsonString(op, "library");
            var newRunFn = RibbonXmlHelpers.GetJsonString(op, "function");
            if (!string.IsNullOrWhiteSpace(newRunLib))
            {
                var err = _validation.ValidateWebResourceExists(newRunLib);
                if (err != null) return (err, RibbonJavaScript.WebResourceHint, null);
            }
            List<CommandParameterSpec> parsedRunParams = null;
            if (op.TryGetProperty("parameters", out var runProp))
            {
                var (parsed, err) = CommandParameterBuilder.Parse(runProp);
                if (err != null || parsed == null)
                    return (err ?? "Invalid parameters.", "Pass parameters as a JSON array of CrmParameter strings or typed static objects.", null);
                parsedRunParams = parsed;
            }

            var newEnableLib = RibbonXmlHelpers.GetJsonString(op, "enable_library");
            var newEnableFn = RibbonXmlHelpers.GetJsonString(op, "enable_function");
            if (!string.IsNullOrWhiteSpace(newEnableLib))
            {
                var err = _validation.ValidateWebResourceExists(newEnableLib);
                if (err != null) return (err, RibbonJavaScript.WebResourceHint, null);
            }
            List<CommandParameterSpec> parsedEnableParams = null;
            if (op.TryGetProperty("enable_parameters", out var enProp))
            {
                var (parsed, err) = CommandParameterBuilder.Parse(enProp);
                if (err != null || parsed == null)
                    return (err ?? "Invalid enable_parameters.", "Pass enable_parameters as a JSON array of CrmParameter strings or typed static objects.", null);
                parsedEnableParams = parsed;
            }

            var (dependencies, depErr, depHint) = RibbonJavaScript.ReadDependencies(op, _validation);
            if (depErr != null) return (depErr, depHint, null);

            var flyoutCmdDef = ribbonDoc.Root?.Element("CommandDefinitions")?.Elements("CommandDefinition")
                .FirstOrDefault(e => string.Equals((string)e.Attribute("Id"), flyoutCommandId, StringComparison.OrdinalIgnoreCase));
            var enableRuleEl = ribbonDoc.Root?.Element("RuleDefinitions")?.Element("EnableRules")?.Elements("EnableRule")
                .FirstOrDefault(e => string.Equals((string)e.Attribute("Id"), flyoutEnableRuleId, StringComparison.OrdinalIgnoreCase));
            var enableCustomRuleEl = enableRuleEl?.Elements("CustomRule").FirstOrDefault(e => !RibbonJavaScript.IsDependency(e));

            var hasNewEnLib = !string.IsNullOrWhiteSpace(newEnableLib);
            var hasNewEnFn = !string.IsNullOrWhiteSpace(newEnableFn);
            if (enableCustomRuleEl == null && hasNewEnLib != hasNewEnFn)
                return ($"Cannot add a custom enable rule for dynamic flyout '{flyoutId}' without both 'enable_library' and 'enable_function'.",
                        "Provide both 'enable_library' and 'enable_function'.", null);

            // Apply visual / label updates
            var newLabel = !string.IsNullOrWhiteSpace(RibbonXmlHelpers.GetJsonString(op, "flyout_id"))
                ? labelHint
                : RibbonXmlHelpers.GetJsonString(op, "new_label");
            var newTT = RibbonXmlHelpers.GetJsonString(op, "tooltip_title");
            var newTD = RibbonXmlHelpers.GetJsonString(op, "tooltip_description");
            UpsertControlLocLabels(ribbonDoc.Root, flyoutId, newLabel, newTT, newTD, flyoutMeta, mergeExisting: true, flyoutEl, updatedFields);

            if (!string.IsNullOrWhiteSpace(newImage))
            {
                flyoutEl.SetAttributeValue("Image16by16", $"$webresource:{newImage}");
                flyoutEl.SetAttributeValue("Image32by32", $"$webresource:{newImage}");
                flyoutEl.SetAttributeValue("ModernImage", $"$webresource:{newImage}");
                updatedFields.Add("modern_image");
            }

            if (op.TryGetProperty("sequence", out _))
            {
                var newSeq = RibbonXmlHelpers.GetJsonInt(op, "sequence", 85);
                flyoutEl.SetAttributeValue("Sequence", newSeq);
                flyoutEl.Parent?.Parent?.SetAttributeValue("Sequence", newSeq);
                updatedFields.Add($"sequence={newSeq}");
            }

            var newAlias = RibbonXmlHelpers.GetJsonString(op, "template_alias")?.Trim();
            if (!string.IsNullOrWhiteSpace(newAlias))
            {
                flyoutEl.SetAttributeValue("TemplateAlias", newAlias);
                updatedFields.Add("template_alias");
            }

            if (op.TryGetProperty("populate_only_once", out var popOnceProp) && popOnceProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                if (popOnceProp.GetBoolean())
                    flyoutEl.SetAttributeValue("PopulateOnlyOnce", "true");
                else
                    flyoutEl.Attribute("PopulateOnlyOnce")?.Remove();
                updatedFields.Add("populate_only_once");
            }

            // Update PopulateQueryCommand JS
            var popCmdDef = ribbonDoc.Root?.Element("CommandDefinitions")?.Elements("CommandDefinition")
                .FirstOrDefault(e => string.Equals((string)e.Attribute("Id"), populateCommandId, StringComparison.OrdinalIgnoreCase));
            var popJsEl = popCmdDef?.Element("Actions")?.Elements("JavaScriptFunction").FirstOrDefault(e => !RibbonJavaScript.IsDependency(e));
            if (!string.IsNullOrWhiteSpace(newPopLib) && popJsEl != null)
            {
                popJsEl.SetAttributeValue("Library", $"$webresource:{newPopLib}");
                updatedFields.Add("populate_library");
            }
            if (!string.IsNullOrWhiteSpace(newPopFn) && popJsEl != null)
            {
                popJsEl.SetAttributeValue("FunctionName", newPopFn);
                updatedFields.Add("populate_function");
            }
            if (parsedPopParams != null && popJsEl != null)
            {
                CommandParameterBuilder.ReplaceRibbonParameters(popJsEl, parsedPopParams);
                updatedFields.Add("populate_parameters");
            }

            // Update Run CommandDefinition JS
            var runCmdDef = ribbonDoc.Root?.Element("CommandDefinitions")?.Elements("CommandDefinition")
                .FirstOrDefault(e => string.Equals((string)e.Attribute("Id"), runCommandId, StringComparison.OrdinalIgnoreCase));
            var runJsEl = runCmdDef?.Element("Actions")?.Elements("JavaScriptFunction").FirstOrDefault(e => !RibbonJavaScript.IsDependency(e));
            if (!string.IsNullOrWhiteSpace(newRunLib) && runJsEl != null)
            {
                runJsEl.SetAttributeValue("Library", $"$webresource:{newRunLib}");
                updatedFields.Add("library");
            }
            if (!string.IsNullOrWhiteSpace(newRunFn) && runJsEl != null)
            {
                runJsEl.SetAttributeValue("FunctionName", newRunFn);
                updatedFields.Add("function");
            }
            if (parsedRunParams != null && runJsEl != null)
            {
                CommandParameterBuilder.ReplaceRibbonParameters(runJsEl, parsedRunParams);
                updatedFields.Add("parameters");
            }

            // Update parent flyout custom EnableRule
            if (enableCustomRuleEl == null && hasNewEnLib && hasNewEnFn)
            {

                var ruleDefsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "RuleDefinitions");
                var enableRulesDefEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "EnableRules");
                if (enableRuleEl == null)
                {
                    enableRuleEl = new XElement("EnableRule", new XAttribute("Id", flyoutEnableRuleId));
                    enableRulesDefEl.Add(enableRuleEl);
                }
                enableCustomRuleEl = new XElement("CustomRule",
                    new XAttribute("FunctionName", newEnableFn),
                    new XAttribute("Library", $"$webresource:{newEnableLib}"));
                if (parsedEnableParams != null)
                {
                    CommandParameterBuilder.ReplaceRibbonParameters(enableCustomRuleEl, parsedEnableParams);
                    updatedFields.Add("enable_parameters");
                }
                enableRuleEl.Add(enableCustomRuleEl);
                if (flyoutCmdDef != null)
                {
                    var enInCmd = RibbonXmlHelpers.GetOrCreateElement(flyoutCmdDef, "EnableRules");
                    if (!enInCmd.Elements("EnableRule").Any(e => string.Equals((string)e.Attribute("Id"), flyoutEnableRuleId, StringComparison.OrdinalIgnoreCase)))
                    {
                        enInCmd.Add(new XElement("EnableRule", new XAttribute("Id", flyoutEnableRuleId)));
                        NormalizeEnableRuleOrders(enInCmd);
                    }
                }
                updatedFields.Add("enable_library");
                updatedFields.Add("enable_function");
            }
            else if (enableCustomRuleEl != null)
            {
                if (hasNewEnLib)
                {
                    enableCustomRuleEl.SetAttributeValue("Library", $"$webresource:{newEnableLib}");
                    updatedFields.Add("enable_library");
                }
                if (hasNewEnFn)
                {
                    enableCustomRuleEl.SetAttributeValue("FunctionName", newEnableFn);
                    updatedFields.Add("enable_function");
                }
                if (parsedEnableParams != null)
                {
                    CommandParameterBuilder.ReplaceRibbonParameters(enableCustomRuleEl, parsedEnableParams);
                    updatedFields.Add("enable_parameters");
                }
            }

            // Update dependency_libraries across populate, run, and parent enable rule
            if (dependencies != null)
            {
                if (popCmdDef?.Element("Actions") is { } popActions)
                {
                    popActions.Elements("JavaScriptFunction").Where(RibbonJavaScript.IsDependency).Remove();
                    if (dependencies.Count > 0)
                        popActions.AddFirst(RibbonJavaScript.DependencyActions(dependencies));
                }
                if (runCmdDef?.Element("Actions") is { } runActions)
                {
                    runActions.Elements("JavaScriptFunction").Where(RibbonJavaScript.IsDependency).Remove();
                    if (dependencies.Count > 0)
                        runActions.AddFirst(RibbonJavaScript.DependencyActions(dependencies));
                }
                if (dependencies.Count > 0)
                {
                    var ruleDefsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "RuleDefinitions");
                    var enableRulesDefEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "EnableRules");
                    if (enableRuleEl == null)
                    {
                        enableRuleEl = new XElement("EnableRule", new XAttribute("Id", flyoutEnableRuleId));
                        enableRulesDefEl.Add(enableRuleEl);
                    }
                    enableRuleEl.Elements("CustomRule").Where(RibbonJavaScript.IsDependency).Remove();
                    enableRuleEl.AddFirst(RibbonJavaScript.DependencyRules(dependencies));
                    if (flyoutCmdDef != null)
                    {
                        var enInCmd = RibbonXmlHelpers.GetOrCreateElement(flyoutCmdDef, "EnableRules");
                        if (!enInCmd.Elements("EnableRule").Any(e => string.Equals((string)e.Attribute("Id"), flyoutEnableRuleId, StringComparison.OrdinalIgnoreCase)))
                        {
                            enInCmd.Add(new XElement("EnableRule", new XAttribute("Id", flyoutEnableRuleId)));
                            NormalizeEnableRuleOrders(enInCmd);
                        }
                    }
                }
                else if (enableRuleEl != null)
                {
                    enableRuleEl.Elements("CustomRule").Where(RibbonJavaScript.IsDependency).Remove();
                    if (!enableRuleEl.HasElements)
                    {
                        enableRuleEl.Remove();
                        var enInCmd = flyoutCmdDef?.Element("EnableRules");
                        if (enInCmd != null)
                        {
                            enInCmd.Elements("EnableRule")
                                .Where(e => string.Equals((string)e.Attribute("Id"), flyoutEnableRuleId, StringComparison.OrdinalIgnoreCase))
                                .Remove();
                            NormalizeEnableRuleOrders(enInCmd);
                        }
                    }
                }
                updatedFields.Add(RibbonJavaScript.DependencyLibrariesField);
            }

            // Update structured & platform rules on parent flyout command
            var (flyoutRuleErr, flyoutRuleHint) = UpdateStructuredAndPlatformRules(ribbonDoc.Root, flyoutPrefix, flyoutCommandId, flyoutMeta, updatedFields);
            if (flyoutRuleErr != null) return (flyoutRuleErr, flyoutRuleHint, null);

            if (flyoutMeta.HasEnableRules && runCmdDef != null)
            {
                var structuredEnableRuleId = $"{flyoutPrefix}.StructuredEnableRule";
                var customActionLocation = flyoutEl.Ancestors("CustomAction").FirstOrDefault()?.Attribute("Location")?.Value;
                var attachSelectionRuleToRun = IsGridFlyout(customActionLocation, flyoutPrefix) && HasSelectionCountRule(flyoutMeta.EnableRules);
                SyncStructuredEnableRuleOnCommand(runCmdDef, structuredEnableRuleId, attachSelectionRuleToRun);
            }

            if (updatedFields.Count == 0)
                return ("No fields to update.", "Provide at least one field to change.", null);

            return (null, null, $"update_flyout_dynamic: '{flyoutId}' updated [{string.Join(", ", updatedFields)}]");
        }

        private static bool HasSelectionCountRule(List<XElement> enableRules) =>
            enableRules != null && enableRules.Any(r => r.DescendantsAndSelf("SelectionCountRule").Any());

        private static bool IsGridFlyout(string customActionLocation, string flyoutPrefix)
        {
            if (!string.IsNullOrWhiteSpace(customActionLocation))
            {
                if (customActionLocation.StartsWith("Mscrm.HomepageGrid.", StringComparison.OrdinalIgnoreCase) ||
                    customActionLocation.StartsWith("Mscrm.SubGrid.", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (customActionLocation.StartsWith("Mscrm.Form.", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return !string.IsNullOrWhiteSpace(flyoutPrefix) &&
                   (flyoutPrefix.EndsWith(".HomepageGrid", StringComparison.OrdinalIgnoreCase) ||
                    flyoutPrefix.EndsWith(".SubGrid", StringComparison.OrdinalIgnoreCase));
        }

        private static void SyncStructuredEnableRuleOnCommand(XElement commandDefEl, string structuredEnableRuleId, bool attach)
        {
            var enableRulesInCmd = commandDefEl.Element("EnableRules");
            if (enableRulesInCmd != null)
            {
                enableRulesInCmd.Elements("EnableRule")
                    .Where(e => string.Equals((string)e.Attribute("Id"), structuredEnableRuleId, StringComparison.OrdinalIgnoreCase))
                    .Remove();
            }

            if (attach)
            {
                enableRulesInCmd ??= RibbonXmlHelpers.GetOrCreateElement(commandDefEl, "EnableRules");
                enableRulesInCmd.Add(new XElement("EnableRule", new XAttribute("Id", structuredEnableRuleId)));
            }

            if (enableRulesInCmd != null)
                NormalizeEnableRuleOrders(enableRulesInCmd);
        }

        private static (List<CommandParameterSpec> Specs, string Error) ReadOptionalCommandParameters(
            JsonElement op, string propertyName, List<CommandParameterSpec> defaultParams)
        {
            if (!op.TryGetProperty(propertyName, out var prop))
                return (defaultParams, null);

            var (parsed, err) = CommandParameterBuilder.Parse(prop);
            if (err != null || parsed == null)
                return (null, err ?? $"Invalid {propertyName}.");
            return (parsed, null);
        }

        private static List<CommandParameterSpec> DefaultPopulateParameters(string surface) =>
            string.Equals(surface, "form", StringComparison.OrdinalIgnoreCase)
                ? [
                    new CommandParameterSpec("crm", CrmValue: "CommandProperties"),
                    new CommandParameterSpec("crm", CrmValue: "PrimaryControl"),
                    new CommandParameterSpec("crm", CrmValue: "PrimaryEntityTypeName")
                ]
                : [
                    new CommandParameterSpec("crm", CrmValue: "CommandProperties"),
                    new CommandParameterSpec("crm", CrmValue: "SelectedControl"),
                    new CommandParameterSpec("crm", CrmValue: "SelectedEntityTypeName")
                ];

        private static List<CommandParameterSpec> DefaultDynamicClickParameters(string surface) =>
            string.Equals(surface, "form", StringComparison.OrdinalIgnoreCase)
                ? [
                    new CommandParameterSpec("crm", CrmValue: "CommandProperties"),
                    new CommandParameterSpec("crm", CrmValue: "PrimaryControl"),
                    new CommandParameterSpec("crm", CrmValue: "PrimaryEntityTypeName"),
                    new CommandParameterSpec("crm", CrmValue: "PrimaryItemIds")
                ]
                : [
                    new CommandParameterSpec("crm", CrmValue: "CommandProperties"),
                    new CommandParameterSpec("crm", CrmValue: "SelectedControl"),
                    new CommandParameterSpec("crm", CrmValue: "SelectedEntityTypeName"),
                    new CommandParameterSpec("crm", CrmValue: "SelectedControlSelectedItemIds")
                ];

        public (string error, string hint, string summary) ExecuteHideFlyoutItem(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var (flyoutId, itemBtnId, itemCmdId, err, errHint) = ResolveFlyoutItemIds(ribbonDoc, entityName, op);
            if (err != null) return (err, errHint, null);

            var commandDefEl = ribbonDoc.Root
                ?.Element("CommandDefinitions")
                ?.Elements("CommandDefinition")
                .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, itemCmdId, StringComparison.OrdinalIgnoreCase));

            if (commandDefEl == null)
                return ($"CommandDefinition '{itemCmdId}' not found for item '{itemBtnId}'.",
                        "Use manage_commanding(resource='ribbon', action='buttons') to verify the flyout item.", null);

            var idScope = RibbonXmlHelpers.ResolveIdScope(entityName);
            var alwaysDisabledRuleId = $"devkit.{idScope}.AlwaysDisabled.EnableRule";

            var enableRulesInCmd = RibbonXmlHelpers.GetOrCreateElement(commandDefEl, "EnableRules");
            if (!enableRulesInCmd.Elements("EnableRule").Any(e =>
                string.Equals(e.Attribute("Id")?.Value, alwaysDisabledRuleId, StringComparison.OrdinalIgnoreCase)))
            {
                enableRulesInCmd.Add(new XElement("EnableRule", new XAttribute("Id", alwaysDisabledRuleId)));
            }

            var ruleDefsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "RuleDefinitions");
            var enableRulesDefEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "EnableRules");
            if (!enableRulesDefEl.Elements("EnableRule").Any(e =>
                string.Equals(e.Attribute("Id")?.Value, alwaysDisabledRuleId, StringComparison.OrdinalIgnoreCase)))
            {
                enableRulesDefEl.Add(new XElement("EnableRule",
                    new XAttribute("Id", alwaysDisabledRuleId),
                    new XElement("SelectionCountRule",
                        new XAttribute("Minimum", "9999"),
                        new XAttribute("Maximum", "9999"))));
            }

            return (null, null, $"hide_flyout_item: '{itemBtnId}' → AlwaysDisabled EnableRule injected into '{itemCmdId}'");
        }

        public (string error, string hint, string summary) ExecuteShowFlyoutItem(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var (flyoutId, itemBtnId, itemCmdId, err, errHint) = ResolveFlyoutItemIds(ribbonDoc, entityName, op);
            if (err != null) return (err, errHint, null);

            var idScope = RibbonXmlHelpers.ResolveIdScope(entityName);
            var alwaysDisabledRuleId = $"devkit.{idScope}.AlwaysDisabled.EnableRule";

            var commandDefEl = ribbonDoc.Root
                ?.Element("CommandDefinitions")
                ?.Elements("CommandDefinition")
                .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, itemCmdId, StringComparison.OrdinalIgnoreCase));

            commandDefEl?.Element("EnableRules")
                ?.Elements("EnableRule")
                .Where(e => string.Equals(e.Attribute("Id")?.Value, alwaysDisabledRuleId, StringComparison.OrdinalIgnoreCase))
                .ToList()
                .ForEach(e => e.Remove());

            var stillReferenced = ribbonDoc.Root
                ?.Descendants("CommandDefinition")
                .Any(cd => cd.Element("EnableRules")
                    ?.Elements("EnableRule")
                    .Any(er => string.Equals(er.Attribute("Id")?.Value, alwaysDisabledRuleId, StringComparison.OrdinalIgnoreCase)) == true) == true;

            if (!stillReferenced)
            {
                ribbonDoc.Root
                    ?.Element("RuleDefinitions")
                    ?.Element("EnableRules")
                    ?.Elements("EnableRule")
                    .Where(e => string.Equals(e.Attribute("Id")?.Value, alwaysDisabledRuleId, StringComparison.OrdinalIgnoreCase))
                    .ToList()
                    .ForEach(e => e.Remove());
            }

            return (null, null, $"show_flyout_item: '{itemBtnId}' → AlwaysDisabled EnableRule removed from '{itemCmdId}'");
        }

        private (string flyoutId, string itemBtnId, string itemCmdId, string error, string hint) ResolveFlyoutItemIds(
            XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var flyoutIdParam = RibbonXmlHelpers.GetJsonString(op, "flyout_id");
            var flyoutLabel = RibbonXmlHelpers.GetJsonString(op, "flyout_label");
            var itemLabel = RibbonXmlHelpers.GetJsonString(op, "item_label");

            if (string.IsNullOrWhiteSpace(itemLabel))
                return (null, null, null, "'item_label' is required to identify the flyout item.",
                    "Provide 'item_label' matching an existing flyout item label.");

            var idScope = RibbonXmlHelpers.ResolveIdScope(entityName);
            string flyoutId;
            XElement flyoutEl2;
            if (!string.IsNullOrWhiteSpace(flyoutIdParam))
            {
                flyoutId = flyoutIdParam.Trim();
                flyoutEl2 = ribbonDoc.Root?.Element("CustomActions")?.Descendants("FlyoutAnchor")
                    .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, flyoutId, StringComparison.OrdinalIgnoreCase));
            }
            else if (!string.IsNullOrWhiteSpace(flyoutLabel))
            {
                var slug = RibbonXmlHelpers.GenerateSlug(flyoutLabel);
                flyoutEl2 = ribbonDoc.Root?.Element("CustomActions")?.Descendants("FlyoutAnchor")
                    .FirstOrDefault(e =>
                        string.Equals(e.Attribute("LabelText")?.Value, flyoutLabel, StringComparison.OrdinalIgnoreCase) ||
                        (e.Attribute("Id")?.Value?.Contains($".{slug}.", StringComparison.OrdinalIgnoreCase) == true &&
                         e.Attribute("Id")?.Value?.EndsWith(".FlyoutAnchor", StringComparison.OrdinalIgnoreCase) == true));
                flyoutId = flyoutEl2?.Attribute("Id")?.Value ?? $"devkit.{idScope}.{RibbonXmlHelpers.GenerateSlug(flyoutLabel)}.FlyoutAnchor";
            }
            else
                return (null, null, null, "'flyout_id' or 'flyout_label' is required to identify the flyout.",
                    "Provide 'flyout_id' (or 'flyout_label') of an existing flyout; use manage_commanding(resource='ribbon', action='buttons') to list Ids.");

            if (flyoutEl2 == null)
                return (null, null, null, $"FlyoutAnchor '{flyoutId}' not found.",
                    "Use manage_commanding(resource='ribbon', action='buttons') to list flyout Ids.");

            var flyoutPrefix2 = flyoutId;
            var prefixStrip2 = $"devkit.{idScope}.";
            if (flyoutPrefix2.StartsWith(prefixStrip2, StringComparison.OrdinalIgnoreCase))
                flyoutPrefix2 = flyoutPrefix2.Substring(prefixStrip2.Length);
            if (flyoutPrefix2.EndsWith(".FlyoutAnchor", StringComparison.OrdinalIgnoreCase))
                flyoutPrefix2 = flyoutPrefix2.Substring(0, flyoutPrefix2.Length - ".FlyoutAnchor".Length);
            var itemSlug = RibbonXmlHelpers.GenerateSlug(itemLabel);
            var itemBtnId = $"devkit.{idScope}.{flyoutPrefix2}.{itemSlug}.Button";
            var itemCmdId = $"devkit.{idScope}.{flyoutPrefix2}.{itemSlug}.Command";

            var btnEl = flyoutEl2.Descendants("Button")
                .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, itemBtnId, StringComparison.OrdinalIgnoreCase));

            if (btnEl == null)
            {
                var existing = string.Join(", ", flyoutEl2.Descendants("Button").Select(b => b.Attribute("Id")?.Value ?? "?"));
                return (null, null, null, $"Item button '{itemBtnId}' not found in flyout.\nExisting items: {existing}",
                    "Check item_label against the existing items listed above.");
            }

            return (flyoutId, itemBtnId, itemCmdId, null, null);
        }

        private sealed class ParsedRulesAndTranslations
        {
            public bool HasEnableRules { get; init; }
            public List<XElement> EnableRules { get; init; }
            public bool HasDisplayRules { get; init; }
            public List<XElement> DisplayRules { get; init; }
            public bool HasPlatformRules { get; init; }
            public List<string> PlatformRuleIds { get; init; }
            public Dictionary<int, string> LabelTranslations { get; init; }
            public Dictionary<int, string> TooltipTitleTranslations { get; init; }
            public Dictionary<int, string> TooltipDescriptionTranslations { get; init; }

            public bool HasStructuredOrPlatformRules =>
                (HasEnableRules && EnableRules?.Count > 0) ||
                (HasDisplayRules && DisplayRules?.Count > 0) ||
                (HasPlatformRules && PlatformRuleIds?.Count > 0);
        }

        private (ParsedRulesAndTranslations Parsed, string Error, string Hint) ReadRulesAndTranslations(
            JsonElement element, string entityName, string scopePrefix)
        {
            string Prefix(string msg) => string.IsNullOrWhiteSpace(scopePrefix) ? msg : $"{scopePrefix}: {msg}";

            var (hasEnableRules, enableRules, enableErr, enableHint) = RibbonRuleBuilder.ReadEnableRules(element, entityName, _validation);
            if (enableErr != null) return (null, Prefix(enableErr), enableHint);

            var (hasDisplayRules, displayRules, displayErr, displayHint) = RibbonRuleBuilder.ReadDisplayRules(element, entityName, _validation);
            if (displayErr != null) return (null, Prefix(displayErr), displayHint);

            var (hasPlatformRules, platformRuleIds, platformErr, platformHint) = RibbonRuleBuilder.ReadPlatformEnableRules(element);
            if (platformErr != null) return (null, Prefix(platformErr), platformHint);

            var (labelTranslations, lblTransErr, lblTransHint) = RibbonXmlHelpers.ReadTranslations(element, "translations");
            if (lblTransErr != null) return (null, Prefix(lblTransErr), lblTransHint);

            var (ttTitleTranslations, ttTitleTransErr, ttTitleTransHint) = RibbonXmlHelpers.ReadTranslations(element, "tooltip_title_translations");
            if (ttTitleTransErr != null) return (null, Prefix(ttTitleTransErr), ttTitleTransHint);

            var (ttDescTranslations, ttDescTransErr, ttDescTransHint) = RibbonXmlHelpers.ReadTranslations(element, "tooltip_description_translations");
            if (ttDescTransErr != null) return (null, Prefix(ttDescTransErr), ttDescTransHint);

            return (new ParsedRulesAndTranslations
            {
                HasEnableRules = hasEnableRules,
                EnableRules = enableRules,
                HasDisplayRules = hasDisplayRules,
                DisplayRules = displayRules,
                HasPlatformRules = hasPlatformRules,
                PlatformRuleIds = platformRuleIds,
                LabelTranslations = labelTranslations,
                TooltipTitleTranslations = ttTitleTranslations,
                TooltipDescriptionTranslations = ttDescTranslations
            }, null, null);
        }

        private static void ApplyAddRulesToCommand(
            XElement ruleDefsEl,
            XElement commandEnableRulesEl,
            XElement commandDisplayRulesEl,
            string ruleIdPrefix,
            ParsedRulesAndTranslations parsed)
        {
            var structuredEnableRuleId = $"{ruleIdPrefix}.StructuredEnableRule";
            var structuredDisplayRuleId = $"{ruleIdPrefix}.StructuredDisplayRule";

            RibbonXmlHelpers.RemoveByIdInChild(ruleDefsEl, "EnableRules", "EnableRule", structuredEnableRuleId);
            RibbonXmlHelpers.RemoveByIdInChild(ruleDefsEl, "DisplayRules", "DisplayRule", structuredDisplayRuleId);

            if (parsed.HasEnableRules && parsed.EnableRules.Count > 0)
            {
                var enableRulesEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "EnableRules");
                enableRulesEl.Add(new XElement("EnableRule",
                    new XAttribute("Id", structuredEnableRuleId),
                    parsed.EnableRules));
                commandEnableRulesEl.Add(new XElement("EnableRule", new XAttribute("Id", structuredEnableRuleId)));
            }

            if (parsed.HasPlatformRules)
            {
                foreach (var pid in parsed.PlatformRuleIds)
                    commandEnableRulesEl.Add(new XElement("EnableRule", new XAttribute("Id", pid)));
            }

            NormalizeEnableRuleOrders(commandEnableRulesEl);

            if (parsed.HasDisplayRules && parsed.DisplayRules.Count > 0)
            {
                var displayRulesEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "DisplayRules");
                displayRulesEl.Add(new XElement("DisplayRule",
                    new XAttribute("Id", structuredDisplayRuleId),
                    parsed.DisplayRules));
                commandDisplayRulesEl.Add(new XElement("DisplayRule", new XAttribute("Id", structuredDisplayRuleId)));
            }
        }

        private static (string error, string hint) UpdateStructuredAndPlatformRules(
            XElement root,
            string ruleIdPrefix,
            string commandId,
            ParsedRulesAndTranslations parsed,
            List<string> updatedFields)
        {
            if (!parsed.HasEnableRules && !parsed.HasDisplayRules && !parsed.HasPlatformRules)
                return (null, null);

            var commandDefEl = root?.Element("CommandDefinitions")?.Elements("CommandDefinition")
                .FirstOrDefault(e => string.Equals((string)e.Attribute("Id"), commandId, StringComparison.OrdinalIgnoreCase));
            if (commandDefEl == null)
                return ($"CommandDefinition '{commandId}' not found.",
                        "Use manage_commanding(resource='ribbon', action='detail') to inspect the existing RibbonDiffXml.");

            var ruleDefsEl = RibbonXmlHelpers.GetOrCreateElement(root, "RuleDefinitions");

            if (parsed.HasEnableRules)
            {
                var structuredEnableRuleId = $"{ruleIdPrefix}.StructuredEnableRule";
                RibbonXmlHelpers.RemoveByIdInChild(ruleDefsEl, "EnableRules", "EnableRule", structuredEnableRuleId);
                var enableRulesInCmd = RibbonXmlHelpers.GetOrCreateElement(commandDefEl, "EnableRules");
                enableRulesInCmd.Elements("EnableRule")
                    .Where(e => string.Equals((string)e.Attribute("Id"), structuredEnableRuleId, StringComparison.OrdinalIgnoreCase))
                    .Remove();

                if (parsed.EnableRules.Count > 0)
                {
                    var enableRulesEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "EnableRules");
                    enableRulesEl.Add(new XElement("EnableRule",
                        new XAttribute("Id", structuredEnableRuleId),
                        parsed.EnableRules));
                    enableRulesInCmd.Add(new XElement("EnableRule", new XAttribute("Id", structuredEnableRuleId)));
                }
                updatedFields.Add("enable_rules");
            }

            if (parsed.HasPlatformRules)
            {
                var enableRulesInCmd = RibbonXmlHelpers.GetOrCreateElement(commandDefEl, "EnableRules");
                enableRulesInCmd.Elements("EnableRule")
                    .Where(e => RibbonRuleBuilder.IsPlatformRuleId((string)e.Attribute("Id")))
                    .Remove();
                foreach (var pid in parsed.PlatformRuleIds)
                    enableRulesInCmd.Add(new XElement("EnableRule", new XAttribute("Id", pid)));
                updatedFields.Add("platform_enable_rules");
            }

            if (parsed.HasEnableRules || parsed.HasPlatformRules)
            {
                var enableRulesInCmd = commandDefEl.Element("EnableRules");
                if (enableRulesInCmd != null)
                    NormalizeEnableRuleOrders(enableRulesInCmd);
            }

            if (parsed.HasDisplayRules)
            {
                var structuredDisplayRuleId = $"{ruleIdPrefix}.StructuredDisplayRule";
                RibbonXmlHelpers.RemoveByIdInChild(ruleDefsEl, "DisplayRules", "DisplayRule", structuredDisplayRuleId);
                var displayRulesInCmd = RibbonXmlHelpers.GetOrCreateElement(commandDefEl, "DisplayRules");
                displayRulesInCmd.Elements("DisplayRule")
                    .Where(e => string.Equals((string)e.Attribute("Id"), structuredDisplayRuleId, StringComparison.OrdinalIgnoreCase))
                    .Remove();

                if (parsed.DisplayRules.Count > 0)
                {
                    var displayRulesEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "DisplayRules");
                    displayRulesEl.Add(new XElement("DisplayRule",
                        new XAttribute("Id", structuredDisplayRuleId),
                        parsed.DisplayRules));
                    displayRulesInCmd.Add(new XElement("DisplayRule", new XAttribute("Id", structuredDisplayRuleId)));
                }
                updatedFields.Add("display_rules");
            }

            return (null, null);
        }

        private void UpsertControlLocLabels(
            XElement root,
            string controlId,
            string label,
            string tooltipTitle,
            string tooltipDesc,
            ParsedRulesAndTranslations parsed,
            bool mergeExisting,
            XElement controlEl = null,
            List<string> updatedFields = null)
        {
            if (!string.IsNullOrWhiteSpace(label) || (parsed.LabelTranslations?.Count > 0))
            {
                RibbonXmlHelpers.UpsertLocLabelTranslations(root, _lcid, $"{controlId}.LabelText", label, parsed.LabelTranslations, mergeExisting);
                RibbonXmlHelpers.UpsertLocLabelTranslations(root, _lcid, $"{controlId}.Alt", label, parsed.LabelTranslations, mergeExisting);
                if (updatedFields != null)
                {
                    if (!string.IsNullOrWhiteSpace(label)) updatedFields.Add("label");
                    if (parsed.LabelTranslations?.Count > 0) updatedFields.Add("translations");
                }
            }

            if (!string.IsNullOrWhiteSpace(tooltipTitle) || (parsed.TooltipTitleTranslations?.Count > 0))
            {
                RibbonXmlHelpers.UpsertLocLabelTranslations(root, _lcid, $"{controlId}.ToolTipTitle", tooltipTitle, parsed.TooltipTitleTranslations, mergeExisting);
                if (controlEl != null && controlEl.Attribute("ToolTipTitle") == null)
                    controlEl.Add(new XAttribute("ToolTipTitle", $"$LocLabels:{controlId}.ToolTipTitle"));
                updatedFields?.Add("tooltip_title");
            }

            if (!string.IsNullOrWhiteSpace(tooltipDesc) || (parsed.TooltipDescriptionTranslations?.Count > 0))
            {
                RibbonXmlHelpers.UpsertLocLabelTranslations(root, _lcid, $"{controlId}.ToolTipDescription", tooltipDesc, parsed.TooltipDescriptionTranslations, mergeExisting);
                if (controlEl != null && controlEl.Attribute("ToolTipDescription") == null)
                    controlEl.Add(new XAttribute("ToolTipDescription", $"$LocLabels:{controlId}.ToolTipDescription"));
                updatedFields?.Add("tooltip_description");
            }
        }

        private static void NormalizeEnableRuleOrders(XElement enableRulesInCommand)
        {
            var refs = enableRulesInCommand.Elements("EnableRule").ToList();
            if (refs.Count <= 1)
            {
                foreach (var r in refs) r.Attribute("Order")?.Remove();
                return;
            }
            for (var i = 0; i < refs.Count; i++)
                refs[i].SetAttributeValue("Order", (i + 1).ToString());
        }
    }
}
