using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Ids = DynamicsCrm.DevKit.Shared.Models.ControlDialogClassId;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;


internal static partial class DialogCompiler
{
    private sealed record Property(string Name, string Type, bool Self = false);
    private sealed record Adapter(string Kind, params Property[] Properties);
    private const string TextType = "SingleLine.Text";
    private static readonly Dictionary<string, Adapter> Adapters = new(StringComparer.Ordinal)
    {
        ["MscrmControls.FieldControls.PhoneNumberControl"] = new("text", new Property("value", "SingleLine.Phone", true)),
        ["MscrmControls.FieldControls.TimeControl"] = new("datetime", new Property("value", "DateAndTime.DateAndTime", true)),
        ["MscrmControls.FieldControls.ToggleControl"] = new("checkbox", new Property("value", "TwoOptions", true)),
        ["MscrmControls.FieldControls.EntityOptionSetControl"] = new("placeholder", new Property("value", TextType)),
        ["MscrmControls.RichTextEditor.RichTextEditorControl"] = new("placeholder"),
        ["MscrmControls.FieldControls.FileUploaderControl"] = new("placeholder", new("value", TextType, true), new("filename", TextType), new("size", "Whole.None")),
        ["MscrmControls.AppCommon.PartyListWrapper"] = new("placeholder", new("targetEntities", TextType), new("selectedEntities", TextType), new("isDisabled", TextType), new("disableMru", TextType)),
        ["MscrmControls.ConditionBuilder.ConditionBuilderControl"] = new("placeholder", new("entitylogicalname", TextType), new("fetchxml", TextType), new("isvalid", "Boolean"), new("validationerrormessage", TextType)),
        ["MscrmControls.RollupQuery.RollupQueryEditorControl"] = new("placeholder", new("entitylogicalname", TextType), new("fetchxml", TextType)),
        ["MscrmControls.Grid.FetchXmlResultsViewer"] = new("placeholder", new("entitylogicalname", TextType), new("fetchxml", TextType), new("layoutxml", TextType), new("selectedrecords", "Multiple"))
    };

    private static Entity? One(DialogRecords? records, QueryExpression q)
    {
        q.TopCount = 2;
        return records?.Read(q) is { MoreRecords: false, Entities.Count: 1 } rows && rows.Entities[0].Id != Guid.Empty ? rows.Entities[0] : null;
    }

