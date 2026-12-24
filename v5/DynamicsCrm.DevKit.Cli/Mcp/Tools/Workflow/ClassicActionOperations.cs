#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow
{
    /// <summary>
    /// Handles lifecycle and inspection operations for Dataverse Classic Custom Actions
    /// (<c>workflow</c> records with <c>category=3</c> and <c>type=1</c>).
    /// Keeps Classic Actions strictly separated from Custom APIs (L363.1), blocks raw XAML
    /// signature authoring via SDK/PATCH (L393.1), and enforces Draft + dependency + step +
    /// solution-layer + confirmation guards on state transitions and delete (L393.2).
    /// </summary>
    internal static class ClassicActionOperations
    {
        internal const int ClassicActionCategory = 3;
        internal const int DefinitionType = 1;
        internal const int DraftState = 0;
        internal const int ActivatedState = 1;
        internal const int SuspendedState = 2;
        internal const int WorkflowComponentType = 29;

        private const int DefaultMaxRecords = 100;
        private const int MaxAllowedRecords = 500;

        private const string AuthoringGuidanceText =
            "Author or modify Classic Action (workflow category=3) signatures in Power Apps Classic Process Designer or import them via an unmanaged/managed Solution ZIP. " +
            "Direct XAML signature creation or PATCH mutation is blocked because category and primaryentity are create-only and XAML argument contracts cannot be safely inferred. " +
            "Do not convert to manage_logic(resource='custom_api') when the legacy Classic Action contract must be preserved.";

        public static readonly string[] PayloadKeys =
        [
            "unique_name",
            "display_name",
            "description",
            "binding",
            "input_parameters",
            "output_parameters",
            "definition",
            "definition_json",
            "xaml",
            "status",
            "max_records",
            "include_managed"
        ];

        private static readonly Regex UniqueNamePattern = new(@"^[A-Za-z][A-Za-z0-9_]*$", RegexOptions.Compiled);
        private static readonly Regex ParameterNamePattern = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);
        private static readonly Regex ArgumentWrapperPattern = new(
            @"^(?<dir>InArgument|OutArgument|InOutArgument)\((?<inner>.+)\)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly HashSet<string> InternalXamlProperties = new(StringComparer.OrdinalIgnoreCase)
        {
            "InputEntities",
            "CreatedEntities"
        };

        private static readonly Dictionary<string, string> CanonicalParameterTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["boolean"] = "boolean",
            ["bool"] = "boolean",
            ["datetime"] = "datetime",
            ["decimal"] = "decimal",
            ["entity"] = "entity",
            ["entitycollection"] = "entitycollection",
            ["entityreference"] = "entityreference",
            ["float"] = "float",
            ["double"] = "float",
            ["integer"] = "integer",
            ["int"] = "integer",
            ["int32"] = "integer",
            ["money"] = "money",
            ["picklist"] = "picklist",
            ["optionsetvalue"] = "picklist",
            ["string"] = "string",
            ["stringarray"] = "stringarray"
        };

        private static readonly string[] ListColumns =
        [
            "workflowid", "uniquename", "name", "primaryentity", "category", "type",
            "statecode", "statuscode", "ismanaged", "versionnumber", "description", "sdkmessageid"
        ];

        private static readonly string[] DetailColumns =
        [
            "workflowid", "uniquename", "name", "primaryentity", "category", "type",
            "statecode", "statuscode", "ismanaged", "versionnumber", "description",
            "xaml", "mode", "scope", "subprocess", "ondemand", "sdkmessageid"
        ];

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? id,
            string? name,
            string? entityName,
            string? solutionName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string?>>? getWorkspaceFolder,
            CancellationToken cancellationToken)
        {
            var normalizedAction = action?.Trim().ToLowerInvariant() ?? "";
            return normalizedAction switch
            {
                "list" => List(conn, name, entityName, payload, cancellationToken),
                "detail" => Detail(conn, id, name, payload, cancellationToken),
                "validate" => Validate(conn, id, name, entityName, solutionName, payload, cancellationToken),
                "create" => BlockAuthoring(conn, "create", id, name, entityName, payload, cancellationToken),
                "update" => BlockAuthoring(conn, "update", id, name, entityName, payload, cancellationToken),
                "activate" => SetState(conn, "activate", id, name, payload, cancellationToken),
                "deactivate" => SetState(conn, "deactivate", id, name, payload, cancellationToken),
                "delete" => await DeleteAsync(conn, id, name, payload, askUser, getWorkspaceFolder, cancellationToken).ConfigureAwait(false),
                _ => McpToolResults.Error(
                    $"Unsupported classic_action action '{action?.Trim() ?? ""}'.",
                    "Valid actions: 'list', 'detail', 'validate', 'create', 'update', 'activate', 'deactivate', 'delete'.")
            };
        }

        // ──────────────────────────────────────────────────────────────────
        // LIST
        // ──────────────────────────────────────────────────────────────────

        private static CallToolResult List(
            ConnectionBundle conn,
            string? nameFilter,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var statusInput = payload.GetString("status", "all").Trim().ToLowerInvariant();
            if (statusInput is not ("all" or "" or "active" or "draft" or "suspended"))
            {
                return McpToolResults.Error(
                    $"Invalid status filter '{statusInput}'.",
                    "Valid values for payload.status: 'active', 'draft', 'suspended', or 'all'.");
            }

            var maxRecords = payload.GetInt("max_records", DefaultMaxRecords);
            if (maxRecords < 1 || maxRecords > MaxAllowedRecords)
            {
                return McpToolResults.Error(
                    $"payload.max_records must be between 1 and {MaxAllowedRecords} (got {maxRecords}).");
            }

            var includeManaged = payload.GetNullableBool("include_managed");
            var effectiveNameFilter = !string.IsNullOrWhiteSpace(nameFilter)
                ? nameFilter.Trim()
                : payload.GetNullableString("unique_name")?.Trim();

            try
            {
                var query = new QueryExpression("workflow")
                {
                    ColumnSet = new ColumnSet(ListColumns),
                    TopCount = maxRecords
                };
                query.Criteria.AddCondition("type", ConditionOperator.Equal, DefinitionType);
                query.Criteria.AddCondition("category", ConditionOperator.Equal, ClassicActionCategory);

                if (!string.IsNullOrWhiteSpace(entityName))
                {
                    var normalizedEntity = entityName.Trim().ToLowerInvariant();
                    var primaryFilter = normalizedEntity is "none" or "global" ? "none" : normalizedEntity;
                    query.Criteria.AddCondition("primaryentity", ConditionOperator.Equal, primaryFilter);
                }

                if (!string.IsNullOrWhiteSpace(effectiveNameFilter))
                {
                    var nameOr = new FilterExpression(LogicalOperator.Or);
                    nameOr.AddCondition("name", ConditionOperator.Like, $"%{effectiveNameFilter}%");
                    nameOr.AddCondition("uniquename", ConditionOperator.Like, $"%{effectiveNameFilter}%");
                    query.Criteria.AddFilter(nameOr);
                }

                if (statusInput == "active")
                    query.Criteria.AddCondition("statecode", ConditionOperator.Equal, ActivatedState);
                else if (statusInput == "draft")
                    query.Criteria.AddCondition("statecode", ConditionOperator.Equal, DraftState);
                else if (statusInput == "suspended")
                    query.Criteria.AddCondition("statecode", ConditionOperator.Equal, SuspendedState);

                if (includeManaged == false)
                    query.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, false);

                query.AddOrder("uniquename", OrderType.Ascending);

                var collection = conn.OrgService.RetrieveMultiple(query);
                var items = collection.Entities.Select(row =>
                {
                    var primary = NormalizePrimaryEntity(row.GetAttributeValue<string>("primaryentity"));
                    var stateCode = Option(row, "statecode");
                    var statusCode = Option(row, "statuscode");
                    return new
                    {
                        workflowId = row.Id,
                        uniqueName = row.GetAttributeValue<string>("uniquename"),
                        name = row.GetAttributeValue<string>("name"),
                        primaryEntity = primary,
                        binding = IsGlobalPrimaryEntity(primary) ? "global" : "bound",
                        state = StateName(stateCode),
                        status = statusCode,
                        isManaged = row.GetAttributeValue<bool?>("ismanaged"),
                        versionNumber = row.GetAttributeValue<long?>("versionnumber"),
                        sdkMessageId = row.GetAttributeValue<EntityReference>("sdkmessageid")?.Id
                    };
                }).ToArray();

                return McpToolResults.Success(
                    $"Found {items.Length} Classic Action(s) (workflow category=3, type=1).",
                    new
                    {
                        resource = "classic_action",
                        action = "list",
                        env = conn.EnvFolderName,
                        count = items.Length,
                        moreRecords = collection.MoreRecords,
                        filters = new
                        {
                            entityName = string.IsNullOrWhiteSpace(entityName) ? null : entityName.Trim(),
                            name = effectiveNameFilter,
                            status = string.IsNullOrEmpty(statusInput) ? "all" : statusInput,
                            includeManaged,
                            maxRecords
                        },
                        items
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Could not list Classic Actions: {ex.Message}");
            }
        }

        // ──────────────────────────────────────────────────────────────────
        // DETAIL
        // ──────────────────────────────────────────────────────────────────

        private static CallToolResult Detail(
            ConnectionBundle conn,
            string? id,
            string? name,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (process, loadError) = ResolveClassicAction(conn.OrgService, "detail", id, name, payload, DetailColumns);
            if (loadError != null || process == null)
                return loadError!;

            var primary = NormalizePrimaryEntity(process.GetAttributeValue<string>("primaryentity"));
            var binding = IsGlobalPrimaryEntity(primary) ? "global" : "bound";
            var stateCode = Option(process, "statecode");
            var statusCode = Option(process, "statuscode");
            var uniqueName = process.GetAttributeValue<string>("uniquename");
            var displayName = process.GetAttributeValue<string>("name") ?? uniqueName ?? process.Id.ToString("D");
            var xaml = process.GetAttributeValue<string>("xaml");

            var signature = ParseXamlSignature(xaml);

            return McpToolResults.Success(
                $"Classic Action '{uniqueName ?? displayName}' ({process.Id:D}, {binding}, primaryEntity='{primary}', state={StateName(stateCode) ?? "unknown"}, {signature.InputParameters.Count} input(s), {signature.OutputParameters.Count} output(s)).",
                new
                {
                    resource = "classic_action",
                    action = "detail",
                    env = conn.EnvFolderName,
                    workflowId = process.Id,
                    uniqueName,
                    name = displayName,
                    description = process.GetAttributeValue<string>("description"),
                    category = ClassicActionCategory,
                    type = DefinitionType,
                    primaryEntity = primary,
                    binding,
                    state = StateName(stateCode),
                    status = statusCode,
                    isManaged = process.GetAttributeValue<bool?>("ismanaged"),
                    versionNumber = process.GetAttributeValue<long?>("versionnumber"),
                    sdkMessageId = process.GetAttributeValue<EntityReference>("sdkmessageid")?.Id,
                    xamlParseStatus = signature.ParseStatus,
                    targetEntity = signature.TargetEntity ?? (binding == "bound" ? primary : null),
                    inputParameters = signature.InputParameters,
                    outputParameters = signature.OutputParameters,
                    xamlAuthoringSupported = false,
                    authoringGuidance = AuthoringGuidanceText
                });
        }

        // ──────────────────────────────────────────────────────────────────
        // VALIDATE
        // ──────────────────────────────────────────────────────────────────

        private static CallToolResult Validate(
            ConnectionBundle conn,
            string? id,
            string? name,
            string? entityName,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var spec = ExtractDefinitionSpec(id, name, entityName, payload, out var parseIssues);

            var errors = new List<ValidationIssue>(parseIssues);
            var warnings = new List<string>();

            // 1. Unique name validation
            if (string.IsNullOrWhiteSpace(spec.UniqueName))
            {
                errors.Add(new ValidationIssue("missing_unique_name", "unique_name (or name) is required for Classic Action validation."));
            }
            else
            {
                if (!UniqueNamePattern.IsMatch(spec.UniqueName))
                    errors.Add(new ValidationIssue("invalid_unique_name", $"Unique name '{spec.UniqueName}' must start with a letter and contain only letters, digits, and underscores."));
                else if (!spec.UniqueName.Contains('_', StringComparison.Ordinal))
                    warnings.Add($"Unique name '{spec.UniqueName}' does not include a publisher prefix (e.g., 'new_').");
            }

            // 2. Binding & primary entity validation
            var resolvedPrimary = NormalizePrimaryEntity(spec.PrimaryEntity);
            var resolvedBinding = spec.Binding?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(resolvedBinding))
            {
                resolvedBinding = IsGlobalPrimaryEntity(resolvedPrimary) ? "global" : "bound";
            }
            else if (resolvedBinding is "none")
            {
                resolvedBinding = "global";
            }
            else if (resolvedBinding is "entity")
            {
                resolvedBinding = "bound";
            }

            if (resolvedBinding is not ("global" or "bound"))
            {
                errors.Add(new ValidationIssue("invalid_binding", $"Binding '{spec.Binding}' is invalid. Valid values: 'global' or 'bound'."));
            }
            else if (resolvedBinding == "global" && !IsGlobalPrimaryEntity(resolvedPrimary))
            {
                errors.Add(new ValidationIssue("invalid_binding", $"Global Classic Action cannot specify bound primary entity '{resolvedPrimary}'. Use entity_name='none' or omit entity_name for global binding."));
            }
            else if (resolvedBinding == "bound" && IsGlobalPrimaryEntity(resolvedPrimary))
            {
                errors.Add(new ValidationIssue("invalid_binding", "Bound Classic Action requires a target entity_name (cannot be empty, 'none', or 'global')."));
            }

            // 3. Input/Output parameter validation
            ValidateParameterList("input_parameters", spec.InputParameters, errors, warnings);
            ValidateParameterList("output_parameters", spec.OutputParameters, errors, warnings);

            // 4. Raw XAML authoring warning/block notice
            if (!string.IsNullOrWhiteSpace(spec.Xaml))
            {
                warnings.Add("Raw XAML was supplied, but direct XAML creation/PATCH for Classic Action signatures is blocked (L393.1). Use Power Apps Classic Process Designer or Solution ZIP import.");
            }

            // 5. Existing record & name conflict checks against Dataverse (read-only)
            Guid? existingId = null;
            string? existingState = null;
            if (!string.IsNullOrWhiteSpace(id))
            {
                if (!Guid.TryParse(id.Trim(), out var parsedId) || parsedId == Guid.Empty)
                {
                    errors.Add(new ValidationIssue("invalid_id", $"id '{id}' is not a valid non-empty GUID."));
                }
                else
                {
                    existingId = parsedId;
                    try
                    {
                        var existing = conn.OrgService.Retrieve("workflow", parsedId, new ColumnSet(
                            "workflowid", "uniquename", "name", "category", "type", "primaryentity",
                            "statecode", "statuscode", "ismanaged", "versionnumber"));
                        var cat = Option(existing, "category");
                        var typ = Option(existing, "type");
                        if (cat != ClassicActionCategory)
                            errors.Add(new ValidationIssue("invalid_category", $"Process '{parsedId:D}' has category {cat?.ToString() ?? "unknown"}; Classic Action requires category 3."));
                        if (typ != DefinitionType)
                            errors.Add(new ValidationIssue("invalid_type", $"Process '{parsedId:D}' must be a definition (type 1)."));

                        var st = Option(existing, "statecode");
                        existingState = StateName(st);
                        if (st != DraftState)
                            errors.Add(new ValidationIssue("active_process_blocked", $"Classic Action '{parsedId:D}' is currently '{existingState ?? st?.ToString() ?? "unknown"}'. It must be deactivated to Draft before editing."));

                        if (existing.GetAttributeValue<bool?>("ismanaged") == true)
                            errors.Add(new ValidationIssue("managed_process_blocked", $"Classic Action '{parsedId:D}' is managed and cannot be modified directly."));

                        var existingPrimary = NormalizePrimaryEntity(existing.GetAttributeValue<string>("primaryentity"));
                        if (!string.Equals(existingPrimary, resolvedPrimary, StringComparison.OrdinalIgnoreCase))
                        {
                            errors.Add(new ValidationIssue("immutable_primary_entity",
                                $"Cannot change primaryentity from '{existingPrimary}' to '{resolvedPrimary}'. On workflow (category=3), primaryentity and binding are create-only."));
                        }
                    }
                    catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                    {
                        errors.Add(new ValidationIssue("not_found", $"Classic Action '{parsedId:D}' was not found."));
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(spec.UniqueName))
            {
                var conflictQuery = new QueryExpression("workflow")
                {
                    ColumnSet = new ColumnSet("workflowid", "uniquename", "name", "category", "statecode"),
                    TopCount = 5
                };
                conflictQuery.Criteria.AddCondition("type", ConditionOperator.Equal, DefinitionType);
                conflictQuery.Criteria.AddCondition("uniquename", ConditionOperator.Equal, spec.UniqueName);

                var conflicts = conn.OrgService.RetrieveMultiple(conflictQuery).Entities
                    .Where(e => !existingId.HasValue || e.Id != existingId.Value)
                    .ToList();

                if (conflicts.Count > 0)
                {
                    var conflict = conflicts[0];
                    errors.Add(new ValidationIssue("duplicate_unique_name",
                        $"Unique name '{spec.UniqueName}' is already in use by workflow '{conflict.GetAttributeValue<string>("name") ?? conflict.Id.ToString("D")}' ({conflict.Id:D}, category={Option(conflict, "category")})."));
                }
            }

            var details = new
            {
                resource = "classic_action",
                action = "validate",
                env = conn.EnvFolderName,
                valid = errors.Count == 0,
                id = existingId,
                existingState,
                uniqueName = spec.UniqueName,
                displayName = spec.DisplayName,
                primaryEntity = resolvedPrimary,
                binding = resolvedBinding,
                solutionName = string.IsNullOrWhiteSpace(solutionName) ? null : solutionName.Trim(),
                inputParameters = spec.InputParameters,
                outputParameters = spec.OutputParameters,
                errors = errors.Select(e => new { code = e.Code, message = e.Message }).ToArray(),
                warnings = warnings.ToArray(),
                xamlAuthoringSupported = false,
                authoringBlockedReason = "unsupported_xaml_authoring",
                authoringGuidance = AuthoringGuidanceText
            };

            if (errors.Count > 0)
            {
                return McpToolResults.Error(
                    $"Classic Action validation failed with {errors.Count} error(s): {errors[0].Message}",
                    AuthoringGuidanceText,
                    details);
            }

            return McpToolResults.Success(
                $"Classic Action signature '{spec.UniqueName}' ({resolvedBinding}, primaryEntity='{resolvedPrimary}', {spec.InputParameters.Count} input(s), {spec.OutputParameters.Count} output(s)) is valid. Note: direct XAML create/update is blocked; author via Designer or Solution import.",
                details);
        }

        // ──────────────────────────────────────────────────────────────────
        // CREATE / UPDATE (BLOCKED BY L393.1 — 0 WRITES, NO CUSTOM API REDIRECT)
        // ──────────────────────────────────────────────────────────────────

        private static CallToolResult BlockAuthoring(
            ConnectionBundle conn,
            string action,
            string? id,
            string? name,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var uniqueName = payload.GetNullableString("unique_name")?.Trim()
                ?? (string.IsNullOrWhiteSpace(name) ? null : name.Trim());
            var primary = NormalizePrimaryEntity(entityName);
            var binding = payload.GetNullableString("binding")?.Trim().ToLowerInvariant()
                ?? (IsGlobalPrimaryEntity(primary) ? "global" : "bound");

            // For update with a target id, inspect read-only first to surface accurate
            // category/type/Active-state blockers before returning unsupported_xaml_authoring.
            if (action == "update" && !string.IsNullOrWhiteSpace(id))
            {
                if (!Guid.TryParse(id.Trim(), out var parsedId) || parsedId == Guid.Empty)
                {
                    return McpToolResults.Error(
                        $"id '{id}' must be a non-empty Classic Action definition GUID.",
                        AuthoringGuidanceText,
                        new
                        {
                            resource = "classic_action",
                            action,
                            status = "invalid_id",
                            code = "invalid_id",
                            executed = false,
                            writesPerformed = 0,
                            redirectedToCustomApi = false
                        });
                }

                Entity existing;
                try
                {
                    existing = conn.OrgService.Retrieve("workflow", parsedId, new ColumnSet(
                        "workflowid", "uniquename", "name", "category", "type", "primaryentity",
                        "statecode", "statuscode", "ismanaged", "versionnumber"));
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    return McpToolResults.Error(
                        $"Classic Action '{parsedId:D}' was not found.",
                        details: new
                        {
                            resource = "classic_action",
                            action,
                            status = "not_found",
                            code = "not_found",
                            id = parsedId,
                            executed = false,
                            writesPerformed = 0,
                            redirectedToCustomApi = false
                        });
                }

                var category = Option(existing, "category");
                if (category != ClassicActionCategory)
                {
                    return McpToolResults.Error(
                        $"Process '{parsedId:D}' has category {category?.ToString() ?? "unknown"}. 'classic_action' requires category 3 (Action).",
                        details: new
                        {
                            resource = "classic_action",
                            action,
                            status = "invalid_category",
                            code = "invalid_category",
                            id = parsedId,
                            category,
                            executed = false,
                            writesPerformed = 0,
                            redirectedToCustomApi = false
                        });
                }

                if (Option(existing, "type") != DefinitionType)
                {
                    return McpToolResults.Error(
                        $"Process '{parsedId:D}' must be a definition (type 1).",
                        details: new
                        {
                            resource = "classic_action",
                            action,
                            status = "invalid_type",
                            code = "invalid_type",
                            id = parsedId,
                            executed = false,
                            writesPerformed = 0,
                            redirectedToCustomApi = false
                        });
                }

                var existingStateCode = Option(existing, "statecode");
                var existingState = StateName(existingStateCode);
                var existingName = existing.GetAttributeValue<string>("name") ?? parsedId.ToString("D");
                var existingUniqueName = existing.GetAttributeValue<string>("uniquename");
                var existingPrimary = NormalizePrimaryEntity(existing.GetAttributeValue<string>("primaryentity"));

                if (existingStateCode != DraftState)
                {
                    return McpToolResults.Error(
                        $"Classic Action '{existingUniqueName ?? existingName}' ({parsedId:D}) is currently '{existingState ?? existingStateCode?.ToString() ?? "unknown"}' and cannot be modified while Active/non-Draft.",
                        $"Deactivate first via manage_logic(resource='classic_action', action='deactivate', id='{parsedId:D}'). Note: {AuthoringGuidanceText}",
                        new
                        {
                            resource = "classic_action",
                            action,
                            status = "active_process_blocked",
                            code = "active_process_blocked",
                            id = parsedId,
                            uniqueName = existingUniqueName,
                            name = existingName,
                            primaryEntity = existingPrimary,
                            currentState = existingState,
                            currentStatusCode = Option(existing, "statuscode"),
                            executed = false,
                            writesPerformed = 0,
                            redirectedToCustomApi = false,
                            authoringGuidance = AuthoringGuidanceText
                        });
                }

                uniqueName ??= existingUniqueName;
                primary = existingPrimary;
                binding = IsGlobalPrimaryEntity(existingPrimary) ? "global" : "bound";
            }

            var verb = action == "create" ? "Creating" : "Updating";
            return McpToolResults.Error(
                $"{verb} Classic Action (workflow category=3) signatures via inferred XAML or PATCH is blocked (L393.1).",
                AuthoringGuidanceText,
                new
                {
                    resource = "classic_action",
                    action,
                    status = "unsupported_xaml_authoring",
                    code = "unsupported_xaml_authoring",
                    env = conn.EnvFolderName,
                    id = string.IsNullOrWhiteSpace(id) ? null : id.Trim(),
                    uniqueName,
                    primaryEntity = primary,
                    binding,
                    executed = false,
                    writesPerformed = 0,
                    redirectedToCustomApi = false,
                    authoringGuidance = AuthoringGuidanceText
                });
        }

        // ──────────────────────────────────────────────────────────────────
        // ACTIVATE / DEACTIVATE (L393.2)
        // ──────────────────────────────────────────────────────────────────

        private static CallToolResult SetState(
            ConnectionBundle conn,
            string action,
            string? id,
            string? name,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var requestedState = action == "activate" ? ActivatedState : DraftState;
            var requestedStatus = requestedState == ActivatedState ? 2 : 1;
            var orgService = conn.OrgService;

            var (process, loadError) = ResolveClassicAction(
                orgService,
                action,
                id,
                name,
                payload,
                ["workflowid", "name", "uniquename", "category", "type", "ismanaged", "primaryentity", "statecode", "statuscode", "versionnumber"]);
            if (loadError != null || process == null)
                return loadError!;

            var workflowId = process.Id;
            var originalState = Option(process, "statecode");
            var originalStatus = Option(process, "statuscode");
            var displayName = process.GetAttributeValue<string>("name") ?? workflowId.ToString("D");
            var uniqueName = process.GetAttributeValue<string>("uniquename");
            var primaryEntity = NormalizePrimaryEntity(process.GetAttributeValue<string>("primaryentity"));
            var binding = IsGlobalPrimaryEntity(primaryEntity) ? "global" : "bound";
            var target = $"classic_action '{uniqueName ?? displayName}' ({workflowId:D})";

            object Details(string status, int? state, int? statusCode, long? versionNumber = null) => new
            {
                resource = "classic_action",
                action,
                status,
                id = workflowId,
                name = displayName,
                uniqueName,
                env = conn.EnvFolderName,
                isManaged = process.GetAttributeValue<bool?>("ismanaged"),
                primaryEntity,
                binding,
                previousState = StateName(originalState),
                previousStatusCode = originalStatus,
                requestedState = StateName(requestedState),
                requestedStatusCode = requestedStatus,
                currentState = StateName(state),
                currentStatusCode = statusCode,
                versionNumber = versionNumber ?? process.GetAttributeValue<long?>("versionnumber")
            };

            if (originalState == SuspendedState)
                return McpToolResults.Error($"{target} is suspended. Resolve the suspension in Dataverse first.",
                    details: Details("blocked_suspended", originalState, originalStatus));

            if (originalState is not (DraftState or ActivatedState) || originalStatus != originalState + 1)
                return McpToolResults.Error($"Dataverse returned an unexpected state or status reason for {target}.",
                    details: Details("unexpected_state", originalState, originalStatus));

            if (originalState == requestedState)
                return McpToolResults.Success($"{target} is already {StateName(requestedState)}.",
                    Details("no_changes", originalState, originalStatus));

            var change = $"{target} from {StateName(originalState)} to {StateName(requestedState)}";
            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                return McpToolResults.DryRun($"Would change {change}.", Details("not_executed", originalState, originalStatus));

            var rowVersion = process.RowVersion ?? process.GetAttributeValue<long?>("versionnumber")?.ToString(CultureInfo.InvariantCulture);
            if (!long.TryParse(rowVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version <= 0)
                return McpToolResults.Error($"Dataverse did not return a usable row version for {target}.",
                    details: Details("row_version_missing", originalState, originalStatus));

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Execute(conn.Context, orgService, new UpdateRequest
                {
                    Target = new Entity("workflow", workflowId)
                    {
                        RowVersion = rowVersion,
                        ["statecode"] = new OptionSetValue(requestedState),
                        ["statuscode"] = new OptionSetValue(requestedStatus)
                    },
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                });

                try
                {
                    var after = orgService.Retrieve("workflow", workflowId, new ColumnSet("statecode", "statuscode", "versionnumber"));
                    var state = Option(after, "statecode");
                    var statusCode = Option(after, "statuscode");
                    var afterVersion = after.GetAttributeValue<long?>("versionnumber");
                    if (state == requestedState && statusCode == requestedStatus)
                        return McpToolResults.Success($"Changed {change} and verified the state.",
                            Details("updated", state, statusCode, afterVersion));
                    return McpToolResults.Partial(
                        $"Dataverse accepted the update for {target}. The state or status reason read back differed from the request.",
                        Details("updated_readback_mismatch", state, statusCode, afterVersion));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Partial(
                        $"Dataverse accepted the update for {target}. Could not read back the state: {ex.Message}",
                        Details("updated_readback_failed", null, null));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Could not {action} {target}: {ex.Message}",
                    "Inspect the Classic Action and rerun a dry-run before retrying.");
            }
        }

        // ──────────────────────────────────────────────────────────────────
        // DELETE (L393.2 — DRAFT, UNMANAGED, STEPS, LAYERS, DEPENDENCIES, KEEP SHARED ASSEMBLY)
        // ──────────────────────────────────────────────────────────────────

        private static async Task<CallToolResult> DeleteAsync(
            ConnectionBundle conn,
            string? id,
            string? name,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string?>>? getWorkspaceFolder,
            CancellationToken cancellationToken)
        {
            var orgService = conn.OrgService;
            var progress = McpProgressContext.Current;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await McpDeletePipeline.ReportStageAsync(progress, 10, "Loading Classic Action...", cancellationToken).ConfigureAwait(false);

                var (process, loadError) = ResolveClassicAction(orgService, "delete", id, name, payload, DetailColumns);
                if (loadError != null || process == null)
                    return loadError!;

                var workflowId = process.Id;
                var displayName = process.GetAttributeValue<string>("name") ?? workflowId.ToString("D");
                var uniqueName = process.GetAttributeValue<string>("uniquename");
                var primaryEntity = NormalizePrimaryEntity(process.GetAttributeValue<string>("primaryentity"));
                var binding = IsGlobalPrimaryEntity(primaryEntity) ? "global" : "bound";
                var isManaged = process.GetAttributeValue<bool?>("ismanaged");
                var stateCode = Option(process, "statecode");
                var statusCode = Option(process, "statuscode");
                var sdkMessageRef = process.GetAttributeValue<EntityReference>("sdkmessageid");
                var target = $"classic_action '{uniqueName ?? displayName}' ({workflowId:D})";

                if (isManaged != false)
                {
                    return McpToolResults.Error(
                        $"{target} is managed (or ismanaged could not be verified as unmanaged) and cannot be deleted.",
                        details: new
                        {
                            resource = "classic_action",
                            action = "delete",
                            status = "blocked_managed",
                            id = workflowId,
                            name = displayName,
                            uniqueName,
                            primaryEntity,
                            isManaged,
                            sharedAssembliesPreserved = true
                        });
                }

                if (stateCode != DraftState)
                {
                    return McpToolResults.Error(
                        $"{target} is currently '{StateName(stateCode) ?? stateCode?.ToString() ?? "unknown"}' and must be Draft (deactivated) before deletion.",
                        $"Run manage_logic(resource='classic_action', action='deactivate', id='{workflowId:D}') first, then retry delete.",
                        new
                        {
                            resource = "classic_action",
                            action = "delete",
                            status = "blocked_not_draft",
                            id = workflowId,
                            name = displayName,
                            uniqueName,
                            primaryEntity,
                            binding,
                            currentState = StateName(stateCode),
                            currentStatusCode = statusCode,
                            sharedAssembliesPreserved = true
                        });
                }

                await McpDeletePipeline.ReportStageAsync(progress, 25, $"Checking plug-in steps, solution layers, and dependencies for {target}...", cancellationToken).ConfigureAwait(false);

                // 1. Check sdkmessageprocessingstep attached to this Action's sdkmessage
                var blockingSteps = FindAttachedSdkSteps(orgService, sdkMessageRef?.Id, uniqueName);

                // 2. Check solution layers (msdyn_componentlayer) for non-Active/managed layers
                var (blockingLayers, layerWarnings) = CheckBlockingSolutionLayers(orgService, workflowId, cancellationToken);

                // 3. Check RetrieveDependenciesForDeleteRequest (ComponentType = 29)
                var depCheck = McpDeletePipeline.CheckDependenciesForDelete(orgService, WorkflowComponentType, workflowId);

                if (blockingSteps.Count > 0 || blockingLayers.Count > 0 || depCheck.HasBlockers)
                {
                    var blockedIds = new List<string>();
                    foreach (var step in blockingSteps)
                        blockedIds.Add(step.StepId.ToString("D"));
                    foreach (var dep in depCheck.Dependencies)
                    {
                        var depObjId = dep.GetAttributeValue<Guid?>("dependentcomponentobjectid");
                        if (depObjId.HasValue && depObjId.Value != Guid.Empty)
                        {
                            var idStr = depObjId.Value.ToString("D");
                            if (!blockedIds.Contains(idStr, StringComparer.OrdinalIgnoreCase))
                                blockedIds.Add(idStr);
                        }
                    }

                    var extraReasons = new List<string>();
                    if (blockingSteps.Count > 0)
                        extraReasons.Add($"{blockingSteps.Count} attached sdkmessageprocessingstep(s)");
                    if (blockingLayers.Count > 0)
                        extraReasons.Add($"{blockingLayers.Count} blocking solution layer(s): {string.Join(", ", blockingLayers.Select(l => l.SolutionName))}");

                    var summary = McpDeletePipeline.FormatDependencySummary(depCheck.Dependencies, depCheck.HasMore, [.. extraReasons]);
                    return McpToolResults.Error(
                        $"{target} cannot be deleted because blockers exist ({summary}). Shared plug-in assemblies were preserved untouched.",
                        "Unregister dependent plug-in steps, resolve blocking solution layers and dependencies, then retry delete. Do not delete shared plug-in assemblies.",
                        new
                        {
                            resource = "classic_action",
                            action = "delete",
                            status = "blocked_dependencies",
                            id = workflowId,
                            name = displayName,
                            uniqueName,
                            primaryEntity,
                            binding,
                            blockedIds = blockedIds.ToArray(),
                            blockingSteps = blockingSteps.Select(s => new
                            {
                                stepId = s.StepId,
                                name = s.Name,
                                state = StateName(s.StateCode),
                                stage = s.Stage,
                                mode = s.Mode,
                                pluginTypeId = s.PluginTypeId
                            }).ToArray(),
                            blockingSolutionLayers = blockingLayers.Select(l => new
                            {
                                order = l.Order,
                                solutionName = l.SolutionName,
                                isActiveLayer = l.IsActiveLayer
                            }).ToArray(),
                            sdkDependencies = depCheck.Structured,
                            warnings = layerWarnings.Count > 0 ? layerWarnings.ToArray() : null,
                            sharedAssembliesPreserved = true
                        });
                }

                if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would DELETE {target} (binding: {binding}, primaryEntity: '{primaryEntity}', state: draft). Blockers: 0 step(s), 0 layer(s), 0 SDK dependency(ies). Shared plug-in assemblies will NOT be deleted.",
                        new
                        {
                            resource = "classic_action",
                            action = "delete",
                            status = "not_executed",
                            id = workflowId,
                            name = displayName,
                            uniqueName,
                            primaryEntity,
                            binding,
                            state = "draft",
                            blockingStepsCount = 0,
                            blockingLayersCount = 0,
                            dependenciesCount = 0,
                            sharedAssembliesPreserved = true,
                            env = conn.EnvFolderName
                        });
                }

                await McpDeletePipeline.ReportStageAsync(progress, 50, $"Requesting confirmation to delete {target}...", cancellationToken).ConfigureAwait(false);

                var envName = string.IsNullOrWhiteSpace(conn.EnvFolderName) ? "default" : conn.EnvFolderName;
                var entityPart = binding == "bound" ? $" (table: {primaryEntity})" : " (global)";
                var promptMessage =
                    $"Delete Classic Action \"{uniqueName ?? displayName}\"{entityPart} in {envName}?\n" +
                    "• Deletes only the workflow (category=3) definition. Shared plug-in assemblies are NOT deleted.\n" +
                    "• Backup saved automatically. Cannot be undone automatically; restore via Solution ZIP if needed.";

                var blocked = await InteractiveConfirmation.ConfirmAsync(
                    askUser,
                    conn.Context.BypassElicitation,
                    promptMessage,
                    "confirmDeleteClassicAction",
                    "Yes, delete Classic Action",
                    $"Deleting {target}",
                    cancelledResult: new
                    {
                        resource = "classic_action",
                        action = "delete",
                        status = "not_confirmed",
                        id = workflowId,
                        name = displayName,
                        uniqueName,
                        primaryEntity,
                        binding,
                        sharedAssembliesPreserved = true,
                        env = envName
                    },
                    treatFalseAsDeclined: true,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (blocked != null) return blocked;
                cancellationToken.ThrowIfCancellationRequested();

                await McpDeletePipeline.ReportStageAsync(progress, 65, $"Saving backup of {target}...", cancellationToken).ConfigureAwait(false);

                var workspace = getWorkspaceFolder != null ? await getWorkspaceFolder().ConfigureAwait(false) : null;
                var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                    workspace,
                    conn.EnvFolderName,
                    McpUndoPipeline.ResolveHost(orgService, conn.EnvironmentHost),
                    tool: "manage_logic",
                    resource: "classic_action",
                    action: "delete",
                    objectId: workflowId,
                    objectName: uniqueName ?? displayName,
                    undoSupported: false,
                    suffixWithExt: "delete.classic_action.json",
                    data: new
                    {
                        backedUpAtUtc = DateTime.UtcNow,
                        resource = "classic_action",
                        workflowId,
                        name = displayName,
                        uniqueName,
                        category = ClassicActionCategory,
                        type = DefinitionType,
                        stateCode,
                        statusCode,
                        primaryEntity,
                        binding,
                        description = process.GetAttributeValue<string>("description"),
                        mode = Option(process, "mode"),
                        scope = Option(process, "scope"),
                        subprocess = process.GetAttributeValue<bool?>("subprocess"),
                        onDemand = process.GetAttributeValue<bool?>("ondemand"),
                        isManaged,
                        sdkMessageId = sdkMessageRef?.Id,
                        versionNumber = process.GetAttributeValue<long?>("versionnumber"),
                        xaml = process.GetAttributeValue<string>("xaml")
                    });

                await McpDeletePipeline.ReportStageAsync(progress, 80, $"Deleting {target} from Dataverse...", cancellationToken).ConfigureAwait(false);

                using (progress.StartHeartbeat($"Deleting {target}", 85, 100))
                {
                    // Strictly delete ONLY the workflow definition record; never touch shared pluginassembly rows.
                    DataverseMutationExecutor.Delete(conn.Context, orgService, "workflow", workflowId);
                }

                await McpDeletePipeline.ReportStageAsync(progress, 100, $"Deleted {target}.", cancellationToken).ConfigureAwait(false);

                return McpToolResults.Success(
                    $"Deleted {target}. Shared plug-in assemblies were preserved untouched. Backup: {backupPath}",
                    new
                    {
                        resource = "classic_action",
                        action = "delete",
                        status = "deleted",
                        id = workflowId,
                        name = displayName,
                        uniqueName,
                        primaryEntity,
                        binding,
                        backupPath,
                        sharedAssembliesPreserved = true,
                        env = envName
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Could not delete classic_action: {ex.Message}",
                    "Inspect the Classic Action and rerun a dry-run before retrying.");
            }
        }

        // ──────────────────────────────────────────────────────────────────
        // XAML SIGNATURE PARSER (L393.1)
        // ──────────────────────────────────────────────────────────────────

        internal sealed record ClassicActionParameter(
            string Name,
            string Type,
            string Direction,
            bool Required,
            string? EntityName,
            string? Description);

        internal sealed record ClassicActionSignature(
            string ParseStatus,
            string? TargetEntity,
            IReadOnlyList<ClassicActionParameter> InputParameters,
            IReadOnlyList<ClassicActionParameter> OutputParameters);

        internal static ClassicActionSignature ParseXamlSignature(string? xaml)
        {
            if (string.IsNullOrWhiteSpace(xaml))
                return new ClassicActionSignature("no_xaml", null, [], []);

            try
            {
                using var sr = new StringReader(xaml);
                using var reader = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
                var doc = XDocument.Load(reader, LoadOptions.None);
                var root = doc.Root;
                if (root == null)
                    return new ClassicActionSignature("invalid_xaml", null, [], []);

                var inputs = new List<ClassicActionParameter>();
                var outputs = new List<ClassicActionParameter>();
                var seenInputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var seenOutputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string? targetEntity = null;

                // 1. Primary path: <x:Members><x:Property Name="..." Type="InArgument(...)" / OutArgument(...)>
                foreach (var prop in root.Descendants().Where(e => string.Equals(e.Name.LocalName, "Property", StringComparison.Ordinal)))
                {
                    var propName = prop.Attribute("Name")?.Value?.Trim();
                    var propType = prop.Attribute("Type")?.Value?.Trim();
                    if (string.IsNullOrWhiteSpace(propName) || string.IsNullOrWhiteSpace(propType))
                        continue;
                    if (InternalXamlProperties.Contains(propName))
                        continue;

                    var (wrapperDir, innerType) = ParseArgumentTypeExpression(propType);
                    if (wrapperDir == null)
                        continue;

                    var isTarget = false;
                    var required = false;
                    string? entityAttr = null;
                    string? descAttr = null;
                    string? explicitDir = null;

                    foreach (var attrElem in prop.Descendants())
                    {
                        var local = attrElem.Name.LocalName;
                        var val = attrElem.Attribute("Value")?.Value?.Trim();
                        if (string.Equals(local, "ArgumentTargetAttribute", StringComparison.OrdinalIgnoreCase) &&
                            bool.TryParse(val, out var targetBool) && targetBool)
                        {
                            isTarget = true;
                        }
                        else if (string.Equals(local, "ArgumentRequiredAttribute", StringComparison.OrdinalIgnoreCase) &&
                            bool.TryParse(val, out var reqBool))
                        {
                            required = reqBool;
                        }
                        else if (string.Equals(local, "ArgumentEntityAttribute", StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(val))
                        {
                            entityAttr = val;
                        }
                        else if (string.Equals(local, "ArgumentDescriptionAttribute", StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(val))
                        {
                            descAttr = val;
                        }
                        else if (string.Equals(local, "ArgumentDirectionAttribute", StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(val))
                        {
                            explicitDir = val;
                        }
                    }

                    if (isTarget)
                    {
                        targetEntity ??= entityAttr;
                        continue;
                    }

                    var friendlyType = NormalizeXamlClrType(innerType);
                    var dir = ResolveDirection(explicitDir, wrapperDir);

                    if (dir is "input" or "inout")
                    {
                        if (seenInputs.Add(propName))
                            inputs.Add(new ClassicActionParameter(propName, friendlyType, "input", required, entityAttr, descAttr));
                    }
                    if (dir is "output" or "inout")
                    {
                        if (seenOutputs.Add(propName))
                            outputs.Add(new ClassicActionParameter(propName, friendlyType, "output", required, entityAttr, descAttr));
                    }
                }

                // 2. Fallback / supplemental path: <mxsw:ActivityReference> / <ArgumentDirection> descriptors
                foreach (var actRef in root.Descendants().Where(e => string.Equals(e.Name.LocalName, "ActivityReference", StringComparison.Ordinal)))
                {
                    var argName = actRef.Attribute("Name")?.Value?.Trim()
                        ?? actRef.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "ArgumentName", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
                    var argDir = actRef.Attribute("ArgumentDirection")?.Value?.Trim()
                        ?? actRef.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "ArgumentDirection", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();
                    var argType = actRef.Attribute("ArgumentType")?.Value?.Trim()
                        ?? actRef.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "ArgumentType", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();

                    if (string.IsNullOrWhiteSpace(argName) || string.IsNullOrWhiteSpace(argDir) || InternalXamlProperties.Contains(argName))
                        continue;

                    var normalizedDir = ResolveDirection(argDir, null);
                    var friendlyType = NormalizeXamlClrType(argType ?? "string");
                    var entityAttr = actRef.Attribute("EntityName")?.Value?.Trim();
                    var descAttr = actRef.Attribute("Description")?.Value?.Trim();
                    var required = bool.TryParse(actRef.Attribute("Required")?.Value, out var r) && r;

                    if (normalizedDir is "input" or "inout" && seenInputs.Add(argName))
                        inputs.Add(new ClassicActionParameter(argName, friendlyType, "input", required, entityAttr, descAttr));
                    if (normalizedDir is "output" or "inout" && seenOutputs.Add(argName))
                        outputs.Add(new ClassicActionParameter(argName, friendlyType, "output", required, entityAttr, descAttr));
                }

                return new ClassicActionSignature("complete", targetEntity, inputs, outputs);
            }
            catch (Exception ex) when (ex is XmlException or InvalidOperationException)
            {
                return new ClassicActionSignature($"parse_error: {ex.Message}", null, [], []);
            }
        }

        private static (string? Direction, string InnerType) ParseArgumentTypeExpression(string typeExpr)
        {
            var match = ArgumentWrapperPattern.Match(typeExpr.Trim());
            if (!match.Success)
                return (null, typeExpr);

            var dir = match.Groups["dir"].Value.ToLowerInvariant() switch
            {
                "inargument" => "input",
                "outargument" => "output",
                "inoutargument" => "inout",
                _ => null
            };
            return (dir, match.Groups["inner"].Value.Trim());
        }

        private static string ResolveDirection(string? explicitDir, string? wrapperDir)
        {
            if (!string.IsNullOrWhiteSpace(explicitDir))
            {
                var d = explicitDir.Trim().ToLowerInvariant();
                if (d is "input" or "in") return "input";
                if (d is "output" or "out") return "output";
                if (d is "inout" or "in_out") return "inout";
            }
            return wrapperDir ?? "input";
        }

        private static string NormalizeXamlClrType(string rawType)
        {
            var trimmed = rawType.Trim();
            // Strip XML namespace prefix like x:String, s:DateTime, mxs:EntityReference
            var colonIdx = trimmed.LastIndexOf(':');
            var withoutPrefix = colonIdx >= 0 ? trimmed[(colonIdx + 1)..] : trimmed;
            // Strip CLR namespace prefix like System.String or Microsoft.Xrm.Sdk.Money
            var dotIdx = withoutPrefix.LastIndexOf('.');
            var shortName = dotIdx >= 0 ? withoutPrefix[(dotIdx + 1)..] : withoutPrefix;

            return shortName.ToLowerInvariant() switch
            {
                "string" => "string",
                "boolean" or "bool" => "boolean",
                "int32" or "int" or "integer" => "integer",
                "decimal" => "decimal",
                "double" or "single" or "float" => "float",
                "datetime" => "datetime",
                "money" => "money",
                "optionsetvalue" or "picklist" => "picklist",
                "entityreference" => "entityreference",
                "entity" => "entity",
                "entitycollection" => "entitycollection",
                "string[]" or "stringarray" => "stringarray",
                _ => shortName.ToLowerInvariant()
            };
        }

        // ──────────────────────────────────────────────────────────────────
        // RESOLUTION & PRE-DELETE HELPERS
        // ──────────────────────────────────────────────────────────────────

        private static (Entity? Process, CallToolResult? Error) ResolveClassicAction(
            IOrganizationService orgService,
            string action,
            string? id,
            string? name,
            McpPayload payload,
            string[] columns)
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                if (!Guid.TryParse(id.Trim(), out var parsedId) || parsedId == Guid.Empty)
                {
                    return (null, McpToolResults.Error(
                        $"id '{id}' must be a non-empty Classic Action definition GUID.",
                        "Use manage_logic(resource='classic_action', action='list') to find the workflowId."));
                }

                Entity row;
                try
                {
                    row = orgService.Retrieve("workflow", parsedId, new ColumnSet(columns));
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    return (null, McpToolResults.Error(
                        $"Classic Action '{parsedId:D}' was not found.",
                        "Use manage_logic(resource='classic_action', action='list') to verify the workflowId."));
                }

                return ValidateWorkflowRecord(row, action);
            }

            var lookup = !string.IsNullOrWhiteSpace(name)
                ? name.Trim()
                : payload.GetNullableString("unique_name")?.Trim();

            if (string.IsNullOrWhiteSpace(lookup))
            {
                return (null, McpToolResults.Error(
                    $"id or name (unique name / display name) is required for classic_action '{action}'.",
                    "Pass id=<workflowId> or name=<uniqueName>."));
            }

            // If caller passed a GUID in name, handle it cleanly too.
            if (Guid.TryParse(lookup, out var nameAsGuid) && nameAsGuid != Guid.Empty)
            {
                try
                {
                    var byGuid = orgService.Retrieve("workflow", nameAsGuid, new ColumnSet(columns));
                    return ValidateWorkflowRecord(byGuid, action);
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    return (null, McpToolResults.Error($"Classic Action '{nameAsGuid:D}' was not found."));
                }
            }

            var query = new QueryExpression("workflow")
            {
                ColumnSet = new ColumnSet(columns),
                TopCount = 10
            };
            query.Criteria.AddCondition("type", ConditionOperator.Equal, DefinitionType);
            var orFilter = new FilterExpression(LogicalOperator.Or);
            orFilter.AddCondition("uniquename", ConditionOperator.Equal, lookup);
            orFilter.AddCondition("name", ConditionOperator.Equal, lookup);
            query.Criteria.AddFilter(orFilter);

            var matches = orgService.RetrieveMultiple(query).Entities.ToList();
            if (matches.Count == 0)
            {
                return (null, McpToolResults.Error(
                    $"Classic Action '{lookup}' was not found.",
                    "Use manage_logic(resource='classic_action', action='list') to list available Classic Actions."));
            }

            var actionMatches = matches.Where(m => Option(m, "category") == ClassicActionCategory).ToList();
            if (actionMatches.Count == 0)
            {
                var wrong = matches[0];
                var wrongCat = Option(wrong, "category");
                return (null, McpToolResults.Error(
                    $"Process '{lookup}' ({wrong.Id:D}) has category {wrongCat?.ToString() ?? "unknown"}. 'classic_action' requires category 3 (Action).",
                    details: new
                    {
                        resource = "classic_action",
                        action,
                        status = "invalid_category",
                        id = wrong.Id,
                        category = wrongCat
                    }));
            }

            if (actionMatches.Count > 1)
            {
                var exactUnique = actionMatches
                    .Where(m => string.Equals(m.GetAttributeValue<string>("uniquename"), lookup, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (exactUnique.Count == 1)
                    return ValidateWorkflowRecord(exactUnique[0], action);

                return (null, McpToolResults.Error(
                    $"Multiple Classic Actions matched '{lookup}'. Specify the exact workflowId in id.",
                    details: new
                    {
                        resource = "classic_action",
                        action,
                        status = "ambiguous",
                        candidates = actionMatches.Select(m => new
                        {
                            workflowId = m.Id,
                            uniqueName = m.GetAttributeValue<string>("uniquename"),
                            name = m.GetAttributeValue<string>("name"),
                            primaryEntity = NormalizePrimaryEntity(m.GetAttributeValue<string>("primaryentity"))
                        }).ToArray()
                    }));
            }

            return ValidateWorkflowRecord(actionMatches[0], action);
        }

        private static (Entity? Process, CallToolResult? Error) ValidateWorkflowRecord(Entity row, string action)
        {
            var category = Option(row, "category");
            if (category != ClassicActionCategory)
            {
                return (null, McpToolResults.Error(
                    $"Process '{row.Id:D}' has category {category?.ToString() ?? "unknown"}. 'classic_action' requires category 3 (Action).",
                    details: new
                    {
                        resource = "classic_action",
                        action,
                        status = "invalid_category",
                        id = row.Id,
                        category
                    }));
            }

            if (Option(row, "type") != DefinitionType)
            {
                return (null, McpToolResults.Error(
                    $"Process '{row.Id:D}' must be a definition (type 1).",
                    "Use the definition workflowid for the selected Classic Action.",
                    new
                    {
                        resource = "classic_action",
                        action,
                        status = "invalid_type",
                        id = row.Id,
                        type = Option(row, "type")
                    }));
            }

            return (row, null);
        }

        private sealed record BlockingSdkStep(
            Guid StepId,
            string Name,
            int? StateCode,
            int? Stage,
            int? Mode,
            Guid? PluginTypeId);

        private static List<BlockingSdkStep> FindAttachedSdkSteps(
            IOrganizationService orgService,
            Guid? sdkMessageId,
            string? uniqueName)
        {
            var steps = new List<BlockingSdkStep>();
            if ((!sdkMessageId.HasValue || sdkMessageId.Value == Guid.Empty) && string.IsNullOrWhiteSpace(uniqueName))
                return steps;

            var query = new QueryExpression("sdkmessageprocessingstep")
            {
                ColumnSet = new ColumnSet("sdkmessageprocessingstepid", "name", "statecode", "stage", "mode", "plugintypeid"),
                TopCount = 50
            };

            if (sdkMessageId.HasValue && sdkMessageId.Value != Guid.Empty)
            {
                query.Criteria.AddCondition("sdkmessageid", ConditionOperator.Equal, sdkMessageId.Value);
            }
            else
            {
                var msgLink = query.AddLink("sdkmessage", "sdkmessageid", "sdkmessageid");
                msgLink.LinkCriteria.AddCondition("name", ConditionOperator.Equal, uniqueName);
            }

            var result = orgService.RetrieveMultiple(query);
            foreach (var row in result.Entities)
            {
                steps.Add(new BlockingSdkStep(
                    row.Id,
                    row.GetAttributeValue<string>("name") ?? row.Id.ToString("D"),
                    Option(row, "statecode"),
                    Option(row, "stage"),
                    Option(row, "mode"),
                    row.GetAttributeValue<EntityReference>("plugintypeid")?.Id));
            }

            return steps;
        }

        private sealed record BlockingSolutionLayer(int? Order, string SolutionName, bool IsActiveLayer);

        private static (List<BlockingSolutionLayer> BlockingLayers, List<string> Warnings) CheckBlockingSolutionLayers(
            IOrganizationService orgService,
            Guid workflowId,
            CancellationToken cancellationToken)
        {
            var blocking = new List<BlockingSolutionLayer>();
            var warnings = new List<string>();
            try
            {
                var rows = SolutionLayerInspector.ReadLayers(orgService, "Workflow", workflowId, cancellationToken, includeDetails: false);
                foreach (var row in rows)
                {
                    var described = SolutionLayerInspector.DescribeLayer(row);
                    if (!described.isActiveLayer && !string.IsNullOrWhiteSpace(described.solutionName))
                    {
                        blocking.Add(new BlockingSolutionLayer(described.order, described.solutionName, described.isActiveLayer));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                warnings.Add($"Could not read solution layers (msdyn_componentlayer): {ex.Message}");
            }

            return (blocking, warnings);
        }

        // ──────────────────────────────────────────────────────────────────
        // VALIDATE PAYLOAD EXTRACTION HELPERS
        // ──────────────────────────────────────────────────────────────────

        private sealed record ValidationIssue(string Code, string Message);

        private sealed record ClassicActionDefinitionSpec(
            string? UniqueName,
            string? DisplayName,
            string? PrimaryEntity,
            string? Binding,
            string? Xaml,
            List<ClassicActionParameter> InputParameters,
            List<ClassicActionParameter> OutputParameters);

        private static ClassicActionDefinitionSpec ExtractDefinitionSpec(
            string? id,
            string? name,
            string? entityName,
            McpPayload payload,
            out List<ValidationIssue> parseIssues)
        {
            parseIssues = [];
            JsonObject? defObj = null;

            if (payload.TryGetNode("definition", out var defNode) && defNode != null)
                defObj = CoerceToJsonObject(defNode, "definition", parseIssues);
            else if (payload.TryGetNode("definition_json", out var defJsonNode) && defJsonNode != null)
                defObj = CoerceToJsonObject(defJsonNode, "definition_json", parseIssues);

            var uniqueName = payload.GetNullableString("unique_name")?.Trim()
                ?? GetStringFromObject(defObj, "unique_name", "uniqueName")
                ?? (string.IsNullOrWhiteSpace(name) ? null : name.Trim());

            var displayName = payload.GetNullableString("display_name")?.Trim()
                ?? GetStringFromObject(defObj, "display_name", "displayName")
                ?? (string.IsNullOrWhiteSpace(name) ? uniqueName : name.Trim());

            var primary = !string.IsNullOrWhiteSpace(entityName)
                ? entityName.Trim()
                : GetStringFromObject(defObj, "primary_entity", "primaryEntity", "entity_name", "entityName");

            var binding = payload.GetNullableString("binding")?.Trim()
                ?? GetStringFromObject(defObj, "binding", "binding_type", "bindingType");

            var xaml = payload.GetNullableString("xaml")
                ?? GetStringFromObject(defObj, "xaml");

            var inputs = ParseParameterSpecList(
                payload.TryGetNode("input_parameters", out var inNode) && inNode != null
                    ? inNode
                    : GetNodeFromObject(defObj, "input_parameters", "inputParameters"),
                "input",
                "input_parameters",
                parseIssues);

            var outputs = ParseParameterSpecList(
                payload.TryGetNode("output_parameters", out var outNode) && outNode != null
                    ? outNode
                    : GetNodeFromObject(defObj, "output_parameters", "outputParameters"),
                "output",
                "output_parameters",
                parseIssues);

            return new ClassicActionDefinitionSpec(uniqueName, displayName, primary, binding, xaml, inputs, outputs);
        }

        private static JsonObject? CoerceToJsonObject(JsonNode node, string fieldName, List<ValidationIssue> issues)
        {
            if (node is JsonObject obj)
                return obj;
            if (node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
            {
                try
                {
                    if (JsonNode.Parse(s) is JsonObject parsed)
                        return parsed;
                }
                catch (JsonException ex)
                {
                    issues.Add(new ValidationIssue("invalid_definition_json", $"payload.{fieldName} is not valid JSON: {ex.Message}"));
                    return null;
                }
            }
            issues.Add(new ValidationIssue("invalid_definition_json", $"payload.{fieldName} must be a JSON object."));
            return null;
        }

        private static List<ClassicActionParameter> ParseParameterSpecList(
            JsonNode? node,
            string direction,
            string fieldName,
            List<ValidationIssue> issues)
        {
            var result = new List<ClassicActionParameter>();
            if (node == null)
                return result;

            JsonArray? arr = node as JsonArray;
            if (arr == null && node is JsonValue sv && sv.TryGetValue<string>(out var raw) && !string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    arr = JsonNode.Parse(raw) as JsonArray;
                }
                catch (JsonException ex)
                {
                    issues.Add(new ValidationIssue("invalid_parameters", $"payload.{fieldName} is not valid JSON array: {ex.Message}"));
                    return result;
                }
            }

            if (arr == null)
            {
                issues.Add(new ValidationIssue("invalid_parameters", $"payload.{fieldName} must be a JSON array of parameter objects."));
                return result;
            }

            for (var i = 0; i < arr.Count; i++)
            {
                if (arr[i] is not JsonObject item)
                {
                    issues.Add(new ValidationIssue("invalid_parameters", $"payload.{fieldName}[{i}] must be a JSON object."));
                    continue;
                }

                var paramName = GetStringFromObject(item, "name", "unique_name", "uniqueName") ?? "";
                var paramType = GetStringFromObject(item, "type", "data_type", "dataType") ?? "";
                var paramEntity = GetStringFromObject(item, "entity_name", "entityName", "target_entity");
                var paramDesc = GetStringFromObject(item, "description");
                var reqNode = GetNodeFromObject(item, "required", "is_required", "isRequired");
                var required = reqNode is JsonValue rv && rv.TryGetValue<bool>(out var b) && b;

                result.Add(new ClassicActionParameter(paramName, paramType, direction, required, paramEntity, paramDesc));
            }

            return result;
        }

        private static void ValidateParameterList(
            string fieldName,
            List<ClassicActionParameter> parameters,
            List<ValidationIssue> errors,
            List<string> warnings)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < parameters.Count; i++)
            {
                var p = parameters[i];
                if (string.IsNullOrWhiteSpace(p.Name))
                {
                    errors.Add(new ValidationIssue("invalid_parameter_name", $"{fieldName}[{i}] is missing a parameter name."));
                }
                else
                {
                    if (!ParameterNamePattern.IsMatch(p.Name))
                        errors.Add(new ValidationIssue("invalid_parameter_name", $"{fieldName}[{i}] name '{p.Name}' is not a valid identifier."));
                    if (!seen.Add(p.Name))
                        errors.Add(new ValidationIssue("duplicate_parameter_name", $"{fieldName} contains duplicate parameter name '{p.Name}'."));
                }

                if (string.IsNullOrWhiteSpace(p.Type) || !CanonicalParameterTypes.TryGetValue(p.Type.Trim(), out var canonical))
                {
                    errors.Add(new ValidationIssue("invalid_parameter_type",
                        $"{fieldName}[{i}] ('{p.Name}') has unsupported type '{p.Type}'. Supported types: boolean, datetime, decimal, entity, entitycollection, entityreference, float, integer, money, picklist, string, stringarray."));
                }
                else
                {
                    parameters[i] = p with { Type = canonical };
                    if (canonical is "entityreference" or "entity" && string.IsNullOrWhiteSpace(p.EntityName))
                        warnings.Add($"{fieldName}[{i}] ('{p.Name}') has type '{canonical}' without entity_name; Dataverse requires an entity binding for Entity/EntityReference arguments.");
                }
            }
        }

        private static JsonNode? GetNodeFromObject(JsonObject? obj, params string[] keys)
        {
            if (obj == null) return null;
            foreach (var key in keys)
            {
                foreach (var kvp in obj)
                {
                    if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
                        return kvp.Value;
                }
            }
            return null;
        }

        private static string? GetStringFromObject(JsonObject? obj, params string[] keys)
        {
            var node = GetNodeFromObject(obj, keys);
            if (node is JsonValue v && v.TryGetValue<string>(out var s))
                return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            return null;
        }

        private static int? Option(Entity row, string attribute) =>
            row.GetAttributeValue<OptionSetValue>(attribute)?.Value;

        private static string NormalizePrimaryEntity(string? primaryEntity)
        {
            if (string.IsNullOrWhiteSpace(primaryEntity))
                return "none";
            var trimmed = primaryEntity.Trim().ToLowerInvariant();
            return trimmed == "global" ? "none" : trimmed;
        }

        private static bool IsGlobalPrimaryEntity(string? primaryEntity) =>
            string.IsNullOrWhiteSpace(primaryEntity) ||
            string.Equals(primaryEntity.Trim(), "none", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(primaryEntity.Trim(), "global", StringComparison.OrdinalIgnoreCase);

        private static string? StateName(int? state) => state switch
        {
            DraftState => "draft",
            ActivatedState => "active",
            SuspendedState => "suspended",
            _ => null
        };
    }
}
