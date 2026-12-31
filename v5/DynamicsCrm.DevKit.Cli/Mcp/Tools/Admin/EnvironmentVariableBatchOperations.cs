#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class EnvironmentVariableBatchOperations
    {
        private const int TypeString = 100000000;
        private const int TypeNumber = 100000001;
        private const int TypeBoolean = 100000002;
        private const int TypeJson = 100000003;
        private const int TypeDataSource = 100000004;
        private const int TypeSecret = 100000005;
        private const int SecretStoreAzureKeyVault = 0;

        internal static async Task<CallToolResult> ExportBatchAsync(
            ConnectionBundle conn, string? solutionName, McpPayload payload, CancellationToken cancellationToken)
        {
            var orgService = conn.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                HashSet<Guid>? solutionDefIds = null;
                if (!string.IsNullOrWhiteSpace(solutionName))
                {
                    var sol = SolutionResolverHelper.Resolve(orgService, solutionName.Trim(), requireUnmanaged: false);
                    if (!sol.IsSuccess)
                        return McpToolResults.Error(sol.Error.Split("\r\n")[0]);
                    var compQuery = new QueryExpression("solutioncomponent") { ColumnSet = new ColumnSet("objectid") };
                    compQuery.Criteria.AddCondition("solutionid", ConditionOperator.Equal, sol.SolutionId);
                    compQuery.Criteria.AddCondition("componenttype", ConditionOperator.Equal, 380);
                    solutionDefIds = (orgService.RetrieveMultiple(compQuery)?.Entities?.ToList() ?? [])
                        .Select(e => e.GetAttributeValue<Guid>("objectid"))
                        .Where(id => id != Guid.Empty)
                        .ToHashSet();
                }

                var defQuery = new QueryExpression("environmentvariabledefinition")
                {
                    ColumnSet = new ColumnSet("schemaname", "displayname", "type", "defaultvalue", "description", "secretstore", "connectionreferenceid", "parameterkey")
                };
                defQuery.AddOrder("schemaname", OrderType.Ascending);
                var defs = orgService.RetrieveMultiple(defQuery)?.Entities?.ToList() ?? [];
                if (solutionDefIds != null)
                    defs = defs.Where(d => solutionDefIds.Contains(d.Id)).ToList();

                var valQuery = new QueryExpression("environmentvariablevalue")
                {
                    ColumnSet = new ColumnSet("environmentvariabledefinitionid", "value")
                };
                var valsByDef = (orgService.RetrieveMultiple(valQuery)?.Entities?.ToList() ?? [])
                    .Where(v => v.GetAttributeValue<EntityReference>("environmentvariabledefinitionid") != null)
                    .GroupBy(v => v.GetAttributeValue<EntityReference>("environmentvariabledefinitionid").Id)
                    .ToDictionary(g => g.Key, g => g.First().GetAttributeValue<string>("value"));

                var exported = new List<object>();
                foreach (var def in defs)
                {
                    var schemaName = def.GetAttributeValue<string>("schemaname") ?? "";
                    var typeCode = def.GetAttributeValue<OptionSetValue>("type")?.Value ?? TypeString;
                    var typeName = FormatType(typeCode);
                    var rawDefault = def.GetAttributeValue<string>("defaultvalue");
                    valsByDef.TryGetValue(def.Id, out var rawCurrent);

                    // Classify by Type FIRST (per DEVKITV4 live proof: secretstore=0 appears even on String).
                    string? secretStore = null;
                    string? secretReference = null;
                    string? defaultValOut = rawDefault;
                    string? currentValOut = rawCurrent;

                    if (typeCode == TypeSecret)
                    {
                        var storeCode = def.GetAttributeValue<OptionSetValue>("secretstore")?.Value;
                        if (storeCode == SecretStoreAzureKeyVault)
                            secretStore = "azure_key_vault";
                        // Preserve Key Vault locator reference only; NEVER export plaintext secret values.
                        var locator = rawCurrent ?? rawDefault;
                        secretReference = IsKeyVaultLocator(locator) ? locator : null;
                        defaultValOut = string.IsNullOrEmpty(rawDefault) ? null : "(secret)";
                        currentValOut = string.IsNullOrEmpty(rawCurrent) ? null : "(secret)";
                    }

                    string? connRef = null;
                    string? paramKey = null;
                    if (typeCode == TypeDataSource)
                    {
                        connRef = def.GetAttributeValue<string>("connectionreferenceid");
                        paramKey = def.GetAttributeValue<string>("parameterkey");
                    }

                    exported.Add(new
                    {
                        schema_name = schemaName,
                        display_name = def.GetAttributeValue<string>("displayname"),
                        type = typeName,
                        default_value = defaultValOut,
                        value = currentValOut,
                        description = def.GetAttributeValue<string>("description"),
                        secret_store = secretStore,
                        secret_reference = secretReference,
                        connection_reference = connRef,
                        parameter_key = paramKey
                    });
                }

                var outputPath = payload.GetNullableString("output_path")?.Trim();
                if (!string.IsNullOrWhiteSpace(outputPath))
                {
                    var dir = Path.GetDirectoryName(outputPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    var json = JsonSerializer.Serialize(new { environment = conn.EnvFolderName, variables = exported },
                        new JsonSerializerOptions { WriteIndented = true });
                    await File.WriteAllTextAsync(outputPath, json, cancellationToken).ConfigureAwait(false);
                }

                return McpToolResults.Success(
                    $"Exported {exported.Count} environment variable(s) from '{conn.EnvFolderName}' (secrets masked; Key Vault references preserved).",
                    new
                    {
                        action = "export_batch",
                        status = "exported",
                        environment = conn.EnvFolderName,
                        solution = string.IsNullOrWhiteSpace(solutionName) ? null : solutionName.Trim(),
                        count = exported.Count,
                        outputPath = string.IsNullOrWhiteSpace(outputPath) ? null : outputPath,
                        variables = exported
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static async Task<CallToolResult> ValidateOrApplyBatchAsync(
            ConnectionBundle conn, string action, string? solutionName, McpPayload payload, CancellationToken cancellationToken)
        {
            var isApply = action == "apply_batch";
            var effectiveDryRun = !isApply || conn.Options.DryRun || conn.Context.MutationsBlocked;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                JsonArray? itemsArray = null;
                var filePath = payload.GetNullableString("file_path")?.Trim();
                if (!string.IsNullOrWhiteSpace(filePath))
                {
                    if (!File.Exists(filePath))
                        return McpToolResults.Error($"Batch file '{filePath}' was not found.");
                    var text = await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false);
                    var parsedNode = JsonNode.Parse(text);
                    itemsArray = parsedNode as JsonArray ?? parsedNode?["variables"] as JsonArray;
                }
                else if (payload.TryGetNode("variables", out var varsNode))
                {
                    itemsArray = varsNode as JsonArray;
                }

                if (itemsArray == null || itemsArray.Count == 0)
                    return McpToolResults.Error("Provide a non-empty payload.variables JSON array or payload.file_path.");

                var validationErrors = new List<object>();
                var parsedItems = new List<BatchVarItem>();
                var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (var i = 0; i < itemsArray.Count; i++)
                {
                    if (itemsArray[i] is not JsonObject obj)
                    {
                        validationErrors.Add(new { index = i, error = "Item must be a JSON object." });
                        continue;
                    }
                    var schemaName = GetStr(obj, "schema_name")?.Trim();
                    if (string.IsNullOrWhiteSpace(schemaName))
                    {
                        validationErrors.Add(new { index = i, error = "schema_name is required." });
                        continue;
                    }
                    if (!seenKeys.Add(schemaName))
                    {
                        validationErrors.Add(new { index = i, schema_name = schemaName, error = $"Duplicate schema_name '{schemaName}' in batch." });
                        continue;
                    }

                    var rawType = GetStr(obj, "type")?.Trim()?.ToLowerInvariant();
                    int? typeCode = null;
                    if (!string.IsNullOrEmpty(rawType))
                    {
                        typeCode = ParseType(rawType);
                        if (typeCode < 0)
                        {
                            validationErrors.Add(new { index = i, schema_name = schemaName, error = $"Invalid type '{rawType}'." });
                            continue;
                        }
                    }

                    var secretStore = GetStr(obj, "secret_store")?.Trim()?.ToLowerInvariant();
                    var secretRef = GetStr(obj, "secret_reference")?.Trim();
                    var connRef = GetStr(obj, "connection_reference")?.Trim();
                    var paramKey = GetStr(obj, "parameter_key")?.Trim();

                    if (!string.IsNullOrEmpty(secretStore) && secretStore is not ("azure_key_vault" or "0"))
                    {
                        validationErrors.Add(new { index = i, schema_name = schemaName, error = $"Unsupported secret_store '{secretStore}'. Use 'azure_key_vault' (0)." });
                        continue;
                    }
                    if (typeCode.HasValue && typeCode != TypeSecret && (!string.IsNullOrEmpty(secretStore) || !string.IsNullOrEmpty(secretRef)))
                    {
                        validationErrors.Add(new { index = i, schema_name = schemaName, error = "secret_store / secret_reference is only valid for type='secret'." });
                        continue;
                    }
                    if (typeCode.HasValue && typeCode != TypeDataSource && (!string.IsNullOrEmpty(connRef) || !string.IsNullOrEmpty(paramKey)))
                    {
                        validationErrors.Add(new { index = i, schema_name = schemaName, error = "connection_reference / parameter_key is only valid for type='datasource'." });
                        continue;
                    }
                    if (typeCode == TypeSecret && (!string.IsNullOrEmpty(connRef) || !string.IsNullOrEmpty(paramKey)))
                    {
                        validationErrors.Add(new { index = i, schema_name = schemaName, error = "Cannot mix datasource fields (connection_reference / parameter_key) into a Secret variable." });
                        continue;
                    }

                    parsedItems.Add(new BatchVarItem(
                        SchemaName: schemaName,
                        DisplayName: GetStr(obj, "display_name")?.Trim(),
                        TypeCode: typeCode,
                        HasDefaultValue: obj.ContainsKey("default_value"),
                        DefaultValue: GetStr(obj, "default_value"),
                        HasValue: obj.ContainsKey("value"),
                        Value: GetStr(obj, "value"),
                        Description: GetStr(obj, "description"),
                        SecretStore: secretStore,
                        SecretReference: secretRef,
                        ConnectionReference: connRef,
                        ParameterKey: paramKey));
                }

                if (validationErrors.Count > 0)
                {
                    return McpToolResults.Error(
                        $"Batch validation failed with {validationErrors.Count} error(s). No changes were written.",
                        "Fix duplicate keys or schema mismatches before running apply_batch.",
                        new { action, status = "validation_failed", errorCount = validationErrors.Count, errors = validationErrors });
                }

                // Load existing definitions & values for diffing
                var existingDefs = (conn.OrgService.RetrieveMultiple(new QueryExpression("environmentvariabledefinition")
                {
                    ColumnSet = new ColumnSet("schemaname", "displayname", "type", "defaultvalue", "description", "secretstore", "connectionreferenceid", "parameterkey")
                })?.Entities?.ToList() ?? []).ToDictionary(e => e.GetAttributeValue<string>("schemaname") ?? "", e => e, StringComparer.OrdinalIgnoreCase);

                var existingVals = (conn.OrgService.RetrieveMultiple(new QueryExpression("environmentvariablevalue")
                {
                    ColumnSet = new ColumnSet("environmentvariabledefinitionid", "value")
                })?.Entities?.ToList() ?? [])
                    .Where(v => v.GetAttributeValue<EntityReference>("environmentvariabledefinitionid") != null)
                    .GroupBy(v => v.GetAttributeValue<EntityReference>("environmentvariabledefinitionid").Id)
                    .ToDictionary(g => g.Key, g => g.First());

                var plan = new List<object>();
                var toApply = new List<(BatchVarItem Item, Entity? ExistingDef, Entity? ExistingVal, string Op, List<string> Changed)>();

                foreach (var item in parsedItems)
                {
                    existingDefs.TryGetValue(item.SchemaName, out var existingDef);
                    if (existingDef == null)
                    {
                        if (!item.TypeCode.HasValue)
                        {
                            validationErrors.Add(new { schema_name = item.SchemaName, error = "type is required when creating a new environment variable." });
                            continue;
                        }
                        var changed = new List<string> { "create" };
                        toApply.Add((item, null, null, "create", changed));
                        plan.Add(new { schema_name = item.SchemaName, operation = "create", type = FormatType(item.TypeCode.Value), masked = item.TypeCode == TypeSecret });
                    }
                    else
                    {
                        var existingType = existingDef.GetAttributeValue<OptionSetValue>("type")?.Value ?? TypeString;
                        if (item.TypeCode.HasValue && item.TypeCode.Value != existingType)
                        {
                            validationErrors.Add(new { schema_name = item.SchemaName, error = $"Type is immutable (existing={FormatType(existingType)}, requested={FormatType(item.TypeCode.Value)})." });
                            continue;
                        }
                        if (existingType != TypeSecret && !string.IsNullOrEmpty(item.SecretStore))
                        {
                            validationErrors.Add(new { schema_name = item.SchemaName, error = "secret_store is create-only and only applies to Secret variables." });
                            continue;
                        }
                        existingVals.TryGetValue(existingDef.Id, out var existingVal);
                        var changed = ComputeDiff(item, existingDef, existingVal, existingType);
                        if (changed.Count == 0)
                        {
                            plan.Add(new { schema_name = item.SchemaName, operation = "no_changes", type = FormatType(existingType) });
                        }
                        else
                        {
                            toApply.Add((item, existingDef, existingVal, "update", changed));
                            plan.Add(new { schema_name = item.SchemaName, operation = "update", type = FormatType(existingType), changedFields = changed, masked = existingType == TypeSecret });
                        }
                    }
                }

                if (validationErrors.Count > 0)
                {
                    return McpToolResults.Error(
                        $"Batch validation against target org failed with {validationErrors.Count} error(s). No changes were written.",
                        details: new { action, status = "validation_failed", errorCount = validationErrors.Count, errors = validationErrors });
                }

                if (effectiveDryRun)
                {
                    var dryStatus = action == "validate_batch" ? "validated" : "not_executed";
                    var summary = $"{(action == "validate_batch" ? "Validated" : "Would apply")} {parsedItems.Count} environment variable(s): {toApply.Count(x => x.Op == "create")} create, {toApply.Count(x => x.Op == "update")} update, {parsedItems.Count - toApply.Count} unchanged.";
                    var payloadResult = new { action, status = dryStatus, total = parsedItems.Count, creates = toApply.Count(x => x.Op == "create"), updates = toApply.Count(x => x.Op == "update"), unchanged = parsedItems.Count - toApply.Count, plan };
                    return action == "validate_batch" ? McpToolResults.Success(summary, payloadResult) : McpToolResults.DryRun(summary, payloadResult);
                }

                if (toApply.Count == 0)
                {
                    return McpToolResults.Success(
                        $"All {parsedItems.Count} environment variable(s) already match the target environment (no changes).",
                        new { action, status = "no_changes", total = parsedItems.Count, creates = 0, updates = 0, unchanged = parsedItems.Count, plan });
                }

                if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                    return gate;

                var appliedCreates = 0;
                var appliedUpdates = 0;
                var applyErrors = new List<object>();

                foreach (var (item, existingDef, existingVal, op, changed) in toApply)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        if (op == "create")
                        {
                            var typeCode = item.TypeCode!.Value;
                            var def = new Entity("environmentvariabledefinition")
                            {
                                ["schemaname"] = item.SchemaName,
                                ["displayname"] = string.IsNullOrWhiteSpace(item.DisplayName) ? item.SchemaName : item.DisplayName,
                                ["type"] = new OptionSetValue(typeCode)
                            };
                            if (!string.IsNullOrEmpty(item.Description)) def["description"] = item.Description;
                            var effectiveDefault = typeCode == TypeSecret ? item.SecretReference : item.DefaultValue;
                            if (!string.IsNullOrEmpty(effectiveDefault) && effectiveDefault != "(secret)") def["defaultvalue"] = effectiveDefault;
                            if (typeCode == TypeSecret && !string.IsNullOrEmpty(item.SecretStore))
                                def["secretstore"] = new OptionSetValue(SecretStoreAzureKeyVault);
                            if (typeCode == TypeDataSource)
                            {
                                if (!string.IsNullOrEmpty(item.ConnectionReference)) def["connectionreferenceid"] = item.ConnectionReference;
                                if (!string.IsNullOrEmpty(item.ParameterKey)) def["parameterkey"] = item.ParameterKey;
                            }
                            var newDefId = DataverseMutationExecutor.Create(conn.Context, conn.OrgService, def);

                            var effectiveCurrent = typeCode == TypeSecret ? item.SecretReference : item.Value;
                            if (!string.IsNullOrEmpty(effectiveCurrent) && effectiveCurrent != "(secret)")
                            {
                                var valEntity = new Entity("environmentvariablevalue")
                                {
                                    ["schemaname"] = item.SchemaName,
                                    ["value"] = effectiveCurrent,
                                    ["environmentvariabledefinitionid"] = new EntityReference("environmentvariabledefinition", newDefId)
                                };
                                DataverseMutationExecutor.Create(conn.Context, conn.OrgService, valEntity);
                            }
                            appliedCreates++;
                        }
                        else
                        {
                            var existingType = existingDef!.GetAttributeValue<OptionSetValue>("type")?.Value ?? TypeString;
                            var defUpdate = new Entity("environmentvariabledefinition", existingDef.Id);
                            if (changed.Contains("display_name")) defUpdate["displayname"] = item.DisplayName;
                            if (changed.Contains("description")) defUpdate["description"] = item.Description;
                            if (changed.Contains("default_value")) defUpdate["defaultvalue"] = item.DefaultValue;
                            if (changed.Contains("connection_reference")) defUpdate["connectionreferenceid"] = item.ConnectionReference;
                            if (changed.Contains("parameter_key")) defUpdate["parameterkey"] = item.ParameterKey;
                            if (defUpdate.Attributes.Count > 0)
                                DataverseMutationExecutor.Update(conn.Context, conn.OrgService, defUpdate);

                            if (changed.Contains("value") || changed.Contains("secret_reference"))
                            {
                                var nextVal = existingType == TypeSecret ? item.SecretReference : item.Value;
                                if (!string.IsNullOrEmpty(nextVal) && nextVal != "(secret)")
                                {
                                    if (existingVal != null)
                                    {
                                        DataverseMutationExecutor.Update(conn.Context, conn.OrgService,
                                            new Entity("environmentvariablevalue", existingVal.Id) { ["value"] = nextVal });
                                    }
                                    else
                                    {
                                        DataverseMutationExecutor.Create(conn.Context, conn.OrgService, new Entity("environmentvariablevalue")
                                        {
                                            ["schemaname"] = item.SchemaName,
                                            ["value"] = nextVal,
                                            ["environmentvariabledefinitionid"] = new EntityReference("environmentvariabledefinition", existingDef.Id)
                                        });
                                    }
                                }
                            }
                            appliedUpdates++;
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        applyErrors.Add(new { schema_name = item.SchemaName, error = ex.Message });
                    }
                }

                var resultObj = new
                {
                    action,
                    status = applyErrors.Count > 0 ? "partial" : "applied",
                    total = parsedItems.Count,
                    creates = appliedCreates,
                    updates = appliedUpdates,
                    unchanged = parsedItems.Count - toApply.Count,
                    errors = applyErrors.Count > 0 ? applyErrors : null,
                    plan
                };
                var doneMsg = $"Applied env_var batch: {appliedCreates} created, {appliedUpdates} updated, {parsedItems.Count - toApply.Count} unchanged" +
                              (applyErrors.Count > 0 ? $", {applyErrors.Count} failed." : ".");
                return applyErrors.Count > 0 ? McpToolResults.Partial(doneMsg, resultObj) : McpToolResults.Success(doneMsg, resultObj);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static List<string> ComputeDiff(BatchVarItem item, Entity existingDef, Entity? existingVal, int existingType)
        {
            var changed = new List<string>();
            if (!string.IsNullOrWhiteSpace(item.DisplayName) &&
                !string.Equals(item.DisplayName, existingDef.GetAttributeValue<string>("displayname"), StringComparison.Ordinal))
                changed.Add("display_name");
            if (item.Description != null &&
                !string.Equals(item.Description, existingDef.GetAttributeValue<string>("description"), StringComparison.Ordinal))
                changed.Add("description");
            if (existingType == TypeSecret)
            {
                var currentLocator = existingVal?.GetAttributeValue<string>("value") ?? existingDef.GetAttributeValue<string>("defaultvalue");
                if (!string.IsNullOrWhiteSpace(item.SecretReference) &&
                    !string.Equals(item.SecretReference, currentLocator, StringComparison.Ordinal))
                    changed.Add("secret_reference");
            }
            else
            {
                if (item.HasDefaultValue && !string.IsNullOrEmpty(item.DefaultValue) &&
                    !string.Equals(item.DefaultValue, existingDef.GetAttributeValue<string>("defaultvalue"), StringComparison.Ordinal))
                    changed.Add("default_value");
                if (item.HasValue && !string.IsNullOrEmpty(item.Value) &&
                    !string.Equals(item.Value, existingVal?.GetAttributeValue<string>("value"), StringComparison.Ordinal))
                    changed.Add("value");
            }
            if (existingType == TypeDataSource)
            {
                if (!string.IsNullOrEmpty(item.ConnectionReference) &&
                    !string.Equals(item.ConnectionReference, existingDef.GetAttributeValue<string>("connectionreferenceid"), StringComparison.OrdinalIgnoreCase))
                    changed.Add("connection_reference");
                if (!string.IsNullOrEmpty(item.ParameterKey) &&
                    !string.Equals(item.ParameterKey, existingDef.GetAttributeValue<string>("parameterkey"), StringComparison.Ordinal))
                    changed.Add("parameter_key");
            }
            return changed;
        }

        internal static bool IsKeyVaultLocator(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            return value.Contains("/subscriptions/", StringComparison.OrdinalIgnoreCase) &&
                   value.Contains("/vaults/", StringComparison.OrdinalIgnoreCase);
        }

        private static string? GetStr(JsonObject obj, string key)
        {
            if (!obj.TryGetPropertyValue(key, out var node) || node == null) return null;
            return node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node.ToJsonString();
        }

        private static string FormatType(int code) => code switch
        {
            TypeString => "string",
            TypeNumber => "number",
            TypeBoolean => "boolean",
            TypeJson => "json",
            TypeDataSource => "datasource",
            TypeSecret => "secret",
            _ => code.ToString()
        };

        private static int ParseType(string name) => name switch
        {
            "string" => TypeString,
            "number" or "decimal" => TypeNumber,
            "boolean" or "bool" => TypeBoolean,
            "json" => TypeJson,
            "datasource" or "data_source" => TypeDataSource,
            "secret" => TypeSecret,
            _ => -1
        };

        private sealed record BatchVarItem(
            string SchemaName, string? DisplayName, int? TypeCode,
            bool HasDefaultValue, string? DefaultValue,
            bool HasValue, string? Value,
            string? Description,
            string? SecretStore, string? SecretReference,
            string? ConnectionReference, string? ParameterKey);
    }
}