    private static XElement Description(DialogSpec spec, DialogControl control, DialogRecords? records, string path)
    {
        var pcf = control.Pcf!;
        DialogException Fault(string message) => new("/spec" + path + "/pcf", message, "D8_PCF");
        if (pcf.Factors.Length is < 1 or > 4 || pcf.Factors.Any(f => f is < 0 or > 3) || pcf.Factors.Distinct().Count() != pcf.Factors.Length)
            throw Fault("Specify unique form factors 0–3.");
        var q = new QueryExpression("customcontrol") { ColumnSet = new("name", "manifest", "version", "compatibledatatypes") };
        q.Criteria.AddCondition("name", ConditionOperator.Equal, pcf.Name);
        var row = One(records, q);
        if (row?.GetAttributeValue<string>("name") != pcf.Name || row.GetAttributeValue<string>("manifest") is not { Length: > 0 and <= DialogXmlReader.Limit })
            throw Fault("Missing or ambiguous PCF manifest.");
        var definition = CustomControlCatalog.Parse(row);
        if (definition.ManifestError != null || definition.Datasets.Length != 0)
            throw Fault("Malformed or dataset manifest.");

        var values = new XElement("parameters");
        if (Adapters.TryGetValue(pcf.Name, out var adapter))
        {
            if (control.Kind != adapter.Kind || (control.Kind == "datetime" && control.Format != "DateAndTime"))
                throw Fault("Unsupported PCF or incompatible base control.");
            if (pcf.Bindings.Length != adapter.Properties.Length || pcf.Bindings.Select(b => b.Property).Distinct(StringComparer.OrdinalIgnoreCase).Count() != pcf.Bindings.Length)
                throw Fault("Missing, duplicate or extra binding.");
            foreach (var prop in adapter.Properties)
            {
                var binding = pcf.Bindings.SingleOrDefault(b => string.Equals(b.Property, prop.Name, StringComparison.OrdinalIgnoreCase));
                var meta = definition.Properties.SingleOrDefault(p => string.Equals(p.Name, prop.Name, StringComparison.OrdinalIgnoreCase));
                if (binding == null || binding.Static || meta == null || meta.Usage is not ("bound" or "input") || !ManifestAcceptsType(meta, prop.Type))
                    throw Fault("Manifest mismatch for " + prop.Name);
                if (!string.IsNullOrWhiteSpace(binding.Type) && !string.Equals(binding.Type, prop.Type, StringComparison.OrdinalIgnoreCase))
                    throw Fault("Incompatible property type for " + prop.Name);
                var expected = prop.Type switch { "Whole.None" => "Integer", "Boolean" => "Boolean", _ => "SafeString" };
                if (prop.Self ? binding.Target != control.Id : !(spec.Parameters ?? []).Any(p => p.Name == binding.Target && p.Type == expected))
                    throw Fault("Invalid parameter or control reference for " + prop.Name);
                values.Add(new XElement(prop.Name, A("type", prop.Type), binding.Target));
            }
            if (pcf.ConfigResource is { } resource)
            {
                if (pcf.Name != "MscrmControls.RichTextEditor.RichTextEditorControl" ||
                    !definition.Properties.Any(p => p.Name == "configUrl" && p.Usage == "input" && p.Types.Contains("SingleLine.URL")))
                    throw Fault("Static configuration unsupported by this adapter.");
                var asset = Resource(records, resource, false);
                values.Add(new XElement("configUrl", A("static", true), A("type", "SingleLine.URL"), "/WebResources/" + asset.GetAttributeValue<string>("name")));
            }
        }
        else
        {
            if (pcf.ConfigResource != null)
                throw Fault("Static configuration shorthand is only supported by RichTextEditorControl; use a static binding instead.");
            if (!IsControlKindCompatible(control, definition))
                throw Fault("Unsupported PCF or incompatible base control.");
            if (pcf.Bindings.Select(b => b.Property).Distinct(StringComparer.OrdinalIgnoreCase).Count() != pcf.Bindings.Length)
                throw Fault("Duplicate PCF property binding.");
            foreach (var binding in pcf.Bindings)
            {
                var meta = definition.Properties.SingleOrDefault(p => string.Equals(p.Name, binding.Property, StringComparison.OrdinalIgnoreCase));
                if (meta == null || !(string.Equals(meta.Usage, "bound", StringComparison.OrdinalIgnoreCase) || string.Equals(meta.Usage, "input", StringComparison.OrdinalIgnoreCase)))
                    throw Fault("Unknown or unsupported manifest property: " + binding.Property);
                var propType = ResolveManifestPropertyType(meta, binding.Type)
                    ?? throw Fault("Incompatible or unresolved property type for " + meta.Name);
                if (binding.Static)
                {
                    if (!IsValidStaticPropertyValue(meta, propType, binding.Target))
                        throw Fault("Invalid static value for " + meta.Name);
                    values.Add(new XElement(meta.Name, A("static", true), A("type", propType), binding.Target));
                }
                else
                {
                    var isSelf = binding.Target == control.Id &&
                        string.Equals(meta.Usage, "bound", StringComparison.OrdinalIgnoreCase) &&
                        (control.Kind == "placeholder" || IsControlKindCompatibleWithProperty(control, meta));
                    var isParam = !isSelf && (spec.Parameters ?? []).Any(p => p.Name == binding.Target && IsParameterCompatible(p.Type, propType));
                    if (!isSelf && !isParam)
                        throw Fault("Invalid parameter or control reference for " + meta.Name);
                    values.Add(new XElement(meta.Name, A("type", propType), binding.Target));
                }
            }
        }
        if (definition.Properties.Any(p => p.Required && !values.Elements().Any(item => string.Equals(item.Name.LocalName, p.Name, StringComparison.OrdinalIgnoreCase))))
            throw Fault("A required manifest property was not supplied.");
        return new XElement("controlDescription", pcf.Factors.Select(f =>
            new XElement("customControl", A("name", pcf.Name), A("formFactor", f), values.HasElements ? new XElement(values) : null)));
    }

