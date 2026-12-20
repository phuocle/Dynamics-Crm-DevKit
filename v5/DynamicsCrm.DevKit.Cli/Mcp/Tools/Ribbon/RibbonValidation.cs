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

        public static (List<string> Errors, List<string> Warnings) ValidateRibbonXml(string ribbonXml)
        {
            var errors = new List<string>();
            var warnings = new List<string>();

            try
            {
                var schemaSet = GetRibbonSchemaSet();
                if (schemaSet == null || schemaSet.Count == 0)
                    return (errors, warnings);

                var settings = new XmlReaderSettings
                {
                    ValidationType = ValidationType.Schema,
                    Schemas = schemaSet
                };

                settings.ValidationEventHandler += (sender, e) =>
                {
                    var location = e.Exception?.LineNumber > 0
                        ? $"Line {e.Exception.LineNumber}, Col {e.Exception.LinePosition}: "
                        : "";
                    var msg = $"{location}{e.Message}";

                    if (e.Message.Contains("not declared") || e.Severity == XmlSeverityType.Warning)
                        warnings.Add(msg);
                    else
                        errors.Add(msg);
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

        /// <summary>
        /// Pre-publish semantic checks modeled on RibbonTypes.xsd &amp; Dataverse import rules:
        /// catches empty rules, malformed OrRules, invalid JS identifiers, bare $webresource:,
        /// invalid Url/JS parameter Name usage, invalid numeric/boolean values, and deprecated CrmParameters.
        /// </summary>
        public static (List<string> Errors, List<string> Warnings) ValidateRibbonSemantics(string ribbonXml)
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

            foreach (var cmd in doc.Descendants("CommandDefinition"))
            {
                var cmdId = (string)cmd.Attribute("Id") ?? "(unknown)";
                var where = $"Command {cmdId}";
                var actionsRoot = cmd.Element("Actions") ?? cmd;
                foreach (var action in actionsRoot.Elements().Where(e => e.Name.LocalName is "JavaScriptFunction" or "Url"))
                    ValidateActionOrStep(action, where, isStep: false, errors, warnings);
            }

            var ruleDefs = doc.Root?.Element("RuleDefinitions");
            var ruleDefinitions = (ruleDefs?.Element("EnableRules")?.Elements("EnableRule") ?? Enumerable.Empty<XElement>())
                .Concat(ruleDefs?.Element("DisplayRules")?.Elements("DisplayRule") ?? Enumerable.Empty<XElement>());

            foreach (var rule in ruleDefinitions)
            {
                var ruleId = (string)rule.Attribute("Id") ?? "(unknown)";
                var where = $"{(rule.Name.LocalName == "EnableRule" ? "Enable" : "Display")} rule {ruleId}";
                var steps = rule.Elements().ToList();
                if (steps.Count == 0)
                {
                    errors.Add($"{where} has no steps — add one, or remove the rule from its commands.");
                    continue;
                }

                foreach (var step in steps)
                {
                    if (step.Name.LocalName != "OrRule")
                    {
                        ValidateActionOrStep(step, where, isStep: true, errors, warnings);
                        continue;
                    }

                    var ors = step.Elements("Or").ToList();
                    if (ors.Count < 2)
                        errors.Add($"{where}: an OrRule needs at least 2 <Or> alternatives (found {ors.Count}).");

                    foreach (var or in ors)
                    {
                        var inner = or.Elements().ToList();
                        if (inner.Count == 0)
                            errors.Add($"{where}: an <Or> alternative of its OrRule has no steps.");
                        foreach (var s in inner)
                        {
                            if (s.Name.LocalName == "OrRule")
                                errors.Add($"{where}: an OrRule cannot contain another OrRule.");
                            else
                                ValidateActionOrStep(s, where, isStep: true, errors, warnings);
                        }
                    }
                }
            }

            return (errors, warnings);
        }

        private static void ValidateActionOrStep(XElement el, string where, bool isStep, List<string> errors, List<string> warnings)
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
                var addr = (string)el.Attribute("Address");
                if (string.IsNullOrWhiteSpace(addr) || Regex.IsMatch(addr.Trim(), @"^(https?://|\$webresource:)$", RegexOptions.IgnoreCase))
                    errors.Add($"{where}: Url has no Address.");

                CheckAttrType(el, "WinMode", where, s => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out _), "a whole number", errors);
                CheckAttrType(el, "PassParams", where, s => BooleanValueRegex.IsMatch(s), "true or false", errors);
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
