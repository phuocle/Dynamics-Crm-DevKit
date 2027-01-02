using DynamicsCrm.DevKit.Cli.Mcp.Tools.Command;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon
{
    internal sealed class RibbonButtonOperations
    {
        private readonly IRibbonValidation _validation;
        private readonly int _lcid;

        public RibbonButtonOperations(IRibbonValidation validation, int lcid)
        {
            _validation = validation;
            _lcid = lcid;
        }

        public (string error, string hint, string summary) ExecuteAddButton(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var surface = RibbonXmlHelpers.GetJsonString(op, "surface");
            var label = RibbonXmlHelpers.GetJsonString(op, "label");
            var library = RibbonXmlHelpers.GetJsonString(op, "library");
            var function = RibbonXmlHelpers.GetJsonString(op, "function");
            var enableLibrary = RibbonXmlHelpers.GetJsonString(op, "enable_library");
            var enableFunction = RibbonXmlHelpers.GetJsonString(op, "enable_function");

            var (hasEnableRules, structuredEnableRules, enableRuleErr, enableRuleHint) = RibbonRuleBuilder.ReadEnableRules(op, entityName, _validation);
            if (enableRuleErr != null) return (enableRuleErr, enableRuleHint, null);
            var (hasDisplayRules, structuredDisplayRules, displayRuleErr, displayRuleHint) = RibbonRuleBuilder.ReadDisplayRules(op, entityName, _validation);
            if (displayRuleErr != null) return (displayRuleErr, displayRuleHint, null);
            var (hasPlatformRules, platformRuleIds, platformErr, platformHint) = RibbonRuleBuilder.ReadPlatformEnableRules(op);
            if (platformErr != null) return (platformErr, platformHint, null);
            var hasStructuredOrPlatformRules =
                (hasEnableRules && structuredEnableRules.Count > 0) ||
                (hasDisplayRules && structuredDisplayRules.Count > 0) ||
                (hasPlatformRules && platformRuleIds.Count > 0);

            var (hasUrlAction, isUrlClear, urlActionEl, urlErr, urlHint) = RibbonStructureOperations.ReadUrlAction(op, _validation, "add_button");
            if (urlErr != null) return (urlErr, urlHint, null);
            var hasEffectiveUrl = hasUrlAction && !isUrlClear && urlActionEl != null;

            var hasJsLib = !string.IsNullOrWhiteSpace(library);
            var hasJsFn = !string.IsNullOrWhiteSpace(function);

            if (string.IsNullOrWhiteSpace(surface))
                return ("add_button requires 'surface' (form, main_grid, or sub_grid).",
                        "Add \"surface\":\"form\" (valid: form, main_grid, sub_grid).", null);
            if (string.IsNullOrWhiteSpace(label))
                return ("add_button requires 'label' (button display text).",
                        "Add \"label\":\"<button display text>\".", null);
            if (!hasJsLib && (!hasEffectiveUrl || hasJsFn))
                return ("add_button requires 'library' (web resource JS file for button click).",
                        "Add \"library\":\"<web resource JS file>\" (or provide a 'url' action). Use manage_assets(resource='webresource', action='list') to find valid names.", null);
            if (!hasJsFn && (!hasEffectiveUrl || hasJsLib))
                return ("add_button requires 'function' (JavaScript function name for button click).",
                        "Add \"function\":\"<JavaScript function name>\" defined in the library (or provide a 'url' action).", null);

            var hasEnableLib = !string.IsNullOrWhiteSpace(enableLibrary);
            var hasEnableFn = !string.IsNullOrWhiteSpace(enableFunction);
            if (!hasEnableLib && ((!hasStructuredOrPlatformRules && !hasEffectiveUrl) || hasEnableFn))
                return ("add_button requires 'enable_library' (web resource JS file for enable rule).",
                        "Add \"enable_library\":\"<web resource JS file>\" for the enable rule. Use manage_assets(resource='webresource', action='list') to find valid names.", null);
            if (!hasEnableFn && ((!hasStructuredOrPlatformRules && !hasEffectiveUrl) || hasEnableLib))
                return ("add_button requires 'enable_function' (JavaScript function name for enable rule).",
                        "Add \"enable_function\":\"<JavaScript function name>\" for the enable rule.", null);

            surface = surface.Trim().ToLowerInvariant();
            if (!RibbonXmlHelpers.SurfaceLocationMap.ContainsKey(surface))
                return ($"Invalid surface '{surface}'.", "Valid: form, main_grid, sub_grid.", null);

            if (hasJsLib)
            {
                var libError = _validation.ValidateWebResourceExists(library);
                if (libError != null) return (libError, "Use manage_assets(resource='webresource', action='list') to find valid JS web resource names.", null);
            }
            if (hasEnableLib)
            {
                var enableLibError = _validation.ValidateWebResourceExists(enableLibrary);
                if (enableLibError != null) return (enableLibError, "Use manage_assets(resource='webresource', action='list') to find valid JS web resource names.", null);
            }
            var (dependencies, dependencyError, dependencyHint) = RibbonJavaScript.ReadDependencies(op, _validation);
            if (dependencyError != null) return (dependencyError, dependencyHint, null);

            var (labelTranslations, lblTransErr, lblTransHint) = RibbonXmlHelpers.ReadTranslations(op, "translations");
            if (lblTransErr != null) return (lblTransErr, lblTransHint, null);
            var (ttTitleTranslations, ttTitleTransErr, ttTitleTransHint) = RibbonXmlHelpers.ReadTranslations(op, "tooltip_title_translations");
            if (ttTitleTransErr != null) return (ttTitleTransErr, ttTitleTransHint, null);
            var (ttDescTranslations, ttDescTransErr, ttDescTransHint) = RibbonXmlHelpers.ReadTranslations(op, "tooltip_description_translations");
            if (ttDescTransErr != null) return (ttDescTransErr, ttDescTransHint, null);

            var modernImage = RibbonXmlHelpers.GetJsonString(op, "modern_image");
            var tooltipTitle = RibbonXmlHelpers.GetJsonString(op, "tooltip_title");
            var tooltipDesc = RibbonXmlHelpers.GetJsonString(op, "tooltip_description");
            var sequence = RibbonXmlHelpers.GetJsonInt(op, "sequence", 85);
            var selectionOptions = ReadSelectionCountOptions(op);
            if (selectionOptions.error != null)
                return (selectionOptions.error, "Pass integer values >= 0; selection_min must not exceed selection_max.", null);
            if (selectionOptions.hasRule && surface == "form")
                return ("add_button selection_min/selection_max are only supported for main_grid or sub_grid.",
                        "Use surface 'main_grid' or 'sub_grid' for selection_min/selection_max, or remove them.", null);

            if (!string.IsNullOrWhiteSpace(modernImage))
            {
                var imgError = _validation.ValidateWebResourceExists(modernImage);
                if (imgError != null) return (imgError, "Use manage_assets(resource='webresource', action='list') to find valid image web resources (e.g. svg).", null);
            }

            var idScope = RibbonXmlHelpers.ResolveIdScope(entityName);
            var slug = RibbonXmlHelpers.GenerateSlug(label);
            var btnSurfaceSuffix = surface == "form" ? "Form" : surface == "main_grid" ? "HomepageGrid" : "SubGrid";
            var customActionId = $"devkit.{idScope}.{slug}.{btnSurfaceSuffix}.CustomAction";
            var buttonId = $"devkit.{idScope}.{slug}.{btnSurfaceSuffix}.Button";
            var commandId = $"devkit.{idScope}.{slug}.{btnSurfaceSuffix}.Command";
            var enableRuleId = $"devkit.{idScope}.{slug}.{btnSurfaceSuffix}.EnableRule";

            var location = RibbonXmlHelpers.ResolveLocation(entityName, surface, op);
            var templateAlias = RibbonXmlHelpers.ResolveTemplateAlias(op);

            RibbonXmlHelpers.RemoveCustomActionByInnerElementId(ribbonDoc.Root, buttonId);
            RibbonXmlHelpers.RemoveById(ribbonDoc.Root, "CommandDefinitions", "CommandDefinition", commandId);

            var customActionsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "CustomActions");
            var effectiveTooltipTitleAttr = !string.IsNullOrWhiteSpace(tooltipTitle) || (ttTitleTranslations?.Count > 0) ? "1" : null;
            var effectiveTooltipDescAttr = !string.IsNullOrWhiteSpace(tooltipDesc) || (ttDescTranslations?.Count > 0) ? "1" : null;
            var buttonEl = RibbonXmlHelpers.BuildButtonElement(buttonId, commandId, effectiveTooltipTitleAttr, sequence, modernImage, effectiveTooltipDescAttr, templateAlias);

            customActionsEl.Add(new XElement("CustomAction",
                new XAttribute("Id", customActionId),
                new XAttribute("Location", location),
                new XAttribute("Sequence", sequence),
                new XElement("CommandUIDefinition", buttonEl)));

            var (clickParams, enableParams, paramErr, paramHint) = RibbonJavaScript.ReadClickAndEnableParameters(op, surface);
            if (paramErr != null) return (paramErr, paramHint, null);

            var commandDefsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "CommandDefinitions");
            var actionsEl = new XElement("Actions");
            if (hasJsLib && hasJsFn)
            {
                actionsEl.Add(RibbonJavaScript.DependencyActions(dependencies));
                var jsFunctionEl = new XElement("JavaScriptFunction",
                    new XAttribute("FunctionName", function),
                    new XAttribute("Library", $"$webresource:{library}"));
                foreach (var p in CommandParameterBuilder.ToRibbonXmlElements(clickParams)) jsFunctionEl.Add(p);
                actionsEl.Add(jsFunctionEl);
            }
            if (hasEffectiveUrl)
            {
                actionsEl.Add(urlActionEl);
            }

            var selectionEnableRuleIdForCleanup = surface is "main_grid" or "sub_grid"
                ? $"devkit.{idScope}.{slug}.{btnSurfaceSuffix}.EnableRuleSelectCount"
                : null;
            var selectionEnableRuleId = selectionOptions.hasRule ? selectionEnableRuleIdForCleanup : null;
            var legacySelectionEnableRuleId = surface == "sub_grid"
                ? $"devkit.{idScope}.{slug}.{btnSurfaceSuffix}.SelectionEnableRule"
                : null;
            var structuredEnableRuleId = $"devkit.{idScope}.{slug}.{btnSurfaceSuffix}.StructuredEnableRule";
            var structuredDisplayRuleId = $"devkit.{idScope}.{slug}.{btnSurfaceSuffix}.StructuredDisplayRule";

            var displayRulesInCommand = new XElement("DisplayRules");
            var enableRulesInCommand = new XElement("EnableRules");
            if (selectionEnableRuleId != null)
                enableRulesInCommand.Add(new XElement("EnableRule", new XAttribute("Id", selectionEnableRuleId)));
            if (hasEnableLib && hasEnableFn)
                enableRulesInCommand.Add(new XElement("EnableRule", new XAttribute("Id", enableRuleId)));
            if (hasEnableRules && structuredEnableRules.Count > 0)
                enableRulesInCommand.Add(new XElement("EnableRule", new XAttribute("Id", structuredEnableRuleId)));
            if (hasPlatformRules)
            {
                foreach (var pid in platformRuleIds)
                    enableRulesInCommand.Add(new XElement("EnableRule", new XAttribute("Id", pid)));
            }
            NormalizeEnableRuleOrders(enableRulesInCommand);

            if (hasDisplayRules && structuredDisplayRules.Count > 0)
                displayRulesInCommand.Add(new XElement("DisplayRule", new XAttribute("Id", structuredDisplayRuleId)));

            commandDefsEl.Add(new XElement("CommandDefinition",
                new XAttribute("Id", commandId),
                enableRulesInCommand,
                displayRulesInCommand,
                actionsEl));

            var ruleDefsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "RuleDefinitions");
            RibbonXmlHelpers.RemoveByIdInChild(ruleDefsEl, "EnableRules", "EnableRule", enableRuleId);
            RibbonXmlHelpers.RemoveByIdInChild(ruleDefsEl, "EnableRules", "EnableRule", structuredEnableRuleId);
            RibbonXmlHelpers.RemoveByIdInChild(ruleDefsEl, "DisplayRules", "DisplayRule", structuredDisplayRuleId);
            if (selectionEnableRuleIdForCleanup != null)
                RibbonXmlHelpers.RemoveByIdInChild(ruleDefsEl, "EnableRules", "EnableRule", selectionEnableRuleIdForCleanup);
            if (legacySelectionEnableRuleId != null)
                RibbonXmlHelpers.RemoveByIdInChild(ruleDefsEl, "EnableRules", "EnableRule", legacySelectionEnableRuleId);

            var enableRulesEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "EnableRules");
            if (hasEnableLib && hasEnableFn)
            {
                var enableCustomRuleEl = new XElement("CustomRule",
                    new XAttribute("FunctionName", enableFunction),
                    new XAttribute("Library", $"$webresource:{enableLibrary}"));
                foreach (var p in CommandParameterBuilder.ToRibbonXmlElements(enableParams)) enableCustomRuleEl.Add(p);
                enableRulesEl.Add(new XElement("EnableRule",
                    new XAttribute("Id", enableRuleId),
                    RibbonJavaScript.DependencyRules(dependencies),
                    enableCustomRuleEl));
            }
            else if (dependencies?.Count > 0)
            {
                enableRulesEl.Add(new XElement("EnableRule",
                    new XAttribute("Id", enableRuleId),
                    RibbonJavaScript.DependencyRules(dependencies)));
                if (!enableRulesInCommand.Elements("EnableRule").Any(e => string.Equals((string)e.Attribute("Id"), enableRuleId, StringComparison.OrdinalIgnoreCase)))
                {
                    enableRulesInCommand.Add(new XElement("EnableRule", new XAttribute("Id", enableRuleId)));
                    NormalizeEnableRuleOrders(enableRulesInCommand);
                }
            }

            if (selectionEnableRuleId != null)
            {
                RibbonXmlHelpers.RemoveByIdInChild(ruleDefsEl, "EnableRules", "EnableRule", selectionEnableRuleId);
                var countRuleEl = new XElement("SelectionCountRule");
                if (selectionOptions.min.HasValue)
                    countRuleEl.Add(new XAttribute("Minimum", selectionOptions.min.Value));
                if (selectionOptions.max.HasValue)
                    countRuleEl.Add(new XAttribute("Maximum", selectionOptions.max.Value));
                enableRulesEl.Add(new XElement("EnableRule",
                    new XAttribute("Id", selectionEnableRuleId),
                    countRuleEl));
            }

            if (hasEnableRules && structuredEnableRules.Count > 0)
            {
                enableRulesEl.Add(new XElement("EnableRule",
                    new XAttribute("Id", structuredEnableRuleId),
                    structuredEnableRules));
            }

            if (hasDisplayRules && structuredDisplayRules.Count > 0)
            {
                var displayRulesEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "DisplayRules");
                displayRulesEl.Add(new XElement("DisplayRule",
                    new XAttribute("Id", structuredDisplayRuleId),
                    structuredDisplayRules));
            }

            RibbonXmlHelpers.UpsertLocLabelTranslations(ribbonDoc.Root, _lcid, $"{buttonId}.LabelText", label, labelTranslations, mergeExisting: false);
            if (!string.IsNullOrWhiteSpace(tooltipTitle) || (ttTitleTranslations?.Count > 0))
                RibbonXmlHelpers.UpsertLocLabelTranslations(ribbonDoc.Root, _lcid, $"{buttonId}.ToolTipTitle", tooltipTitle, ttTitleTranslations, mergeExisting: false);
            if (!string.IsNullOrWhiteSpace(tooltipDesc) || (ttDescTranslations?.Count > 0))
                RibbonXmlHelpers.UpsertLocLabelTranslations(ribbonDoc.Root, _lcid, $"{buttonId}.ToolTipDescription", tooltipDesc, ttDescTranslations, mergeExisting: false);

            var clickDesc = hasJsFn && hasEffectiveUrl
                ? $"{function}+url"
                : hasEffectiveUrl
                    ? $"url({(string)urlActionEl.Attribute("Address")})"
                    : function;
            var enableDesc = hasEnableFn ? enableFunction : (hasStructuredOrPlatformRules ? "structured" : "none");
            return (null, null, $"add_button: '{label}' [{surface}] click={clickDesc} enable={enableDesc}");
        }

        public (string error, string hint, string summary) ExecuteUpdateButton(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var buttonId = RibbonXmlHelpers.GetJsonString(op, "button_id");
            var labelHint = RibbonXmlHelpers.GetJsonString(op, "label");
            // Option A: 'label' can be either an identifier (when no button_id) or the new value.
            // When identifying by 'label', the new label comes from the separate 'new_label' field.
            var identifiedByLabel = string.IsNullOrWhiteSpace(buttonId);

            if (string.IsNullOrWhiteSpace(buttonId))
            {
                if (string.IsNullOrWhiteSpace(labelHint))
                    return ("update_button requires 'button_id' or 'label' to identify the button.",
                            "Provide 'button_id' (see manage_commanding(resource='ribbon') action='buttons') or 'label' of an existing custom button.", null);

                var labelResolution = ResolveCustomButtonIdByLabel(ribbonDoc, labelHint);
                if (labelResolution.error != null)
                    return (labelResolution.error, labelResolution.hint, null);

                buttonId = labelResolution.buttonId;
                if (string.IsNullOrWhiteSpace(buttonId))
                {
                    var idScope = RibbonXmlHelpers.ResolveIdScope(entityName);
                    var slug = RibbonXmlHelpers.GenerateSlug(labelHint);
                    buttonId = $"devkit.{idScope}.{slug}.Button";
                }
            }

            var buttonEl = ribbonDoc.Root
                ?.Element("CustomActions")
                ?.Descendants("Button")
                .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, buttonId, StringComparison.OrdinalIgnoreCase));

            if (buttonEl == null)
                return ($"Button '{buttonId}' not found in existing RibbonDiffXml. " +
                        "This is likely an OOB (out-of-the-box) button. " +
                        "update_button only supports custom buttons defined in RibbonDiffXml. " +
                        "For OOB buttons, only hide_button and show_button are supported.",
                        "Use manage_commanding(resource='ribbon', action='buttons') to list custom Button Ids.", null);

            var commandId = buttonId.Replace(".Button", ".Command");
            var enableRuleId = buttonId.Replace(".Button", ".EnableRule");

            // Validate URL action up front before mutating ribbonDoc so invalid URLs leave XML untouched.
            var (hasUrlUpdate, isUrlClear, newUrlEl, urlErr, urlHint) = RibbonStructureOperations.ReadUrlAction(op, _validation, "update_button");
            if (urlErr != null) return (urlErr, urlHint, null);

            var updatedFields = new List<string>();

            // Label update: 'label' is the new value when identifying by button_id;
            // 'new_label' is the new value when identifying by label (lookup).
            var newLabel = identifiedByLabel
                ? RibbonXmlHelpers.GetJsonString(op, "new_label")
                : RibbonXmlHelpers.GetJsonString(op, "label");
            var (labelTranslations, lblTransErr, lblTransHint) = RibbonXmlHelpers.ReadTranslations(op, "translations");
            if (lblTransErr != null) return (lblTransErr, lblTransHint, null);
            if (!string.IsNullOrWhiteSpace(newLabel) || (labelTranslations?.Count > 0))
            {
                RibbonXmlHelpers.UpsertLocLabelTranslations(ribbonDoc.Root, _lcid, $"{buttonId}.LabelText", newLabel, labelTranslations, mergeExisting: true);
                if (!string.IsNullOrWhiteSpace(newLabel)) updatedFields.Add("label");
                if (labelTranslations?.Count > 0) updatedFields.Add("translations");
            }

            var newTooltipTitle = RibbonXmlHelpers.GetJsonString(op, "tooltip_title");
            var (ttTitleTranslations, ttTitleTransErr, ttTitleTransHint) = RibbonXmlHelpers.ReadTranslations(op, "tooltip_title_translations");
            if (ttTitleTransErr != null) return (ttTitleTransErr, ttTitleTransHint, null);
            if (!string.IsNullOrWhiteSpace(newTooltipTitle) || (ttTitleTranslations?.Count > 0))
            {
                RibbonXmlHelpers.UpsertLocLabelTranslations(ribbonDoc.Root, _lcid, $"{buttonId}.ToolTipTitle", newTooltipTitle, ttTitleTranslations, mergeExisting: true);
                if (buttonEl.Attribute("ToolTipTitle") == null)
                    buttonEl.Add(new XAttribute("ToolTipTitle", $"$LocLabels:{buttonId}.ToolTipTitle"));
                updatedFields.Add("tooltip_title");
            }

            var newTooltipDesc = RibbonXmlHelpers.GetJsonString(op, "tooltip_description");
            var (ttDescTranslations, ttDescTransErr, ttDescTransHint) = RibbonXmlHelpers.ReadTranslations(op, "tooltip_description_translations");
            if (ttDescTransErr != null) return (ttDescTransErr, ttDescTransHint, null);
            if (!string.IsNullOrWhiteSpace(newTooltipDesc) || (ttDescTranslations?.Count > 0))
            {
                RibbonXmlHelpers.UpsertLocLabelTranslations(ribbonDoc.Root, _lcid, $"{buttonId}.ToolTipDescription", newTooltipDesc, ttDescTranslations, mergeExisting: true);
                if (buttonEl.Attribute("ToolTipDescription") == null)
                    buttonEl.Add(new XAttribute("ToolTipDescription", $"$LocLabels:{buttonId}.ToolTipDescription"));
                updatedFields.Add("tooltip_description");
            }

            if (op.TryGetProperty("sequence", out _))
            {
                var newSeq = RibbonXmlHelpers.GetJsonInt(op, "sequence", 85);
                buttonEl.SetAttributeValue("Sequence", newSeq);
                buttonEl.Parent?.Parent?.SetAttributeValue("Sequence", newSeq);
                updatedFields.Add($"sequence={newSeq}");
            }

            var newModernImage = RibbonXmlHelpers.GetJsonString(op, "modern_image");
            if (!string.IsNullOrWhiteSpace(newModernImage))
            {
                var imgError = _validation.ValidateWebResourceExists(newModernImage);
                if (imgError != null) return (imgError, "Use manage_assets(resource='webresource', action='list') to find valid image web resources (e.g. svg).", null);
                buttonEl.SetAttributeValue("Image16by16", $"$webresource:{newModernImage}");
                buttonEl.SetAttributeValue("Image32by32", $"$webresource:{newModernImage}");
                buttonEl.SetAttributeValue("ModernImage", $"$webresource:{newModernImage}");
                updatedFields.Add("modern_image");
            }

            var (handlerError, handlerHint) = RibbonJavaScript.UpdateHandlers(ribbonDoc.Root, commandId, enableRuleId, op, _validation, updatedFields);
            if (handlerError != null) return (handlerError, handlerHint, null);

            if (hasUrlUpdate)
            {
                var cmdDef = ribbonDoc.Root?.Element("CommandDefinitions")?.Elements("CommandDefinition")
                    .FirstOrDefault(e => string.Equals((string)e.Attribute("Id"), commandId, StringComparison.OrdinalIgnoreCase));
                if (cmdDef == null)
                    return ($"CommandDefinition '{commandId}' not found for button '{buttonId}'.",
                            "Use manage_commanding(resource='ribbon', action='detail') to inspect the existing RibbonDiffXml.", null);

                var actionsEl = RibbonXmlHelpers.GetOrCreateElement(cmdDef, "Actions");
                if (isUrlClear)
                {
                    actionsEl.Elements("Url").Remove();
                    updatedFields.Add("url(cleared)");
                }
                else if (newUrlEl != null)
                {
                    var replaceActions = RibbonXmlHelpers.GetJsonBool(op, "replace_actions", false);
                    if (replaceActions)
                        actionsEl.RemoveNodes();
                    else
                        actionsEl.Elements("Url").Remove();

                    actionsEl.Add(newUrlEl);
                    updatedFields.Add("url");
                }
            }

            var (ruleUpdateErr, ruleUpdateHint) = UpdateStructuredAndPlatformRules(ribbonDoc.Root, entityName, buttonId, commandId, op, updatedFields);
            if (ruleUpdateErr != null) return (ruleUpdateErr, ruleUpdateHint, null);

            if (updatedFields.Count == 0)
                return ("update_button requires at least one updatable field.",
                        "Updatable fields: label, translations, library, function, parameters, url, enable_library, enable_function, enable_parameters, enable_rules, display_rules, platform_enable_rules, dependency_libraries, modern_image, tooltip_title, tooltip_description, sequence.",
                        null);

            return (null, null, $"update_button: '{buttonId}' updated [{string.Join(", ", updatedFields)}]");
        }

        private static (string buttonId, string error, string hint) ResolveCustomButtonIdByLabel(XDocument ribbonDoc, string label)
        {
            var buttons = ribbonDoc.Root
                ?.Element("CustomActions")
                ?.Descendants("Button")
                .Where(e => ButtonLabelMatches(ribbonDoc, e, label))
                .Select(e => e.Attribute("Id")?.Value)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? [];

            if (buttons.Count == 1)
                return (buttons[0], null, null);

            if (buttons.Count > 1)
                return (null,
                        $"Multiple custom buttons with label '{label}' found in existing RibbonDiffXml. Matches: {string.Join(", ", buttons)}",
                        "Use 'button_id' to identify the button.");

            return (null, null, null);
        }

        private static (bool hasRule, int? min, int? max, string error) ReadSelectionCountOptions(JsonElement op)
        {
            var min = ReadOptionalInt(op, "selection_min", out var minError);
            if (minError != null) return (false, null, null, minError);

            var max = ReadOptionalInt(op, "selection_max", out var maxError);
            if (maxError != null) return (false, null, null, maxError);

            if (!min.HasValue && !max.HasValue)
                return (false, null, null, null);

            if (min.HasValue && min.Value < 0)
                return (false, null, null, "add_button 'selection_min' must be greater than or equal to 0.");

            if (max.HasValue && max.Value < 0)
                return (false, null, null, "add_button 'selection_max' must be greater than or equal to 0.");

            if (min.HasValue && max.HasValue && min.Value > max.Value)
                return (false, null, null, "add_button 'selection_min' cannot be greater than 'selection_max'.");

            return (true, min, max, null);
        }

        private static int? ReadOptionalInt(JsonElement op, string propertyName, out string error)
        {
            error = null;
            if (!op.TryGetProperty(propertyName, out var property) || property.ValueKind == JsonValueKind.Null)
                return null;

            if (property.ValueKind != JsonValueKind.Number || !property.TryGetInt32(out var value))
            {
                error = $"add_button '{propertyName}' must be an integer.";
                return null;
            }

            return value;
        }

        private static bool ButtonLabelMatches(XDocument ribbonDoc, XElement buttonEl, string label)
        {
            var labelText = buttonEl.Attribute("LabelText")?.Value;
            if (string.Equals(labelText, label, StringComparison.OrdinalIgnoreCase))
                return true;

            const string locLabelPrefix = "$LocLabels:";
            if (string.IsNullOrWhiteSpace(labelText) ||
                !labelText.StartsWith(locLabelPrefix, StringComparison.OrdinalIgnoreCase))
                return false;

            var locLabelId = labelText.Substring(locLabelPrefix.Length);
            return ribbonDoc.Root
                ?.Element("LocLabels")
                ?.Elements("LocLabel")
                .Where(e => string.Equals(e.Attribute("Id")?.Value, locLabelId, StringComparison.OrdinalIgnoreCase))
                .Elements("Titles")
                .Elements("Title")
                .Any(e => string.Equals(e.Attribute("description")?.Value, label, StringComparison.OrdinalIgnoreCase)) == true;
        }

        public (string error, string hint, string summary) ExecuteHideButton(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var buttonId = RibbonXmlHelpers.GetJsonString(op, "button_id");
            if (string.IsNullOrWhiteSpace(buttonId))
                return ("hide_button requires 'button_id' (e.g. 'Mscrm.Form.v4_mcp.Deactivate').",
                        "Use manage_commanding(resource='ribbon', action='buttons') to see the Button Id column.",
                        null);

            buttonId = buttonId.Trim();
            var isOob = _validation.IsOobButton(entityName, buttonId);

            if (isOob)
            {
                var safeId = buttonId.Replace(".", "_").Replace(" ", "_");
                var hideActionId = $"devkit.{safeId}.Hide";

                ribbonDoc.Root
                    ?.Descendants("HideCustomAction")
                    .Where(e => string.Equals(e.Attribute("Location")?.Value, buttonId, StringComparison.OrdinalIgnoreCase))
                    .ToList()
                    .ForEach(e => e.Remove());

                var customActionsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "CustomActions");
                customActionsEl.Add(new XElement("HideCustomAction",
                    new XAttribute("HideActionId", hideActionId),
                    new XAttribute("Location", buttonId)));

                return (null, null, $"hide_button (OOB): '{buttonId}' → HideCustomAction added");
            }
            else
            {
                var buttonEl = ribbonDoc.Root
                    ?.Descendants("Button")
                    .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, buttonId, StringComparison.OrdinalIgnoreCase));

                if (buttonEl == null)
                    return ($"Button '{buttonId}' not found in RibbonDiffXml.",
                            "Use manage_commanding(resource='ribbon', action='buttons') to verify the Button Id.",
                            null);

                var commandId = buttonEl.Attribute("Command")?.Value;
                if (string.IsNullOrWhiteSpace(commandId))
                    return ($"Button '{buttonId}' has no Command attribute.",
                            "Use manage_commanding(resource='ribbon', action='buttons') to verify the Button Id; the button must have a CommandDefinition.", null);

                var commandDefEl = ribbonDoc.Root
                    ?.Element("CommandDefinitions")
                    ?.Elements("CommandDefinition")
                    .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, commandId, StringComparison.OrdinalIgnoreCase));

                if (commandDefEl == null)
                    return ($"CommandDefinition '{commandId}' not found for button '{buttonId}'.",
                            "Use manage_commanding(resource='ribbon', action='buttons') to verify the Button Id.", null);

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

                return (null, null, $"hide_button (custom): '{buttonId}' → AlwaysDisabled EnableRule injected into '{commandId}'");
            }
        }

        public (string error, string hint, string summary) ExecuteShowButton(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var buttonId = RibbonXmlHelpers.GetJsonString(op, "button_id");
            if (string.IsNullOrWhiteSpace(buttonId))
                return ("show_button requires 'button_id' (e.g. 'Mscrm.Form.v4_mcp.Deactivate').",
                        "Use manage_commanding(resource='ribbon', action='buttons') to see the Button Id column.",
                        null);

            buttonId = buttonId.Trim();
            var isOob = _validation.IsOobButton(entityName, buttonId);

            if (isOob)
            {
                var removed = ribbonDoc.Root
                    ?.Descendants("HideCustomAction")
                    .Where(e => string.Equals(e.Attribute("Location")?.Value, buttonId, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (removed == null || removed.Count == 0)
                    return (null, null, $"show_button (OOB): '{buttonId}' — no HideCustomAction found (button already visible)");

                removed.ForEach(e => e.Remove());
                return (null, null, $"show_button (OOB): '{buttonId}' → HideCustomAction removed");
            }
            else
            {
                var buttonEl = ribbonDoc.Root
                    ?.Descendants("Button")
                    .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, buttonId, StringComparison.OrdinalIgnoreCase));

                if (buttonEl == null)
                    return ($"Button '{buttonId}' not found in RibbonDiffXml.",
                            "Use manage_commanding(resource='ribbon', action='buttons') to verify the Button Id.", null);

                var commandId = buttonEl.Attribute("Command")?.Value;
                var commandDefEl = ribbonDoc.Root
                    ?.Element("CommandDefinitions")
                    ?.Elements("CommandDefinition")
                    .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, commandId, StringComparison.OrdinalIgnoreCase));

                var idScope = RibbonXmlHelpers.ResolveIdScope(entityName);
                var alwaysDisabledRuleId = $"devkit.{idScope}.AlwaysDisabled.EnableRule";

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

                return (null, null, $"show_button (custom): '{buttonId}' → AlwaysDisabled EnableRule removed from '{commandId}'");
            }
        }

        public (string error, string hint, string summary) ExecuteUncustomiseButton(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var buttonId = RibbonXmlHelpers.GetJsonString(op, "button_id")?.Trim();
            if (string.IsNullOrWhiteSpace(buttonId))
                return ("uncustomise_button requires 'button_id'.",
                        "Use manage_commanding(resource='ribbon', action='buttons') to find the Button Id to uncustomise.",
                        null);

            var root = ribbonDoc.Root;
            if (root == null)
                return (null, null, $"uncustomise_button: '{buttonId}' — no unmanaged customization found (already clean)");

            var removedHideCount = 0;
            var removedCustomActionCount = 0;
            var candidateCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var candidateLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                $"{buttonId}.LabelText",
                $"{buttonId}.ToolTipTitle",
                $"{buttonId}.ToolTipDescription"
            };

            var customActionsEl = root.Element("CustomActions");
            if (customActionsEl != null)
            {
                var hidesToRemove = customActionsEl.Elements("HideCustomAction")
                    .Where(e => string.Equals((string)e.Attribute("Location"), buttonId, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                removedHideCount = hidesToRemove.Count;
                foreach (var h in hidesToRemove) h.Remove();

                var customActionsToRemove = customActionsEl.Elements("CustomAction")
                    .Where(ca => ca.Descendants().Any(d =>
                        d.Name.LocalName is "Button" or "FlyoutAnchor" or "SplitButton" &&
                        string.Equals((string)d.Attribute("Id"), buttonId, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                removedCustomActionCount = customActionsToRemove.Count;

                foreach (var ca in customActionsToRemove)
                {
                    foreach (var ctrl in ca.Descendants().Where(d => d.Name.LocalName is "Button" or "FlyoutAnchor" or "SplitButton"))
                    {
                        var cmd = (string)ctrl.Attribute("Command");
                        if (!string.IsNullOrWhiteSpace(cmd)) candidateCommands.Add(cmd);
                        var populateCmd = (string)ctrl.Attribute("PopulateQueryCommand");
                        if (!string.IsNullOrWhiteSpace(populateCmd)) candidateCommands.Add(populateCmd);
                        foreach (var attr in ctrl.Attributes())
                        {
                            var val = attr.Value;
                            if (!string.IsNullOrWhiteSpace(val) && val.StartsWith("$LocLabels:", StringComparison.OrdinalIgnoreCase))
                                candidateLabels.Add(val.Substring("$LocLabels:".Length));
                        }
                    }
                    ca.Remove();
                }
            }

            // Also detect unmanaged OOB CommandDefinition overrides for this button (e.g. injected via add_oob_enable_rule).
            var oobCommandId = _validation.TryResolveButtonCommandId(entityName, buttonId);
            var hasOobCommandOverride = false;
            if (!string.IsNullOrWhiteSpace(oobCommandId) &&
                root.Element("CommandDefinitions")?.Elements("CommandDefinition")
                    .Any(c => string.Equals((string)c.Attribute("Id"), oobCommandId, StringComparison.OrdinalIgnoreCase)) == true)
            {
                candidateCommands.Add(oobCommandId);
                hasOobCommandOverride = true;
            }

            if (removedHideCount == 0 && removedCustomActionCount == 0 && !hasOobCommandOverride)
                return (null, null, $"uncustomise_button: '{buttonId}' — no unmanaged customization found (already clean)");

            var stillUsedCommands = new HashSet<string>(
                root.Element("CustomActions")?.Descendants()
                    .SelectMany(d => new[] { (string)d.Attribute("Command"), (string)d.Attribute("PopulateQueryCommand") })
                    .Where(c => !string.IsNullOrWhiteSpace(c)) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            var candidateEnableRules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var candidateDisplayRules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var removedCommandsCount = 0;

            var commandDefsEl = root.Element("CommandDefinitions");
            if (commandDefsEl != null)
            {
                foreach (var cmdId in candidateCommands.Where(c => !stillUsedCommands.Contains(c)))
                {
                    var matchingCmds = commandDefsEl.Elements("CommandDefinition")
                        .Where(c => string.Equals((string)c.Attribute("Id"), cmdId, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    foreach (var cmdEl in matchingCmds)
                    {
                        foreach (var er in cmdEl.Element("EnableRules")?.Elements("EnableRule") ?? Enumerable.Empty<XElement>())
                        {
                            var id = (string)er.Attribute("Id");
                            if (!string.IsNullOrWhiteSpace(id)) candidateEnableRules.Add(id);
                        }
                        foreach (var dr in cmdEl.Element("DisplayRules")?.Elements("DisplayRule") ?? Enumerable.Empty<XElement>())
                        {
                            var id = (string)dr.Attribute("Id");
                            if (!string.IsNullOrWhiteSpace(id)) candidateDisplayRules.Add(id);
                        }
                        cmdEl.Remove();
                        removedCommandsCount++;
                    }
                }
            }

            var stillUsedEnableRules = new HashSet<string>(
                root.Element("CommandDefinitions")?.Elements("CommandDefinition")
                    .SelectMany(c => c.Element("EnableRules")?.Elements("EnableRule") ?? Enumerable.Empty<XElement>())
                    .Select(r => (string)r.Attribute("Id"))
                    .Where(id => !string.IsNullOrWhiteSpace(id)) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);
            var stillUsedDisplayRules = new HashSet<string>(
                root.Element("CommandDefinitions")?.Elements("CommandDefinition")
                    .SelectMany(c => c.Element("DisplayRules")?.Elements("DisplayRule") ?? Enumerable.Empty<XElement>())
                    .Select(r => (string)r.Attribute("Id"))
                    .Where(id => !string.IsNullOrWhiteSpace(id)) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            var removedRulesCount = 0;
            var ruleDefsEl = root.Element("RuleDefinitions");
            if (ruleDefsEl != null)
            {
                foreach (var erId in candidateEnableRules.Where(id => !stillUsedEnableRules.Contains(id)))
                {
                    var toRemove = ruleDefsEl.Element("EnableRules")?.Elements("EnableRule")
                        .Where(e => string.Equals((string)e.Attribute("Id"), erId, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (toRemove != null)
                    {
                        foreach (var r in toRemove) { r.Remove(); removedRulesCount++; }
                    }
                }
                foreach (var drId in candidateDisplayRules.Where(id => !stillUsedDisplayRules.Contains(id)))
                {
                    var toRemove = (ruleDefsEl.Element("DisplayRules")?.Elements("DisplayRule") ?? Enumerable.Empty<XElement>())
                        .Concat(ruleDefsEl.Element("TabDisplayRules")?.Elements("DisplayRule") ?? Enumerable.Empty<XElement>())
                        .Where(e => string.Equals((string)e.Attribute("Id"), drId, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    foreach (var r in toRemove) { r.Remove(); removedRulesCount++; }
                }
            }

            var stillReferencedLabels = new HashSet<string>(
                root.Element("CustomActions")?.Descendants()
                    .SelectMany(d => d.Attributes())
                    .Select(a => a.Value)
                    .Where(v => !string.IsNullOrWhiteSpace(v) && v.StartsWith("$LocLabels:", StringComparison.OrdinalIgnoreCase))
                    .Select(v => v.Substring("$LocLabels:".Length)) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            var removedLabelsCount = 0;
            var locLabelsEl = root.Element("LocLabels");
            if (locLabelsEl != null)
            {
                var labelsToRemove = locLabelsEl.Elements("LocLabel")
                    .Where(l =>
                    {
                        var id = (string)l.Attribute("Id");
                        return !string.IsNullOrWhiteSpace(id) && candidateLabels.Contains(id) && !stillReferencedLabels.Contains(id);
                    })
                    .ToList();
                removedLabelsCount = labelsToRemove.Count;
                foreach (var l in labelsToRemove) l.Remove();
            }

            return (null, null,
                $"uncustomise_button: '{buttonId}' removed HideCustomAction={removedHideCount}, CustomAction={removedCustomActionCount}, CommandDefinition={removedCommandsCount}, Rules={removedRulesCount}, LocLabels={removedLabelsCount}");
        }

        // ── Operation: add_oob_enable_rule / remove_oob_enable_rule ─────

        public (string error, string hint, string summary) ExecuteAddOobEnableRule(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var commandId = RibbonXmlHelpers.GetJsonString(op, "command_id")?.Trim();
            var buttonId = RibbonXmlHelpers.GetJsonString(op, "button_id")?.Trim();

            if (string.IsNullOrWhiteSpace(commandId) && string.IsNullOrWhiteSpace(buttonId))
                return ("add_oob_enable_rule requires 'command_id' or 'button_id'.",
                        "Provide 'command_id' (e.g. 'Mscrm.RunReportReport') or 'button_id' from manage_commanding(resource='ribbon', action='buttons').", null);

            if (string.IsNullOrWhiteSpace(commandId))
            {
                commandId = ResolveCommandIdFromDocOrOob(ribbonDoc, entityName, buttonId);
                if (string.IsNullOrWhiteSpace(commandId))
                    return ($"Could not resolve OOB CommandDefinition ID for button '{buttonId}'.",
                            "Use manage_commanding(resource='ribbon', action='buttons') to inspect the button's 'command' field, or pass 'command_id' directly.", null);
            }

            var enableLibrary = RibbonXmlHelpers.GetJsonString(op, "enable_library")?.Trim();
            var enableFunction = RibbonXmlHelpers.GetJsonString(op, "enable_function")?.Trim();
            var hasEnableLib = !string.IsNullOrWhiteSpace(enableLibrary);
            var hasEnableFn = !string.IsNullOrWhiteSpace(enableFunction);
            if (hasEnableLib != hasEnableFn)
                return ("add_oob_enable_rule requires both 'enable_library' and 'enable_function' when configuring a JS CustomRule.",
                        "Provide both 'enable_library' and 'enable_function', or provide structured 'enable_rules'.", null);

            var (hasStructuredRules, structuredRules, structuredErr, structuredHint) = RibbonRuleBuilder.ReadEnableRules(op, entityName, _validation);
            if (structuredErr != null)
                return (structuredErr, structuredHint, null);

            if (!hasEnableLib && !(hasStructuredRules && structuredRules.Count > 0))
                return ("add_oob_enable_rule requires 'enable_library' + 'enable_function' or non-empty 'enable_rules'.",
                        "Provide 'enable_library' and 'enable_function' (or structured 'enable_rules').", null);

            if (hasEnableLib)
            {
                var enLibErr = _validation.ValidateWebResourceExists(enableLibrary);
                if (enLibErr != null)
                    return (enLibErr, RibbonJavaScript.WebResourceHint, null);
            }

            var (dependencies, depErr, depHint) = RibbonJavaScript.ReadDependencies(op, _validation);
            if (depErr != null)
                return (depErr, depHint, null);

            List<CommandParameterSpec> enableParams = [];
            if (op.TryGetProperty("enable_parameters", out var enParamProp))
            {
                var (parsed, err) = CommandParameterBuilder.Parse(enParamProp);
                if (err != null || parsed == null)
                    return (err ?? "Invalid enable_parameters.", "Pass enable_parameters as a JSON array of CrmParameter strings or typed static objects.", null);
                enableParams = parsed;
            }

            var defaultValue = RibbonXmlHelpers.GetJsonBool(op, "default", true);
            var preload = RibbonXmlHelpers.GetJsonBool(op, "preload", false);
            var explicitRuleId = RibbonXmlHelpers.GetJsonString(op, "enable_rule_id")?.Trim();

            var idScope = RibbonXmlHelpers.ResolveIdScope(entityName);
            var cmdSlug = RibbonXmlHelpers.GenerateSlug(commandId);
            var enableRuleId = !string.IsNullOrWhiteSpace(explicitRuleId)
                ? explicitRuleId
                : $"devkit.{idScope}.{cmdSlug}.OobEnableRule";

            var commandDefsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "CommandDefinitions");
            var cmdDefEl = commandDefsEl.Elements("CommandDefinition")
                .FirstOrDefault(e => string.Equals((string)e.Attribute("Id"), commandId, StringComparison.OrdinalIgnoreCase));

            if (cmdDefEl == null)
            {
                var oobCmd = _validation.TryGetOobCommandDefinition(entityName, commandId, out var lookupDiag);
                if (oobCmd == null)
                {
                    var hint = string.IsNullOrWhiteSpace(lookupDiag)
                        ? "Verify 'command_id' via manage_commanding(resource='ribbon', action='buttons') or check entity_name (use 'applicationribbon' for global commands)."
                        : $"ribboncommands lookup diagnostic: {lookupDiag}. Verify 'command_id' via manage_commanding(resource='ribbon', action='buttons') or check entity_name.";
                    return ($"OOB CommandDefinition '{commandId}' was not found in Dataverse ribboncommands for '{entityName}'.",
                            hint, null);
                }

                cmdDefEl = new XElement(oobCmd);
                cmdDefEl.SetAttributeValue("Id", commandId);
                EnsureCommandDefinitionChildOrder(cmdDefEl);
                commandDefsEl.Add(cmdDefEl);
            }
            else
            {
                EnsureCommandDefinitionChildOrder(cmdDefEl);
            }

            // Build or replace the <EnableRule Id="..."> definition under <RuleDefinitions><EnableRules>
            var ruleDefsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "RuleDefinitions");
            var enableRulesDefEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "EnableRules");
            RibbonXmlHelpers.RemoveByIdInChild(ruleDefsEl, "EnableRules", "EnableRule", enableRuleId);

            var ruleEl = new XElement("EnableRule", new XAttribute("Id", enableRuleId));
            var depList = dependencies ?? [];
            foreach (var depRule in RibbonJavaScript.DependencyRules(depList))
                ruleEl.Add(depRule);

            if (preload && hasEnableLib && !depList.Any(d => string.Equals(d, enableLibrary, StringComparison.OrdinalIgnoreCase)))
            {
                ruleEl.Add(new XElement("CustomRule",
                    new XAttribute("FunctionName", "isNaN"),
                    new XAttribute("Library", $"$webresource:{enableLibrary}"),
                    new XAttribute("Default", "true")));
            }

            if (hasStructuredRules && structuredRules.Count > 0)
            {
                foreach (var sr in structuredRules)
                    ruleEl.Add(sr);
            }

            if (hasEnableLib && hasEnableFn)
            {
                var customRuleEl = new XElement("CustomRule",
                    new XAttribute("FunctionName", enableFunction),
                    new XAttribute("Library", $"$webresource:{enableLibrary}"),
                    new XAttribute("Default", defaultValue ? "true" : "false"));
                foreach (var p in CommandParameterBuilder.ToRibbonXmlElements(enableParams))
                    customRuleEl.Add(p);
                ruleEl.Add(customRuleEl);
            }

            enableRulesDefEl.Add(ruleEl);

            // Append <EnableRule Id="..." /> reference to the CommandDefinition idempotently
            var cmdEnableRulesEl = cmdDefEl.Element("EnableRules");
            if (!cmdEnableRulesEl.Elements("EnableRule").Any(e =>
                string.Equals((string)e.Attribute("Id"), enableRuleId, StringComparison.OrdinalIgnoreCase)))
            {
                cmdEnableRulesEl.Add(new XElement("EnableRule", new XAttribute("Id", enableRuleId)));
            }

            var ruleDesc = hasEnableFn ? enableFunction : "structured";
            return (null, null, $"add_oob_enable_rule: '{commandId}' → EnableRule '{enableRuleId}' ({ruleDesc})");
        }

        public (string error, string hint, string summary) ExecuteRemoveOobEnableRule(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var commandId = RibbonXmlHelpers.GetJsonString(op, "command_id")?.Trim();
            var buttonId = RibbonXmlHelpers.GetJsonString(op, "button_id")?.Trim();
            var explicitRuleId = RibbonXmlHelpers.GetJsonString(op, "enable_rule_id")?.Trim();

            if (string.IsNullOrWhiteSpace(commandId) && string.IsNullOrWhiteSpace(buttonId))
                return ("remove_oob_enable_rule requires 'command_id' or 'button_id'.",
                        "Provide 'command_id' (e.g. 'Mscrm.RunReportReport') or 'button_id'.", null);

            if (string.IsNullOrWhiteSpace(commandId))
            {
                commandId = ResolveCommandIdFromDocOrOob(ribbonDoc, entityName, buttonId);
                if (string.IsNullOrWhiteSpace(commandId))
                    return ($"Could not resolve OOB CommandDefinition ID for button '{buttonId}'.",
                            "Use manage_commanding(resource='ribbon', action='buttons') to inspect the button's 'command' field, or pass 'command_id' directly.", null);
            }

            var root = ribbonDoc.Root;
            var cmdDefEl = root?.Element("CommandDefinitions")?.Elements("CommandDefinition")
                .FirstOrDefault(e => string.Equals((string)e.Attribute("Id"), commandId, StringComparison.OrdinalIgnoreCase));

            if (cmdDefEl == null)
                return (null, null, $"remove_oob_enable_rule: '{commandId}' — no unmanaged CommandDefinition override found (already clean)");

            var candidateEnableRules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var candidateDisplayRules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var removedCommandOverride = false;

            if (!string.IsNullOrWhiteSpace(explicitRuleId))
            {
                var refsToRemove = cmdDefEl.Element("EnableRules")?.Elements("EnableRule")
                    .Where(e => string.Equals((string)e.Attribute("Id"), explicitRuleId, StringComparison.OrdinalIgnoreCase))
                    .ToList() ?? [];
                foreach (var r in refsToRemove) r.Remove();
                candidateEnableRules.Add(explicitRuleId);

                // If no custom (non-Mscrm.) EnableRule references remain on this OOB command override, remove the override itself.
                var remainingRuleIds = cmdDefEl.Element("EnableRules")?.Elements("EnableRule")
                    .Select(e => (string)e.Attribute("Id"))
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .ToList() ?? [];
                var hasRemainingCustomRule = remainingRuleIds.Any(id => !id.StartsWith("Mscrm.", StringComparison.OrdinalIgnoreCase));
                var usedByCustomAction = root.Element("CustomActions")?.Descendants()
                    .Any(d => string.Equals((string)d.Attribute("Command"), commandId, StringComparison.OrdinalIgnoreCase) ||
                              string.Equals((string)d.Attribute("PopulateQueryCommand"), commandId, StringComparison.OrdinalIgnoreCase)) == true;
                if (!hasRemainingCustomRule && !usedByCustomAction)
                {
                    foreach (var er in cmdDefEl.Element("EnableRules")?.Elements("EnableRule") ?? Enumerable.Empty<XElement>())
                    {
                        var id = (string)er.Attribute("Id");
                        if (!string.IsNullOrWhiteSpace(id)) candidateEnableRules.Add(id);
                    }
                    foreach (var dr in cmdDefEl.Element("DisplayRules")?.Elements("DisplayRule") ?? Enumerable.Empty<XElement>())
                    {
                        var id = (string)dr.Attribute("Id");
                        if (!string.IsNullOrWhiteSpace(id)) candidateDisplayRules.Add(id);
                    }
                    cmdDefEl.Remove();
                    removedCommandOverride = true;
                }
            }
            else
            {
                foreach (var er in cmdDefEl.Element("EnableRules")?.Elements("EnableRule") ?? Enumerable.Empty<XElement>())
                {
                    var id = (string)er.Attribute("Id");
                    if (!string.IsNullOrWhiteSpace(id)) candidateEnableRules.Add(id);
                }
                foreach (var dr in cmdDefEl.Element("DisplayRules")?.Elements("DisplayRule") ?? Enumerable.Empty<XElement>())
                {
                    var id = (string)dr.Attribute("Id");
                    if (!string.IsNullOrWhiteSpace(id)) candidateDisplayRules.Add(id);
                }
                cmdDefEl.Remove();
                removedCommandOverride = true;
            }

            // Remove unreferenced rule definitions
            var stillUsedEnableRules = new HashSet<string>(
                root.Element("CommandDefinitions")?.Elements("CommandDefinition")
                    .SelectMany(c => c.Element("EnableRules")?.Elements("EnableRule") ?? Enumerable.Empty<XElement>())
                    .Select(r => (string)r.Attribute("Id"))
                    .Where(id => !string.IsNullOrWhiteSpace(id)) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);
            var stillUsedDisplayRules = new HashSet<string>(
                root.Element("CommandDefinitions")?.Elements("CommandDefinition")
                    .SelectMany(c => c.Element("DisplayRules")?.Elements("DisplayRule") ?? Enumerable.Empty<XElement>())
                    .Select(r => (string)r.Attribute("Id"))
                    .Where(id => !string.IsNullOrWhiteSpace(id)) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            var removedRulesCount = 0;
            var ruleDefsEl = root.Element("RuleDefinitions");
            if (ruleDefsEl != null)
            {
                foreach (var erId in candidateEnableRules.Where(id => !stillUsedEnableRules.Contains(id)))
                {
                    var toRemove = ruleDefsEl.Element("EnableRules")?.Elements("EnableRule")
                        .Where(e => string.Equals((string)e.Attribute("Id"), erId, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (toRemove != null)
                        foreach (var r in toRemove) { r.Remove(); removedRulesCount++; }
                }
                foreach (var drId in candidateDisplayRules.Where(id => !stillUsedDisplayRules.Contains(id)))
                {
                    var toRemove = ruleDefsEl.Element("DisplayRules")?.Elements("DisplayRule")
                        .Where(e => string.Equals((string)e.Attribute("Id"), drId, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (toRemove != null)
                        foreach (var r in toRemove) { r.Remove(); removedRulesCount++; }
                }
            }

            var detail = removedCommandOverride
                ? $"removed CommandDefinition override and {removedRulesCount} unreferenced rule(s)"
                : $"removed EnableRule '{explicitRuleId}' ({removedRulesCount} rule definition(s) cleaned)";
            return (null, null, $"remove_oob_enable_rule: '{commandId}' → {detail}");
        }

        private string ResolveCommandIdFromDocOrOob(XDocument ribbonDoc, string entityName, string buttonId)
        {
            var ctrlInDoc = ribbonDoc.Root?.Element("CustomActions")?.Descendants()
                .FirstOrDefault(d =>
                    d.Name.LocalName is "Button" or "FlyoutAnchor" or "SplitButton" &&
                    string.Equals((string)d.Attribute("Id"), buttonId, StringComparison.OrdinalIgnoreCase));
            var fromDoc = ((string)ctrlInDoc?.Attribute("Command"))?.Trim();
            if (!string.IsNullOrWhiteSpace(fromDoc))
                return fromDoc;
            return _validation.TryResolveButtonCommandId(entityName, buttonId);
        }

        private static void EnsureCommandDefinitionChildOrder(XElement cmdDefEl)
        {
            var enableRules = cmdDefEl.Element("EnableRules") ?? new XElement("EnableRules");
            var displayRules = cmdDefEl.Element("DisplayRules") ?? new XElement("DisplayRules");
            var actions = cmdDefEl.Element("Actions") ?? new XElement("Actions");
            var others = cmdDefEl.Elements()
                .Where(e => e != enableRules && e != displayRules && e != actions)
                .ToList();
            cmdDefEl.RemoveNodes();
            cmdDefEl.Add(enableRules, displayRules, actions);
            foreach (var other in others)
                cmdDefEl.Add(other);
        }

        private (string error, string hint) UpdateStructuredAndPlatformRules(
            XElement root, string entityName, string buttonId, string commandId, JsonElement op, List<string> updatedFields)
        {
            var (hasEnableRules, structuredEnableRules, enableRuleErr, enableRuleHint) = RibbonRuleBuilder.ReadEnableRules(op, entityName, _validation);
            if (enableRuleErr != null) return (enableRuleErr, enableRuleHint);
            var (hasDisplayRules, structuredDisplayRules, displayRuleErr, displayRuleHint) = RibbonRuleBuilder.ReadDisplayRules(op, entityName, _validation);
            if (displayRuleErr != null) return (displayRuleErr, displayRuleHint);
            var (hasPlatformRules, platformRuleIds, platformErr, platformHint) = RibbonRuleBuilder.ReadPlatformEnableRules(op);
            if (platformErr != null) return (platformErr, platformHint);

            if (!hasEnableRules && !hasDisplayRules && !hasPlatformRules)
                return (null, null);

            var commandDefEl = root?.Element("CommandDefinitions")?.Elements("CommandDefinition")
                .FirstOrDefault(e => string.Equals((string)e.Attribute("Id"), commandId, StringComparison.OrdinalIgnoreCase));
            if (commandDefEl == null)
                return ($"CommandDefinition '{commandId}' not found for button '{buttonId}'.",
                        "Use manage_commanding(resource='ribbon', action='detail') to inspect the existing RibbonDiffXml.");

            var ruleDefsEl = RibbonXmlHelpers.GetOrCreateElement(root, "RuleDefinitions");

            if (hasEnableRules)
            {
                var structuredEnableRuleId = buttonId.Replace(".Button", ".StructuredEnableRule");
                RibbonXmlHelpers.RemoveByIdInChild(ruleDefsEl, "EnableRules", "EnableRule", structuredEnableRuleId);
                var enableRulesInCmd = RibbonXmlHelpers.GetOrCreateElement(commandDefEl, "EnableRules");
                enableRulesInCmd.Elements("EnableRule")
                    .Where(e => string.Equals((string)e.Attribute("Id"), structuredEnableRuleId, StringComparison.OrdinalIgnoreCase))
                    .Remove();

                if (structuredEnableRules.Count > 0)
                {
                    var enableRulesEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "EnableRules");
                    enableRulesEl.Add(new XElement("EnableRule",
                        new XAttribute("Id", structuredEnableRuleId),
                        structuredEnableRules));
                    enableRulesInCmd.Add(new XElement("EnableRule", new XAttribute("Id", structuredEnableRuleId)));
                }
                updatedFields.Add("enable_rules");
            }

            if (hasPlatformRules)
            {
                var enableRulesInCmd = RibbonXmlHelpers.GetOrCreateElement(commandDefEl, "EnableRules");
                enableRulesInCmd.Elements("EnableRule")
                    .Where(e => RibbonRuleBuilder.IsPlatformRuleId((string)e.Attribute("Id")))
                    .Remove();
                foreach (var pid in platformRuleIds)
                    enableRulesInCmd.Add(new XElement("EnableRule", new XAttribute("Id", pid)));
                updatedFields.Add("platform_enable_rules");
            }

            if (hasEnableRules || hasPlatformRules)
            {
                var enableRulesInCmd = commandDefEl.Element("EnableRules");
                if (enableRulesInCmd != null)
                    NormalizeEnableRuleOrders(enableRulesInCmd);
            }

            if (hasDisplayRules)
            {
                var structuredDisplayRuleId = buttonId.Replace(".Button", ".StructuredDisplayRule");
                RibbonXmlHelpers.RemoveByIdInChild(ruleDefsEl, "DisplayRules", "DisplayRule", structuredDisplayRuleId);
                var displayRulesInCmd = RibbonXmlHelpers.GetOrCreateElement(commandDefEl, "DisplayRules");
                displayRulesInCmd.Elements("DisplayRule")
                    .Where(e => string.Equals((string)e.Attribute("Id"), structuredDisplayRuleId, StringComparison.OrdinalIgnoreCase))
                    .Remove();

                if (structuredDisplayRules.Count > 0)
                {
                    var displayRulesEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "DisplayRules");
                    displayRulesEl.Add(new XElement("DisplayRule",
                        new XAttribute("Id", structuredDisplayRuleId),
                        structuredDisplayRules));
                    displayRulesInCmd.Add(new XElement("DisplayRule", new XAttribute("Id", structuredDisplayRuleId)));
                }
                updatedFields.Add("display_rules");
            }

            return (null, null);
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