    private static bool IsControlKindCompatible(DialogControl control, CustomControlDefinition definition)
    {
        if (control.Kind == "placeholder")
            return true;
        var primaryBound = definition.Properties.FirstOrDefault(p => string.Equals(p.Usage, "bound", StringComparison.OrdinalIgnoreCase));
        return primaryBound != null && IsControlKindCompatibleWithProperty(control, primaryBound);
    }

    private static bool IsControlKindCompatibleWithProperty(DialogControl control, CustomControlProperty meta)
    {
        string[] allowed = control.Kind switch
        {
            "text" => ["SingleLine.Text", "SingleLine.Phone"],
            "textarea" => ["SingleLine.TextArea", "Multiple"],
            "email" => ["SingleLine.Email"],
            "url" => ["SingleLine.URL"],
            "ticker" => ["SingleLine.Ticker"],
            "integer" => ["Whole.None"],
            "decimal" => ["Decimal"],
            "float" => ["FP"],
            "currency" => ["Currency"],
            "datetime" => control.Format == "Date" ? ["DateAndTime.DateOnly"] : ["DateAndTime.DateAndTime"],
            "checkbox" or "boolean_select" => ["TwoOptions", "Boolean"],
            "choice" => ["OptionSet"],
            "multi_choice" => ["MultiSelectOptionSet"],
            "lookup" or "regarding" => ["Lookup.Simple"],
            "duration" => ["Whole.Duration"],
            "language" => ["Whole.Language"],
            "timezone" => ["Whole.TimeZone"],
            _ => []
        };
        return allowed.Any(meta.Accepts);
    }

    private static string? ResolveManifestPropertyType(CustomControlProperty meta, string? requestedType)
    {
        if (!string.IsNullOrWhiteSpace(requestedType))
        {
            if (string.Equals(requestedType, "Enum", StringComparison.OrdinalIgnoreCase))
                return meta.Accepts("Enum") || meta.Options.Length > 0 ? "Enum" : null;
            return ManifestAcceptsType(meta, requestedType) ? requestedType : null;
        }
        if (meta.Accepts("Enum") || (meta.Types.Length == 0 && meta.Options.Length > 0))
            return "Enum";
        return meta.Types.Length > 0 ? meta.Types[0] : null;
    }

