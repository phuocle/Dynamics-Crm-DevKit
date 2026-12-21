#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow
{
    /// <summary>
    /// Handles validate, create, and update operations for Dataverse Business Rules
    /// (workflow category=2, type=1) authored from structured JSON definitions.
    /// </summary>
    internal static class BusinessRuleAuthoring
    {
        private const int BusinessRuleCategory = 2;
        private const int DefinitionType = 1;
        private const int ActivationType = 2;
        private const int DraftState = 0;
        private const int ActiveState = 1;
        private const int WorkflowComponentType = 29;

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string action,
            string? entityNameInput,
            string? nameInput,
            string? solutionNameInput,
            Guid? existingId,
            McpPayload payload,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            payload.TryGetNode("definition", out var definitionNode);
            if (definitionNode == null)
                payload.TryGetNode("definition_json", out definitionNode);
            if (definitionNode == null)
                return McpToolResults.Error(
                    $"payload.definition (or payload.definition_json) is required for business_rule '{action}'.",
                    "Read docs://server_logic_guide (section: business_rule_authoring) for the JSON schema.");

            var includeXaml = payload.GetBool("include_xaml", false);
            var activateParam = payload.GetNullableBool("activate");
            var expectedVersion = payload.GetNullableString("expected_version");

            var parsed = BusinessRuleDefinition.Parse(definitionNode, out var parseErrors);

            return action switch
            {
                "validate" => Validate(connection, entityNameInput, nameInput, parsed, parseErrors, includeXaml, cancellationToken),
                "create" => Create(connection, entityNameInput, nameInput, solutionNameInput, parsed, parseErrors, activateParam ?? true, includeXaml, cancellationToken),
                "update" => await UpdateAsync(connection, existingId, entityNameInput, nameInput, solutionNameInput, parsed, parseErrors, activateParam, expectedVersion, includeXaml, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                _ => McpToolResults.Error($"Unsupported business_rule authoring action '{action}'.")
            };
        }

        private static CallToolResult Validate(
            ConnectionBundle connection,
            string? entityNameInput,
            string? nameInput,
            BusinessRuleDefinition definition,
            List<BusinessRuleValidationIssue> parseErrors,
            bool includeXaml,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(entityNameInput))
                return McpToolResults.Error("entity_name is required for business_rule 'validate'.");

            var entityRes = DisplayNameFirstResolver.ResolveEntity(connection.OrgService, entityNameInput.Trim(), "manage_logic(resource='business_rule', action='validate')");
            if (!entityRes.IsSuccess)
                return McpToolResults.Error(entityRes.Error.Split("\r\n")[0]);
            var logicalEntity = entityRes.Value.LogicalName;

            var provider = new DataverseBusinessRuleMetadataProvider(connection.OrgService);
            var validation = BusinessRuleValidator.Validate(definition, logicalEntity, provider, nameInput, parseErrors: parseErrors);
            if (!validation.IsValid)
                return ValidationErrorResult("validate", logicalEntity, validation);

            var rule = validation.Rule!;
            var previewId = Guid.NewGuid();
            var xaml = BusinessRuleXamlCompiler.Compile(rule, previewId);
            var decompiled = DecompilePreview(xaml, connection.OrgService);

            if (decompiled.XamlParseStatus != "complete")
            {
                return McpToolResults.Error(
                    $"Generated XAML failed internal round-trip verification (xamlParseStatus='{decompiled.XamlParseStatus}').",
                    details: new
                    {
                        resource = "business_rule",
                        action = "validate",
                        valid = false,
                        entityName = logicalEntity,
                        name = rule.Name,
                        xamlParseStatus = decompiled.XamlParseStatus,
                        parseIssues = decompiled.ParseIssues
                    });
            }

            return McpToolResults.Success(
                $"Business rule '{rule.Name}' on '{logicalEntity}' is valid (scope: {ScopeLabel(rule.Scope)}, {validation.Warnings.Count} warning(s)).",
                new
                {
                    resource = "business_rule",
                    action = "validate",
                    valid = true,
                    entityName = logicalEntity,
                    name = rule.Name,
                    description = rule.Description,
                    scope = ScopeLabel(rule.Scope),
                    processTriggerScope = rule.ProcessTriggerScope,
                    formId = rule.FormId,
                    formName = rule.FormName,
                    ruleText = decompiled.RuleText,
                    xamlParseStatus = decompiled.XamlParseStatus,
                    xamlLength = xaml.Length,
                    xaml = includeXaml ? xaml : null,
                    warnings = validation.Warnings.Count > 0 ? validation.Warnings : null
                });
        }

        private static CallToolResult Create(
            ConnectionBundle connection,
            string? entityNameInput,
            string? nameInput,
            string? solutionNameInput,
            BusinessRuleDefinition definition,
            List<BusinessRuleValidationIssue> parseErrors,
            bool activate,
            bool includeXaml,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(entityNameInput))
                return McpToolResults.Error("entity_name is required for business_rule 'create'.");

            var orgService = connection.OrgService;
            var entityRes = DisplayNameFirstResolver.ResolveEntity(orgService, entityNameInput.Trim(), "manage_logic(resource='business_rule', action='create')");
            if (!entityRes.IsSuccess)
                return McpToolResults.Error(entityRes.Error.Split("\r\n")[0]);
            var logicalEntity = entityRes.Value.LogicalName;

            string? solutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(solutionNameInput))
            {
                var solRes = SolutionResolverHelper.Resolve(orgService, solutionNameInput, requireUnmanaged: true);
                if (!solRes.IsSuccess)
                    return McpToolResults.Error(solRes.Error);
                solutionUniqueName = solRes.UniqueName;
            }

            var provider = new DataverseBusinessRuleMetadataProvider(orgService);
            var validation = BusinessRuleValidator.Validate(definition, logicalEntity, provider, nameInput, parseErrors: parseErrors);
            if (!validation.IsValid)
                return ValidationErrorResult("create", logicalEntity, validation);

            var rule = validation.Rule!;
            var workflowId = Guid.NewGuid();
            var xaml = BusinessRuleXamlCompiler.Compile(rule, workflowId);
            var decompiled = DecompilePreview(xaml, orgService);
            if (decompiled.XamlParseStatus != "complete")
                return McpToolResults.Error($"Generated XAML failed internal round-trip verification (xamlParseStatus='{decompiled.XamlParseStatus}').");

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would CREATE business_rule '{rule.Name}' on '{logicalEntity}' (scope: {ScopeLabel(rule.Scope)}, activate: {activate}).",
                    new
                    {
                        resource = "business_rule",
                        action = "create",
                        status = "not_executed",
                        entityName = logicalEntity,
                        name = rule.Name,
                        scope = ScopeLabel(rule.Scope),
                        formId = rule.FormId,
                        formName = rule.FormName,
                        activate,
                        solutionUniqueName,
                        ruleText = decompiled.RuleText,
                        xamlLength = xaml.Length,
                        xaml = includeXaml ? xaml : null,
                        warnings = validation.Warnings.Count > 0 ? validation.Warnings : null
                    });
            }

            var entity = new Entity("workflow", workflowId)
            {
                ["name"] = rule.Name,
                ["category"] = new OptionSetValue(BusinessRuleCategory),
                ["type"] = new OptionSetValue(DefinitionType),
                ["mode"] = new OptionSetValue(1),
                ["scope"] = new OptionSetValue(4),
                ["processtriggerscope"] = new OptionSetValue(rule.ProcessTriggerScope),
                ["businessprocesstype"] = new OptionSetValue(0),
                ["primaryentity"] = logicalEntity,
                ["runas"] = new OptionSetValue(1),
                ["istransacted"] = true,
                ["ondemand"] = false,
                ["subprocess"] = false,
                ["triggeroncreate"] = false,
                ["triggerondelete"] = false,
                ["asyncautodelete"] = false,
                ["syncworkflowlogonfailure"] = false,
                ["xaml"] = xaml
            };
            if (!string.IsNullOrWhiteSpace(rule.Description))
                entity["description"] = rule.Description;
            if (rule.FormId.HasValue)
                entity["processtriggerformid"] = rule.FormId.Value;

            Guid createdId;
            try
            {
                createdId = DataverseMutationExecutor.Create(connection.Context, orgService, entity);
                if (createdId == Guid.Empty) createdId = workflowId;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Failed to create business rule '{rule.Name}' on '{logicalEntity}': {ex.Message}");
            }

            SolutionComponentCreateResult? solutionResult = null;
            if (!string.IsNullOrWhiteSpace(solutionUniqueName))
            {
                solutionResult = SolutionComponentCreateHelper.AddExistingComponent(
                    connection.Context, orgService, createdId, WorkflowComponentType, solutionUniqueName);
            }

            VerificationSnapshot? verification = null;
            if (activate)
            {
                try
                {
                    DataverseMutationExecutor.Execute(connection.Context, orgService, new UpdateRequest
                    {
                        Target = new Entity("workflow", createdId)
                        {
                            ["statecode"] = new OptionSetValue(ActiveState),
                            ["statuscode"] = new OptionSetValue(2)
                        }
                    });
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var rolledBack = TryDeleteDraft(connection.Context, orgService, createdId);
                    var rollbackNote = rolledBack
                        ? "Draft definition was rolled back (deleted)."
                        : $"Draft definition '{createdId:D}' could not be deleted automatically.";
                    return McpToolResults.Error(
                        $"Created business rule '{rule.Name}' but activation failed: {ex.Message}. {rollbackNote}",
                        "If Dataverse reported a cyclical reference, use disjoint columns or change scope to 'all_forms' or 'form'.",
                        new
                        {
                            resource = "business_rule",
                            action = "create",
                            status = "activation_failed",
                            id = createdId,
                            rolledBack,
                            entityName = logicalEntity,
                            name = rule.Name,
                            warnings = validation.Warnings.Count > 0 ? validation.Warnings : null
                        });
                }

                verification = VerifyActivatedState(orgService, createdId, rule.Scope);
            }

            return McpToolResults.Success(
                $"Created business rule '{rule.Name}' ({createdId:D}) on '{logicalEntity}' in {(activate ? "active" : "draft")} state.",
                new
                {
                    resource = "business_rule",
                    action = "create",
                    status = activate ? "created_and_activated" : "created_draft",
                    id = createdId,
                    name = rule.Name,
                    entityName = logicalEntity,
                    scope = ScopeLabel(rule.Scope),
                    processTriggerScope = rule.ProcessTriggerScope,
                    formId = rule.FormId,
                    formName = rule.FormName,
                    state = activate ? "active" : "draft",
                    ruleText = decompiled.RuleText,
                    xamlParseStatus = decompiled.XamlParseStatus,
                    xamlLength = xaml.Length,
                    xaml = includeXaml ? xaml : null,
                    clientDataCompiled = verification?.ClientDataCompiled,
                    processTriggerCount = verification?.ProcessTriggerCount,
                    activationId = verification?.ActivationId,
                    solutionUniqueName = solutionResult?.SolutionUniqueName,
                    isAddedToSolution = solutionResult?.IsAddToSolution,
                    addToSolutionWarning = solutionResult?.AddToSolutionWarning,
                    warnings = validation.Warnings.Count > 0 ? validation.Warnings : null,
                    env = connection.EnvFolderName
                });
        }

        private static async Task<CallToolResult> UpdateAsync(
            ConnectionBundle connection,
            Guid? existingId,
            string? entityNameInput,
            string? nameInput,
            string? solutionNameInput,
            BusinessRuleDefinition definition,
            List<BusinessRuleValidationIssue> parseErrors,
            bool? activateParam,
            string? expectedVersion,
            bool includeXaml,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!existingId.HasValue || existingId.Value == Guid.Empty)
                return McpToolResults.Error("id (business rule definition GUID) is required for business_rule 'update'.");

            var id = existingId.Value;
            var orgService = connection.OrgService;

            Entity existing;
            try
            {
                existing = orgService.Retrieve("workflow", id, new ColumnSet(
                    "name", "uniquename", "category", "type", "ismanaged", "primaryentity",
                    "description", "statecode", "statuscode", "processtriggerscope",
                    "processtriggerformid", "xaml", "clientdata", "versionnumber", "modifiedon"));
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return McpToolResults.Error($"Business rule '{id:D}' was not found.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Could not retrieve business rule '{id:D}': {ex.Message}");
            }

            var category = existing.GetAttributeValue<OptionSetValue>("category")?.Value;
            if (category != BusinessRuleCategory)
                return McpToolResults.Error($"Process '{id:D}' has category {category?.ToString() ?? "unknown"}. 'business_rule' requires category {BusinessRuleCategory}.");

            if (existing.GetAttributeValue<OptionSetValue>("type")?.Value != DefinitionType)
                return McpToolResults.Error($"Process '{id:D}' must be a definition (type 1).", "Use the definition workflowid, not an activation record.");

            if (existing.GetAttributeValue<bool?>("ismanaged") != false)
                return McpToolResults.Error($"Business rule '{id:D}' is managed (or ismanaged could not be verified as unmanaged) and cannot be updated.");

            var existingEntity = existing.GetAttributeValue<string>("primaryentity") ?? "";
            if (!string.IsNullOrWhiteSpace(entityNameInput))
            {
                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, entityNameInput.Trim(), "manage_logic(resource='business_rule', action='update')");
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error.Split("\r\n")[0]);
                if (!string.Equals(resolved.Value.LogicalName, existingEntity, StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error($"Business rule '{id:D}' belongs to table '{existingEntity}', not '{resolved.Value.LogicalName}'.");
            }

            var currentVersion = existing.RowVersion ?? existing.GetAttributeValue<long?>("versionnumber")?.ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(expectedVersion) &&
                !string.Equals(expectedVersion.Trim(), currentVersion, StringComparison.Ordinal))
            {
                return McpToolResults.Error(
                    $"Concurrency mismatch on business rule '{id:D}': expected version '{expectedVersion.Trim()}', actual '{currentVersion ?? "unknown"}'.",
                    "Re-read the business rule before retrying update.");
            }

            string? solutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(solutionNameInput))
            {
                var solRes = SolutionResolverHelper.Resolve(orgService, solutionNameInput, requireUnmanaged: true);
                if (!solRes.IsSuccess)
                    return McpToolResults.Error(solRes.Error);
                solutionUniqueName = solRes.UniqueName;
            }

            var existingName = existing.GetAttributeValue<string>("name") ?? id.ToString("D");
            var effectiveNameOverride = !string.IsNullOrWhiteSpace(nameInput)
                ? nameInput
                : (string.IsNullOrWhiteSpace(definition.Name) ? existingName : null);

            var provider = new DataverseBusinessRuleMetadataProvider(orgService);
            var validation = BusinessRuleValidator.Validate(definition, existingEntity, provider, effectiveNameOverride, excludeWorkflowId: id, parseErrors: parseErrors);
            if (!validation.IsValid)
                return ValidationErrorResult("update", existingEntity, validation);

            var rule = validation.Rule!;
            var newXaml = BusinessRuleXamlCompiler.Compile(rule, id);
            var decompiledNew = DecompilePreview(newXaml, orgService);
            if (decompiledNew.XamlParseStatus != "complete")
                return McpToolResults.Error($"Generated XAML failed internal round-trip verification (xamlParseStatus='{decompiledNew.XamlParseStatus}').");

            var previousXaml = existing.GetAttributeValue<string>("xaml") ?? "";
            var previousDecompiled = string.IsNullOrWhiteSpace(previousXaml) ? null : DecompilePreview(previousXaml, orgService);
            var previousState = existing.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? DraftState;
            var wasActive = previousState == ActiveState;
            var shouldReactivate = activateParam ?? wasActive;

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would UPDATE business_rule '{rule.Name}' ({id:D}) on '{existingEntity}' (wasActive: {wasActive}, willReactivate: {shouldReactivate}).",
                    new
                    {
                        resource = "business_rule",
                        action = "update",
                        status = "not_executed",
                        id,
                        name = rule.Name,
                        entityName = existingEntity,
                        scope = ScopeLabel(rule.Scope),
                        formId = rule.FormId,
                        formName = rule.FormName,
                        wasActive,
                        willReactivate = shouldReactivate,
                        currentVersion,
                        previousRuleText = previousDecompiled?.RuleText,
                        ruleText = decompiledNew.RuleText,
                        xamlLength = newXaml.Length,
                        xaml = includeXaml ? newXaml : null,
                        warnings = validation.Warnings.Count > 0 ? validation.Warnings : null
                    });
            }

            // Fail-closed backup before mutating
            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                workspace,
                connection.EnvFolderName,
                McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost),
                tool: "manage_logic",
                resource: "business_rule",
                action: "update",
                objectId: id,
                objectName: existingName,
                undoSupported: false,
                suffixWithExt: "update.business_rule.json",
                data: new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    workflowId = id,
                    name = existingName,
                    primaryEntity = existingEntity,
                    description = existing.GetAttributeValue<string>("description"),
                    stateCode = previousState,
                    statusCode = existing.GetAttributeValue<OptionSetValue>("statuscode")?.Value,
                    processTriggerScope = existing.GetAttributeValue<OptionSetValue>("processtriggerscope")?.Value,
                    processTriggerFormId = existing.GetAttributeValue<Guid?>("processtriggerformid"),
                    versionNumber = currentVersion,
                    xaml = previousXaml,
                    clientData = existing.GetAttributeValue<string>("clientdata")
                });

            var deactivatedForEdit = false;
            try
            {
                if (wasActive)
                {
                    var deactivateTarget = new Entity("workflow", id)
                    {
                        ["statecode"] = new OptionSetValue(DraftState),
                        ["statuscode"] = new OptionSetValue(1)
                    };
                    var deactivateReq = new UpdateRequest { Target = deactivateTarget };
                    if (!string.IsNullOrWhiteSpace(currentVersion))
                    {
                        deactivateTarget.RowVersion = currentVersion;
                        deactivateReq.ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches;
                    }
                    DataverseMutationExecutor.Execute(connection.Context, orgService, deactivateReq);
                    deactivatedForEdit = true;
                }

                var updateEntity = new Entity("workflow", id)
                {
                    ["name"] = rule.Name,
                    ["description"] = rule.Description ?? "",
                    ["processtriggerscope"] = new OptionSetValue(rule.ProcessTriggerScope),
                    ["processtriggerformid"] = rule.FormId.HasValue ? rule.FormId.Value : null,
                    ["xaml"] = newXaml
                };
                DataverseMutationExecutor.Update(connection.Context, orgService, updateEntity);

                if (!string.IsNullOrWhiteSpace(solutionUniqueName))
                {
                    SolutionComponentCreateHelper.AddExistingComponent(
                        connection.Context, orgService, id, WorkflowComponentType, solutionUniqueName);
                }

                VerificationSnapshot? verification = null;
                if (shouldReactivate)
                {
                    DataverseMutationExecutor.Execute(connection.Context, orgService, new UpdateRequest
                    {
                        Target = new Entity("workflow", id)
                        {
                            ["statecode"] = new OptionSetValue(ActiveState),
                            ["statuscode"] = new OptionSetValue(2)
                        }
                    });
                    verification = VerifyActivatedState(orgService, id, rule.Scope);
                }

                return McpToolResults.Success(
                    $"Updated business rule '{rule.Name}' ({id:D}) on '{existingEntity}' (state: {(shouldReactivate ? "active" : "draft")}).",
                    new
                    {
                        resource = "business_rule",
                        action = "update",
                        status = shouldReactivate ? "updated_and_activated" : "updated_draft",
                        id,
                        name = rule.Name,
                        entityName = existingEntity,
                        scope = ScopeLabel(rule.Scope),
                        processTriggerScope = rule.ProcessTriggerScope,
                        formId = rule.FormId,
                        formName = rule.FormName,
                        previousState = wasActive ? "active" : "draft",
                        state = shouldReactivate ? "active" : "draft",
                        ruleText = decompiledNew.RuleText,
                        xamlParseStatus = decompiledNew.XamlParseStatus,
                        xamlLength = newXaml.Length,
                        xaml = includeXaml ? newXaml : null,
                        clientDataCompiled = verification?.ClientDataCompiled,
                        processTriggerCount = verification?.ProcessTriggerCount,
                        activationId = verification?.ActivationId,
                        backupPath,
                        warnings = validation.Warnings.Count > 0 ? validation.Warnings : null,
                        env = connection.EnvFolderName
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var restored = TryRestorePrevious(connection.Context, orgService, id, existing, wasActive && deactivatedForEdit);
                var restoreNote = restored
                    ? "Previous XAML and state were restored."
                    : $"Could not automatically restore previous state; inspect backup at '{backupPath}'.";
                return McpToolResults.Error(
                    $"Failed to update business rule '{id:D}': {ex.Message}. {restoreNote}",
                    details: new
                    {
                        resource = "business_rule",
                        action = "update",
                        status = "update_failed",
                        id,
                        restored,
                        backupPath,
                        warnings = validation.Warnings.Count > 0 ? validation.Warnings : null
                    });
            }
        }

        private static CallToolResult ValidationErrorResult(string action, string entityName, BusinessRuleValidationResult validation)
        {
            var first = validation.Errors[0];
            var summary = $"Business rule validation failed with {validation.Errors.Count} error(s): [{first.Code}] {first.Path}: {first.Message}";
            var hint = first.Suggestion ?? "Fix the validation errors in payload.definition and retry.";
            return McpToolResults.Error(summary, hint, new
            {
                resource = "business_rule",
                action,
                valid = false,
                entityName,
                errors = validation.Errors,
                warnings = validation.Warnings.Count > 0 ? validation.Warnings : null
            });
        }

        private static BusinessRuleDetailEntry DecompilePreview(string xaml, IOrganizationService? orgService)
        {
            var entry = new BusinessRuleDetailEntry();
            BusinessRuleXamlDecompiler.Decompile(xaml, entry, orgService);
            entry.RuleText = BusinessRuleTextRenderer.Render(entry.Steps);
            return entry;
        }

        private sealed record VerificationSnapshot(bool ClientDataCompiled, int ProcessTriggerCount, Guid? ActivationId);

        private static VerificationSnapshot VerifyActivatedState(IOrganizationService orgService, Guid workflowId, BusinessRuleScopeKind scope)
        {
            var clientDataCompiled = false;
            var triggerCount = 0;
            Guid? activationId = null;

            try
            {
                var after = orgService.Retrieve("workflow", workflowId, new ColumnSet("clientdata", "statecode", "statuscode"));
                var clientData = after.GetAttributeValue<string>("clientdata") ?? "";
                clientDataCompiled = clientData.Contains($"pbl_{workflowId:N}", StringComparison.OrdinalIgnoreCase);
            }
            catch { }

            try
            {
                var triggerQuery = new QueryExpression("processtrigger")
                {
                    ColumnSet = new ColumnSet("processtriggerid"),
                    TopCount = 100
                };
                triggerQuery.Criteria.AddCondition("processid", ConditionOperator.Equal, workflowId);
                triggerCount = orgService.RetrieveMultiple(triggerQuery).Entities.Count;
            }
            catch { }

            if (scope == BusinessRuleScopeKind.Entity)
            {
                try
                {
                    var actQuery = new QueryExpression("workflow")
                    {
                        ColumnSet = new ColumnSet("workflowid"),
                        TopCount = 1
                    };
                    actQuery.Criteria.AddCondition("parentworkflowid", ConditionOperator.Equal, workflowId);
                    actQuery.Criteria.AddCondition("type", ConditionOperator.Equal, ActivationType);
                    var actRows = orgService.RetrieveMultiple(actQuery).Entities;
                    if (actRows.Count > 0) activationId = actRows[0].Id;
                }
                catch { }
            }

            return new VerificationSnapshot(clientDataCompiled, triggerCount, activationId);
        }

        private static bool TryDeleteDraft(McpExecutionContext context, IOrganizationService orgService, Guid id)
        {
            try
            {
                DataverseMutationExecutor.Delete(context, orgService, "workflow", id);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryRestorePrevious(McpExecutionContext context, IOrganizationService orgService, Guid id, Entity previous, bool reactivate)
        {
            try
            {
                var restoreEntity = new Entity("workflow", id)
                {
                    ["name"] = previous.GetAttributeValue<string>("name"),
                    ["description"] = previous.GetAttributeValue<string>("description") ?? "",
                    ["processtriggerscope"] = previous.GetAttributeValue<OptionSetValue>("processtriggerscope"),
                    ["processtriggerformid"] = previous.GetAttributeValue<Guid?>("processtriggerformid"),
                    ["xaml"] = previous.GetAttributeValue<string>("xaml")
                };
                DataverseMutationExecutor.Update(context, orgService, restoreEntity);

                if (reactivate)
                {
                    DataverseMutationExecutor.Execute(context, orgService, new UpdateRequest
                    {
                        Target = new Entity("workflow", id)
                        {
                            ["statecode"] = new OptionSetValue(ActiveState),
                            ["statuscode"] = new OptionSetValue(2)
                        }
                    });
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string ScopeLabel(BusinessRuleScopeKind scope) => scope switch
        {
            BusinessRuleScopeKind.Entity => "entity",
            BusinessRuleScopeKind.AllForms => "all_forms",
            BusinessRuleScopeKind.Form => "form",
            _ => "entity"
        };
    }
}
