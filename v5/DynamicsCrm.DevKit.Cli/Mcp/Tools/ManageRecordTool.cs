using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Text.Json;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class ManageRecordTool : McpToolBase
    {
        private const string SupportedActions = "'create', 'read', 'update', 'delete', 'associate', 'disassociate', 'add_to_solution', 'remove_from_solution', 'list_solutions', 'add_solution_component'";
        private const string BypassBusinessLogicValue = "CustomSync,CustomAsync";
        internal const int ReadInlineByteLimit = 24 * 1024;
        internal const int ReadFieldCharLimit = 4 * 1024;
        private const int ReadFieldPreviewChars = 500;

        private readonly IOrganizationService _orgService;
        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;
        internal Func<ElicitRequestParams, System.Threading.CancellationToken, System.Threading.Tasks.Task<ElicitResult>> AskUser { get; set; }
        internal string EnvironmentLabel { get; init; }
        internal string WorkspaceFolder { get; init; }

        public ManageRecordTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context) : this(orgService, options, context, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ManageRecordTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        
        [Description(
            "Manage a single Dataverse record. Read-only actions are read and list_solutions. Mutations are create, update, delete (irreversible), associate, disassociate, add_to_solution, remove_from_solution, and add_solution_component. Record changes are live immediately.\n\n" +
            "For create, use solution_name to include a supported solution component, such as a connection reference, workflow (cloud flow), or security role, in an unmanaged solution.\n\n" +
            "Use add_to_solution or remove_from_solution with entity_name, record_id, and solution_name to change unmanaged solution membership for an existing connectionreference, workflow, or role. Both preserve the record.\n\n" +
            "Use list_solutions with entity_name and record_id to list managed and unmanaged solutions containing a connectionreference, workflow, or role.\n\n" +
            "Use add_solution_component with record_id (the component GUID or metadata ID), component_type (a name or integer ID), and solution_name to attach an existing unmanaged component to a custom unmanaged solution. Automatic inclusion of required components and subcomponents is disabled.\n\n" +
            "WHEN TO USE:\n" +
            "- Create / read / update / delete a single record by GUID\n" +
            "- Partial-update specific fields without rewriting whole record\n" +
            "- Associate/disassociate two records via an N:N relationship\n" +
            "- Verify a record before destructive changes\n\n" +
            "For field value formats, lookup targets and delete considerations, read docs://data_operations_guide before constructing fields_json.\n\n" +
            "RELATED TOOLS:\n" +
            "- inspect_metadata(resource='tables') → entity/attribute names before building fields_json\n" +
            "- query_data(mode='fetchxml') → find lookup GUIDs and record_id\n" +
            "- manage_data(resource='bulk') → bulk create or update multiple records\n" +
            "- execute_webapi → raw OData JSON/annotations")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            [Description(SupportedActions + ".")] string action = "",
            [Description("Entity logical name (e.g., 'account'). Omit for add_solution_component.")] string entity_name = "",
            [Description("GUID of the primary record. Required for all actions except create, where it must be empty.")] string record_id = "",
            [Description("JSON object of field values. Required: create/update. Polymorphic lookup: 'fieldname@targetentity' key. Activity party fields (to/from/cc/bcc/requiredattendees/optionalattendees): JSON array of {\"id\":\"<guid>\",\"type\":\"<entity>\"}. Single party auto-wrapped: {\"id\":\"<guid>\",\"type\":\"<entity>\"}. Optional: \"addressused\":\"email\". Regular lookup: {\"fieldname\": \"guid\"}.")] string fields_json = "",
            [Description("Read only. Comma-separated columns. Empty = all.")] string columns = "",
            [Description("Related Entity Name for associate/disassociate.")] string related_entity_name = "",
            [Description("Related Record GUID for associate/disassociate.")] string related_record_id = "",
            [Description("N:N Relationship Name for associate/disassociate.")] string relationship_name = "",
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default,
            [Description("Unmanaged solution display or unique name. Required for add_to_solution, remove_from_solution, and add_solution_component. Optional when creating a supported component record.")] string solution_name = null,
            [Description("Required for add_solution_component only. Component type name (e.g., 'workflow', 'connectionreference', or 'role') or integer ID as returned by inspect_metadata(resource='solution_components').")] JsonElement? component_type = null,
            [Description("Bypass custom sync+async plugins/workflows (BypassBusinessLogicExecution=CustomSync,CustomAsync) for create, update, delete, associate, and disassociate. Default false. Requires System Administrator role.")] bool bypass_custom_logic = false)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new ManageRecordTool(conn.OrgService, conn.Options, conn.Context) { EnvironmentLabel = conn.EnvFolderName };
                return worker.manage_record_async(action, entity_name, record_id, fields_json, columns, related_entity_name, related_record_id, relationship_name, solution_name, component_type, bypass_custom_logic, cancellationToken);
            }, cancellationToken);
        }

        public CallToolResult manage_record(
            [Description(SupportedActions + ".")] string action = "",
            [Description("Entity logical name (e.g., 'account'). Omit for add_solution_component.")] string entity_name = "",
            [Description("GUID of the primary record. Required for all actions except create, where it must be empty.")] string record_id = "",
            [Description("JSON object of field values. Required: create/update. Polymorphic lookup: 'fieldname@targetentity' key. Activity party fields (to/from/cc/bcc/requiredattendees/optionalattendees): JSON array of {\"id\":\"<guid>\",\"type\":\"<entity>\"}. Single party auto-wrapped: {\"id\":\"<guid>\",\"type\":\"<entity>\"}. Optional: \"addressused\":\"email\". Regular lookup: {\"fieldname\": \"guid\"}.")] string fields_json = "",
            [Description("Read only. Comma-separated columns. Empty = all.")] string columns = "",
            [Description("Related Entity Name for associate/disassociate.")] string related_entity_name = "",
            [Description("Related Record GUID for associate/disassociate.")] string related_record_id = "",
            [Description("N:N Relationship Name for associate/disassociate.")] string relationship_name = "",
            string solution_name = null,
            JsonElement? component_type = null,
            bool bypass_custom_logic = false) =>
            manage_record_async(action, entity_name, record_id, fields_json, columns, related_entity_name, related_record_id, relationship_name, solution_name, component_type, bypass_custom_logic).GetAwaiter().GetResult();

        public async System.Threading.Tasks.Task<CallToolResult> manage_record_async(
            string action = "",
            string entity_name = "",
            string record_id = "",
            string fields_json = "",
            string columns = "",
            string related_entity_name = "",
            string related_record_id = "",
            string relationship_name = "",
            string solution_name = null,
            JsonElement? component_type = null,
            bool bypass_custom_logic = false,
            System.Threading.CancellationToken cancellationToken = default,
            string partition_id = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(action))
                    return Error($"action is required. Valid values: {SupportedActions}.", $"Provide one of: {SupportedActions}.");

                var normalizedAction = action.Trim().ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(partition_id))
                {
                    if (normalizedAction == "update")
                        return Error(
                            "Cannot change 'partitionid' after record creation. partition_id cannot be updated on Elastic tables.",
                            "Omit partition_id when updating. partition_id is supported for 'create', 'read', and 'delete' on Elastic tables.");
                    if (normalizedAction is not ("create" or "read" or "delete"))
                        return Error("partition_id is supported only for record 'create', 'read', and 'delete' on Elastic tables.");
                }
                if (bypass_custom_logic && normalizedAction is not ("create" or "update" or "delete" or "associate" or "disassociate"))
                    return Error("bypass_custom_logic is supported only for record mutations: 'create', 'update', 'delete', 'associate', and 'disassociate'.");
                if (normalizedAction == "add_solution_component")
                    return HandleAddSolutionComponent(record_id, solution_name, component_type);

                if (string.IsNullOrWhiteSpace(entity_name))
                    return Error("entity_name is required.", "Use inspect_metadata(resource='tables') to discover entity logical names.");

                var changesSolutionMembership = normalizedAction is "add_to_solution" or "remove_from_solution";
                if (!changesSolutionMembership && normalizedAction is not ("create" or "read" or "update" or "delete" or "associate" or "disassociate" or "list_solutions"))
                    return Error($"Invalid action '{action}'. Valid values: {SupportedActions}.", $"Provide one of: {SupportedActions}.");

                if (!changesSolutionMembership && normalizedAction != "create" && !string.IsNullOrWhiteSpace(solution_name))
                    return Error("solution_name is supported for 'create', 'add_to_solution', 'remove_from_solution', and 'add_solution_component' only.",
                        "Use 'add_to_solution' or 'remove_from_solution' to change solution membership for an existing record.");

                if (changesSolutionMembership && string.IsNullOrWhiteSpace(solution_name))
                    return Error($"solution_name is required for '{normalizedAction}'.", "Provide the display or unique name of an unmanaged solution.");

                if (normalizedAction != "create")
                {
                    if (string.IsNullOrWhiteSpace(record_id))
                        return Error($"record_id is required for '{normalizedAction}'.", $"Provide a GUID for the {normalizedAction} action.");
                    if (!Guid.TryParse(record_id.Trim(), out _))
                        return Error($"'{record_id}' is not a valid GUID.", "Provide a GUID in the format '00000000-0000-0000-0000-000000000000'.");
                }
                if (normalizedAction is "create" or "update")
                {
                    if (string.IsNullOrWhiteSpace(fields_json))
                        return Error(
                            $"fields_json is required for '{normalizedAction}'.",
                            "Provide a JSON object with field logical names as keys. Use inspect_metadata(resource='tables') for field names and types.");
                }
                if (normalizedAction is "associate" or "disassociate")
                {
                    if (string.IsNullOrWhiteSpace(related_entity_name))
                        return Error($"related_entity_name is required for '{normalizedAction}'.", "Provide the related entity logical name.");
                    if (string.IsNullOrWhiteSpace(related_record_id))
                        return Error($"related_record_id is required for '{normalizedAction}'.", "Provide a GUID for the related record.");
                    if (string.IsNullOrWhiteSpace(relationship_name))
                        return Error($"relationship_name is required for '{normalizedAction}'.", "Provide the N:N relationship schema name. Use inspect_metadata(resource='tables', name=..., detail_level='full') to list relationships.");
                }
                if (normalizedAction == "create" && !string.IsNullOrWhiteSpace(record_id))
                    return Error("record_id must be empty for 'create'. Use 'update' to modify an existing record.", "Omit record_id when creating a new record.");

                if (bypass_custom_logic && RoleGateHelper.EnsureBypassCustomLogicAllowed(_orgService) is { } gateError)
                    return gateError;

                var entityResult = DisplayNameFirstResolver.ResolveEntity(_orgService, entity_name.Trim(), "manage_data(resource='record')");
                if (!entityResult.IsSuccess)
                    return Error(entityResult.Error, "Use inspect_metadata(resource='tables') to discover valid entity logical/display names.");

                var entityName = entityResult.Value.LogicalName;

                if (normalizedAction is "create" or "update" or "delete")
                {
                    var protectedBlock = ProtectedSystemTables.CheckRecordMutation(entityName, normalizedAction);
                    if (protectedBlock != null)
                        return Error(protectedBlock.Value.Message, protectedBlock.Value.Hint);
                }

                return normalizedAction switch
                {
                    "create" => HandleCreate(entityName, entityResult.Value, fields_json, solution_name, bypass_custom_logic, partition_id),
                    "read" => HandleRead(entityName, entityResult.Value, record_id, columns, partition_id),
                    "update" => HandleUpdate(entityName, record_id, fields_json, bypass_custom_logic),
                    "delete" => await HandleDeleteAsync(entityName, record_id, bypass_custom_logic, cancellationToken, partition_id).ConfigureAwait(false),
                    "associate" => HandleAssociate(entityName, record_id, related_entity_name, related_record_id, relationship_name, bypass_custom_logic),
                    "disassociate" => HandleDisassociate(entityName, record_id, related_entity_name, related_record_id, relationship_name, bypass_custom_logic),
                    "add_to_solution" or "remove_from_solution" or "list_solutions" => HandleSolutionMembership(normalizedAction, entityName, Guid.Parse(record_id.Trim()), solution_name),
                    _ => Error($"Invalid action '{action}'. Valid values: {SupportedActions}.", $"Provide one of: {SupportedActions}.")
                };
            }
            catch (InvalidFieldKeyException ex)
            {
                return Error(ex.Message, ex.Hint);
            }
            catch (AmbiguousFieldException ex)
            {
                return Error(ex.Message,
                    "Re-call with a more specific fields_json key value.",
                    new
                    {
                        attributeMatches = ex.Candidates.Select(c => new
                        {
                            displayName = c.DisplayName,
                            logicalName = c.LogicalName,
                            schemaName = c.SchemaName
                        }).ToList()
                    });
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private CallToolResult HandleCreate(string entityName, Microsoft.Xrm.Sdk.Metadata.EntityMetadata entityMeta, string fieldsJson, string solutionName, bool bypassCustomLogic = false, string partitionId = null)
        {
            if (!TryExtractElasticCreateFields(fieldsJson, partitionId, out var remainingFieldsJson, out var ttlInSeconds, out var effectivePartitionId, out var fieldCount, out var elasticError))
                return elasticError;

            if (ttlInSeconds.HasValue || effectivePartitionId != null)
            {
                var isElastic = string.Equals(entityMeta?.TableType, "Elastic", StringComparison.OrdinalIgnoreCase);
                if (!isElastic)
                    return Error(
                        $"Elastic row properties (ttlinseconds / partitionid) are only supported for Elastic tables ('{entityName}' has TableType='{entityMeta?.TableType ?? "Standard"}').",
                        "Omit ttlinseconds and partitionid/partition_id when creating records on standard SQL Dataverse tables.");
            }

            string solutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var solution = SolutionResolverHelper.Resolve(_orgService, solutionName, requireUnmanaged: true);
                if (!solution.IsSuccess)
                    return Error(solution.Error, "Use inspect_metadata(resource='solution_components') to find an unmanaged solution.");

                solutionUniqueName = solution.UniqueName;
            }

            var solutionText = solutionUniqueName == null ? "" : $" in solution '{solutionUniqueName}'";
            var partitionText = effectivePartitionId != null ? $" (partitionId='{effectivePartitionId}')" : "";
            var bypassText = FormatBypassText(bypassCustomLogic);

            if (_options.DryRun)
                return DryRun($"Would CREATE a '{entityName}' record with {fieldCount} field(s){partitionText}{solutionText}{bypassText}.", new CrudResult
                {
                    Action = "create",
                    Entity = entityName,
                    Status = "not_executed",
                    FieldsUpdated = fieldCount,
                    BypassCustomLogic = bypassCustomLogic ? true : null,
                    PartitionId = effectivePartitionId
                });

            var entity = remainingFieldsJson != null
                ? EntityParserHelper.ParseFieldsToEntity(_orgService, entityName, remainingFieldsJson)
                : new Entity(entityName);
            if (ttlInSeconds.HasValue)
                entity["ttlinseconds"] = ttlInSeconds.Value;
            if (effectivePartitionId != null)
                entity["partitionid"] = effectivePartitionId;

            Guid newId;
            if (solutionUniqueName == null && !bypassCustomLogic)
            {
                newId = DataverseMutationExecutor.Create(_context, _orgService, entity);
            }
            else
            {
                var request = new CreateRequest { Target = entity };
                if (solutionUniqueName != null)
                    SolutionComponentCreateHelper.ApplySolutionUniqueName(request, solutionUniqueName);
                ApplyBypass(request, bypassCustomLogic);
                newId = ((CreateResponse)DataverseMutationExecutor.Execute(_context, _orgService, request)).id;
            }


            var structured = new CrudResult
            {
                Action = "create",
                Entity = entityName,
                Id = newId.ToString(),
                Status = "created",
                FieldsUpdated = fieldCount,
                BypassCustomLogic = bypassCustomLogic ? true : null,
                PartitionId = effectivePartitionId
            };
            return Success($"Created {entityName} {newId} ({fieldCount} field(s)){partitionText}{solutionText}{bypassText}", structured);
        }

        private CallToolResult HandleAddSolutionComponent(string recordId, string solutionName, JsonElement? typeInput)
        {
            if (!Guid.TryParse(recordId, out var componentId) || componentId == Guid.Empty)
                return Error("record_id must be a non-empty GUID for 'add_solution_component'.",
                    "Pass the component's objectId from inspect_metadata(resource='solution_components') or its Dataverse record GUID.");
            if (string.IsNullOrWhiteSpace(solutionName))
                return Error("solution_name is required for 'add_solution_component'.", "Pass the display or unique name of a custom unmanaged solution.");

            var typeText = typeInput switch
            {
                { ValueKind: JsonValueKind.String } value => value.GetString()?.Trim(),
                { ValueKind: JsonValueKind.Number } value when value.TryGetInt32(out _) => value.GetRawText(),
                _ => null
            };
            if (string.IsNullOrWhiteSpace(typeText))
                return Error("component_type must be a name or integer for 'add_solution_component'.",
                    "Use a name such as 'workflow' or pass the typeId returned by inspect_metadata(resource='solution_components').");

            var solution = SolutionResolverHelper.Resolve(_orgService, solutionName, requireUnmanaged: true, rejectSystemSolutions: true);
            if (!solution.IsSuccess)
                return Error(solution.Error, "Pass the unique name of a custom unmanaged solution.");

            var (componentType, primaryEntityName) = SolutionComponentDefinitions.ResolveType(_orgService, typeText);
            if (componentType == 0)
                return Error($"Component type '{typeText}' is unknown or ambiguous in this environment.",
                    "Use the component's typeId from inspect_metadata(resource='solution_components') in the current environment.");

            var source = FindComponentSource(componentId, componentType, primaryEntityName);
            if (source == null)
                return Error($"Component '{componentId}' of type {componentType} was not found.",
                    "Check both record_id and component_type in the current environment.");
            if (!source.Attributes.TryGetValue("ismanaged", out var managedValue) || managedValue is not bool isManaged || isManaged)
                return Error($"Component '{componentId}' of type {componentType} is managed or could not be verified as unmanaged.",
                    "Pass the GUID of an existing unmanaged component.");

            var target = $"component {componentId} (type {componentType}) to solution '{solution.UniqueName}'";
            var structured = new CrudResult
            {
                Action = "add_solution_component",
                Entity = primaryEntityName,
                Id = componentId.ToString(),
                ComponentType = componentType,
                SolutionName = solution.UniqueName
            };
            if (_options.DryRun)
            {
                structured.Status = "not_executed";
                return DryRun($"Would add {target}.", structured);
            }

            var association = SolutionComponentCreateHelper.AddExistingComponent(_context, _orgService, componentId,
                componentType, solution.UniqueName, addRequiredComponents: false, doNotIncludeSubcomponents: componentType == 1);
            if (!association.IsAddToSolution)
                return Error($"Failed to add {target}: {association.AddToSolutionWarning}",
                    "Verify that the component is supported and that you have permission to customize the target solution.");

            structured.Status = "added_to_solution";
            return Success($"Added {target}.", structured);
        }

        private Entity FindComponentSource(Guid componentId, int componentType, string primaryEntityName)
        {
            QueryExpression query;
            if (primaryEntityName is "workflow" or "role" or "connectionreference" or "maskingrule" or "attributemaskingrule")
            {
                query = new QueryExpression(primaryEntityName);
                query.Criteria.AddCondition(primaryEntityName + "id", ConditionOperator.Equal, componentId);
            }
            else
            {
                // For metadata and other component types, check existing solution memberships.
                // Prefer a managed membership so a Default solution row cannot mask it.
                query = CreateSolutionMembershipQuery(componentId, componentType);
                query.AddOrder("ismanaged", OrderType.Descending);
            }
            query.ColumnSet = new ColumnSet("ismanaged");
            query.TopCount = 1;
            return _orgService.RetrieveMultiple(query).Entities.FirstOrDefault();
        }

        private CallToolResult HandleSolutionMembership(string action, string entityName, Guid recordId, string solutionName)
        {
            if (entityName is not ("connectionreference" or "workflow" or "role"))
                return Error($"'{entityName}' is not supported for '{action}'.", "Use connectionreference, workflow, or role.");
            if (recordId == Guid.Empty)
                return Error($"record_id must be a non-empty GUID for '{action}'.");

            var listing = action == "list_solutions";
            SolutionResolveResult solution = null;
            if (!listing)
            {
                solution = SolutionResolverHelper.Resolve(_orgService, solutionName, requireUnmanaged: true);
                if (!solution.IsSuccess)
                    return Error(solution.Error, "Use inspect_metadata(resource='solution_components') to find an unmanaged solution.");
            }

            var componentType = entityName switch
            {
                "workflow" => 29,
                "role" => 20,
                _ => 0
            };
            if (entityName == "connectionreference")
            {
                var matches = SolutionComponentDefinitions.Get(_orgService)
                    .Where(pair => pair.Value.PrimaryEntityName == entityName)
                    .Select(pair => pair.Key)
                    .Take(2)
                    .ToArray();
                if (matches.Length != 1)
                    return Error($"Could not resolve a unique solution component type for '{entityName}' in this environment.");

                componentType = matches[0];
            }

            // Retrieve by table and ID without reading field values. Dry runs validate the same target.
            if (_orgService.Retrieve(entityName, recordId, new ColumnSet()) == null)
                return Error($"No '{entityName}' record found with ID '{recordId}'.");

            if (listing)
                return ListContainingSolutions(entityName, recordId, componentType);

            var removing = action == "remove_from_solution";
            var direction = removing ? "from" : "to";
            var target = $"'{entityName}' record {recordId} (component type {componentType}) {direction} solution '{solution.UniqueName}'";
            var structured = new CrudResult
            {
                Action = action,
                Entity = entityName,
                Id = recordId.ToString()
            };
            if (_options.DryRun)
            {
                var verb = removing ? "remove" : "add";
                structured.Status = "not_executed";
                return DryRun($"Would {verb} {target}.", structured);
            }

            if (removing)
            {
                SolutionComponentCreateHelper.RemoveExistingComponent(_context, _orgService, recordId, componentType, solution.UniqueName);
                structured.Status = "removed_from_solution";
                return Success($"Removed {target}.", structured);
            }

            var association = SolutionComponentCreateHelper.AddExistingComponent(
                _context, _orgService, recordId, componentType, solution.UniqueName, addRequiredComponents: false);
            if (!association.IsAddToSolution)
                return Error($"Failed to add {target}: {association.AddToSolutionWarning}");

            structured.Status = "added_to_solution";
            return Success($"Added {target}.", structured);
        }

        private CallToolResult ListContainingSolutions(string entityName, Guid recordId, int componentType)
        {
            var query = CreateSolutionMembershipQuery(recordId, componentType);
            query.ColumnSet = new ColumnSet("solutionid", "uniquename", "friendlyname", "version", "ismanaged");
            query.PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 };
            query.AddOrder("uniquename", OrderType.Ascending);
            var publisher = query.AddLink("publisher", "publisherid", "publisherid", JoinOperator.LeftOuter);
            publisher.EntityAlias = "pub";
            publisher.Columns = new ColumnSet("friendlyname");

            var solutions = new List<SolutionInfoEntry>();
            while (true)
            {
                var page = _orgService.RetrieveMultiple(query);
                foreach (var row in page.Entities)
                {
                    solutions.Add(new SolutionInfoEntry
                    {
                        SolutionId = row.Id.ToString(),
                        UniqueName = row.GetAttributeValue<string>("uniquename") ?? "",
                        DisplayName = row.GetAttributeValue<string>("friendlyname") ?? "",
                        Version = row.GetAttributeValue<string>("version") ?? "",
                        IsManaged = row.GetAttributeValue<bool>("ismanaged"),
                        PublisherName = row.GetAttributeValue<AliasedValue>("pub.friendlyname")?.Value as string ?? ""
                    });
                }

                if (!page.MoreRecords)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }

            return Success($"Found {solutions.Count} solution(s) containing '{entityName}' record {recordId}.", new CrudResult
            {
                Action = "list_solutions",
                Entity = entityName,
                Id = recordId.ToString(),
                Status = "listed",
                Solutions = solutions
            });
        }

        private static QueryExpression CreateSolutionMembershipQuery(Guid componentId, int componentType)
        {
            var query = new QueryExpression("solution");
            var membership = query.AddLink("solutioncomponent", "solutionid", "solutionid", JoinOperator.Exists);
            membership.LinkCriteria.AddCondition("objectid", ConditionOperator.Equal, componentId);
            membership.LinkCriteria.AddCondition("componenttype", ConditionOperator.Equal, componentType);
            return query;
        }

        private CallToolResult HandleRead(string entityName, Microsoft.Xrm.Sdk.Metadata.EntityMetadata entityMeta, string recordId, string columns, string partitionId = null)
        {
            var id = Guid.Parse(recordId.Trim());
            var effectivePartitionId = string.IsNullOrWhiteSpace(partitionId) ? null : partitionId.Trim();
            var partitionText = effectivePartitionId != null ? $" (partitionId='{effectivePartitionId}')" : "";

            if (effectivePartitionId != null)
            {
                var isElastic = string.Equals(entityMeta?.TableType, "Elastic", StringComparison.OrdinalIgnoreCase);
                if (!isElastic)
                    return Error(
                        $"partition_id is only supported for Elastic tables ('{entityName}' has TableType='{entityMeta?.TableType ?? "Standard"}').",
                        "Omit partition_id when reading from standard SQL Dataverse tables.");
            }

            var columnSet = BuildColumnSet(_orgService, entityName, columns);
            Entity entity;
            if (effectivePartitionId != null)
            {
                var target = new EntityReference(entityName, id);
                target.KeyAttributes["partitionid"] = effectivePartitionId;
                var retrieveReq = new RetrieveRequest
                {
                    Target = target,
                    ColumnSet = columnSet
                };
                retrieveReq.Parameters["partitionId"] = effectivePartitionId;
                entity = ((RetrieveResponse)DataverseMutationExecutor.ExecuteReadOnly(_orgService, retrieveReq))?.Entity;
            }
            else
            {
                entity = _orgService.Retrieve(entityName, id, columnSet);
            }

            if (entity == null)
                return Error($"No '{entityName}' record found with ID '{id:D}'{partitionText}.", "Verify entity_name, record_id, and partition_id.");

            var fields = FormatRecordFields(entity);

            var hasOversizedField = fields.Values.Any(v => v != null && v.Length > ReadFieldCharLimit);
            var serializedFieldsBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(fields));

            if (!hasOversizedField && serializedFieldsBytes <= ReadInlineByteLimit)
            {
                var structured = new CrudResult
                {
                    Action = "read",
                    Entity = entityName,
                    Id = id.ToString(),
                    Status = "read",
                    PartitionId = effectivePartitionId,
                    Fields = fields
                };
                return Success($"Read '{entityName}' record {id}{partitionText} ({fields.Count} field(s)).", structured);
            }

            var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(WorkspaceFolder, EnvironmentLabel, "record", entityName);
            var fullPayloadJson = JsonSerializer.Serialize(new
            {
                action = "read",
                entity = entityName,
                id = id.ToString(),
                fields
            }, new JsonSerializerOptions { WriteIndented = true });
            var filePath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, id, "read.json", fullPayloadJson);

            const int readInlinePreviewByteBudget = 8 * 1024;
            var inlineFields = new Dictionary<string, string>(fields.Count, StringComparer.OrdinalIgnoreCase);
            var truncatedFields = new List<string>();
            var omittedFieldsCount = 0;
            var inlineBytes = 2;
            var charCap = serializedFieldsBytes > ReadInlineByteLimit ? ReadFieldPreviewChars : ReadFieldCharLimit;
            foreach (var kvp in fields)
            {
                string inlineValue;
                var wasTruncated = false;
                if (kvp.Value != null && kvp.Value.Length > charCap)
                {
                    var previewLen = Math.Min(ReadFieldPreviewChars, kvp.Value.Length);
                    inlineValue = kvp.Value.Substring(0, previewLen) + $"... [truncated ({kvp.Value.Length} chars), full value in file]";
                    wasTruncated = true;
                }
                else
                {
                    inlineValue = kvp.Value;
                }

                var entryBytes = Encoding.UTF8.GetByteCount(kvp.Key) + Encoding.UTF8.GetByteCount(inlineValue ?? "null") + 6;
                if (inlineFields.Count > 0 && inlineBytes + entryBytes > readInlinePreviewByteBudget)
                {
                    omittedFieldsCount++;
                    continue;
                }

                inlineFields[kvp.Key] = inlineValue;
                inlineBytes += entryBytes;
                if (wasTruncated)
                    truncatedFields.Add(kvp.Key);
            }

            var offloadedStructured = new CrudResult
            {
                Action = "read",
                Entity = entityName,
                Id = id.ToString(),
                Status = "read",
                PartitionId = effectivePartitionId,
                Fields = inlineFields,
                FilePath = filePath,
                TruncatedFields = truncatedFields.Count > 0 ? truncatedFields : null,
                FieldsOmittedCount = omittedFieldsCount > 0 ? omittedFieldsCount : null
            };
            var detailParts = new List<string> { "full payload written to file" };
            if (truncatedFields.Count > 0)
                detailParts.Add($"{truncatedFields.Count} oversized field(s) truncated inline");
            if (omittedFieldsCount > 0)
                detailParts.Add($"{omittedFieldsCount} remaining field(s) omitted inline");
            var summary = $"Read '{entityName}' record {id} ({fields.Count} field(s); {string.Join(", ", detailParts)}).";
            return Success(summary, offloadedStructured, hint: McpFileOffloadHint.InspectFile(filePath));
        }

        private CallToolResult HandleUpdate(string entityName, string recordId, string fieldsJson, bool bypassCustomLogic = false)
        {
            var id = Guid.Parse(recordId.Trim());
            if (TryFindPartitionKeyInJson(fieldsJson, out var partitionKeyName))
                return Error(
                    $"Cannot update '{partitionKeyName}' on table '{entityName}'. Partition keys ('partitionid') on Elastic tables cannot be changed after record creation.",
                    "Omit partitionid/partition_id from fields_json when updating. To move a record to another partition, create a new record in the target partition and delete the old one.");

            var fieldCount = CountFields(fieldsJson);
            var bypassText = FormatBypassText(bypassCustomLogic);

            if (_options.DryRun)
                return DryRun($"Would UPDATE '{entityName}' record {id} with {fieldCount} field(s){bypassText}.", new CrudResult
                {
                    Action = "update",
                    Entity = entityName,
                    Id = id.ToString(),
                    Status = "not_executed",
                    FieldsUpdated = fieldCount,
                    BypassCustomLogic = bypassCustomLogic ? true : null
                });

            var entity = EntityParserHelper.ParseFieldsToEntity(_orgService, entityName, fieldsJson, id);
            if (!bypassCustomLogic)
            {
                DataverseMutationExecutor.Update(_context, _orgService, entity);
            }
            else
            {
                var request = new UpdateRequest { Target = entity };
                ApplyBypass(request, true);
                DataverseMutationExecutor.Execute(_context, _orgService, request);
            }

            var structured = new CrudResult
            {
                Action = "update",
                Entity = entityName,
                Id = id.ToString(),
                Status = "updated",
                FieldsUpdated = fieldCount,
                BypassCustomLogic = bypassCustomLogic ? true : null
            };
            return Success($"Updated {entityName} {id} ({fieldCount} field(s)){bypassText}", structured);
        }

        private CallToolResult HandleDelete(string entityName, string recordId, bool bypassCustomLogic = false) =>
            HandleDeleteAsync(entityName, recordId, bypassCustomLogic, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

        private async System.Threading.Tasks.Task<CallToolResult> HandleDeleteAsync(string entityName, string recordId, bool bypassCustomLogic = false, System.Threading.CancellationToken cancellationToken = default, string partitionId = null)
        {
            var id = Guid.Parse(recordId.Trim());
            var effectivePartitionId = string.IsNullOrWhiteSpace(partitionId) ? null : partitionId.Trim();
            var bypassText = FormatBypassText(bypassCustomLogic);
            var partitionText = effectivePartitionId != null ? $" (partitionId='{effectivePartitionId}')" : "";

            if (_options.DryRun)
                return DryRun($"Would DELETE '{entityName}' record {id}{partitionText}{bypassText}.", new CrudResult
                {
                    Action = "delete",
                    Entity = entityName,
                    Id = id.ToString(),
                    Status = "not_executed",
                    BypassCustomLogic = bypassCustomLogic ? true : null,
                    PartitionId = effectivePartitionId
                });

            cancellationToken.ThrowIfCancellationRequested();
            var envName = string.IsNullOrWhiteSpace(EnvironmentLabel) ? "default" : EnvironmentLabel;
            string primaryName = null;
            string entityDisplayName = null;
            string rowVersion = null;
            bool optimisticConcurrency = false;
            bool isElastic = false;
            int cascadeCount = 0;
            int removeLinkCount = 0;
            int restrictCount = 0;
            try
            {
                var entityMeta = ((RetrieveEntityResponse)DataverseMutationExecutor.ExecuteReadOnly(_orgService, new RetrieveEntityRequest
                {
                    LogicalName = entityName,
                    EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.Entity | Microsoft.Xrm.Sdk.Metadata.EntityFilters.Relationships,
                    RetrieveAsIfPublished = false
                }))?.EntityMetadata;
                entityDisplayName = entityMeta?.DisplayName?.UserLocalizedLabel?.Label;
                isElastic = string.Equals(entityMeta?.TableType, "Elastic", StringComparison.OrdinalIgnoreCase);
                if (effectivePartitionId != null && entityMeta != null && !isElastic)
                {
                    return Error(
                        $"payload.partition_id is only supported for Elastic tables ('{entityName}' has TableType='{entityMeta.TableType ?? "Standard"}').",
                        "Omit payload.partition_id when deleting from standard SQL Dataverse tables.");
                }
                optimisticConcurrency = entityMeta?.IsOptimisticConcurrencyEnabled == true;
                var oneToMany = entityMeta?.OneToManyRelationships ?? [];
                cascadeCount = oneToMany.Count(rel => rel.CascadeConfiguration?.Delete == Microsoft.Xrm.Sdk.Metadata.CascadeType.Cascade);
                removeLinkCount = oneToMany.Count(rel => rel.CascadeConfiguration?.Delete == Microsoft.Xrm.Sdk.Metadata.CascadeType.RemoveLink);
                restrictCount = oneToMany.Count(rel => rel.CascadeConfiguration?.Delete == Microsoft.Xrm.Sdk.Metadata.CascadeType.Restrict);
                var primaryAttr = entityMeta?.PrimaryNameAttribute;
                var cols = !string.IsNullOrWhiteSpace(primaryAttr) ? new ColumnSet(primaryAttr) : new ColumnSet(false);
                Entity existing;
                if (effectivePartitionId != null)
                {
                    var retrieveReq = new RetrieveRequest
                    {
                        Target = new EntityReference(entityName, id),
                        ColumnSet = cols
                    };
                    retrieveReq.Parameters["partitionId"] = effectivePartitionId;
                    existing = ((RetrieveResponse)DataverseMutationExecutor.ExecuteReadOnly(_orgService, retrieveReq))?.Entity;
                }
                else
                {
                    existing = _orgService.Retrieve(entityName, id, cols);
                }
                if (existing != null)
                {
                    if (!string.IsNullOrWhiteSpace(primaryAttr))
                        primaryName = existing.GetAttributeValue<string>(primaryAttr);
                    rowVersion = existing.RowVersion;
                }
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                var notFoundHint = isElastic && effectivePartitionId == null
                    ? "Elastic tables with custom partition keys require payload.partition_id to locate and delete a record. Verify entity_name, record_id, and partition_id."
                    : "Verify entity_name and record_id (e.g. via query_data) before retrying.";
                return Error($"No '{entityName}' record found with ID '{id:D}'{partitionText}.", notFoundHint);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Best-effort preview metadata/name lookup; proceed with GUID-only confirmation if unavailable.
            }

            var displayLabel = !string.IsNullOrWhiteSpace(primaryName)
                ? $"'{primaryName}' ({id:D})"
                : $"{id:D}";
            var tableLabel = !string.IsNullOrWhiteSpace(entityDisplayName) ? entityDisplayName : entityName;
            var recordLabel = !string.IsNullOrWhiteSpace(primaryName) ? $"\"{primaryName}\"" : id.ToString("D");
            var impactParts = new List<string>();
            if (cascadeCount > 0) impactParts.Add($"{cascadeCount} related table(s) will cascade-delete child records");
            if (removeLinkCount > 0) impactParts.Add($"{removeLinkCount} lookup link(s) will be cleared");
            if (restrictCount > 0) impactParts.Add($"{restrictCount} restricted relationship(s) may block delete");
            if (bypassCustomLogic) impactParts.Add("custom plug-ins/workflows bypassed");
            var impactLine = impactParts.Count > 0 ? $"\n• {string.Join("; ", impactParts)}." : "";
            var confirmMessage = $"Delete {tableLabel} {recordLabel}{partitionText} in {envName}?{impactLine}\n" +
                "Cannot be undone unless Recycle Bin is enabled.";
            var confirm = await InteractiveConfirmation.RequestAsync(
                AskUser,
                confirmMessage,
                "confirmDeleteRecord",
                "Yes, delete this record",
                cancellationToken,
                _context.BypassElicitation).ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Deleting '{entityName}' record {displayLabel}{partitionText}",
                    new CrudResult
                    {
                        Action = "delete",
                        Entity = entityName,
                        Id = id.ToString(),
                        Status = "not_confirmed",
                        BypassCustomLogic = bypassCustomLogic ? true : null,
                        PartitionId = effectivePartitionId
                    });

            cancellationToken.ThrowIfCancellationRequested();
            if (effectivePartitionId != null)
            {
                ExecuteDeleteWithConcurrencyFallback(entityName, id, effectivePartitionId, optimisticConcurrency, rowVersion, bypassCustomLogic);
            }
            else if (optimisticConcurrency && !string.IsNullOrWhiteSpace(rowVersion))
            {
                ExecuteDeleteWithConcurrencyFallback(entityName, id, null, true, rowVersion, bypassCustomLogic);
            }
            else if (!bypassCustomLogic)
            {
                DataverseMutationExecutor.Delete(_context, _orgService, entityName, id);
            }
            else
            {
                var request = new DeleteRequest { Target = new EntityReference(entityName, id) };
                ApplyBypass(request, true);
                DataverseMutationExecutor.Execute(_context, _orgService, request);
            }

            var structured = new CrudResult
            {
                Action = "delete",
                Entity = entityName,
                Id = id.ToString(),
                Status = "deleted",
                BypassCustomLogic = bypassCustomLogic ? true : null,
                PartitionId = effectivePartitionId
            };
            return Success($"Deleted {entityName} {id}{partitionText}{bypassText}", structured);
        }

        private void ExecuteDeleteWithConcurrencyFallback(
            string entityName,
            Guid id,
            string effectivePartitionId,
            bool optimisticConcurrency,
            string rowVersion,
            bool bypassCustomLogic)
        {
            var useOptimisticConcurrency = optimisticConcurrency && !string.IsNullOrWhiteSpace(rowVersion);
            var request = BuildDeleteRequest(entityName, id, effectivePartitionId, useOptimisticConcurrency ? rowVersion : null, bypassCustomLogic);
            try
            {
                DataverseMutationExecutor.Execute(_context, _orgService, request);
            }
            catch (Exception ex) when (useOptimisticConcurrency && McpDeletePipeline.IsOptimisticConcurrencyNotEnabledException(ex))
            {
                // Cascade deletes (e.g. customcontrol -> customcontrolresource) can reject IfRowVersionMatches
                // with 0x8006088D when a cascade-deleted child table does not have optimistic concurrency enabled.
                var fallbackRequest = BuildDeleteRequest(entityName, id, effectivePartitionId, null, bypassCustomLogic);
                fallbackRequest.ConcurrencyBehavior = ConcurrencyBehavior.Default;
                DataverseMutationExecutor.Execute(_context, _orgService, fallbackRequest);
            }
        }

        private static DeleteRequest BuildDeleteRequest(
            string entityName,
            Guid id,
            string effectivePartitionId,
            string rowVersion,
            bool bypassCustomLogic)
        {
            var request = new DeleteRequest { Target = new EntityReference(entityName, id) };
            if (effectivePartitionId != null)
                request.Parameters["partitionId"] = effectivePartitionId;
            if (!string.IsNullOrWhiteSpace(rowVersion))
            {
                request.Target.RowVersion = rowVersion;
                request.ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches;
            }
            if (bypassCustomLogic)
                ApplyBypass(request, true);
            return request;
        }

        private CallToolResult HandleAssociate(string entityName, string recordId, string relatedEntityName, string relatedRecordId, string relationshipName, bool bypassCustomLogic = false)
        {
            var id1 = Guid.Parse(recordId.Trim());
            var id2 = Guid.Parse(relatedRecordId.Trim());

            var relatedEntityResult = DisplayNameFirstResolver.ResolveEntity(_orgService, relatedEntityName.Trim(), "manage_data(resource='record')");
            if (!relatedEntityResult.IsSuccess)
                return Error(relatedEntityResult.Error, "Use inspect_metadata(resource='tables') to discover valid related entity names.");
            var resolvedRelatedEntity = relatedEntityResult.Value.LogicalName;
            if (ProtectedSystemTables.CheckUserSettingsRelationship(entityName, resolvedRelatedEntity, "associate") is { } blocked)
                return Error(blocked.Message, blocked.Hint);
            var bypassText = FormatBypassText(bypassCustomLogic);

            if (_options.DryRun)
                return DryRun($"Would ASSOCIATE {entityName}({id1}) with {resolvedRelatedEntity}({id2}) via {relationshipName}{bypassText}.", new CrudResult
                {
                    Action = "associate",
                    Entity = entityName,
                    Id = id1.ToString(),
                    Status = "not_executed",
                    BypassCustomLogic = bypassCustomLogic ? true : null
                });

            var relationship = new Relationship(relationshipName.Trim());
            var relatedEntities = new EntityReferenceCollection { new EntityReference(resolvedRelatedEntity, id2) };
            if (!bypassCustomLogic)
            {
                DataverseMutationExecutor.Associate(_context, _orgService, entityName, id1, relationship, relatedEntities);
            }
            else
            {
                var request = new AssociateRequest
                {
                    Target = new EntityReference(entityName, id1),
                    Relationship = relationship,
                    RelatedEntities = relatedEntities
                };
                ApplyBypass(request, true);
                DataverseMutationExecutor.Execute(_context, _orgService, request);
            }

            var structured = new CrudResult
            {
                Action = "associate",
                Entity = entityName,
                Id = id1.ToString(),
                Status = "associated",
                BypassCustomLogic = bypassCustomLogic ? true : null
            };
            return Success($"Associated {entityName} {id1} with {resolvedRelatedEntity} {id2}{bypassText}", structured);
        }

        private CallToolResult HandleDisassociate(string entityName, string recordId, string relatedEntityName, string relatedRecordId, string relationshipName, bool bypassCustomLogic = false)
        {
            var id1 = Guid.Parse(recordId.Trim());
            var id2 = Guid.Parse(relatedRecordId.Trim());

            var relatedEntityResult = DisplayNameFirstResolver.ResolveEntity(_orgService, relatedEntityName.Trim(), "manage_data(resource='record')");
            if (!relatedEntityResult.IsSuccess)
                return Error(relatedEntityResult.Error, "Use inspect_metadata(resource='tables') to discover valid related entity names.");
            var resolvedRelatedEntity = relatedEntityResult.Value.LogicalName;
            if (ProtectedSystemTables.CheckUserSettingsRelationship(entityName, resolvedRelatedEntity, "disassociate") is { } blocked)
                return Error(blocked.Message, blocked.Hint);
            var bypassText = FormatBypassText(bypassCustomLogic);

            if (_options.DryRun)
                return DryRun($"Would DISASSOCIATE {entityName}({id1}) from {resolvedRelatedEntity}({id2}) via {relationshipName}{bypassText}.", new CrudResult
                {
                    Action = "disassociate",
                    Entity = entityName,
                    Id = id1.ToString(),
                    Status = "not_executed",
                    BypassCustomLogic = bypassCustomLogic ? true : null
                });

            var relationship = new Relationship(relationshipName.Trim());
            var relatedEntities = new EntityReferenceCollection { new EntityReference(resolvedRelatedEntity, id2) };
            if (!bypassCustomLogic)
            {
                DataverseMutationExecutor.Disassociate(_context, _orgService, entityName, id1, relationship, relatedEntities);
            }
            else
            {
                var request = new DisassociateRequest
                {
                    Target = new EntityReference(entityName, id1),
                    Relationship = relationship,
                    RelatedEntities = relatedEntities
                };
                ApplyBypass(request, true);
                DataverseMutationExecutor.Execute(_context, _orgService, request);
            }

            var structured = new CrudResult
            {
                Action = "disassociate",
                Entity = entityName,
                Id = id1.ToString(),
                Status = "disassociated",
                BypassCustomLogic = bypassCustomLogic ? true : null
            };
            return Success($"Disassociated {entityName} {id1} from {resolvedRelatedEntity} {id2}{bypassText}", structured);
        }

        private static void ApplyBypass(OrganizationRequest request, bool bypassCustomLogic)
        {
            if (bypassCustomLogic)
                request.Parameters["BypassBusinessLogicExecution"] = BypassBusinessLogicValue;
        }

        private static string FormatBypassText(bool bypassCustomLogic) =>
            bypassCustomLogic ? " (bypassCustomLogic=true)" : "";

        private static ColumnSet BuildColumnSet(IOrganizationService orgService, string entityName, string columns)
        {
            if (string.IsNullOrWhiteSpace(columns))
                return new ColumnSet(true);

            var cols = new List<string>();
            foreach (var column in columns.Split(',').Select(c => c.Trim()).Where(c => !string.IsNullOrEmpty(c)))
            {
                var resolved = DisplayNameFirstResolver.ResolveAttribute(orgService, entityName, column, "manage_data(resource='record')");
                if (!resolved.IsSuccess)
                    throw new ArgumentException($"Column '{column}': {resolved.Error}", "columns");
                cols.Add(resolved.Value.LogicalName);
            }

            return cols.Count > 0 ? new ColumnSet([.. cols]) : new ColumnSet(true);
        }

        private static string FormatRecord(Entity entity)
        {
            var sb = new StringBuilder(entity.Attributes.Count * 60 + 128);

            sb.AppendLine(entity.Id.ToString());
            sb.AppendLine();

            foreach (var field in FormatRecordFields(entity))
            {
                if (entity.Attributes.TryGetValue(field.Key, out var raw) && raw is Guid rawGuid && rawGuid == entity.Id)
                    continue;
                sb.AppendLine($"{field.Key}: {field.Value}");
            }

            return sb.ToString();
        }

        private static Dictionary<string, string> FormatRecordFields(Entity entity)
        {
            return entity.Attributes
                .OrderBy(a => a.Key)
                .ToDictionary(
                    attr => attr.Key,
                    attr => DataverseValueFormatter.FormatValue(entity, attr.Key));
        }

        private static bool TryFindPartitionKeyInJson(string fieldsJson, out string matchedKey)
        {
            matchedKey = null;
            using var doc = JsonDocument.Parse(fieldsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name.Equals("partitionid", StringComparison.OrdinalIgnoreCase) ||
                    prop.Name.Equals("partition_id", StringComparison.OrdinalIgnoreCase))
                {
                    matchedKey = prop.Name;
                    return true;
                }
            }
            return false;
        }

        private bool TryExtractElasticCreateFields(
            string fieldsJson,
            string paramPartitionId,
            out string remainingFieldsJson,
            out int? ttlInSeconds,
            out string effectivePartitionId,
            out int fieldCount,
            out CallToolResult errorResult)
        {
            remainingFieldsJson = null;
            ttlInSeconds = null;
            effectivePartitionId = null;
            fieldCount = 0;
            errorResult = null;

            using var doc = JsonDocument.Parse(fieldsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                errorResult = Error("fields_json must be a JSON object.", "Provide a JSON object with field logical names as keys.");
                return false;
            }

            var remaining = new Dictionary<string, JsonElement>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string jsonPartitionId = null;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name.Equals("ttlinseconds", StringComparison.OrdinalIgnoreCase))
                {
                    if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetInt32(out var ttl) || ttl <= 0)
                    {
                        errorResult = Error(
                            "ttlinseconds must be a positive integer representing time-to-live in seconds (e.g. 3600).",
                            "Pass a positive integer value for ttlinseconds on Elastic table records.");
                        return false;
                    }
                    ttlInSeconds = ttl;
                    seenNames.Add("ttlinseconds");
                    continue;
                }

                if (prop.Name.Equals("partitionid", StringComparison.OrdinalIgnoreCase) ||
                    prop.Name.Equals("partition_id", StringComparison.OrdinalIgnoreCase))
                {
                    if (jsonPartitionId != null)
                    {
                        errorResult = Error(
                            "Specify only one of 'partitionid' or 'partition_id' in fields_json.",
                            "Pass a single partition key using 'partitionid' (or alias 'partition_id').");
                        return false;
                    }
                    if (prop.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(prop.Value.GetString()))
                    {
                        errorResult = Error(
                            $"'{prop.Name}' must be a non-empty string.",
                            "Pass a non-empty partition key string for Elastic table records.");
                        return false;
                    }
                    jsonPartitionId = prop.Value.GetString().Trim();
                    seenNames.Add("partitionid");
                    continue;
                }

                EntityParserHelper.ParseFieldKey(prop.Name);
                remaining[prop.Name] = prop.Value;
                seenNames.Add(prop.Name);
            }

            var trimmedParamPartitionId = string.IsNullOrWhiteSpace(paramPartitionId) ? null : paramPartitionId.Trim();
            if (trimmedParamPartitionId != null && jsonPartitionId != null &&
                !string.Equals(trimmedParamPartitionId, jsonPartitionId, StringComparison.Ordinal))
            {
                errorResult = Error(
                    $"Conflicting partition values: partition_id='{trimmedParamPartitionId}' vs fields_json '{jsonPartitionId}'.",
                    "Provide the same partition value or specify it in only one place.");
                return false;
            }

            effectivePartitionId = trimmedParamPartitionId ?? jsonPartitionId;
            if (effectivePartitionId != null)
                seenNames.Add("partitionid");

            fieldCount = seenNames.Count;
            if (remaining.Count > 0)
                remainingFieldsJson = JsonSerializer.Serialize(remaining);

            return true;
        }

        private static int CountFields(string fieldsJson)
        {
            using var doc = JsonDocument.Parse(fieldsJson);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                // Dry runs skip entity conversion but still validate field keys.
                EntityParserHelper.ParseFieldKey(prop.Name);
                seen.Add(prop.Name);
            }
            return seen.Count;
        }
    }
}
