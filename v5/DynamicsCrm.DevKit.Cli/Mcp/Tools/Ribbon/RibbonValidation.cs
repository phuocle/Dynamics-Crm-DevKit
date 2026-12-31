using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon
{
    internal interface IRibbonValidation
    {
        string ValidateWebResourceExists(string webResourceName);
        bool IsOobButton(string entityName, string buttonId);
        XElement TryGetOobCommandDefinition(string entityName, string commandId) => null;
        XElement TryGetOobCommandDefinition(string entityName, string commandId, out string diagnosticError)
        {
            diagnosticError = null;
            return TryGetOobCommandDefinition(entityName, commandId);
        }
        string TryResolveButtonCommandId(string entityName, string buttonId) => null;
    }

    internal sealed class RibbonValidation : IRibbonValidation
    {
        private readonly IOrganizationService _orgService;
        private static XmlSchemaSet _cachedSchemaSet;
        private static readonly object _schemaLock = new();

        public RibbonValidation(IOrganizationService orgService)
        {
            _orgService = orgService;
        }

        public string ValidateEntityExists(string entityName)
        {
            if (RibbonXmlHelpers.IsApplicationRibbon(entityName))
                return null;

            try
            {
                var fetch = $@"<fetch top='1'>
                    <entity name='entity'>
                        <attribute name='logicalname'/>
                        <filter>
                            <condition attribute='logicalname' operator='eq' value='{RibbonXmlHelpers.EscapeXml(entityName)}'/>
                        </filter>
                    </entity>
                </fetch>";
                var results = _orgService.RetrieveMultiple(new FetchExpression(fetch));
                if (results.Entities.Count == 0)
                    return $"Entity '{entityName}' not found in Dataverse.";
                return null;
            }
            catch (Exception ex)
            {
                return $"Failed to validate entity '{entityName}': {ex.Message}";
            }
        }

        public string ValidateWebResourceExists(string webResourceName)
        {
            if (string.IsNullOrWhiteSpace(webResourceName)) return null;

            var name = webResourceName.TrimStart();
            if (name.StartsWith("$webresource:", StringComparison.OrdinalIgnoreCase))
                name = name.Substring("$webresource:".Length);

            try
            {
                var fetch = $@"<fetch top='1'>
                    <entity name='webresource'>
                        <attribute name='name'/>
                        <filter>
                            <condition attribute='name' operator='eq' value='{RibbonXmlHelpers.EscapeXml(name)}'/>
                        </filter>
                    </entity>
                </fetch>";
                var results = _orgService.RetrieveMultiple(new FetchExpression(fetch));
                if (results.Entities.Count == 0)
                    return $"Web resource '{name}' not found in Dataverse.";
                return null;
            }
            catch (Exception ex)
            {
                return $"Failed to validate web resource '{name}': {ex.Message}";
            }
        }

        public static (List<string> Errors, List<string> Warnings) ValidateRibbonXml(string ribbonXml) =>
            ValidateRibbonXml(ribbonXml, preservedLegacySingleBranchOrRuleKeys: null);

        public static (List<string> Errors, List<string> Warnings) ValidateRibbonXml(
            string ribbonXml,
            ISet<string> preservedLegacySingleBranchOrRuleKeys)
        {
            var errors = new List<string>();
            var warnings = new List<string>();

            try
            {
                var schemaSet = GetRibbonSchemaSet();
                if (schemaSet == null || schemaSet.Count == 0)
                    return (errors, warnings);

                var legacyOrRuleLines = preservedLegacySingleBranchOrRuleKeys is { Count: > 0 }
                    ? FindSingleBranchOrRuleLineNumbers(ribbonXml, preservedLegacySingleBranchOrRuleKeys)
                    : null;

                var settings = new XmlReaderSettings
                {
                    ValidationType = ValidationType.Schema,
                    Schemas = schemaSet
                };

                settings.ValidationEventHandler += (sender, e) =>
                {
                    var lineNum = e.Exception?.LineNumber ?? 0;
                    var location = lineNum > 0
                        ? $"Line {lineNum}, Col {e.Exception.LinePosition}: "
                        : "";
                    var msg = $"{location}{e.Message}";

                    if (e.Message.Contains("not declared") || e.Severity == XmlSeverityType.Warning)
                    {
                        warnings.Add(msg);
                    }
                    else if (legacyOrRuleLines != null &&
                             legacyOrRuleLines.Contains(lineNum) &&
                             e.Message.Contains("OrRule", StringComparison.Ordinal) &&
                             e.Message.Contains("incomplete content", StringComparison.OrdinalIgnoreCase))
                    {
                        warnings.Add($"{msg} (preserved legacy single-branch OrRule)");
                    }
                    else
                    {
                        errors.Add(msg);
                    }
                };

                using var stringReader = new StringReader(ribbonXml);
                using var xmlReader = XmlReader.Create(stringReader, settings);
                while (xmlReader.Read()) { }
            }
            catch (XmlException xmlEx)
            {
                errors.Add($"XML parse error at Line {xmlEx.LineNumber}, Col {xmlEx.LinePosition}: {xmlEx.Message}");
            }
            catch (Exception ex)
            {
                errors.Add($"Validation failed: {ex.Message}");
            }

            return (errors, warnings);
        }

        private static HashSet<int> FindSingleBranchOrRuleLineNumbers(string ribbonXml, ISet<string> allowedRuleKeys)
        {
            var lines = new HashSet<int>();
            try
            {
                var doc = XDocument.Parse(ribbonXml, LoadOptions.SetLineInfo);
                var ruleDefs = doc.Root?.Element("RuleDefinitions");
                if (ruleDefs == null) return lines;

                var allRules = (ruleDefs.Element("EnableRules")?.Elements("EnableRule") ?? Enumerable.Empty<XElement>())
                    .Concat(ruleDefs.Element("DisplayRules")?.Elements("DisplayRule") ?? Enumerable.Empty<XElement>());

                foreach (var rule in allRules)
                {
                    var key = GetRuleScopeKey(rule);
                    if (!allowedRuleKeys.Contains(key)) continue;

                    foreach (var orRule in rule.Elements("OrRule"))
                    {
                        var ors = orRule.Elements("Or").ToList();
                        if (ors.Count == 1 && !orRule.Descendants("OrRule").Any())
                        {
                            var info = (IXmlLineInfo)orRule;
                            if (info.HasLineInfo())
                                lines.Add(info.LineNumber);
                            // XSD may report incomplete content on the closing </OrRule> line too
                            var lastChild = ors[0];
                            if (((IXmlLineInfo)lastChild).HasLineInfo())
                            {
                                var startLine = info.HasLineInfo() ? info.LineNumber : ((IXmlLineInfo)lastChild).LineNumber;
                                var endLine = startLine + orRule.ToString(SaveOptions.None).Count(c => c == '\n');
                                for (var l = startLine; l <= endLine + 1; l++)
                                    lines.Add(l);
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignore parse failures; main XmlReader will report them.
            }
            return lines;
        }

        internal static string GetRuleScopeKey(XElement rule) =>
            $"{rule?.Name.LocalName}:{(string)rule?.Attribute("Id") ?? ""}";

        internal static HashSet<string> CollectLegacySingleBranchOrRuleKeys(XDocument doc)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ruleDefs = doc?.Root?.Element("RuleDefinitions");
            if (ruleDefs == null) return keys;

            var allRules = (ruleDefs.Element("EnableRules")?.Elements("EnableRule") ?? Enumerable.Empty<XElement>())
                .Concat(ruleDefs.Element("DisplayRules")?.Elements("DisplayRule") ?? Enumerable.Empty<XElement>());

            foreach (var rule in allRules)
            {
                var hasLegacySingleBranch = rule.Elements("OrRule")
                    .Any(orRule => orRule.Elements("Or").Count() == 1 && !orRule.Descendants("OrRule").Any());
                if (hasLegacySingleBranch)
                    keys.Add(GetRuleScopeKey(rule));
            }
            return keys;
        }

        internal static Dictionary<string, string> SnapshotRuleElementsByKey(XDocument doc, ISet<string> ruleKeys)
        {
            var snapshots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (doc?.Root == null || ruleKeys == null || ruleKeys.Count == 0) return snapshots;
            var ruleDefs = doc.Root.Element("RuleDefinitions");
            if (ruleDefs == null) return snapshots;

            var allRules = (ruleDefs.Element("EnableRules")?.Elements("EnableRule") ?? Enumerable.Empty<XElement>())
                .Concat(ruleDefs.Element("DisplayRules")?.Elements("DisplayRule") ?? Enumerable.Empty<XElement>());

            foreach (var rule in allRules)
            {
                var key = GetRuleScopeKey(rule);
                if (ruleKeys.Contains(key))
                    snapshots[key] = rule.ToString(SaveOptions.DisableFormatting);
            }
            return snapshots;
        }

        internal static HashSet<string> FilterUnchangedLegacyRuleKeys(XDocument currentDoc, Dictionary<string, string> originalSnapshots)
        {
            var unchanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (currentDoc?.Root == null || originalSnapshots == null || originalSnapshots.Count == 0) return unchanged;
            var ruleDefs = currentDoc.Root.Element("RuleDefinitions");
            if (ruleDefs == null) return unchanged;

            var allRules = (ruleDefs.Element("EnableRules")?.Elements("EnableRule") ?? Enumerable.Empty<XElement>())
                .Concat(ruleDefs.Element("DisplayRules")?.Elements("DisplayRule") ?? Enumerable.Empty<XElement>());

            foreach (var rule in allRules)
            {
                var key = GetRuleScopeKey(rule);
                if (originalSnapshots.TryGetValue(key, out var before) &&
                    string.Equals(before, rule.ToString(SaveOptions.DisableFormatting), StringComparison.Ordinal))
                {
                    unchanged.Add(key);
                }
            }
            return unchanged;
        }

        internal static (HashSet<string> EnableRules, HashSet<string> DisplayRules) ExtractSchemaRuleGroups()
        {
            var enableRules = new HashSet<string>(StringComparer.Ordinal);
            var displayRules = new HashSet<string>(StringComparer.Ordinal);

            var assembly = Assembly.GetExecutingAssembly();
            var resourceName = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("RibbonTypes.xsd", StringComparison.OrdinalIgnoreCase));
            if (resourceName == null)
                return (enableRules, displayRules);

            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null)
                return (enableRules, displayRules);

            var doc = XDocument.Load(stream);
            XNamespace xs = "http://www.w3.org/2001/XMLSchema";

            foreach (var group in doc.Descendants(xs + "group"))
            {
                var name = (string)group.Attribute("name");
                if (string.Equals(name, "EnableRulesGroup", StringComparison.Ordinal))
                {
                    foreach (var el in group.Descendants(xs + "element"))
                    {
                        var elName = (string)el.Attribute("name");
                        if (!string.IsNullOrWhiteSpace(elName))
                            enableRules.Add(elName);
                    }
                }
                else if (string.Equals(name, "DisplayRulesGroup", StringComparison.Ordinal))
                {
                    foreach (var el in group.Descendants(xs + "element"))
                    {
                        var elName = (string)el.Attribute("name");
                        if (!string.IsNullOrWhiteSpace(elName))
                            displayRules.Add(elName);
                    }
                }
            }

            return (enableRules, displayRules);
        }

        private static XmlSchemaSet GetRibbonSchemaSet()
        {
            if (_cachedSchemaSet != null) return _cachedSchemaSet;

            lock (_schemaLock)
            {
                if (_cachedSchemaSet != null) return _cachedSchemaSet;

                var assembly = Assembly.GetExecutingAssembly();
                var resourceNames = assembly.GetManifestResourceNames();

                string[] schemaFiles = ["RibbonCore.xsd", "RibbonTypes.xsd", "RibbonWSS.xsd"];

                var schemas = new XmlSchemaSet();
                foreach (var schemaFile in schemaFiles)
                {
                    var resourceName = resourceNames.FirstOrDefault(n => n.EndsWith(schemaFile));
                    if (resourceName == null) continue;

                    using var stream = assembly.GetManifestResourceStream(resourceName);
                    if (stream == null) continue;

                    var schema = XmlSchema.Read(stream, null);
                    if (schema != null)
                        schemas.Add(schema);
                }

                if (schemas.Count > 0)
                {
                    schemas.Compile();
                    _cachedSchemaSet = schemas;
                }

                return _cachedSchemaSet;
            }
        }

        public bool IsOobButton(string entityName, string buttonId)
        {
            try
            {
                byte[] compressedXml;
                if (RibbonXmlHelpers.IsApplicationRibbon(entityName))
                {
                    var appResponse = (RetrieveApplicationRibbonResponse)_orgService.Execute(new RetrieveApplicationRibbonRequest());
                    compressedXml = appResponse?.CompressedApplicationRibbonXml;
                }
                else
                {
                    var filter = DetectRibbonFilter(buttonId);
                    var request = new RetrieveEntityRibbonRequest
                    {
                        EntityName = entityName,
                        RibbonLocationFilter = filter
                    };
                    var response = (RetrieveEntityRibbonResponse)_orgService.Execute(request);
                    compressedXml = response?.CompressedEntityXml;
                }

                if (compressedXml == null || compressedXml.Length == 0)
                    return true;

                using var ms = new MemoryStream(compressedXml);
                using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
                var entry = zip.GetEntry("RibbonXml.xml") ??
                            zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
                if (entry == null) return true;
                using var strm = entry.Open();
                var doc = XDocument.Load(strm);

                var buttonEl = doc.Descendants("Button")
                    .Concat(doc.Descendants("FlyoutAnchor"))
                    .Concat(doc.Descendants("SplitButton"))
                    .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, buttonId, StringComparison.OrdinalIgnoreCase));

                if (buttonEl == null) return true;

                var solutionName = (string)buttonEl.Attribute("SolutionUniqueName") ?? "";
                return solutionName.Equals("System", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return true;
            }
        }

        public XElement TryGetOobCommandDefinition(string entityName, string commandId) =>
            RibbonLayerReader.TryReadOobCommandDefinition(_orgService, entityName, commandId);

        public XElement TryGetOobCommandDefinition(string entityName, string commandId, out string diagnosticError) =>
            RibbonLayerReader.TryReadOobCommandDefinition(_orgService, entityName, commandId, out diagnosticError);

        public string TryResolveButtonCommandId(string entityName, string buttonId) =>
            RibbonLayerReader.TryResolveButtonCommandId(_orgService, entityName, buttonId);

        public static RibbonLocationFilters DetectRibbonFilter(string buttonId)
        {
            if (buttonId.StartsWith("Mscrm.HomepageGrid.", StringComparison.OrdinalIgnoreCase) ||
                buttonId.StartsWith("Mscrm.Form.", StringComparison.OrdinalIgnoreCase) == false &&
                buttonId.Contains(".HomepageGrid.", StringComparison.OrdinalIgnoreCase))
                return RibbonLocationFilters.HomepageGrid;

            if (buttonId.StartsWith("Mscrm.SubGrid.", StringComparison.OrdinalIgnoreCase) ||
                buttonId.Contains(".SubGrid.", StringComparison.OrdinalIgnoreCase))
                return RibbonLocationFilters.SubGrid;

            return RibbonLocationFilters.Form;
        }

        private static readonly Regex JsIdentifierRegex = new(@"^[a-zA-Z_$][a-zA-Z_$0-9.]*$", RegexOptions.Compiled);
        private static readonly Regex BooleanValueRegex = new(@"^(true|false|1|0)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly HashSet<string> ParameterTags = new(StringComparer.Ordinal)
        {
            "BoolParameter", "CrmParameter", "DecimalParameter", "IntParameter", "StringParameter"
        };
        private static readonly HashSet<string> UrlDisallowedCrmParams = new(StringComparer.Ordinal)
        {
            "SelectedControlSelectedItemReferences",
            "SelectedControlAllItemReferences",
            "SelectedControlUnselectedItemReferences"
        };
        private static readonly string[] DangerousUrlSchemes =
        [
            "javascript:", "vbscript:", "data:", "file:", "blob:", "about:"
        ];
        private static readonly HashSet<string> ValidCrmClientTypes = new(StringComparer.Ordinal)
        {
            "Web", "Outlook"
        };
        private static readonly HashSet<string> ValidEntityPropertyNames = new(StringComparer.Ordinal)
        {
            "DuplicateDetectionEnabled", "GridFiltersEnabled", "HasStateCode", "IsConnectionsEnabled",
            "MailMergeEnabled", "WorksWithQueue", "HasActivities", "IsActivity", "HasNotes",
            "IsCustomizable", "IsActivityParty", "HasEmailAddresses", "IsChildEntity",
            "IsImportable", "IsEnabledForCharts", "IsBusinessProcessEnabled", "HasFeedback", "IsBPFEntity"
        };
        private static readonly HashSet<string> ValidPrivilegeDepths = new(StringComparer.Ordinal)
        {
            "None", "Basic", "Local", "Deep", "Global"
        };

        /// <summary>
        /// Validates a Ribbon URL or PageRule address, allowing http(s)://, $webresource:, or root-relative paths,
        /// and rejecting empty/bare values and dangerous schemes (javascript:, vbscript:, data:, file:, blob:, about:).
        /// </summary>
        internal static string ValidateSafeUrlAddress(string address, string contextLabel)
        {
            if (string.IsNullOrWhiteSpace(address))
                return $"{contextLabel} has no Address.";

            var trimmed = address.Trim();
            var normalizedForScheme = Regex.Replace(trimmed, @"[\x00-\x20]+", "");
            foreach (var dangerous in DangerousUrlSchemes)
            {
                if (normalizedForScheme.StartsWith(dangerous, StringComparison.OrdinalIgnoreCase))
                    return $"{contextLabel} uses disallowed URL scheme '{dangerous}' in Address \"{trimmed}\".";
            }

            if (Regex.IsMatch(trimmed, @"^(https?://|\$webresource:)$", RegexOptions.IgnoreCase))
                return $"{contextLabel} has no Address.";

            if (trimmed.StartsWith("$webresource:", StringComparison.OrdinalIgnoreCase))
            {
                var wr = trimmed.Substring("$webresource:".Length).Trim();
                if (string.IsNullOrWhiteSpace(wr))
                    return $"{contextLabel} has no Address.";
                return null;
            }

            if (trimmed.StartsWith("/", StringComparison.Ordinal))
                return null;

            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            {
                if (uri.Scheme is "http" or "https")
                {
                    if (string.IsNullOrWhiteSpace(uri.Host))
                        return $"{contextLabel} Address \"{trimmed}\" has no host.";
                    return null;
                }
                return $"{contextLabel} uses unsupported URL scheme '{uri.Scheme}:' in Address \"{trimmed}\". Allowed: http, https, $webresource:, or root-relative path.";
            }

            return $"{contextLabel} Address \"{trimmed}\" is not a valid URL, $webresource: reference, or root-relative path.";
        }

        /// <summary>
        /// Pre-publish semantic checks modeled on RibbonTypes.xsd &amp; Dataverse import rules:
        /// catches empty rules, malformed OrRules, invalid JS identifiers, bare $webresource:,
        /// invalid Url/JS parameter Name usage, invalid numeric/boolean values, deprecated CrmParameters,
        /// Tab/Group/Scaling/MaxSize structural issues, and TabDisplayRules scope violations.
        /// </summary>
        public static (List<string> Errors, List<string> Warnings) ValidateRibbonSemantics(string ribbonXml) =>
            ValidateRibbonSemantics(ribbonXml, preservedLegacySingleBranchOrRuleKeys: null, isApplicationRibbon: null);

        public static (List<string> Errors, List<string> Warnings) ValidateRibbonSemantics(
            string ribbonXml,
            ISet<string> preservedLegacySingleBranchOrRuleKeys,
            bool? isApplicationRibbon = null)
        {
            var errors = new List<string>();
            var warnings = new List<string>();
            if (string.IsNullOrWhiteSpace(ribbonXml))
                return (errors, warnings);

            XDocument doc;
            try
            {
                doc = XDocument.Parse(ribbonXml);
            }
            catch (Exception ex)
            {
                errors.Add($"Invalid RibbonDiffXml: {ex.Message}");
                return (errors, warnings);
            }

            ValidateRibbonStructureSemantics(doc, errors);

            foreach (var cmd in doc.Descendants("CommandDefinition"))
            {
                var cmdId = (string)cmd.Attribute("Id") ?? "(unknown)";
                var where = $"Command {cmdId}";
                var actionsRoot = cmd.Element("Actions") ?? cmd;
                foreach (var action in actionsRoot.Elements().Where(e => e.Name.LocalName is "JavaScriptFunction" or "Url"))
                    ValidateActionOrStep(action, where, isStep: false, isEnableRule: false, errors, warnings);
            }

            var ruleDefs = doc.Root?.Element("RuleDefinitions");
            ValidateTabDisplayRulesSemantics(ruleDefs?.Element("TabDisplayRules"), isApplicationRibbon, errors);

            var ruleDefinitions = (ruleDefs?.Element("EnableRules")?.Elements("EnableRule") ?? Enumerable.Empty<XElement>())
                .Concat(ruleDefs?.Element("DisplayRules")?.Elements("DisplayRule") ?? Enumerable.Empty<XElement>());

            foreach (var rule in ruleDefinitions)
            {
                var isEnableRule = rule.Name.LocalName == "EnableRule";
                var ruleId = (string)rule.Attribute("Id") ?? "(unknown)";
                var ruleKey = GetRuleScopeKey(rule);
                var where = $"{(isEnableRule ? "Enable" : "Display")} rule {ruleId}";
                var steps = rule.Elements().ToList();
                if (steps.Count == 0)
                {
                    errors.Add($"{where} has no steps — add one, or remove the rule from its commands.");
                    continue;
                }

                for (var stepIdx = 0; stepIdx < steps.Count; stepIdx++)
                {
                    var step = steps[stepIdx];
                    if (step.Name.LocalName != "OrRule")
                    {
                        ValidateActionOrStep(step, where, isStep: true, isEnableRule, errors, warnings);
                        continue;
                    }

                    var ors = step.Elements("Or").ToList();
                    if (ors.Count < 2)
                    {
                        if (ors.Count == 1 &&
                            preservedLegacySingleBranchOrRuleKeys != null &&
                            preservedLegacySingleBranchOrRuleKeys.Contains(ruleKey))
                        {
                            warnings.Add($"{where}: preserved legacy OrRule has only 1 <Or> alternative (kept unchanged).");
                        }
                        else
                        {
                            errors.Add($"{where}: an OrRule needs at least 2 <Or> alternatives (found {ors.Count}).");
                        }
                    }

                    for (var orIdx = 0; orIdx < ors.Count; orIdx++)
                    {
                        var or = ors[orIdx];
                        var inner = or.Elements().ToList();
                        if (inner.Count == 0)
                            errors.Add($"{where}: an <Or> alternative of its OrRule has no steps.");
                        for (var innerIdx = 0; innerIdx < inner.Count; innerIdx++)
                        {
                            var s = inner[innerIdx];
                            if (s.Name.LocalName == "OrRule")
                            {
                                var violationPath = $"{rule.Name.LocalName}[@Id='{ruleId}']/OrRule[{stepIdx}]/Or[{orIdx}]/OrRule[{innerIdx}]";
                                errors.Add($"{where} ({violationPath}): an OrRule cannot contain another OrRule.");
                            }
                            else
                            {
                                ValidateActionOrStep(s, where, isStep: true, isEnableRule, errors, warnings);
                            }
                        }
                    }
                }
            }

            return (errors, warnings);
        }

        private static void ValidateTabDisplayRulesSemantics(XElement tabDisplayRulesEl, bool? isApplicationRibbon, List<string> errors)
        {
            if (tabDisplayRulesEl == null) return;

            var seenTabCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tdr in tabDisplayRulesEl.Elements("TabDisplayRule"))
            {
                var tabCommand = ((string)tdr.Attribute("TabCommand"))?.Trim();
                if (string.IsNullOrWhiteSpace(tabCommand))
                {
                    errors.Add("TabDisplayRule is missing required TabCommand attribute.");
                    continue;
                }

                if (!seenTabCommands.Add(tabCommand))
                    errors.Add($"Duplicate TabDisplayRule for TabCommand '{tabCommand}'.");

                var where = $"TabDisplayRule {tabCommand}";
                var children = tdr.Elements().ToList();
                if (children.Count == 0)
                {
                    errors.Add($"{where} has no rules — add at least one EntityRule (or PageRule on ApplicationRibbon).");
                    continue;
                }

                foreach (var child in children)
                {
                    if (child.Name.LocalName == "EntityRule")
                    {
                        var ctx = (string)child.Attribute("Context");
                        if (!string.IsNullOrWhiteSpace(ctx) && !Regex.IsMatch(ctx.Trim(), @"^[a-zA-Z_][a-zA-Z_0-9]*$"))
                            errors.Add($"{where}: EntityRule Context \"{ctx}\" is invalid.");
                        var appliesTo = (string)child.Attribute("AppliesTo");
                        if (!string.IsNullOrWhiteSpace(appliesTo) && appliesTo is not ("PrimaryEntity" or "SelectedEntity"))
                            errors.Add($"{where}: EntityRule AppliesTo \"{appliesTo}\" must be PrimaryEntity or SelectedEntity.");
                    }
                    else if (child.Name.LocalName == "PageRule")
                    {
                        if (isApplicationRibbon == false)
                        {
                            errors.Add($"{where}: PageRule is not allowed in entity TabDisplayRules (only EntityRule is valid for entity ribbons; PageRule is allowed on ApplicationRibbon).");
                        }
                        var addrErr = ValidateSafeUrlAddress((string)child.Attribute("Address"), $"{where}: PageRule");
                        if (addrErr != null)
                            errors.Add(addrErr);
                    }
                    else
                    {
                        errors.Add($"{where}: unsupported child element <{child.Name.LocalName}> in TabDisplayRule.");
                    }
                }
            }
        }

        private static void ValidateRibbonStructureSemantics(XDocument doc, List<string> errors)
        {
            var customActions = doc.Root?.Element("CustomActions");
            if (customActions == null) return;

            // Collect template -> layout titles from <Templates><RibbonTemplates>
            var templateLayouts = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var gt in doc.Root.Element("Templates")?.Descendants("GroupTemplate") ?? Enumerable.Empty<XElement>())
            {
                var gtId = ((string)gt.Attribute("Id"))?.Trim();
                if (string.IsNullOrWhiteSpace(gtId)) continue;
                var layouts = new HashSet<string>(
                    gt.Elements("Layout")
                        .Select(l => ((string)l.Attribute("Title"))?.Trim())
                        .Where(t => !string.IsNullOrWhiteSpace(t)),
                    StringComparer.OrdinalIgnoreCase);
                templateLayouts[gtId] = layouts;
            }

            // Duplicate ID checks across structural nodes
            var seenCustomActionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ca in customActions.Elements("CustomAction"))
            {
                var id = ((string)ca.Attribute("Id"))?.Trim();
                if (!string.IsNullOrWhiteSpace(id) && !seenCustomActionIds.Add(id))
                    errors.Add($"Duplicate CustomAction Id '{id}'.");
            }

            var seenTabIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenGroupIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tab in customActions.Descendants("Tab"))
            {
                var tabId = ((string)tab.Attribute("Id"))?.Trim();
                if (string.IsNullOrWhiteSpace(tabId))
                    errors.Add("Tab is missing required Id attribute.");
                else if (!seenTabIds.Add(tabId))
                    errors.Add($"Duplicate Tab Id '{tabId}'.");
            }

            var allGroupTemplatesById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var grp in customActions.Descendants("Group"))
            {
                var grpId = ((string)grp.Attribute("Id"))?.Trim();
                if (string.IsNullOrWhiteSpace(grpId))
                {
                    errors.Add("Group is missing required Id attribute.");
                    continue;
                }
                if (!seenGroupIds.Add(grpId))
                    errors.Add($"Duplicate Group Id '{grpId}'.");
                allGroupTemplatesById[grpId] = ((string)grp.Attribute("Template"))?.Trim();
            }

            // Validate each Tab's Groups and Scaling (MaxSize + Scale)
            foreach (var tab in customActions.Descendants("Tab"))
            {
                var tabId = ((string)tab.Attribute("Id"))?.Trim() ?? "(unknown)";
                var tabGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var g in tab.Element("Groups")?.Elements("Group") ?? Enumerable.Empty<XElement>())
                {
                    var gId = ((string)g.Attribute("Id"))?.Trim();
                    if (!string.IsNullOrWhiteSpace(gId))
                        tabGroups.Add(gId);
                }

                // Also include standalone CustomAction <Group> targeting this tab's Groups._children
                var groupLocPrefix = $"{tabId}.Groups._children";
                foreach (var ca in customActions.Elements("CustomAction"))
                {
                    var loc = ((string)ca.Attribute("Location"))?.Trim();
                    if (string.Equals(loc, groupLocPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var g in ca.Descendants("Group"))
                        {
                            var gId = ((string)g.Attribute("Id"))?.Trim();
                            if (!string.IsNullOrWhiteSpace(gId))
                                tabGroups.Add(gId);
                        }
                    }
                }

                var scalingEl = tab.Element("Scaling");
                if (scalingEl == null) continue;

                var seenScalingItemIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var seenScaleSequences = new HashSet<int>();
                var sawScale = false;

                foreach (var child in scalingEl.Elements())
                {
                    var tag = child.Name.LocalName;
                    if (tag == "MaxSize")
                    {
                        if (sawScale)
                            errors.Add($"Tab '{tabId}': MaxSize '{(string)child.Attribute("Id")}' must appear before Scale elements in <Scaling>.");
                        ValidateScalingEntry(tabId, child, isScale: false, tabGroups, allGroupTemplatesById, templateLayouts, seenScalingItemIds, seenScaleSequences, errors);
                    }
                    else if (tag == "Scale")
                    {
                        sawScale = true;
                        ValidateScalingEntry(tabId, child, isScale: true, tabGroups, allGroupTemplatesById, templateLayouts, seenScalingItemIds, seenScaleSequences, errors);
                    }
                }

                // Also check standalone CustomAction MaxSize/Scale targeting this tab's Scaling._children
                var scalingLocPrefix = $"{tabId}.Scaling._children";
                foreach (var ca in customActions.Elements("CustomAction"))
                {
                    var loc = ((string)ca.Attribute("Location"))?.Trim();
                    if (!string.Equals(loc, scalingLocPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var ms in ca.Descendants("MaxSize"))
                        ValidateScalingEntry(tabId, ms, isScale: false, tabGroups, allGroupTemplatesById, templateLayouts, seenScalingItemIds, seenScaleSequences, errors);
                    foreach (var sc in ca.Descendants("Scale"))
                        ValidateScalingEntry(tabId, sc, isScale: true, tabGroups, allGroupTemplatesById, templateLayouts, seenScalingItemIds, seenScaleSequences, errors);
                }
            }
        }

        private static void ValidateScalingEntry(
            string tabId,
            XElement entry,
            bool isScale,
            HashSet<string> tabGroups,
            Dictionary<string, string> allGroupTemplatesById,
            Dictionary<string, HashSet<string>> templateLayouts,
            HashSet<string> seenScalingItemIds,
            HashSet<int> seenScaleSequences,
            List<string> errors)
        {
            var tag = isScale ? "Scale" : "MaxSize";
            var id = ((string)entry.Attribute("Id"))?.Trim();
            var groupId = ((string)entry.Attribute("GroupId"))?.Trim();
            var size = ((string)entry.Attribute("Size"))?.Trim();

            if (string.IsNullOrWhiteSpace(id))
                errors.Add($"Tab '{tabId}': {tag} is missing required Id attribute.");
            else if (!seenScalingItemIds.Add(id))
                errors.Add($"Tab '{tabId}': duplicate {tag} Id '{id}'.");

            if (string.IsNullOrWhiteSpace(groupId))
            {
                errors.Add($"Tab '{tabId}': {tag} '{id}' is missing required GroupId attribute.");
            }
            else if (!tabGroups.Contains(groupId))
            {
                errors.Add($"Tab '{tabId}': {tag} '{id}' references missing GroupId '{groupId}' (not declared in Tab '{tabId}').");
            }
            else if (!string.IsNullOrWhiteSpace(size) &&
                     allGroupTemplatesById.TryGetValue(groupId, out var templateId) &&
                     !string.IsNullOrWhiteSpace(templateId) &&
                     templateLayouts.TryGetValue(templateId, out var allowedSizes) &&
                     allowedSizes.Count > 0)
            {
                var isPopupAllowed = isScale && string.Equals(size, "Popup", StringComparison.OrdinalIgnoreCase);
                if (!isPopupAllowed && !allowedSizes.Contains(size))
                    errors.Add($"Tab '{tabId}': {tag} '{id}' Size '{size}' does not match any Layout Title in GroupTemplate '{templateId}' (valid: {string.Join(", ", allowedSizes)}).");
            }

            if (string.IsNullOrWhiteSpace(size))
                errors.Add($"Tab '{tabId}': {tag} '{id}' is missing required Size attribute.");

            var seqRaw = ((string)entry.Attribute("Sequence"))?.Trim();
            if (!string.IsNullOrWhiteSpace(seqRaw))
            {
                if (!int.TryParse(seqRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seq) || seq < 0)
                    errors.Add($"Tab '{tabId}': {tag} '{id}' Sequence \"{seqRaw}\" must be a non-negative integer.");
                else if (isScale && !seenScaleSequences.Add(seq))
                    errors.Add($"Tab '{tabId}': duplicate Scale Sequence {seq} on '{id}'.");
            }
        }

        private static void ValidateActionOrStep(XElement el, string where, bool isStep, bool isEnableRule, List<string> errors, List<string> warnings)
        {
            var tag = el.Name.LocalName;
            if (tag is "JavaScriptFunction" or "CustomRule")
            {
                var fn = (string)el.Attribute("FunctionName");
                var lib = (string)el.Attribute("Library");
                if (string.IsNullOrWhiteSpace(fn))
                    errors.Add($"{where}: {tag} has no FunctionName.");
                else if (!JsIdentifierRegex.IsMatch(fn.Trim()))
                    errors.Add($"{where}: FunctionName \"{fn}\" is not a valid JavaScript identifier.");

                if (string.IsNullOrWhiteSpace(lib) || Regex.IsMatch(lib.Trim(), @"^\$webresource:\s*$", RegexOptions.IgnoreCase))
                    errors.Add($"{where}: {tag} Library names no web resource.");
            }
            else if (tag == "Url")
            {
                var addrErr = ValidateSafeUrlAddress((string)el.Attribute("Address"), $"{where}: Url");
                if (addrErr != null)
                    errors.Add(addrErr);

                CheckAttrType(el, "WinMode", where, s => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var wm) && wm is >= 0 and <= 2, "an integer between 0 and 2", errors);
                CheckAttrType(el, "PassParams", where, s => BooleanValueRegex.IsMatch(s), "true or false", errors);
            }
            else if (tag == "PageRule")
            {
                var addrErr = ValidateSafeUrlAddress((string)el.Attribute("Address"), $"{where}: PageRule");
                if (addrErr != null)
                    errors.Add(addrErr);
            }
            else if (tag == "CrmClientTypeRule")
            {
                var clientType = ((string)el.Attribute("Type"))?.Trim();
                if (string.IsNullOrWhiteSpace(clientType) || !ValidCrmClientTypes.Contains(clientType))
                    errors.Add($"{where}: CrmClientTypeRule Type \"{clientType}\" must be Web or Outlook.");
            }
            else if (tag == "EntityPropertyRule")
            {
                if (isEnableRule)
                    errors.Add($"{where}: EntityPropertyRule is Display-only and cannot be used in an EnableRule.");
                var propName = ((string)el.Attribute("PropertyName"))?.Trim();
                if (string.IsNullOrWhiteSpace(propName) || !ValidEntityPropertyNames.Contains(propName))
                    errors.Add($"{where}: EntityPropertyRule PropertyName \"{propName}\" is not a valid entity property.");
                var propVal = ((string)el.Attribute("PropertyValue"))?.Trim();
                if (string.IsNullOrWhiteSpace(propVal) || !BooleanValueRegex.IsMatch(propVal))
                    errors.Add($"{where}: EntityPropertyRule PropertyValue \"{propVal}\" is not true or false.");
            }
            else if (tag == "MiscellaneousPrivilegeRule")
            {
                if (isEnableRule)
                    errors.Add($"{where}: MiscellaneousPrivilegeRule is Display-only and cannot be used in an EnableRule.");
                var privName = ((string)el.Attribute("PrivilegeName"))?.Trim();
                if (string.IsNullOrWhiteSpace(privName))
                    errors.Add($"{where}: MiscellaneousPrivilegeRule has no PrivilegeName.");
                var privDepth = ((string)el.Attribute("PrivilegeDepth"))?.Trim();
                if (!string.IsNullOrWhiteSpace(privDepth) && !ValidPrivilegeDepths.Contains(privDepth))
                    errors.Add($"{where}: MiscellaneousPrivilegeRule PrivilegeDepth \"{privDepth}\" is not valid.");
            }
            else if (tag == "SelectionCountRule")
            {
                CheckAttrType(el, "Minimum", where, s => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out _), "a whole number", errors);
                CheckAttrType(el, "Maximum", where, s => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out _), "a whole number", errors);
            }

            if (isStep)
            {
                CheckAttrType(el, "Default", where, s => BooleanValueRegex.IsMatch(s), "true or false", errors);
                CheckAttrType(el, "InvertResult", where, s => BooleanValueRegex.IsMatch(s), "true or false", errors);
            }

            foreach (var p in el.Elements().Where(c => ParameterTags.Contains(c.Name.LocalName)))
            {
                var pTag = p.Name.LocalName;
                var pVal = (string)p.Attribute("Value");
                if (pVal == null || (string.IsNullOrWhiteSpace(pVal) && pTag != "StringParameter"))
                    errors.Add($"{where}: {pTag} has no Value.");

                if (tag == "Url")
                {
                    if (string.IsNullOrWhiteSpace((string)p.Attribute("Name")))
                        errors.Add($"{where}: a {pTag} of Url must have a Name attribute.");
                    if (pTag == "CrmParameter" && pVal != null && UrlDisallowedCrmParams.Contains(pVal.Trim()))
                        errors.Add($"{where}: CrmParameter Value=\"{pVal}\" is not allowed inside <Url>.");
                }
                else if (p.Attribute("Name") != null)
                {
                    errors.Add($"{where}: a {pTag} of {tag} cannot have a Name attribute.");
                }

                if (pTag == "CrmParameter" && pVal != null)
                {
                    var trimmed = pVal.Trim();
                    if (trimmed == "PrimaryEntityTypeCode")
                        warnings.Add($"{where}: CrmParameter PrimaryEntityTypeCode is deprecated; prefer PrimaryEntityTypeName.");
                    else if (trimmed == "SelectedEntityTypeCode")
                        warnings.Add($"{where}: CrmParameter SelectedEntityTypeCode is deprecated; prefer SelectedEntityTypeName.");
                }

                if (pTag == "IntParameter")
                    CheckAttrType(p, "Value", where, s => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out _), "a whole number", errors);
                else if (pTag == "DecimalParameter")
                    CheckAttrType(p, "Value", where, s => decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _), "a number", errors);
                else if (pTag == "BoolParameter")
                    CheckAttrType(p, "Value", where, s => BooleanValueRegex.IsMatch(s), "true or false", errors);
            }
        }

        private static void CheckAttrType(XElement el, string attrName, string where, Func<string, bool> predicate, string expected, List<string> errors)
        {
            var raw = (string)el.Attribute(attrName);
            if (string.IsNullOrWhiteSpace(raw)) return;
            if (!predicate(raw.Trim()))
                errors.Add($"{where}: {el.Name.LocalName} {attrName}=\"{raw}\" is not {expected}.");
        }
    }
}
