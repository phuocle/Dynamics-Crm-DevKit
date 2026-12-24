#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    /// <summary>
    /// Extended choice and option-set operations for DEVKIT-CHOICES-001:
    /// - L225.2 / L247.1: update_state_labels (column / statecode via UpdateStateValueRequest)
    /// - L226.5 / L247.2: update_external_values (choice / column via Web API UpdateOptionValue)
    /// - L246.1: reorder (choice / local picklist column via OrderOptionRequest; blocks status/state)
    /// - L247.3: update_option_descriptions (global choice per-option Description via UpdateOptionValueRequest)
    /// </summary>
    internal static class ChoiceExtendedOperations
    {
        internal static readonly string[] UpdateStateLabelsAllowedKeys = ["state_labels", "publish"];
        internal static readonly string[] UpdateExternalValuesAllowedKeys = ["external_values", "publish"];
        internal static readonly string[] ReorderAllowedKeys = ["option_order", "publish"];
        internal static readonly string[] UpdateOptionDescriptionsAllowedKeys = ["option_descriptions", "publish"];

        internal sealed record StateLabelUpdateItem(int Value, string Label, string? Description, int? Lcid, int? DefaultStatusCode);
        internal sealed record ExternalValueUpdateItem(int Value, string ExternalValue);
        internal sealed record OptionDescriptionUpdateItem(int Value, string Description, int? Lcid);

        // =========================================================================
        // L225.2 / L247.1: update_state_labels (column, attribute_name='statecode')
        // =========================================================================

        internal static CallToolResult RunUpdateStateLabels(
            ConnectionBundle connection,
            string? entityName,
            string? attributeName,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name is required for 'update_state_labels'.",
                    "Specify the table logical or display name (e.g. entity_name='account').");

            var attr = attributeName?.Trim() ?? "";
            if (!string.Equals(attr, "statecode", StringComparison.OrdinalIgnoreCase))
                return McpToolResults.Error(
                    string.IsNullOrWhiteSpace(attr)
                        ? "name (attribute_name) is required and must be 'statecode' for 'update_state_labels'."
                        : $"update_state_labels only supports 'statecode', not '{attr}'.",
                    "Pass name='statecode' to update individual state labels via UpdateStateValueRequest.");

            var (items, parseError) = ParseStateLabelUpdates(payload);
            if (parseError != null)
                return McpToolResults.Error(parseError,
                    "Pass payload.state_labels as a non-empty JSON array of { value: int, label: string, description?: string, lcid?: int, default_status_code?: int }.");

            try
            {
                var orgService = connection.OrgService;
                var resolved = DisplayNameFirstResolver.ResolveEntity(
                    orgService,
                    entityName.Trim(),
                    "manage_schema(resource='column', action='update_state_labels')",
                    matchMode: EntityNameMatchMode.ExactLogicalNameFirst);
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error.Split("\r\n")[0]);

                var logicalEntityName = resolved.Value.LogicalName;
                var stateMeta = RetrieveStateAttribute(orgService, logicalEntityName);
                if (stateMeta?.OptionSet?.Options == null)
                    return McpToolResults.Error(
                        $"Attribute 'statecode' on table '{logicalEntityName}' is not a StateAttributeMetadata or has no options.",
                        "Verify the table supports statecode via inspect_metadata(resource='tables').");

                var baseLcid = McpHelper.GetBaseLanguageCode(orgService);
                var existingValues = stateMeta.OptionSet.Options
                    .Where(o => o?.Value.HasValue == true)
                    .ToDictionary(o => o.Value!.Value, o => o);

                var resolvedItems = new List<(StateLabelUpdateItem Item, int Lcid)>();
                var seenKeys = new HashSet<(int Value, int Lcid)>();
                foreach (var item in items!)
                {
                    if (!existingValues.ContainsKey(item.Value))
                    {
                        var validList = string.Join(", ", existingValues.Keys.OrderBy(k => k));
                        return McpToolResults.Error(
                            $"State value '{item.Value}' does not exist on '{logicalEntityName}.statecode'.",
                            $"Valid state values: {validList}.");
                    }

                    var effectiveLcid = item.Lcid ?? baseLcid;
                    if (!seenKeys.Add((item.Value, effectiveLcid)))
                        return McpToolResults.Error(
                            $"Duplicate state_labels entry for state value '{item.Value}' and LCID '{effectiveLcid}'.",
                            "Provide each (value, lcid) pair at most once.");

                    resolvedItems.Add((item, effectiveLcid));
                }

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would UPDATE {resolvedItems.Count} state label(s) on '{logicalEntityName}.statecode' via UpdateStateValueRequest (MergeLabels=true).",
                        new
                        {
                            action = "update_state_labels",
                            status = "not_executed",
                            entity_name = logicalEntityName,
                            attribute_name = "statecode",
                            published = false,
                            updates = resolvedItems.Select(x => new
                            {
                                value = x.Item.Value,
                                current_label = GetLabelForLcid(existingValues[x.Item.Value].Label, x.Lcid),
                                new_label = x.Item.Label,
                                description = x.Item.Description,
                                lcid = x.Lcid,
                                default_status_code = x.Item.DefaultStatusCode
                            }).ToArray()
                        });
                }

                foreach (var (item, lcid) in resolvedItems)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // Per SDK contract: set EntityLogicalName, AttributeLogicalName="statecode", Value, Label(lcid), MergeLabels=true.
                    // Never set OptionSetName; never set DefaultStatusCode unless explicitly requested; never modify statecode DisplayName.
                    var req = new UpdateStateValueRequest
                    {
                        EntityLogicalName = logicalEntityName,
                        AttributeLogicalName = "statecode",
                        Value = item.Value,
                        Label = new Label(item.Label, lcid),
                        MergeLabels = true
                    };
                    if (item.Description != null)
                        req.Description = new Label(item.Description, lcid);
                    if (item.DefaultStatusCode.HasValue)
                        req.DefaultStatusCode = item.DefaultStatusCode.Value;

                    DataverseMutationExecutor.Execute(connection.Context, orgService, req);
                }

                MetadataOperationWaitHelper.WaitAfterMutation();
                var published = PublishHelper.PublishEntity(connection.Context, orgService, logicalEntityName);
                EntityParserHelper.InvalidateAllAttributeMetadata(orgService);

                var readbackMeta = RetrieveStateAttribute(orgService, logicalEntityName);
                var issues = new List<string>();
                if (readbackMeta?.OptionSet?.Options == null)
                {
                    issues.Add("Could not read back statecode metadata after update.");
                }
                else
                {
                    foreach (var (item, lcid) in resolvedItems)
                    {
                        var opt = readbackMeta.OptionSet.Options.FirstOrDefault(o => o.Value == item.Value);
                        if (opt == null)
                        {
                            issues.Add($"State value '{item.Value}' not found on readback.");
                            continue;
                        }
                        var actualLabel = GetLabelForLcid(opt.Label, lcid);
                        if (!string.Equals(actualLabel, item.Label, StringComparison.Ordinal))
                            issues.Add($"State value '{item.Value}' LCID {lcid} label expected '{item.Label}', read back '{actualLabel ?? "(null)"}'.");
                        if (item.Description != null)
                        {
                            var actualDesc = GetLabelForLcid(opt.Description, lcid);
                            if (!string.Equals(actualDesc, item.Description, StringComparison.Ordinal))
                                issues.Add($"State value '{item.Value}' LCID {lcid} description mismatch.");
                        }
                    }
                }

                var statesOut = (readbackMeta ?? stateMeta).OptionSet.Options
                    .Where(o => o?.Value.HasValue == true)
                    .Select(o => new
                    {
                        value = o.Value!.Value,
                        label = o.Label?.UserLocalizedLabel?.Label,
                        localized_labels = SerializeLocalizedLabels(o.Label),
                        description = o.Description?.UserLocalizedLabel?.Label,
                        localized_descriptions = SerializeLocalizedLabels(o.Description),
                        default_status = (o as StateOptionMetadata)?.DefaultStatus
                    }).ToArray();

                var resultPayload = new
                {
                    action = "update_state_labels",
                    status = issues.Count == 0 ? "updated" : "partial",
                    entity_name = logicalEntityName,
                    attribute_name = "statecode",
                    updated_count = resolvedItems.Count,
                    published,
                    states = statesOut,
                    issues = issues.Count > 0 ? issues : null
                };

                if (issues.Count > 0)
                    return McpToolResults.Partial(string.Join(" ", issues), resultPayload);

                return McpToolResults.Success(
                    $"Updated {resolvedItems.Count} state label(s) on '{logicalEntityName}.statecode'{(published ? " and published" : "")}.",
                    resultPayload);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // =========================================================================
        // L226.5 / L247.2: update_external_values (choice Global & column Local/Virtual)
        // =========================================================================

        internal static CallToolResult RunUpdateExternalValues(
            ConnectionBundle connection,
            string scope,
            string? entityName,
            string? name,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var isChoiceScope = string.Equals(scope, "choice", StringComparison.OrdinalIgnoreCase);
            var isColumnScope = string.Equals(scope, "column", StringComparison.OrdinalIgnoreCase);
            if (!isChoiceScope && !isColumnScope)
                return McpToolResults.Error($"Unsupported scope '{scope}' for 'update_external_values'.",
                    "Use resource='choice' (global choice) or resource='column' (local/virtual table picklist).");

            var (items, parseError) = ParseExternalValueUpdates(payload);
            if (parseError != null)
                return McpToolResults.Error(parseError,
                    "Pass payload.external_values as a non-empty JSON array of { value: int, external_value: string }.");

            try
            {
                var orgService = connection.OrgService;
                string? resolvedSolution = null;
                if (!string.IsNullOrWhiteSpace(solutionName))
                {
                    var sol = SolutionResolverHelper.Resolve(orgService, solutionName.Trim(), requireUnmanaged: true);
                    if (!sol.IsSuccess)
                        return McpToolResults.Error(sol.Error.Split("\r\n")[0]);
                    resolvedSolution = sol.UniqueName;
                }

                string? optionSetName = null;
                string? logicalEntityName = null;
                string? logicalAttrName = null;
                bool useGlobalTarget;
                bool isVirtualTable = false;
                OptionSetMetadata? optionSetMeta;

                if (isChoiceScope)
                {
                    if (string.IsNullOrWhiteSpace(name))
                        return McpToolResults.Error("name (optionset_name) is required for choice 'update_external_values'.",
                            "Use manage_schema(resource='choice', action='list') to see global choices.");

                    var resolvedChoice = DisplayNameFirstResolver.ResolveGlobalOptionSet(
                        orgService, name.Trim(), "manage_schema(resource='choice')");
                    if (!resolvedChoice.IsSuccess)
                        return McpToolResults.Error(resolvedChoice.Error.Split("\r\n")[0]);

                    optionSetName = resolvedChoice.Value.Name;
                    optionSetMeta = RetrieveGlobalOptionSet(orgService, optionSetName);
                    if (optionSetMeta?.Options == null)
                        return McpToolResults.Error($"Global option set '{optionSetName}' is not a picklist OptionSetMetadata.");
                    useGlobalTarget = true;
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(entityName))
                        return McpToolResults.Error("entity_name is required for column 'update_external_values'.");
                    if (string.IsNullOrWhiteSpace(name))
                        return McpToolResults.Error("name (attribute_name) is required for column 'update_external_values'.");

                    var resolvedEntity = DisplayNameFirstResolver.ResolveEntity(
                        orgService, entityName.Trim(), "manage_schema(resource='column', action='update_external_values')",
                        matchMode: EntityNameMatchMode.ExactLogicalNameFirst);
                    if (!resolvedEntity.IsSuccess)
                        return McpToolResults.Error(resolvedEntity.Error.Split("\r\n")[0]);

                    logicalEntityName = resolvedEntity.Value.LogicalName;
                    isVirtualTable = resolvedEntity.Value.DataProviderId.GetValueOrDefault() != Guid.Empty;
                    logicalAttrName = name.Trim().ToLowerInvariant();

                    var attrMeta = RetrieveAttribute(orgService, logicalEntityName, logicalAttrName);
                    if (attrMeta == null)
                        return McpToolResults.Error($"Attribute '{logicalAttrName}' not found on table '{logicalEntityName}'.");

                    optionSetMeta = ExtractPicklistOptionSet(attrMeta);
                    if (optionSetMeta?.Options == null)
                        return McpToolResults.Error(
                            $"Attribute '{logicalEntityName}.{logicalAttrName}' ({attrMeta.GetType().Name}) does not support ExternalValue picklist options.",
                            "update_external_values supports Picklist and MultiSelectPicklist columns (including Virtual Table picklists) and Global Choices.");

                    useGlobalTarget = optionSetMeta.IsGlobal == true && !string.IsNullOrWhiteSpace(optionSetMeta.Name);
                    if (useGlobalTarget)
                        optionSetName = optionSetMeta.Name;
                }

                var existingByValue = optionSetMeta.Options
                    .Where(o => o?.Value.HasValue == true)
                    .ToDictionary(o => o.Value!.Value, o => o);

                var seenValues = new HashSet<int>();
                foreach (var item in items!)
                {
                    if (!seenValues.Add(item.Value))
                        return McpToolResults.Error($"Duplicate option value '{item.Value}' in external_values.",
                            "Specify each option integer value at most once.");

                    if (!existingByValue.ContainsKey(item.Value))
                    {
                        var validList = string.Join(", ", existingByValue.Keys.OrderBy(k => k));
                        return McpToolResults.Error(
                            $"Option value '{item.Value}' not found in '{(useGlobalTarget ? optionSetName : $"{logicalEntityName}.{logicalAttrName}")}'.",
                            $"Existing option values: {validList}.");
                    }
                }

                var targetLabel = useGlobalTarget ? optionSetName! : $"{logicalEntityName}.{logicalAttrName}";

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would UPDATE ExternalValue for {items.Count} option(s) on '{targetLabel}' via Web API UpdateOptionValue (labels preserved).",
                        new
                        {
                            action = "update_external_values",
                            status = "not_executed",
                            scope = useGlobalTarget ? "global" : "local",
                            is_virtual_table = isVirtualTable,
                            option_set_name = optionSetName,
                            entity_name = logicalEntityName,
                            attribute_name = logicalAttrName,
                            published = false,
                            updates = items.Select(i => new
                            {
                                value = i.Value,
                                label = existingByValue[i.Value].Label?.UserLocalizedLabel?.Label,
                                current_external_value = existingByValue[i.Value].ExternalValue,
                                new_external_value = i.ExternalValue
                            }).ToArray()
                        });
                }

                if (connection.WebApi == null)
                    return McpToolResults.Error(
                        "Web API executor is not available for 'update_external_values'.",
                        "ExternalValue requires the Dataverse Web API UpdateOptionValue action because .NET UpdateOptionValueRequest does not expose an ExternalValue setter.");

                // Capture original labels before mutation so readback can confirm labels were not overwritten.
                var originalLabels = items.ToDictionary(
                    i => i.Value,
                    i => existingByValue[i.Value].Label?.UserLocalizedLabel?.Label);

                foreach (var item in items)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var bodyObj = new JsonObject
                    {
                        ["Value"] = item.Value,
                        ["ExternalValue"] = item.ExternalValue,
                        ["MergeLabels"] = true
                    };
                    if (useGlobalTarget)
                    {
                        bodyObj["OptionSetName"] = optionSetName;
                    }
                    else
                    {
                        bodyObj["EntityLogicalName"] = logicalEntityName;
                        bodyObj["AttributeLogicalName"] = logicalAttrName;
                    }
                    if (!string.IsNullOrWhiteSpace(resolvedSolution))
                        bodyObj["SolutionUniqueName"] = resolvedSolution;

                    using var resp = DataverseWebApiMutationExecutor.Execute(
                        connection.Context,
                        connection.WebApi,
                        HttpMethod.Post,
                        "UpdateOptionValue",
                        bodyObj.ToJsonString(),
                        headers: null,
                        contentType: "application/json");

                    if (!resp.IsSuccessStatusCode)
                    {
                        var errBody = resp.Content?.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult() ?? "";
                        return McpToolResults.Error(
                            $"Web API UpdateOptionValue failed for option value '{item.Value}' on '{targetLabel}' (HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}). {errBody}".Trim());
                    }
                }

                MetadataOperationWaitHelper.WaitAfterMutation();
                var published = useGlobalTarget
                    ? PublishHelper.PublishOptionSet(connection.Context, orgService, optionSetName!)
                    : PublishHelper.PublishEntity(connection.Context, orgService, logicalEntityName!);
                EntityParserHelper.InvalidateAllAttributeMetadata(orgService);

                var readbackMeta = useGlobalTarget
                    ? RetrieveGlobalOptionSet(orgService, optionSetName!)
                    : ExtractPicklistOptionSet(RetrieveAttribute(orgService, logicalEntityName!, logicalAttrName!));

                var issues = new List<string>();
                if (readbackMeta?.Options == null)
                {
                    issues.Add("Could not read back option set metadata after ExternalValue update.");
                }
                else
                {
                    foreach (var item in items)
                    {
                        var opt = readbackMeta.Options.FirstOrDefault(o => o.Value == item.Value);
                        if (opt == null)
                        {
                            issues.Add($"Option value '{item.Value}' not found on readback.");
                            continue;
                        }
                        if (!string.Equals(opt.ExternalValue ?? "", item.ExternalValue, StringComparison.Ordinal))
                            issues.Add($"Option value '{item.Value}' ExternalValue expected '{item.ExternalValue}', read back '{opt.ExternalValue ?? "(null)"}'.");
                        var currentLabel = opt.Label?.UserLocalizedLabel?.Label;
                        if (originalLabels[item.Value] != null && !string.Equals(currentLabel, originalLabels[item.Value], StringComparison.Ordinal))
                            issues.Add($"Option value '{item.Value}' label changed unexpectedly from '{originalLabels[item.Value]}' to '{currentLabel}'.");
                    }
                }

                var optionsOut = (readbackMeta ?? optionSetMeta).Options
                    .Where(o => o?.Value.HasValue == true)
                    .Select(o => new
                    {
                        value = o.Value!.Value,
                        label = o.Label?.UserLocalizedLabel?.Label,
                        external_value = o.ExternalValue
                    }).ToArray();

                var resultPayload = new
                {
                    action = "update_external_values",
                    status = issues.Count == 0 ? "updated" : "partial",
                    scope = useGlobalTarget ? "global" : "local",
                    is_virtual_table = isVirtualTable,
                    option_set_name = optionSetName,
                    entity_name = logicalEntityName,
                    attribute_name = logicalAttrName,
                    updated_count = items.Count,
                    published,
                    options = optionsOut,
                    issues = issues.Count > 0 ? issues : null
                };

                if (issues.Count > 0)
                    return McpToolResults.Partial(string.Join(" ", issues), resultPayload);

                return McpToolResults.Success(
                    $"Updated ExternalValue for {items.Count} option(s) on '{targetLabel}'{(published ? " and published" : "")}.",
                    resultPayload);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // =========================================================================
        // L246.1: reorder (Global Choice & Local Picklist; strictly blocks Status/State)
        // =========================================================================

        internal static CallToolResult RunReorder(
            ConnectionBundle connection,
            string scope,
            string? entityName,
            string? name,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var isChoiceScope = string.Equals(scope, "choice", StringComparison.OrdinalIgnoreCase);
            var isColumnScope = string.Equals(scope, "column", StringComparison.OrdinalIgnoreCase);
            if (!isChoiceScope && !isColumnScope)
                return McpToolResults.Error($"Unsupported scope '{scope}' for 'reorder'.",
                    "Use resource='choice' (global choice) or resource='column' (local picklist).");

            var (requestedOrder, parseError) = ParseOptionOrder(payload);
            if (parseError != null)
                return McpToolResults.Error(parseError,
                    "Pass payload.option_order as a non-empty JSON array of unique integer option values representing an exact permutation of existing options.");

            // Check duplicate values in requestedOrder before any Dataverse call.
            var duplicates = requestedOrder!
                .GroupBy(v => v)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();
            if (duplicates.Count > 0)
                return McpToolResults.Error(
                    $"Duplicate option value(s) in option_order: {string.Join(", ", duplicates)}.",
                    "option_order must be an exact permutation with no duplicate integer values.");

            try
            {
                var orgService = connection.OrgService;
                string? resolvedSolution = null;
                if (!string.IsNullOrWhiteSpace(solutionName))
                {
                    var sol = SolutionResolverHelper.Resolve(orgService, solutionName.Trim(), requireUnmanaged: true);
                    if (!sol.IsSuccess)
                        return McpToolResults.Error(sol.Error.Split("\r\n")[0]);
                    resolvedSolution = sol.UniqueName;
                }

                string? optionSetName = null;
                string? logicalEntityName = null;
                string? logicalAttrName = null;
                bool useGlobalTarget;
                OptionSetMetadata? optionSetMeta;

                if (isChoiceScope)
                {
                    if (string.IsNullOrWhiteSpace(name))
                        return McpToolResults.Error("name (optionset_name) is required for choice 'reorder'.",
                            "Use manage_schema(resource='choice', action='list') to see global choices.");

                    var resolvedChoice = DisplayNameFirstResolver.ResolveGlobalOptionSet(
                        orgService, name.Trim(), "manage_schema(resource='choice')");
                    if (!resolvedChoice.IsSuccess)
                        return McpToolResults.Error(resolvedChoice.Error.Split("\r\n")[0]);

                    optionSetName = resolvedChoice.Value.Name;
                    optionSetMeta = RetrieveGlobalOptionSet(orgService, optionSetName);
                    if (optionSetMeta?.Options == null)
                        return McpToolResults.Error($"Global option set '{optionSetName}' is not a picklist OptionSetMetadata and cannot be reordered.");
                    useGlobalTarget = true;
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(entityName))
                        return McpToolResults.Error("entity_name is required for column 'reorder'.");
                    if (string.IsNullOrWhiteSpace(name))
                        return McpToolResults.Error("name (attribute_name) is required for column 'reorder'.");

                    var resolvedEntity = DisplayNameFirstResolver.ResolveEntity(
                        orgService, entityName.Trim(), "manage_schema(resource='column', action='reorder')",
                        matchMode: EntityNameMatchMode.ExactLogicalNameFirst);
                    if (!resolvedEntity.IsSuccess)
                        return McpToolResults.Error(resolvedEntity.Error.Split("\r\n")[0]);

                    logicalEntityName = resolvedEntity.Value.LogicalName;
                    logicalAttrName = name.Trim().ToLowerInvariant();

                    // Block statuscode / statecode before attempting any mutation.
                    if (logicalAttrName is "statuscode" or "statecode")
                        return BuildUnsupportedStatusReorderError(logicalEntityName, logicalAttrName,
                            logicalAttrName == "statuscode" ? "Status" : "State");

                    var attrMeta = RetrieveAttribute(orgService, logicalEntityName, logicalAttrName);
                    if (attrMeta == null)
                        return McpToolResults.Error($"Attribute '{logicalAttrName}' not found on table '{logicalEntityName}'.");

                    if (attrMeta is StatusAttributeMetadata)
                        return BuildUnsupportedStatusReorderError(logicalEntityName, logicalAttrName, "Status");
                    if (attrMeta is StateAttributeMetadata)
                        return BuildUnsupportedStatusReorderError(logicalEntityName, logicalAttrName, "State");

                    optionSetMeta = ExtractPicklistOptionSet(attrMeta);
                    if (optionSetMeta?.Options == null)
                        return McpToolResults.Error(
                            $"Attribute '{logicalEntityName}.{logicalAttrName}' ({attrMeta.GetType().Name}) cannot be reordered.",
                            "OrderOptionRequest only supports Global Choices and Local Picklist/MultiSelectPicklist columns.");

                    useGlobalTarget = optionSetMeta.IsGlobal == true && !string.IsNullOrWhiteSpace(optionSetMeta.Name);
                    if (useGlobalTarget)
                        optionSetName = optionSetMeta.Name;
                }

                var previousOrder = optionSetMeta.Options
                    .Where(o => o?.Value.HasValue == true)
                    .Select(o => o.Value!.Value)
                    .ToList();

                var existingSet = new HashSet<int>(previousOrder);
                var requestedSet = new HashSet<int>(requestedOrder!);

                var missing = previousOrder.Where(v => !requestedSet.Contains(v)).ToList();
                var extra = requestedOrder!.Where(v => !existingSet.Contains(v)).ToList();
                if (missing.Count > 0 || extra.Count > 0)
                {
                    var parts = new List<string>();
                    if (missing.Count > 0) parts.Add($"missing value(s): [{string.Join(", ", missing)}]");
                    if (extra.Count > 0) parts.Add($"unknown/extra value(s): [{string.Join(", ", extra)}]");
                    return McpToolResults.Error(
                        $"option_order must be an exact permutation of existing option values ({string.Join("; ", parts)}).",
                        $"Expected exact permutation of [{string.Join(", ", previousOrder)}].");
                }

                var targetLabel = useGlobalTarget ? optionSetName! : $"{logicalEntityName}.{logicalAttrName}";

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would REORDER {requestedOrder!.Length} option(s) on '{targetLabel}' via OrderOptionRequest.",
                        new
                        {
                            action = "reorder",
                            status = "not_executed",
                            scope = useGlobalTarget ? "global" : "local",
                            option_set_name = optionSetName,
                            entity_name = logicalEntityName,
                            attribute_name = logicalAttrName,
                            previous_order = previousOrder,
                            new_order = requestedOrder,
                            published = false
                        });
                }

                cancellationToken.ThrowIfCancellationRequested();
                var req = new OrderOptionRequest
                {
                    Values = requestedOrder
                };
                if (useGlobalTarget)
                {
                    req.OptionSetName = optionSetName;
                }
                else
                {
                    req.EntityLogicalName = logicalEntityName;
                    req.AttributeLogicalName = logicalAttrName;
                }
                if (!string.IsNullOrWhiteSpace(resolvedSolution))
                    req.SolutionUniqueName = resolvedSolution;

                DataverseMutationExecutor.Execute(connection.Context, orgService, req);

                MetadataOperationWaitHelper.WaitAfterMutation();
                var published = useGlobalTarget
                    ? PublishHelper.PublishOptionSet(connection.Context, orgService, optionSetName!)
                    : PublishHelper.PublishEntity(connection.Context, orgService, logicalEntityName!);
                EntityParserHelper.InvalidateAllAttributeMetadata(orgService);

                var readbackMeta = useGlobalTarget
                    ? RetrieveGlobalOptionSet(orgService, optionSetName!)
                    : ExtractPicklistOptionSet(RetrieveAttribute(orgService, logicalEntityName!, logicalAttrName!));

                var readbackOrder = readbackMeta?.Options?
                    .Where(o => o?.Value.HasValue == true)
                    .Select(o => o.Value!.Value)
                    .ToList() ?? new List<int>();

                var issues = new List<string>();
                if (readbackMeta?.Options == null)
                    issues.Add("Could not read back option set metadata after reorder.");
                else if (!readbackOrder.SequenceEqual(requestedOrder!))
                    issues.Add($"Order readback mismatch: expected [{string.Join(", ", requestedOrder!)}], read back [{string.Join(", ", readbackOrder)}].");

                var optionsOut = (readbackMeta ?? optionSetMeta).Options
                    .Where(o => o?.Value.HasValue == true)
                    .Select(o => new
                    {
                        value = o.Value!.Value,
                        label = o.Label?.UserLocalizedLabel?.Label
                    }).ToArray();

                var resultPayload = new
                {
                    action = "reorder",
                    status = issues.Count == 0 ? "reordered" : "partial",
                    scope = useGlobalTarget ? "global" : "local",
                    option_set_name = optionSetName,
                    entity_name = logicalEntityName,
                    attribute_name = logicalAttrName,
                    previous_order = previousOrder,
                    order = readbackOrder,
                    options = optionsOut,
                    published,
                    issues = issues.Count > 0 ? issues : null
                };

                if (issues.Count > 0)
                    return McpToolResults.Partial(string.Join(" ", issues), resultPayload);

                return McpToolResults.Success(
                    $"Reordered {requestedOrder!.Length} option(s) on '{targetLabel}'{(published ? " and published" : "")}.",
                    resultPayload);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult BuildUnsupportedStatusReorderError(string entityName, string attributeName, string attrType)
            => McpToolResults.Error(
                $"[unsupported_status_reorder] Reordering {attrType} attribute '{entityName}.{attributeName}' is not supported by Dataverse OrderOptionRequest.",
                "OrderOptionRequest only supports Global Choices and Local Picklist/MultiSelectPicklist columns. Do not use UpdateStateValueRequest to simulate reordering.",
                new
                {
                    code = "unsupported_status_reorder",
                    entity_name = entityName,
                    attribute_name = attributeName,
                    attribute_type = attrType
                });

        // =========================================================================
        // L247.3: update_option_descriptions (Global Choice per-option Description)
        // =========================================================================

        internal static CallToolResult RunUpdateOptionDescriptions(
            ConnectionBundle connection,
            string? optionSetName,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(optionSetName))
                return McpToolResults.Error("name (optionset_name) is required for 'update_option_descriptions'.",
                    "Use manage_schema(resource='choice', action='list') to see global choices.");

            var (items, parseError) = ParseOptionDescriptionUpdates(payload);
            if (parseError != null)
                return McpToolResults.Error(parseError,
                    "Pass payload.option_descriptions as a non-empty JSON array of { value: int, description: string, lcid?: int }.");

            return ExecuteUpdateOptionDescriptions(
                connection.OrgService,
                connection.Options,
                connection.Context,
                optionSetName,
                solutionName,
                items!,
                cancellationToken);
        }

        internal static CallToolResult ExecuteUpdateOptionDescriptions(
            IOrganizationService orgService,
            McpDryRunOptions options,
            McpExecutionContext context,
            string optionSetName,
            string? solutionName,
            List<OptionDescriptionUpdateItem> items,
            CancellationToken cancellationToken)
        {
            try
            {
                string? resolvedSolution = null;
                if (!string.IsNullOrWhiteSpace(solutionName))
                {
                    var sol = SolutionResolverHelper.Resolve(orgService, solutionName.Trim(), requireUnmanaged: true);
                    if (!sol.IsSuccess)
                        return McpToolResults.Error(sol.Error.Split("\r\n")[0]);
                    resolvedSolution = sol.UniqueName;
                }

                var resolvedChoice = DisplayNameFirstResolver.ResolveGlobalOptionSet(
                    orgService, optionSetName.Trim(), "manage_schema(resource='choice')");
                if (!resolvedChoice.IsSuccess)
                    return McpToolResults.Error(resolvedChoice.Error.Split("\r\n")[0]);

                var resolvedName = resolvedChoice.Value.Name;
                var existingMeta = RetrieveGlobalOptionSet(orgService, resolvedName);
                if (existingMeta?.Options == null)
                    return McpToolResults.Error($"Global option set '{resolvedName}' is not a picklist OptionSetMetadata.");

                var baseLcid = McpHelper.GetBaseLanguageCode(orgService);
                var existingByValue = existingMeta.Options
                    .Where(o => o?.Value.HasValue == true)
                    .ToDictionary(o => o.Value!.Value, o => o);

                var resolvedItems = new List<(OptionDescriptionUpdateItem Item, int Lcid)>();
                var seenKeys = new HashSet<(int Value, int Lcid)>();
                foreach (var item in items)
                {
                    if (!existingByValue.ContainsKey(item.Value))
                    {
                        var validList = string.Join(", ", existingByValue.Keys.OrderBy(k => k));
                        return McpToolResults.Error(
                            $"Option value '{item.Value}' not found in global choice '{resolvedName}'.",
                            $"Existing option values: {validList}.");
                    }

                    var effectiveLcid = item.Lcid ?? baseLcid;
                    if (!seenKeys.Add((item.Value, effectiveLcid)))
                        return McpToolResults.Error(
                            $"Duplicate option_descriptions entry for option value '{item.Value}' and LCID '{effectiveLcid}'.",
                            "Specify each (value, lcid) pair at most once.");

                    resolvedItems.Add((item, effectiveLcid));
                }

                var originalChoiceDescription = existingMeta.Description?.UserLocalizedLabel?.Label;

                if (options.DryRun || context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would UPDATE description for {resolvedItems.Count} option(s) on global choice '{resolvedName}' (global description and option labels preserved).",
                        new
                        {
                            action = "update_option_descriptions",
                            status = "not_executed",
                            option_set_name = resolvedName,
                            choice_description = originalChoiceDescription,
                            published = false,
                            updates = resolvedItems.Select(x => new
                            {
                                value = x.Item.Value,
                                label = existingByValue[x.Item.Value].Label?.UserLocalizedLabel?.Label,
                                current_description = GetLabelForLcid(existingByValue[x.Item.Value].Description, x.Lcid),
                                new_description = x.Item.Description,
                                lcid = x.Lcid
                            }).ToArray()
                        });
                }

                foreach (var (item, lcid) in resolvedItems)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // Only set Description + MergeLabels=true; do NOT set Label and do NOT call UpdateOptionSetRequest.
                    var req = new UpdateOptionValueRequest
                    {
                        OptionSetName = resolvedName,
                        Value = item.Value,
                        Description = new Label(item.Description, lcid),
                        MergeLabels = true
                    };
                    if (!string.IsNullOrWhiteSpace(resolvedSolution))
                        req.SolutionUniqueName = resolvedSolution;

                    DataverseMutationExecutor.Execute(context, orgService, req);
                }

                MetadataOperationWaitHelper.WaitAfterMutation();
                var published = PublishHelper.PublishOptionSet(context, orgService, resolvedName);
                EntityParserHelper.InvalidateAllAttributeMetadata(orgService);

                var readbackMeta = RetrieveGlobalOptionSet(orgService, resolvedName);
                var issues = new List<string>();
                if (readbackMeta?.Options == null)
                {
                    issues.Add("Could not read back global option set metadata after description update.");
                }
                else
                {
                    foreach (var (item, lcid) in resolvedItems)
                    {
                        var opt = readbackMeta.Options.FirstOrDefault(o => o.Value == item.Value);
                        if (opt == null)
                        {
                            issues.Add($"Option value '{item.Value}' not found on readback.");
                            continue;
                        }
                        var actualDesc = GetLabelForLcid(opt.Description, lcid);
                        if (!string.Equals(actualDesc, item.Description, StringComparison.Ordinal))
                            issues.Add($"Option value '{item.Value}' LCID {lcid} description expected '{item.Description}', read back '{actualDesc ?? "(null)"}'.");
                    }
                }

                var optionsOut = (readbackMeta ?? existingMeta).Options
                    .Where(o => o?.Value.HasValue == true)
                    .Select(o => new
                    {
                        value = o.Value!.Value,
                        label = o.Label?.UserLocalizedLabel?.Label,
                        localized_labels = SerializeLocalizedLabels(o.Label),
                        description = o.Description?.UserLocalizedLabel?.Label,
                        localized_descriptions = SerializeLocalizedLabels(o.Description)
                    }).ToArray();

                var resultPayload = new
                {
                    action = "update_option_descriptions",
                    status = issues.Count == 0 ? "updated" : "partial",
                    option_set_name = resolvedName,
                    choice_description = (readbackMeta ?? existingMeta).Description?.UserLocalizedLabel?.Label,
                    updated_count = resolvedItems.Count,
                    published,
                    options = optionsOut,
                    issues = issues.Count > 0 ? issues : null
                };

                if (issues.Count > 0)
                    return McpToolResults.Partial(string.Join(" ", issues), resultPayload);

                return McpToolResults.Success(
                    $"Updated description for {resolvedItems.Count} option(s) on global choice '{resolvedName}'{(published ? " and published" : "")}.",
                    resultPayload);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // =========================================================================
        // Parsing Helpers
        // =========================================================================

        internal static (List<StateLabelUpdateItem>? Items, string? Error) ParseStateLabelUpdates(McpPayload payload)
        {
            if (!TryExtractJsonArray(payload, "state_labels", out var arr, out var arrErr))
                return (null, arrErr);

            var result = new List<StateLabelUpdateItem>();
            for (var i = 0; i < arr!.Count; i++)
            {
                if (arr[i] is not JsonObject obj)
                    return (null, $"state_labels[{i}] must be a JSON object.");

                if (!TryGetIntProp(obj, "value", out var value))
                    return (null, $"state_labels[{i}].value is required and must be an integer.");

                if (!TryGetStringProp(obj, "label", out var label) || string.IsNullOrWhiteSpace(label))
                    return (null, $"state_labels[{i}].label is required and must be a non-empty string.");

                string? description = null;
                if (TryGetPropertyIgnoreCase(obj, "description", out var descNode) && descNode != null)
                {
                    if (descNode is not JsonValue dv || !dv.TryGetValue<string>(out var descStr))
                        return (null, $"state_labels[{i}].description must be a string.");
                    description = descStr;
                }

                int? lcid = null;
                if (TryGetPropertyIgnoreCase(obj, "lcid", out var lcidNode) && lcidNode != null)
                {
                    if (!TryParseIntNode(lcidNode, out var lcidVal) || lcidVal <= 0)
                        return (null, $"state_labels[{i}].lcid must be a positive integer.");
                    lcid = lcidVal;
                }

                int? defaultStatusCode = null;
                if (TryGetPropertyIgnoreCase(obj, "default_status_code", out var dsNode) ||
                    TryGetPropertyIgnoreCase(obj, "defaultStatusCode", out dsNode))
                {
                    if (dsNode != null)
                    {
                        if (!TryParseIntNode(dsNode, out var dsVal))
                            return (null, $"state_labels[{i}].default_status_code must be an integer.");
                        defaultStatusCode = dsVal;
                    }
                }

                result.Add(new StateLabelUpdateItem(value, label.Trim(), description, lcid, defaultStatusCode));
            }

            return (result, null);
        }

        internal static (List<ExternalValueUpdateItem>? Items, string? Error) ParseExternalValueUpdates(McpPayload payload)
        {
            if (!TryExtractJsonArray(payload, "external_values", out var arr, out var arrErr))
                return (null, arrErr);

            var result = new List<ExternalValueUpdateItem>();
            for (var i = 0; i < arr!.Count; i++)
            {
                if (arr[i] is not JsonObject obj)
                    return (null, $"external_values[{i}] must be a JSON object.");

                if (!TryGetIntProp(obj, "value", out var value))
                    return (null, $"external_values[{i}].value is required and must be an integer.");

                if (!TryGetStringProp(obj, "external_value", out var extVal) &&
                    !TryGetStringProp(obj, "externalValue", out extVal))
                    return (null, $"external_values[{i}].external_value is required and must be a string.");

                result.Add(new ExternalValueUpdateItem(value, extVal!));
            }

            return (result, null);
        }

        internal static (int[]? Order, string? Error) ParseOptionOrder(McpPayload payload)
        {
            if (!TryExtractJsonArray(payload, "option_order", out var arr, out var arrErr))
                return (null, arrErr);

            var list = new List<int>(arr!.Count);
            for (var i = 0; i < arr.Count; i++)
            {
                if (!TryParseIntNode(arr[i], out var val))
                    return (null, $"option_order[{i}] must be an integer.");
                list.Add(val);
            }

            return (list.ToArray(), null);
        }

        internal static (List<OptionDescriptionUpdateItem>? Items, string? Error) ParseOptionDescriptionUpdates(McpPayload payload)
        {
            if (!TryExtractJsonArray(payload, "option_descriptions", out var arr, out var arrErr))
                return (null, arrErr);

            return ParseOptionDescriptionUpdatesFromArray(arr!);
        }

        internal static (List<OptionDescriptionUpdateItem>? Items, string? Error) ParseOptionDescriptionUpdatesJson(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return (new List<OptionDescriptionUpdateItem>(), null);

            JsonNode? parsed;
            try
            {
                parsed = JsonNode.Parse(json);
            }
            catch (JsonException)
            {
                return (null, "option_descriptions must be a valid JSON array of { value: int, description: string, lcid?: int }.");
            }

            if (parsed is not JsonArray arr || arr.Count == 0)
                return (null, "option_descriptions must be a non-empty JSON array of { value: int, description: string, lcid?: int }.");

            return ParseOptionDescriptionUpdatesFromArray(arr);
        }

        private static (List<OptionDescriptionUpdateItem>? Items, string? Error) ParseOptionDescriptionUpdatesFromArray(JsonArray arr)
        {
            var result = new List<OptionDescriptionUpdateItem>();
            for (var i = 0; i < arr.Count; i++)
            {
                if (arr[i] is not JsonObject obj)
                    return (null, $"option_descriptions[{i}] must be a JSON object.");

                if (!TryGetIntProp(obj, "value", out var value))
                    return (null, $"option_descriptions[{i}].value is required and must be an integer.");

                if (!TryGetStringProp(obj, "description", out var desc))
                    return (null, $"option_descriptions[{i}].description is required and must be a string.");

                int? lcid = null;
                if (TryGetPropertyIgnoreCase(obj, "lcid", out var lcidNode) && lcidNode != null)
                {
                    if (!TryParseIntNode(lcidNode, out var lcidVal) || lcidVal <= 0)
                        return (null, $"option_descriptions[{i}].lcid must be a positive integer.");
                    lcid = lcidVal;
                }

                result.Add(new OptionDescriptionUpdateItem(value, desc!, lcid));
            }

            return (result, null);
        }

        private static bool TryExtractJsonArray(McpPayload payload, string key, out JsonArray? array, out string? error)
        {
            array = null;
            error = null;
            if (!payload.TryGetNode(key, out var node) || node == null)
            {
                error = $"payload.{key} is required.";
                return false;
            }

            if (node is JsonArray directArr)
            {
                if (directArr.Count == 0)
                {
                    error = $"payload.{key} must be a non-empty JSON array.";
                    return false;
                }
                array = directArr;
                return true;
            }

            if (node is JsonValue v && v.TryGetValue<string>(out var rawStr) && !string.IsNullOrWhiteSpace(rawStr))
            {
                try
                {
                    if (JsonNode.Parse(rawStr) is JsonArray parsedArr && parsedArr.Count > 0)
                    {
                        array = parsedArr;
                        return true;
                    }
                }
                catch (JsonException) { }
            }

            error = $"payload.{key} must be a non-empty JSON array.";
            return false;
        }

        private static bool TryGetPropertyIgnoreCase(JsonObject obj, string name, out JsonNode? value)
        {
            foreach (var kvp in obj)
            {
                if (string.Equals(kvp.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = kvp.Value;
                    return true;
                }
            }
            value = null;
            return false;
        }

        private static bool TryGetIntProp(JsonObject obj, string name, out int value)
        {
            value = 0;
            return TryGetPropertyIgnoreCase(obj, name, out var node) && TryParseIntNode(node, out value);
        }

        private static bool TryGetStringProp(JsonObject obj, string name, out string? value)
        {
            value = null;
            if (!TryGetPropertyIgnoreCase(obj, name, out var node) || node == null)
                return false;
            if (node is JsonValue v && v.TryGetValue<string>(out var s))
            {
                value = s;
                return true;
            }
            return false;
        }

        private static bool TryParseIntNode(JsonNode? node, out int value)
        {
            value = 0;
            if (node is not JsonValue v) return false;
            if (v.TryGetValue<int>(out value)) return true;
            if (v.TryGetValue<long>(out var l) && l is >= int.MinValue and <= int.MaxValue)
            {
                value = (int)l;
                return true;
            }
            return false;
        }

        // =========================================================================
        // Metadata & Label Helpers
        // =========================================================================

        private static OptionSetMetadata? RetrieveGlobalOptionSet(IOrganizationService orgService, string name)
        {
            var resp = (RetrieveOptionSetResponse)orgService.Execute(new RetrieveOptionSetRequest
            {
                Name = name,
                RetrieveAsIfPublished = true
            });
            return resp?.OptionSetMetadata as OptionSetMetadata;
        }

        private static AttributeMetadata? RetrieveAttribute(IOrganizationService orgService, string entityLogicalName, string attributeLogicalName)
        {
            var resp = (RetrieveAttributeResponse)orgService.Execute(new RetrieveAttributeRequest
            {
                EntityLogicalName = entityLogicalName,
                LogicalName = attributeLogicalName,
                RetrieveAsIfPublished = true
            });
            return resp?.AttributeMetadata;
        }

        private static StateAttributeMetadata? RetrieveStateAttribute(IOrganizationService orgService, string entityLogicalName)
            => RetrieveAttribute(orgService, entityLogicalName, "statecode") as StateAttributeMetadata;

        private static OptionSetMetadata? ExtractPicklistOptionSet(AttributeMetadata? attr) => attr switch
        {
            PicklistAttributeMetadata p => p.OptionSet,
            MultiSelectPicklistAttributeMetadata mp => mp.OptionSet,
            _ => null
        };

        internal static string? GetLabelForLcid(Label? label, int lcid)
        {
            if (label == null) return null;
            var localized = label.LocalizedLabels?.FirstOrDefault(l => l.LanguageCode == lcid);
            if (localized != null) return localized.Label;
            if (label.UserLocalizedLabel != null && label.UserLocalizedLabel.LanguageCode == lcid)
                return label.UserLocalizedLabel.Label;
            return null;
        }

        private static Dictionary<int, string> SerializeLocalizedLabels(Label? label)
        {
            var dict = new Dictionary<int, string>();
            if (label == null) return dict;
            if (label.LocalizedLabels != null)
            {
                foreach (var loc in label.LocalizedLabels)
                {
                    if (loc != null)
                        dict[loc.LanguageCode] = loc.Label ?? "";
                }
            }
            if (label.UserLocalizedLabel != null && !dict.ContainsKey(label.UserLocalizedLabel.LanguageCode))
                dict[label.UserLocalizedLabel.LanguageCode] = label.UserLocalizedLabel.Label ?? "";
            return dict;
        }
    }
}
