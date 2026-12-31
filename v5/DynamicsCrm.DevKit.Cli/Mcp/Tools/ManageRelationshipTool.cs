using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Shared;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class ManageRelationshipTool : McpToolBase
    {
        private const int AttributeComponentType = 2;
        private const int RelationshipComponentType = 10;
        private readonly IOrganizationService _orgService;
        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;
        internal Func<ModelContextProtocol.Protocol.ElicitRequestParams, System.Threading.CancellationToken, System.Threading.Tasks.Task<ModelContextProtocol.Protocol.ElicitResult>> AskUser { get; set; }
        internal string EnvironmentLabel { get; set; }
        internal string EnvironmentHost { get; set; }
        internal string WorkspaceFolder { get; set; }

        public ManageRelationshipTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context) : this(orgService, options, context, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ManageRelationshipTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService ?? throw new ArgumentNullException(nameof(orgService));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        
        [Description(
            "Manage Dataverse 1:N, N:N relationships and polymorphic lookup targets.\n" +
            "create_1n auto-creates the lookup column; create_nn auto-creates the intersect entity; " +
            "update adjusts cascade/menu/hierarchy (including N:N AssociatedMenuConfiguration); delete saves a local snapshot; undo recreates from a delete snapshot; add_target/remove_target manage polymorphic lookup targets (remove_target deletes the target's data).\n" +
            "is_hierarchical: self-referential 1:N only (referenced=referencing), max 1/entity. " +
            "Cascade presets: Parental (all Cascade) | Referential (NoCascade + RemoveLink) | ReferentialRestrictDelete (NoCascade + Restrict). " +
            "Cascade types: Cascade | NoCascade | RemoveLink | Restrict | Active | UserOwned (RollupView allows only Cascade | NoCascade; Archive is internal and blocked).\n\n" +
            "WHEN TO USE:\n" +
            "- Create a 1:N relationship (with auto lookup) or an N:N relationship (with auto intersect).\n" +
            "- Adjust cascade behaviors, relationship menu display, or hierarchy.\n" +
            "- Add or remove a polymorphic lookup target, or undo a deleted relationship from its backup snapshot.\n\n" +
            "Read docs://schema_tools_guide before relationship changes for cascade, hierarchy and polymorphic lookup rules.\n\n" +
            "RELATED TOOLS:\n" +
            "- inspect_metadata(resource='tables') → discover relationships\n" +
            "- manage_schema(resource='column') → lookup columns\n" +
            "- manage_admin(resource='publish') → batch publish after multiple relationship changes")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            [Description("create_1n / create_nn / update / delete / undo / add_target / remove_target.")] string action = "",
            [Description("Schema name. Required: update/delete. Auto-generated on create.")] string relationship_name = "",
            [Description("Parent (1:N create, add/remove target).")] string referenced_entity = "",
            [Description("Child (1:N create).")] string referencing_entity = "",
            [Description("First entity for N:N.")] string entity1 = "",
            [Description("Second entity for N:N.")] string entity2 = "",
            [Description("N:N intersect entity. Auto if empty.")] string intersect_entity_name = "",
            [Description("Entity with polymorphic lookup (add/remove target).")] string entity_name = "",
            [Description("Polymorphic lookup logical name.")] string attribute_name = "",
            [Description("Parental / Referential / ReferentialRestrictDelete.")] string cascade_preset = "",
            [Description("Override cascade Assign behavior.")] string cascade_assign = "",
            [Description("Override cascade Delete behavior.")] string cascade_delete = "",
            [Description("Override cascade Merge behavior.")] string cascade_merge = "",
            [Description("Override cascade Reparent behavior.")] string cascade_reparent = "",
            [Description("Override cascade Share behavior.")] string cascade_share = "",
            [Description("Override cascade Unshare behavior.")] string cascade_unshare = "",
            [Description("UseCollectionName / UseLabel / DoNotDisplay.")] string menu_behavior = "",
            [Description("Details / Sales / Service / Marketing.")] string menu_group = "",
            [Description("Associated relationship menu order for create_1n/create_nn/add_target; default 10000. For update, 10000 means leave the existing order unchanged.")] int menu_order = 10000,
            [Description("1:N create only.")] string lookup_display_name = "",
            [Description("Unmanaged solution unique or display name. Required for create_1n, create_nn, add_target. Optional on update/undo to add the relationship to the solution.")] string solution_name = "",
            [Description("Self-referential 1:N (create_1n/update). 1 per entity, referenced=referencing. Pass false explicitly on update to disable; omit (null) to preserve current value.")] bool? is_hierarchical = null,
            [Description("Override cascade RollupView behavior (NoCascade / Cascade only).")] string cascade_rollup_view = "",
            [Description("Internal in Dataverse — rejected if provided.")] string cascade_archive = "",
            [Description("Menu display label (required when menu_behavior='UseLabel').")] string menu_label = "",
            [Description("LCID for menu_label (default 1033).")] int? menu_label_lcid = null,
            [Description("N:N Entity1 AssociatedMenuConfiguration JSON object ({behavior, group, order, label, lcid}).")] string entity1_menu = "",
            [Description("N:N Entity2 AssociatedMenuConfiguration JSON object ({behavior, group, order, label, lcid}).")] string entity2_menu = "",
            [Description("N:N side selector ('entity1', 'entity2', or non-self-ref entity logical name) when using menu_* fields.")] string menu_side = "",
            [Description("Backup snapshot path for action='undo'.")] string backup_path = "",
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new ManageRelationshipTool(conn.OrgService, conn.Options, conn.Context)
                {
                    EnvironmentLabel = conn.EnvFolderName,
                    EnvironmentHost = conn.EnvironmentHost
                };
                return worker.manage_relationship_async(action, relationship_name, referenced_entity, referencing_entity, entity1, entity2, intersect_entity_name, entity_name, attribute_name, cascade_preset, cascade_assign, cascade_delete, cascade_merge, cascade_reparent, cascade_share, cascade_unshare, menu_behavior, menu_group, menu_order, lookup_display_name, solution_name, is_hierarchical, cancellationToken, cascade_rollup_view, cascade_archive, menu_label, menu_label_lcid, entity1_menu, entity2_menu, menu_side, backup_path);
            }, cancellationToken);
        }

        public CallToolResult manage_relationship(
            [Description("create_1n / create_nn / update / delete / undo / add_target / remove_target.")] string action = "",
            [Description("Schema name. Required: update/delete. Auto-generated on create.")] string relationship_name = "",
            [Description("Parent (1:N create, add/remove target).")] string referenced_entity = "",
            [Description("Child (1:N create).")] string referencing_entity = "",
            [Description("First entity for N:N.")] string entity1 = "",
            [Description("Second entity for N:N.")] string entity2 = "",
            [Description("N:N intersect entity. Auto if empty.")] string intersect_entity_name = "",
            [Description("Entity with polymorphic lookup (add/remove target).")] string entity_name = "",
            [Description("Polymorphic lookup logical name.")] string attribute_name = "",
            [Description("Parental / Referential / ReferentialRestrictDelete.")] string cascade_preset = "",
            [Description("Override cascade Assign behavior.")] string cascade_assign = "",
            [Description("Override cascade Delete behavior.")] string cascade_delete = "",
            [Description("Override cascade Merge behavior.")] string cascade_merge = "",
            [Description("Override cascade Reparent behavior.")] string cascade_reparent = "",
            [Description("Override cascade Share behavior.")] string cascade_share = "",
            [Description("Override cascade Unshare behavior.")] string cascade_unshare = "",
            [Description("UseCollectionName / UseLabel / DoNotDisplay.")] string menu_behavior = "",
            [Description("Details / Sales / Service / Marketing.")] string menu_group = "",
            [Description("Associated relationship menu order for create_1n/create_nn/add_target; default 10000. For update, 10000 means leave the existing order unchanged.")] int menu_order = 10000,
            [Description("1:N create only.")] string lookup_display_name = "",
            [Description("Unmanaged solution unique or display name. Required for create_1n, create_nn, add_target. Optional on update/undo to add the relationship to the solution.")] string solution_name = "",
            [Description("Self-referential 1:N (create_1n/update). 1 per entity, referenced=referencing.")] bool? is_hierarchical = null,
            [Description("Override cascade RollupView behavior (NoCascade / Cascade only).")] string cascade_rollup_view = "",
            [Description("Internal in Dataverse — rejected if provided.")] string cascade_archive = "",
            [Description("Menu display label (required when menu_behavior='UseLabel').")] string menu_label = "",
            [Description("LCID for menu_label (default 1033).")] int? menu_label_lcid = null,
            [Description("N:N Entity1 AssociatedMenuConfiguration JSON object ({behavior, group, order, label, lcid}).")] string entity1_menu = "",
            [Description("N:N Entity2 AssociatedMenuConfiguration JSON object ({behavior, group, order, label, lcid}).")] string entity2_menu = "",
            [Description("N:N side selector ('entity1', 'entity2', or non-self-ref entity logical name) when using menu_* fields.")] string menu_side = "",
            [Description("Backup snapshot path for action='undo'.")] string backup_path = "") =>
            manage_relationship_async(
                action, relationship_name, referenced_entity, referencing_entity, entity1, entity2, intersect_entity_name,
                entity_name, attribute_name, cascade_preset, cascade_assign, cascade_delete, cascade_merge, cascade_reparent,
                cascade_share, cascade_unshare, menu_behavior, menu_group, menu_order, lookup_display_name, solution_name,
                is_hierarchical, CancellationToken.None,
                cascade_rollup_view, cascade_archive, menu_label, menu_label_lcid, entity1_menu, entity2_menu, menu_side, backup_path).GetAwaiter().GetResult();

        internal async Task<CallToolResult> manage_relationship_async(
            string action = "",
            string relationship_name = "",
            string referenced_entity = "",
            string referencing_entity = "",
            string entity1 = "",
            string entity2 = "",
            string intersect_entity_name = "",
            string entity_name = "",
            string attribute_name = "",
            string cascade_preset = "",
            string cascade_assign = "",
            string cascade_delete = "",
            string cascade_merge = "",
            string cascade_reparent = "",
            string cascade_share = "",
            string cascade_unshare = "",
            string menu_behavior = "",
            string menu_group = "",
            int menu_order = 10000,
            string lookup_display_name = "",
            string solution_name = "",
            bool? is_hierarchical = null,
            CancellationToken cancellationToken = default,
            string cascade_rollup_view = "",
            string cascade_archive = "",
            string menu_label = "",
            int? menu_label_lcid = null,
            string entity1_menu = "",
            string entity2_menu = "",
            string menu_side = "",
            string backup_path = "")
        {
            try
            {
                if (string.IsNullOrWhiteSpace(action))
                    return Error("action is required. Valid actions: create_1n, create_nn, update, delete, undo, add_target, remove_target");

                action = action.Trim().ToLowerInvariant();

                return action switch
                {
                    "create_1n" => HandleCreate1N(referenced_entity, referencing_entity, relationship_name,
                        cascade_preset, cascade_assign, cascade_delete, cascade_merge, cascade_reparent, cascade_share, cascade_unshare,
                        menu_behavior, menu_group, menu_order, lookup_display_name, solution_name, is_hierarchical == true, attribute_name,
                        cascade_rollup_view, cascade_archive, menu_label, menu_label_lcid),
                    "create_nn" => HandleCreateNN(entity1, entity2, relationship_name, intersect_entity_name, solution_name,
                        entity1_menu, entity2_menu, menu_behavior, menu_group, menu_order, menu_label, menu_label_lcid, menu_side),
                    "update" => HandleUpdate(relationship_name,
                        cascade_preset, cascade_assign, cascade_delete, cascade_merge, cascade_reparent, cascade_share, cascade_unshare,
                        menu_behavior, menu_group, menu_order, is_hierarchical, solution_name,
                        cascade_rollup_view, cascade_archive, menu_label, menu_label_lcid, entity1_menu, entity2_menu, menu_side, entity_name),
                    "delete" => await HandleDeleteAsync(relationship_name, cancellationToken).ConfigureAwait(false),
                    "undo" => await RelationshipUndoOperation.RunUndoAsync(
                        _orgService, _options, _context, backup_path, solution_name,
                        WorkspaceFolder, EnvironmentLabel, EnvironmentHost, AskUser, cancellationToken).ConfigureAwait(false),
                    "add_target" => HandleAddTarget(entity_name, attribute_name, referenced_entity, relationship_name,
                        cascade_preset, cascade_assign, cascade_delete, cascade_merge, cascade_reparent, cascade_share, cascade_unshare,
                        menu_behavior, menu_group, menu_order, solution_name,
                        cascade_rollup_view, cascade_archive, menu_label, menu_label_lcid),
                    "remove_target" => await HandleRemoveTargetAsync(entity_name, attribute_name, referenced_entity, cancellationToken).ConfigureAwait(false),
                    _ => Error($"Invalid action '{action}'.",
                        "Provide one of: 'create_1n', 'create_nn', 'update', 'delete', 'undo', 'add_target', 'remove_target'.")
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private CallToolResult HandleCreate1N(string referencedEntity, string referencingEntity, string relationshipName,
            string cascadePreset, string cascadeAssign, string cascadeDelete, string cascadeMerge, string cascadeReparent, string cascadeShare, string cascadeUnshare,
            string menuBehavior, string menuGroup, int menuOrder, string lookupDisplayName, string solutionName, bool isHierarchical, string attributeName = "",
            string cascadeRollupView = "", string cascadeArchive = "", string menuLabel = "", int? menuLabelLcid = null)
        {
            if (string.IsNullOrWhiteSpace(referencedEntity))
                return Error("referenced_entity is required for create_1n (the parent/referenced entity).",
                    "Call read_instruction(name='docs://schema_tools_guide', section='relationship') for creation examples.");
            if (string.IsNullOrWhiteSpace(referencingEntity))
                return Error("referencing_entity is required for create_1n (the child/referencing entity).",
                    "Call read_instruction(name='docs://schema_tools_guide', section='relationship') for creation examples.");

            var archiveError = RelationshipUndoOperation.ValidateArchiveNotProvided(cascadeArchive);
            if (archiveError != null) return archiveError;

            if (!RelationshipUndoOperation.TryParseRollupView(cascadeRollupView, out var rollupView, out var rollupError))
                return rollupError;

            var menuInput = new RelationshipUndoOperation.MenuConfigInput
            {
                Behavior = string.IsNullOrWhiteSpace(menuBehavior) ? null : menuBehavior,
                Group = string.IsNullOrWhiteSpace(menuGroup) ? null : menuGroup,
                Order = menuOrder,
                Label = string.IsNullOrWhiteSpace(menuLabel) ? null : menuLabel,
                Lcid = menuLabelLcid
            };
            if (!RelationshipUndoOperation.TryBuildCreateMenuConfiguration(menuInput, "menu_", out var menuConfig, out var menuError))
                return menuError;

            if (!TryResolveEntityInput(referencedEntity, "referenced_entity", out referencedEntity, out var resolveError))
                return resolveError;
            if (!TryResolveEntityInput(referencingEntity, "referencing_entity", out referencingEntity, out resolveError))
                return resolveError;

            if (isHierarchical && referencedEntity != referencingEntity)
                return Error($"is_hierarchical=true is only valid for self-referential relationships (referenced_entity must equal referencing_entity). Got: referenced='{referencedEntity}', referencing='{referencingEntity}'.",
                    "Set referenced_entity = referencing_entity for a hierarchical relationship, or omit is_hierarchical.");

            if (string.IsNullOrWhiteSpace(solutionName))
                return Error("solution_name is required for create_1n so the publisher prefix can be resolved.",
                    "Provide solution_name (e.g., 'MyCustomSolution') to auto-resolve the prefix. Use inspect_metadata(resource='solution_components') to find valid solution names.");

            var solResult = SolutionResolverHelper.Resolve(_orgService, solutionName);
            if (!solResult.IsSuccess) return Error(solResult.Error);

            if (string.IsNullOrWhiteSpace(relationshipName))
                relationshipName = BuildRelationshipName(solResult.Prefix, referencedEntity, referencingEntity);
            if (relationshipName.Length > 100)
                relationshipName = relationshipName[..100];

            if (string.IsNullOrWhiteSpace(lookupDisplayName))
                lookupDisplayName = StripPublisherPrefix(referencedEntity, solResult.Prefix);

            string lookupSchemaName;
            string lookupLogicalName;
            if (!string.IsNullOrWhiteSpace(attributeName))
            {
                var explicitAttr = attributeName.Trim();
                if (!System.Text.RegularExpressions.Regex.IsMatch(explicitAttr, "^[a-zA-Z][a-zA-Z0-9_]*$"))
                    return Error($"Invalid attribute_name '{explicitAttr}'.",
                        $"Use letters, digits, and underscores starting with publisher prefix '{solResult.Prefix}_' (e.g., '{solResult.Prefix}_accountid').");
                var requiredPrefix = $"{solResult.Prefix}_";
                if (!explicitAttr.StartsWith(requiredPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (explicitAttr.Contains('_'))
                        return Error($"attribute_name '{explicitAttr}' must start with solution publisher prefix '{requiredPrefix}'.",
                            $"Use '{requiredPrefix}<name>' or omit attribute_name to auto-generate it from lookup_display_name.");
                    explicitAttr = $"{requiredPrefix}{explicitAttr}";
                }
                lookupSchemaName = explicitAttr;
                lookupLogicalName = explicitAttr.ToLowerInvariant();
            }
            else
            {
                (lookupSchemaName, lookupLogicalName) = BuildLookupAttributeNames(lookupDisplayName, solResult.Prefix);
            }

            var cascade = BuildCascadeConfiguration(cascadePreset, cascadeAssign, cascadeDelete, cascadeMerge, cascadeReparent, cascadeShare, cascadeUnshare);
            if (rollupView.HasValue)
                cascade.RollupView = rollupView.Value;

            var request = new CreateOneToManyRequest
            {
                OneToManyRelationship = new OneToManyRelationshipMetadata
                {
                    SchemaName = relationshipName,
                    ReferencedEntity = referencedEntity,
                    ReferencingEntity = referencingEntity,
                    IsHierarchical = isHierarchical,
                    AssociatedMenuConfiguration = menuConfig,
                    CascadeConfiguration = cascade
                },
                Lookup = new LookupAttributeMetadata
                {
                    SchemaName = lookupSchemaName,
                    LogicalName = lookupLogicalName,
                    DisplayName = new Label(lookupDisplayName.Trim(), McpHelper.GetBaseLanguageCode(_orgService)),
                    RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
                }
            };

            SolutionComponentCreateHelper.ApplySolutionUniqueName(request, solResult.UniqueName);

            if (_options.DryRun)
                return DryRun($"Would CREATE 1:N relationship '{relationshipName}' ({referencedEntity} -> {referencingEntity}) with lookup '{lookupLogicalName}'{(isHierarchical ? " [IsHierarchical=true]" : "") }.",
                    new ManageRelationshipResult
                    {
                        Action = "create_1n",
                        RelationshipName = relationshipName,
                        RelationshipType = "1:N",
                        ReferencedEntity = referencedEntity,
                        ReferencingEntity = referencingEntity,
                        LookupAttributeName = lookupLogicalName,
                        IsHierarchical = isHierarchical,
                        CascadeRollupView = cascade.RollupView?.ToString(),
                        SolutionName = solResult.UniqueName,
                        CreateMode = "metadata",
                        IsAddToSolution = true,
                        AddToSolutionMethod = "SolutionUniqueName",
                        Status = "not_executed",
                        Published = false
                    });

            Guid metadataId = Guid.Empty;
            var createSuccess = MetadataRetryHelper.RetryOnLockContention(() =>
            {
                var response = (CreateOneToManyResponse)DataverseMutationExecutor.Execute(_context, _orgService, request);
                metadataId = response.RelationshipId;
            }, $"create 1:N relationship '{relationshipName}' ({referencedEntity} -> {referencingEntity})");

            if (!createSuccess)
            {
                return Error(
                    $"Failed to create relationship '{relationshipName}' after multiple retry attempts.\n" +
                    $"Reason: Lock contention or table metadata has not propagated.\n" +
                    $"Hint: Wait 30 seconds and retry manually. If creating multiple relationships, use a phased approach:\n" +
                    $"  1. Create all tables first\n" +
                    $"  2. Wait 15-20 seconds\n" +
                    $"  3. Create all columns\n" +
                    $"  4. Wait 15-20 seconds\n" +
                    $"  5. Create all relationships");
            }

            var published = PublishHelper.PublishEntity(_context, _orgService, referencingEntity, waitSeconds: 20);
            EntityParserHelper.InvalidateAttributeMetadata(_orgService, referencingEntity);
            EntityParserHelper.InvalidateAttributeMetadata(_orgService, referencedEntity);

            return Success($"Created 1:N relationship '{relationshipName}' ({referencedEntity} -> {referencingEntity}) with lookup '{lookupLogicalName}', published={(published ? "yes" : "no")}.", new ManageRelationshipResult
            {
                Action = "create_1n",
                RelationshipName = relationshipName,
                RelationshipType = "OneToMany",
                ReferencedEntity = referencedEntity,
                ReferencingEntity = referencingEntity,
                LookupAttributeName = lookupLogicalName,
                IsHierarchical = isHierarchical,
                CascadeAssign = cascade.Assign?.ToString(),
                CascadeDelete = cascade.Delete?.ToString(),
                CascadeMerge = cascade.Merge?.ToString(),
                CascadeReparent = cascade.Reparent?.ToString(),
                CascadeShare = cascade.Share?.ToString(),
                CascadeUnshare = cascade.Unshare?.ToString(),
                CascadeRollupView = cascade.RollupView?.ToString(),
                MetadataId = metadataId.ToString(),
                SolutionName = string.IsNullOrWhiteSpace(solResult.UniqueName) ? null : solResult.UniqueName,
                CreateMode = SolutionComponentCreateMode.MetadataCreateRequest.ToString(),
                IsAddToSolution = !string.IsNullOrWhiteSpace(solResult.UniqueName),
                AddToSolutionMethod = string.IsNullOrWhiteSpace(solResult.UniqueName) ? "none" : "SolutionUniqueName",
                Published = published,
                Status = "Created"
            });
        }

        private CallToolResult HandleCreateNN(string entity1, string entity2, string relationshipName, string intersectEntityName,
            string solutionName, string entity1Menu = "", string entity2Menu = "",
            string menuBehavior = "", string menuGroup = "", int menuOrder = 10000, string menuLabel = "", int? menuLabelLcid = null, string menuSide = "")
        {
            if (string.IsNullOrWhiteSpace(entity1))
                return Error("entity1 is required for create_nn.",
                    "Call read_instruction(name='docs://schema_tools_guide', section='relationship') for creation examples.");
            if (string.IsNullOrWhiteSpace(entity2))
                return Error("entity2 is required for create_nn.",
                    "Call read_instruction(name='docs://schema_tools_guide', section='relationship') for creation examples.");

            if (!RelationshipUndoOperation.TryParseMenuConfigJson(entity1Menu, "entity1_menu", out var e1MenuInput, out var e1ParseErr))
                return e1ParseErr;
            if (!RelationshipUndoOperation.TryParseMenuConfigJson(entity2Menu, "entity2_menu", out var e2MenuInput, out var e2ParseErr))
                return e2ParseErr;

            if (!TryResolveEntityInput(entity1, "entity1", out entity1, out var resolveError))
                return resolveError;
            if (!TryResolveEntityInput(entity2, "entity2", out entity2, out resolveError))
                return resolveError;

            var hasTopLevelMenu = !string.IsNullOrWhiteSpace(menuBehavior) || !string.IsNullOrWhiteSpace(menuGroup) ||
                                  menuOrder != 10000 || !string.IsNullOrWhiteSpace(menuLabel) || menuLabelLcid.HasValue;
            if (hasTopLevelMenu)
            {
                if (!TryResolveManyToManySide(entity1, entity2, relationshipName, menuSide, "", out var side, out var sideErr))
                    return sideErr;

                var topInput = new RelationshipUndoOperation.MenuConfigInput
                {
                    Behavior = string.IsNullOrWhiteSpace(menuBehavior) ? null : menuBehavior,
                    Group = string.IsNullOrWhiteSpace(menuGroup) ? null : menuGroup,
                    Order = menuOrder,
                    Label = string.IsNullOrWhiteSpace(menuLabel) ? null : menuLabel,
                    Lcid = menuLabelLcid
                };
                if (side == 1) e1MenuInput ??= topInput;
                else e2MenuInput ??= topInput;
            }

            if (!RelationshipUndoOperation.TryBuildCreateMenuConfiguration(e1MenuInput, "entity1_menu.", out var entity1MenuConfig, out var e1BuildErr))
                return e1BuildErr;
            if (!RelationshipUndoOperation.TryBuildCreateMenuConfiguration(e2MenuInput, "entity2_menu.", out var entity2MenuConfig, out var e2BuildErr))
                return e2BuildErr;

            if (string.IsNullOrWhiteSpace(solutionName))
                return Error("solution_name is required for create_nn so the publisher prefix can be resolved.",
                    "Provide solution_name (e.g., 'MyCustomSolution') to auto-resolve the prefix. Use inspect_metadata(resource='solution_components') to find valid solution names.");

            var solResult = SolutionResolverHelper.Resolve(_orgService, solutionName);
            if (!solResult.IsSuccess) return Error(solResult.Error);

            if (string.IsNullOrWhiteSpace(relationshipName))
                relationshipName = $"{solResult.Prefix}_{entity1}_{entity2}";
            if (relationshipName.Length > 100)
                relationshipName = relationshipName[..100];

            if (string.IsNullOrWhiteSpace(intersectEntityName))
                intersectEntityName = $"{solResult.Prefix}_{entity1}_{entity2}";
            if (intersectEntityName.Length > 100)
                intersectEntityName = intersectEntityName[..100];

            var request = new CreateManyToManyRequest
            {
                IntersectEntitySchemaName = intersectEntityName,
                ManyToManyRelationship = new ManyToManyRelationshipMetadata
                {
                    SchemaName = relationshipName,
                    Entity1LogicalName = entity1,
                    Entity2LogicalName = entity2,
                    Entity1AssociatedMenuConfiguration = entity1MenuConfig,
                    Entity2AssociatedMenuConfiguration = entity2MenuConfig
                }
            };

            SolutionComponentCreateHelper.ApplySolutionUniqueName(request, solResult.UniqueName);

            if (_options.DryRun)
                return DryRun($"Would CREATE N:N relationship '{relationshipName}' between '{entity1}' and '{entity2}' (intersect: '{intersectEntityName}').", new ManageRelationshipResult
                {
                    Action = "create_nn",
                    RelationshipName = relationshipName,
                    RelationshipType = "N:N",
                    Entity1 = entity1,
                    Entity2 = entity2,
                    IntersectEntityName = intersectEntityName,
                    SolutionName = solResult.UniqueName,
                    CreateMode = "metadata",
                    IsAddToSolution = true,
                    AddToSolutionMethod = "SolutionUniqueName",
                    Status = "not_executed",
                    Published = false
                });

            var response = (CreateManyToManyResponse)DataverseMutationExecutor.Execute(_context, _orgService, request);
            var metadataId = response.ManyToManyRelationshipId;
            var published = PublishHelper.PublishEntity(_context, _orgService, entity1);
            EntityParserHelper.InvalidateAttributeMetadata(_orgService, entity1);
            EntityParserHelper.InvalidateAttributeMetadata(_orgService, entity2);
            EntityParserHelper.InvalidateAttributeMetadata(_orgService, intersectEntityName);

            return Success($"Created N:N relationship '{relationshipName}' between '{entity1}' and '{entity2}' (intersect: '{intersectEntityName}'), published={(published ? "yes" : "no")}.", new ManageRelationshipResult
            {
                Action = "create_nn",
                RelationshipName = relationshipName,
                RelationshipType = "ManyToMany",
                Entity1 = entity1,
                Entity2 = entity2,
                IntersectEntityName = intersectEntityName,
                MetadataId = metadataId.ToString(),
                SolutionName = string.IsNullOrWhiteSpace(solResult.UniqueName) ? null : solResult.UniqueName,
                CreateMode = SolutionComponentCreateMode.MetadataCreateRequest.ToString(),
                IsAddToSolution = !string.IsNullOrWhiteSpace(solResult.UniqueName),
                AddToSolutionMethod = string.IsNullOrWhiteSpace(solResult.UniqueName) ? "none" : "SolutionUniqueName",
                Published = published,
                Status = "Created"
            });
        }

        private CallToolResult HandleUpdate(string relationshipName,
            string cascadePreset, string cascadeAssign, string cascadeDelete, string cascadeMerge, string cascadeReparent, string cascadeShare, string cascadeUnshare,
            string menuBehavior, string menuGroup, int menuOrder, bool? isHierarchical, string solutionName,
            string cascadeRollupView = "", string cascadeArchive = "", string menuLabel = "", int? menuLabelLcid = null,
            string entity1Menu = "", string entity2Menu = "", string menuSide = "", string entityName = "")
        {
            if (string.IsNullOrWhiteSpace(relationshipName))
                return Error("relationship_name is required for update.",
                    "Use inspect_metadata(resource='tables') with entity_name to find relationship_name. Call read_instruction(name='docs://schema_tools_guide', section='relationship') for cascade preset and type values.");

            var archiveError = RelationshipUndoOperation.ValidateArchiveNotProvided(cascadeArchive);
            if (archiveError != null) return archiveError;

            if (!RelationshipUndoOperation.TryParseRollupView(cascadeRollupView, out var rollupView, out var rollupError))
                return rollupError;

            relationshipName = relationshipName.Trim();

            string solutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var solution = SolutionResolverHelper.Resolve(_orgService, solutionName, requireUnmanaged: true);
                if (!solution.IsSuccess)
                    return Error(solution.Error, "Use inspect_metadata(resource='solution_components') to find valid solution names.");
                solutionUniqueName = solution.UniqueName;
            }

            var retrieveResponse = (RetrieveRelationshipResponse)_orgService.Execute(new RetrieveRelationshipRequest { Name = relationshipName, RetrieveAsIfPublished = true });
            var metadata = retrieveResponse.RelationshipMetadata;

            var changes = new Dictionary<string, UpdateAttributeChange>();
            var warnings = new List<string>();
            string entityToPublish = null;

            bool hasStandardCascadeInput = !string.IsNullOrWhiteSpace(cascadePreset) || !string.IsNullOrWhiteSpace(cascadeAssign) ||
                !string.IsNullOrWhiteSpace(cascadeDelete) || !string.IsNullOrWhiteSpace(cascadeMerge) ||
                !string.IsNullOrWhiteSpace(cascadeReparent) || !string.IsNullOrWhiteSpace(cascadeShare) || !string.IsNullOrWhiteSpace(cascadeUnshare);

            if (metadata is OneToManyRelationshipMetadata oneToMany)
            {
                entityToPublish = oneToMany.ReferencingEntity;
                oneToMany.CascadeConfiguration ??= new CascadeConfiguration();
                var cascade = oneToMany.CascadeConfiguration;

                if (hasStandardCascadeInput)
                {
                    var newCascade = BuildCascadeConfiguration(cascadePreset, cascadeAssign, cascadeDelete, cascadeMerge, cascadeReparent, cascadeShare, cascadeUnshare);
                    if (cascade.Assign != newCascade.Assign) { changes["cascadeAssign"] = new UpdateAttributeChange { OldValue = cascade.Assign?.ToString(), NewValue = newCascade.Assign?.ToString() }; cascade.Assign = newCascade.Assign; }
                    if (cascade.Delete != newCascade.Delete) { changes["cascadeDelete"] = new UpdateAttributeChange { OldValue = cascade.Delete?.ToString(), NewValue = newCascade.Delete?.ToString() }; cascade.Delete = newCascade.Delete; }
                    if (cascade.Merge != newCascade.Merge) { changes["cascadeMerge"] = new UpdateAttributeChange { OldValue = cascade.Merge?.ToString(), NewValue = newCascade.Merge?.ToString() }; cascade.Merge = newCascade.Merge; }
                    if (cascade.Reparent != newCascade.Reparent) { changes["cascadeReparent"] = new UpdateAttributeChange { OldValue = cascade.Reparent?.ToString(), NewValue = newCascade.Reparent?.ToString() }; cascade.Reparent = newCascade.Reparent; }
                    if (cascade.Share != newCascade.Share) { changes["cascadeShare"] = new UpdateAttributeChange { OldValue = cascade.Share?.ToString(), NewValue = newCascade.Share?.ToString() }; cascade.Share = newCascade.Share; }
                    if (cascade.Unshare != newCascade.Unshare) { changes["cascadeUnshare"] = new UpdateAttributeChange { OldValue = cascade.Unshare?.ToString(), NewValue = newCascade.Unshare?.ToString() }; cascade.Unshare = newCascade.Unshare; }
                }

                // L239.1: RollupView updated independently; Archive is never modified and preserved as-is.
                if (rollupView.HasValue && cascade.RollupView != rollupView.Value)
                {
                    changes["cascadeRollupView"] = new UpdateAttributeChange { OldValue = cascade.RollupView?.ToString(), NewValue = rollupView.Value.ToString() };
                    cascade.RollupView = rollupView.Value;
                }

                // L240.1: AssociatedMenuConfiguration + UseLabel + LCID
                var hasMenuInput = !string.IsNullOrWhiteSpace(menuBehavior) || !string.IsNullOrWhiteSpace(menuGroup) ||
                                   menuOrder != 10000 || !string.IsNullOrWhiteSpace(menuLabel) || menuLabelLcid.HasValue;
                if (hasMenuInput)
                {
                    oneToMany.AssociatedMenuConfiguration ??= new AssociatedMenuConfiguration();
                    var menuInput = new RelationshipUndoOperation.MenuConfigInput
                    {
                        Behavior = string.IsNullOrWhiteSpace(menuBehavior) ? null : menuBehavior,
                        Group = string.IsNullOrWhiteSpace(menuGroup) ? null : menuGroup,
                        Order = menuOrder,
                        Label = string.IsNullOrWhiteSpace(menuLabel) ? null : menuLabel,
                        Lcid = menuLabelLcid
                    };
                    if (!RelationshipUndoOperation.TryApplyMenuUpdate(
                            oneToMany.AssociatedMenuConfiguration, menuInput, "menu", "menu_", ignoreOrderWhen10000: true, changes, out var menuErr))
                        return menuErr;
                }

                // L240.2: explicit bool? handling (true -> enable, false -> disable explicitly, null -> preserve)
                if (isHierarchical.HasValue)
                {
                    if (isHierarchical.Value)
                    {
                        if (oneToMany.ReferencedEntity != oneToMany.ReferencingEntity)
                            return Error($"is_hierarchical=true is only valid for self-referential relationships. '{relationshipName}' links '{oneToMany.ReferencedEntity}' -> '{oneToMany.ReferencingEntity}' which are different entities.",
                                "Update a self-referential relationship (referenced entity = referencing entity), or omit is_hierarchical.");
                        if (oneToMany.IsHierarchical != true)
                        {
                            changes["isHierarchical"] = new UpdateAttributeChange { OldValue = oneToMany.IsHierarchical?.ToString()?.ToLowerInvariant() ?? "false", NewValue = "true" };
                            oneToMany.IsHierarchical = true;
                        }
                    }
                    else
                    {
                        if (oneToMany.IsHierarchical == true)
                        {
                            changes["isHierarchical"] = new UpdateAttributeChange { OldValue = "true", NewValue = "false" };
                            oneToMany.IsHierarchical = false;
                        }
                    }
                }
            }
            else if (metadata is ManyToManyRelationshipMetadata manyToMany)
            {
                entityToPublish = manyToMany.Entity1LogicalName;

                if (hasStandardCascadeInput || rollupView.HasValue)
                    warnings.Add("N:N relationships do not support cascade configuration changes.");

                // L240.3: N:N AssociatedMenuConfiguration (entity1_menu / entity2_menu or menu_side + menu_*)
                if (!RelationshipUndoOperation.TryParseMenuConfigJson(entity1Menu, "entity1_menu", out var e1MenuInput, out var e1ParseErr))
                    return e1ParseErr;
                if (!RelationshipUndoOperation.TryParseMenuConfigJson(entity2Menu, "entity2_menu", out var e2MenuInput, out var e2ParseErr))
                    return e2ParseErr;

                var hasTopLevelMenu = !string.IsNullOrWhiteSpace(menuBehavior) || !string.IsNullOrWhiteSpace(menuGroup) ||
                                      menuOrder != 10000 || !string.IsNullOrWhiteSpace(menuLabel) || menuLabelLcid.HasValue;
                if (hasTopLevelMenu)
                {
                    if (!TryResolveManyToManySide(manyToMany.Entity1LogicalName, manyToMany.Entity2LogicalName, relationshipName, menuSide, entityName, out var side, out var sideErr))
                        return sideErr;

                    var topInput = new RelationshipUndoOperation.MenuConfigInput
                    {
                        Behavior = string.IsNullOrWhiteSpace(menuBehavior) ? null : menuBehavior,
                        Group = string.IsNullOrWhiteSpace(menuGroup) ? null : menuGroup,
                        Order = menuOrder,
                        Label = string.IsNullOrWhiteSpace(menuLabel) ? null : menuLabel,
                        Lcid = menuLabelLcid
                    };
                    if (side == 1) e1MenuInput ??= topInput;
                    else e2MenuInput ??= topInput;
                }

                if (e1MenuInput != null && e1MenuInput.HasAnyField)
                {
                    manyToMany.Entity1AssociatedMenuConfiguration ??= new AssociatedMenuConfiguration();
                    if (!RelationshipUndoOperation.TryApplyMenuUpdate(
                            manyToMany.Entity1AssociatedMenuConfiguration, e1MenuInput, "entity1Menu", "entity1_menu.", ignoreOrderWhen10000: false, changes, out var e1Err))
                        return e1Err;
                }

                if (e2MenuInput != null && e2MenuInput.HasAnyField)
                {
                    manyToMany.Entity2AssociatedMenuConfiguration ??= new AssociatedMenuConfiguration();
                    if (!RelationshipUndoOperation.TryApplyMenuUpdate(
                            manyToMany.Entity2AssociatedMenuConfiguration, e2MenuInput, "entity2Menu", "entity2_menu.", ignoreOrderWhen10000: false, changes, out var e2Err))
                        return e2Err;
                }

                // Preserve existing behavior when N:N update is called with no menu or cascade args:
                // if neither menu nor cascade inputs were provided, emit the existing no-cascade warning only when cascade was attempted,
                // otherwise fall through to "No changes detected".
            }
            else
            {
                return Error($"Unknown relationship type for '{relationshipName}'.");
            }

            if (changes.Count == 0 && warnings.Count == 0)
                return Error($"No changes detected for relationship '{relationshipName}'.",
                    "Provide cascade_preset, cascade_* overrides, menu_* values, entity1_menu/entity2_menu, or is_hierarchical to update.");

            SolutionComponentCreateResult association = null;
            if (changes.Count > 0)
            {
                if (_options.DryRun)
                    return DryRun($"Would UPDATE relationship '{relationshipName}' with {changes.Count} change(s).", new ManageRelationshipResult
                    {
                        Action = "update",
                        RelationshipName = relationshipName,
                        Changes = changes,
                        SolutionName = solutionUniqueName,
                        Status = "not_executed",
                        Published = false
                    });

                var updateRequest = new UpdateRelationshipRequest
                {
                    Relationship = metadata,
                    MergeLabels = true
                };
                SolutionComponentCreateHelper.ApplySolutionUniqueName(updateRequest, solutionUniqueName);
                DataverseMutationExecutor.Execute(_context, _orgService, updateRequest);
                if (solutionUniqueName != null)
                    association = SolutionComponentCreateHelper.AddExistingComponent(_context, _orgService,
                        metadata.MetadataId.GetValueOrDefault(), RelationshipComponentType, solutionUniqueName);
            }

            var published = false;
            if (changes.Count > 0)
            {
                if (metadata is ManyToManyRelationshipMetadata)
                    published = PublishHelper.PublishEntities(_context, _orgService, CollectEntitiesToPublish(metadata));
                else if (entityToPublish != null)
                    published = PublishHelper.PublishEntity(_context, _orgService, entityToPublish);

                foreach (var ent in CollectEntitiesToPublish(metadata))
                    EntityParserHelper.InvalidateAttributeMetadata(_orgService, ent);
            }

            var summary = $"Updated relationship '{relationshipName}' with {changes.Count} change(s), published={(published ? "yes" : "no")}.";
            if (association?.AddToSolutionWarning != null)
            {
                var warning = $"Could not add the relationship to solution '{association.SolutionUniqueName}'. {association.AddToSolutionWarning}";
                warnings.Add(warning);
                summary += $" {warning}";
            }

            return Success(summary, new ManageRelationshipResult
            {
                Action = "update",
                RelationshipName = relationshipName,
                RelationshipType = metadata is OneToManyRelationshipMetadata ? "OneToMany" : "ManyToMany",
                IsHierarchical = metadata is OneToManyRelationshipMetadata otm2 ? otm2.IsHierarchical : null,
                CascadeRollupView = metadata is OneToManyRelationshipMetadata otm3 ? otm3.CascadeConfiguration?.RollupView?.ToString() : null,
                MetadataId = metadata.MetadataId?.ToString(),
                SolutionName = association?.SolutionUniqueName,
                IsAddToSolution = association?.IsAddToSolution,
                AddToSolutionMethod = association?.AddToSolutionMethod,
                AddToSolutionWarning = association?.AddToSolutionWarning,
                Published = published,
                Changes = changes.Count > 0 ? changes : null,
                Warnings = warnings.Count > 0 ? warnings : null,
                Status = changes.Count > 0 ? "Updated" : "NoChanges"
            });
        }

        private bool TryResolveManyToManySide(string entity1Logical, string entity2Logical, string relationshipName,
            string menuSide, string fallbackEntityName, out int side, out CallToolResult error)
        {
            side = 0;
            error = null;
            var isSelfRef = string.Equals(entity1Logical, entity2Logical, StringComparison.OrdinalIgnoreCase);
            var token = !string.IsNullOrWhiteSpace(menuSide)
                ? menuSide.Trim()
                : (!string.IsNullOrWhiteSpace(fallbackEntityName) ? fallbackEntityName.Trim() : "");

            if (string.IsNullOrWhiteSpace(token))
            {
                error = Error(
                    $"Ambiguous N:N menu target for '{relationshipName}': specify 'entity1_menu'/'entity2_menu' or set menu_side='entity1'/'entity2'.",
                    isSelfRef
                        ? "Self-referencing N:N relationships require explicit 'entity1' or 'entity2' side selection."
                        : $"Valid sides: 'entity1' ({entity1Logical}) or 'entity2' ({entity2Logical}).");
                return false;
            }

            if (string.Equals(token, "entity1", StringComparison.OrdinalIgnoreCase))
            {
                side = 1;
                return true;
            }
            if (string.Equals(token, "entity2", StringComparison.OrdinalIgnoreCase))
            {
                side = 2;
                return true;
            }

            if (isSelfRef)
            {
                error = Error(
                    $"Ambiguous side '{token}' for self-referencing N:N relationship '{relationshipName}' ({entity1Logical} <-> {entity2Logical}).",
                    "Use 'entity1_menu'/'entity2_menu' or menu_side='entity1'/'entity2' — passing a table name is ambiguous when both sides are the same table.");
                return false;
            }

            if (string.Equals(token, entity1Logical, StringComparison.OrdinalIgnoreCase))
            {
                side = 1;
                return true;
            }
            if (string.Equals(token, entity2Logical, StringComparison.OrdinalIgnoreCase))
            {
                side = 2;
                return true;
            }

            error = Error(
                $"Invalid menu_side '{token}' for N:N relationship '{relationshipName}'.",
                $"Valid values: 'entity1', 'entity2', '{entity1Logical}', or '{entity2Logical}'.");
            return false;
        }

        private async Task<CallToolResult> HandleDeleteAsync(string relationshipName, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(relationshipName))
                return Error("relationship_name is required for delete.",
                    "Use inspect_metadata(resource='tables') with entity_name to find relationship_name.");

            cancellationToken.ThrowIfCancellationRequested();
            relationshipName = relationshipName.Trim();

            var retrieveResponse = (RetrieveRelationshipResponse)_orgService.Execute(new RetrieveRelationshipRequest { Name = relationshipName, RetrieveAsIfPublished = true });
            var metadata = retrieveResponse?.RelationshipMetadata;
            if (metadata == null)
                return Error($"Relationship '{relationshipName}' was not found.",
                    "Use inspect_metadata(resource='tables') with entity_name to find relationship_name.");

            // Fast-fail system / managed relationships BEFORE dependency query, DryRun, or Elicitation.
            if (metadata.IsCustomRelationship == false)
                return Error($"System/standard relationship '{relationshipName}' cannot be deleted.",
                    "Only unmanaged custom relationships can be deleted in Dataverse.");
            if (metadata.IsManaged == true)
                return Error($"Managed relationship '{relationshipName}' cannot be deleted.",
                    "Uninstall the managed solution that owns this relationship instead.");

            var otmMeta = metadata as OneToManyRelationshipMetadata;
            var mtmMeta = metadata as ManyToManyRelationshipMetadata;
            AttributeMetadata lookupAttrMetadata = null;

            // Fast-fail deletion dependencies for Relationship (ComponentType = 10) and, for 1:N, its backing Lookup Attribute (ComponentType = 2).
            if (metadata.MetadataId is Guid relMetadataId && relMetadataId != Guid.Empty)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Guid? lookupAttrId = null;
                if (otmMeta != null && !string.IsNullOrWhiteSpace(otmMeta.ReferencingEntity) && !string.IsNullOrWhiteSpace(otmMeta.ReferencingAttribute))
                {
                    try
                    {
                        var attrResp = (RetrieveAttributeResponse)_orgService.Execute(new RetrieveAttributeRequest
                        {
                            EntityLogicalName = otmMeta.ReferencingEntity,
                            LogicalName = otmMeta.ReferencingAttribute,
                            RetrieveAsIfPublished = true
                        });
                        lookupAttrMetadata = attrResp?.AttributeMetadata;
                        lookupAttrId = lookupAttrMetadata?.MetadataId;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        // Best-effort lookup attribute resolution (mocks may only handle RetrieveRelationshipRequest).
                    }
                }

                var relDeps = DependencyInspector.RetrieveForDelete(_orgService, RelationshipComponentType, relMetadataId);
                var hasMore = relDeps.MoreRecords;
                var blockers = new List<Entity>();
                var seen = new HashSet<(int?, Guid?, Guid?)>();
                void AddBlockers(IEnumerable<Entity> rows)
                {
                    foreach (var row in rows)
                    {
                        var depType = row.GetAttributeValue<OptionSetValue>("dependentcomponenttype")?.Value;
                        var depObjId = row.GetAttributeValue<Guid?>("dependentcomponentobjectid");
                        if (depType == RelationshipComponentType && depObjId == relMetadataId)
                            continue;
                        if (lookupAttrId.HasValue && depType == AttributeComponentType && depObjId == lookupAttrId.Value)
                            continue;
                        var key = (depType, depObjId, row.Id == Guid.Empty ? (Guid?)null : row.Id);
                        if (seen.Add(key))
                            blockers.Add(row);
                    }
                }

                AddBlockers(relDeps.Entities);
                if (lookupAttrId.HasValue && lookupAttrId.Value != Guid.Empty)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var attrDeps = DependencyInspector.RetrieveForDelete(_orgService, AttributeComponentType, lookupAttrId.Value);
                    if (attrDeps.MoreRecords) hasMore = true;
                    AddBlockers(attrDeps.Entities);
                }

                if (blockers.Count > 0 || hasMore)
                {
                    var depCheck = new McpDeletePipeline.DependencyCheckResult(
                        RelationshipComponentType,
                        relMetadataId,
                        blockers,
                        hasMore,
                        new
                        {
                            componentType = RelationshipComponentType,
                            objectId = relMetadataId,
                            checkedLookupAttributeId = lookupAttrId,
                            count = blockers.Count,
                            hasMore,
                            dependencies = blockers.Select(DependencyInspector.Describe).ToArray()
                        });
                    return McpDeletePipeline.BuildDependencyBlockedError(
                        $"Relationship '{relationshipName}'",
                        depCheck,
                        extraGuidance: "Remove dependencies from forms, views, subgrids, charts, workflows, or formulas first.");
                }
            }

            var typeLabel = otmMeta != null
                ? $"1:N ({otmMeta.ReferencedEntity} -> {otmMeta.ReferencingEntity})"
                : mtmMeta != null
                    ? $"N:N ({mtmMeta.Entity1LogicalName} <-> {mtmMeta.Entity2LogicalName})"
                    : "unknown";
            var entitiesToPublish = CollectEntitiesToPublish(metadata);

            if (_options.DryRun)
                return DryRun($"Would DELETE relationship '{relationshipName}' ({typeLabel}). A schema backup would be saved first; no deletion dependencies found.", new ManageRelationshipResult
                {
                    Action = "delete",
                    RelationshipName = relationshipName,
                    RelationshipType = otmMeta != null ? "OneToMany" : mtmMeta != null ? "ManyToMany" : null,
                    ReferencedEntity = otmMeta?.ReferencedEntity,
                    ReferencingEntity = otmMeta?.ReferencingEntity,
                    LookupAttributeName = otmMeta?.ReferencingAttribute,
                    Entity1 = mtmMeta?.Entity1LogicalName,
                    Entity2 = mtmMeta?.Entity2LogicalName,
                    IntersectEntityName = mtmMeta?.IntersectEntityName,
                    Status = "not_executed",
                    Published = false
                });

            var envNameDel = string.IsNullOrWhiteSpace(EnvironmentLabel) ? "default" : EnvironmentLabel;
            var impactWarning = otmMeta != null
                ? $"Also deletes lookup column \"{otmMeta.ReferencingEntity}.{otmMeta.ReferencingAttribute}\" and its data."
                : mtmMeta != null
                    ? $"Also destroys intersect table \"{mtmMeta.IntersectEntityName}\" and all record links."
                    : "Permanently destroys the relationship schema and associated data.";
            var delBlocked = await InteractiveConfirmation.ConfirmAsync(
                AskUser, _context.ElicitationPolicy,
                $"Delete relationship \"{relationshipName}\" ({typeLabel}) in {envNameDel}?\n" +
                $"• {impactWarning} Schema backup saved automatically.",
                "confirmDeleteRelationship",
                "Yes, delete relationship",
                $"Deleting relationship '{relationshipName}'",
                cancelledResult: new ManageRelationshipResult { Action = "delete", RelationshipName = relationshipName, Status = "not_confirmed", Published = false },
                cancellationToken: cancellationToken,
                requiredTextField: "confirmRelationshipName",
                requiredTextTitle: $"Type '{relationshipName}' to confirm",
                expectedTextValue: relationshipName).ConfigureAwait(false);
            if (delBlocked != null) return delBlocked;

            cancellationToken.ThrowIfCancellationRequested();
            var resolvedHost = McpUndoPipeline.ResolveHost(_orgService, EnvironmentHost);
            var linkCapture = RelationshipUndoOperation.CaptureRelationshipLinks(_orgService, metadata, cancellationToken);
            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                WorkspaceFolder,
                envNameDel,
                resolvedHost,
                tool: "manage_schema",
                resource: "relationship",
                action: "delete",
                objectId: metadata.MetadataId ?? Guid.Empty,
                objectName: relationshipName,
                undoSupported: true,
                suffixWithExt: "delete.relationship.json",
                data: RelationshipUndoOperation.BuildDeleteSnapshot(
                    envNameDel, resolvedHost, relationshipName, metadata, lookupAttrMetadata, linkCapture));

            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 15, $"Deleting relationship '{relationshipName}'...", cancellationToken).ConfigureAwait(false);
            using (reporter.StartHeartbeat($"Deleting relationship '{relationshipName}'", 35, 100))
            {
                DataverseMutationExecutor.Execute(_context, _orgService, new DeleteRelationshipRequest { Name = relationshipName });
            }

            foreach (var ent in entitiesToPublish)
                EntityParserHelper.InvalidateAttributeMetadata(_orgService, ent);

            var suppressPublish = PublishHelper.IsPublishSuppressed;
            var published = !suppressPublish;
            if (!suppressPublish && entitiesToPublish.Count > 0)
            {
                await McpDeletePipeline.ReportStageAsync(reporter, 70, $"Deleted relationship '{relationshipName}'. Publishing affected table(s)...", cancellationToken).ConfigureAwait(false);
                published = PublishHelper.PublishEntities(_context, _orgService, entitiesToPublish);
            }
            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted relationship '{relationshipName}'.", cancellationToken).ConfigureAwait(false);

            var structured = new ManageRelationshipResult
            {
                Action = "delete",
                RelationshipName = relationshipName,
                RelationshipType = otmMeta != null ? "OneToMany" : "ManyToMany",
                ReferencedEntity = otmMeta?.ReferencedEntity,
                ReferencingEntity = otmMeta?.ReferencingEntity,
                LookupAttributeName = otmMeta?.ReferencingAttribute,
                Entity1 = mtmMeta?.Entity1LogicalName,
                Entity2 = mtmMeta?.Entity2LogicalName,
                IntersectEntityName = mtmMeta?.IntersectEntityName,
                MetadataId = metadata.MetadataId?.ToString(),
                Published = published,
                BackupPath = backupPath,
                LinksCaptured = linkCapture.LinksCaptured,
                LinksTruncated = linkCapture.LinksTruncated,
                LinksMissingReason = linkCapture.LinksMissingReason,
                Status = suppressPublish ? "deleted" : (published ? "Deleted" : "deleted_publish_failed")
            };

            if (suppressPublish)
                return Success($"Deleted relationship '{relationshipName}' ({typeLabel}). Publish skipped (publish=false); call manage_admin(resource='publish', target='{string.Join(",", entitiesToPublish)}') when finished. Backup saved to '{backupPath}'.", structured);

            if (!published)
                return Partial($"Deleted relationship '{relationshipName}' ({typeLabel}), but publishing {string.Join(", ", entitiesToPublish)} failed. Backup saved to '{backupPath}'. Retry with manage_admin(resource='publish', target='{string.Join(",", entitiesToPublish)}').", structured);

            return Success($"Deleted relationship '{relationshipName}' ({typeLabel}). Backup saved to '{backupPath}'.", structured);
        }

        private CallToolResult HandleAddTarget(string entityName, string attributeName, string referencedEntity, string relationshipName,
            string cascadePreset, string cascadeAssign, string cascadeDelete, string cascadeMerge, string cascadeReparent, string cascadeShare, string cascadeUnshare,
            string menuBehavior, string menuGroup, int menuOrder, string solutionName,
            string cascadeRollupView = "", string cascadeArchive = "", string menuLabel = "", int? menuLabelLcid = null)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return Error("entity_name is required for add_target (entity with the polymorphic lookup).");
            if (string.IsNullOrWhiteSpace(attributeName))
                return Error("attribute_name is required for add_target (the polymorphic lookup logical name).");
            if (string.IsNullOrWhiteSpace(referencedEntity))
                return Error("referenced_entity is required for add_target (the new target entity to add).");

            var archiveError = RelationshipUndoOperation.ValidateArchiveNotProvided(cascadeArchive);
            if (archiveError != null) return archiveError;

            if (!RelationshipUndoOperation.TryParseRollupView(cascadeRollupView, out var rollupView, out var rollupError))
                return rollupError;

            var menuInput = new RelationshipUndoOperation.MenuConfigInput
            {
                Behavior = string.IsNullOrWhiteSpace(menuBehavior) ? null : menuBehavior,
                Group = string.IsNullOrWhiteSpace(menuGroup) ? null : menuGroup,
                Order = menuOrder,
                Label = string.IsNullOrWhiteSpace(menuLabel) ? null : menuLabel,
                Lcid = menuLabelLcid
            };
            if (!RelationshipUndoOperation.TryBuildCreateMenuConfiguration(menuInput, "menu_", out var menuConfig, out var menuError))
                return menuError;

            if (!TryResolveEntityInput(entityName, "entity_name", out entityName, out var resolveError))
                return resolveError;
            if (!TryResolveEntityInput(referencedEntity, "referenced_entity", out referencedEntity, out resolveError))
                return resolveError;
            if (!TryResolveAttributeInput(entityName, attributeName, "attribute_name", out var attributeMetadata, out resolveError))
                return resolveError;

            var lookupAttr = attributeMetadata as LookupAttributeMetadata;

            if (lookupAttr == null)
                return Error($"Lookup attribute '{attributeName}' not found on entity '{entityName}'.",
                    $"Use inspect_metadata(resource='tables') with entity_name='{entityName}' to inspect lookup columns.");

            attributeName = lookupAttr.LogicalName;

            if (lookupAttr.AttributeType == AttributeTypeCode.Customer ||
                string.Equals(lookupAttr.AttributeTypeName?.Value, "CustomerType", StringComparison.OrdinalIgnoreCase))
            {
                return Error(
                    $"Customer column '{entityName}.{attributeName}' does not support add_target because Dataverse Customer columns are fixed to 'account' and 'contact'.",
                    $"Create a custom multi-table (polymorphic) lookup instead using manage_schema(resource='column', action='create', entity_name='{entityName}', solution_name='<solution>', payload={{\"attribute_type\":\"lookup\",\"lookup_target\":\"account,contact\",...}}), then call add_target on that column.");
            }

            if (lookupAttr.AttributeType == AttributeTypeCode.Owner ||
                string.Equals(lookupAttr.AttributeTypeName?.Value, "OwnerType", StringComparison.OrdinalIgnoreCase))
            {
                return Error(
                    $"Owner column '{entityName}.{attributeName}' does not support add_target because Dataverse Owner columns are fixed to 'systemuser' and 'team'.",
                    "Only custom multi-table (polymorphic) lookup columns support add_target.");
            }

            if (lookupAttr.IsCustomAttribute == false)
            {
                return Error(
                    $"System lookup column '{entityName}.{attributeName}' does not support add_target.",
                    "Only custom multi-table (polymorphic) lookup columns created via attribute_type='lookup' with multiple lookup_target tables support add_target.");
            }

            if (lookupAttr.Targets != null &&
                lookupAttr.Targets.Any(t => string.Equals(t, referencedEntity, StringComparison.OrdinalIgnoreCase)))
            {
                return Error(
                    $"Target table '{referencedEntity}' is already configured on lookup '{entityName}.{attributeName}'.",
                    $"Current targets: {string.Join(", ", lookupAttr.Targets)}.");
            }

            if (string.IsNullOrWhiteSpace(solutionName))
                return Error("solution_name is required for add_target so the publisher prefix can be resolved.",
                    "Provide solution_name (e.g., 'MyCustomSolution') to auto-resolve the prefix. Use inspect_metadata(resource='solution_components') to find valid solution names.");

            var solResult = SolutionResolverHelper.Resolve(_orgService, solutionName);
            if (!solResult.IsSuccess) return Error(solResult.Error);

            var relName = string.IsNullOrWhiteSpace(relationshipName)
                ? BuildPolymorphicRelationshipName(solResult.Prefix, referencedEntity, entityName, attributeName)
                : relationshipName.Trim();
            if (relName.Length > 100) relName = relName[..100];

            var cascade = BuildCascadeConfiguration(cascadePreset, cascadeAssign, cascadeDelete, cascadeMerge, cascadeReparent, cascadeShare, cascadeUnshare);
            if (rollupView.HasValue)
                cascade.RollupView = rollupView.Value;

            var lookupSchemaName = string.IsNullOrWhiteSpace(lookupAttr.SchemaName) ? attributeName : lookupAttr.SchemaName;
            var lookupDisplayName = lookupAttr.DisplayName ?? new Label(lookupSchemaName, McpHelper.GetBaseLanguageCode(_orgService));

            var request = new CreateOneToManyRequest
            {
                OneToManyRelationship = new OneToManyRelationshipMetadata
                {
                    SchemaName = relName,
                    ReferencedEntity = referencedEntity,
                    ReferencingEntity = entityName,
                    AssociatedMenuConfiguration = menuConfig,
                    CascadeConfiguration = cascade
                },
                Lookup = new LookupAttributeMetadata
                {
                    SchemaName = lookupSchemaName,
                    DisplayName = lookupDisplayName
                }
            };

            SolutionComponentCreateHelper.ApplySolutionUniqueName(request, solResult.UniqueName);

            if (_options.DryRun)
                return DryRun($"Would ADD target '{referencedEntity}' to polymorphic lookup '{entityName}.{attributeName}'.", new ManageRelationshipResult
                {
                    Action = "add_target",
                    RelationshipName = relName,
                    ReferencedEntity = referencedEntity,
                    ReferencingEntity = entityName,
                    LookupAttributeName = attributeName,
                    Status = "not_executed",
                    Published = false
                });

            CreateOneToManyResponse response;
            try
            {
                response = (CreateOneToManyResponse)DataverseMutationExecutor.Execute(_context, _orgService, request);
            }
            catch (Exception ex) when (
                ex.Message.Contains("already exists for entity", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("0x80047013", StringComparison.OrdinalIgnoreCase))
            {
                return Error(
                    $"Dataverse rejected adding target '{referencedEntity}' to '{entityName}.{attributeName}': {ex.Message}",
                    "Only custom multi-table (polymorphic) lookups created with attribute_type='lookup' and comma-separated lookup_target values support add_target. Single-table lookups and Customer columns cannot be expanded in place.");
            }

            var metadataId = response.RelationshipId;
            EntityParserHelper.InvalidateAttributeMetadata(_orgService, entityName);
            EntityParserHelper.InvalidateAttributeMetadata(_orgService, referencedEntity);
            var published = PublishHelper.PublishEntity(_context, _orgService, entityName);

            var summary = $"Added target '{referencedEntity}' to polymorphic lookup '{entityName}.{attributeName}' (relationship: '{relName}'), published={(published ? "yes" : "no")}. IMPORTANT: existing form controls still display the OLD entity list — remove and re-add the field via manage_ui(resource='form') to refresh.";

            return Success(summary, new ManageRelationshipResult
            {
                Action = "add_target",
                RelationshipName = relName,
                RelationshipType = "OneToMany",
                ReferencedEntity = referencedEntity,
                ReferencingEntity = entityName,
                LookupAttributeName = attributeName,
                MetadataId = metadataId.ToString(),
                SolutionName = string.IsNullOrWhiteSpace(solResult.UniqueName) ? null : solResult.UniqueName,
                CreateMode = SolutionComponentCreateMode.MetadataCreateRequest.ToString(),
                IsAddToSolution = !string.IsNullOrWhiteSpace(solResult.UniqueName),
                AddToSolutionMethod = string.IsNullOrWhiteSpace(solResult.UniqueName) ? "none" : "SolutionUniqueName",
                Published = published,
                Status = "TargetAdded"
            });
        }

        private async Task<CallToolResult> HandleRemoveTargetAsync(string entityName, string attributeName, string referencedEntity, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return Error("entity_name is required for remove_target.");
            if (string.IsNullOrWhiteSpace(attributeName))
                return Error("attribute_name is required for remove_target.");
            if (string.IsNullOrWhiteSpace(referencedEntity))
                return Error("referenced_entity is required for remove_target (the target entity to remove).");

            cancellationToken.ThrowIfCancellationRequested();
            if (!TryResolveEntityInput(entityName, "entity_name", out entityName, out var resolveError))
                return resolveError;
            if (!TryResolveEntityInput(referencedEntity, "referenced_entity", out referencedEntity, out resolveError))
                return resolveError;
            if (!TryResolveAttributeInput(entityName, attributeName, "attribute_name", out var attributeMetadata, out resolveError))
                return resolveError;
            attributeName = attributeMetadata.LogicalName;

            // Resolve actual backing relationships from entity metadata instead of guessing prefix-based schema names.
            var hasEntityRelationships = TryReadLookupTargetRelationships(entityName, attributeName, out var attrRelationships);

            OneToManyRelationshipMetadata rel = null;
            string relName;
            string[] currentTargets = Array.Empty<string>();
            if (attrRelationships.Length > 0)
            {
                rel = attrRelationships.FirstOrDefault(r =>
                    string.Equals(r.ReferencedEntity, referencedEntity, StringComparison.OrdinalIgnoreCase));
                currentTargets = attrRelationships
                    .Select(r => r.ReferencedEntity)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (rel == null)
                    return Error($"Target table '{referencedEntity}' is not configured on polymorphic lookup '{entityName}.{attributeName}'.",
                        $"Current targets ({currentTargets.Length}): {string.Join(", ", currentTargets)}.");

                if (currentTargets.Length <= 1)
                    return Error($"Cannot remove the last target '{referencedEntity}' from lookup '{entityName}.{attributeName}'.",
                        $"Delete the lookup column with manage_schema(resource='column', action='delete', entity_name='{entityName}', name='{attributeName}') or delete the relationship instead.");

                relName = rel.SchemaName;
            }
            else
            {
                if (attributeMetadata is LookupAttributeMetadata fallbackLookup && fallbackLookup.Targets is { Length: > 0 })
                {
                    currentTargets = fallbackLookup.Targets
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                    if (currentTargets.Length <= 1 &&
                        currentTargets.Any(t => string.Equals(t, referencedEntity, StringComparison.OrdinalIgnoreCase)))
                    {
                        return Error($"Cannot remove the last target '{referencedEntity}' from lookup '{entityName}.{attributeName}'.",
                            $"Delete the lookup column with manage_schema(resource='column', action='delete', entity_name='{entityName}', name='{attributeName}') or delete the relationship instead.");
                    }
                }

                var prefix = attributeName.Split('_')[0];
                relName = $"{prefix}_{referencedEntity}_{entityName}_{attributeName}";
                var retrieveResponse = (RetrieveRelationshipResponse)_orgService.Execute(
                    new RetrieveRelationshipRequest { Name = relName, RetrieveAsIfPublished = true });
                rel = retrieveResponse?.RelationshipMetadata as OneToManyRelationshipMetadata;
                if (rel == null)
                    return Error($"Relationship '{relName}' for target '{referencedEntity}' on '{entityName}.{attributeName}' was not found.");
            }

            if (rel.IsCustomRelationship == false)
                return Error($"System/standard lookup target relationship '{relName}' cannot be removed.");
            if (rel.IsManaged == true)
                return Error($"Managed lookup target relationship '{relName}' cannot be removed.",
                    "Uninstall the managed solution that owns this relationship instead.");

            if (rel.MetadataId is Guid relMetaId && relMetaId != Guid.Empty)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var depCheck = McpDeletePipeline.CheckDependenciesForDelete(_orgService, RelationshipComponentType, relMetaId,
                    row => !(row.GetAttributeValue<OptionSetValue>("dependentcomponenttype")?.Value == RelationshipComponentType &&
                             row.GetAttributeValue<Guid?>("dependentcomponentobjectid") == relMetaId));
                if (depCheck.HasBlockers)
                    return McpDeletePipeline.BuildDependencyBlockedError(
                        $"Lookup target relationship '{relName}'",
                        depCheck,
                        extraGuidance: "Remove dependencies on this target relationship first.");
            }

            var expectedRemainingTargets = currentTargets
                .Where(t => !string.Equals(t, referencedEntity, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (_options.DryRun)
                return DryRun(
                    $"Would REMOVE target '{referencedEntity}' from polymorphic lookup '{entityName}.{attributeName}' (relationship: '{relName}'). " +
                    $"Dataverse deletes the target relationship metadata without automatically clearing existing '{entityName}' records that already reference '{referencedEntity}'.",
                    new ManageRelationshipResult
                    {
                        Action = "remove_target",
                        RelationshipName = relName,
                        RelationshipType = "OneToMany",
                        ReferencedEntity = referencedEntity,
                        ReferencingEntity = entityName,
                        LookupAttributeName = attributeName,
                        RemainingTargets = expectedRemainingTargets.Count > 0 ? expectedRemainingTargets : null,
                        Status = "not_executed",
                        Published = false,
                        Warnings = new List<string>
                        {
                            $"Dataverse removes the target relationship metadata for '{referencedEntity}' without automatically clearing existing '{entityName}' records that already hold an EntityReference to '{referencedEntity}'."
                        }
                    });

            var envNameRm = string.IsNullOrWhiteSpace(EnvironmentLabel) ? "default" : EnvironmentLabel;
            var remainingLine = expectedRemainingTargets.Count > 0
                ? $"\nRemaining target(s) kept ({expectedRemainingTargets.Count}): {string.Join(", ", expectedRemainingTargets)}"
                : "";
            var rmBlocked = await InteractiveConfirmation.ConfirmAsync(
                AskUser, _context.ElicitationPolicy,
                $"Remove target \"{referencedEntity}\" from lookup \"{entityName}.{attributeName}\" in {envNameRm}?\n" +
                $"• Existing references to \"{referencedEntity}\" are not auto-cleared. Schema backup saved automatically.",
                "confirmRemoveLookupTarget",
                "Yes, remove target",
                $"Removing lookup target '{referencedEntity}' from '{entityName}.{attributeName}'",
                unavailableDetails: new ManageRelationshipResult { Action = "remove_target", RelationshipName = relName, ReferencedEntity = referencedEntity, ReferencingEntity = entityName, LookupAttributeName = attributeName, Status = "confirmation_unavailable", Published = false },
                cancelledResult: new ManageRelationshipResult { Action = "remove_target", RelationshipName = relName, ReferencedEntity = referencedEntity, ReferencingEntity = entityName, LookupAttributeName = attributeName, Status = "not_confirmed", Published = false },
                treatFalseAsDeclined: true,
                requiredTextField: "confirmTargetEntityName",
                requiredTextTitle: $"Type '{referencedEntity}' to confirm",
                expectedTextValue: referencedEntity,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (rmBlocked != null) return rmBlocked;

            cancellationToken.ThrowIfCancellationRequested();

            // Re-verify target count immediately before mutation so concurrent removals cannot leave 0 targets.
            if (hasEntityRelationships && TryReadLookupTargetRelationships(entityName, attributeName, out var recheckedRelationships) && recheckedRelationships.Length > 0)
            {
                var recheckedRel = recheckedRelationships.FirstOrDefault(r =>
                    string.Equals(r.ReferencedEntity, referencedEntity, StringComparison.OrdinalIgnoreCase));
                var recheckedTargets = recheckedRelationships
                    .Select(r => r.ReferencedEntity)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (recheckedRel == null)
                    return Error($"Target table '{referencedEntity}' is no longer configured on polymorphic lookup '{entityName}.{attributeName}'.",
                        $"Current targets ({recheckedTargets.Length}): {string.Join(", ", recheckedTargets)}.");
                if (recheckedTargets.Length <= 1)
                    return Error($"Cannot remove the last target '{referencedEntity}' from lookup '{entityName}.{attributeName}'.",
                        $"Target count changed to {recheckedTargets.Length} before mutation. Delete the lookup column with manage_schema(resource='column', action='delete', entity_name='{entityName}', name='{attributeName}') instead.");
                rel = recheckedRel;
                relName = recheckedRel.SchemaName;
            }

            var backupPath = McpDeletePipeline.SaveJsonBackup(
                WorkspaceFolder,
                envNameRm,
                "relationship",
                rel.MetadataId ?? Guid.Empty,
                "remove-target.relationship.json",
                BuildRelationshipBackupSnapshot("remove_target", envNameRm, relName, rel));

            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 20, $"Removing lookup target '{referencedEntity}' from '{entityName}.{attributeName}'...", cancellationToken).ConfigureAwait(false);
            using (reporter.StartHeartbeat($"Removing lookup target '{referencedEntity}'", 40, 100))
            {
                DataverseMutationExecutor.Execute(_context, _orgService, new DeleteRelationshipRequest { Name = relName });
            }

            var entitiesToPublish = new List<string> { entityName };
            if (!entitiesToPublish.Contains(referencedEntity, StringComparer.OrdinalIgnoreCase))
                entitiesToPublish.Add(referencedEntity);
            foreach (var ent in entitiesToPublish)
                EntityParserHelper.InvalidateAttributeMetadata(_orgService, ent);

            await McpDeletePipeline.ReportStageAsync(reporter, 75, $"Removed lookup target '{referencedEntity}'. " +
                (PublishHelper.IsPublishSuppressed ? PublishHelper.Skipped : "Publishing affected table(s)..."), cancellationToken).ConfigureAwait(false);
            var published = PublishHelper.PublishEntities(_context, _orgService, entitiesToPublish);

            // Post-publish readback: verify remaining targets in metadata and check whether existing records still retain references to the removed target.
            var (remainingTargets, targetRemovedFromMetadata) = ReadBackRemainingLookupTargets(entityName, attributeName, referencedEntity, relName);
            var (retainedCount, retainedHasMore) = CheckRetainedLookupReferences(entityName, attributeName, referencedEntity);

            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Removed lookup target '{referencedEntity}'.", cancellationToken).ConfigureAwait(false);

            var warnings = new List<string>();
            var remainingSummary = remainingTargets != null
                ? $" Remaining metadata target(s) ({remainingTargets.Count}): {(remainingTargets.Count > 0 ? string.Join(", ", remainingTargets) : "none")}."
                : "";

            if (retainedCount.HasValue && retainedCount.Value > 0)
            {
                var countText = retainedHasMore == true ? $"{retainedCount.Value}+" : retainedCount.Value.ToString();
                warnings.Add(
                    $"Readback found {countText} existing '{entityName}' record(s) still retaining an orphaned EntityReference to removed target '{referencedEntity}' in '{attributeName}'. " +
                    $"Dataverse deletes the 1:N relationship metadata without automatically clearing existing record values; clear or reassign those records explicitly if needed.");
            }
            else if (retainedCount == 0)
            {
                warnings.Add(
                    $"Readback found 0 '{entityName}' records referencing removed target '{referencedEntity}' in '{attributeName}'. " +
                    "Existing form controls may still cache the previous target list — remove and re-add the field via manage_ui(resource='form') if needed.");
            }
            else
            {
                warnings.Add(
                    $"Dataverse deletes the 1:N relationship metadata for '{referencedEntity}' without automatically clearing existing '{entityName}' record values; any records previously pointing to '{referencedEntity}' may retain orphaned lookup references until cleared explicitly.");
            }

            if (targetRemovedFromMetadata == false)
                warnings.Add($"Metadata readback still reported '{referencedEntity}' on '{entityName}.{attributeName}'; wait briefly and re-verify metadata.");

            var result = new ManageRelationshipResult
            {
                Action = "remove_target",
                RelationshipName = relName,
                RelationshipType = "OneToMany",
                ReferencedEntity = referencedEntity,
                ReferencingEntity = entityName,
                LookupAttributeName = attributeName,
                RemainingTargets = remainingTargets,
                TargetRemovedFromMetadata = targetRemovedFromMetadata,
                RetainedLookupReferences = retainedCount,
                RetainedLookupReferencesHasMore = retainedHasMore,
                Published = published,
                BackupPath = backupPath,
                Warnings = warnings,
                Status = PublishHelper.Failed(published) ? "target_removed_publish_failed" : "TargetRemoved"
            };

            if (PublishHelper.Failed(published))
                return Partial($"Removed target '{referencedEntity}' from polymorphic lookup '{entityName}.{attributeName}' (deleted relationship '{relName}'), but publishing failed.{remainingSummary} Backup saved to '{backupPath}'.", result);

            var retainedNote = retainedCount.HasValue && retainedCount.Value > 0
                ? $" Readback found {(retainedHasMore == true ? $"{retainedCount.Value}+" : retainedCount.Value.ToString())} existing record(s) still holding an orphaned reference to '{referencedEntity}' (Dataverse does not auto-clear existing lookup values)."
                : retainedCount == 0
                    ? $" Readback found 0 existing records referencing '{referencedEntity}'."
                    : " Note: Dataverse removes relationship metadata without automatically clearing existing record lookup values.";

            return Success($"Removed target '{referencedEntity}' from polymorphic lookup '{entityName}.{attributeName}' (deleted relationship '{relName}').{remainingSummary}{retainedNote}{(published ? "" : " " + PublishHelper.Skipped)} Backup saved to '{backupPath}'.", result);
        }

        private bool TryReadLookupTargetRelationships(string entityName, string attributeName, out OneToManyRelationshipMetadata[] relationships)
        {
            relationships = Array.Empty<OneToManyRelationshipMetadata>();
            try
            {
                var entityResp = (RetrieveEntityResponse)_orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = entityName,
                    EntityFilters = EntityFilters.Relationships,
                    RetrieveAsIfPublished = true
                });
                var allRels = entityResp?.EntityMetadata?.ManyToOneRelationships;
                if (allRels == null)
                    return false;
                relationships = allRels
                    .Where(r => string.Equals(r.ReferencingAttribute, attributeName, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return false;
            }
        }

        private (List<string> RemainingTargets, bool? TargetRemovedFromMetadata) ReadBackRemainingLookupTargets(
            string entityName, string attributeName, string removedTarget, string removedRelName)
        {
            try
            {
                var entityResp = (RetrieveEntityResponse)_orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = entityName,
                    EntityFilters = EntityFilters.Attributes | EntityFilters.Relationships,
                    RetrieveAsIfPublished = true
                });
                var meta = entityResp?.EntityMetadata;
                if (meta == null)
                    return (null, null);

                var rels = (meta.ManyToOneRelationships ?? Array.Empty<OneToManyRelationshipMetadata>())
                    .Where(r => string.Equals(r.ReferencingAttribute, attributeName, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                var attr = (meta.Attributes ?? Array.Empty<AttributeMetadata>())
                    .FirstOrDefault(a => string.Equals(a.LogicalName, attributeName, StringComparison.OrdinalIgnoreCase))
                    as LookupAttributeMetadata;

                var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (rels.Length > 0)
                {
                    foreach (var r in rels)
                    {
                        if (!string.IsNullOrWhiteSpace(r.ReferencedEntity))
                            targets.Add(r.ReferencedEntity);
                    }
                }
                else if (attr?.Targets != null)
                {
                    foreach (var t in attr.Targets)
                    {
                        if (!string.IsNullOrWhiteSpace(t))
                            targets.Add(t);
                    }
                }
                else
                {
                    return (null, null);
                }

                var ordered = targets.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
                var removedFromTargets = !ordered.Contains(removedTarget, StringComparer.OrdinalIgnoreCase);
                var removedFromRels = !rels.Any(r => string.Equals(r.SchemaName, removedRelName, StringComparison.OrdinalIgnoreCase));
                return (ordered, removedFromTargets && removedFromRels);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return (null, null);
            }
        }

        private (int? RetainedCount, bool? HasMore) CheckRetainedLookupReferences(
            string entityName, string attributeName, string removedTarget)
        {
            try
            {
                var query = new Microsoft.Xrm.Sdk.Query.QueryExpression(entityName)
                {
                    ColumnSet = new Microsoft.Xrm.Sdk.Query.ColumnSet(attributeName),
                    PageInfo = new Microsoft.Xrm.Sdk.Query.PagingInfo { Count = 100, PageNumber = 1 }
                };
                query.Criteria.AddCondition(attributeName, Microsoft.Xrm.Sdk.Query.ConditionOperator.NotNull);
                var page = _orgService.RetrieveMultiple(query);
                if (page?.Entities == null)
                    return (null, null);

                var retained = page.Entities.Count(e =>
                {
                    var lookupRef = e.GetAttributeValue<EntityReference>(attributeName);
                    return lookupRef != null && string.Equals(lookupRef.LogicalName, removedTarget, StringComparison.OrdinalIgnoreCase);
                });
                return (retained, page.MoreRecords);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return (null, null);
            }
        }

        private static List<string> CollectEntitiesToPublish(RelationshipMetadataBase metadata)
        {
            var entities = new List<string>();
            void Add(string logical)
            {
                if (!string.IsNullOrWhiteSpace(logical) && !entities.Contains(logical, StringComparer.OrdinalIgnoreCase))
                    entities.Add(logical);
            }
            if (metadata is OneToManyRelationshipMetadata otm)
            {
                Add(otm.ReferencingEntity);
                Add(otm.ReferencedEntity);
            }
            else if (metadata is ManyToManyRelationshipMetadata mtm)
            {
                Add(mtm.Entity1LogicalName);
                Add(mtm.Entity2LogicalName);
            }
            return entities;
        }

        private static object BuildRelationshipBackupSnapshot(string action, string environment, string relationshipName, RelationshipMetadataBase metadata) => new
        {
            action,
            savedAtUtc = DateTimeOffset.UtcNow,
            environment,
            relationshipName,
            metadataId = metadata.MetadataId,
            relationshipType = metadata is OneToManyRelationshipMetadata ? "OneToMany" : metadata is ManyToManyRelationshipMetadata ? "ManyToMany" : "Unknown",
            isCustomRelationship = metadata.IsCustomRelationship,
            isManaged = metadata.IsManaged,
            oneToMany = metadata is OneToManyRelationshipMetadata otm ? new
            {
                otm.ReferencedEntity,
                otm.ReferencedAttribute,
                otm.ReferencingEntity,
                otm.ReferencingAttribute,
                otm.IsHierarchical,
                cascade = otm.CascadeConfiguration == null ? null : new
                {
                    assign = otm.CascadeConfiguration.Assign?.ToString(),
                    delete = otm.CascadeConfiguration.Delete?.ToString(),
                    merge = otm.CascadeConfiguration.Merge?.ToString(),
                    reparent = otm.CascadeConfiguration.Reparent?.ToString(),
                    share = otm.CascadeConfiguration.Share?.ToString(),
                    unshare = otm.CascadeConfiguration.Unshare?.ToString()
                }
            } : null,
            manyToMany = metadata is ManyToManyRelationshipMetadata mtm ? new
            {
                mtm.Entity1LogicalName,
                mtm.Entity2LogicalName,
                mtm.IntersectEntityName
            } : null
        };

        private bool TryResolveEntityInput(string input, string parameterName, out string logicalName, out CallToolResult errorResult)
        {
            logicalName = null;
            errorResult = null;

            var resolved = DisplayNameFirstResolver.ResolveEntity(_orgService, input, "manage_schema(resource='relationship')");
            if (resolved.IsSuccess)
            {
                logicalName = resolved.Value.LogicalName;
                return true;
            }

            errorResult = Error($"{parameterName} '{input?.Trim()}': {resolved.Error}");
            return false;
        }

        private bool TryResolveAttributeInput(string entityLogicalName, string input, string parameterName, out AttributeMetadata attribute, out CallToolResult errorResult)
        {
            attribute = null;
            errorResult = null;

            var resolved = DisplayNameFirstResolver.ResolveAttribute(_orgService, entityLogicalName, input, "manage_schema(resource='relationship')");
            if (resolved.IsSuccess)
            {
                attribute = resolved.Value;
                return true;
            }

            errorResult = Error($"{parameterName} '{input?.Trim()}' on entity '{entityLogicalName}': {resolved.Error}");
            return false;
        }

        internal static CascadeType? ParseCascadeType(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            return value.Trim().ToLowerInvariant() switch
            {
                "cascade" => CascadeType.Cascade,
                "active" => CascadeType.Active,
                "userowned" => CascadeType.UserOwned,
                "nocascade" => CascadeType.NoCascade,
                "removelink" => CascadeType.RemoveLink,
                "restrict" => CascadeType.Restrict,
                _ => throw new ArgumentException($"Invalid cascade type '{value}'.\nValid values: Cascade, Active, UserOwned, NoCascade, RemoveLink, Restrict.\nCall read_instruction(name='docs://schema_tools_guide', section='relationship') for cascade behavior details.")
            };
        }

        internal static CascadeConfiguration BuildCascadeConfiguration(string preset,
            string assign, string delete, string merge, string reparent, string share, string unshare)
        {
            CascadeConfiguration config;
            var normalizedPreset = (preset ?? "").Trim().ToLowerInvariant();
            switch (normalizedPreset)
            {
                case "parental":
                    config = new CascadeConfiguration
                    {
                        Assign = CascadeType.Cascade,
                        Delete = CascadeType.Cascade,
                        Merge = CascadeType.Cascade,
                        Reparent = CascadeType.Cascade,
                        Share = CascadeType.Cascade,
                        Unshare = CascadeType.Cascade
                    };
                    break;
                case "referentialrestrictdelete":
                    config = new CascadeConfiguration
                    {
                        Assign = CascadeType.NoCascade,
                        Delete = CascadeType.Restrict,
                        Merge = CascadeType.NoCascade,
                        Reparent = CascadeType.NoCascade,
                        Share = CascadeType.NoCascade,
                        Unshare = CascadeType.NoCascade
                    };
                    break;
                case "referential":
                case "":
                    config = new CascadeConfiguration
                    {
                        Assign = CascadeType.NoCascade,
                        Delete = CascadeType.RemoveLink,
                        Merge = CascadeType.NoCascade,
                        Reparent = CascadeType.NoCascade,
                        Share = CascadeType.NoCascade,
                        Unshare = CascadeType.NoCascade
                    };
                    break;
                default:
                    throw new ArgumentException($"Invalid cascade_preset '{preset}'.\nValid values: Parental, Referential, ReferentialRestrictDelete.\nCall read_instruction(name='docs://schema_tools_guide', section='relationship') for cascade preset behavior details.");
            }

            CascadeType? v;
            v = ParseCascadeType(assign); if (v.HasValue) config.Assign = v.Value;
            v = ParseCascadeType(delete); if (v.HasValue) config.Delete = v.Value;
            v = ParseCascadeType(merge); if (v.HasValue) config.Merge = v.Value;
            v = ParseCascadeType(reparent); if (v.HasValue) config.Reparent = v.Value;
            v = ParseCascadeType(share); if (v.HasValue) config.Share = v.Value;
            v = ParseCascadeType(unshare); if (v.HasValue) config.Unshare = v.Value;

            return config;
        }

        internal static AssociatedMenuBehavior ParseMenuBehavior(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return AssociatedMenuBehavior.UseCollectionName;
            return value.Trim().ToLowerInvariant() switch
            {
                "usecollectionname" => AssociatedMenuBehavior.UseCollectionName,
                "uselabel" => AssociatedMenuBehavior.UseLabel,
                "donotdisplay" => AssociatedMenuBehavior.DoNotDisplay,
                _ => throw new ArgumentException($"Invalid menu_behavior '{value}'.\nValid values: UseCollectionName, UseLabel, DoNotDisplay.")
            };
        }

        internal static AssociatedMenuGroup ParseMenuGroup(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return AssociatedMenuGroup.Details;
            return value.Trim().ToLowerInvariant() switch
            {
                "details" => AssociatedMenuGroup.Details,
                "sales" => AssociatedMenuGroup.Sales,
                "service" => AssociatedMenuGroup.Service,
                "marketing" => AssociatedMenuGroup.Marketing,
                _ => throw new ArgumentException($"Invalid menu_group '{value}'.\nValid values: Details, Sales, Service, Marketing.")
            };
        }

        internal static (string SchemaName, string LogicalName) BuildLookupAttributeNames(string lookupDisplayName, string prefix)
        {
            return DataverseNamer.Resolve(lookupDisplayName, prefix);
        }

        internal static string BuildRelationshipName(string prefix, string referencedEntity, string referencingEntity)
        {
            var referencedBaseName = StripPublisherPrefix(referencedEntity, prefix);
            var referencingBaseName = StripPublisherPrefix(referencingEntity, prefix);
            return $"{prefix}_{referencedBaseName}_{referencingBaseName}";
        }

        internal static string BuildPolymorphicRelationshipName(string prefix, string referencedEntity, string referencingEntity, string attributeName)
        {
            var trimmedPrefix = prefix?.Trim() ?? string.Empty;
            var trimmedTarget = referencedEntity?.Trim() ?? string.Empty;
            var baseName = $"{trimmedTarget}_{referencingEntity}_{attributeName}";
            var relName = !string.IsNullOrWhiteSpace(trimmedPrefix) &&
                          !trimmedTarget.StartsWith($"{trimmedPrefix}_", StringComparison.OrdinalIgnoreCase)
                ? $"{trimmedPrefix}_{baseName}"
                : baseName;
            if (relName.Length > 100) relName = relName[..100];
            return relName;
        }

        internal static string StripPublisherPrefix(string logicalName, string prefix)
        {
            if (string.IsNullOrWhiteSpace(logicalName) || string.IsNullOrWhiteSpace(prefix))
                return logicalName;

            var prefixWithSeparator = $"{prefix.Trim().ToLowerInvariant()}_";
            var trimmed = logicalName.Trim().ToLowerInvariant();
            return trimmed.StartsWith(prefixWithSeparator, StringComparison.Ordinal)
                ? trimmed[prefixWithSeparator.Length..]
                : trimmed;
        }
    }
}

