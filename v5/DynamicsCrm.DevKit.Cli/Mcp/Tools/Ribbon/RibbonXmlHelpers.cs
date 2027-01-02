using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon
{
    internal static class RibbonXmlHelpers
    {
        internal const string ApplicationRibbonTarget = "applicationribbon";
        internal const string ApplicationRibbonEntityToken = "{!EntityLogicalName}";
        internal const string ApplicationRibbonIdScope = "App";

        internal static readonly Dictionary<string, string> SurfaceLocationMap = new()
        {
            ["form"]      = "Mscrm.Form.{entity}.MainTab.Save.Controls._children",
            ["main_grid"] = "Mscrm.HomepageGrid.{entity}.MainTab.Actions.Controls._children",
            ["sub_grid"]  = "Mscrm.SubGrid.{entity}.MainTab.Actions.Controls._children",
        };

        internal static bool IsApplicationRibbon(string entityName)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return false;
            var normalized = entityName.Trim();
            return normalized.Equals("applicationribbon", StringComparison.OrdinalIgnoreCase) ||
                   normalized.Equals("application_ribbon", StringComparison.OrdinalIgnoreCase) ||
                   normalized.Equals("application ribbon", StringComparison.OrdinalIgnoreCase) ||
                   normalized.Equals("global", StringComparison.OrdinalIgnoreCase);
        }

        internal static string ResolveLocationEntityToken(string entityName) =>
            IsApplicationRibbon(entityName) ? ApplicationRibbonEntityToken : entityName;

        internal static string ResolveIdScope(string entityName) =>
            IsApplicationRibbon(entityName) ? ApplicationRibbonIdScope : entityName;

        internal static string ResolveLocation(string entityName, string surface, JsonElement op)
        {
            var entityToken = ResolveLocationEntityToken(entityName);
            var explicitLocation = GetJsonString(op, "location")?.Trim();
            if (!string.IsNullOrWhiteSpace(explicitLocation))
                return explicitLocation.Replace("{entity}", entityToken, StringComparison.OrdinalIgnoreCase);

            var group = GetJsonString(op, "group")?.Trim();
            if (!string.IsNullOrWhiteSpace(group))
            {
                var surfacePrefix = surface switch
                {
                    "form" => $"Mscrm.Form.{entityToken}",
                    "main_grid" => $"Mscrm.HomepageGrid.{entityToken}",
                    "sub_grid" => $"Mscrm.SubGrid.{entityToken}",
                    _ => $"Mscrm.Form.{entityToken}"
                };

                var trimmedGroup = group.Trim('.');
                if (trimmedGroup.EndsWith(".Controls._children", StringComparison.OrdinalIgnoreCase))
                    return trimmedGroup.StartsWith("Mscrm.", StringComparison.OrdinalIgnoreCase)
                        ? trimmedGroup.Replace("{entity}", entityToken, StringComparison.OrdinalIgnoreCase)
                        : $"{surfacePrefix}.{trimmedGroup}";

                return trimmedGroup.Contains('.')
                    ? $"{surfacePrefix}.{trimmedGroup}.Controls._children"
                    : $"{surfacePrefix}.MainTab.{trimmedGroup}.Controls._children";
            }

            return SurfaceLocationMap[surface].Replace("{entity}", entityToken);
        }

        internal static string ResolveTemplateAlias(JsonElement op, string defaultAlias = "isv")
        {
            var alias = GetJsonString(op, "template_alias")?.Trim();
            if (!string.IsNullOrWhiteSpace(alias))
                return alias;

            var group = GetJsonString(op, "group")?.Trim().Trim('.');
            const string controlsSuffix = ".Controls._children";
            if (!string.IsNullOrWhiteSpace(group) && group.EndsWith(controlsSuffix, StringComparison.OrdinalIgnoreCase))
                group = group.Substring(0, group.Length - controlsSuffix.Length);
            if (!string.IsNullOrWhiteSpace(group) &&
                !group.Equals("Save", StringComparison.OrdinalIgnoreCase) &&
                !group.Equals("Actions", StringComparison.OrdinalIgnoreCase) &&
                !group.EndsWith(".Save", StringComparison.OrdinalIgnoreCase) &&
                !group.EndsWith(".Actions", StringComparison.OrdinalIgnoreCase))
            {
                return "o1";
            }

            return defaultAlias;
        }

        internal static string GetEmptyRibbonDiffXml() =>
            @"<RibbonDiffXml>
  <CustomActions />
  <Templates>
    <RibbonTemplates Id=""Mscrm.Templates""></RibbonTemplates>
  </Templates>
  <CommandDefinitions />
  <RuleDefinitions>
    <TabDisplayRules />
    <DisplayRules />
    <EnableRules />
  </RuleDefinitions>
  <LocLabels />
</RibbonDiffXml>";

        internal static int CountExistingButtons(XDocument ribbonDoc)
        {
            var customActions = ribbonDoc.Root?.Element("CustomActions");
            if (customActions == null) return 0;
            return customActions.Elements("CustomAction").Count();
        }

        internal static XElement BuildButtonElement(string buttonId, string commandId, string tooltipTitle, int sequence, string modernImage, string tooltipDesc, string templateAlias = "isv")
        {
            var el = new XElement("Button",
                new XAttribute("Command", commandId),
                new XAttribute("Id", buttonId),
                new XAttribute("LabelText", $"$LocLabels:{buttonId}.LabelText"),
                new XAttribute("Sequence", sequence),
                new XAttribute("TemplateAlias", string.IsNullOrWhiteSpace(templateAlias) ? "isv" : templateAlias));

            if (!string.IsNullOrWhiteSpace(tooltipTitle))
                el.Add(new XAttribute("ToolTipTitle", $"$LocLabels:{buttonId}.ToolTipTitle"));

            if (!string.IsNullOrWhiteSpace(tooltipDesc))
                el.Add(new XAttribute("ToolTipDescription", $"$LocLabels:{buttonId}.ToolTipDescription"));

            if (!string.IsNullOrWhiteSpace(modernImage))
            {
                el.Add(new XAttribute("Image16by16", $"$webresource:{modernImage}"));
                el.Add(new XAttribute("Image32by32", $"$webresource:{modernImage}"));
                el.Add(new XAttribute("ModernImage", $"$webresource:{modernImage}"));
            }

            return el;
        }

        internal static void UpsertLocLabel(XElement root, int lcid, string locLabelId, string description) =>
            UpsertLocLabelTranslations(root, lcid, locLabelId, description, translations: null, mergeExisting: false);

        internal static void UpsertLocLabelTranslations(
            XElement root,
            int baseLcid,
            string locLabelId,
            string baseDescription,
            Dictionary<int, string> translations,
            bool mergeExisting)
        {
            var locLabelsEl = GetOrCreateElement(root, "LocLabels");
            var existingLabels = locLabelsEl.Elements("LocLabel")
                .Where(e => string.Equals(e.Attribute("Id")?.Value, locLabelId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var merged = new Dictionary<int, string>();
            if (mergeExisting)
            {
                foreach (var title in existingLabels.SelectMany(l => l.Elements("Titles").Elements("Title")))
                {
                    if (int.TryParse(title.Attribute("languagecode")?.Value, out var code) && code > 0)
                    {
                        var desc = title.Attribute("description")?.Value;
                        if (!string.IsNullOrWhiteSpace(desc))
                            merged[code] = desc;
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(baseDescription))
                merged[baseLcid] = baseDescription;

            if (translations != null)
            {
                foreach (var (code, desc) in translations)
                    merged[code] = desc;
            }

            if (merged.Count == 0)
                return;

            foreach (var e in existingLabels) e.Remove();

            var titlesEl = new XElement("Titles",
                merged.OrderBy(kv => kv.Key)
                    .Select(kv => new XElement("Title",
                        new XAttribute("description", kv.Value),
                        new XAttribute("languagecode", kv.Key))));

            locLabelsEl.Add(new XElement("LocLabel",
                new XAttribute("Id", locLabelId),
                titlesEl));
        }

        internal static (Dictionary<int, string> Translations, string Error, string Hint) ReadTranslations(
            JsonElement op, string propertyName)
        {
            if (!op.TryGetProperty(propertyName, out var prop))
                return (null, null, null);
            if (prop.ValueKind != JsonValueKind.Object)
                return (null, $"'{propertyName}' must be a JSON object mapping LCID strings to text (e.g. {{\"1033\":\"Approve\",\"1066\":\"Duyệt\"}}).",
                    $"Pass '{propertyName}' as an object with numeric LCID keys and non-empty string values.");

            var result = new Dictionary<int, string>();
            foreach (var entry in prop.EnumerateObject())
            {
                if (!int.TryParse(entry.Name.Trim(), out var lcid) || lcid <= 0)
                    return (null, $"'{propertyName}' has invalid LCID key '{entry.Name}'.",
                        "Use positive integer language codes such as \"1033\" (English) or \"1066\" (Vietnamese).");
                if (entry.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(entry.Value.GetString()))
                    return (null, $"'{propertyName}.{entry.Name}' must be a non-empty string.",
                        "Provide a non-empty translated string for each LCID.");
                result[lcid] = entry.Value.GetString().Trim();
            }

            return (result, null, null);
        }

        internal static XElement GetOrCreateElement(XElement parent, string name)
        {
            var el = parent.Element(name);
            if (el == null)
            {
                el = new XElement(name);
                parent.Add(el);
            }
            return el;
        }

        internal static void RemoveById(XElement root, string parentName, string childName, string id)
        {
            var parent = root?.Element(parentName);
            if (parent == null) return;
            parent.Elements(childName)
                .Where(e => string.Equals(e.Attribute("Id")?.Value, id, StringComparison.OrdinalIgnoreCase))
                .ToList()
                .ForEach(e => e.Remove());
        }

        internal static void RemoveCustomActionByInnerElementId(XElement root, string innerElementId)
        {
            var customActions = root?.Element("CustomActions");
            if (customActions == null) return;
            customActions.Elements("CustomAction")
                .Where(ca => ca.Descendants()
                    .Any(d => string.Equals(d.Attribute("Id")?.Value, innerElementId, StringComparison.OrdinalIgnoreCase)))
                .ToList()
                .ForEach(e => e.Remove());
        }

        internal static void RemoveByIdInChild(XElement parent, string childContainerName, string childName, string id)
        {
            var container = parent?.Element(childContainerName);
            if (container == null) return;
            container.Elements(childName)
                .Where(e => string.Equals(e.Attribute("Id")?.Value, id, StringComparison.OrdinalIgnoreCase))
                .ToList()
                .ForEach(e => e.Remove());
        }

        internal static void SortChildrenById(XElement container, string childName)
        {
            if (container == null) return;
            var elements = container.Elements(childName).ToList();
            if (elements.Count < 2) return;
            foreach (var e in elements) e.Remove();
            foreach (var e in elements.OrderBy(e => e.Attribute("Id")?.Value ?? "", StringComparer.Ordinal))
                container.Add(e);
        }

        internal static string GenerateSlug(string label)
        {
            if (string.IsNullOrWhiteSpace(label)) return "Button";
            var words = Regex.Split(label.Trim(), @"[\s_\-]+");
            var sb = new StringBuilder();
            foreach (var word in words)
            {
                if (string.IsNullOrWhiteSpace(word)) continue;
                sb.Append(char.ToUpperInvariant(word[0]));
                if (word.Length > 1) sb.Append(word.Substring(1));
            }
            return sb.Length > 0 ? sb.ToString() : "Button";
        }

        internal static string GetJsonString(JsonElement el, string propertyName)
        {
            if (el.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
                return prop.GetString();
            return null;
        }

        internal static bool GetJsonBool(JsonElement el, string propertyName, bool defaultValue)
        {
            if (el.TryGetProperty(propertyName, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.True) return true;
                if (prop.ValueKind == JsonValueKind.False) return false;
            }
            return defaultValue;
        }

        internal static int GetJsonInt(JsonElement el, string propertyName, int defaultValue)
        {
            if (el.TryGetProperty(propertyName, out var prop) && prop.TryGetInt32(out var value))
                return value;
            return defaultValue;
        }

        internal static void PreserveMissingRibbonDiffElements(XDocument targetDoc, XDocument existingDoc)
        {
            if (targetDoc?.Root == null || existingDoc?.Root == null) return;

            EnsureRibbonDiffShape(targetDoc.Root);
            EnsureRibbonDiffShape(existingDoc.Root);
            NormalizeRuleDefinitions(targetDoc.Root);
            NormalizeRuleDefinitions(existingDoc.Root);

            PreserveMissingChildren(
                targetDoc.Root.Element("CustomActions"),
                existingDoc.Root.Element("CustomActions"),
                GetCustomActionKey);

            PreserveMissingChildrenById(
                targetDoc.Root.Element("Templates"),
                existingDoc.Root.Element("Templates"),
                "RibbonTemplates");

            PreserveMissingChildrenById(
                targetDoc.Root.Element("CommandDefinitions"),
                existingDoc.Root.Element("CommandDefinitions"),
                "CommandDefinition");

            var targetRules = targetDoc.Root.Element("RuleDefinitions");
            var existingRules = existingDoc.Root.Element("RuleDefinitions");
            PreserveMissingChildren(
                targetRules?.Element("TabDisplayRules"),
                existingRules?.Element("TabDisplayRules"),
                e =>
                {
                    if (!string.Equals(e.Name.LocalName, "TabDisplayRule", StringComparison.OrdinalIgnoreCase))
                        return null;
                    var key = (string)e.Attribute("TabCommand") ?? (string)e.Attribute("Id");
                    return string.IsNullOrWhiteSpace(key) ? null : $"TabDisplayRule:{key}";
                });
            PreserveMissingChildrenById(
                targetRules?.Element("DisplayRules"),
                existingRules?.Element("DisplayRules"),
                "DisplayRule");
            PreserveMissingChildrenById(
                targetRules?.Element("EnableRules"),
                existingRules?.Element("EnableRules"),
                "EnableRule");

            PreserveMissingChildrenById(
                targetDoc.Root.Element("LocLabels"),
                existingDoc.Root.Element("LocLabels"),
                "LocLabel");
        }

        internal static void NormalizeRuleDefinitions(XDocument ribbonDoc) =>
            NormalizeRuleDefinitions(ribbonDoc?.Root);

        internal static void NormalizeRuleDefinitions(XElement root)
        {
            var ruleDefs = root?.Element("RuleDefinitions");
            if (ruleDefs == null) return;

            var tabDisplayRules = ruleDefs.Element("TabDisplayRules");
            var displayRules = ruleDefs.Element("DisplayRules");

            var misplacedDisplayRules = tabDisplayRules?.Elements()
                .Where(e => string.Equals(e.Name.LocalName, "DisplayRule", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (misplacedDisplayRules != null && misplacedDisplayRules.Count > 0)
            {
                displayRules ??= EnsureRuleDefinitionsSection(ruleDefs, "DisplayRules");
                var existingDisplayIds = new HashSet<string>(
                    displayRules.Elements("DisplayRule")
                        .Select(e => e.Attribute("Id")?.Value)
                        .Where(id => !string.IsNullOrWhiteSpace(id)),
                    StringComparer.OrdinalIgnoreCase);

                foreach (var dr in misplacedDisplayRules)
                {
                    dr.Remove();
                    var id = dr.Attribute("Id")?.Value;
                    if (string.IsNullOrWhiteSpace(id) || existingDisplayIds.Add(id))
                        displayRules.Add(dr);
                }
            }

            var misplacedEnableRules = new List<XElement>();
            if (tabDisplayRules != null)
                misplacedEnableRules.AddRange(tabDisplayRules.Elements()
                    .Where(e => string.Equals(e.Name.LocalName, "EnableRule", StringComparison.OrdinalIgnoreCase)));
            if (displayRules != null)
                misplacedEnableRules.AddRange(displayRules.Elements()
                    .Where(e => string.Equals(e.Name.LocalName, "EnableRule", StringComparison.OrdinalIgnoreCase)));

            if (misplacedEnableRules.Count > 0)
            {
                var enableRules = ruleDefs.Element("EnableRules") ?? EnsureRuleDefinitionsSection(ruleDefs, "EnableRules");
                var existingEnableIds = new HashSet<string>(
                    enableRules.Elements("EnableRule")
                        .Select(e => e.Attribute("Id")?.Value)
                        .Where(id => !string.IsNullOrWhiteSpace(id)),
                    StringComparer.OrdinalIgnoreCase);

                foreach (var er in misplacedEnableRules)
                {
                    er.Remove();
                    var id = er.Attribute("Id")?.Value;
                    if (string.IsNullOrWhiteSpace(id) || existingEnableIds.Add(id))
                        enableRules.Add(er);
                }
            }
        }

        private static XElement EnsureRuleDefinitionsSection(XElement ruleDefs, string sectionName)
        {
            var existing = ruleDefs.Element(sectionName);
            if (existing != null) return existing;

            var created = new XElement(sectionName);
            if (sectionName == "DisplayRules")
            {
                var tabDisplayRules = ruleDefs.Element("TabDisplayRules");
                var enableRules = ruleDefs.Element("EnableRules");
                if (tabDisplayRules != null)
                    tabDisplayRules.AddAfterSelf(created);
                else if (enableRules != null)
                    enableRules.AddBeforeSelf(created);
                else
                    ruleDefs.Add(created);
            }
            else
            {
                ruleDefs.Add(created);
            }
            return created;
        }

        private static void EnsureRibbonDiffShape(XElement root)
        {
            GetOrCreateElement(root, "CustomActions");
            GetOrCreateElement(root, "Templates");
            GetOrCreateElement(root, "CommandDefinitions");

            var ruleDefs = GetOrCreateElement(root, "RuleDefinitions");
            GetOrCreateElement(ruleDefs, "TabDisplayRules");
            GetOrCreateElement(ruleDefs, "DisplayRules");
            GetOrCreateElement(ruleDefs, "EnableRules");

            GetOrCreateElement(root, "LocLabels");
        }

        private static void PreserveMissingChildrenById(XElement targetContainer, XElement existingContainer, string childName)
        {
            PreserveMissingChildren(targetContainer, existingContainer, e =>
            {
                if (!string.Equals(e.Name.LocalName, childName, StringComparison.OrdinalIgnoreCase))
                    return null;
                var id = e.Attribute("Id")?.Value;
                return string.IsNullOrWhiteSpace(id) ? null : $"{childName}:{id}";
            });
        }

        private static void PreserveMissingChildren(
            XElement targetContainer,
            XElement existingContainer,
            Func<XElement, string> keySelector)
        {
            if (targetContainer == null || existingContainer == null) return;

            var targetKeys = new HashSet<string>(
                targetContainer.Elements()
                    .Select(keySelector)
                    .Where(k => !string.IsNullOrWhiteSpace(k)),
                StringComparer.OrdinalIgnoreCase);

            foreach (var existingChild in existingContainer.Elements())
            {
                var key = keySelector(existingChild);
                if (string.IsNullOrWhiteSpace(key) || targetKeys.Contains(key))
                    continue;

                targetContainer.Add(new XElement(existingChild));
                targetKeys.Add(key);
            }
        }

        private static string GetCustomActionKey(XElement element)
        {
            var elementName = element.Name.LocalName;
            var id = element.Attribute("Id")?.Value;
            if (string.IsNullOrWhiteSpace(id))
                id = element.Attribute("HideActionId")?.Value;
            if (string.IsNullOrWhiteSpace(id))
                id = element.Attribute("Location")?.Value;
            return string.IsNullOrWhiteSpace(id) ? null : $"{elementName}:{id}";
        }

        internal static string EscapeXml(string value) =>
            value?.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
                .Replace("\"", "&quot;").Replace("'", "&apos;");
    }
}
