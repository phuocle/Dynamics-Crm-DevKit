#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Command
{
    internal sealed record CommandParameterSpec(
        string Kind,
        string? CrmValue = null,
        string? StringValue = null,
        bool BoolValue = false,
        int IntValue = 0,
        decimal DecimalValue = 0m);

    /// <summary>
    /// Unified JavaScript / CustomRule parameter parser and compiler for both
    /// Classic RibbonDiffXml (&lt;CrmParameter/&gt;, &lt;StringParameter/&gt;, etc.)
    /// and Modern Commanding (appaction.onclickeventjavascriptparameters JSON).
    /// </summary>
    internal static class CommandParameterBuilder
    {
        private static readonly string[] CanonicalCrmParameters =
        [
            "PrimaryControl",
            "PrimaryControlId",
            "SelectedControl",
            "CommandProperties",
            "PrimaryEntityTypeCode",
            "PrimaryEntityTypeName",
            "FirstPrimaryItemId",
            "PrimaryItemIds",
            "SelectedEntityTypeCode",
            "SelectedEntityTypeName",
            "FirstSelectedItemId",
            "SelectedControlSelectedItemCount",
            "SelectedControlSelectedItemIds",
            "SelectedControlSelectedItemReferences",
            "SelectedControlAllItemCount",
            "SelectedControlAllItemIds",
            "SelectedControlAllItemReferences",
            "SelectedControlUnselectedItemCount",
            "SelectedControlUnselectedItemIds",
            "SelectedControlUnselectedItemReferences",
            "OrgName",
            "OrgLcid",
            "UserLcid"
        ];

        private static readonly Dictionary<string, string> CrmParameterByUpper =
            CanonicalCrmParameters.ToDictionary(v => v, v => v, StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, int> ModernCrmTypeCodes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["PrimaryEntityTypeCode"] = 1,
            ["PrimaryEntityTypeName"] = 2,
            ["PrimaryItemIds"] = 3,
            ["FirstPrimaryItemId"] = 4,
            ["PrimaryControl"] = 5,
            ["SelectedEntityTypeCode"] = 7,
            ["SelectedEntityTypeName"] = 8,
            ["FirstSelectedItemId"] = 10,
            ["SelectedControl"] = 12,
            ["SelectedControlSelectedItemIds"] = 23,
            ["SelectedControlSelectedItemReferences"] = 24
        };

        private const int ModernBoolTypeCode = 18;
        private const int ModernDecimalTypeCode = 19;
        private const int ModernIntTypeCode = 20;
        private const int ModernStringTypeCode = 21;

        internal static readonly HashSet<string> RibbonParameterTagNames = new(StringComparer.Ordinal)
        {
            "CrmParameter",
            "StringParameter",
            "BoolParameter",
            "IntParameter",
            "DecimalParameter"
        };

        internal static List<CommandParameterSpec> DefaultForSurface(string? surface) =>
            string.Equals(surface, "form", StringComparison.OrdinalIgnoreCase)
                ? [new CommandParameterSpec("crm", CrmValue: "PrimaryControl")]
                : [
                    new CommandParameterSpec("crm", CrmValue: "SelectedControl"),
                    new CommandParameterSpec("crm", CrmValue: "SelectedControlSelectedItemIds")
                ];

        internal static List<CommandParameterSpec>? DefaultForLocation(int locationValue) => locationValue switch
        {
            0 => [new CommandParameterSpec("crm", CrmValue: "PrimaryControl")],
            1 or 2 or 3 =>
            [
                new CommandParameterSpec("crm", CrmValue: "SelectedControl"),
                new CommandParameterSpec("crm", CrmValue: "SelectedControlSelectedItemIds")
            ],
            _ => null
        };

        internal static (List<CommandParameterSpec>? Specs, string? Error) ParseJson(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return (null, "parameters must be a JSON array.");

            try
            {
                using var doc = JsonDocument.Parse(json);
                return Parse(doc.RootElement);
            }
            catch (JsonException ex)
            {
                return (null, $"parameters is not valid JSON: {ex.Message}");
            }
        }

        internal static (List<CommandParameterSpec>? Specs, string? Error) Parse(JsonElement arrayElement)
        {
            if (arrayElement.ValueKind != JsonValueKind.Array)
                return (null, "parameters must be a JSON array (e.g. [\"PrimaryControl\", {\"type\":\"string\",\"value\":\"approve\"}]).");

            var specs = new List<CommandParameterSpec>();
            var index = 0;
            foreach (var item in arrayElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var raw = item.GetString()?.Trim();
                    if (string.IsNullOrWhiteSpace(raw) || !CrmParameterByUpper.TryGetValue(raw, out var canonical))
                        return (null, $"Unknown CrmParameter '{raw}' at index {index}. Valid values: {string.Join(", ", CanonicalCrmParameters)}.");
                    specs.Add(new CommandParameterSpec("crm", CrmValue: canonical));
                }
                else if (item.ValueKind == JsonValueKind.Object)
                {
                    var (spec, err) = ParseStaticObject(item, index);
                    if (err != null || spec == null)
                        return (null, err);
                    specs.Add(spec);
                }
                else
                {
                    return (null, $"Parameter at index {index} must be a CrmParameter string or a typed static object ({{\"type\":\"string|bool|int|decimal\",\"value\":...}}).");
                }
                index++;
            }

            return (specs, null);
        }

        private static (CommandParameterSpec? Spec, string? Error) ParseStaticObject(JsonElement obj, int index)
        {
            if (obj.TryGetProperty("type", out var typeProp))
            {
                if (typeProp.ValueKind != JsonValueKind.String)
                    return (null, $"Parameter at index {index}: 'type' must be 'string', 'bool', 'int', or 'decimal'.");
                if (!obj.TryGetProperty("value", out var valueProp))
                    return (null, $"Parameter at index {index}: 'value' is required when 'type' is specified.");

                return ParseTypedValue(typeProp.GetString()?.Trim().ToLowerInvariant(), valueProp, index);
            }

            // Shorthand: {"string": "..."} | {"bool": true} | {"int": 42} | {"decimal": 1.5}
            var props = obj.EnumerateObject().ToList();
            if (props.Count == 1)
            {
                var p = props[0];
                var kind = p.Name.Trim().ToLowerInvariant();
                if (kind is "string" or "bool" or "int" or "decimal")
                    return ParseTypedValue(kind, p.Value, index);
            }

            return (null, $"Static parameter object at index {index} must have {{\"type\":\"string|bool|int|decimal\",\"value\":...}} or shorthand {{\"string\":\"...\"}}.");
        }

        private static (CommandParameterSpec? Spec, string? Error) ParseTypedValue(string? kind, JsonElement valueProp, int index)
        {
            switch (kind)
            {
                case "string":
                    if (valueProp.ValueKind != JsonValueKind.String)
                        return (null, $"Parameter at index {index}: 'string' parameter requires a JSON string value.");
                    return (new CommandParameterSpec("string", StringValue: valueProp.GetString() ?? ""), null);

                case "bool":
                    if (valueProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return (null, $"Parameter at index {index}: 'bool' parameter requires a JSON boolean value.");
                    return (new CommandParameterSpec("bool", BoolValue: valueProp.GetBoolean()), null);

                case "int":
                    if (valueProp.ValueKind != JsonValueKind.Number || !valueProp.TryGetInt32(out var intVal))
                        return (null, $"Parameter at index {index}: 'int' parameter requires a 32-bit integer value.");
                    return (new CommandParameterSpec("int", IntValue: intVal), null);

                case "decimal":
                    if (valueProp.ValueKind != JsonValueKind.Number || !valueProp.TryGetDecimal(out var decVal))
                        return (null, $"Parameter at index {index}: 'decimal' parameter requires a numeric value.");
                    return (new CommandParameterSpec("decimal", DecimalValue: decVal), null);

                default:
                    return (null, $"Parameter at index {index}: unsupported static type '{kind}'. Valid: 'string', 'bool', 'int', 'decimal'.");
            }
        }

        internal static XElement[] ToRibbonXmlElements(IEnumerable<CommandParameterSpec> specs) =>
            specs.Select(s => s.Kind switch
            {
                "crm" => new XElement("CrmParameter", new XAttribute("Value", s.CrmValue!)),
                "string" => new XElement("StringParameter", new XAttribute("Value", s.StringValue ?? "")),
                "bool" => new XElement("BoolParameter", new XAttribute("Value", s.BoolValue ? "true" : "false")),
                "int" => new XElement("IntParameter", new XAttribute("Value", s.IntValue.ToString(CultureInfo.InvariantCulture))),
                "decimal" => new XElement("DecimalParameter", new XAttribute("Value", s.DecimalValue.ToString(CultureInfo.InvariantCulture))),
                _ => throw new InvalidOperationException($"Unsupported parameter kind '{s.Kind}'.")
            }).ToArray();

        internal static void ReplaceRibbonParameters(XElement functionOrRuleElement, IEnumerable<CommandParameterSpec> specs)
        {
            functionOrRuleElement.Elements()
                .Where(e => RibbonParameterTagNames.Contains(e.Name.LocalName))
                .Remove();
            foreach (var el in ToRibbonXmlElements(specs))
                functionOrRuleElement.Add(el);
        }

        internal static (string? Json, string? Error) ToModernAppActionJson(IEnumerable<CommandParameterSpec> specs)
        {
            var arr = new JsonArray();
            foreach (var s in specs)
            {
                switch (s.Kind)
                {
                    case "crm":
                        if (!ModernCrmTypeCodes.TryGetValue(s.CrmValue!, out var code))
                            return (null, $"CrmParameter '{s.CrmValue}' is not supported by Dataverse modern appaction commands. Supported CrmParameters: {string.Join(", ", ModernCrmTypeCodes.Keys)}.");
                        arr.Add(new JsonObject { ["type"] = code, ["value"] = null });
                        break;
                    case "bool":
                        arr.Add(new JsonObject { ["type"] = ModernBoolTypeCode, ["value"] = s.BoolValue });
                        break;
                    case "decimal":
                        arr.Add(new JsonObject { ["type"] = ModernDecimalTypeCode, ["value"] = s.DecimalValue });
                        break;
                    case "int":
                        arr.Add(new JsonObject { ["type"] = ModernIntTypeCode, ["value"] = s.IntValue });
                        break;
                    case "string":
                        arr.Add(new JsonObject { ["type"] = ModernStringTypeCode, ["value"] = s.StringValue ?? "" });
                        break;
                }
            }
            return (arr.ToJsonString(), null);
        }
    }
}
