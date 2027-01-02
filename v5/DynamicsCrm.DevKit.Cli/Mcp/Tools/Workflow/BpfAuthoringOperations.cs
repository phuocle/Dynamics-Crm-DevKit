#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow
{
    /// <summary>
    /// SDK-native Business Process Flow (workflow category=4, type=1) authoring &amp; cloning
    /// (create_definition, update_definition) and backing-entity security role assignment
    /// (assign_roles, revoke_roles) directly via IOrganizationService.
    /// Keeps L387.1 direct stage mutation guards and L387.3 undo-after-delete blocks intact.
    /// </summary>
    internal static class BpfAuthoringOperations
    {
        private const int BpfCategory = 4;
        private const int DefinitionType = 1;
        private const int DraftState = 0;
        private const int ActivatedState = 1;
        private const int DraftStatus = 1;
        private const int ActivatedStatus = 2;
        private const int WorkflowComponentType = 29;
        private const int StandardBusinessProcessType = 0;

        private static readonly Regex UniqueNamePattern = new(@"^[a-z][a-z0-9]{1,7}_[a-z0-9_]+$", RegexOptions.Compiled);

        internal static readonly string[] BpfPrivilegePrefixes =
        [
            "prvCreate",
            "prvRead",
            "prvWrite",
            "prvDelete",
            "prvAppend",
            "prvAppendTo"
        ];

        public static readonly string[] DefinitionPayloadKeys =
        [
            "definition",
            "definition_json",
            "xaml",
            "clientdata",
            "uniquename",
            "description",
            "preserve_id",
            "activate",
            "expected_version"
        ];

        public static readonly string[] RolePayloadKeys =
        [
            "backing_entity",
            "role_ids",
            "role_names",
            "depth"
        ];

        private static readonly ColumnSet BpfReadColumns = new(
            "workflowid", "name", "uniquename", "category", "type", "ismanaged",
            "primaryentity", "statecode", "statuscode", "businessprocesstype",
            "description", "versionnumber", "xaml", "clientdata");

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? id,
            string? name,
            string? entityName,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser = null)
        {
            ArgumentNullException.ThrowIfNull(conn);
            ArgumentNullException.ThrowIfNull(payload);

            var normalized = action?.Trim().ToLowerInvariant() ?? "";
            return normalized switch
            {
                "create_definition" => CreateDefinition(conn, id, name, entityName, solutionName, payload, cancellationToken),
                "update_definition" => UpdateDefinition(conn, id, name, entityName, solutionName, payload, cancellationToken),
                "assign_roles" => await MutateRolesAsync(conn, id, name, payload, assign: true, askUser, cancellationToken).ConfigureAwait(false),
                "revoke_roles" => await MutateRolesAsync(conn, id, name, payload, assign: false, askUser, cancellationToken).ConfigureAwait(false),
                _ => McpToolResults.Error(
                    $"Unsupported BPF authoring action '{action}'.",
                    "Valid BPF authoring actions: 'create_definition', 'update_definition', 'assign_roles', 'revoke_roles'.")
            };
        }

        private static CallToolResult CreateDefinition(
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
                return McpToolResults.Error("bpf 'create_definition' does not accept id. Use payload.preserve_id to preserve a source GUID.");

            if (string.IsNullOrWhiteSpace(name))
                return McpToolResults.Error("name is required for bpf 'create_definition'.");

            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name is required for bpf 'create_definition'.");

            var definitionJson = BpfGraphOperations.ExtractDefinitionJson(payload);
            var hasDefinition = !string.IsNullOrWhiteSpace(definitionJson);
            var xaml = payload.GetNullableString("xaml");
            var clientData = payload.GetNullableString("clientdata");
            var hasRaw = !string.IsNullOrWhiteSpace(xaml) || !string.IsNullOrWhiteSpace(clientData);
            var uniqueName = payload.GetNullableString("uniquename")?.Trim().ToLowerInvariant();
            var description = payload.GetNullableString("description");
            var preserveIdRaw = payload.GetNullableString("preserve_id");
            var activate = payload.GetNullableBool("activate") ?? false;

            if (hasDefinition && hasRaw)
                return McpToolResults.Error(
                    "Cannot combine payload.definition / payload.definition_json with raw payload.xaml or payload.clientdata. Provide either a structured definition or raw xaml/clientdata.");

            if (!hasDefinition && string.IsNullOrWhiteSpace(xaml))
                return McpToolResults.Error("payload.definition (or payload.definition_json) or payload.xaml is required for bpf 'create_definition'.");

            if (!hasDefinition && !TryValidateXamlXml(xaml!, out var xamlError))
                return McpToolResults.Error(xamlError!);

            if (string.IsNullOrWhiteSpace(uniqueName) || !UniqueNamePattern.IsMatch(uniqueName))
                return McpToolResults.Error(
                    "payload.uniquename is required and must include a lowercase publisher prefix (e.g. 'con_salesbpf').");

            Guid? preserveId = null;
            if (!string.IsNullOrWhiteSpace(preserveIdRaw))
            {
                if (!Guid.TryParse(preserveIdRaw.Trim(), out var parsedPreserve) || parsedPreserve == Guid.Empty)
                    return McpToolResults.Error("payload.preserve_id must be a valid non-empty GUID.");
                preserveId = parsedPreserve;
            }

            var orgService = conn.OrgService;
            string? solutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var solRes = SolutionResolverHelper.Resolve(orgService, solutionName, requireUnmanaged: true);
                if (!solRes.IsSuccess)
                    return McpToolResults.Error(solRes.Error);
                solutionUniqueName = solRes.UniqueName;
                if (!string.IsNullOrWhiteSpace(solRes.Prefix))
                {
                    var expectedPrefix = solRes.Prefix.Trim().TrimEnd('_').ToLowerInvariant() + "_";
                    if (!uniqueName.StartsWith(expectedPrefix, StringComparison.Ordinal))
                        return McpToolResults.Error(
                            $"payload.uniquename '{uniqueName}' must start with solution publisher prefix '{expectedPrefix}'.");
                }
            }

            var primaryEntity = entityName.Trim().ToLowerInvariant();
            var trimmedName = name.Trim();

            int? stageCount = null;
            int? stepCount = null;
            if (hasDefinition)
            {
                var compiled = BpfDefinitionCompiler.Compile(
                    orgService,
                    definitionJson!,
                    primaryEntity,
                    workflowTitle: trimmedName,
                    workflowEntityId: preserveId,
                    workflowDescription: description);
                if (!compiled.IsSuccess)
                    return McpToolResults.Error(compiled.Error!);
                xaml = compiled.Xaml;
                clientData = compiled.ClientData;
                stageCount = compiled.StageCount;
                stepCount = compiled.StepCount;
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would CREATE BPF '{trimmedName}' (uniquename='{uniqueName}') on '{primaryEntity}' via SDK (activate={activate}).",
                    new
                    {
                        resource = "bpf",
                        action = "create_definition",
                        status = "not_executed",
                        name = trimmedName,
                        uniqueName,
                        entityName = primaryEntity,
                        stageCount,
                        stepCount,
                        activate,
                        preserveId,
                        solutionUniqueName,
                        env = conn.EnvFolderName
                    });
            }

            var entity = new Entity("workflow")
            {
                ["name"] = trimmedName,
                ["uniquename"] = uniqueName,
                ["category"] = new OptionSetValue(BpfCategory),
                ["type"] = new OptionSetValue(DefinitionType),
                ["businessprocesstype"] = new OptionSetValue(StandardBusinessProcessType),
                ["statecode"] = new OptionSetValue(DraftState),
                ["statuscode"] = new OptionSetValue(DraftStatus),
                ["primaryentity"] = primaryEntity,
                ["mode"] = new OptionSetValue(0),
                ["scope"] = new OptionSetValue(4),
                ["xaml"] = xaml!.Trim()
            };
            if (!string.IsNullOrWhiteSpace(clientData))
                entity["clientdata"] = clientData.Trim();
            if (!string.IsNullOrWhiteSpace(description))
                entity["description"] = description;

            GuidPreservationDecision? guidDecision = null;
            if (preserveId.HasValue)
                guidDecision = GuidPreservationHelper.ApplyCreateId(orgService, entity, preserveId.Value);

            Guid createdId;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                createdId = DataverseMutationExecutor.Create(conn.Context, orgService, entity);
                if (createdId == Guid.Empty)
                    return McpToolResults.Error($"Dataverse returned an empty workflow ID when creating BPF '{trimmedName}'.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Failed to create BPF '{trimmedName}' via SDK: {ex.Message}");
            }

            SolutionComponentCreateResult? solutionResult = null;
            if (!string.IsNullOrWhiteSpace(solutionUniqueName))
            {
                solutionResult = SolutionComponentCreateHelper.AddExistingComponent(
                    conn.Context, orgService, createdId, WorkflowComponentType, solutionUniqueName);
            }

            string? activationWarning = null;
            var activated = false;
            if (activate)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    DataverseMutationExecutor.Execute(
                        conn.Context,
                        orgService,
                        new SetStateRequest
                        {
                            EntityMoniker = new EntityReference("workflow", createdId),
                            State = new OptionSetValue(ActivatedState),
                            Status = new OptionSetValue(ActivatedStatus)
                        });
                    activated = true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    activationWarning = $"BPF was created in Draft, but activation failed: {ex.Message}";
                }
            }

            return McpToolResults.Success(
                activated
                    ? $"Created and activated BPF '{trimmedName}' ({createdId:D}, uniquename='{uniqueName}') on '{primaryEntity}' via SDK."
                    : $"Created Draft BPF '{trimmedName}' ({createdId:D}, uniquename='{uniqueName}') on '{primaryEntity}' via SDK.",
                new
                {
                    resource = "bpf",
                    action = "create_definition",
                    status = activated ? "created_active" : "created_draft",
                    id = createdId,
                    name = trimmedName,
                    uniqueName,
                    entityName = primaryEntity,
                    stageCount,
                    stepCount,
                    activated,
                    activationWarning,
                    guidPreserved = guidDecision?.Preserve,
                    guidPreservationReason = guidDecision?.Reason,
                    solutionUniqueName = solutionResult?.SolutionUniqueName,
                    addedToSolution = solutionResult?.IsAddToSolution,
                    solutionWarning = solutionResult?.AddToSolutionWarning,
                    env = conn.EnvFolderName
                });
        }

        private static CallToolResult UpdateDefinition(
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
                return McpToolResults.Error("id must be a non-empty BPF workflow GUID for 'update_definition'.");

            var definitionJson = BpfGraphOperations.ExtractDefinitionJson(payload);
            var hasDefinition = !string.IsNullOrWhiteSpace(definitionJson);
            var xaml = payload.GetNullableString("xaml");
            var clientData = payload.GetNullableString("clientdata");
            var hasRaw = !string.IsNullOrWhiteSpace(xaml) || !string.IsNullOrWhiteSpace(clientData);
            var uniqueName = payload.GetNullableString("uniquename")?.Trim().ToLowerInvariant();
            var expectedVersion = payload.GetNullableString("expected_version");
            var activateParam = payload.GetNullableBool("activate");
            var hasDescription = payload.HasKey("description");
            var description = hasDescription ? payload.GetNullableString("description") : null;

            if (hasDefinition && hasRaw)
                return McpToolResults.Error(
                    "Cannot combine payload.definition / payload.definition_json with raw payload.xaml or payload.clientdata. Provide either a structured definition or raw xaml/clientdata.");

            if (!hasDefinition &&
                string.IsNullOrWhiteSpace(xaml) &&
                string.IsNullOrWhiteSpace(clientData) &&
                string.IsNullOrWhiteSpace(uniqueName) &&
                string.IsNullOrWhiteSpace(name) &&
                !hasDescription)
                return McpToolResults.Error(
                    "bpf 'update_definition' requires at least one field to update (payload.definition, payload.definition_json, payload.xaml, payload.clientdata, payload.uniquename, name, or payload.description).");

            if (!hasDefinition && !string.IsNullOrWhiteSpace(xaml) && !TryValidateXamlXml(xaml, out var xamlError))
                return McpToolResults.Error(xamlError!);

            if (!string.IsNullOrWhiteSpace(uniqueName) && !UniqueNamePattern.IsMatch(uniqueName))
                return McpToolResults.Error(
                    "payload.uniquename must include a lowercase publisher prefix (e.g. 'con_salesbpf').");

            var orgService = conn.OrgService;
            Entity existing;
            try
            {
                existing = orgService.Retrieve("workflow", workflowId, BpfReadColumns);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Failed to load BPF '{workflowId:D}': {ex.Message}");
            }

            var category = existing.GetAttributeValue<OptionSetValue>("category")?.Value;
            if (category != BpfCategory)
                return McpToolResults.Error($"Workflow '{workflowId:D}' has category={category?.ToString() ?? "null"}, expected BPF (4).");

            if (existing.GetAttributeValue<bool>("ismanaged"))
                return McpToolResults.Error($"BPF '{workflowId:D}' is managed and cannot be updated directly.");

            var stateCode = existing.GetAttributeValue<OptionSetValue>("statecode")?.Value;
            if (stateCode is not (DraftState or ActivatedState))
                return McpToolResults.Error(
                    $"BPF '{workflowId:D}' is in unsupported state (statecode={stateCode?.ToString() ?? "null"}). Expected Draft (0) or Active (1).");

            var wasActive = stateCode == ActivatedState;
            var shouldActivate = activateParam ?? wasActive;

            var currentVersion = !string.IsNullOrWhiteSpace(existing.RowVersion)
                ? existing.RowVersion
                : existing.GetAttributeValue<long?>("versionnumber")?.ToString(CultureInfo.InvariantCulture);

            if (!string.IsNullOrWhiteSpace(expectedVersion) &&
                !string.Equals(expectedVersion.Trim(), currentVersion, StringComparison.Ordinal))
            {
                return McpToolResults.Error(
                    $"Version mismatch on BPF '{workflowId:D}': expected '{expectedVersion.Trim()}', actual '{currentVersion ?? "unknown"}'.");
            }

            int? stageCount = null;
            int? stepCount = null;
            if (hasDefinition)
            {
                var fallbackEntity = existing.GetAttributeValue<string>("primaryentity") ?? entityName;
                var compiled = BpfDefinitionCompiler.Compile(
                    orgService,
                    definitionJson!,
                    fallbackEntity,
                    existing.GetAttributeValue<string>("xaml"),
                    existing.GetAttributeValue<string>("clientdata"),
                    workflowTitle: !string.IsNullOrWhiteSpace(name) ? name.Trim() : existing.GetAttributeValue<string>("name"),
                    workflowEntityId: workflowId,
                    workflowDescription: hasDescription ? description : existing.GetAttributeValue<string>("description"));
                if (!compiled.IsSuccess)
                    return McpToolResults.Error(compiled.Error!);
                xaml = compiled.Xaml;
                clientData = compiled.ClientData;
                stageCount = compiled.StageCount;
                stepCount = compiled.StepCount;
            }

            var updatedFields = new List<string>();
            var target = new Entity("workflow", workflowId);
            if (!string.IsNullOrWhiteSpace(name))
            {
                target["name"] = name.Trim();
                updatedFields.Add("name");
            }
            if (!string.IsNullOrWhiteSpace(uniqueName))
            {
                target["uniquename"] = uniqueName;
                updatedFields.Add("uniquename");
            }
            if (hasDescription)
            {
                target["description"] = description ?? "";
                updatedFields.Add("description");
            }
            if (!string.IsNullOrWhiteSpace(xaml))
            {
                target["xaml"] = xaml.Trim();
                updatedFields.Add("xaml");
            }
            if (!string.IsNullOrWhiteSpace(clientData))
            {
                target["clientdata"] = clientData.Trim();
                updatedFields.Add("clientdata");
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                var drySummary = wasActive
                    ? shouldActivate
                        ? $"Would DEACTIVATE, UPDATE, and REACTIVATE BPF '{workflowId:D}' (fields: {string.Join(", ", updatedFields)})."
                        : $"Would DEACTIVATE and UPDATE BPF '{workflowId:D}' leaving it in Draft (fields: {string.Join(", ", updatedFields)})."
                    : shouldActivate
                        ? $"Would UPDATE and ACTIVATE Draft BPF '{workflowId:D}' (fields: {string.Join(", ", updatedFields)})."
                        : $"Would UPDATE Draft BPF '{workflowId:D}' (fields: {string.Join(", ", updatedFields)}).";
                return McpToolResults.DryRun(
                    drySummary,
                    new
                    {
                        resource = "bpf",
                        action = "update_definition",
                        status = "not_executed",
                        id = workflowId,
                        updatedFields,
                        stageCount,
                        stepCount,
                        wasActive,
                        willReactivate = shouldActivate,
                        targetState = shouldActivate ? "active" : "draft"
                    });
            }

            if (wasActive)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    DataverseMutationExecutor.Execute(
                        conn.Context,
                        orgService,
                        new SetStateRequest
                        {
                            EntityMoniker = new EntityReference("workflow", workflowId),
                            State = new OptionSetValue(DraftState),
                            Status = new OptionSetValue(DraftStatus)
                        });
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Error($"Failed to deactivate Active BPF '{workflowId:D}' before updating definition: {ex.Message}");
                }
            }

            var updateRequest = new UpdateRequest { Target = target };
            if (!wasActive && !string.IsNullOrWhiteSpace(currentVersion))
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
                if (wasActive)
                {
                    try
                    {
                        DataverseMutationExecutor.Execute(
                            conn.Context,
                            orgService,
                            new SetStateRequest
                            {
                                EntityMoniker = new EntityReference("workflow", workflowId),
                                State = new OptionSetValue(ActivatedState),
                                Status = new OptionSetValue(ActivatedStatus)
                            });
                        return McpToolResults.Error(
                            $"Failed to update BPF '{workflowId:D}': {ex.Message} The BPF was automatically reactivated back to Active state.");
                    }
                    catch (Exception rollbackEx) when (rollbackEx is not OperationCanceledException)
                    {
                        return McpToolResults.Error(
                            $"Failed to update BPF '{workflowId:D}': {ex.Message} Automatic rollback reactivation also failed ({rollbackEx.Message}); the BPF is currently left in Draft state.");
                    }
                }
                return McpToolResults.Error($"Failed to update BPF '{workflowId:D}': {ex.Message}");
            }

            SolutionComponentCreateResult? solutionResult = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var solRes = SolutionResolverHelper.Resolve(orgService, solutionName, requireUnmanaged: true);
                if (solRes.IsSuccess && !string.IsNullOrWhiteSpace(solRes.UniqueName))
                    solutionResult = SolutionComponentCreateHelper.AddExistingComponent(
                        conn.Context, orgService, workflowId, WorkflowComponentType, solRes.UniqueName);
            }

            var reactivated = false;
            if (shouldActivate)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    DataverseMutationExecutor.Execute(
                        conn.Context,
                        orgService,
                        new SetStateRequest
                        {
                            EntityMoniker = new EntityReference("workflow", workflowId),
                            State = new OptionSetValue(ActivatedState),
                            Status = new OptionSetValue(ActivatedStatus)
                        });
                    reactivated = true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var draftNotice = wasActive
                        ? " The BPF was auto-deactivated and updated, but reactivation failed; it is currently left in Draft state."
                        : " The BPF definition was updated, but activation failed; it is currently left in Draft state.";
                    return McpToolResults.Error($"Failed to activate BPF '{workflowId:D}': {ex.Message}{draftNotice}");
                }
            }

            var currentState = reactivated ? "active" : "draft";
            var status = reactivated ? "updated_active" : "updated_draft";
            var summary = (wasActive, reactivated) switch
            {
                (true, true) => $"Updated and reactivated BPF '{workflowId:D}' (fields: {string.Join(", ", updatedFields)}).",
                (false, true) => $"Updated and activated BPF '{workflowId:D}' (fields: {string.Join(", ", updatedFields)}).",
                (true, false) => $"Deactivated and updated BPF '{workflowId:D}' (left in Draft; fields: {string.Join(", ", updatedFields)}).",
                (false, false) => $"Updated Draft BPF '{workflowId:D}' (fields: {string.Join(", ", updatedFields)})."
            };

            return McpToolResults.Success(
                summary,
                new
                {
                    resource = "bpf",
                    action = "update_definition",
                    status,
                    id = workflowId,
                    updatedFields,
                    stageCount,
                    stepCount,
                    wasActive,
                    reactivated,
                    currentState,
                    solutionUniqueName = solutionResult?.SolutionUniqueName,
                    addedToSolution = solutionResult?.IsAddToSolution,
                    env = conn.EnvFolderName
                });
        }

        private static async Task<CallToolResult> MutateRolesAsync(
            ConnectionBundle conn,
            string? id,
            string? name,
            McpPayload payload,
            bool assign,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var actionName = assign ? "assign_roles" : "revoke_roles";

            if (!Guid.TryParse(id?.Trim(), out var wfId) || wfId == Guid.Empty)
                return McpToolResults.Error(
                    $"A valid BPF workflow id is required for '{actionName}' so the target backing entity can be verified.");

            var orgService = conn.OrgService;
            Entity bpfRow;
            try
            {
                bpfRow = orgService.Retrieve("workflow", wfId, new ColumnSet("uniquename", "name", "category"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Failed to load BPF '{wfId:D}': {ex.Message}");
            }

            if (bpfRow == null)
                return McpToolResults.Error($"BPF workflow '{wfId:D}' was not found.");

            var category = bpfRow.GetAttributeValue<OptionSetValue>("category")?.Value;
            if (category != BpfCategory)
                return McpToolResults.Error($"Workflow '{wfId:D}' is not a BPF (category={category?.ToString() ?? "null"}, expected 4).");

            var actualBackingEntity = bpfRow.GetAttributeValue<string>("uniquename")?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(actualBackingEntity))
                return McpToolResults.Error($"BPF '{wfId:D}' has no uniquename; cannot verify its backing entity.");

            var requestedBackingEntity = payload.GetNullableString("backing_entity")?.Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(requestedBackingEntity) &&
                !string.Equals(requestedBackingEntity, actualBackingEntity, StringComparison.OrdinalIgnoreCase))
            {
                return McpToolResults.Error(
                    $"payload.backing_entity '{requestedBackingEntity}' does not match BPF '{wfId:D}' backing entity '{actualBackingEntity}'. Refusing to mutate privileges on an unrelated entity.");
            }

            if (!TryParsePrivilegeDepth(payload.GetNullableString("depth"), out var depth, out var depthError))
                return McpToolResults.Error(depthError!);

            var roleIds = ResolveTargetRoleIds(orgService, payload, out var roleError);
            if (roleError != null)
                return McpToolResults.Error(roleError);

            var privilegeNames = BuildBackingEntityPrivilegeNames(actualBackingEntity);
            var privilegeRows = LoadPrivilegesByNames(orgService, privilegeNames);
            if (privilegeRows.Count == 0)
                return McpToolResults.Error(
                    $"No Dataverse privileges found for BPF backing entity '{actualBackingEntity}'. Ensure the BPF has been activated at least once so its backing table exists.");

            var foundSet = new HashSet<string>(privilegeRows.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
            var missingPrivileges = privilegeNames.Where(expected => !foundSet.Contains(expected)).ToArray();
            if (missingPrivileges.Length > 0)
                return McpToolResults.Error(
                    $"Incomplete BPF backing-entity privilege set for '{actualBackingEntity}'. Missing: {string.Join(", ", missingPrivileges)}. Refusing partial role mutation.");

            var bpfDisplayName = bpfRow.GetAttributeValue<string>("name") ?? actualBackingEntity;
            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would {(assign ? "ASSIGN" : "REVOKE")} {privilegeRows.Count} BPF privilege(s) on '{actualBackingEntity}' for {roleIds.Count} role(s).",
                    new
                    {
                        resource = "bpf",
                        action = actionName,
                        status = "not_executed",
                        id = wfId,
                        bpfName = bpfDisplayName,
                        backingEntity = actualBackingEntity,
                        roleIds = roleIds.Select(r => r.ToString("D")).ToArray(),
                        roleCount = roleIds.Count,
                        privileges = privilegeRows.Select(p => p.Name).ToArray(),
                        depth = depth.ToString()
                    });
            }

            var verb = assign ? "assign" : "revoke";
            var confirmMessage =
                $"{(assign ? "Assign" : "Revoke")} {privilegeRows.Count} BPF backing-entity privileges on '{actualBackingEntity}' (BPF '{bpfDisplayName}') " +
                $"for {roleIds.Count} security role(s) at depth '{depth}' in {conn.EnvFolderName}?";
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                conn.Context.ElicitationPolicy,
                confirmMessage,
                assign ? "confirmAssignBpfRoles" : "confirmRevokeBpfRoles",
                assign ? "Yes, assign BPF privileges" : "Yes, revoke BPF privileges",
                $"{verb} BPF '{actualBackingEntity}' privileges on {roleIds.Count} role(s)",
                cancelledResult: new
                {
                    resource = "bpf",
                    action = actionName,
                    status = "not_confirmed",
                    id = wfId,
                    backingEntity = actualBackingEntity
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null)
                return blocked;

            foreach (var roleId in roleIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (assign)
                {
                    var rolePrivileges = privilegeRows
                        .Select(p => new RolePrivilege((int)depth, p.PrivilegeId))
                        .ToArray();
                    DataverseMutationExecutor.Execute(
                        conn.Context,
                        orgService,
                        new AddPrivilegesRoleRequest
                        {
                            RoleId = roleId,
                            Privileges = rolePrivileges
                        });
                }
                else
                {
                    foreach (var priv in privilegeRows)
                    {
                        DataverseMutationExecutor.Execute(
                            conn.Context,
                            orgService,
                            new RemovePrivilegeRoleRequest
                            {
                                RoleId = roleId,
                                PrivilegeId = priv.PrivilegeId
                            });
                    }
                }
            }

            return McpToolResults.Success(
                $"{(assign ? "Assigned" : "Revoked")} {privilegeRows.Count} BPF privilege(s) on '{actualBackingEntity}' for {roleIds.Count} security role(s).",
                new
                {
                    resource = "bpf",
                    action = actionName,
                    status = assign ? "roles_assigned" : "roles_revoked",
                    id = wfId,
                    bpfName = bpfDisplayName,
                    backingEntity = actualBackingEntity,
                    roleIds = roleIds.Select(r => r.ToString("D")).ToArray(),
                    privileges = privilegeRows.Select(p => p.Name).ToArray(),
                    depth = depth.ToString(),
                    env = conn.EnvFolderName
                });
        }

        internal static string[] BuildBackingEntityPrivilegeNames(string backingEntityLogicalName)
        {
            var trimmed = backingEntityLogicalName.Trim();
            return BpfPrivilegePrefixes.Select(prefix => prefix + trimmed).ToArray();
        }

        private static List<(Guid PrivilegeId, string Name)> LoadPrivilegesByNames(
            IOrganizationService orgService,
            string[] privilegeNames)
        {
            var query = new QueryExpression("privilege")
            {
                NoLock = true,
                ColumnSet = new ColumnSet("privilegeid", "name"),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("name", ConditionOperator.In, privilegeNames.Cast<object>().ToArray()) }
                }
            };

            var entities = orgService.RetrieveMultiple(query)?.Entities;
            if (entities == null || entities.Count == 0)
                return [];

            return entities
                .Select(e => (e.Id, e.GetAttributeValue<string>("name") ?? ""))
                .Where(p => p.Id != Guid.Empty && !string.IsNullOrWhiteSpace(p.Item2))
                .OrderBy(p => p.Item2, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static List<Guid> ResolveTargetRoleIds(IOrganizationService orgService, McpPayload payload, out string? error)
        {
            error = null;
            var result = new List<Guid>();
            var seen = new HashSet<Guid>();

            var rawIds = payload.GetStringArray("role_ids");
            if (rawIds != null && rawIds.Length > 0)
            {
                var parsedIds = new List<Guid>();
                var parsedSet = new HashSet<Guid>();
                foreach (var raw in rawIds)
                {
                    if (!Guid.TryParse(raw?.Trim(), out var rid) || rid == Guid.Empty)
                    {
                        error = $"Invalid GUID '{raw}' in payload.role_ids.";
                        return [];
                    }
                    if (parsedSet.Add(rid))
                        parsedIds.Add(rid);
                }

                // R2-06: Verify EVERY requested role_id actually exists in Dataverse before any write
                var idQuery = new QueryExpression("role")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("roleid", "name"),
                    Criteria = new FilterExpression
                    {
                        Conditions = { new ConditionExpression("roleid", ConditionOperator.In, parsedIds.Cast<object>().ToArray()) }
                    }
                };
                var foundRows = orgService.RetrieveMultiple(idQuery)?.Entities;
                var foundIds = new HashSet<Guid>(foundRows?.Select(r => r.Id) ?? []);
                var missingIds = parsedIds.Where(id => !foundIds.Contains(id)).ToArray();
                if (missingIds.Length > 0)
                {
                    error = $"Security role ID(s) not found in Dataverse: {string.Join(", ", missingIds.Select(id => id.ToString("D")))}. Refusing partial role mutation.";
                    return [];
                }

                foreach (var rid in parsedIds)
                {
                    if (seen.Add(rid))
                        result.Add(rid);
                }
            }

            var rawNames = payload.GetStringArray("role_names");
            if (rawNames != null && rawNames.Length > 0)
            {
                var names = rawNames.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (names.Length > 0)
                {
                    var query = new QueryExpression("role")
                    {
                        NoLock = true,
                        ColumnSet = new ColumnSet("roleid", "name", "parentroleid"),
                        Criteria = new FilterExpression(LogicalOperator.And)
                        {
                            Conditions =
                            {
                                new ConditionExpression("name", ConditionOperator.In, names.Cast<object>().ToArray()),
                                new ConditionExpression("parentroleid", ConditionOperator.Null)
                            }
                        }
                    };
                    var roles = orgService.RetrieveMultiple(query)?.Entities;
                    var foundNames = new HashSet<string>(
                        roles?.Select(r => r.GetAttributeValue<string>("name") ?? "").Where(n => !string.IsNullOrWhiteSpace(n)) ?? [],
                        StringComparer.OrdinalIgnoreCase);
                    var missingNames = names.Where(n => !foundNames.Contains(n)).ToArray();
                    if (missingNames.Length > 0)
                    {
                        error = $"Security role name(s) not found in Dataverse: {string.Join(", ", missingNames)}. Refusing partial role mutation.";
                        return [];
                    }

                    if (roles != null)
                    {
                        foreach (var role in roles)
                        {
                            if (seen.Add(role.Id))
                                result.Add(role.Id);
                        }
                    }
                }
            }

            if (result.Count == 0)
                error = "Provide at least one valid role in payload.role_ids or payload.role_names.";

            return result;
        }

        private static bool TryParsePrivilegeDepth(string? raw, out PrivilegeDepth depth, out string? error)
        {
            error = null;
            depth = PrivilegeDepth.Global;
            if (string.IsNullOrWhiteSpace(raw)) return true;

            switch (raw.Trim().ToLowerInvariant())
            {
                case "basic":
                case "user":
                    depth = PrivilegeDepth.Basic;
                    return true;
                case "local":
                case "business_unit":
                case "bu":
                    depth = PrivilegeDepth.Local;
                    return true;
                case "deep":
                case "parent_child":
                    depth = PrivilegeDepth.Deep;
                    return true;
                case "global":
                case "organization":
                case "org":
                    depth = PrivilegeDepth.Global;
                    return true;
                default:
                    error = $"Invalid privilege depth '{raw.Trim()}'. Valid values: 'basic' (user), 'local' (business_unit), 'deep' (parent_child), or 'global' (organization).";
                    return false;
            }
        }

        private static bool TryValidateXamlXml(string xaml, out string? error)
        {
            error = null;
            try
            {
                var doc = XDocument.Parse(xaml);
                if (doc.Root == null)
                {
                    error = "payload.xaml must contain a root XML element.";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = $"Invalid BPF XAML XML: {ex.Message}";
                return false;
            }
        }
    }
}
