#nullable enable
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow
{
    internal static class CloudFlowDefinition
    {
        internal static (string Status, JsonObject? Definition) Read(string? clientData, bool isCompressed)
        {
            if (string.IsNullOrWhiteSpace(clientData))
                return ("missing_clientdata", null);

            try
            {
                using var document = JsonDocument.Parse(clientData);
                var properties = Property(document.RootElement, "properties");
                var definition = Property(properties, "definition");
                if (definition.ValueKind != JsonValueKind.Object)
                    return ("missing_definition", null);

                var parameters = new JsonArray();
                var environmentVariables = new JsonArray();
                foreach (var parameter in ObjectProperties(Property(definition, "parameters")))
                {
                    var item = new JsonObject { ["name"] = parameter.Name };
                    AddString(item, "type", parameter.Value, "type");
                    parameters.Add(item);

                    var schemaName = StringProperty(Property(parameter.Value, "metadata"), "schemaName");
                    if (!string.IsNullOrWhiteSpace(schemaName))
                    {
                        var environmentVariable = (JsonObject)item.DeepClone();
                        environmentVariable["schemaName"] = schemaName;
                        environmentVariables.Add(environmentVariable);
                    }
                }

                return ("available", new JsonObject
                {
                    ["triggers"] = Steps(Property(definition, "triggers")),
                    ["actions"] = Steps(Property(definition, "actions")),
                    ["connectionReferences"] = ConnectionReferences(Property(properties, "connectionReferences")),
                    ["parameters"] = parameters,
                    ["environmentVariables"] = environmentVariables
                });
            }
            catch (JsonException)
            {
                return (isCompressed ? "unsupported_compression" : "invalid_json", null);
            }
        }

        private static JsonArray Steps(JsonElement steps)
        {
            var items = new JsonArray();
            foreach (var step in ObjectProperties(steps))
            {
                var body = step.Value;
                var item = new JsonObject { ["name"] = step.Name };
                AddString(item, "type", body, "type");
                AddString(item, "kind", body, "kind");
                var host = Property(Property(body, "inputs"), "host");
                AddString(item, "operationId", host, "operationId");
                AddString(item, "apiId", host, "apiId");
                var connectionName = StringProperty(host, "connectionName") ?? StringProperty(host, "connectionReferenceName");
                if (connectionName != null)
                    item["connectionReference"] = connectionName;

                var runAfter = new JsonObject();
                foreach (var predecessor in ObjectProperties(Property(body, "runAfter")))
                {
                    if (predecessor.Value.ValueKind != JsonValueKind.Array)
                        continue;
                    var statuses = new JsonArray();
                    foreach (var status in predecessor.Value.EnumerateArray())
                        if (status.ValueKind == JsonValueKind.String)
                            statuses.Add(status.GetString());
                    runAfter[predecessor.Name] = statuses;
                }
                if (runAfter.Count > 0)
                    item["runAfter"] = runAfter;

                var branches = new JsonArray();
                AddBranch(branches, "actions", body);
                AddBranch(branches, "else", Property(body, "else"));
                foreach (var branch in ObjectProperties(Property(body, "cases")))
                    AddBranch(branches, "case", branch.Value, branch.Name);
                AddBranch(branches, "default", Property(body, "default"));
                if (branches.Count > 0)
                    item["branches"] = branches;
                items.Add(item);
            }
            return items;
        }

        private static void AddBranch(JsonArray branches, string kind, JsonElement body, string? name = null)
        {
            var actions = Property(body, "actions");
            if (actions.ValueKind != JsonValueKind.Object)
                return;

            var branch = new JsonObject { ["kind"] = kind, ["actions"] = Steps(actions) };
            if (name != null)
                branch["name"] = name;
            branches.Add(branch);
        }

        private static JsonArray ConnectionReferences(JsonElement references)
        {
            var items = new JsonArray();
            foreach (var reference in ObjectProperties(references))
            {
                var item = new JsonObject { ["name"] = reference.Name };
                AddString(item, "connector", Property(reference.Value, "api"), "name");
                AddString(item, "logicalName", Property(reference.Value, "connection"), "connectionReferenceLogicalName");
                AddString(item, "runtimeSource", reference.Value, "runtimeSource");
                items.Add(item);
            }
            return items;
        }

        private static IEnumerable<JsonProperty> ObjectProperties(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
                yield break;

            foreach (var property in element.EnumerateObject())
                yield return property;
        }

        private static JsonElement Property(JsonElement element, string key) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) ? value : default;

        private static string? StringProperty(JsonElement element, string key)
        {
            var value = Property(element, key);
            return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }

        private static void AddString(JsonObject item, string key, JsonElement source, string property)
        {
            var value = StringProperty(source, property);
            if (value != null)
                item[key] = value;
        }
    }
}