    private static bool IsParameterCompatible(string paramType, string propType)
    {
        if (propType.StartsWith("Whole.", StringComparison.OrdinalIgnoreCase))
            return paramType is "Integer" or "PositiveInteger" or "Long";
        if (string.Equals(propType, "TwoOptions", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(propType, "Boolean", StringComparison.OrdinalIgnoreCase))
            return paramType == "Boolean";
        if (propType.StartsWith("DateAndTime.", StringComparison.OrdinalIgnoreCase))
            return paramType == "DateTime";
        if (propType is "FP" or "Decimal" or "Currency")
            return paramType is "SafeString" or "Object";
        if (propType.StartsWith("Lookup.", StringComparison.OrdinalIgnoreCase))
            return paramType is "UniqueId" or "SafeString" or "Object";
        if (propType is "OptionSet" or "MultiSelectOptionSet" or "Enum")
            return paramType is "Integer" or "SafeString";
        return paramType == "SafeString";
    }

    private static bool IsValidStaticPropertyValue(CustomControlProperty meta, string propType, string value)
    {
        if (value == null) return false;
        if (string.Equals(propType, "Enum", StringComparison.OrdinalIgnoreCase))
            return meta.Options.Length > 0 && meta.Options.Contains(value, StringComparer.Ordinal);
        if (propType.StartsWith("Whole.", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        if (propType is "Decimal" or "FP" or "Currency")
            return decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _);
        if (string.Equals(propType, "TwoOptions", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(propType, "Boolean", StringComparison.OrdinalIgnoreCase))
            return value is "0" or "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
        if (string.Equals(propType, "SingleLine.URL", StringComparison.OrdinalIgnoreCase))
            return !value.Contains("..", StringComparison.Ordinal) &&
                   !value.TrimStart().StartsWith("javascript:", StringComparison.OrdinalIgnoreCase);
        return true;
    }

    private static bool ManifestAcceptsType(CustomControlProperty meta, string propType)
    {
        if (meta.Accepts(propType))
            return true;
        if (string.Equals(propType, "Boolean", StringComparison.OrdinalIgnoreCase))
            return meta.Accepts("TwoOptions");
        if (string.Equals(propType, "TwoOptions", StringComparison.OrdinalIgnoreCase))
            return meta.Accepts("Boolean");
        if (string.Equals(propType, "SingleLine.Text", StringComparison.OrdinalIgnoreCase))
            return meta.Accepts("SingleLine.TextArea") || meta.Accepts("Multiple");
        return false;
    }

    private static Entity Resource(DialogRecords? records, string name, bool html)
    {
        var path = html ? "/spec/controls/resource" : "/spec/controls/pcf/config_resource";
        if (name.Length > 300 || !Matches(name, @"\A[a-zA-Z][a-zA-Z0-9]*_[a-zA-Z0-9_./-]+\z") || name.Contains("..") || name.Contains("//") ||
            !(html ? name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) : name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
            throw new DialogException(path, "Expected a publisher-prefixed web resource name.", "D8_RESOURCE");
        var q = new QueryExpression("webresource") { ColumnSet = new("name", "webresourcetype") };
        q.Criteria.AddCondition("name", ConditionOperator.Equal, name);
        var resource = One(records, q);
        if (resource?.GetAttributeValue<string>("name") != name || resource.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value != (html ? 1 : 4))
            throw new DialogException(path, "Web resource type or name mismatch.", "D8_RESOURCE");
        return resource;
    }

    private static void Specialized(DialogControl c, XElement parameters, DialogRecords? records, string path)
    {
        if (c.Kind == "iframe")
        {
            var asset = Resource(records, c.Resource!, true);
            parameters.Add(new XElement("Url", "/WebResources/" + asset.GetAttributeValue<string>("name")),
                new XElement("PassParameters", c.PassParameters ?? false), new XElement("Security", c.Security ?? true));
            if (c.Border.HasValue) parameters.Add(new XElement("Border", c.Border.Value));
            if (c.Scrolling != null) parameters.Add(new XElement("Scrolling", c.Scrolling));
            return;
        }
        var view = c.View!;
        var ids = ResolveViews(records, view, path + "/view", true);
        parameters.Add(new XElement("AutoExpand", c.Kind == "grid" ? (c.AutoExpand ?? "Fixed") : "Fixed"),
            new XElement("ChartGridMode", c.Kind == "chart" ? "Chart" : "Grid"),
            new XElement("IsUserView", false), new XElement("IsUserChart", false), new XElement("TargetEntityType", view.Entity),
            new XElement("ViewId", ids[0]), new XElement("ViewIds", string.Join(",", ids)));
        if (c.Kind == "grid")
        {
            if (c.RecordsPerPage.HasValue) parameters.Add(new XElement("RecordsPerPage", c.RecordsPerPage.Value));
            if (c.EnableQuickFind.HasValue) parameters.Add(new XElement("EnableQuickFind", c.EnableQuickFind.Value));
            if (c.EnableViewPicker.HasValue) parameters.Add(new XElement("EnableViewPicker", c.EnableViewPicker.Value));
            if (c.EnableJumpBar.HasValue) parameters.Add(new XElement("EnableJumpBar", c.EnableJumpBar.Value));
            if (c.EnableChartPicker.HasValue) parameters.Add(new XElement("EnableChartPicker", c.EnableChartPicker.Value));
            if (c.RelationshipName != null) parameters.Add(new XElement("RelationshipName", c.RelationshipName));
            return;
        }
        if (c.Kind != "chart") return;
        var q = new QueryExpression("savedqueryvisualization") { ColumnSet = new("name", "primaryentitytypecode") };
        q.Criteria.AddCondition("primaryentitytypecode", ConditionOperator.Equal, view.Entity);
        if (Guid.TryParse(c.Visualization, out var id)) q.Criteria.AddCondition("savedqueryvisualizationid", ConditionOperator.Equal, id);
        else q.Criteria.AddCondition("name", ConditionOperator.Equal, c.Visualization);
        var chart = One(records, q);
        if (chart?.GetAttributeValue<string>("primaryentitytypecode") != view.Entity ||
            (id == Guid.Empty ? chart.GetAttributeValue<string>("name") != c.Visualization : chart.Id != id))
            throw new DialogException(path + "/visualization", "Expected a unique system chart for this table.", "D8_CHART");
        parameters.Add(new XElement("VisualizationId", Braces(chart.Id)));
    }
}
