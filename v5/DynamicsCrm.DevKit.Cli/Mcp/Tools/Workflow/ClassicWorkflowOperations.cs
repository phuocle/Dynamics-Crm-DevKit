#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow
{
    /// <summary>
    /// Handles classic Dataverse workflow (category=0) authoring (validate, create, update in Draft)
    /// and on-demand execution (execute_workflow on Activated workflows).
    /// </summary>
    internal static class ClassicWorkflowOperations
    {
        private const int ClassicWorkflowCategory = 0;
        private const int DefinitionType = 1;
        private const int TemplateType = 3;
        private const int DraftState = 0;
        private const int ActivatedState = 1;
        private const int SuspendedState = 2;
        private const int DraftStatus = 1;
        private const int WorkflowComponentType = 29;
        private const int BackgroundMode = 0;
        private const int RealTimeMode = 1;
        private const int OrganizationScope = 4;
        private const int OwnerRunAs = 0;
        private const int CallingUserRunAs = 1;

        private const string WfActivitiesNamespace = "http://schemas.microsoft.com/netfx/2009/xaml/activities";
        private const string DataverseWorkflowActivitiesPrefix = "clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities";
        private const string DataverseQueryNamespacePrefix = "clr-namespace:Microsoft.Xrm.Sdk.Query";
        private static readonly HashSet<string> AllowedConditionBranchPropertyKeys = new(StringComparer.Ordinal)
        {
            "Then",
            "Condition"
        };

        public static readonly string[] AuthoringKeys =
        [
            "xaml",
            "template_id",
            "mode",
            "scope",
            "ondemand",
            "description",
            "expected_version",
            "triggeroncreate",
            "triggerondelete",
            "triggeronupdateattributelist",
            "subprocess",
            "runas",
            "asyncautodelete",
            "syncworkflowlogonfailure"
        ];

        public static readonly string[] ExecuteKeys =
        [
            "record_id"
        ];

        private static readonly ColumnSet WorkflowReadColumns = new(
            "name", "category", "type", "ismanaged", "primaryentity",
            "statecode", "statuscode", "mode", "scope", "ondemand",
            "subprocess", "triggeroncreate", "triggerondelete", "triggeronupdateattributelist",
            "runas", "asyncautodelete", "syncworkflowlogonfailure",
            "description", "versionnumber", "xaml");

        private static readonly ColumnSet WorkflowExecuteColumns = new(
            "name", "category", "type", "ismanaged", "primaryentity",
            "statecode", "statuscode", "mode", "scope", "ondemand");

        internal static Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? id,
            string? name,
            string? entityName,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(conn);
            ArgumentNullException.ThrowIfNull(payload);

            var normalizedAction = action?.Trim().ToLowerInvariant() ?? "";
            var result = normalizedAction switch
            {
                "validate" => Validate(conn, id, name, entityName, payload, cancellationToken),
                "create" => Create(conn, id, name, entityName, solutionName, payload, cancellationToken),
                "update" => Update(conn, id, name, entityName, solutionName, payload, cancellationToken),
                "execute_workflow" => ExecuteWorkflow(conn, id, entityName, payload, cancellationToken),
                _ => McpToolResults.Error(
                    $"Unsupported classic workflow action '{action}'.",
                    "Valid classic workflow actions: 'validate', 'create', 'update', 'execute_workflow'.")
            };
            return Task.FromResult(result);
        }

        // ─────────────────────────────────────────────────────────────────────
        // L375.1 — validate
        // ─────────────────────────────────────────────────────────────────────

        private static CallToolResult Validate(
            ConnectionBundle conn,
            string? id,
            string? name,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var orgService = conn.OrgService;

            var xaml = payload.GetNullableString("xaml");
            var templateIdRaw = payload.GetNullableString("template_id");
            var expectedVersion = payload.GetNullableString("expected_version");
            var modeRaw = payload.GetNullableString("mode");
            var scopeRaw = payload.GetNullableString("scope");
            var onDemand = payload.GetNullableBool("ondemand");

            var hasId = !string.IsNullOrWhiteSpace(id);
            var hasTemplate = !string.IsNullOrWhiteSpace(templateIdRaw);
            var hasXaml = !string.IsNullOrWhiteSpace(xaml);

            if (!hasId && !hasTemplate && !hasXaml)
                return McpToolResults.Error(
                    "workflow 'validate' requires payload.xaml, payload.template_id, or id.",
                    "Pass payload.xaml (exported WF4 XAML) with entity_name, payload.template_id, or id of an existing Draft classic workflow.");

            if (hasTemplate && hasId)
                return McpToolResults.Error("Cannot combine id with payload.template_id on workflow 'validate'.");

            if (hasTemplate && hasXaml)
                return McpToolResults.Error("Cannot combine payload.template_id with payload.xaml on workflow 'validate'.");

            if (!TryParseMode(modeRaw, out var parsedMode, out var modeError))
                return McpToolResults.Error(modeError!);

            if (!TryParseScope(scopeRaw, out var parsedScope, out var scopeError))
                return McpToolResults.Error(scopeError!);

            if (!TryParseTriggerOptions(payload, out var triggerOptions, out var triggerError))
                return McpToolResults.Error(triggerError!);

            // Path A: validate against an existing Draft classic workflow (update preview)
            if (hasId)
            {
                if (!Guid.TryParse(id!.Trim(), out var workflowId) || workflowId == Guid.Empty)
                    return McpToolResults.Error("id must be a non-empty classic workflow GUID.");

                var loadResult = LoadWorkflow(orgService, workflowId, WorkflowReadColumns, "workflow");
                if (loadResult.Error != null) return loadResult.Error;
                var existing = loadResult.Entity!;

                var guardError = ValidateExistingDraftWorkflow(existing, workflowId, "validate");
                if (guardError != null) return guardError;

                var existingEntity = existing.GetAttributeValue<string>("primaryentity") ?? "";
                if (!string.IsNullOrWhiteSpace(entityName))
                {
                    var matchError = VerifyEntityMatchesExisting(orgService, entityName, existingEntity, workflowId, "validate");
                    if (matchError != null) return matchError;
                }

                var currentVersion = GetRowVersion(existing);
                if (!string.IsNullOrWhiteSpace(expectedVersion) &&
                    !string.Equals(expectedVersion.Trim(), currentVersion, StringComparison.Ordinal))
                {
                    return McpToolResults.Error(
                        $"Version mismatch on classic workflow '{workflowId:D}': expected '{expectedVersion.Trim()}', actual '{currentVersion ?? "unknown"}'.",
                        "Re-read the workflow definition before updating.",
                        new
                        {
                            resource = "workflow",
                            action = "validate",
                            valid = false,
                            status = "version_mismatch",
                            id = workflowId,
                            expectedVersion = expectedVersion.Trim(),
                            actualVersion = currentVersion
                        });
                }

                XamlValidationResult? xamlCheck = null;
                if (hasXaml)
                {
                    xamlCheck = ValidateClassicWorkflowXaml(xaml, existingEntity);
                    if (!xamlCheck.IsValid)
                        return BuildXamlError("validate", existingEntity, workflowId, xamlCheck);
                }

                var existingName = existing.GetAttributeValue<string>("name") ?? workflowId.ToString("D");
                return McpToolResults.Success(
                    $"Classic workflow '{existingName}' ({workflowId:D}) on '{existingEntity}' is valid for Draft update.",
                    new
                    {
                        resource = "workflow",
                        action = "validate",
                        valid = true,
                        validationMode = "update_draft",
                        id = workflowId,
                        name = !string.IsNullOrWhiteSpace(name) ? name.Trim() : existingName,
                        entityName = existingEntity,
                        state = "draft",
                        currentVersion,
                        workflowMode = parsedMode.HasValue ? ModeLabel(parsedMode) : ModeLabel(Option(existing, "mode")),
                        scope = parsedScope.HasValue ? ScopeLabel(parsedScope) : ScopeLabel(Option(existing, "scope")),
                        onDemand = onDemand ?? existing.GetAttributeValue<bool?>("ondemand"),
                        triggerOnCreate = triggerOptions.TriggerOnCreate ?? existing.GetAttributeValue<bool?>("triggeroncreate"),
                        triggerOnDelete = triggerOptions.TriggerOnDelete ?? existing.GetAttributeValue<bool?>("triggerondelete"),
                        triggerOnUpdateAttributeList = triggerOptions.HasTriggerOnUpdateAttributeList
                            ? triggerOptions.TriggerOnUpdateAttributeList
                            : existing.GetAttributeValue<string>("triggeronupdateattributelist"),
                        subprocess = triggerOptions.Subprocess ?? existing.GetAttributeValue<bool?>("subprocess"),
                        runAs = triggerOptions.RunAs.HasValue ? RunAsLabel(triggerOptions.RunAs) : RunAsLabel(Option(existing, "runas")),
                        asyncAutoDelete = triggerOptions.AsyncAutoDelete ?? existing.GetAttributeValue<bool?>("asyncautodelete"),
                        syncWorkflowLogOnFailure = triggerOptions.SyncWorkflowLogOnFailure ?? existing.GetAttributeValue<bool?>("syncworkflowlogonfailure"),
                        xamlParseStatus = xamlCheck?.ParseStatus,
                        stepCount = xamlCheck?.StepCount,
                        parseIssues = xamlCheck?.ParseIssues?.Count > 0 ? xamlCheck.ParseIssues : null
                    });
            }

            // Path B: validate creating from a classic workflow template
            if (hasTemplate)
            {
                if (!Guid.TryParse(templateIdRaw!.Trim(), out var templateId) || templateId == Guid.Empty)
                    return McpToolResults.Error("payload.template_id must be a non-empty workflow template GUID.");

                var loadResult = LoadWorkflow(orgService, templateId, WorkflowReadColumns, "workflow template");
                if (loadResult.Error != null) return loadResult.Error;
                var template = loadResult.Entity!;

                var templateGuard = ValidateWorkflowTemplate(template, templateId, "validate");
                if (templateGuard != null) return templateGuard;

                var templateEntity = template.GetAttributeValue<string>("primaryentity") ?? "";
                if (!string.IsNullOrWhiteSpace(entityName) && !string.IsNullOrWhiteSpace(templateEntity) &&
                    !string.Equals(templateEntity, "none", StringComparison.OrdinalIgnoreCase))
                {
                    var matchError = VerifyEntityMatchesExisting(orgService, entityName, templateEntity, templateId, "validate");
                    if (matchError != null) return matchError;
                }

                var templateName = template.GetAttributeValue<string>("name") ?? templateId.ToString("D");
                return McpToolResults.Success(
                    $"Classic workflow template '{templateName}' ({templateId:D}) on '{templateEntity}' is valid.",
                    new
                    {
                        resource = "workflow",
                        action = "validate",
                        valid = true,
                        validationMode = "create_from_template",
                        templateId,
                        templateName,
                        name = !string.IsNullOrWhiteSpace(name) ? name.Trim() : templateName,
                        entityName = templateEntity
                    });
            }

            // Path C: validate creating from exported WF4 XAML
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error(
                    "entity_name is required for workflow 'validate' with payload.xaml.",
                    "Pass the target table logical or display name in entity_name.");

            var resolvedEntity = ResolveEntityForAuthoring(orgService, entityName, "validate");
            if (resolvedEntity.Error != null) return resolvedEntity.Error;
            var logicalEntity = resolvedEntity.LogicalName!;

            var xamlValidation = ValidateClassicWorkflowXaml(xaml, logicalEntity);
            if (!xamlValidation.IsValid)
                return BuildXamlError("validate", logicalEntity, null, xamlValidation);

            return McpToolResults.Success(
                $"Classic workflow XAML for table '{logicalEntity}' is valid ({xamlValidation.StepCount} step(s)).",
                new
                {
                    resource = "workflow",
                    action = "validate",
                    valid = true,
                    validationMode = "create_from_xaml",
                    name = name?.Trim(),
                    entityName = logicalEntity,
                    state = "draft",
                    workflowMode = ModeLabel(parsedMode ?? BackgroundMode),
                    scope = ScopeLabel(parsedScope ?? OrganizationScope),
                    onDemand = onDemand ?? false,
                    triggerOnCreate = triggerOptions.TriggerOnCreate,
                    triggerOnDelete = triggerOptions.TriggerOnDelete,
                    triggerOnUpdateAttributeList = triggerOptions.TriggerOnUpdateAttributeList,
                    subprocess = triggerOptions.Subprocess ?? false,
                    runAs = RunAsLabel(triggerOptions.RunAs),
                    asyncAutoDelete = triggerOptions.AsyncAutoDelete,
                    syncWorkflowLogOnFailure = triggerOptions.SyncWorkflowLogOnFailure,
                    xamlParseStatus = xamlValidation.ParseStatus,
                    stepCount = xamlValidation.StepCount,
                    parseIssues = xamlValidation.ParseIssues?.Count > 0 ? xamlValidation.ParseIssues : null
                });
        }

        // ─────────────────────────────────────────────────────────────────────
        // L375.1 — create (from template OR from exported WF4 XAML, always Draft)
        // ─────────────────────────────────────────────────────────────────────

        private static CallToolResult Create(
            ConnectionBundle conn,
            string? id,
            string? name,
            string? entityName,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(id))
                return McpToolResults.Error("workflow 'create' does not accept id. Omit id.");

            if (string.IsNullOrWhiteSpace(name))
                return McpToolResults.Error(
                    "name is required for workflow 'create'.",
                    "Pass the new classic workflow display name in name.");

            var trimmedName = name.Trim();
            var xaml = payload.GetNullableString("xaml");
            var templateIdRaw = payload.GetNullableString("template_id");
            var hasTemplate = !string.IsNullOrWhiteSpace(templateIdRaw);
            var hasXaml = !string.IsNullOrWhiteSpace(xaml);

            if (hasTemplate && hasXaml)
                return McpToolResults.Error(
                    "Provide either payload.template_id or payload.xaml for workflow 'create', not both.");

            if (!hasTemplate && !hasXaml)
                return McpToolResults.Error(
                    "workflow 'create' requires either payload.template_id (classic workflow template GUID) or payload.xaml (exported WF4 XAML).",
                    "Free-form DSL or private WfomJson messages are not supported.");

            var orgService = conn.OrgService;

            string? solutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var solRes = SolutionResolverHelper.Resolve(orgService, solutionName, requireUnmanaged: true);
                if (!solRes.IsSuccess)
                    return McpToolResults.Error(solRes.Error);
                solutionUniqueName = solRes.UniqueName;
            }

            if (hasTemplate)
                return CreateFromTemplate(conn, trimmedName, entityName, solutionUniqueName, templateIdRaw!, cancellationToken);

            return CreateFromExportedXaml(conn, trimmedName, entityName, solutionUniqueName, xaml!, payload, cancellationToken);
        }

        private static CallToolResult CreateFromTemplate(
            ConnectionBundle conn,
            string workflowName,
            string? entityName,
            string? solutionUniqueName,
            string templateIdRaw,
            CancellationToken cancellationToken)
        {
            if (!Guid.TryParse(templateIdRaw.Trim(), out var templateId) || templateId == Guid.Empty)
                return McpToolResults.Error("payload.template_id must be a non-empty workflow template GUID.");

            var orgService = conn.OrgService;
            var loadResult = LoadWorkflow(orgService, templateId, WorkflowReadColumns, "workflow template");
            if (loadResult.Error != null) return loadResult.Error;
            var template = loadResult.Entity!;

            var templateGuard = ValidateWorkflowTemplate(template, templateId, "create");
            if (templateGuard != null) return templateGuard;

            var templateEntity = template.GetAttributeValue<string>("primaryentity") ?? "";
            var templateName = template.GetAttributeValue<string>("name") ?? templateId.ToString("D");

            if (!string.IsNullOrWhiteSpace(entityName) && !string.IsNullOrWhiteSpace(templateEntity) &&
                !string.Equals(templateEntity, "none", StringComparison.OrdinalIgnoreCase))
            {
                var matchError = VerifyEntityMatchesExisting(orgService, entityName, templateEntity, templateId, "create");
                if (matchError != null) return matchError;
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would CREATE classic workflow '{workflowName}' in Draft state from template '{templateName}' ({templateId:D}, primaryEntity='{templateEntity}').",
                    new
                    {
                        resource = "workflow",
                        action = "create",
                        source = "template",
                        status = "not_executed",
                        name = workflowName,
                        templateId,
                        templateName,
                        entityName = templateEntity,
                        state = "draft",
                        solutionUniqueName,
                        env = conn.EnvFolderName
                    });
            }

            Guid createdId;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var response = (CreateWorkflowFromTemplateResponse)DataverseMutationExecutor.Execute(
                    conn.Context,
                    orgService,
                    new CreateWorkflowFromTemplateRequest
                    {
                        WorkflowName = workflowName,
                        WorkflowTemplateId = templateId
                    });
                createdId = response.Id;
                if (createdId == Guid.Empty)
                    return McpToolResults.Error(
                        $"CreateWorkflowFromTemplateRequest for '{workflowName}' returned an empty workflow ID.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Failed to create classic workflow '{workflowName}' from template '{templateId:D}': {ex.Message}");
            }

            SolutionComponentCreateResult? solutionResult = null;
            if (!string.IsNullOrWhiteSpace(solutionUniqueName))
            {
                solutionResult = SolutionComponentCreateHelper.AddExistingComponent(
                    conn.Context, orgService, createdId, WorkflowComponentType, solutionUniqueName);
            }

            return ReadbackAfterCreate(
                conn,
                createdId,
                workflowName,
                templateEntity,
                source: "template",
                templateId: templateId,
                expectedXaml: null,
                solutionResult: solutionResult);
        }

        private static CallToolResult CreateFromExportedXaml(
            ConnectionBundle conn,
            string workflowName,
            string? entityName,
            string? solutionUniqueName,
            string xaml,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error(
                    "entity_name is required for workflow 'create' from exported XAML.",
                    "Pass the target table logical or display name in entity_name.");

            if (!TryParseMode(payload.GetNullableString("mode"), out var parsedMode, out var modeError))
                return McpToolResults.Error(modeError!);

            if (!TryParseScope(payload.GetNullableString("scope"), out var parsedScope, out var scopeError))
                return McpToolResults.Error(scopeError!);

            if (!TryParseTriggerOptions(payload, out var triggerOptions, out var triggerError))
                return McpToolResults.Error(triggerError!);

            var modeValue = parsedMode ?? BackgroundMode;
            var scopeValue = parsedScope ?? OrganizationScope;
            var onDemand = payload.GetNullableBool("ondemand") ?? false;
            var subprocess = triggerOptions.Subprocess ?? false;
            var description = payload.GetNullableString("description");

            var orgService = conn.OrgService;
            var resolvedEntity = ResolveEntityForAuthoring(orgService, entityName, "create");
            if (resolvedEntity.Error != null) return resolvedEntity.Error;
            var logicalEntity = resolvedEntity.LogicalName!;

            var xamlValidation = ValidateClassicWorkflowXaml(xaml, logicalEntity);
            if (!xamlValidation.IsValid)
                return BuildXamlError("create", logicalEntity, null, xamlValidation);

            var trimmedXaml = xaml.Trim();

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would CREATE classic workflow '{workflowName}' on '{logicalEntity}' in Draft state (mode: {ModeLabel(modeValue)}, scope: {ScopeLabel(scopeValue)}, ondemand: {onDemand}).",
                    new
                    {
                        resource = "workflow",
                        action = "create",
                        source = "exported_xaml",
                        status = "not_executed",
                        name = workflowName,
                        entityName = logicalEntity,
                        state = "draft",
                        workflowMode = ModeLabel(modeValue),
                        scope = ScopeLabel(scopeValue),
                        onDemand,
                        triggerOnCreate = triggerOptions.TriggerOnCreate,
                        triggerOnDelete = triggerOptions.TriggerOnDelete,
                        triggerOnUpdateAttributeList = triggerOptions.TriggerOnUpdateAttributeList,
                        subprocess,
                        runAs = RunAsLabel(triggerOptions.RunAs),
                        asyncAutoDelete = triggerOptions.AsyncAutoDelete,
                        syncWorkflowLogOnFailure = triggerOptions.SyncWorkflowLogOnFailure,
                        description,
                        solutionUniqueName,
                        xamlParseStatus = xamlValidation.ParseStatus,
                        stepCount = xamlValidation.StepCount,
                        env = conn.EnvFolderName
                    });
            }

            var entity = new Entity("workflow")
            {
                ["name"] = workflowName,
                ["category"] = new OptionSetValue(ClassicWorkflowCategory),
                ["type"] = new OptionSetValue(DefinitionType),
                ["statecode"] = new OptionSetValue(DraftState),
                ["statuscode"] = new OptionSetValue(DraftStatus),
                ["primaryentity"] = logicalEntity,
                ["mode"] = new OptionSetValue(modeValue),
                ["scope"] = new OptionSetValue(scopeValue),
                ["ondemand"] = onDemand,
                ["subprocess"] = subprocess,
                ["xaml"] = trimmedXaml
            };
            if (!string.IsNullOrWhiteSpace(description))
                entity["description"] = description;
            if (triggerOptions.TriggerOnCreate.HasValue)
                entity["triggeroncreate"] = triggerOptions.TriggerOnCreate.Value;
            if (triggerOptions.TriggerOnDelete.HasValue)
                entity["triggerondelete"] = triggerOptions.TriggerOnDelete.Value;
            if (!string.IsNullOrEmpty(triggerOptions.TriggerOnUpdateAttributeList))
                entity["triggeronupdateattributelist"] = triggerOptions.TriggerOnUpdateAttributeList;
            if (triggerOptions.RunAs.HasValue)
                entity["runas"] = new OptionSetValue(triggerOptions.RunAs.Value);
            if (triggerOptions.AsyncAutoDelete.HasValue)
                entity["asyncautodelete"] = triggerOptions.AsyncAutoDelete.Value;
            if (triggerOptions.SyncWorkflowLogOnFailure.HasValue)
                entity["syncworkflowlogonfailure"] = triggerOptions.SyncWorkflowLogOnFailure.Value;

            Guid createdId;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                createdId = DataverseMutationExecutor.Create(conn.Context, orgService, entity);
                if (createdId == Guid.Empty)
                    return McpToolResults.Error($"Dataverse returned an empty workflow ID when creating '{workflowName}'.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Failed to create classic workflow '{workflowName}' on '{logicalEntity}': {ex.Message}");
            }

            SolutionComponentCreateResult? solutionResult = null;
            if (!string.IsNullOrWhiteSpace(solutionUniqueName))
            {
                solutionResult = SolutionComponentCreateHelper.AddExistingComponent(
                    conn.Context, orgService, createdId, WorkflowComponentType, solutionUniqueName);
            }

            return ReadbackAfterCreate(
                conn,
                createdId,
                workflowName,
                logicalEntity,
                source: "exported_xaml",
                templateId: null,
                expectedXaml: trimmedXaml,
                solutionResult: solutionResult);
        }

        private static CallToolResult ReadbackAfterCreate(
            ConnectionBundle conn,
            Guid createdId,
            string requestedName,
            string expectedEntity,
            string source,
            Guid? templateId,
            string? expectedXaml,
            SolutionComponentCreateResult? solutionResult)
        {
            try
            {
                var after = conn.OrgService.Retrieve("workflow", createdId, WorkflowReadColumns);
                var readCategory = Option(after, "category");
                var readType = Option(after, "type");
                var readState = Option(after, "statecode");
                var readStatus = Option(after, "statuscode");
                var readEntity = after.GetAttributeValue<string>("primaryentity");
                var readName = after.GetAttributeValue<string>("name") ?? requestedName;
                var readVersion = GetRowVersion(after);
                var readXaml = after.GetAttributeValue<string>("xaml");
                var readMode = Option(after, "mode");
                var readScope = Option(after, "scope");
                var readOnDemand = after.GetAttributeValue<bool?>("ondemand");
                var readSubprocess = after.GetAttributeValue<bool?>("subprocess");
                var readTriggerOnCreate = after.GetAttributeValue<bool?>("triggeroncreate");
                var readTriggerOnDelete = after.GetAttributeValue<bool?>("triggerondelete");
                var readTriggerOnUpdateAttributes = after.GetAttributeValue<string>("triggeronupdateattributelist");
                var readRunAs = Option(after, "runas");
                var readAsyncAutoDelete = after.GetAttributeValue<bool?>("asyncautodelete");
                var readSyncWorkflowLogOnFailure = after.GetAttributeValue<bool?>("syncworkflowlogonfailure");

                var mismatchReasons = new List<string>();
                if (readCategory != ClassicWorkflowCategory)
                    mismatchReasons.Add($"category={readCategory?.ToString() ?? "null"} (expected 0)");
                if (readType != DefinitionType)
                    mismatchReasons.Add($"type={readType?.ToString() ?? "null"} (expected 1)");
                if (readState != DraftState)
                    mismatchReasons.Add($"statecode={readState?.ToString() ?? "null"} (expected 0/draft)");
                if (!string.IsNullOrWhiteSpace(expectedEntity) &&
                    !string.Equals(expectedEntity, "none", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(readEntity, expectedEntity, StringComparison.OrdinalIgnoreCase))
                    mismatchReasons.Add($"primaryentity='{readEntity ?? "null"}' (expected '{expectedEntity}')");
                if (expectedXaml != null && string.IsNullOrWhiteSpace(readXaml))
                    mismatchReasons.Add("xaml read back empty");

                var details = new
                {
                    resource = "workflow",
                    action = "create",
                    source,
                    status = mismatchReasons.Count == 0 ? "created_draft" : "created_readback_mismatch",
                    id = createdId,
                    name = readName,
                    entityName = readEntity ?? expectedEntity,
                    templateId,
                    state = StateName(readState),
                    statusCode = readStatus,
                    workflowMode = ModeLabel(readMode),
                    scope = ScopeLabel(readScope),
                    onDemand = readOnDemand,
                    subprocess = readSubprocess,
                    triggerOnCreate = readTriggerOnCreate,
                    triggerOnDelete = readTriggerOnDelete,
                    triggerOnUpdateAttributeList = readTriggerOnUpdateAttributes,
                    runAs = RunAsLabel(readRunAs),
                    asyncAutoDelete = readAsyncAutoDelete,
                    syncWorkflowLogOnFailure = readSyncWorkflowLogOnFailure,
                    version = readVersion,
                    xamlLength = readXaml?.Length ?? 0,
                    solutionUniqueName = solutionResult?.SolutionUniqueName,
                    addedToSolution = solutionResult?.IsAddToSolution,
                    solutionWarning = solutionResult?.AddToSolutionWarning,
                    readbackMismatches = mismatchReasons.Count > 0 ? mismatchReasons : null,
                    env = conn.EnvFolderName
                };

                if (mismatchReasons.Count > 0)
                    return McpToolResults.Partial(
                        $"Created classic workflow '{readName}' ({createdId:D}), but readback verification found differences: {string.Join("; ", mismatchReasons)}.",
                        details);

                return McpToolResults.Success(
                    $"Created classic workflow '{readName}' ({createdId:D}) on '{readEntity ?? expectedEntity}' in Draft state and verified readback.",
                    details,
                    hint: $"Activate with manage_logic(resource='workflow', action='activate', id='{createdId:D}') when ready.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Partial(
                    $"Created classic workflow '{requestedName}' ({createdId:D}), but readback verification failed: {ex.Message}",
                    new
                    {
                        resource = "workflow",
                        action = "create",
                        source,
                        status = "created_readback_failed",
                        id = createdId,
                        name = requestedName,
                        entityName = expectedEntity,
                        templateId,
                        solutionUniqueName = solutionResult?.SolutionUniqueName,
                        addedToSolution = solutionResult?.IsAddToSolution,
                        solutionWarning = solutionResult?.AddToSolutionWarning,
                        env = conn.EnvFolderName
                    });
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // L375.1 — update (Draft only; never overwrite Active; never mutate category/primaryentity)
        // ─────────────────────────────────────────────────────────────────────

        private static CallToolResult Update(
            ConnectionBundle conn,
            string? id,
            string? name,
            string? entityName,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!Guid.TryParse(id?.Trim(), out var workflowId) || workflowId == Guid.Empty)
                return McpToolResults.Error(
                    "id must be a non-empty classic workflow definition GUID for 'update'.",
                    "Use inspect_automation(resource='workflows') to find the workflowid.");

            if (!string.IsNullOrWhiteSpace(payload.GetNullableString("template_id")))
                return McpToolResults.Error("payload.template_id is not supported on workflow 'update'. Use 'create' to instantiate from a template.");

            var xaml = payload.GetNullableString("xaml");
            var expectedVersion = payload.GetNullableString("expected_version");
            var modeRaw = payload.GetNullableString("mode");
            var scopeRaw = payload.GetNullableString("scope");
            var onDemand = payload.GetNullableBool("ondemand");
            var hasDescription = payload.HasKey("description");
            var description = hasDescription ? payload.GetNullableString("description") : null;

            if (!TryParseMode(modeRaw, out var parsedMode, out var modeError))
                return McpToolResults.Error(modeError!);

            if (!TryParseScope(scopeRaw, out var parsedScope, out var scopeError))
                return McpToolResults.Error(scopeError!);

            if (!TryParseTriggerOptions(payload, out var triggerOptions, out var triggerError))
                return McpToolResults.Error(triggerError!);

            var hasUpdatableField =
                !string.IsNullOrWhiteSpace(xaml) ||
                !string.IsNullOrWhiteSpace(name) ||
                hasDescription ||
                parsedMode.HasValue ||
                parsedScope.HasValue ||
                onDemand.HasValue ||
                triggerOptions.HasAny;

            if (!hasUpdatableField)
                return McpToolResults.Error(
                    "workflow 'update' requires at least one field to update (payload.xaml, name, payload.description, payload.mode, payload.scope, payload.ondemand, or trigger/execution flags).");

            var orgService = conn.OrgService;
            var loadResult = LoadWorkflow(orgService, workflowId, WorkflowReadColumns, "workflow");
            if (loadResult.Error != null) return loadResult.Error;
            var existing = loadResult.Entity!;

            // Strictly enforce category=0, type=1, ismanaged=false, and statecode=0 (Draft)
            var guardError = ValidateExistingDraftWorkflow(existing, workflowId, "update");
            if (guardError != null) return guardError;

            var existingEntity = existing.GetAttributeValue<string>("primaryentity") ?? "";
            var existingName = existing.GetAttributeValue<string>("name") ?? workflowId.ToString("D");

            // Never allow changing primaryentity on update
            if (!string.IsNullOrWhiteSpace(entityName))
            {
                var matchError = VerifyEntityMatchesExisting(orgService, entityName, existingEntity, workflowId, "update");
                if (matchError != null) return matchError;
            }

            var currentVersion = GetRowVersion(existing);
            if (!string.IsNullOrWhiteSpace(expectedVersion) &&
                !string.Equals(expectedVersion.Trim(), currentVersion, StringComparison.Ordinal))
            {
                return McpToolResults.Error(
                    $"Version mismatch on classic workflow '{existingName}' ({workflowId:D}): expected '{expectedVersion.Trim()}', actual '{currentVersion ?? "unknown"}'.",
                    "Re-read the workflow definition before retrying update.",
                    new
                    {
                        resource = "workflow",
                        action = "update",
                        status = "version_mismatch",
                        id = workflowId,
                        name = existingName,
                        entityName = existingEntity,
                        expectedVersion = expectedVersion.Trim(),
                        actualVersion = currentVersion
                    });
            }

            XamlValidationResult? xamlValidation = null;
            string? trimmedXaml = null;
            if (!string.IsNullOrWhiteSpace(xaml))
            {
                xamlValidation = ValidateClassicWorkflowXaml(xaml, existingEntity);
                if (!xamlValidation.IsValid)
                    return BuildXamlError("update", existingEntity, workflowId, xamlValidation);
                trimmedXaml = xaml.Trim();
            }

            string? solutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var solRes = SolutionResolverHelper.Resolve(orgService, solutionName, requireUnmanaged: true);
                if (!solRes.IsSuccess)
                    return McpToolResults.Error(solRes.Error);
                solutionUniqueName = solRes.UniqueName;
            }

            var effectiveName = !string.IsNullOrWhiteSpace(name) ? name.Trim() : existingName;
            var updatedFields = new List<string>();
            if (!string.IsNullOrWhiteSpace(name)) updatedFields.Add("name");
            if (hasDescription) updatedFields.Add("description");
            if (parsedMode.HasValue) updatedFields.Add("mode");
            if (parsedScope.HasValue) updatedFields.Add("scope");
            if (onDemand.HasValue) updatedFields.Add("ondemand");
            if (triggerOptions.TriggerOnCreate.HasValue) updatedFields.Add("triggeroncreate");
            if (triggerOptions.TriggerOnDelete.HasValue) updatedFields.Add("triggerondelete");
            if (triggerOptions.HasTriggerOnUpdateAttributeList) updatedFields.Add("triggeronupdateattributelist");
            if (triggerOptions.Subprocess.HasValue) updatedFields.Add("subprocess");
            if (triggerOptions.RunAs.HasValue) updatedFields.Add("runas");
            if (triggerOptions.AsyncAutoDelete.HasValue) updatedFields.Add("asyncautodelete");
            if (triggerOptions.SyncWorkflowLogOnFailure.HasValue) updatedFields.Add("syncworkflowlogonfailure");
            if (trimmedXaml != null) updatedFields.Add("xaml");

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would UPDATE Draft classic workflow '{effectiveName}' ({workflowId:D}) on '{existingEntity}' (fields: {string.Join(", ", updatedFields)}).",
                    new
                    {
                        resource = "workflow",
                        action = "update",
                        status = "not_executed",
                        id = workflowId,
                        name = effectiveName,
                        entityName = existingEntity,
                        state = "draft",
                        currentVersion,
                        updatedFields,
                        solutionUniqueName,
                        xamlParseStatus = xamlValidation?.ParseStatus,
                        stepCount = xamlValidation?.StepCount,
                        env = conn.EnvFolderName
                    });
            }

            var target = new Entity("workflow", workflowId);
            if (!string.IsNullOrWhiteSpace(name))
                target["name"] = effectiveName;
            if (hasDescription)
                target["description"] = description ?? "";
            if (parsedMode.HasValue)
                target["mode"] = new OptionSetValue(parsedMode.Value);
            if (parsedScope.HasValue)
                target["scope"] = new OptionSetValue(parsedScope.Value);
            if (onDemand.HasValue)
                target["ondemand"] = onDemand.Value;
            if (triggerOptions.TriggerOnCreate.HasValue)
                target["triggeroncreate"] = triggerOptions.TriggerOnCreate.Value;
            if (triggerOptions.TriggerOnDelete.HasValue)
                target["triggerondelete"] = triggerOptions.TriggerOnDelete.Value;
            if (triggerOptions.HasTriggerOnUpdateAttributeList)
                target["triggeronupdateattributelist"] = string.IsNullOrEmpty(triggerOptions.TriggerOnUpdateAttributeList)
                    ? null
                    : triggerOptions.TriggerOnUpdateAttributeList;
            if (triggerOptions.Subprocess.HasValue)
                target["subprocess"] = triggerOptions.Subprocess.Value;
            if (triggerOptions.RunAs.HasValue)
                target["runas"] = new OptionSetValue(triggerOptions.RunAs.Value);
            if (triggerOptions.AsyncAutoDelete.HasValue)
                target["asyncautodelete"] = triggerOptions.AsyncAutoDelete.Value;
            if (triggerOptions.SyncWorkflowLogOnFailure.HasValue)
                target["syncworkflowlogonfailure"] = triggerOptions.SyncWorkflowLogOnFailure.Value;
            if (trimmedXaml != null)
                target["xaml"] = trimmedXaml;

            var updateRequest = new UpdateRequest { Target = target };
            if (!string.IsNullOrWhiteSpace(currentVersion))
            {
                target.RowVersion = currentVersion;
                updateRequest.ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches;
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Execute(conn.Context, orgService, updateRequest);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Failed to update Draft classic workflow '{existingName}' ({workflowId:D}): {ex.Message}",
                    "Re-read the workflow definition and retry with the current version.");
            }

            SolutionComponentCreateResult? solutionResult = null;
            if (!string.IsNullOrWhiteSpace(solutionUniqueName))
            {
                solutionResult = SolutionComponentCreateHelper.AddExistingComponent(
                    conn.Context, orgService, workflowId, WorkflowComponentType, solutionUniqueName);
            }

            try
            {
                var after = orgService.Retrieve("workflow", workflowId, WorkflowReadColumns);
                var readCategory = Option(after, "category");
                var readState = Option(after, "statecode");
                var readStatus = Option(after, "statuscode");
                var readEntity = after.GetAttributeValue<string>("primaryentity");
                var readName = after.GetAttributeValue<string>("name") ?? effectiveName;
                var readVersion = GetRowVersion(after);
                var readXaml = after.GetAttributeValue<string>("xaml");
                var readMode = Option(after, "mode");
                var readScope = Option(after, "scope");
                var readOnDemand = after.GetAttributeValue<bool?>("ondemand");
                var readSubprocess = after.GetAttributeValue<bool?>("subprocess");
                var readTriggerOnCreate = after.GetAttributeValue<bool?>("triggeroncreate");
                var readTriggerOnDelete = after.GetAttributeValue<bool?>("triggerondelete");
                var readTriggerOnUpdateAttributes = after.GetAttributeValue<string>("triggeronupdateattributelist");
                var readRunAs = Option(after, "runas");
                var readAsyncAutoDelete = after.GetAttributeValue<bool?>("asyncautodelete");
                var readSyncWorkflowLogOnFailure = after.GetAttributeValue<bool?>("syncworkflowlogonfailure");

                var mismatchReasons = new List<string>();
                if (readCategory != ClassicWorkflowCategory)
                    mismatchReasons.Add($"category={readCategory?.ToString() ?? "null"} (expected 0)");
                if (readState != DraftState)
                    mismatchReasons.Add($"statecode={readState?.ToString() ?? "null"} (expected 0/draft)");
                if (!string.Equals(readEntity, existingEntity, StringComparison.OrdinalIgnoreCase))
                    mismatchReasons.Add($"primaryentity='{readEntity ?? "null"}' (expected '{existingEntity}')");
                if (trimmedXaml != null && string.IsNullOrWhiteSpace(readXaml))
                    mismatchReasons.Add("xaml read back empty");

                var details = new
                {
                    resource = "workflow",
                    action = "update",
                    status = mismatchReasons.Count == 0 ? "updated_draft" : "updated_readback_mismatch",
                    id = workflowId,
                    name = readName,
                    entityName = readEntity ?? existingEntity,
                    state = StateName(readState),
                    statusCode = readStatus,
                    previousVersion = currentVersion,
                    version = readVersion,
                    workflowMode = ModeLabel(readMode),
                    scope = ScopeLabel(readScope),
                    onDemand = readOnDemand,
                    subprocess = readSubprocess,
                    triggerOnCreate = readTriggerOnCreate,
                    triggerOnDelete = readTriggerOnDelete,
                    triggerOnUpdateAttributeList = readTriggerOnUpdateAttributes,
                    runAs = RunAsLabel(readRunAs),
                    asyncAutoDelete = readAsyncAutoDelete,
                    syncWorkflowLogOnFailure = readSyncWorkflowLogOnFailure,
                    updatedFields,
                    xamlLength = readXaml?.Length ?? 0,
                    solutionUniqueName = solutionResult?.SolutionUniqueName,
                    addedToSolution = solutionResult?.IsAddToSolution,
                    solutionWarning = solutionResult?.AddToSolutionWarning,
                    readbackMismatches = mismatchReasons.Count > 0 ? mismatchReasons : null,
                    env = conn.EnvFolderName
                };

                if (mismatchReasons.Count > 0)
                    return McpToolResults.Partial(
                        $"Updated classic workflow '{readName}' ({workflowId:D}), but readback verification found differences: {string.Join("; ", mismatchReasons)}.",
                        details);

                return McpToolResults.Success(
                    $"Updated Draft classic workflow '{readName}' ({workflowId:D}) on '{existingEntity}' and verified readback.",
                    details);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Partial(
                    $"Updated Draft classic workflow '{effectiveName}' ({workflowId:D}), but readback verification failed: {ex.Message}",
                    new
                    {
                        resource = "workflow",
                        action = "update",
                        status = "updated_readback_failed",
                        id = workflowId,
                        name = effectiveName,
                        entityName = existingEntity,
                        previousVersion = currentVersion,
                        updatedFields,
                        env = conn.EnvFolderName
                    });
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // L435.4 — execute_workflow (Active + on-demand + matching table + single execute)
        // ─────────────────────────────────────────────────────────────────────

        private static CallToolResult ExecuteWorkflow(
            ConnectionBundle conn,
            string? id,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!Guid.TryParse(id?.Trim(), out var workflowId) || workflowId == Guid.Empty)
                return McpToolResults.Error(
                    "id must be a non-empty classic workflow definition GUID for 'execute_workflow'.",
                    "Use inspect_automation(resource='workflows') to find the workflowid.");

            var recordIdRaw = payload.GetNullableString("record_id");
            if (!Guid.TryParse(recordIdRaw?.Trim(), out var recordId) || recordId == Guid.Empty)
                return McpToolResults.Error(
                    "payload.record_id must be a non-empty target record GUID for 'execute_workflow'.",
                    "Pass the target record GUID in payload.record_id.");

            var orgService = conn.OrgService;
            var loadResult = LoadWorkflow(orgService, workflowId, WorkflowExecuteColumns, "workflow");
            if (loadResult.Error != null) return loadResult.Error;
            var workflow = loadResult.Entity!;

            var workflowName = workflow.GetAttributeValue<string>("name") ?? workflowId.ToString("D");
            var category = Option(workflow, "category");
            var type = Option(workflow, "type");
            var stateCode = Option(workflow, "statecode");
            var statusCode = Option(workflow, "statuscode");
            var primaryEntity = workflow.GetAttributeValue<string>("primaryentity") ?? "";
            var onDemand = workflow.GetAttributeValue<bool?>("ondemand");
            var mode = Option(workflow, "mode");

            if (category != ClassicWorkflowCategory)
            {
                return McpToolResults.Error(
                    $"Process '{workflowName}' ({workflowId:D}) has category {CategoryLabel(category)}. 'execute_workflow' supports Classic Workflows (category 0) only.",
                    details: new
                    {
                        resource = "workflow",
                        action = "execute_workflow",
                        status = "blocked_invalid_category",
                        workflowId,
                        workflowName,
                        category,
                        categoryLabel = CategoryLabel(category),
                        recordId
                    });
            }

            if (type != DefinitionType)
            {
                return McpToolResults.Error(
                    $"Process '{workflowName}' ({workflowId:D}) must be a workflow definition (type 1), not type {type?.ToString() ?? "unknown"}.",
                    "Use the definition workflowid from inspect_automation(resource='workflows').",
                    new
                    {
                        resource = "workflow",
                        action = "execute_workflow",
                        status = "blocked_not_definition",
                        workflowId,
                        workflowName,
                        type,
                        recordId
                    });
            }

            if (stateCode != ActivatedState)
            {
                return McpToolResults.Error(
                    $"Classic workflow '{workflowName}' ({workflowId:D}) is '{StateName(stateCode) ?? "unknown"}' and must be Active (statecode=1) to execute.",
                    $"Activate it first with manage_logic(resource='workflow', action='activate', id='{workflowId:D}').",
                    new
                    {
                        resource = "workflow",
                        action = "execute_workflow",
                        status = "blocked_not_active",
                        workflowId,
                        workflowName,
                        primaryEntity,
                        currentState = StateName(stateCode),
                        currentStatusCode = statusCode,
                        recordId
                    });
            }

            if (onDemand != true)
            {
                return McpToolResults.Error(
                    $"Classic workflow '{workflowName}' ({workflowId:D}) is not enabled for on-demand execution (ondemand={onDemand?.ToString().ToLowerInvariant() ?? "false"}).",
                    "Only classic workflows with ondemand=true can be executed manually via ExecuteWorkflowRequest.",
                    new
                    {
                        resource = "workflow",
                        action = "execute_workflow",
                        status = "blocked_not_ondemand",
                        workflowId,
                        workflowName,
                        primaryEntity,
                        onDemand = onDemand ?? false,
                        recordId
                    });
            }

            if (string.IsNullOrWhiteSpace(primaryEntity) || string.Equals(primaryEntity, "none", StringComparison.OrdinalIgnoreCase))
            {
                return McpToolResults.Error(
                    $"Classic workflow '{workflowName}' ({workflowId:D}) does not have a valid primary entity.",
                    details: new
                    {
                        resource = "workflow",
                        action = "execute_workflow",
                        status = "blocked_missing_primary_entity",
                        workflowId,
                        workflowName,
                        primaryEntity,
                        recordId
                    });
            }

            if (!string.IsNullOrWhiteSpace(entityName))
            {
                var matchError = VerifyEntityMatchesExisting(orgService, entityName, primaryEntity, workflowId, "execute_workflow");
                if (matchError != null) return matchError;
            }

            // Verify target record exists on the workflow's primary entity (blocks wrong-table record IDs)
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var targetRecord = orgService.Retrieve(primaryEntity, recordId, new ColumnSet(false));
                if (targetRecord == null ||
                    (!string.IsNullOrWhiteSpace(targetRecord.LogicalName) &&
                     !string.Equals(targetRecord.LogicalName, primaryEntity, StringComparison.OrdinalIgnoreCase)))
                {
                    return McpToolResults.Error(
                        $"Target record '{recordId:D}' does not belong to table '{primaryEntity}' required by workflow '{workflowName}' ({workflowId:D}).",
                        details: new
                        {
                            resource = "workflow",
                            action = "execute_workflow",
                            status = "blocked_entity_mismatch",
                            workflowId,
                            workflowName,
                            primaryEntity,
                            actualEntity = targetRecord?.LogicalName,
                            recordId
                        });
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Target record '{recordId:D}' was not found on table '{primaryEntity}' for workflow '{workflowName}' ({workflowId:D}): {ex.Message}",
                    $"Verify that record '{recordId:D}' exists in table '{primaryEntity}' and does not belong to a different table.",
                    new
                    {
                        resource = "workflow",
                        action = "execute_workflow",
                        status = "target_record_not_found",
                        workflowId,
                        workflowName,
                        primaryEntity,
                        recordId
                    });
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would EXECUTE classic workflow '{workflowName}' ({workflowId:D}) on {primaryEntity} record '{recordId:D}' (mode: {ModeLabel(mode)}).",
                    new
                    {
                        resource = "workflow",
                        action = "execute_workflow",
                        status = "not_executed",
                        workflowId,
                        workflowName,
                        primaryEntity,
                        recordId,
                        workflowMode = ModeLabel(mode),
                        onDemand = true,
                        state = "active",
                        env = conn.EnvFolderName
                    });
            }

            // Send ExecuteWorkflowRequest EXACTLY ONCE — no implicit retry to prevent duplicate execution.
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var response = (ExecuteWorkflowResponse)DataverseMutationExecutor.Execute(
                    conn.Context,
                    orgService,
                    new ExecuteWorkflowRequest
                    {
                        WorkflowId = workflowId,
                        EntityId = recordId
                    });

                var jobId = response.Id;
                var hasJobId = jobId != Guid.Empty;
                var summary = hasJobId
                    ? $"Accepted execution of classic workflow '{workflowName}' ({workflowId:D}) on {primaryEntity} '{recordId:D}'. Job ID: {jobId:D} (accepted; final outcome not yet verified)."
                    : $"Accepted execution of classic workflow '{workflowName}' ({workflowId:D}) on {primaryEntity} '{recordId:D}' (no async job ID returned; check workflow log for final outcome).";

                return McpToolResults.Success(
                    summary,
                    new
                    {
                        resource = "workflow",
                        action = "execute_workflow",
                        status = "accepted",
                        executionOutcome = "pending_verification",
                        workflowId,
                        workflowName,
                        primaryEntity,
                        recordId,
                        workflowMode = ModeLabel(mode),
                        jobId = hasJobId ? jobId : (Guid?)null,
                        asyncOperationId = hasJobId ? jobId : (Guid?)null,
                        env = conn.EnvFolderName
                    },
                    hint: hasJobId
                        ? $"Execution was accepted by Dataverse (not yet verified complete). Track job '{jobId:D}' with inspect_diagnostics(resource='system_jobs') or inspect_diagnostics(resource='workflow_log')."
                        : "Execution was accepted by Dataverse. Inspect outcome with inspect_diagnostics(resource='workflow_log') or inspect_diagnostics(resource='system_jobs').");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Failed to execute classic workflow '{workflowName}' ({workflowId:D}) on {primaryEntity} '{recordId:D}': {ex.Message}",
                    "Do not blindly retry without checking inspect_diagnostics(resource='system_jobs') or inspect_diagnostics(resource='workflow_log') first.",
                    new
                    {
                        resource = "workflow",
                        action = "execute_workflow",
                        status = "execute_failed",
                        workflowId,
                        workflowName,
                        primaryEntity,
                        recordId
                    });
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Validation & helper methods
        // ─────────────────────────────────────────────────────────────────────

        private sealed record XamlValidationResult(
            bool IsValid,
            string? Error,
            string? ParseStatus = null,
            int StepCount = 0,
            List<WorkflowParseIssue>? ParseIssues = null);

        internal static CallToolResult? ValidateExistingDraftWorkflow(Entity existing, Guid workflowId, string action)
        {
            var name = existing.GetAttributeValue<string>("name") ?? workflowId.ToString("D");
            var category = Option(existing, "category");
            var type = Option(existing, "type");
            var isManaged = existing.GetAttributeValue<bool?>("ismanaged");
            var stateCode = Option(existing, "statecode");
            var statusCode = Option(existing, "statuscode");
            var primaryEntity = existing.GetAttributeValue<string>("primaryentity");

            if (category != ClassicWorkflowCategory)
            {
                return McpToolResults.Error(
                    $"Process '{name}' ({workflowId:D}) has category {CategoryLabel(category)}. Classic workflow '{action}' requires category 0 (Classic Workflow).",
                    details: new
                    {
                        resource = "workflow",
                        action,
                        status = "blocked_invalid_category",
                        id = workflowId,
                        name,
                        category,
                        categoryLabel = CategoryLabel(category)
                    });
            }

            if (type != DefinitionType)
            {
                return McpToolResults.Error(
                    $"Process '{name}' ({workflowId:D}) must be a definition (type 1), not type {type?.ToString() ?? "unknown"}.",
                    "Use the definition workflowid from inspect_automation(resource='workflows').",
                    new
                    {
                        resource = "workflow",
                        action,
                        status = "blocked_not_definition",
                        id = workflowId,
                        name,
                        type
                    });
            }

            if (isManaged != false)
            {
                return McpToolResults.Error(
                    $"Classic workflow '{name}' ({workflowId:D}) is managed (or ismanaged could not be verified as unmanaged) and cannot be modified.",
                    details: new
                    {
                        resource = "workflow",
                        action,
                        status = "blocked_managed",
                        id = workflowId,
                        name,
                        isManaged
                    });
            }

            if (stateCode != DraftState)
            {
                return McpToolResults.Error(
                    $"Classic workflow '{name}' ({workflowId:D}) is currently '{StateName(stateCode) ?? "unknown"}' (statecode={stateCode?.ToString() ?? "unknown"}). Classic workflows can only be edited in Draft state; active workflows cannot be overwritten.",
                    $"Deactivate first with manage_logic(resource='workflow', action='deactivate', id='{workflowId:D}'), then retry '{action}'.",
                    new
                    {
                        resource = "workflow",
                        action,
                        status = "blocked_not_draft",
                        id = workflowId,
                        name,
                        entityName = primaryEntity,
                        currentState = StateName(stateCode),
                        currentStatusCode = statusCode
                    });
            }

            return null;
        }

        private static CallToolResult? ValidateWorkflowTemplate(Entity template, Guid templateId, string action)
        {
            var templateName = template.GetAttributeValue<string>("name") ?? templateId.ToString("D");
            var category = Option(template, "category");
            var type = Option(template, "type");

            if (category != ClassicWorkflowCategory)
            {
                return McpToolResults.Error(
                    $"Template '{templateName}' ({templateId:D}) has category {CategoryLabel(category)}. Classic workflow creation requires a template with category 0.",
                    details: new
                    {
                        resource = "workflow",
                        action,
                        status = "blocked_invalid_category",
                        templateId,
                        templateName,
                        category
                    });
            }

            if (type != TemplateType)
            {
                return McpToolResults.Error(
                    $"Workflow '{templateName}' ({templateId:D}) has type {type?.ToString() ?? "unknown"}, not Template (type 3).",
                    "Pass a classic workflow template GUID (workflow.type = 3) in payload.template_id.",
                    new
                    {
                        resource = "workflow",
                        action,
                        status = "blocked_not_template",
                        templateId,
                        templateName,
                        type
                    });
            }

            return null;
        }

        private static XamlValidationResult ValidateClassicWorkflowXaml(string? xaml, string primaryEntity)
        {
            if (string.IsNullOrWhiteSpace(xaml))
                return new XamlValidationResult(false, "Classic workflow XAML cannot be empty.");

            var trimmed = xaml.Trim();
            if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
                return new XamlValidationResult(false,
                    "Classic workflow XAML must be valid exported Windows Workflow Foundation XML (<Activity ...>), not JSON or summary DSL.");

            if (!trimmed.StartsWith('<'))
                return new XamlValidationResult(false,
                    "Classic workflow XAML must be valid exported XML starting with '<Activity ...>', not summary DSL or plain text.");

            XDocument doc;
            try
            {
                using var sr = new StringReader(trimmed);
                using var reader = XmlReader.Create(sr, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                });
                doc = XDocument.Load(reader, LoadOptions.None);
            }
            catch (Exception ex) when (ex is XmlException or InvalidOperationException)
            {
                return new XamlValidationResult(false, $"Invalid classic workflow XML: {ex.Message}");
            }

            var root = doc.Root;
            if (root == null || root.Name.LocalName != "Activity")
                return new XamlValidationResult(false,
                    $"Classic workflow XAML root element must be <Activity>, found '<{root?.Name.LocalName ?? "none"}>'.");

            if (!string.Equals(root.Name.NamespaceName, WfActivitiesNamespace, StringComparison.Ordinal))
                return new XamlValidationResult(false,
                    $"Classic workflow XAML <Activity> must use the standard Workflow Foundation namespace '{WfActivitiesNamespace}', found '{root.Name.NamespaceName}'.");

            var hasWorkflowBody = root.Descendants().Any(e =>
                e.Name.LocalName == "Workflow" &&
                e.Name.NamespaceName.StartsWith(DataverseWorkflowActivitiesPrefix, StringComparison.Ordinal));
            if (!hasWorkflowBody)
                return new XamlValidationResult(false,
                    "Classic workflow XAML must contain a Dataverse <mxswa:Workflow> body using namespace 'clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow'.");

            var hasInlineCode = root.Descendants().Any(e =>
                string.Equals(e.Name.LocalName, "Code", StringComparison.OrdinalIgnoreCase));
            if (hasInlineCode)
                return new XamlValidationResult(false,
                    "Classic workflow XAML must not contain inline <x:Code> blocks.");

            var preview = new WorkflowEntry
            {
                WorkflowId = "validation-preview",
                Name = "Validation Preview",
                PrimaryEntity = primaryEntity
            };
            WorkflowXamlDecompiler.Decompile(trimmed, preview);

            if (string.IsNullOrWhiteSpace(preview.XamlParseStatus) ||
                preview.XamlParseStatus.StartsWith("parse error", StringComparison.OrdinalIgnoreCase) ||
                preview.XamlParseStatus.Equals("invalid xaml", StringComparison.OrdinalIgnoreCase) ||
                preview.XamlParseStatus.Equals("no xaml", StringComparison.OrdinalIgnoreCase))
            {
                return new XamlValidationResult(false,
                    $"Classic workflow XAML failed structural verification (xamlParseStatus='{preview.XamlParseStatus}').",
                    preview.XamlParseStatus,
                    preview.Steps?.Count ?? 0,
                    preview.ParseIssues);
            }

            var runtimeIssues = ValidateWorkflowRuntimeCompatibility(root);
            if (runtimeIssues.Count > 0)
            {
                var allIssues = new List<WorkflowParseIssue>(runtimeIssues);
                if (preview.ParseIssues is { Count: > 0 })
                    allIssues.AddRange(preview.ParseIssues);
                var summary = string.Join(" ", runtimeIssues.Select(i => i.Message));
                return new XamlValidationResult(
                    false,
                    $"Classic workflow XAML is not compatible with the Dataverse Workflow Runtime Engine ({runtimeIssues.Count} issue(s)): {summary}",
                    "invalid xaml",
                    preview.Steps?.Count ?? 0,
                    allIssues);
            }

            return new XamlValidationResult(
                true,
                null,
                preview.XamlParseStatus,
                preview.Steps?.Count ?? 0,
                preview.ParseIssues);
        }

        private static List<WorkflowParseIssue> ValidateWorkflowRuntimeCompatibility(XElement root)
        {
            var issues = new List<WorkflowParseIssue>();

            foreach (var element in root.Descendants())
            {
                var local = element.Name.LocalName;
                var aqn = element.Attribute("AssemblyQualifiedName")?.Value ?? "";
                var displayName = element.Attribute("DisplayName")?.Value;

                // 1. EvaluateCondition: ConditionOperator must use clr-namespace:Microsoft.Xrm.Sdk.Query
                var isEvaluateCondition =
                    string.Equals(local, "EvaluateCondition", StringComparison.Ordinal) ||
                    (string.Equals(local, "ActivityReference", StringComparison.Ordinal) &&
                     aqn.Contains("EvaluateCondition", StringComparison.Ordinal));
                if (isEvaluateCondition)
                {
                    var opArgs = element.Descendants()
                        .Where(d => string.Equals(d.Name.LocalName, "InArgument", StringComparison.Ordinal))
                        .Where(d =>
                        {
                            var key = d.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
                            var typeArgs = d.Attributes().FirstOrDefault(a => a.Name.LocalName == "TypeArguments")?.Value;
                            var parentLocal = d.Parent?.Name.LocalName ?? "";
                            return string.Equals(key, "ConditionOperator", StringComparison.Ordinal)
                                || string.Equals(parentLocal, "EvaluateCondition.ConditionOperator", StringComparison.Ordinal)
                                || (!string.IsNullOrWhiteSpace(typeArgs) &&
                                    (string.Equals(typeArgs.Trim(), "ConditionOperator", StringComparison.Ordinal) ||
                                     typeArgs.Trim().EndsWith(":ConditionOperator", StringComparison.Ordinal)));
                        });

                    foreach (var opArg in opArgs)
                    {
                        var typeArgs = opArg.Attributes().FirstOrDefault(a => a.Name.LocalName == "TypeArguments")?.Value?.Trim();
                        if (string.IsNullOrWhiteSpace(typeArgs))
                        {
                            issues.Add(new WorkflowParseIssue
                            {
                                Code = "INVALID_CONDITION_OPERATOR_NAMESPACE",
                                SourceDisplayName = displayName,
                                SourceActivityType = "EvaluateCondition",
                                Message = "EvaluateCondition ConditionOperator <InArgument> is missing x:TypeArguments=\"mxsq:ConditionOperator\" (mapped to 'clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk')."
                            });
                            continue;
                        }

                        var colonIdx = typeArgs.IndexOf(':');
                        var prefix = colonIdx > 0 ? typeArgs[..colonIdx] : "";
                        var typeName = colonIdx >= 0 ? typeArgs[(colonIdx + 1)..] : typeArgs;
                        var resolvedNs = !string.IsNullOrEmpty(prefix)
                            ? opArg.GetNamespaceOfPrefix(prefix)?.NamespaceName
                            : null;

                        if (!string.Equals(typeName, "ConditionOperator", StringComparison.Ordinal) ||
                            string.IsNullOrWhiteSpace(resolvedNs) ||
                            !resolvedNs.StartsWith(DataverseQueryNamespacePrefix, StringComparison.Ordinal))
                        {
                            issues.Add(new WorkflowParseIssue
                            {
                                Code = "INVALID_CONDITION_OPERATOR_NAMESPACE",
                                SourceDisplayName = displayName,
                                SourceActivityType = "EvaluateCondition",
                                Message = $"EvaluateCondition uses x:TypeArguments=\"{typeArgs}\" (resolved namespace '{resolvedNs ?? "(undeclared)"}'). ConditionOperator lives in 'clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk', not Microsoft.Xrm.Sdk.Workflow.Activities. Declare xmlns:mxsq=\"clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk\" on <Activity> and set x:TypeArguments=\"mxsq:ConditionOperator\"."
                            });
                        }
                    }
                }

                // 2. ConditionSequence: must define <x:Boolean x:Key="ContainsElseBranch"> inside ActivityReference.Properties
                var isConditionSequence =
                    string.Equals(local, "ActivityReference", StringComparison.Ordinal) &&
                    aqn.Contains(".ConditionSequence", StringComparison.Ordinal);
                if (isConditionSequence)
                {
                    var propsEl = element.Elements().FirstOrDefault(e => e.Name.LocalName == "ActivityReference.Properties");
                    var hasContainsElseBranch = propsEl?.Elements().Any(p =>
                        string.Equals(p.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value, "ContainsElseBranch", StringComparison.Ordinal)) == true;
                    if (!hasContainsElseBranch)
                    {
                        issues.Add(new WorkflowParseIssue
                        {
                            Code = "MISSING_CONTAINS_ELSE_BRANCH",
                            SourceDisplayName = displayName,
                            SourceActivityType = "ConditionSequence",
                            Message = "ConditionSequence is missing required property <x:Boolean x:Key=\"ContainsElseBranch\">False</x:Boolean> (or True when an Else branch is present) inside <mxswa:ActivityReference.Properties>."
                        });
                    }
                }

                // 3. ConditionBranch: reject unsupported property keys (e.g. x:Key="Description") inside ActivityReference.Properties
                var isConditionBranch =
                    string.Equals(local, "ActivityReference", StringComparison.Ordinal) &&
                    aqn.Contains(".ConditionBranch", StringComparison.Ordinal);
                if (isConditionBranch)
                {
                    var propsEl = element.Elements().FirstOrDefault(e => e.Name.LocalName == "ActivityReference.Properties");
                    if (propsEl != null)
                    {
                        foreach (var propChild in propsEl.Elements())
                        {
                            var key = propChild.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
                            if (!string.IsNullOrWhiteSpace(key) && !AllowedConditionBranchPropertyKeys.Contains(key))
                            {
                                issues.Add(new WorkflowParseIssue
                                {
                                    Code = "UNSUPPORTED_CONDITION_BRANCH_PROPERTY",
                                    SourceDisplayName = displayName,
                                    SourceActivityType = "ConditionBranch",
                                    Message = $"ConditionBranch has unsupported property x:Key=\"{key}\" (<{propChild.Name.LocalName} x:Key=\"{key}\">). Remove it from <mxswa:ActivityReference.Properties> (supported keys: {string.Join(", ", AllowedConditionBranchPropertyKeys)})."
                                });
                            }
                        }
                    }
                }
            }

            return issues;
        }

        private static CallToolResult BuildXamlError(string action, string entityName, Guid? id, XamlValidationResult validation) =>
            McpToolResults.Error(
                validation.Error ?? "Classic workflow XAML is invalid.",
                "Provide valid exported Dataverse WF4 XAML (<Activity xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\"> with <mxswa:Workflow>). Free-form DSL is not accepted.",
                new
                {
                    resource = "workflow",
                    action,
                    valid = false,
                    status = "invalid_xaml",
                    id,
                    entityName,
                    xamlParseStatus = validation.ParseStatus,
                    parseIssues = validation.ParseIssues?.Count > 0 ? validation.ParseIssues : null
                });

        private static (Entity? Entity, CallToolResult? Error) LoadWorkflow(
            IOrganizationService orgService,
            Guid id,
            ColumnSet columns,
            string label)
        {
            try
            {
                var entity = orgService.Retrieve("workflow", id, columns);
                if (entity == null)
                    return (null, McpToolResults.Error($"{label} '{id:D}' was not found."));
                return (entity, null);
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return (null, McpToolResults.Error(
                    $"{label} '{id:D}' was not found.",
                    "Use inspect_automation(resource='workflows') to verify the workflowid."));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return (null, McpToolResults.Error($"Failed to load {label} '{id:D}': {ex.Message}"));
            }
        }

        private static (string? LogicalName, CallToolResult? Error) ResolveEntityForAuthoring(
            IOrganizationService orgService,
            string entityNameInput,
            string action)
        {
            var entityRes = DisplayNameFirstResolver.ResolveEntity(
                orgService,
                entityNameInput.Trim(),
                $"manage_logic(resource='workflow', action='{action}')");
            if (!entityRes.IsSuccess)
                return (null, McpToolResults.Error(entityRes.Error.Split("\r\n")[0]));
            return (entityRes.Value.LogicalName, null);
        }

        private static CallToolResult? VerifyEntityMatchesExisting(
            IOrganizationService orgService,
            string entityNameInput,
            string existingPrimaryEntity,
            Guid workflowId,
            string action)
        {
            var trimmed = entityNameInput.Trim();
            if (string.Equals(trimmed, existingPrimaryEntity, StringComparison.OrdinalIgnoreCase))
                return null;

            var resolved = DisplayNameFirstResolver.ResolveEntity(
                orgService,
                trimmed,
                $"manage_logic(resource='workflow', action='{action}')");
            var resolvedLogical = resolved.IsSuccess ? resolved.Value.LogicalName : trimmed;

            if (string.Equals(resolvedLogical, existingPrimaryEntity, StringComparison.OrdinalIgnoreCase))
                return null;

            return McpToolResults.Error(
                $"Classic workflow '{workflowId:D}' belongs to table '{existingPrimaryEntity}', not '{resolvedLogical}'. Primary entity cannot be changed or mismatched.",
                details: new
                {
                    resource = "workflow",
                    action,
                    status = "blocked_entity_mismatch",
                    id = workflowId,
                    expectedEntity = existingPrimaryEntity,
                    requestedEntity = resolvedLogical
                });
        }

        private static bool TryParseMode(string? raw, out int? value, out string? error)
        {
            value = null;
            error = null;
            if (string.IsNullOrWhiteSpace(raw)) return true;

            switch (raw.Trim().ToLowerInvariant())
            {
                case "background":
                case "async":
                case "asynchronous":
                case "0":
                    value = BackgroundMode;
                    return true;
                case "realtime":
                case "real-time":
                case "sync":
                case "synchronous":
                case "1":
                    value = RealTimeMode;
                    return true;
                default:
                    error = $"Invalid workflow mode '{raw.Trim()}'. Valid values: 'background' (0) or 'realtime' (1).";
                    return false;
            }
        }

        private static bool TryParseScope(string? raw, out int? value, out string? error)
        {
            value = null;
            error = null;
            if (string.IsNullOrWhiteSpace(raw)) return true;

            var normalized = raw.Trim().ToLowerInvariant().Replace("_", "").Replace("-", "").Replace(" ", "").Replace(":", "");
            switch (normalized)
            {
                case "user":
                case "1":
                    value = 1;
                    return true;
                case "businessunit":
                case "bu":
                case "2":
                    value = 2;
                    return true;
                case "parentchildbusinessunits":
                case "parentchild":
                case "3":
                    value = 3;
                    return true;
                case "organization":
                case "org":
                case "4":
                    value = 4;
                    return true;
                default:
                    error = $"Invalid workflow scope '{raw.Trim()}'. Valid values: 'user' (1), 'business_unit' (2), 'parent_child_business_units' (3), or 'organization' (4).";
                    return false;
            }
        }

        private static int? Option(Entity row, string attribute) =>
            row.GetAttributeValue<OptionSetValue>(attribute)?.Value;

        private static string? GetRowVersion(Entity row) =>
            !string.IsNullOrWhiteSpace(row.RowVersion)
                ? row.RowVersion
                : row.GetAttributeValue<long?>("versionnumber")?.ToString(CultureInfo.InvariantCulture);

        private static string? StateName(int? state) => state switch
        {
            DraftState => "draft",
            ActivatedState => "active",
            SuspendedState => "suspended",
            _ => null
        };

        private static string? ModeLabel(int? mode) => mode switch
        {
            BackgroundMode => "background",
            RealTimeMode => "realtime",
            _ => null
        };

        private static string? ScopeLabel(int? scope) => scope switch
        {
            1 => "user",
            2 => "business_unit",
            3 => "parent_child_business_units",
            4 => "organization",
            _ => null
        };

        private static string? RunAsLabel(int? runAs) => runAs switch
        {
            OwnerRunAs => "owner",
            CallingUserRunAs => "calling_user",
            _ => null
        };

        private sealed record WorkflowTriggerOptions(
            bool? TriggerOnCreate,
            bool? TriggerOnDelete,
            bool HasTriggerOnUpdateAttributeList,
            string? TriggerOnUpdateAttributeList,
            bool? Subprocess,
            int? RunAs,
            bool? AsyncAutoDelete,
            bool? SyncWorkflowLogOnFailure)
        {
            public bool HasAny =>
                TriggerOnCreate.HasValue ||
                TriggerOnDelete.HasValue ||
                HasTriggerOnUpdateAttributeList ||
                Subprocess.HasValue ||
                RunAs.HasValue ||
                AsyncAutoDelete.HasValue ||
                SyncWorkflowLogOnFailure.HasValue;
        }

        private static bool TryParseTriggerOptions(McpPayload payload, out WorkflowTriggerOptions options, out string? error)
        {
            options = new WorkflowTriggerOptions(null, null, false, null, null, null, null, null);
            error = null;

            if (!TryParseOptionalBool(payload, "triggeroncreate", out var triggerOnCreate, out error))
                return false;
            if (!TryParseOptionalBool(payload, "triggerondelete", out var triggerOnDelete, out error))
                return false;
            if (!TryParseOptionalBool(payload, "subprocess", out var subprocess, out error))
                return false;
            if (!TryParseOptionalBool(payload, "asyncautodelete", out var asyncAutoDelete, out error))
                return false;
            if (!TryParseOptionalBool(payload, "syncworkflowlogonfailure", out var syncWorkflowLogOnFailure, out error))
                return false;

            if (!TryParseRunAs(payload.GetNullableString("runas"), out var runAs, out error))
                return false;

            var hasUpdateAttributes = payload.HasKey("triggeronupdateattributelist");
            string? normalizedUpdateAttributes = null;
            if (hasUpdateAttributes)
            {
                var rawUpdateAttributes = payload.GetNullableString("triggeronupdateattributelist");
                if (!TryNormalizeUpdateAttributeList(rawUpdateAttributes, out normalizedUpdateAttributes, out error))
                    return false;
            }

            options = new WorkflowTriggerOptions(
                triggerOnCreate,
                triggerOnDelete,
                hasUpdateAttributes,
                normalizedUpdateAttributes,
                subprocess,
                runAs,
                asyncAutoDelete,
                syncWorkflowLogOnFailure);
            return true;
        }

        private static bool TryParseOptionalBool(McpPayload payload, string key, out bool? value, out string? error)
        {
            value = null;
            error = null;
            try
            {
                value = payload.GetNullableBool(key);
                return true;
            }
            catch (ArgumentException ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool TryParseRunAs(string? raw, out int? value, out string? error)
        {
            value = null;
            error = null;
            if (string.IsNullOrWhiteSpace(raw)) return true;

            var normalized = raw.Trim().ToLowerInvariant().Replace("_", "").Replace("-", "").Replace(" ", "");
            switch (normalized)
            {
                case "owner":
                case "0":
                    value = OwnerRunAs;
                    return true;
                case "callinguser":
                case "1":
                    value = CallingUserRunAs;
                    return true;
                default:
                    error = $"Invalid workflow runas '{raw.Trim()}'. Valid values: 'owner' (0) or 'calling_user' (1).";
                    return false;
            }
        }

        private static bool TryNormalizeUpdateAttributeList(string? raw, out string? normalized, out string? error)
        {
            normalized = null;
            error = null;
            if (string.IsNullOrWhiteSpace(raw))
                return true;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cleaned = new List<string>();
            foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var attr = part.Trim().ToLowerInvariant();
                if (attr.Length == 0) continue;
                for (var i = 0; i < attr.Length; i++)
                {
                    var ch = attr[i];
                    if (!((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '_'))
                    {
                        error = $"Invalid attribute logical name '{part.Trim()}' in payload.triggeronupdateattributelist. Use comma-separated logical names (letters, digits, underscores).";
                        return false;
                    }
                }
                if (seen.Add(attr))
                    cleaned.Add(attr);
            }

            normalized = cleaned.Count == 0 ? null : string.Join(",", cleaned);
            return true;
        }

        private static string CategoryLabel(int? category) => category switch
        {
            0 => "Classic Workflow (0)",
            1 => "Dialog (1)",
            2 => "Business Rule (2)",
            3 => "Action (3)",
            4 => "Business Process Flow (4)",
            5 => "Cloud Flow (5)",
            6 => "Desktop Flow (6)",
            _ => category?.ToString(CultureInfo.InvariantCulture) ?? "unknown"
        };
    }
}
