using DynamicsCrm.DevKit.Cli.Mcp.Tools.Command;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon
{
    /// <summary>
    /// Parses and compiles structured RibbonDiffXml EnableRules, DisplayRules, and platform EnableRule references.
    /// </summary>
    internal static class RibbonRuleBuilder
    {
        private static readonly Dictionary<string, string> PlatformRuleMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Mscrm.ShowOnGridAndQuickAction"] = "Mscrm.ShowOnGridAndQuickAction",
            ["Mscrm.ShowOnGrid"] = "Mscrm.ShowOnGrid",
            ["Mscrm.ShowOnQuickAction"] = "Mscrm.ShowOnQuickAction"
        };

        private static readonly HashSet<string> PlatformRuleIds = new(PlatformRuleMap.Values, StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, string> FormStates = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Create"] = "Create",
            ["Existing"] = "Existing",
            ["ReadOnly"] = "ReadOnly",
            ["Disabled"] = "Disabled",
            ["BulkEdit"] = "BulkEdit"
        };

        private static readonly Dictionary<string, string> PrivilegeTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Create"] = "Create",
            ["Read"] = "Read",
            ["Write"] = "Write",
            ["Delete"] = "Delete",
            ["Assign"] = "Assign",
            ["Share"] = "Share",
            ["Append"] = "Append",
            ["AppendTo"] = "AppendTo"
        };

        private static readonly Dictionary<string, string> PrivilegeDepths = new(StringComparer.OrdinalIgnoreCase)
        {
            ["None"] = "None",
            ["Basic"] = "Basic",
            ["Local"] = "Local",
            ["Deep"] = "Deep",
            ["Global"] = "Global"
        };

        private static readonly Dictionary<string, string> AppliesToAll = new(StringComparer.OrdinalIgnoreCase)
        {
            ["PrimaryEntity"] = "PrimaryEntity",
            ["SelectedEntity"] = "SelectedEntity"
        };

        private static readonly Dictionary<string, string> CrmClientTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Web"] = "Web",
            ["Outlook"] = "Outlook"
        };

        private static readonly Dictionary<string, string> EntityPropertyNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ["DuplicateDetectionEnabled"] = "DuplicateDetectionEnabled",
            ["GridFiltersEnabled"] = "GridFiltersEnabled",
            ["HasStateCode"] = "HasStateCode",
            ["IsConnectionsEnabled"] = "IsConnectionsEnabled",
            ["MailMergeEnabled"] = "MailMergeEnabled",
            ["WorksWithQueue"] = "WorksWithQueue",
            ["HasActivities"] = "HasActivities",
            ["IsActivity"] = "IsActivity",
            ["HasNotes"] = "HasNotes",
            ["IsCustomizable"] = "IsCustomizable",
            ["IsActivityParty"] = "IsActivityParty",
            ["HasEmailAddresses"] = "HasEmailAddresses",
            ["IsChildEntity"] = "IsChildEntity",
            ["IsImportable"] = "IsImportable",
            ["IsEnabledForCharts"] = "IsEnabledForCharts",
            ["IsBusinessProcessEnabled"] = "IsBusinessProcessEnabled",
            ["HasFeedback"] = "HasFeedback",
            ["IsBPFEntity"] = "IsBPFEntity"
        };

        internal static readonly IReadOnlyCollection<string> SupportedEnableRuleKinds = new[]
        {
            "FormStateRule",
            "ValueRule",
            "RecordPrivilegeRule",
            "SelectionCountRule",
            "CustomRule",
            "PageRule",
            "CrmClientTypeRule"
        };

        internal static readonly IReadOnlyCollection<string> SupportedDisplayRuleKinds = new[]
        {
            "FormStateRule",
            "ValueRule",
            "EntityPrivilegeRule",
            "PageRule",
            "CrmClientTypeRule",
            "EntityPropertyRule",
            "MiscellaneousPrivilegeRule"
        };

        internal sealed record RibbonRuleSchemaCatalog(
            IReadOnlyList<string> SchemaEnableRules,
            IReadOnlyList<string> SchemaDisplayRules,
            IReadOnlyList<string> SupportedEnableRules,
            IReadOnlyList<string> SupportedDisplayRules,
            IReadOnlyDictionary<string, string> UnsupportedEnableRulesByCategory,
            IReadOnlyDictionary<string, string> UnsupportedDisplayRulesByCategory);

        internal static RibbonRuleSchemaCatalog CompareWithSchema()
        {
            var (schemaEnable, schemaDisplay) = RibbonValidation.ExtractSchemaRuleGroups();
            var supportedEnableSet = new HashSet<string>(SupportedEnableRuleKinds, StringComparer.Ordinal);
            var supportedDisplaySet = new HashSet<string>(SupportedDisplayRuleKinds, StringComparer.Ordinal);

            var unsupportedEnable = schemaEnable
                .Where(r => !supportedEnableSet.Contains(r))
                .OrderBy(r => r, StringComparer.Ordinal)
                .ToDictionary(r => r, ClassifyUnsupportedSchemaRule, StringComparer.Ordinal);

            var unsupportedDisplay = schemaDisplay
                .Where(r => !supportedDisplaySet.Contains(r))
                .OrderBy(r => r, StringComparer.Ordinal)
                .ToDictionary(r => r, ClassifyUnsupportedSchemaRule, StringComparer.Ordinal);

            return new RibbonRuleSchemaCatalog(
                schemaEnable.OrderBy(r => r, StringComparer.Ordinal).ToList(),
                schemaDisplay.OrderBy(r => r, StringComparer.Ordinal).ToList(),
                SupportedEnableRuleKinds.Where(schemaEnable.Contains).OrderBy(r => r, StringComparer.Ordinal).ToList(),
                SupportedDisplayRuleKinds.Where(schemaDisplay.Contains).OrderBy(r => r, StringComparer.Ordinal).ToList(),
                unsupportedEnable,
                unsupportedDisplay);
        }

        private static string ClassifyUnsupportedSchemaRule(string ruleName)
        {
            if (ruleName.StartsWith("HideIf", StringComparison.Ordinal) ||
                ruleName.StartsWith("HideFor", StringComparison.Ordinal) ||
                ruleName.Equals("IsExportToExcelOnlineEnabledRule", StringComparison.Ordinal) ||
                ruleName.Equals("FeatureControlRule", StringComparison.Ordinal))
            {
                return "InternalMscrm (CRM 2015/2016/v8+ internal platform rule — preserved as-is in XML, not exposed in builder)";
            }

            if (ruleName.Contains("Outlook", StringComparison.Ordinal) ||
                ruleName.Equals("CrmOfflineAccessStateRule", StringComparison.Ordinal) ||
                ruleName.Equals("SkuRule", StringComparison.Ordinal))
            {
                return "LegacyOutlookOrOnPrem (CRM 2011/2013/2015 Outlook/On-Premises rule — preserved as-is in XML)";
            }

            return "VersionedStandard (CRM 2011/2013/2015/v9 standard schema rule — preserved as-is in XML)";
        }

        internal static bool IsPlatformRuleId(string id) =>
            !string.IsNullOrWhiteSpace(id) && PlatformRuleIds.Contains(id);

        internal static (bool HasProperty, List<string> RuleIds, string Error, string Hint) ReadPlatformEnableRules(JsonElement op)
        {
            if (!op.TryGetProperty("platform_enable_rules", out var prop))
                return (false, null, null, null);
            if (prop.ValueKind != JsonValueKind.Array)
                return (true, null, "'platform_enable_rules' must be a JSON array.",
                    $"Valid values: {string.Join(", ", PlatformRuleMap.Values)}.");

            var ids = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in prop.EnumerateArray())
            {
                var raw = item.ValueKind == JsonValueKind.String ? item.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(raw) || !PlatformRuleMap.TryGetValue(raw, out var canonical))
                    return (true, null,
                        $"Unknown platform_enable_rules entry '{raw}'.",
                        $"Valid values: {string.Join(", ", PlatformRuleMap.Values)}.");
                if (seen.Add(canonical))
                    ids.Add(canonical);
            }

            return (true, ids, null, null);
        }

        internal static (bool HasProperty, List<XElement> Elements, string Error, string Hint) ReadEnableRules(
            JsonElement op, string entityName, IRibbonValidation validation) =>
            ReadRuleArray(op, "enable_rules", isEnableContext: true, entityName, validation);

        internal static (bool HasProperty, List<XElement> Elements, string Error, string Hint) ReadDisplayRules(
            JsonElement op, string entityName, IRibbonValidation validation) =>
            ReadRuleArray(op, "display_rules", isEnableContext: false, entityName, validation);

        private static (bool HasProperty, List<XElement> Elements, string Error, string Hint) ReadRuleArray(
            JsonElement op, string propertyName, bool isEnableContext, string entityName, IRibbonValidation validation)
        {
            if (!op.TryGetProperty(propertyName, out var prop))
                return (false, null, null, null);
            if (prop.ValueKind != JsonValueKind.Array)
                return (true, null, $"'{propertyName}' must be a JSON array of rule objects.",
                    "Pass rule objects with 'kind' (FormStateRule, ValueRule, EntityPrivilegeRule, RecordPrivilegeRule, SelectionCountRule, CustomRule, PageRule, CrmClientTypeRule, EntityPropertyRule, MiscellaneousPrivilegeRule, OrRule).");

            var elements = new List<XElement>();
            var idx = 0;
            foreach (var item in prop.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    return (true, null, $"'{propertyName}[{idx}]' must be a JSON object.",
                        "Each rule must be an object with 'kind'.");

                var (el, err, hint) = BuildRuleStep(item, $"{propertyName}[{idx}]", isEnableContext, allowOrRule: true, entityName, validation);
                if (err != null) return (true, null, err, hint);
                elements.Add(el);
                idx++;
            }

            return (true, elements, null, null);
        }

        private static (XElement Element, string Error, string Hint) BuildRuleStep(
            JsonElement ruleObj,
            string path,
            bool isEnableContext,
            bool allowOrRule,
            string entityName,
            IRibbonValidation validation)
        {
            var kind = RibbonXmlHelpers.GetJsonString(ruleObj, "kind")?.Trim();
            if (string.IsNullOrWhiteSpace(kind))
                return (null, $"{path}: 'kind' is required.",
                    "Valid kinds: FormStateRule, ValueRule, EntityPrivilegeRule, RecordPrivilegeRule, SelectionCountRule, CustomRule, PageRule, CrmClientTypeRule, EntityPropertyRule, MiscellaneousPrivilegeRule, OrRule.");

            XElement el;
            switch (kind.ToLowerInvariant())
            {
                case "formstaterule":
                {
                    var stateRaw = RibbonXmlHelpers.GetJsonString(ruleObj, "state")?.Trim();
                    if (string.IsNullOrWhiteSpace(stateRaw) || !FormStates.TryGetValue(stateRaw, out var state))
                        return (null, $"{path}: FormStateRule requires 'state'.",
                            $"Valid states: {string.Join(", ", FormStates.Values)}.");
                    el = new XElement("FormStateRule", new XAttribute("State", state));
                    break;
                }

                case "valuerule":
                {
                    var field = RibbonXmlHelpers.GetJsonString(ruleObj, "field")?.Trim();
                    if (string.IsNullOrWhiteSpace(field))
                        return (null, $"{path}: ValueRule requires 'field'.", "Specify the logical name of the column.");
                    if (!TryGetScalarString(ruleObj, "value", out var value))
                        return (null, $"{path}: ValueRule requires 'value'.", "Specify a string, number, or boolean value.");
                    el = new XElement("ValueRule", new XAttribute("Field", field), new XAttribute("Value", value));
                    break;
                }

                case "entityprivilegerule":
                {
                    if (isEnableContext)
                        return (null, $"{path}: EntityPrivilegeRule is Display-only and cannot be used in 'enable_rules'.",
                            "Move EntityPrivilegeRule to 'display_rules', or use RecordPrivilegeRule in 'enable_rules'.");

                    var privRaw = RibbonXmlHelpers.GetJsonString(ruleObj, "privilege_type")?.Trim();
                    if (string.IsNullOrWhiteSpace(privRaw) || !PrivilegeTypes.TryGetValue(privRaw, out var privType))
                        return (null, $"{path}: EntityPrivilegeRule requires 'privilege_type'.",
                            $"Valid privilege_type: {string.Join(", ", PrivilegeTypes.Values)}.");

                    var depthRaw = RibbonXmlHelpers.GetJsonString(ruleObj, "privilege_depth")?.Trim();
                    if (string.IsNullOrWhiteSpace(depthRaw) || !PrivilegeDepths.TryGetValue(depthRaw, out var depth))
                        return (null, $"{path}: EntityPrivilegeRule requires 'privilege_depth'.",
                            $"Valid privilege_depth: {string.Join(", ", PrivilegeDepths.Values)}.");

                    var targetEntity = RibbonXmlHelpers.GetJsonString(ruleObj, "entity_name")?.Trim();
                    el = new XElement("EntityPrivilegeRule",
                        new XAttribute("PrivilegeType", privType),
                        new XAttribute("PrivilegeDepth", depth));
                    if (!string.IsNullOrWhiteSpace(targetEntity))
                        el.Add(new XAttribute("EntityName", targetEntity));
                    else if (!string.IsNullOrWhiteSpace(entityName) && !RibbonXmlHelpers.IsApplicationRibbon(entityName))
                        el.Add(new XAttribute("EntityName", entityName));

                    var (appliesTo, appErr, appHint) = ReadAppliesTo(ruleObj, path, AppliesToAll);
                    if (appErr != null) return (null, appErr, appHint);
                    if (appliesTo != null) el.Add(new XAttribute("AppliesTo", appliesTo));
                    break;
                }

                case "recordprivilegerule":
                {
                    if (!isEnableContext)
                        return (null, $"{path}: RecordPrivilegeRule is Enable-only and cannot be used in 'display_rules'.",
                            "Move RecordPrivilegeRule to 'enable_rules', or use EntityPrivilegeRule in 'display_rules'.");

                    var privRaw = RibbonXmlHelpers.GetJsonString(ruleObj, "privilege_type")?.Trim();
                    if (string.IsNullOrWhiteSpace(privRaw) || !PrivilegeTypes.TryGetValue(privRaw, out var privType))
                        return (null, $"{path}: RecordPrivilegeRule requires 'privilege_type'.",
                            $"Valid privilege_type: {string.Join(", ", PrivilegeTypes.Values)}.");

                    el = new XElement("RecordPrivilegeRule", new XAttribute("PrivilegeType", privType));
                    var appliesToRaw = RibbonXmlHelpers.GetJsonString(ruleObj, "applies_to")?.Trim();
                    if (!string.IsNullOrWhiteSpace(appliesToRaw))
                    {
                        if (!string.Equals(appliesToRaw, "PrimaryEntity", StringComparison.OrdinalIgnoreCase))
                            return (null, $"{path}: RecordPrivilegeRule 'applies_to' only supports 'PrimaryEntity'.",
                                "Omit 'applies_to' or set it to 'PrimaryEntity'.");
                        el.Add(new XAttribute("AppliesTo", "PrimaryEntity"));
                    }
                    break;
                }

                case "selectioncountrule":
                {
                    if (!isEnableContext)
                        return (null, $"{path}: SelectionCountRule is Enable-only and cannot be used in 'display_rules'.",
                            "Move SelectionCountRule to 'enable_rules'.");

                    var min = ReadOptionalNonNegativeInt(ruleObj, "minimum", path, out var minErr);
                    if (minErr != null) return (null, minErr, "Pass a non-negative integer for 'minimum'.");
                    var max = ReadOptionalNonNegativeInt(ruleObj, "maximum", path, out var maxErr);
                    if (maxErr != null) return (null, maxErr, "Pass a non-negative integer for 'maximum'.");
                    if (!min.HasValue && !max.HasValue)
                        return (null, $"{path}: SelectionCountRule requires 'minimum' and/or 'maximum'.",
                            "Specify 'minimum', 'maximum', or both.");
                    if (min.HasValue && max.HasValue && min.Value > max.Value)
                        return (null, $"{path}: SelectionCountRule 'minimum' ({min.Value}) cannot exceed 'maximum' ({max.Value}).",
                            "Ensure minimum <= maximum.");

                    el = new XElement("SelectionCountRule");
                    var (appliesTo, appErr, appHint) = ReadAppliesTo(ruleObj, path, AppliesToAll);
                    if (appErr != null) return (null, appErr, appHint);
                    if (appliesTo != null) el.Add(new XAttribute("AppliesTo", appliesTo));
                    if (min.HasValue) el.Add(new XAttribute("Minimum", min.Value));
                    if (max.HasValue) el.Add(new XAttribute("Maximum", max.Value));
                    break;
                }

                case "customrule":
                {
                    if (!isEnableContext)
                        return (null, $"{path}: CustomRule is Enable-only and cannot be used in 'display_rules'.",
                            "Move CustomRule to 'enable_rules'.");

                    var library = RibbonXmlHelpers.GetJsonString(ruleObj, "library")?.Trim();
                    var function = RibbonXmlHelpers.GetJsonString(ruleObj, "function")?.Trim();
                    if (string.IsNullOrWhiteSpace(library) || string.IsNullOrWhiteSpace(function))
                        return (null, $"{path}: CustomRule requires 'library' and 'function'.",
                            "Specify both 'library' (JS web resource) and 'function' (JS function name).");

                    var libErr = validation?.ValidateWebResourceExists(library);
                    if (libErr != null)
                        return (null, $"{path}: {libErr}", RibbonJavaScript.WebResourceHint);

                    el = new XElement("CustomRule",
                        new XAttribute("FunctionName", function),
                        new XAttribute("Library", $"$webresource:{library}"));

                    if (ruleObj.TryGetProperty("parameters", out var paramProp))
                    {
                        var (specs, paramErr) = CommandParameterBuilder.Parse(paramProp);
                        if (paramErr != null)
                            return (null, $"{path}: {paramErr}",
                                "Pass 'parameters' as an array of CrmParameter strings or typed static objects.");
                        foreach (var pEl in CommandParameterBuilder.ToRibbonXmlElements(specs))
                            el.Add(pEl);
                    }
                    break;
                }

                case "pagerule":
                {
                    var address = RibbonXmlHelpers.GetJsonString(ruleObj, "address")?.Trim();
                    var addrErr = RibbonValidation.ValidateSafeUrlAddress(address, $"{path}: PageRule");
                    if (addrErr != null)
                        return (null, addrErr,
                            "Specify a valid 'address' (http/https URL, $webresource:..., or root-relative path such as '/userdefined/edit.aspx').");
                    el = new XElement("PageRule", new XAttribute("Address", address));
                    break;
                }

                case "crmclienttyperule":
                {
                    var typeRaw = RibbonXmlHelpers.GetJsonString(ruleObj, "type")?.Trim();
                    if (string.IsNullOrWhiteSpace(typeRaw) || !CrmClientTypes.TryGetValue(typeRaw, out var clientType))
                        return (null, $"{path}: CrmClientTypeRule requires 'type'.",
                            $"Valid type: {string.Join(", ", CrmClientTypes.Values)}.");
                    el = new XElement("CrmClientTypeRule", new XAttribute("Type", clientType));
                    break;
                }

                case "entitypropertyrule":
                {
                    if (isEnableContext)
                        return (null, $"{path}: EntityPropertyRule is Display-only and cannot be used in 'enable_rules'.",
                            "Move EntityPropertyRule to 'display_rules'.");

                    var propNameRaw = RibbonXmlHelpers.GetJsonString(ruleObj, "property_name")?.Trim();
                    if (string.IsNullOrWhiteSpace(propNameRaw) || !EntityPropertyNames.TryGetValue(propNameRaw, out var propName))
                        return (null, $"{path}: EntityPropertyRule requires a valid 'property_name'.",
                            $"Valid property_name: {string.Join(", ", EntityPropertyNames.Values)}.");

                    if (!ruleObj.TryGetProperty("property_value", out var propValEl) ||
                        propValEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return (null, $"{path}: EntityPropertyRule requires boolean 'property_value'.",
                            "Pass \"property_value\": true or false.");

                    el = new XElement("EntityPropertyRule",
                        new XAttribute("PropertyName", propName),
                        new XAttribute("PropertyValue", propValEl.GetBoolean() ? "true" : "false"));

                    var targetEntity = RibbonXmlHelpers.GetJsonString(ruleObj, "entity_name")?.Trim();
                    if (!string.IsNullOrWhiteSpace(targetEntity))
                        el.Add(new XAttribute("EntityName", targetEntity));

                    var (appliesTo, appErr, appHint) = ReadAppliesTo(ruleObj, path, AppliesToAll);
                    if (appErr != null) return (null, appErr, appHint);
                    if (appliesTo != null) el.Add(new XAttribute("AppliesTo", appliesTo));
                    break;
                }

                case "miscellaneousprivilegerule":
                {
                    if (isEnableContext)
                        return (null, $"{path}: MiscellaneousPrivilegeRule is Display-only and cannot be used in 'enable_rules'.",
                            "Move MiscellaneousPrivilegeRule to 'display_rules'.");

                    var privName = RibbonXmlHelpers.GetJsonString(ruleObj, "privilege_name")?.Trim();
                    if (string.IsNullOrWhiteSpace(privName))
                        return (null, $"{path}: MiscellaneousPrivilegeRule requires 'privilege_name'.",
                            "Specify a Dataverse miscellaneous privilege name (e.g. 'ExportToExcel', 'BulkEdit', 'PublishCustomization').");

                    el = new XElement("MiscellaneousPrivilegeRule", new XAttribute("PrivilegeName", privName));

                    var depthRaw = RibbonXmlHelpers.GetJsonString(ruleObj, "privilege_depth")?.Trim();
                    if (!string.IsNullOrWhiteSpace(depthRaw))
                    {
                        if (!PrivilegeDepths.TryGetValue(depthRaw, out var depth))
                            return (null, $"{path}: MiscellaneousPrivilegeRule has invalid 'privilege_depth' '{depthRaw}'.",
                                $"Valid privilege_depth: {string.Join(", ", PrivilegeDepths.Values)}.");
                        el.Add(new XAttribute("PrivilegeDepth", depth));
                    }
                    break;
                }

                case "orrule":
                {
                    if (!allowOrRule)
                        return (null, $"{path}: OrRule cannot be nested inside another OrRule.",
                            "Flatten the nested OrRule alternatives into the outer 'or' array.");

                    if (!ruleObj.TryGetProperty("or", out var orProp) || orProp.ValueKind != JsonValueKind.Array)
                        return (null, $"{path}: OrRule requires an 'or' array with at least 2 alternatives.",
                            "Pass \"or\": [ { ... }, { ... } ] with at least 2 branches.");

                    var branches = orProp.EnumerateArray().ToList();
                    if (branches.Count < 2)
                        return (null, $"{path}: OrRule requires at least 2 alternatives in 'or' (found {branches.Count}).",
                            "Provide at least 2 branches in 'or'.");

                    el = new XElement("OrRule");
                    for (var b = 0; b < branches.Count; b++)
                    {
                        var branch = branches[b];
                        var orEl = new XElement("Or");
                        if (branch.ValueKind == JsonValueKind.Object)
                        {
                            var (child, err, hint) = BuildRuleStep(branch, $"{path}.or[{b}]", isEnableContext, allowOrRule: false, entityName, validation);
                            if (err != null) return (null, err, hint);
                            orEl.Add(child);
                        }
                        else if (branch.ValueKind == JsonValueKind.Array)
                        {
                            var innerItems = branch.EnumerateArray().ToList();
                            if (innerItems.Count == 0)
                                return (null, $"{path}.or[{b}]: OrRule branch array cannot be empty.",
                                    "Add at least one rule object to each branch.");
                            for (var j = 0; j < innerItems.Count; j++)
                            {
                                if (innerItems[j].ValueKind != JsonValueKind.Object)
                                    return (null, $"{path}.or[{b}][{j}]: expected rule object.", "Each item in an Or branch must be a rule object.");
                                var (child, err, hint) = BuildRuleStep(innerItems[j], $"{path}.or[{b}][{j}]", isEnableContext, allowOrRule: false, entityName, validation);
                                if (err != null) return (null, err, hint);
                                orEl.Add(child);
                            }
                        }
                        else
                        {
                            return (null, $"{path}.or[{b}]: each alternative must be a rule object or a non-empty array of rule objects.",
                                "Pass a rule object or an array of rule objects.");
                        }
                        el.Add(orEl);
                    }
                    return (el, null, null);
                }

                default:
                    return (null, $"{path}: unsupported rule kind '{kind}'.",
                        "Supported kinds: FormStateRule, ValueRule, EntityPrivilegeRule, RecordPrivilegeRule, SelectionCountRule, CustomRule, PageRule, CrmClientTypeRule, EntityPropertyRule, MiscellaneousPrivilegeRule, OrRule.");
            }

            if (ruleObj.TryGetProperty("default", out var defProp))
            {
                if (defProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return (null, $"{path}: 'default' must be a JSON boolean.", "Use true or false.");
                el.Add(new XAttribute("Default", defProp.GetBoolean() ? "true" : "false"));
            }

            if (ruleObj.TryGetProperty("invert", out var invProp))
            {
                if (invProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return (null, $"{path}: 'invert' must be a JSON boolean.", "Use true or false.");
                el.Add(new XAttribute("InvertResult", invProp.GetBoolean() ? "true" : "false"));
            }

            return (el, null, null);
        }

        private static (string Value, string Error, string Hint) ReadAppliesTo(
            JsonElement ruleObj, string path, Dictionary<string, string> allowed)
        {
            var raw = RibbonXmlHelpers.GetJsonString(ruleObj, "applies_to")?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
                return (null, null, null);
            if (!allowed.TryGetValue(raw, out var canonical))
                return (null, $"{path}: invalid 'applies_to' value '{raw}'.",
                    $"Valid values: {string.Join(", ", allowed.Values)}.");
            return (canonical, null, null);
        }

        private static int? ReadOptionalNonNegativeInt(JsonElement obj, string propName, string path, out string error)
        {
            error = null;
            if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind == JsonValueKind.Null)
                return null;
            if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out var val) || val < 0)
            {
                error = $"{path}: '{propName}' must be a non-negative integer.";
                return null;
            }
            return val;
        }

        private static bool TryGetScalarString(JsonElement obj, string propName, out string value)
        {
            value = null;
            if (!obj.TryGetProperty(propName, out var prop))
                return false;
            switch (prop.ValueKind)
            {
                case JsonValueKind.String:
                    value = prop.GetString() ?? "";
                    return true;
                case JsonValueKind.Number:
                    value = prop.GetRawText();
                    return true;
                case JsonValueKind.True:
                    value = "true";
                    return true;
                case JsonValueKind.False:
                    value = "false";
                    return true;
                default:
                    return false;
            }
        }
    }
}
