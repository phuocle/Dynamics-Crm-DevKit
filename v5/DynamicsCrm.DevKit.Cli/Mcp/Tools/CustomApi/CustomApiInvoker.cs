#nullable enable
using Microsoft.Xrm.Sdk;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.CustomApi
{
    /// <summary>
    /// Builds and maps SDK invocations for Dataverse Custom APIs:
    /// <see cref="OrganizationRequest"/> with arguments converted across all 13
    /// <c>customapirequestparameter.type</c> codes, strict validation, and
    /// optional field redaction. Never echoes raw argument/output values in
    /// error messages.
    /// </summary>
    internal static class CustomApiInvoker
    {
        internal const string RedactedMarker = "[REDACTED]";

        private static readonly string[] SensitiveNameTokens =
        [
            "password", "passwd", "pwd", "secret", "token",
            "apikey", "api_key", "credential", "connectionstring",
            "authorization", "bearer", "privatekey", "private_key"
        ];

        private static readonly Dictionary<int, string> ParameterTypeMap = new()
        {
            [0] = "Boolean",
            [1] = "DateTime",
            [2] = "Decimal",
            [3] = "Entity",
            [4] = "EntityCollection",
            [5] = "EntityReference",
            [6] = "Float",
            [7] = "Integer",
            [8] = "Money",
            [9] = "Picklist",
            [10] = "String",
            [11] = "StringArray",
            [12] = "Guid"
        };

        internal sealed class RedactionPolicy
        {
            public bool RedactSensitiveByName { get; init; }
            public HashSet<string> ExplicitFields { get; init; } = new(StringComparer.OrdinalIgnoreCase);

            public bool ShouldRedact(string fieldName)
            {
                if (ExplicitFields.Contains(fieldName))
                    return true;
                if (!RedactSensitiveByName)
                    return false;
                return IsSensitiveName(fieldName);
            }

            public static RedactionPolicy None => new();
        }

        internal sealed class InvocationPlan
        {
            public string UniqueName { get; init; } = "";
            public string BindingType { get; init; } = "Global";
            public string? BoundEntity { get; init; }
            public Guid? TargetRecordId { get; set; }
            public Dictionary<string, object?> ConvertedArguments { get; } = new(StringComparer.Ordinal);
            public List<string> Warnings { get; } = [];
        }

        internal static bool IsSensitiveName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            var lower = name.Trim().ToLowerInvariant();
            return SensitiveNameTokens.Any(token => lower.Contains(token, StringComparison.Ordinal));
        }

        internal static RedactionPolicy ParseRedactionPolicy(string? redactFieldsJson)
        {
            if (string.IsNullOrWhiteSpace(redactFieldsJson))
                return RedactionPolicy.None;

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(redactFieldsJson);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException($"redact_fields is not valid JSON: {ex.Message}");
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.True)
                    return new RedactionPolicy { RedactSensitiveByName = true };
                if (root.ValueKind == JsonValueKind.False || root.ValueKind == JsonValueKind.Null)
                    return RedactionPolicy.None;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var item in root.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                            throw new ArgumentException("redact_fields array must contain non-empty string field names.");
                        fields.Add(item.GetString()!.Trim());
                    }
                    return new RedactionPolicy { ExplicitFields = fields };
                }
                throw new ArgumentException("redact_fields must be a JSON boolean or an array of field name strings.");
            }
        }

        internal static InvocationPlan BuildPlan(
            string uniqueName,
            string bindingType,
            string? boundEntity,
            IReadOnlyList<Entity> requestParameters,
            string? argumentsJson,
            string? recordId)
        {
            var plan = new InvocationPlan
            {
                UniqueName = uniqueName,
                BindingType = bindingType,
                BoundEntity = string.IsNullOrWhiteSpace(boundEntity) ? null : boundEntity.Trim().ToLowerInvariant()
            };

            var args = ParseArguments(argumentsJson);

            if (string.Equals(bindingType, "Entity", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(recordId))
                    throw new ArgumentException(
                        "payload.record_id is required to invoke an entity-bound Custom API (bindingtype=Entity).");
                if (!Guid.TryParse(recordId.Trim(), out var targetId) || targetId == Guid.Empty)
                    throw new ArgumentException("payload.record_id must be a non-empty valid GUID.");
                if (string.IsNullOrWhiteSpace(plan.BoundEntity))
                    throw new ArgumentException(
                        "Cannot invoke an entity-bound Custom API without a bound entity logical name.");
                plan.TargetRecordId = targetId;
            }
            else if (!string.IsNullOrWhiteSpace(recordId))
            {
                plan.Warnings.Add("record_id is ignored: this Custom API is not entity-bound.");
            }

            var declared = requestParameters
                .Select(e => new
                {
                    Name = e.GetAttributeValue<string>("uniquename") ?? e.GetAttributeValue<string>("name") ?? "",
                    Type = ParameterTypeMap.TryGetValue(e.GetAttributeValue<OptionSetValue>("type")?.Value ?? -1, out var t) ? t : "Unknown",
                    IsOptional = e.GetAttributeValue<bool?>("isoptional") ?? false,
                    LogicalEntityName = e.GetAttributeValue<string>("logicalentityname")
                })
                .Where(p => !string.IsNullOrWhiteSpace(p.Name))
                .OrderBy(p => p.Name, StringComparer.Ordinal)
                .ToList();

            var supplied = new HashSet<string>(args.Keys, StringComparer.Ordinal);
            foreach (var param in declared)
            {
                if (!supplied.Contains(param.Name))
                {
                    if (param.IsOptional) continue;
                    throw new ArgumentException(
                        $"Missing required argument '{param.Name}' ({param.Type}).");
                }

                plan.ConvertedArguments[param.Name] = ConvertValue(param.Name, param.Type, args[param.Name], param.LogicalEntityName);
                supplied.Remove(param.Name);
            }

            if (supplied.Count > 0)
            {
                var unknown = string.Join(", ", supplied.OrderBy(n => n, StringComparer.Ordinal).Select(n => $"'{n}'"));
                var valid = declared.Count == 0
                    ? "(none)"
                    : string.Join(", ", declared.Select(p => p.Name));
                throw new ArgumentException(
                    $"Unknown argument(s) {unknown}. Valid parameters: {valid}.");
            }

            return plan;
        }

        internal static OrganizationRequest BuildRequest(InvocationPlan plan)
        {
            var request = new OrganizationRequest(plan.UniqueName);
            foreach (var pair in plan.ConvertedArguments)
                request[pair.Key] = pair.Value;
            if (plan.TargetRecordId.HasValue && !string.IsNullOrWhiteSpace(plan.BoundEntity))
                request["Target"] = new EntityReference(plan.BoundEntity, plan.TargetRecordId.Value);
            return request;
        }

        internal static Dictionary<string, object?> MapResponse(
            OrganizationResponse? response,
            IReadOnlyList<Entity> responseProperties,
            RedactionPolicy? redaction = null)
        {
            var policy = redaction ?? RedactionPolicy.None;
            var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
            var declaredNames = responseProperties
                .Select(e => e.GetAttributeValue<string>("uniquename") ?? e.GetAttributeValue<string>("name") ?? "")
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();

            foreach (var propName in declaredNames)
            {
                if (policy.ShouldRedact(propName))
                {
                    outputs[propName] = RedactedMarker;
                }
                else if (response != null && response.Results.ContainsKey(propName))
                {
                    outputs[propName] = FormatValue(response.Results[propName]);
                }
                else
                {
                    outputs[propName] = null;
                }
            }

            return outputs;
        }

        internal static object? ConvertValue(string name, string type, JsonElement value, string? logicalEntityName = null)
        {
            switch (type)
            {
                case "Boolean":
                    if (value.ValueKind == JsonValueKind.True) return true;
                    if (value.ValueKind == JsonValueKind.False) return false;
                    throw new ArgumentException($"Argument '{name}' expects a JSON boolean (true/false).");

                case "Integer":
                    if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var longVal))
                        throw new ArgumentException($"Argument '{name}' expects a whole number without a fractional part.");
                    if (longVal < int.MinValue || longVal > int.MaxValue)
                        throw new ArgumentException($"Argument '{name}' is outside the Int32 range.");
                    return (int)longVal;

                case "Decimal":
                    if (value.ValueKind != JsonValueKind.Number)
                        throw new ArgumentException($"Argument '{name}' expects a JSON number.");
                    return value.GetDecimal();

                case "Float":
                    if (value.ValueKind != JsonValueKind.Number)
                        throw new ArgumentException($"Argument '{name}' expects a JSON number.");
                    return value.GetDouble();

                case "String":
                    if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
                        throw new ArgumentException($"Argument '{name}' expects a JSON string (or scalar).");
                    return value.ToString();

                case "StringArray":
                    if (value.ValueKind != JsonValueKind.Array)
                        throw new ArgumentException($"Argument '{name}' expects a JSON array of strings.");
                    var items = new List<string>();
                    foreach (var el in value.EnumerateArray())
                    {
                        if (el.ValueKind != JsonValueKind.String)
                            throw new ArgumentException($"Argument '{name}' expects a JSON array of strings.");
                        items.Add(el.GetString() ?? "");
                    }
                    return items.ToArray();

                case "DateTime":
                    if (value.ValueKind != JsonValueKind.String ||
                        !DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var offset))
                        throw new ArgumentException(
                            $"Argument '{name}' expects an ISO 8601 date-time string (e.g. 2026-01-31T12:00:00Z).");
                    return offset.UtcDateTime;

                case "Guid":
                    if (value.ValueKind != JsonValueKind.String || !Guid.TryParse(value.GetString(), out var guidVal))
                        throw new ArgumentException($"Argument '{name}' expects a valid GUID string.");
                    return guidVal;

                case "Picklist":
                    if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var picklistInt))
                        return new OptionSetValue(picklistInt);
                    if (value.ValueKind == JsonValueKind.Object &&
                        TryGetPropertyIgnoreCase(value, "value", out var pv) &&
                        pv.ValueKind == JsonValueKind.Number && pv.TryGetInt32(out var picklistObjInt))
                        return new OptionSetValue(picklistObjInt);
                    throw new ArgumentException($"Argument '{name}' expects an integer option set value (or {{\"value\": 123}}).");

                case "Money":
                    if (value.ValueKind == JsonValueKind.Number)
                        return new Money(value.GetDecimal());
                    if (value.ValueKind == JsonValueKind.Object &&
                        TryGetPropertyIgnoreCase(value, "value", out var mv) &&
                        mv.ValueKind == JsonValueKind.Number)
                        return new Money(mv.GetDecimal());
                    throw new ArgumentException($"Argument '{name}' expects a JSON number (or {{\"value\": 12.34}}).");

                case "EntityReference":
                    return ConvertEntityReference(name, value, logicalEntityName);

                case "Entity":
                    return ConvertEntity(name, value, logicalEntityName);

                case "EntityCollection":
                    return ConvertEntityCollection(name, value, logicalEntityName);

                default:
                    throw new ArgumentException($"Argument '{name}' has unsupported parameter type '{type}'.");
            }
        }

        private static EntityReference ConvertEntityReference(string name, JsonElement value, string? defaultLogicalName)
        {
            if (value.ValueKind == JsonValueKind.String)
            {
                if (!Guid.TryParse(value.GetString(), out var bareId))
                    throw new ArgumentException($"Argument '{name}' expects an EntityReference object {{\"id\":\"...\",\"logicalName\":\"...\"}} or a valid GUID string.");
                if (string.IsNullOrWhiteSpace(defaultLogicalName))
                    throw new ArgumentException($"Argument '{name}' expects {{\"id\":\"...\",\"logicalName\":\"...\"}} because no bound table is declared on this parameter.");
                return new EntityReference(defaultLogicalName.Trim().ToLowerInvariant(), bareId);
            }

            if (value.ValueKind != JsonValueKind.Object)
                throw new ArgumentException($"Argument '{name}' expects an EntityReference object {{\"id\":\"...\",\"logicalName\":\"...\"}}.");

            if (!TryGetPropertyIgnoreCase(value, "id", out var idEl) || idEl.ValueKind != JsonValueKind.String || !Guid.TryParse(idEl.GetString(), out var id))
                throw new ArgumentException($"Argument '{name}' requires a valid 'id' GUID property.");

            string? entityName = defaultLogicalName;
            if (TryGetPropertyIgnoreCase(value, "logicalName", out var lnEl) && lnEl.ValueKind == JsonValueKind.String)
                entityName = lnEl.GetString();
            else if (TryGetPropertyIgnoreCase(value, "logical_name", out var lnSnakeEl) && lnSnakeEl.ValueKind == JsonValueKind.String)
                entityName = lnSnakeEl.GetString();

            if (string.IsNullOrWhiteSpace(entityName))
                throw new ArgumentException($"Argument '{name}' requires a 'logicalName' string property.");

            var reference = new EntityReference(entityName.Trim().ToLowerInvariant(), id);
            if (TryGetPropertyIgnoreCase(value, "name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                reference.Name = nameEl.GetString();
            return reference;
        }

        private static Entity ConvertEntity(string name, JsonElement value, string? defaultLogicalName)
        {
            if (value.ValueKind != JsonValueKind.Object)
                throw new ArgumentException($"Argument '{name}' expects a JSON object representing an Entity.");

            string? entityName = defaultLogicalName;
            if (TryGetPropertyIgnoreCase(value, "logicalName", out var lnEl) && lnEl.ValueKind == JsonValueKind.String)
                entityName = lnEl.GetString();
            else if (TryGetPropertyIgnoreCase(value, "logical_name", out var lnSnakeEl) && lnSnakeEl.ValueKind == JsonValueKind.String)
                entityName = lnSnakeEl.GetString();

            var entity = string.IsNullOrWhiteSpace(entityName)
                ? new Entity()
                : new Entity(entityName.Trim().ToLowerInvariant());

            if (TryGetPropertyIgnoreCase(value, "id", out var idEl) && idEl.ValueKind == JsonValueKind.String &&
                Guid.TryParse(idEl.GetString(), out var id))
                entity.Id = id;

            if (TryGetPropertyIgnoreCase(value, "attributes", out var attrsEl) && attrsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in attrsEl.EnumerateObject())
                    entity[prop.Name] = ConvertDynamicAttribute(prop.Value);
            }
            else
            {
                foreach (var prop in value.EnumerateObject())
                {
                    if (prop.Name.Equals("logicalName", StringComparison.OrdinalIgnoreCase) ||
                        prop.Name.Equals("logical_name", StringComparison.OrdinalIgnoreCase) ||
                        prop.Name.Equals("id", StringComparison.OrdinalIgnoreCase) ||
                        prop.Name.Equals("@odata.type", StringComparison.OrdinalIgnoreCase))
                        continue;
                    entity[prop.Name] = ConvertDynamicAttribute(prop.Value);
                }
            }

            return entity;
        }

        private static EntityCollection ConvertEntityCollection(string name, JsonElement value, string? defaultLogicalName)
        {
            var collection = new EntityCollection();
            string? entityName = defaultLogicalName;
            JsonElement arrayEl;

            if (value.ValueKind == JsonValueKind.Array)
            {
                arrayEl = value;
            }
            else if (value.ValueKind == JsonValueKind.Object &&
                     TryGetPropertyIgnoreCase(value, "entities", out var entitiesEl) &&
                     entitiesEl.ValueKind == JsonValueKind.Array)
            {
                if (TryGetPropertyIgnoreCase(value, "entityName", out var enEl) && enEl.ValueKind == JsonValueKind.String)
                    entityName = enEl.GetString();
                else if (TryGetPropertyIgnoreCase(value, "entity_name", out var enSnakeEl) && enSnakeEl.ValueKind == JsonValueKind.String)
                    entityName = enSnakeEl.GetString();
                arrayEl = entitiesEl;
            }
            else
            {
                throw new ArgumentException($"Argument '{name}' expects a JSON array of Entity objects or {{\"entities\": [...]}}.");
            }

            if (!string.IsNullOrWhiteSpace(entityName))
                collection.EntityName = entityName.Trim().ToLowerInvariant();

            var index = 0;
            foreach (var item in arrayEl.EnumerateArray())
            {
                collection.Entities.Add(ConvertEntity($"{name}[{index}]", item, collection.EntityName));
                index++;
            }

            return collection;
        }

        private static object? ConvertDynamicAttribute(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number when value.TryGetInt32(out var i) => i,
            JsonValueKind.Number when value.TryGetInt64(out var l) => l,
            JsonValueKind.Number => value.GetDecimal(),
            _ => value.GetRawText()
        };

        private static Dictionary<string, JsonElement> ParseArguments(string? argumentsJson)
        {
            if (string.IsNullOrWhiteSpace(argumentsJson))
                return new Dictionary<string, JsonElement>(StringComparer.Ordinal);

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(argumentsJson);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException($"arguments_json is not valid JSON: {ex.Message}");
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException("arguments_json must be a JSON object of {\"parameterName\": value}.");

                var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var property in document.RootElement.EnumerateObject())
                    result[property.Name] = property.Value.Clone();
                return result;
            }
        }

        private static bool TryGetPropertyIgnoreCase(JsonElement obj, string propertyName, out JsonElement value)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (prop.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
            value = default;
            return false;
        }

        private static object? FormatValue(object? value) => value switch
        {
            null => null,
            EntityCollection collection => collection.Entities.Select(e => FormatValue(e)).ToList(),
            Entity entity => FormatEntity(entity),
            EntityReference reference => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = reference.Id.ToString("D"),
                ["name"] = reference.Name,
                ["logicalName"] = reference.LogicalName
            },
            OptionSetValue option => option.Value,
            Money money => money.Value,
            DateTime dt => dt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
            Guid g => g.ToString("D"),
            string[] arr => arr,
            _ => value
        };

        private static Dictionary<string, object?> FormatEntity(Entity entity)
        {
            var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(entity.LogicalName))
                dict["logicalName"] = entity.LogicalName;
            if (entity.Id != Guid.Empty)
                dict["id"] = entity.Id.ToString("D");
            foreach (var attr in entity.Attributes)
                dict[attr.Key] = FormatValue(attr.Value);
            return dict;
        }
    }
}
