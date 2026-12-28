#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;

// Power Apps stores a column renderer separately from AttributeMetadata.Format.
// These are the Maker column editor's metadatajson.type IDs, not PCF control IDs.
internal sealed record ColumnVisualization(string Name, Guid? RecordId = null, JsonObject? Settings = null)
{
    internal const string None = "None";
    private const string Table = "controlconfiguration";
    private static readonly Dictionary<string, string> Renderers = new()
    {
        ["HeatMap"] = "e7f8a9b0-c1d2-4e3f-5a6b-7c8d9e0f1a2b",
        ["LineChart"] = "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
        ["RadialDial"] = "c3d4e5f6-a7b8-9012-cdef-345678901234",
        ["StarRating"] = "b5e4c3d2-f1a0-4e2b-8a7c-9d3f5c1e6b04"
    };

    internal static readonly string[] Names = [None, .. Renderers.Keys];

    internal static string? Parse(string? value) =>
        Names.FirstOrDefault(name => name.Equals(value?.Trim().Replace(" ", ""), StringComparison.OrdinalIgnoreCase));

    // Follow the recommended data shapes, not every value the preview can coerce.
    // https://learn.microsoft.com/power-apps/maker/data-platform/column-visualizations-grids
    internal static string? CompatibilityError(string renderer, string type, string? format, bool autoNumber)
    {
        var normalizedFormat = format?.ToLowerInvariant();
        var whole = type == "bigint" || (type == "integer" && normalizedFormat is null or "none");
        var numeric = whole || type is "decimal" or "float" or "double";
        var text = (type is "string" or "memo") && (normalizedFormat is null or "text" or "textarea") && !autoNumber;
        return renderer switch
        {
            "LineChart" when !text => "Use plain string or memo text containing comma-separated numbers, such as 10,20,30.",
            "HeatMap" when !numeric && type != "picklist" => "Use a numeric column without units or a single choice (picklist). The default scale is 0–100.",
            "RadialDial" when !numeric => "Use a numeric column without units for percentages on a 0–100 scale.",
            "StarRating" when !whole => "Use a whole number (integer with format None or bigint). The default scale is 0–5.",
            _ => null
        };
    }

    // One query for a full table inspection, scoped to a single attribute on update.
    internal static Dictionary<Guid, ColumnVisualization> Read(IOrganizationService orgService, string entityName, Guid? attributeId = null)
    {
        var query = new QueryExpression(Table) { ColumnSet = new ColumnSet("attribute", "metadatajson") };
        query.Criteria.AddCondition("entitylogicalname", ConditionOperator.Equal, entityName);
        if (attributeId.HasValue)
            query.Criteria.AddCondition("attribute", ConditionOperator.Equal, attributeId.Value);

        var result = new Dictionary<Guid, ColumnVisualization>();
        foreach (var row in orgService.RetrieveMultiple(query).Entities)
        {
            if (row.GetAttributeValue<EntityReference>("attribute") is not { } attribute)
                continue;

            // Never replace or delete an unknown control, or choose arbitrarily between duplicates.
            JsonObject? settings = null;
            try { settings = JsonNode.Parse(row.GetAttributeValue<string>("metadatajson") ?? "") as JsonObject; }
            catch (JsonException) { }
            var type = settings?["type"]?.ToString();
            var name = Renderers.FirstOrDefault(pair => pair.Value.Equals(type, StringComparison.OrdinalIgnoreCase)).Key;
            result[attribute.Id] = name == null || result.ContainsKey(attribute.Id)
                ? new("Unknown")
                : new(name, row.Id, settings);
        }
        return result;
    }

    internal void Apply(McpExecutionContext context, IOrganizationService orgService, string entityName,
        string logicalName, Guid attributeId, string requested, string? solutionName)
    {
        if (Name == requested) return;
        if (attributeId == Guid.Empty || Name == "Unknown")
            throw new InvalidOperationException("Cannot identify a unique column visualization.");

        if (requested == None)
        {
            DataverseMutationExecutor.Delete(context, orgService, Table, RecordId!.Value);
            return;
        }

        var settings = Settings ?? new JsonObject();
        settings["type"] = Renderers[requested];
        var target = new Entity(Table) { ["metadatajson"] = settings.ToJsonString() };
        OrganizationRequest request;
        if (RecordId.HasValue)
        {
            target.Id = RecordId.Value;
            request = new UpdateRequest { Target = target };
        }
        else
        {
            target["attribute"] = new EntityReference("attribute", attributeId);
            target["entitylogicalname"] = entityName;
            target["name"] = $"CustomRenderersConfiguration_{entityName}_{logicalName}";
            target["uniquename"] = $"msdyn_{entityName}_{logicalName}_customrenderers";
            request = new CreateRequest { Target = target };
        }
        SolutionComponentCreateHelper.ApplySolutionUniqueName(request, solutionName);
        DataverseMutationExecutor.Execute(context, orgService, request);
    }
}
