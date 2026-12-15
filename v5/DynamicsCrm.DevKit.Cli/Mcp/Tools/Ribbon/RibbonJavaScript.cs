using DynamicsCrm.DevKit.Cli.Mcp.Tools.Command;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon
{
    internal static class RibbonJavaScript
    {
        internal const string DependencyLibrariesField = "dependency_libraries";
        internal const string WebResourceHint = "Use manage_assets(resource='webresource', action='list') to find valid JS web resource names.";
        private const string WebResourcePrefix = "$webresource:";
        private const string PreloadFunction = "isNaN";

        internal static (IReadOnlyList<string> libraries, string error, string hint) ReadDependencies(
            JsonElement operation, IRibbonValidation validation)
        {
            const string arrayHint = "Pass dependency_libraries as an ordered JSON array of non-empty JS web resource names.";
            if (!operation.TryGetProperty(DependencyLibrariesField, out var dependencies))
                return (null, null, null);
            if (dependencies.ValueKind != JsonValueKind.Array)
                return (null, "'dependency_libraries' must be an array of web resource names.", arrayHint);

            var libraries = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in dependencies.EnumerateArray())
            {
                var name = entry.ValueKind == JsonValueKind.String ? entry.GetString()?.Trim() : null;
                if (name?.StartsWith(WebResourcePrefix, StringComparison.OrdinalIgnoreCase) == true)
                    name = name[WebResourcePrefix.Length..].Trim();
                if (string.IsNullOrWhiteSpace(name))
                    return (null, "Each 'dependency_libraries' entry must be a non-empty web resource name.", arrayHint);
                if (!seen.Add(name))
                    continue;

                var error = validation.ValidateWebResourceExists(name);
                if (error != null)
                    return (null, error, WebResourceHint);
                libraries.Add(WebResourcePrefix + name);
            }

            return (libraries, null, null);
        }

        internal static IEnumerable<XElement> DependencyActions(IReadOnlyList<string> libraries) =>
            (libraries ?? []).Select(library => new XElement("JavaScriptFunction",
                new XAttribute("FunctionName", PreloadFunction), new XAttribute("Library", library)));

        internal static IEnumerable<XElement> DependencyRules(IReadOnlyList<string> libraries) =>
            (libraries ?? []).Select(library => new XElement("CustomRule",
                new XAttribute("FunctionName", PreloadFunction), new XAttribute("Library", library),
                new XAttribute("Default", "true")));

        internal static bool IsDependency(XElement element) =>
            (string)element.Attribute("FunctionName") == PreloadFunction &&
            ((string)element.Attribute("Library"))?.StartsWith(WebResourcePrefix, StringComparison.OrdinalIgnoreCase) == true &&
            !element.HasElements &&
            (element.Name.LocalName == "JavaScriptFunction" && element.Attributes().Count() == 2 ||
             element.Name.LocalName == "CustomRule" && element.Attributes().Count() == 3 &&
             (string)element.Attribute("Default") is "true" or "1");

        internal static (string error, string hint) UpdateHandlers(XElement root, string commandId, string enableRuleId,
            JsonElement operation, IRibbonValidation validation, List<string> updatedFields)
        {
            var commandDef = root?.Element("CommandDefinitions")?.Elements("CommandDefinition")
                .FirstOrDefault(e => string.Equals((string)e.Attribute("Id"), commandId, StringComparison.OrdinalIgnoreCase));
            var actions = commandDef?.Element("Actions");
            var enableRule = root?.Element("RuleDefinitions")?.Element("EnableRules")?.Elements("EnableRule")
                .FirstOrDefault(e => string.Equals((string)e.Attribute("Id"), enableRuleId, StringComparison.OrdinalIgnoreCase));
            var clickHandler = actions?.Elements("JavaScriptFunction").FirstOrDefault(e => !IsDependency(e));
            var enableHandler = enableRule?.Elements("CustomRule").FirstOrDefault(e => !IsDependency(e));

            var library = RibbonXmlHelpers.GetJsonString(operation, "library");
            var function = RibbonXmlHelpers.GetJsonString(operation, "function");
            var enableLibrary = RibbonXmlHelpers.GetJsonString(operation, "enable_library");
            var enableFunction = RibbonXmlHelpers.GetJsonString(operation, "enable_function");
            var hasLibrary = !string.IsNullOrWhiteSpace(library);
            var hasFunction = !string.IsNullOrWhiteSpace(function);
            var hasEnableLib = !string.IsNullOrWhiteSpace(enableLibrary);
            var hasEnableFn = !string.IsNullOrWhiteSpace(enableFunction);

            // Validate all inputs before mutating the XML document.
            if (hasLibrary)
            {
                var error = validation.ValidateWebResourceExists(library);
                if (error != null) return (error, WebResourceHint);
            }

            if (enableHandler == null && (hasEnableLib || hasEnableFn))
            {
                if (!hasEnableLib || !hasEnableFn)
                    return ($"Cannot add a custom enable rule for command '{commandId}' without both 'enable_library' and 'enable_function'.",
                        "Provide both 'enable_library' and 'enable_function' when adding a custom enable rule to a command that does not have one.");
                if (commandDef == null)
                    return ($"CommandDefinition '{commandId}' not found in existing RibbonDiffXml.",
                        "Use manage_commanding(resource='ribbon', action='detail') to check the existing RibbonDiffXml.");
            }

            if (hasEnableLib)
            {
                var error = validation.ValidateWebResourceExists(enableLibrary);
                if (error != null) return (error, WebResourceHint);
            }

            List<CommandParameterSpec> parsedClickParams = null;
            if (operation.TryGetProperty("parameters", out var clickProp))
            {
                var (parsed, err) = CommandParameterBuilder.Parse(clickProp);
                if (err != null || parsed == null)
                    return (err ?? "Invalid parameters.", "Pass parameters as a JSON array of CrmParameter strings or typed static objects.");
                parsedClickParams = parsed;
            }

            List<CommandParameterSpec> parsedEnableParams = null;
            if (operation.TryGetProperty("enable_parameters", out var enableProp))
            {
                var (parsed, err) = CommandParameterBuilder.Parse(enableProp);
                if (err != null || parsed == null)
                    return (err ?? "Invalid enable_parameters.", "Pass enable_parameters as a JSON array of CrmParameter strings or typed static objects.");
                parsedEnableParams = parsed;
            }

            var (libraries, dependencyError, hint) = ReadDependencies(operation, validation);
            if (dependencyError != null) return (dependencyError, hint);
            if (libraries != null && clickHandler == null)
                return ($"Cannot set 'dependency_libraries' for command '{commandId}' without a click handler.",
                    "Use manage_commanding(resource='ribbon', action='detail') to check the existing RibbonDiffXml.");

            // Apply click handler updates.
            if (hasLibrary)
            {
                clickHandler?.SetAttributeValue("Library", WebResourcePrefix + library);
                updatedFields.Add("library");
            }
            if (hasFunction)
            {
                clickHandler?.SetAttributeValue("FunctionName", function);
                updatedFields.Add("function");
            }
            if (parsedClickParams != null && clickHandler != null)
            {
                CommandParameterBuilder.ReplaceRibbonParameters(clickHandler, parsedClickParams);
                updatedFields.Add("parameters");
            }

            // Apply custom enable rule creation/updates before dependency_libraries.
            if (enableHandler == null && hasEnableLib && hasEnableFn)
            {
                enableRule = EnsureEnableRule(root, commandDef, enableRule, enableRuleId);
                enableHandler = new XElement("CustomRule",
                    new XAttribute("FunctionName", enableFunction),
                    new XAttribute("Library", WebResourcePrefix + enableLibrary));
                if (parsedEnableParams != null)
                {
                    CommandParameterBuilder.ReplaceRibbonParameters(enableHandler, parsedEnableParams);
                    updatedFields.Add("enable_parameters");
                }
                else if (clickHandler != null)
                {
                    foreach (var p in clickHandler.Elements())
                        enableHandler.Add(new XElement(p));
                }
                enableRule.Add(enableHandler);
                updatedFields.Add("enable_library");
                updatedFields.Add("enable_function");
            }
            else
            {
                if (hasEnableLib)
                {
                    enableHandler?.SetAttributeValue("Library", WebResourcePrefix + enableLibrary);
                    updatedFields.Add("enable_library");
                }
                if (hasEnableFn)
                {
                    enableHandler?.SetAttributeValue("FunctionName", enableFunction);
                    updatedFields.Add("enable_function");
                }
                if (parsedEnableParams != null && enableHandler != null)
                {
                    CommandParameterBuilder.ReplaceRibbonParameters(enableHandler, parsedEnableParams);
                    updatedFields.Add("enable_parameters");
                }
            }

            // Apply dependency_libraries updates (works both with and without a custom enable rule).
            if (libraries == null) return (null, null);

            actions.Elements("JavaScriptFunction").Where(IsDependency).Remove();
            if (libraries.Count > 0)
            {
                actions.AddFirst(DependencyActions(libraries));
                enableRule = EnsureEnableRule(root, commandDef, enableRule, enableRuleId);
                enableRule.Elements("CustomRule").Where(IsDependency).Remove();
                enableRule.AddFirst(DependencyRules(libraries));
            }
            else if (enableRule != null)
            {
                enableRule.Elements("CustomRule").Where(IsDependency).Remove();
                if (!enableRule.HasElements)
                {
                    enableRule.Remove();
                    RemoveEnableRuleReference(commandDef, enableRuleId);
                }
            }

            updatedFields.Add(DependencyLibrariesField);
            return (null, null);
        }

        private static XElement EnsureEnableRule(XElement root, XElement commandDef, XElement existingEnableRule, string enableRuleId)
        {
            var enableRule = existingEnableRule;
            if (enableRule == null)
            {
                var ruleDefsEl = RibbonXmlHelpers.GetOrCreateElement(root, "RuleDefinitions");
                var enableRulesEl = RibbonXmlHelpers.GetOrCreateElement(ruleDefsEl, "EnableRules");
                enableRule = new XElement("EnableRule", new XAttribute("Id", enableRuleId));
                enableRulesEl.Add(enableRule);
            }

            if (commandDef != null)
            {
                var enableRulesInCmd = RibbonXmlHelpers.GetOrCreateElement(commandDef, "EnableRules");
                if (!enableRulesInCmd.Elements("EnableRule").Any(e =>
                    string.Equals((string)e.Attribute("Id"), enableRuleId, StringComparison.OrdinalIgnoreCase)))
                {
                    enableRulesInCmd.AddFirst(new XElement("EnableRule", new XAttribute("Id", enableRuleId)));
                    NormalizeEnableRuleOrders(enableRulesInCmd);
                }
            }

            return enableRule;
        }

        private static void RemoveEnableRuleReference(XElement commandDef, string enableRuleId)
        {
            var enableRulesInCmd = commandDef?.Element("EnableRules");
            if (enableRulesInCmd == null) return;
            enableRulesInCmd.Elements("EnableRule")
                .Where(e => string.Equals((string)e.Attribute("Id"), enableRuleId, StringComparison.OrdinalIgnoreCase))
                .Remove();
            NormalizeEnableRuleOrders(enableRulesInCmd);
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

        internal static (List<CommandParameterSpec> clickParams, List<CommandParameterSpec> enableParams, string error, string hint) ReadClickAndEnableParameters(
            JsonElement operation, string surface)
        {
            List<CommandParameterSpec> clickParams;
            if (operation.TryGetProperty("parameters", out var clickProp))
            {
                var (parsed, err) = CommandParameterBuilder.Parse(clickProp);
                if (err != null || parsed == null)
                    return (null, null, err ?? "Invalid parameters.", "Pass parameters as a JSON array of CrmParameter strings or typed static objects.");
                clickParams = parsed;
            }
            else
            {
                clickParams = CommandParameterBuilder.DefaultForSurface(surface);
            }

            List<CommandParameterSpec> enableParams;
            if (operation.TryGetProperty("enable_parameters", out var enableProp))
            {
                var (parsed, err) = CommandParameterBuilder.Parse(enableProp);
                if (err != null || parsed == null)
                    return (null, null, err ?? "Invalid enable_parameters.", "Pass enable_parameters as a JSON array of CrmParameter strings or typed static objects.");
                enableParams = parsed;
            }
            else
            {
                enableParams = clickParams;
            }

            return (clickParams, enableParams, null, null);
        }
    }
}
