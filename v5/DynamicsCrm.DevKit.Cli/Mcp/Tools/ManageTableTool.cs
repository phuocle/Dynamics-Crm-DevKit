using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Shared;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class ManageTableTool : McpToolBase
    {
        private const int TableComponentType = 1;
        private static readonly Regex HexColorRegex = new("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);
        private readonly IOrganizationService _orgService;
        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;
        internal ConnectionBundle Connection { get; init; }
        internal Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AskUser { get; init; }
        internal CancellationToken CancellationToken { get; init; }
        internal string RequestedAction { get; init; } = "";
        internal string DataProviderId { get; init; } = "";
        internal string DataSourceId { get; init; } = "";
        internal string ExternalName { get; init; } = "";
        internal string ExternalCollectionName { get; init; } = "";
        internal string PrimaryIdExternalName { get; init; } = "";
        internal string PrimaryAttributeExternalName { get; init; } = "";
        internal string IconSmallName { get; init; }
        internal string IconMediumName { get; init; }
        internal string IconLargeName { get; init; }
        internal bool? IsReadingPaneEnabled { get; init; }
        internal bool? IsValidForAdvancedFind { get; init; }
        internal bool? IsKnowledgeManagementEnabled { get; init; }
        internal bool? AutoRouteToOwnerQueue { get; init; }
        internal bool? IsMsTeamsIntegrationEnabled { get; init; }
        internal bool? IsEnabledForExternalChannels { get; init; }
        internal bool? HasEmailAddresses { get; init; }
        internal bool? IsArchivalEnabled { get; init; }
        internal JsonNode ManagedPropertiesNode { get; init; }
        public int? ActivityTypeMask { get; set; }

        private string _entityColor;
        private bool _hasEntityColor;
        public string EntityColor
        {
            get => _entityColor;
            set
            {
                _entityColor = value;
                if (value != null)
                    _hasEntityColor = true;
            }
        }
        public bool HasEntityColor
        {
            get => _hasEntityColor;
            set => _hasEntityColor = value;
        }

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;

        public ManageTableTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context) : this(orgService, options, context, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ManageTableTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        
        [Description(
            "Create or update a Dataverse table. Auto-detects create vs update from the inputs (no entity_name param).\n" +
            "- UPDATE (entity exists): logical_name + optional display_name, display_collection_name, description, is_audit_enabled, is_quick_create_enabled, is_search_enabled, icon_vector_name, solution_name.\n" +
            "- CREATE (new table): display_name + display_collection_name + solution_name (resolves publisher prefix). Auto-creates primary name attribute.\n" +
            "An exact logical_name match takes precedence. With all required CREATE fields, a new logical name never falls back to a partial match.\n" +
            "- Creating an Activity table requires MCP Elicitation for its irreversible defaults.\n" +
            "- is_duplicate_detection_enabled is optional on CREATE and UPDATE. Defaults to false on create. Null keeps the current setting on update.\n" +
            "Technical names come from logical_name / schema_name or are auto-derived from display_name.\n\n" +
            "For publisher prefixes, create/update requirements and immutable properties, read docs://schema_tools_guide before changing metadata.\n\n" +
            "WHEN TO USE:\n" +
            "- Create a new custom table, or update mutable metadata of an existing one\n" +
            "\n" +
            "RELATED TOOLS:\n" +
            "- inspect_metadata(resource='tables') → discover entities\n" +
            "- manage_schema(resource='column') → add columns\n" +
            "- manage_schema(resource='relationship') → 1:N / N:N\n" +
            "- manage_ui(resource='form') → forms\n" +
            "- manage_admin(resource='publish', target='<table>', env='<env>') → publish the updated table")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            [Description("Singular display name (e.g. 'Project'). Required for CREATE.")] string display_name = "",
            [Description("Plural (e.g. 'Projects'). Required: create.")] string display_collection_name = "",
            [Description("Unmanaged solution unique or display name. Required on create. Optional on update to add the changed table to the solution.")] string solution_name = "",
            [Description("Optional table description.")] string description = "",
            [Description("Auto-derived if omitted. [create-only]")] string primary_attribute_name = "",
            [Description("Display label of the primary name column on create. Defaults to 'Name' on create.")] string primary_attribute_display_name = "",
            [Description("'User' or 'Organization'. Defaults to 'User' on create. [create-only, immutable]")] string ownership_type = "",
            [Description("'Standard', 'Elastic' (Cosmos DB, no charts), or 'Activity' (custom activity table). Defaults to 'Standard'. Create only.")] string table_type = "",
            [Description("Enable quick create for this table. null = keep current on update.")] bool? is_quick_create_enabled = null,
            [Description("null = keep current (update). Default true on create.")] bool? is_audit_enabled = null,
            [Description("Dataverse Search (SyncToExternalSearchIndex). Enable only on existing tables with Change Tracking already enabled. False disables Search. Null keeps the current value on update. New tables start with Search disabled.")] bool? is_search_enabled = null,
            [Description("1-850. [create-only]")] int primary_attribute_max_length = 100,
            [Description("SchemaName for the new table (e.g. 'all_InOne' or 'all_In_One'). If provided, used AS-IS as SchemaName (skip auto-derive). Caller responsible for casing. Create only — ignored on update. Must start with the publisher prefix.")] string schema_name = "",
            [Description("Update: identifies the existing table by display or logical name. Create: optional logical name override (e.g. 'all_in_one'), normalized to lowercase; must start with the solution publisher prefix and match the lowercase schema name.")] string logical_name = "",
            [Description("SchemaName for the primary name column (e.g. 'ab_name'). If provided, used AS-IS as SchemaName (skip auto-TitleCase). Create only — ignored on update. Must start with the publisher prefix.")] string primary_attribute_schema_name = "",
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default,
            [Description("Existing SVG web resource name (e.g. 'ab_/images/svg/ab_bank.svg'). Update only. Omit or leave empty to keep the current icon.")] string icon_vector_name = "",
            [Description("Enable or disable Duplicate Detection for this table. False by default on create. Null or omitted keeps the current value on update.")] bool? is_duplicate_detection_enabled = null,
            [Description("Enable Access Teams (AutoCreateAccessTeams). Omit or pass null to keep existing settings.")] bool? is_access_teams_enabled = null,
            [Description("Enable SharePoint document management. Omit or pass null to keep existing settings.")] bool? is_document_management_enabled = null,
            [Description("Enable OneNote integration. Requires SharePoint document management on the table. Omit or pass null to keep existing settings.")] bool? is_onenote_integration_enabled = null,
            [Description("Enable mail merge for the table. Omit or pass null to keep existing settings.")] bool? is_mail_merge_enabled = null,
            [Description("Enable a custom Help URL for the table. Omit or pass null to keep existing settings.")] bool? is_custom_help_enabled = null,
            [Description("Custom Help URL for the table. Null keeps the current value on update.")] string custom_help_url = null,
            [Description("Enable offline access in the mobile client. Enabling requires published Change Tracking. Omit or pass null to keep existing settings.")] bool? is_mobile_offline_enabled = null,
            [Description("Enable legacy offline availability. Custom activity tables require this setting. Omit or pass null to keep existing settings.")] bool? is_available_offline = null,
            [Description("Show this table in Dynamics 365 for phones. Omit or pass null to keep existing settings.")] bool? is_visible_in_mobile = null,
            [Description("Show this table in the Dynamics 365 mobile client. Omit or pass null to keep existing settings.")] bool? is_visible_in_mobile_client = null,
            [Description("Make this table read-only in the Dynamics 365 mobile client. Omit or pass null to keep existing settings.")] bool? is_read_only_in_mobile_client = null,
            [Description("Enable long-term retention eligibility on an existing table. This setting does not run a retention policy. Omit or pass null to keep existing settings.")] bool? is_retention_enabled = null,
            [Description("Enforce status reason transitions (EntityMetadata.EnforceStateTransitions). Omit or pass null to keep existing settings.")] bool? enforce_state_transitions = null,
            [Description("Enable table for Interactive Experience / Interactive Dashboards (EntityMetadata.IsInteractionCentricEnabled). Omit or pass null to keep existing settings.")] bool? is_interaction_centric_enabled = null,
            McpServer server = null)
        {
            return McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new ManageTableTool(conn.OrgService, conn.Options, conn.Context)
                {
                    Connection = conn,
                    AskUser = InteractiveConfirmation.FormHandler(server),
                    CancellationToken = cancellationToken
                };
                return worker.ManageTableAsync(
                    display_name, display_collection_name, solution_name, description, primary_attribute_name,
                    primary_attribute_display_name, ownership_type, table_type, is_quick_create_enabled, is_audit_enabled,
                    is_search_enabled, primary_attribute_max_length, schema_name, logical_name, primary_attribute_schema_name, icon_vector_name,
                    is_duplicate_detection_enabled, is_access_teams_enabled, is_document_management_enabled, is_onenote_integration_enabled, is_mail_merge_enabled,
                    is_custom_help_enabled, custom_help_url, is_mobile_offline_enabled, is_available_offline,
                    is_visible_in_mobile, is_visible_in_mobile_client, is_read_only_in_mobile_client, is_retention_enabled,
                    enforce_state_transitions, is_interaction_centric_enabled);
            }, cancellationToken);
        }

        public CallToolResult manage_table(
            [Description("Singular display name (e.g. 'Project'). Required for CREATE.")] string display_name = "",
            [Description("Plural (e.g. 'Projects'). Required: create.")] string display_collection_name = "",
            [Description("Unmanaged solution unique or display name. Required on create. Optional on update to add the changed table to the solution.")] string solution_name = "",
            [Description("Optional table description.")] string description = "",
            [Description("Auto-derived if omitted. [create-only]")] string primary_attribute_name = "",
            [Description("Display label of the primary name column on create. Defaults to 'Name' on create.")] string primary_attribute_display_name = "",
            [Description("'User' or 'Organization'. Defaults to 'User' on create. [create-only, immutable]")] string ownership_type = "",
            [Description("'Standard', 'Elastic' (Cosmos DB, no charts), or 'Activity' (custom activity table). Defaults to 'Standard'. Create only.")] string table_type = "",
            [Description("Enable quick create for this table. null = keep current on update.")] bool? is_quick_create_enabled = null,
            [Description("null = keep current (update). Default true on create.")] bool? is_audit_enabled = null,
            [Description("Dataverse Search (SyncToExternalSearchIndex). Enable only on existing tables with Change Tracking already enabled. False disables Search. Null keeps the current value on update. New tables start with Search disabled.")] bool? is_search_enabled = null,
            [Description("1-850. [create-only]")] int primary_attribute_max_length = 100,
            [Description("SchemaName for the new table (e.g. 'all_InOne' or 'all_In_One'). If provided, used AS-IS as SchemaName (skip auto-derive). Caller responsible for casing. Create only — ignored on update. Must start with the publisher prefix.")] string schema_name = "",
            [Description("Update: identifies the existing table by display or logical name. Create: optional logical name override (e.g. 'all_in_one'), normalized to lowercase; must start with the solution publisher prefix and match the lowercase schema name.")] string logical_name = "",
            [Description("SchemaName for the primary name column (e.g. 'ab_name'). If provided, used AS-IS as SchemaName (skip auto-TitleCase). Create only — ignored on update. Must start with the publisher prefix.")] string primary_attribute_schema_name = "",
            [Description("Existing SVG web resource name (e.g. 'ab_/images/svg/ab_bank.svg'). Update only. Omit or leave empty to keep the current icon.")] string icon_vector_name = "",
            [Description("Enable or disable Duplicate Detection for this table. False by default on create. Null or omitted keeps the current value on update.")] bool? is_duplicate_detection_enabled = null,
            [Description("Enable Access Teams (AutoCreateAccessTeams). Omit or pass null to keep existing settings.")] bool? is_access_teams_enabled = null,
            [Description("Enable SharePoint document management. Omit or pass null to keep existing settings.")] bool? is_document_management_enabled = null,
            [Description("Enable OneNote integration. Requires SharePoint document management on the table. Omit or pass null to keep existing settings.")] bool? is_onenote_integration_enabled = null,
            [Description("Enable mail merge for the table. Omit or pass null to keep existing settings.")] bool? is_mail_merge_enabled = null,
            [Description("Enable a custom Help URL for the table. Omit or pass null to keep existing settings.")] bool? is_custom_help_enabled = null,
            [Description("Custom Help URL for the table. Null keeps the current value on update.")] string custom_help_url = null,
            [Description("Enable offline access in the mobile client. Enabling requires published Change Tracking. Omit or pass null to keep existing settings.")] bool? is_mobile_offline_enabled = null,
            [Description("Enable legacy offline availability. Custom activity tables require this setting. Omit or pass null to keep existing settings.")] bool? is_available_offline = null,
            [Description("Show this table in Dynamics 365 for phones. Omit or pass null to keep existing settings.")] bool? is_visible_in_mobile = null,
            [Description("Show this table in the Dynamics 365 mobile client. Omit or pass null to keep existing settings.")] bool? is_visible_in_mobile_client = null,
            [Description("Make this table read-only in the Dynamics 365 mobile client. Omit or pass null to keep existing settings.")] bool? is_read_only_in_mobile_client = null,
            [Description("Enable long-term retention eligibility on an existing table. This setting does not run a retention policy. Omit or pass null to keep existing settings.")] bool? is_retention_enabled = null,
            [Description("Enforce status reason transitions (EntityMetadata.EnforceStateTransitions). Omit or pass null to keep existing settings.")] bool? enforce_state_transitions = null,
            [Description("Enable table for Interactive Experience / Interactive Dashboards (EntityMetadata.IsInteractionCentricEnabled). Omit or pass null to keep existing settings.")] bool? is_interaction_centric_enabled = null) =>
            ManageTableAsync(
                    display_name, display_collection_name, solution_name, description, primary_attribute_name,
                    primary_attribute_display_name, ownership_type, table_type, is_quick_create_enabled, is_audit_enabled,
                    is_search_enabled, primary_attribute_max_length, schema_name, logical_name, primary_attribute_schema_name, icon_vector_name,
                    is_duplicate_detection_enabled, is_access_teams_enabled, is_document_management_enabled, is_onenote_integration_enabled, is_mail_merge_enabled,
                    is_custom_help_enabled, custom_help_url, is_mobile_offline_enabled, is_available_offline,
                    is_visible_in_mobile, is_visible_in_mobile_client, is_read_only_in_mobile_client, is_retention_enabled,
                    enforce_state_transitions, is_interaction_centric_enabled).GetAwaiter().GetResult();

        internal async Task<CallToolResult> ManageTableAsync(
            string display_name = "", string display_collection_name = "", string solution_name = "",
            string description = "", string primary_attribute_name = "", string primary_attribute_display_name = "",
            string ownership_type = "", string table_type = "", bool? is_quick_create_enabled = null,
            bool? is_audit_enabled = null, bool? is_search_enabled = null, int primary_attribute_max_length = 100,
            string schema_name = "", string logical_name = "", string primary_attribute_schema_name = "",
            string icon_vector_name = "", bool? is_duplicate_detection_enabled = null, bool? is_access_teams_enabled = null,
            bool? is_document_management_enabled = null, bool? is_onenote_integration_enabled = null, bool? is_mail_merge_enabled = null,
            bool? is_custom_help_enabled = null, string custom_help_url = null, bool? is_mobile_offline_enabled = null,
            bool? is_available_offline = null, bool? is_visible_in_mobile = null, bool? is_visible_in_mobile_client = null,
            bool? is_read_only_in_mobile_client = null, bool? is_retention_enabled = null, bool? enforce_state_transitions = null,
            bool? is_interaction_centric_enabled = null, string alternateSelector = null)
        {
            try
            {
                logical_name = logical_name?.Trim() ?? "";
                schema_name = schema_name?.Trim() ?? "";
                display_name = display_name?.Trim() ?? "";
                display_collection_name = display_collection_name?.Trim() ?? "";
                solution_name = solution_name?.Trim() ?? "";
                icon_vector_name = icon_vector_name?.Trim() ?? "";
                description = description?.Trim() ?? "";
                primary_attribute_name = primary_attribute_name?.Trim() ?? "";
                primary_attribute_schema_name = primary_attribute_schema_name?.Trim() ?? "";
                primary_attribute_display_name = primary_attribute_display_name?.Trim() ?? "";
                ownership_type = ownership_type?.Trim() ?? "";
                table_type = table_type?.Trim() ?? "";

                if (is_search_enabled.HasValue)
                    return Error(
                        "is_search_enabled is no longer supported on manage_schema(resource='table'). Use manage_admin(resource='search_index', action='set_table') instead.",
                        "Call manage_admin(resource='search_index', action='set_table', target='<table_logical_name>', payload={\"enabled\": true|false}).");

                if (IsReadingPaneEnabled.HasValue)
                    return Error(
                        "is_reading_pane_enabled cannot be modified: IsReadingPaneEnabled is an internal Dataverse property and is not exposed for write operations.",
                        "Omit is_reading_pane_enabled from the payload.");

                if (IsValidForAdvancedFind.HasValue)
                    return Error(
                        "is_valid_for_advanced_find is read-only at the table level (EntityMetadata.IsValidForAdvancedFind has no public setter in the Dataverse SDK).",
                        "Omit is_valid_for_advanced_find from table requests. To configure Advanced Find visibility on a column, use manage_schema(resource='column', action='update') with is_valid_for_advanced_find.");

                if (IsKnowledgeManagementEnabled.HasValue)
                    return Error(
                        "is_knowledge_management_enabled cannot be modified: IsKnowledgeManagementEnabled is a legacy Parature integration flag and does not configure modern KnowledgeArticle management.",
                        "Omit is_knowledge_management_enabled from the payload. Use inspect_metadata(resource='tables', detail_level='full') to read its current value.");

                if (HasEmailAddresses.HasValue)
                    return Error(
                        "has_email_addresses is read-only and cannot be modified via manage_schema(resource='table'). It is distinct from IsActivityParty (is_sending_email_enabled).",
                        "Omit has_email_addresses from the payload. Use inspect_metadata(resource='tables', detail_level='full') to read HasEmailAddresses and IsActivityParty separately.");

                var tableOptions = new EntityMetadata
                {
                    AutoCreateAccessTeams = is_access_teams_enabled,
                    IsDocumentManagementEnabled = is_document_management_enabled,
                    IsOneNoteIntegrationEnabled = is_onenote_integration_enabled,
                    IsMailMergeEnabled = ToManagedProperty(is_mail_merge_enabled),
                    EntityHelpUrlEnabled = is_custom_help_enabled,
                    EntityHelpUrl = custom_help_url?.Trim(),
                    IsOfflineInMobileClient = ToManagedProperty(is_mobile_offline_enabled),
                    IsAvailableOffline = is_available_offline,
                    IsVisibleInMobile = ToManagedProperty(is_visible_in_mobile),
                    IsVisibleInMobileClient = ToManagedProperty(is_visible_in_mobile_client),
                    IsReadOnlyInMobileClient = ToManagedProperty(is_read_only_in_mobile_client),
                    IsRetentionEnabled = is_retention_enabled,
                    IsInteractionCentricEnabled = is_interaction_centric_enabled
                };
                StatusTransitionHelper.SetEnforceStateTransitions(tableOptions, enforce_state_transitions);

                string resolvedPrefix = null;
                string resolvedSolutionUniqueName = null;
                if (!string.IsNullOrWhiteSpace(solution_name))
                {
                    var solResult = SolutionResolverHelper.Resolve(_orgService, solution_name, requireUnmanaged: true);
                    if (!solResult.IsSuccess)
                        return Error(solResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='solution_components') to find valid solution names.");
                    resolvedPrefix = solResult.Prefix;
                    resolvedSolutionUniqueName = solResult.UniqueName;
                }

                if (!string.IsNullOrWhiteSpace(logical_name))
                {
                    var hasCreateParameters = display_name.Length > 0 && display_collection_name.Length > 0 && solution_name.Length > 0;
                    EntityMetadata existingEntity = null;
                    var entityResolve = DisplayNameFirstResolver.ResolveTableSelectors(_orgService, logical_name, alternateSelector, "manage_schema(resource='table')",
                        matchMode: hasCreateParameters ? EntityNameMatchMode.ExactLogicalNameOnly : EntityNameMatchMode.ExactLogicalNameFirst);
                    if (entityResolve.IsSuccess)
                    {
                        existingEntity = entityResolve.Value;
                    }
                    else if (entityResolve.Status != ResolveStatus.NotFound)
                    {
                        return Error(entityResolve.Error.Split("\r\n")[0], "Use inspect_metadata(resource='tables') to list entities.");
                    }

                    if (existingEntity != null)
                    {
                        if (string.Equals(RequestedAction, "create", StringComparison.OrdinalIgnoreCase))
                            return Error(
                                $"Table '{existingEntity.LogicalName}' already exists.",
                                "Use action='update' or action='upsert' to modify an existing table.");
                        return UpdateExistingEntity(existingEntity.LogicalName, existingEntity,
                            display_name, display_collection_name, description,
                            is_quick_create_enabled, is_audit_enabled, is_search_enabled, is_duplicate_detection_enabled,
                            ownership_type, table_type,
                            primary_attribute_name, primary_attribute_display_name,
                            resolvedSolutionUniqueName, icon_vector_name, tableOptions);
                    }

                    if (string.Equals(RequestedAction, "update", StringComparison.OrdinalIgnoreCase))
                    {
                        return Error(
                            $"Table '{logical_name}' not found.",
                            "Use inspect_metadata(resource='tables') to verify the table name, or use action='create'/'upsert' to create a new table.");
                    }

                    if (string.IsNullOrWhiteSpace(display_name) || string.IsNullOrWhiteSpace(display_collection_name))
                    {
                        return Error(
                            $"No existing entity found for logical_name '{logical_name}'. To CREATE a new table, also provide display_name + display_collection_name + solution_name. To UPDATE an existing table, double-check the logical name.",
                            "Use inspect_metadata(resource='tables') to list entities.");
                    }
                }
                else if (string.Equals(RequestedAction, "update", StringComparison.OrdinalIgnoreCase))
                {
                    return Error(
                        "name is required when action='update' on resource='table'.",
                        "Pass top-level name (e.g. name='account') to update an existing table.");
                }
                else if (string.IsNullOrWhiteSpace(display_name))
                {
                    return Error(
                        "logical_name is required to update an existing table, or display_name + display_collection_name + solution_name to create a new one.",
                        "To UPDATE: pass logical_name (e.g. 'all_in_one'). To CREATE: pass display_name + display_collection_name + solution_name (and optionally schema_name/logical_name overrides).");
                }

                if (icon_vector_name.Length > 0)
                    return Error("icon_vector_name can only be set on an existing table.",
                        "Use inspect_metadata(resource='tables') to find the table's logical_name, then call manage_schema(resource='table') to update it.");

                if (!string.IsNullOrWhiteSpace(IconSmallName) || !string.IsNullOrWhiteSpace(IconMediumName) || !string.IsNullOrWhiteSpace(IconLargeName))
                    return Error("icon_small_name, icon_medium_name, and icon_large_name can only be set on an existing table.",
                        "Create the table first, then call manage_schema(resource='table', action='update') with web resource names.");

                if (ManagedPropertiesNode != null)
                    return Error("managed_properties can only be updated on an existing table.",
                        "Create the table first, then call manage_schema(resource='table', action='update') with managed_properties.");

                if (AutoRouteToOwnerQueue == true)
                    return Error("Enabling auto_route_to_owner_queue requires an existing table with IsValidForQueue=true.",
                        "Create the table first, enable queues via action='enable_capabilities', then set auto_route_to_owner_queue using action='update'.");

                if (IsArchivalEnabled == true)
                    return Error("Enabling archival (is_archival_enabled) requires an existing table.",
                        "Omit is_archival_enabled on create, then set it to true using action='update'.");

                return await CreateNewEntityAsync(
                    display_name, display_collection_name, description,
                    is_quick_create_enabled, is_audit_enabled, is_search_enabled, is_duplicate_detection_enabled,
                    ownership_type, table_type,
                    primary_attribute_name, primary_attribute_display_name,
                    primary_attribute_max_length,
                    schema_name, logical_name,
                    resolvedPrefix, resolvedSolutionUniqueName, solution_name,
                    primary_attribute_schema_name, tableOptions).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private async Task<CallToolResult> CreateNewEntityAsync(
            string display_name, string display_collection_name, string description,
            bool? is_quick_create_enabled, bool? is_audit_enabled, bool? is_search_enabled, bool? is_duplicate_detection_enabled,
            string ownership_type, string table_type,
            string primary_attribute_name, string primary_attribute_display_name,
            int primary_attribute_max_length,
            string schema_name, string logical_name,
            string resolvedPrefix, string resolvedSolutionUniqueName, string solution_name,
            string primary_attribute_schema_name, EntityMetadata tableOptions)
        {
            if (string.IsNullOrWhiteSpace(display_name))
                return Error("display_name is required when creating a new entity.",
                    "Required for create: display_name, display_collection_name, solution_name.");
            if (string.IsNullOrWhiteSpace(display_collection_name))
                return Error("display_collection_name is required when creating a new entity.",
                    "Required for create: display_name, display_collection_name, solution_name.");
            if (string.IsNullOrWhiteSpace(solution_name) && string.IsNullOrWhiteSpace(resolvedPrefix))
                return Error("solution_name is required when creating a new entity (needed to resolve the publisher prefix).",
                    "Required for create: display_name, display_collection_name, solution_name. Call read_instruction(name='docs://schema_tools_guide', section='table') for prefix resolution and solution requirements.");
            if (is_search_enabled == true)
                return Error("Enabling Dataverse Search requires an existing table with Change Tracking already enabled.",
                    "Omit is_search_enabled or pass false to create the table with Search disabled.");

            var isActivity = table_type.Equals("Activity", StringComparison.OrdinalIgnoreCase);
            var isElastic = table_type.Equals("Elastic", StringComparison.OrdinalIgnoreCase);
            var isVirtual = table_type.Equals("Virtual", StringComparison.OrdinalIgnoreCase);
            if (!isActivity && !isElastic && !isVirtual && table_type.Length > 0 && !table_type.Equals("Standard", StringComparison.OrdinalIgnoreCase))
                return Error($"Invalid table_type '{table_type}'.", "Valid values: 'Standard', 'Elastic', 'Activity', or 'Virtual'.");
            var tableKind = isActivity ? "Activity" : isElastic ? "Elastic" : isVirtual ? "Virtual" : "Standard";

            int? effectiveActivityTypeMask = null;
            if (ActivityTypeMask.HasValue && !isActivity)
                return Error(
                    $"activity_type_mask is only supported when creating a custom Activity table (table_type='Activity'), not '{tableKind}'.",
                    "Set payload.table_type='Activity' or omit activity_type_mask.");
            if (isActivity)
            {
                effectiveActivityTypeMask = ActivityTypeMask ?? 1;
                if (effectiveActivityTypeMask is not (0 or 1))
                    return Error(
                        $"Invalid activity_type_mask '{effectiveActivityTypeMask}'. Valid values for custom Activity tables are 0 (hide from activity menus) or 1 (show in activity menus, default).",
                        "Pass activity_type_mask=1 (default, show in activity menus) or activity_type_mask=0 (hide from activity menus).");
            }

            if (!TryValidateEntityColor(out var validatedEntityColor, out var colorError))
                return colorError;

            var dataProviderIdRaw = DataProviderId?.Trim() ?? "";
            var dataSourceIdRaw = DataSourceId?.Trim() ?? "";
            var externalName = ExternalName?.Trim() ?? "";
            var externalCollectionName = ExternalCollectionName?.Trim() ?? "";
            var primaryIdExternalName = PrimaryIdExternalName?.Trim() ?? "";
            var primaryAttributeExternalName = PrimaryAttributeExternalName?.Trim() ?? "";

            var hasAnyVirtualProperty = dataProviderIdRaw.Length > 0 || dataSourceIdRaw.Length > 0 ||
                externalName.Length > 0 || externalCollectionName.Length > 0 ||
                primaryIdExternalName.Length > 0 || primaryAttributeExternalName.Length > 0;
            if (!isVirtual && hasAnyVirtualProperty)
                return Error(
                    "Virtual table properties (data_provider_id, data_source_id, external_name, external_collection_name, primary_id_external_name, primary_attribute_external_name) are only supported when table_type='Virtual'.",
                    "Set payload.table_type='Virtual' or remove the virtual table properties.");

            Guid? parsedDataProviderId = null;
            if (dataProviderIdRaw.Length > 0)
            {
                if (!Guid.TryParse(dataProviderIdRaw, out var dpGuid) || dpGuid == Guid.Empty)
                    return Error($"Invalid data_provider_id '{dataProviderIdRaw}'.", "Provide a valid non-empty GUID for data_provider_id.");
                parsedDataProviderId = dpGuid;
            }
            Guid? parsedDataSourceId = null;
            if (dataSourceIdRaw.Length > 0)
            {
                if (!Guid.TryParse(dataSourceIdRaw, out var dsGuid) || dsGuid == Guid.Empty)
                    return Error($"Invalid data_source_id '{dataSourceIdRaw}'.", "Provide a valid non-empty GUID for data_source_id.");
                parsedDataSourceId = dsGuid;
            }

            if (isVirtual)
            {
                if (!parsedDataProviderId.HasValue)
                    return Error("data_provider_id is required when creating a Virtual table.",
                        "Provide the GUID of an existing EntityDataProvider in payload.data_provider_id.");
                if (externalName.Length == 0)
                    return Error("external_name is required when creating a Virtual table.",
                        "Provide the external entity/type name in payload.external_name.");
                if (externalCollectionName.Length == 0)
                    return Error("external_collection_name is required when creating a Virtual table.",
                        "Provide the external entity set / collection name in payload.external_collection_name.");
                if (is_audit_enabled == true)
                    return Error("Virtual tables do not support auditing (is_audit_enabled=true).",
                        "Omit is_audit_enabled or pass false when creating a Virtual table.");
                if (is_duplicate_detection_enabled == true)
                    return Error("Virtual tables do not support duplicate detection (is_duplicate_detection_enabled=true).",
                        "Omit is_duplicate_detection_enabled or pass false when creating a Virtual table.");
            }

            if (tableOptions.IsRetentionEnabled == true)
                return Error("Enabling long-term retention requires an existing table.",
                    "Omit is_retention_enabled on create, then set it to true using action='update'.");

            var settingsError = ValidateTableOptions(tableOptions, isActivity);
            if (settingsError != null)
                return settingsError;
            if (tableOptions.IsOfflineInMobileClient?.Value == true || (!isActivity && tableOptions.IsAvailableOffline == true))
                return Error("Enabling offline access requires an existing table with Change Tracking already enabled.",
                    "Omit the offline settings or pass false on create.");

            var prefix = resolvedPrefix;

            var prefixWithUnderscore = prefix + "_";

            string schemaName;
            if (!string.IsNullOrWhiteSpace(schema_name))
            {
                schemaName = schema_name;
                if (!schemaName.StartsWith(prefixWithUnderscore, StringComparison.OrdinalIgnoreCase))
                    return Error(
                        $"schema_name '{schemaName}' must start with the publisher prefix '{prefixWithUnderscore}' (resolved from solution '{resolvedSolutionUniqueName ?? solution_name}').",
                        "Prepend the publisher prefix, e.g. 'all_In_One' instead of 'In_One'.");
            }
            else
            {
                schemaName = DataverseNamer.Resolve(display_name, prefix).SchemaName;
            }

            string entityName;
            if (!string.IsNullOrWhiteSpace(logical_name))
            {
                entityName = logical_name.ToLowerInvariant();
                if (!entityName.StartsWith(prefixWithUnderscore, StringComparison.OrdinalIgnoreCase))
                    return Error(
                        $"logical_name '{logical_name}' must start with the publisher prefix '{prefixWithUnderscore}' (resolved from solution '{resolvedSolutionUniqueName ?? solution_name}').",
                        "Prepend the publisher prefix, e.g. 'all_in_one' instead of 'in_one'.");
            }
            else
            {
                entityName = schemaName.ToLowerInvariant();
            }

            if (string.IsNullOrWhiteSpace(logical_name))
            {
                var collisionResolve = DisplayNameFirstResolver.ResolveEntity(_orgService, entityName, "manage_schema(resource='table')",
                    matchMode: EntityNameMatchMode.ExactLogicalNameOnly);
                if (collisionResolve.IsSuccess)
                    return Error(
                        $"Cannot create table '{display_name}' because derived logical name '{entityName}' already exists.",
                        $"To update the existing table, pass action='update' and top-level name='{entityName}'. To create a table, choose a different display_name or payload.schema_name.");
                if (collisionResolve.Status == ResolveStatus.Ambiguous || collisionResolve.Status == ResolveStatus.Error)
                    return Error(collisionResolve.Error.Split("\r\n")[0], "Use inspect_metadata(resource='tables') to list entities.");
            }

            if (primary_attribute_max_length < 1) primary_attribute_max_length = 100;
            if (primary_attribute_max_length > 850) primary_attribute_max_length = 850;

            string primarySchemaName;
            if (isActivity)
            {
                if ((primary_attribute_name.Length > 0 && !primary_attribute_name.Equals("subject", StringComparison.OrdinalIgnoreCase)) ||
                    (primary_attribute_schema_name.Length > 0 && !primary_attribute_schema_name.Equals("Subject", StringComparison.OrdinalIgnoreCase)))
                    return Error("Custom activity tables require the Subject primary column.",
                        "Omit primary_attribute_name and primary_attribute_schema_name to use Subject.");
                primary_attribute_name = "subject";
                primarySchemaName = "Subject";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(primary_attribute_name))
                    primary_attribute_name = !string.IsNullOrWhiteSpace(primary_attribute_schema_name)
                        ? primary_attribute_schema_name.ToLowerInvariant()
                        : prefix + "_name";
                else
                    primary_attribute_name = primary_attribute_name.ToLowerInvariant();

                if (!string.IsNullOrWhiteSpace(primary_attribute_schema_name))
                {
                    if (!primary_attribute_schema_name.StartsWith(prefixWithUnderscore, StringComparison.OrdinalIgnoreCase))
                        return Error(
                            $"primary_attribute_schema_name '{primary_attribute_schema_name}' must start with the publisher prefix '{prefixWithUnderscore}' (resolved from solution '{resolvedSolutionUniqueName ?? solution_name}').",
                            "Prepend the publisher prefix, e.g. 'ab_name'.");
                    primarySchemaName = primary_attribute_schema_name;
                }
                else
                {
                    var primaryUnderscoreIndex = primary_attribute_name.IndexOf('_');
                    if (primaryUnderscoreIndex > 0 && primaryUnderscoreIndex < primary_attribute_name.Length - 1)
                    {
                        var primaryPrefix = primary_attribute_name.Substring(0, primaryUnderscoreIndex);
                        var primaryNamePart = primary_attribute_name.Substring(primaryUnderscoreIndex + 1);
                        primarySchemaName = primaryPrefix + "_" + CultureInfo.InvariantCulture.TextInfo.ToTitleCase(primaryNamePart);
                    }
                    else
                    {
                        primarySchemaName = primary_attribute_name;
                    }
                }
            }

            var ownershipTypeValue = isVirtual ? OwnershipTypes.OrganizationOwned : OwnershipTypes.UserOwned;
            if (string.IsNullOrWhiteSpace(ownership_type))
                ownershipTypeValue = isVirtual ? OwnershipTypes.OrganizationOwned : OwnershipTypes.UserOwned;
            else if (ownership_type.Equals("User", StringComparison.OrdinalIgnoreCase))
                ownershipTypeValue = OwnershipTypes.UserOwned;
            else if (ownership_type.Equals("Organization", StringComparison.OrdinalIgnoreCase))
                ownershipTypeValue = OwnershipTypes.OrganizationOwned;
            else
                return Error(
                    $"Invalid ownership_type '{ownership_type}'.",
                    "Valid values: 'User' or 'Organization'.");

            if (isActivity && ownershipTypeValue != OwnershipTypes.UserOwned)
                return Error("Custom activity tables require User ownership.", "Omit ownership_type or pass 'User'.");
            if (isVirtual && ownershipTypeValue != OwnershipTypes.OrganizationOwned)
                return Error("Virtual tables require Organization ownership.", "Omit ownership_type or pass 'Organization'.");

            if (string.IsNullOrWhiteSpace(primary_attribute_display_name))
                primary_attribute_display_name = isActivity ? "Subject" : "Name";

            var effectiveIsQuickCreateEnabled = is_quick_create_enabled ?? false;
            var entityMetadata = new EntityMetadata();
            var optionChanges = new Dictionary<string, UpdateAttributeChange>();
            ApplyTableOptions(tableOptions, null, entityMetadata, optionChanges);

            if (_options.DryRun || _context.MutationsBlocked)
                return DryRun(
                    $"Would CREATE table '{display_name}' ({entityName}), ownership '{ownershipTypeValue}', type '{tableKind}', primary attribute '{primary_attribute_name}'." +
                    (isActivity ? $" {TableCapabilitiesOperation.ActivityDefaults} Live creation requires MCP Elicitation." : ""),
                    new ManageTableResult
                    {
                        DisplayName = display_name,
                        DisplayCollectionName = display_collection_name,
                        SchemaName = schemaName,
                        LogicalName = entityName,
                        OwnershipType = ownershipTypeValue.ToString(),
                        TableType = tableKind == "Standard" ? null : tableKind,
                        ActivityTypeMask = effectiveActivityTypeMask,
                        EntityColor = validatedEntityColor,
                        DataProviderId = parsedDataProviderId?.ToString(),
                        DataSourceId = parsedDataSourceId?.ToString(),
                        ExternalName = externalName.Length > 0 ? externalName : null,
                        ExternalCollectionName = externalCollectionName.Length > 0 ? externalCollectionName : null,
                        PrimaryIdExternalName = primaryIdExternalName.Length > 0 ? primaryIdExternalName : null,
                        PrimaryAttributeExternalName = primaryAttributeExternalName.Length > 0 ? primaryAttributeExternalName : null,
                        PrimaryAttributeName = primary_attribute_name,
                        PrimaryAttributeDisplayName = primary_attribute_display_name,
                        PrimaryAttributeMaxLength = primary_attribute_max_length,
                        SolutionName = resolvedSolutionUniqueName ?? solution_name,
                        CreateMode = "metadata",
                        IsAddToSolution = true,
                        AddToSolutionMethod = "SolutionUniqueName",
                        Status = "not_executed",
                        Published = false,
                        IsAuditEnabled = isVirtual ? false : is_audit_enabled,
                        IsQuickCreateEnabled = effectiveIsQuickCreateEnabled,
                        IsSearchEnabled = is_search_enabled,
                        Changes = optionChanges.Count > 0 ? optionChanges : null
                    });

            entityMetadata.SchemaName = schemaName;
            entityMetadata.LogicalName = entityName;
            entityMetadata.DisplayName = new Label(display_name, McpHelper.GetBaseLanguageCode(_orgService));
            entityMetadata.DisplayCollectionName = new Label(display_collection_name, McpHelper.GetBaseLanguageCode(_orgService));
            entityMetadata.OwnershipType = ownershipTypeValue;
            entityMetadata.IsActivity = isActivity;
            if (validatedEntityColor != null)
                entityMetadata.EntityColor = validatedEntityColor;
            if (!string.IsNullOrWhiteSpace(description))
                entityMetadata.Description = new Label(description, McpHelper.GetBaseLanguageCode(_orgService));

            if (isVirtual)
            {
                entityMetadata.DataProviderId = parsedDataProviderId.Value;
                if (parsedDataSourceId.HasValue)
                    entityMetadata.DataSourceId = parsedDataSourceId.Value;
                entityMetadata.ExternalName = externalName;
                entityMetadata.ExternalCollectionName = externalCollectionName;
                entityMetadata.CanChangeTrackingBeEnabled = new BooleanManagedProperty(false);
                entityMetadata.CanCreateCharts = new BooleanManagedProperty(false);
                entityMetadata.CanEnableSyncToExternalSearchIndex = new BooleanManagedProperty(false);
                entityMetadata.ChangeTrackingEnabled = false;
                entityMetadata.SyncToExternalSearchIndex = false;
                entityMetadata.IsAuditEnabled = new BooleanManagedProperty(false);
                entityMetadata.IsDuplicateDetectionEnabled = new BooleanManagedProperty(false);
                entityMetadata.IsQuickCreateEnabled = false;
                entityMetadata.IsOfflineInMobileClient = new BooleanManagedProperty(false);
                entityMetadata.IsAvailableOffline = false;
                entityMetadata.IsConnectionsEnabled = new BooleanManagedProperty(false);
                entityMetadata.IsValidForQueue = new BooleanManagedProperty(false);
                entityMetadata.IsMailMergeEnabled = new BooleanManagedProperty(false);
            }
            else
            {
                entityMetadata.ChangeTrackingEnabled = false;
                entityMetadata.IsAuditEnabled = new BooleanManagedProperty(is_audit_enabled ?? true);
                entityMetadata.IsDuplicateDetectionEnabled = new BooleanManagedProperty(is_duplicate_detection_enabled ?? false);
                entityMetadata.IsQuickCreateEnabled = effectiveIsQuickCreateEnabled;
                entityMetadata.SyncToExternalSearchIndex = false;
                if (isActivity)
                {
                    entityMetadata.IsAvailableOffline = true;
                    entityMetadata.IsMailMergeEnabled = new BooleanManagedProperty(false);
                    entityMetadata.ActivityTypeMask = effectiveActivityTypeMask;
                }

                if (isElastic)
                {
                    entityMetadata.TableType = "Elastic";
                    entityMetadata.CanCreateCharts = new BooleanManagedProperty(false);
                }
            }

            var primaryAttribute = new StringAttributeMetadata
            {
                SchemaName = primarySchemaName,
                LogicalName = primary_attribute_name,
                DisplayName = new Label(primary_attribute_display_name, McpHelper.GetBaseLanguageCode(_orgService)),
                MaxLength = primary_attribute_max_length,
                RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
            };
            if (isVirtual)
            {
                primaryAttribute.IsAuditEnabled = new BooleanManagedProperty(false);
                if (primaryAttributeExternalName.Length > 0)
                    primaryAttribute.ExternalName = primaryAttributeExternalName;
            }

            var request = new CreateEntityRequest
            {
                Entity = entityMetadata,
                PrimaryAttribute = primaryAttribute,
                HasActivities = false,
                HasNotes = isActivity
            };
            SolutionComponentCreateHelper.ApplySolutionUniqueName(request, resolvedSolutionUniqueName ?? solution_name);

            TableCapabilitiesOperation.Approval approval = null;
            if (isActivity)
            {
                var environment = Connection?.EnvFolderName ?? "default";
                var host = TableCapabilitiesOperation.Host(Connection);
                var solution = resolvedSolutionUniqueName ?? solution_name;
                var confirmation = await TableCapabilitiesOperation.ConfirmAsync(
                    _orgService, entityName, null, TableCapabilitiesOperation.ActivityKeys, AskUser, host, TableCapabilitiesOperation.Target(entityName, environment, host, solution),
                    TableCapabilitiesOperation.ActivityDefaults,
                    new
                    {
                        action = "create", tableType = "Activity", logicalName = entityName,
                        environment, environmentHost = host, solutionName = solution, irreversible = true,
                        publishRequested = !PublishHelper.IsPublishSuppressed
                    }, CancellationToken, createActivity: true, bypassPolicy: _context.ElicitationPolicy).ConfigureAwait(false);
                if (confirmation.Blocked != null)
                    return confirmation.Blocked;
                approval = confirmation.Approval;
            }

            CancellationToken.ThrowIfCancellationRequested();
            var response = (CreateEntityResponse)(isActivity
                ? DataverseMutationExecutor.ExecuteApprovedTableChange(_context, _orgService, request, approval)
                : DataverseMutationExecutor.Execute(_context, _orgService, request));
            var entityId = response.EntityId;

            // CreateEntity has succeeded even if a subsequent metadata read or column fix fails.
            var publishRequested = !PublishHelper.IsPublishSuppressed;
            var published = false;
            try
            {
                CancellationToken.ThrowIfCancellationRequested();
                var retrieveRequest = new RetrieveEntityRequest
                {
                    LogicalName = entityName,
                    EntityFilters = EntityFilters.Entity,
                    RetrieveAsIfPublished = true
                };
                var createdMetadata = ((RetrieveEntityResponse)_orgService.Execute(retrieveRequest)).EntityMetadata;
                if (TablePublishGuard.IdentityError(createdMetadata, entityName, entityId) is { } identityError)
                    return PostCreateFailure(identityError);
                var createdEnabled = isActivity ? TableCapabilitiesOperation.Enabled(createdMetadata) : Array.Empty<string>();
                if (isActivity && (createdMetadata.IsActivity != true ||
                    TableCapabilitiesOperation.RequiredActivityKeys.Except(createdEnabled).Any() ||
                    createdEnabled.Except(TableCapabilitiesOperation.ActivityKeys).Any()))
                    return PostCreateFailure("activity_defaults_mismatch");

                MetadataOperationWaitHelper.WaitAfterTableCreation();

                CancellationToken.ThrowIfCancellationRequested();
                var retrievePrimaryAttrReq = new RetrieveAttributeRequest
                {
                    EntityLogicalName = entityName,
                    LogicalName = primary_attribute_name,
                    RetrieveAsIfPublished = true
                };
                var createdPrimaryAttr = ((RetrieveAttributeResponse)_orgService.Execute(retrievePrimaryAttrReq)).AttributeMetadata as StringAttributeMetadata;
                if (!isActivity && createdPrimaryAttr != null && createdPrimaryAttr.MaxLength != primary_attribute_max_length)
                {
                    var fixPrimaryAttr = new StringAttributeMetadata
                    {
                        MetadataId = createdPrimaryAttr.MetadataId,
                        LogicalName = createdPrimaryAttr.LogicalName,
                        SchemaName = createdPrimaryAttr.SchemaName,
                        MaxLength = primary_attribute_max_length,
                        ExternalName = isVirtual && primaryAttributeExternalName.Length > 0
                            ? primaryAttributeExternalName
                            : createdPrimaryAttr.ExternalName
                    };
                    var updatePrimaryReq = new UpdateAttributeRequest
                    {
                        EntityName = entityName,
                        Attribute = fixPrimaryAttr,
                        MergeLabels = true
                    };
                    DataverseMutationExecutor.Execute(_context, _orgService, updatePrimaryReq);
                }

                if (isVirtual && primaryIdExternalName.Length > 0)
                {
                    var primaryIdAttrName = createdMetadata?.PrimaryIdAttribute ?? $"{entityName}id";
                    var retrievePrimaryIdReq = new RetrieveAttributeRequest
                    {
                        EntityLogicalName = entityName,
                        LogicalName = primaryIdAttrName,
                        RetrieveAsIfPublished = true
                    };
                    var createdPrimaryIdAttr = ((RetrieveAttributeResponse)_orgService.Execute(retrievePrimaryIdReq)).AttributeMetadata;
                    if (createdPrimaryIdAttr != null && !string.Equals(createdPrimaryIdAttr.ExternalName, primaryIdExternalName, StringComparison.Ordinal))
                    {
                        createdPrimaryIdAttr.ExternalName = primaryIdExternalName;
                        DataverseMutationExecutor.Execute(_context, _orgService, new UpdateAttributeRequest
                        {
                            EntityName = entityName,
                            Attribute = createdPrimaryIdAttr,
                            MergeLabels = true
                        });
                    }
                }

                CancellationToken.ThrowIfCancellationRequested();
                if (publishRequested)
                {
                    var approved = isActivity ? TableCapabilitiesOperation.ActivityKeys : Array.Empty<string>();
                    var expected = isActivity ? createdEnabled : Array.Empty<string>();
                    var publishApproval = TablePublishGuard.ForChange(_orgService, entityName, entityId, approved, expected, CancellationToken);
                    published = PublishHelper.PublishApprovedTable(_context, _orgService, entityName, publishApproval);
                }
                EntityParserHelper.InvalidateAttributeMetadata(_orgService, entityName);
                if (createdMetadata != null)
                    EntityParserHelper.SeedTargetEntities(_orgService, [createdMetadata]);

                var createWarnings = new List<string>();
                if (isActivity && createdMetadata != null && createdMetadata.ActivityTypeMask.HasValue &&
                    createdMetadata.ActivityTypeMask.Value != effectiveActivityTypeMask)
                {
                    createWarnings.Add(
                        $"Dataverse returned ActivityTypeMask={createdMetadata.ActivityTypeMask.Value} instead of requested {effectiveActivityTypeMask} on table '{entityName}'.");
                }
                if (validatedEntityColor != null && createdMetadata != null &&
                    !string.Equals(createdMetadata.EntityColor, validatedEntityColor, StringComparison.OrdinalIgnoreCase))
                {
                    createWarnings.Add(
                        $"Dataverse did not persist EntityColor='{validatedEntityColor}' on table '{entityName}' " +
                        $"(readback={createdMetadata.EntityColor ?? "null"}). EntityColor persistence and Unified Interface rendering depend on Dataverse server behavior.");
                }

                var structured = new ManageTableResult
                {
                    DisplayName = display_name,
                    DisplayCollectionName = display_collection_name,
                    SchemaName = schemaName,
                    LogicalName = entityName,
                    OwnershipType = ownershipTypeValue.ToString(),
                    TableType = tableKind == "Standard" ? null : tableKind,
                    ActivityTypeMask = isActivity ? (createdMetadata?.ActivityTypeMask ?? effectiveActivityTypeMask) : null,
                    EntityColor = validatedEntityColor != null ? (createdMetadata != null ? createdMetadata.EntityColor : validatedEntityColor) : null,
                    DataProviderId = parsedDataProviderId?.ToString(),
                    DataSourceId = parsedDataSourceId?.ToString(),
                    ExternalName = externalName.Length > 0 ? externalName : null,
                    ExternalCollectionName = externalCollectionName.Length > 0 ? externalCollectionName : null,
                    PrimaryIdExternalName = primaryIdExternalName.Length > 0 ? primaryIdExternalName : null,
                    PrimaryAttributeExternalName = primaryAttributeExternalName.Length > 0 ? primaryAttributeExternalName : null,
                    PrimaryAttributeName = primary_attribute_name,
                    PrimaryAttributeDisplayName = primary_attribute_display_name,
                    PrimaryAttributeMaxLength = isActivity ? createdPrimaryAttr?.MaxLength ?? primary_attribute_max_length : primary_attribute_max_length,
                    MetadataId = entityId.ToString(),
                    EntitySetName = createdMetadata?.EntitySetName,
                    SolutionName = resolvedSolutionUniqueName ?? solution_name,
                    CreateMode = SolutionComponentCreateMode.MetadataCreateRequest.ToString(),
                    IsAddToSolution = true,
                    AddToSolutionMethod = "SolutionUniqueName",
                    PublishRequested = publishRequested,
                    Published = published,
                    IsAuditEnabled = isVirtual ? false : is_audit_enabled,
                    IsQuickCreateEnabled = effectiveIsQuickCreateEnabled,
                    IsSearchEnabled = false,
                    SyncToExternalSearchIndex = createdMetadata?.SyncToExternalSearchIndex ?? false,
                    CanEnableSyncToExternalSearchIndex = createdMetadata?.CanEnableSyncToExternalSearchIndex?.Value,
                    CanEnableSyncToExternalSearchIndexCanBeChanged = createdMetadata?.CanEnableSyncToExternalSearchIndex?.CanBeChanged,
                    Description = string.IsNullOrWhiteSpace(description) ? null : description,
                    Changes = optionChanges.Count > 0 ? optionChanges : null,
                    Warnings = createWarnings.Count > 0 ? createWarnings : null,
                    Status = "created"
                };

                var publishMessage = published ? ", published." : !publishRequested
                    ? ", publish skipped (publish=false)." : $". {TableMetadataUpdate.PublishFailure(entityName, Connection)}";
                return Success($"Created table '{display_name}' ({entityName}), metadata id {entityId}{publishMessage}", structured);
            }
            catch (TablePublishGuard.BlockedException ex)
            {
                return PostCreateFailure(ex.Reason);
            }
            catch (Exception ex)
            {
                return PostCreateFailure(TableMetadataUpdate.FailureReason(ex, CancellationToken.IsCancellationRequested));
            }

            CallToolResult PostCreateFailure(string failureReason) =>
                Partial(
                    $"Table '{entityName}' was created with metadata id {entityId}. Post-create processing did not complete. " +
                    $"Published: {(published ? "yes" : "no")}. Inspect the existing table. Do not repeat the create.",
                    new
                    {
                        action = "create", status = "post_create_failed", executed = true,
                        logicalName = entityName, metadataId = entityId, tableType = tableKind,
                        environment = Connection?.EnvFolderName, environmentHost = TableCapabilitiesOperation.Host(Connection),
                        solutionName = resolvedSolutionUniqueName ?? solution_name,
                        publishRequested, published, failureReason
                    });
        }

        private CallToolResult UpdateExistingEntity(
            string entityName, EntityMetadata existingMetadata,
            string displayName, string displayCollectionName, string description,
            bool? isQuickCreateEnabled, bool? isAuditEnabled, bool? isSearchEnabled, bool? isDuplicateDetectionEnabled,
            string ownershipType, string tableType,
            string primaryAttributeName, string primaryAttributeDisplayName,
            string solutionUniqueName, string iconVectorName, EntityMetadata tableOptions)
        {
            if (isAuditEnabled.HasValue)
                return Error(
                    "Changing is_audit_enabled on an existing table is no longer supported via manage_schema(resource='table'). Use manage_admin(resource='audit', action='set_table') instead.",
                    "Call manage_admin(resource='audit', action='set_table', target='" + entityName + "', payload={\"is_audit_enabled\": " + (isAuditEnabled.Value ? "true" : "false") + "}).");

            if (ActivityTypeMask.HasValue)
                return Error(
                    "ActivityTypeMask can only be set at create time for custom Activity tables; update is rejected even though the SDK exposes a setter.",
                    "Omit activity_type_mask when updating an existing table.");

            if (!TryValidateEntityColor(out var normalizedEntityColor, out var colorError))
                return colorError;

            var isActivity = existingMetadata.IsActivity == true;
            var isVirtual = GetTablesTool.IsVirtualTable(existingMetadata);

            var dataProviderIdRaw = DataProviderId?.Trim() ?? "";
            var dataSourceIdRaw = DataSourceId?.Trim() ?? "";
            var externalName = ExternalName?.Trim() ?? "";
            var externalCollectionName = ExternalCollectionName?.Trim() ?? "";
            var primaryIdExternalName = PrimaryIdExternalName?.Trim() ?? "";
            var primaryAttributeExternalName = PrimaryAttributeExternalName?.Trim() ?? "";
            var hasVirtualTableUpdate = dataProviderIdRaw.Length > 0 || dataSourceIdRaw.Length > 0 ||
                externalName.Length > 0 || externalCollectionName.Length > 0;
            if (!isVirtual && (hasVirtualTableUpdate || primaryIdExternalName.Length > 0 || primaryAttributeExternalName.Length > 0))
                return Error(
                    $"Virtual table properties can only be updated on Virtual tables, but '{entityName}' is not a Virtual table.",
                    "Remove external_name, external_collection_name, data_provider_id, data_source_id, primary_id_external_name, and primary_attribute_external_name.");

            Guid? parsedDataProviderId = null;
            if (dataProviderIdRaw.Length > 0)
            {
                if (!Guid.TryParse(dataProviderIdRaw, out var dpGuid) || dpGuid == Guid.Empty)
                    return Error($"Invalid data_provider_id '{dataProviderIdRaw}'.", "Provide a valid non-empty GUID for data_provider_id.");
                parsedDataProviderId = dpGuid;
            }
            Guid? parsedDataSourceId = null;
            if (dataSourceIdRaw.Length > 0)
            {
                if (!Guid.TryParse(dataSourceIdRaw, out var dsGuid) || dsGuid == Guid.Empty)
                    return Error($"Invalid data_source_id '{dataSourceIdRaw}'.", "Provide a valid non-empty GUID for data_source_id.");
                parsedDataSourceId = dsGuid;
            }

            var settingsError = ValidateTableOptions(tableOptions, isActivity, existingMetadata);
            if (settingsError != null)
                return settingsError;

            var iconSmallName = IconSmallName?.Trim() ?? "";
            var iconMediumName = IconMediumName?.Trim() ?? "";
            var iconLargeName = IconLargeName?.Trim() ?? "";
            if (iconSmallName.Length > 0 && TableOptionsHelper.ValidateLegacyIconName(_orgService, "icon_small_name", iconSmallName) is { } smallIconError)
                return smallIconError;
            if (iconMediumName.Length > 0 && TableOptionsHelper.ValidateLegacyIconName(_orgService, "icon_medium_name", iconMediumName) is { } mediumIconError)
                return mediumIconError;
            if (iconLargeName.Length > 0 && TableOptionsHelper.ValidateLegacyIconName(_orgService, "icon_large_name", iconLargeName) is { } largeIconError)
                return largeIconError;

            if (AutoRouteToOwnerQueue == true && existingMetadata.IsValidForQueue?.Value != true)
                return Error(
                    $"Cannot enable auto_route_to_owner_queue on table '{entityName}' because IsValidForQueue is {(existingMetadata.IsValidForQueue?.Value == false ? "false" : "not enabled")}.",
                    "Enable queues first via manage_schema(resource='table', action='enable_capabilities', payload={\"is_queues_enabled\": true}). IsValidForQueue is never modified implicitly.");

            if (IsMsTeamsIntegrationEnabled.HasValue && existingMetadata.IsCustomizable?.Value == false)
                return Error(
                    $"Cannot update is_ms_teams_integration_enabled on table '{entityName}' because IsCustomizable is false.",
                    "Only customizable tables support updating IsMSTeamsIntegrationEnabled.");

            if (IsArchivalEnabled.HasValue && existingMetadata.IsCustomizable?.Value == false)
                return Error(
                    $"Cannot update is_archival_enabled on table '{entityName}' because IsCustomizable is false.",
                    "Only customizable tables support updating IsArchivalEnabled.");

            var enablingOffline = tableOptions.IsOfflineInMobileClient?.Value == true ||
                (tableOptions.IsAvailableOffline == true && existingMetadata.IsAvailableOffline != true);
            if (isSearchEnabled == true || enablingOffline)
            {
                var publishedMetadata = ((RetrieveEntityResponse)_orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = entityName,
                    EntityFilters = EntityFilters.Entity,
                    RetrieveAsIfPublished = false
                })).EntityMetadata;
                if (TablePublishGuard.IdentityError(publishedMetadata, entityName, existingMetadata.MetadataId.GetValueOrDefault()) != null ||
                    publishedMetadata?.ChangeTrackingEnabled != true)
                {
                    if (isSearchEnabled == true)
                        return Error($"Enabling Dataverse Search on table '{entityName}' requires Change Tracking to be already enabled in published metadata.",
                            "Omit is_search_enabled to update other properties, or pass false to disable Search.");
                    return Error($"Enabling offline access on table '{entityName}' requires Change Tracking to be already enabled in published metadata.",
                        "Omit the offline settings or pass false to disable offline access where supported.");
                }
            }

            var changes = new List<string>();
            var structuredChanges = new Dictionary<string, UpdateAttributeChange>();
            var warnings = new List<string>();
            var updatedMetadata = new EntityMetadata { LogicalName = entityName, MetadataId = existingMetadata.MetadataId };
            ApplyTableOptions(tableOptions, existingMetadata, updatedMetadata, structuredChanges, changes);

            var managedPropsBefore = changes.Count;
            if (TableOptionsHelper.ValidateAndApplyManagedProperties(
                ManagedPropertiesNode, existingMetadata, updatedMetadata, entityName, structuredChanges, changes) is { } managedPropsError)
                return managedPropsError;
            var managedPropsChanged = changes.Count > managedPropsBefore;

            var retentionChanged = structuredChanges.ContainsKey("isRetentionEnabled");

            var autoRouteChanged = false;
            if (AutoRouteToOwnerQueue is bool requestedAutoRoute && existingMetadata.AutoRouteToOwnerQueue != requestedAutoRoute)
            {
                var oldVal = existingMetadata.AutoRouteToOwnerQueue?.ToString().ToLowerInvariant();
                var newVal = requestedAutoRoute.ToString().ToLowerInvariant();
                updatedMetadata.AutoRouteToOwnerQueue = requestedAutoRoute;
                autoRouteChanged = true;
                changes.Add($"autoRouteToOwnerQueue: {oldVal ?? "unknown"} -> {newVal}");
                structuredChanges["autoRouteToOwnerQueue"] = new UpdateAttributeChange { OldValue = oldVal, NewValue = newVal };
            }

            var teamsChanged = false;
            if (IsMsTeamsIntegrationEnabled is bool requestedTeams && existingMetadata.IsMSTeamsIntegrationEnabled != requestedTeams)
            {
                var oldVal = existingMetadata.IsMSTeamsIntegrationEnabled?.ToString().ToLowerInvariant();
                var newVal = requestedTeams.ToString().ToLowerInvariant();
                updatedMetadata.IsMSTeamsIntegrationEnabled = requestedTeams;
                teamsChanged = true;
                changes.Add($"isMsTeamsIntegrationEnabled: {oldVal ?? "unknown"} -> {newVal}");
                structuredChanges["isMsTeamsIntegrationEnabled"] = new UpdateAttributeChange { OldValue = oldVal, NewValue = newVal };
            }

            var externalChannelsChanged = false;
            if (IsEnabledForExternalChannels is bool requestedExtChannels && existingMetadata.IsEnabledForExternalChannels != requestedExtChannels)
            {
                var oldVal = existingMetadata.IsEnabledForExternalChannels?.ToString().ToLowerInvariant();
                var newVal = requestedExtChannels.ToString().ToLowerInvariant();
                updatedMetadata.IsEnabledForExternalChannels = requestedExtChannels;
                externalChannelsChanged = true;
                changes.Add($"isEnabledForExternalChannels: {oldVal ?? "unknown"} -> {newVal}");
                structuredChanges["isEnabledForExternalChannels"] = new UpdateAttributeChange { OldValue = oldVal, NewValue = newVal };
            }

            var priorRetentionEnabled = existingMetadata.IsRetentionEnabled;
            var priorArchivalEnabled = existingMetadata.IsArchivalEnabled;
            var archivalChanged = false;
            if (IsArchivalEnabled is bool requestedArchival && existingMetadata.IsArchivalEnabled != requestedArchival)
            {
                var oldVal = existingMetadata.IsArchivalEnabled?.ToString().ToLowerInvariant();
                var newVal = requestedArchival.ToString().ToLowerInvariant();
                updatedMetadata.IsArchivalEnabled = requestedArchival;
                archivalChanged = true;
                changes.Add($"isArchivalEnabled: {oldVal ?? "unknown"} -> {newVal}");
                structuredChanges["isArchivalEnabled"] = new UpdateAttributeChange { OldValue = oldVal, NewValue = newVal };
            }

            var legacyIconChanged = false;
            if (iconSmallName.Length > 0 && !string.Equals(existingMetadata.IconSmallName, iconSmallName, StringComparison.Ordinal))
            {
                updatedMetadata.IconSmallName = iconSmallName;
                legacyIconChanged = true;
                changes.Add($"IconSmallName: \"{existingMetadata.IconSmallName ?? ""}\" -> \"{iconSmallName}\"");
                structuredChanges["iconSmallName"] = new UpdateAttributeChange { OldValue = existingMetadata.IconSmallName, NewValue = iconSmallName };
            }
            if (iconMediumName.Length > 0 && !string.Equals(existingMetadata.IconMediumName, iconMediumName, StringComparison.Ordinal))
            {
                updatedMetadata.IconMediumName = iconMediumName;
                legacyIconChanged = true;
                changes.Add($"IconMediumName: \"{existingMetadata.IconMediumName ?? ""}\" -> \"{iconMediumName}\"");
                structuredChanges["iconMediumName"] = new UpdateAttributeChange { OldValue = existingMetadata.IconMediumName, NewValue = iconMediumName };
            }
            if (iconLargeName.Length > 0 && !string.Equals(existingMetadata.IconLargeName, iconLargeName, StringComparison.Ordinal))
            {
                updatedMetadata.IconLargeName = iconLargeName;
                legacyIconChanged = true;
                changes.Add($"IconLargeName: \"{existingMetadata.IconLargeName ?? ""}\" -> \"{iconLargeName}\"");
                structuredChanges["iconLargeName"] = new UpdateAttributeChange { OldValue = existingMetadata.IconLargeName, NewValue = iconLargeName };
            }
            if (legacyIconChanged)
                warnings.Add("Modern Unified Interface / model-driven apps primarily use IconVectorName (SVG) and may not display all three legacy icon sizes (IconSmallName, IconMediumName, IconLargeName).");

            var effectiveDisplayName = existingMetadata.DisplayName?.UserLocalizedLabel?.Label ?? "";
            var effectiveDisplayCollectionName = existingMetadata.DisplayCollectionName?.UserLocalizedLabel?.Label ?? "";
            var effectiveDescription = existingMetadata.Description?.UserLocalizedLabel?.Label ?? "";

            if (!string.IsNullOrWhiteSpace(displayName))
            {
                var oldVal = effectiveDisplayName;
                if (oldVal != displayName)
                {
                    updatedMetadata.DisplayName = new Label(displayName, McpHelper.GetBaseLanguageCode(_orgService));
                    effectiveDisplayName = displayName;
                    changes.Add($"DisplayName: \"{oldVal}\" -> \"{displayName}\"");
                    structuredChanges["displayName"] = new UpdateAttributeChange { OldValue = oldVal, NewValue = displayName };
                }
            }

            if (!string.IsNullOrWhiteSpace(displayCollectionName))
            {
                var oldVal = effectiveDisplayCollectionName;
                if (oldVal != displayCollectionName)
                {
                    updatedMetadata.DisplayCollectionName = new Label(displayCollectionName, McpHelper.GetBaseLanguageCode(_orgService));
                    effectiveDisplayCollectionName = displayCollectionName;
                    changes.Add($"DisplayCollectionName: \"{oldVal}\" -> \"{displayCollectionName}\"");
                    structuredChanges["displayCollectionName"] = new UpdateAttributeChange { OldValue = oldVal, NewValue = displayCollectionName };
                }
            }

            if (!string.IsNullOrWhiteSpace(description))
            {
                var oldVal = effectiveDescription;
                if (oldVal != description)
                {
                    updatedMetadata.Description = new Label(description, McpHelper.GetBaseLanguageCode(_orgService));
                    effectiveDescription = description;
                    changes.Add($"Description: \"{oldVal}\" -> \"{description}\"");
                    structuredChanges["description"] = new UpdateAttributeChange { OldValue = oldVal, NewValue = description };
                }
            }

            var entityColorChanged = false;
            if (normalizedEntityColor != null && !string.Equals(existingMetadata.EntityColor, normalizedEntityColor, StringComparison.OrdinalIgnoreCase))
            {
                var oldVal = existingMetadata.EntityColor;
                updatedMetadata.EntityColor = normalizedEntityColor;
                entityColorChanged = true;
                changes.Add($"EntityColor: \"{oldVal ?? "null"}\" -> \"{normalizedEntityColor}\"");
                structuredChanges["entityColor"] = new UpdateAttributeChange { OldValue = oldVal, NewValue = normalizedEntityColor };
            }

            var currentIconVectorName = existingMetadata.IconVectorName ?? "";
            var iconChanged = iconVectorName.Length > 0 && currentIconVectorName != iconVectorName;
            if (iconChanged)
            {
                changes.Add($"IconVectorName: \"{currentIconVectorName}\" -> \"{iconVectorName}\"");
                structuredChanges["iconVectorName"] = new UpdateAttributeChange { OldValue = currentIconVectorName, NewValue = iconVectorName };
            }

            if (isQuickCreateEnabled.HasValue && existingMetadata.IsQuickCreateEnabled != isQuickCreateEnabled.Value)
            {
                var oldVal = existingMetadata.IsQuickCreateEnabled == true ? "true" : "false";
                updatedMetadata.IsQuickCreateEnabled = isQuickCreateEnabled.Value;
                changes.Add($"IsQuickCreateEnabled: {oldVal} -> {isQuickCreateEnabled.Value.ToString().ToLowerInvariant()}");
                structuredChanges["isQuickCreateEnabled"] = new UpdateAttributeChange { OldValue = oldVal, NewValue = isQuickCreateEnabled.Value.ToString().ToLowerInvariant() };
            }

            if (isAuditEnabled.HasValue && existingMetadata.IsAuditEnabled?.Value != isAuditEnabled.Value)
            {
                var oldVal = existingMetadata.IsAuditEnabled?.Value == true ? "true" : "false";
                updatedMetadata.IsAuditEnabled = new BooleanManagedProperty(isAuditEnabled.Value);
                changes.Add($"IsAuditEnabled: {oldVal} -> {isAuditEnabled.Value.ToString().ToLowerInvariant()}");
                structuredChanges["isAuditEnabled"] = new UpdateAttributeChange { OldValue = oldVal, NewValue = isAuditEnabled.Value.ToString().ToLowerInvariant() };
            }

            var currentDuplicateDetection = existingMetadata.IsDuplicateDetectionEnabled?.Value;
            if (isDuplicateDetectionEnabled.HasValue && currentDuplicateDetection != isDuplicateDetectionEnabled.Value)
            {
                var oldValue = currentDuplicateDetection?.ToString().ToLowerInvariant();
                var newValue = isDuplicateDetectionEnabled.Value.ToString().ToLowerInvariant();
                updatedMetadata.IsDuplicateDetectionEnabled = new BooleanManagedProperty(isDuplicateDetectionEnabled.Value);
                changes.Add($"IsDuplicateDetectionEnabled: {oldValue ?? "unknown"} -> {newValue}");
                structuredChanges["isDuplicateDetectionEnabled"] = new UpdateAttributeChange { OldValue = oldValue, NewValue = newValue };
            }

            var currentSync = existingMetadata.SyncToExternalSearchIndex ?? false;
            if (isSearchEnabled is bool requestedSearch && currentSync != requestedSearch)
            {
                if (requestedSearch && existingMetadata.CanEnableSyncToExternalSearchIndex?.Value != true)
                {
                    warnings.Add(
                        $"SyncToExternalSearchIndex cannot be changed on entity '{entityName}' " +
                        "(CanEnableSyncToExternalSearchIndex is false). Skipping is_search_enabled.");
                }
                else
                {
                    var oldValue = currentSync.ToString().ToLowerInvariant();
                    var newValue = requestedSearch.ToString().ToLowerInvariant();
                    updatedMetadata.SyncToExternalSearchIndex = requestedSearch;
                    changes.Add($"SyncToExternalSearchIndex: {oldValue} -> {newValue}");
                    structuredChanges["syncToExternalSearchIndex"] = new UpdateAttributeChange { OldValue = oldValue, NewValue = newValue };
                }
            }

            if (externalName.Length > 0)
            {
                var oldVal = existingMetadata.ExternalName ?? "";
                if (!string.Equals(oldVal, externalName, StringComparison.Ordinal))
                {
                    updatedMetadata.ExternalName = externalName;
                    changes.Add($"ExternalName: \"{oldVal}\" -> \"{externalName}\"");
                    structuredChanges["externalName"] = new UpdateAttributeChange { OldValue = oldVal, NewValue = externalName };
                }
            }
            if (externalCollectionName.Length > 0)
            {
                var oldVal = existingMetadata.ExternalCollectionName ?? "";
                if (!string.Equals(oldVal, externalCollectionName, StringComparison.Ordinal))
                {
                    updatedMetadata.ExternalCollectionName = externalCollectionName;
                    changes.Add($"ExternalCollectionName: \"{oldVal}\" -> \"{externalCollectionName}\"");
                    structuredChanges["externalCollectionName"] = new UpdateAttributeChange { OldValue = oldVal, NewValue = externalCollectionName };
                }
            }
            if (parsedDataProviderId.HasValue && existingMetadata.DataProviderId != parsedDataProviderId.Value)
            {
                var oldVal = existingMetadata.DataProviderId?.ToString() ?? "";
                var newVal = parsedDataProviderId.Value.ToString();
                updatedMetadata.DataProviderId = parsedDataProviderId.Value;
                changes.Add($"DataProviderId: \"{oldVal}\" -> \"{newVal}\"");
                structuredChanges["dataProviderId"] = new UpdateAttributeChange { OldValue = oldVal, NewValue = newVal };
            }
            if (parsedDataSourceId.HasValue && existingMetadata.DataSourceId != parsedDataSourceId.Value)
            {
                var oldVal = existingMetadata.DataSourceId?.ToString() ?? "";
                var newVal = parsedDataSourceId.Value.ToString();
                updatedMetadata.DataSourceId = parsedDataSourceId.Value;
                changes.Add($"DataSourceId: \"{oldVal}\" -> \"{newVal}\"");
                structuredChanges["dataSourceId"] = new UpdateAttributeChange { OldValue = oldVal, NewValue = newVal };
            }
            if (primaryIdExternalName.Length > 0)
                warnings.Add("primary_id_external_name is create-only on table; use manage_schema(resource='column', action='update') on the primary key column to update its external_name.");
            if (primaryAttributeExternalName.Length > 0)
                warnings.Add("primary_attribute_external_name is create-only on table; use manage_schema(resource='column', action='update') on the primary name column to update its external_name.");

            if (!string.IsNullOrWhiteSpace(ownershipType) &&
                !ownershipType.Equals(existingMetadata.OwnershipType?.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"ownership_type is immutable after create and was ignored (current: {existingMetadata.OwnershipType}).");
            }
            var existingTableType = GetTablesTool.ResolveTableType(existingMetadata);
            if (!string.IsNullOrWhiteSpace(tableType) &&
                !tableType.Equals(existingTableType, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"table_type is immutable after create and was ignored (current: {existingTableType}).");
            }
            if (!string.IsNullOrWhiteSpace(primaryAttributeName) &&
                !primaryAttributeName.Equals(existingMetadata.PrimaryNameAttribute, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"primary_attribute_name is immutable after create and was ignored (current: {existingMetadata.PrimaryNameAttribute}).");
            }
            if (!string.IsNullOrWhiteSpace(primaryAttributeDisplayName) &&
                !primaryAttributeDisplayName.Equals(existingMetadata.PrimaryNameAttribute, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add("primary_attribute_display_name is immutable after create and was ignored.");
            }

            if (changes.Count == 0)
            {
                return Success(
                    $"No changes for table '{entityName}' ({existingMetadata.MetadataId}).",
                    new ManageTableResult
                    {
                        DisplayName = effectiveDisplayName,
                        DisplayCollectionName = effectiveDisplayCollectionName,
                        SchemaName = existingMetadata.SchemaName,
                        LogicalName = existingMetadata.LogicalName,
                        OwnershipType = existingMetadata.OwnershipType?.ToString() ?? "",
                        MetadataId = existingMetadata.MetadataId?.ToString() ?? "",
                        EntitySetName = existingMetadata.EntitySetName,
                        ActivityTypeMask = isActivity ? existingMetadata.ActivityTypeMask : null,
                        EntityColor = HasEntityColor ? existingMetadata.EntityColor : null,
                        Warnings = warnings.Count > 0 ? warnings : null,
                        Status = "not_executed",
                        Published = false
                    });
            }

            var enforceStateTransitionsChanged = tableOptions.EnforceStateTransitions.HasValue &&
                structuredChanges.ContainsKey("enforceStateTransitions");
            var hasOtherEntityChanges = structuredChanges.Count > (enforceStateTransitionsChanged ? 1 : 0);

            StatusAttributeMetadata liveStatusForTransitions = null;
            if (enforceStateTransitionsChanged)
            {
                liveStatusForTransitions = StatusTransitionSolutionHelper.TryRetrieveStatusAttribute(_orgService, entityName);
                var (valError, valHint) = StatusTransitionSolutionHelper.ValidateTransitions(
                    entityName,
                    liveStatusForTransitions,
                    tableOptions.EnforceStateTransitions.Value);
                if (valError != null)
                    return Error(valError, valHint);
            }

            if (_options.DryRun || _context.MutationsBlocked)
                return DryRun(
                    $"Would UPDATE table '{entityName}' ({existingMetadata.MetadataId}) — {changes.Count} change(s): {string.Join(", ", changes)}.",
                    new ManageTableResult
                    {
                        DisplayName = effectiveDisplayName,
                        DisplayCollectionName = effectiveDisplayCollectionName,
                        SchemaName = existingMetadata.SchemaName,
                        LogicalName = existingMetadata.LogicalName,
                        OwnershipType = existingMetadata.OwnershipType?.ToString() ?? "",
                        MetadataId = existingMetadata.MetadataId?.ToString() ?? "",
                        EntitySetName = existingMetadata.EntitySetName,
                        ActivityTypeMask = isActivity ? existingMetadata.ActivityTypeMask : null,
                        EntityColor = entityColorChanged ? normalizedEntityColor : (HasEntityColor ? existingMetadata.EntityColor : null),
                        Changes = structuredChanges.Count > 0 ? structuredChanges : null,
                        Warnings = warnings.Count > 0 ? warnings : null,
                        SolutionName = solutionUniqueName,
                        Status = "not_executed",
                        Published = false
                    });

            if (iconChanged)
                updatedMetadata.IconVectorName = iconVectorName;

            if (hasOtherEntityChanges)
            {
                if (isVirtual && !TableMetadataUpdate.PreserveVirtualSource(updatedMetadata, existingMetadata))
                {
                    var full = ((RetrieveEntityResponse)_orgService.Execute(new RetrieveEntityRequest
                    {
                        LogicalName = entityName,
                        EntityFilters = EntityFilters.Entity,
                        RetrieveAsIfPublished = true
                    }))?.EntityMetadata;
                    if (full == null || !TableMetadataUpdate.PreserveVirtualSource(updatedMetadata, full))
                        return Error(TableMetadataUpdate.MissingVirtualSource(entityName));
                }

                var updateRequest = new UpdateEntityRequest
                {
                    Entity = updatedMetadata,
                    MergeLabels = true
                };
                SolutionComponentCreateHelper.ApplySolutionUniqueName(updateRequest, solutionUniqueName);
                DataverseMutationExecutor.Execute(_context, _orgService, updateRequest);
            }

            if (enforceStateTransitionsChanged)
            {
                var baseLcid = 1033;
                try { baseLcid = McpHelper.GetBaseLanguageCode(_orgService); } catch { }
                var publisher = StatusTransitionSolutionHelper.ResolvePublisher(_orgService);
                var solutionZip = StatusTransitionSolutionHelper.BuildMinimalSolutionZip(
                    existingMetadata,
                    liveStatusForTransitions,
                    tableOptions.EnforceStateTransitions.Value,
                    transitionUpdates: null,
                    defaultLanguageCode: baseLcid,
                    publisher: publisher);
                SolutionImportHelper.Import(
                    _context,
                    _orgService,
                    solutionZip,
                    overwriteUnmanagedCustomizations: true,
                    publishWorkflows: false);
                var (_, cleanupWarning) = StatusTransitionSolutionHelper.TryDeleteTempSolution(_context, _orgService);
                if (!string.IsNullOrWhiteSpace(cleanupWarning))
                    warnings.Add(cleanupWarning);
            }

            var association = string.IsNullOrWhiteSpace(solutionUniqueName) ? null
                : SolutionComponentCreateHelper.AddExistingComponent(_context, _orgService,
                    existingMetadata.MetadataId.GetValueOrDefault(), TableComponentType, solutionUniqueName, doNotIncludeSubcomponents: true);
            if (association?.AddToSolutionWarning != null)
                warnings.Add($"Could not add the table to solution '{association.SolutionUniqueName}'. {association.AddToSolutionWarning}");

            var published = PublishHelper.PublishEntity(_context, _orgService, entityName);
            EntityParserHelper.InvalidateAttributeMetadata(_orgService, entityName);
            if (!published && !PublishHelper.IsPublishSuppressed)
                warnings.Add("Publish withheld or failed. Inspect draft capabilities before explicitly publishing this table.");

            var needsReadback = legacyIconChanged || autoRouteChanged || teamsChanged ||
                externalChannelsChanged || archivalChanged || retentionChanged || managedPropsChanged || entityColorChanged;
            EntityMetadata readbackMetadata = null;
            if (needsReadback)
            {
                try
                {
                    readbackMetadata = ((RetrieveEntityResponse)_orgService.Execute(new RetrieveEntityRequest
                    {
                        LogicalName = entityName,
                        EntityFilters = EntityFilters.Entity,
                        RetrieveAsIfPublished = !published
                    }))?.EntityMetadata;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    warnings.Add($"Post-update readback failed: {ex.Message}");
                }
            }

            if (readbackMetadata != null)
            {
                if (entityColorChanged && normalizedEntityColor != null &&
                    !string.Equals(readbackMetadata.EntityColor, normalizedEntityColor, StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add(
                        $"Dataverse did not persist EntityColor='{normalizedEntityColor}' on table '{entityName}' " +
                        $"(readback={readbackMetadata.EntityColor ?? "null"}). EntityColor persistence and Unified Interface rendering depend on Dataverse server behavior.");
                }

                if (teamsChanged && IsMsTeamsIntegrationEnabled is bool expectedTeams &&
                    readbackMetadata.IsMSTeamsIntegrationEnabled != expectedTeams)
                {
                    warnings.Add(
                        $"Dataverse did not persist IsMSTeamsIntegrationEnabled={expectedTeams.ToString().ToLowerInvariant()} on table '{entityName}' " +
                        $"(readback={FormatNullableBool(readbackMetadata.IsMSTeamsIntegrationEnabled)}). Teams integration also depends on environment/tenant Teams settings and permissions.");
                }

                if (externalChannelsChanged && IsEnabledForExternalChannels is bool expectedExtChannels &&
                    readbackMetadata.IsEnabledForExternalChannels != expectedExtChannels)
                {
                    warnings.Add(
                        $"Dataverse did not persist IsEnabledForExternalChannels={expectedExtChannels.ToString().ToLowerInvariant()} on table '{entityName}' " +
                        $"(readback={FormatNullableBool(readbackMetadata.IsEnabledForExternalChannels)}).");
                }

                if (archivalChanged && IsArchivalEnabled is bool expectedArchival &&
                    readbackMetadata.IsArchivalEnabled != expectedArchival)
                {
                    warnings.Add(
                        $"Dataverse did not persist IsArchivalEnabled={expectedArchival.ToString().ToLowerInvariant()} on table '{entityName}' " +
                        $"(readback={FormatNullableBool(readbackMetadata.IsArchivalEnabled)}). This setting does not create an archival policy.");
                }

                if (archivalChanged && !retentionChanged &&
                    readbackMetadata.IsRetentionEnabled != priorRetentionEnabled)
                {
                    warnings.Add(
                        $"Server changed IsRetentionEnabled from {FormatNullableBool(priorRetentionEnabled)} to {FormatNullableBool(readbackMetadata.IsRetentionEnabled)} while updating IsArchivalEnabled.");
                }

                if (retentionChanged && !archivalChanged &&
                    readbackMetadata.IsArchivalEnabled != priorArchivalEnabled)
                {
                    warnings.Add(
                        $"Server changed IsArchivalEnabled from {FormatNullableBool(priorArchivalEnabled)} to {FormatNullableBool(readbackMetadata.IsArchivalEnabled)} while updating IsRetentionEnabled.");
                }
            }

            bool? effectiveEnforceStateTransitions = existingMetadata.EnforceStateTransitions;
            if (enforceStateTransitionsChanged && tableOptions.EnforceStateTransitions is bool requestedEnforceStateTransitions)
            {
                var verification = StatusTransitionSolutionHelper.VerifyReadback(
                    _orgService,
                    entityName,
                    requestedEnforceStateTransitions,
                    transitionUpdates: null,
                    published: published);

                if (!verification.IsSuccess)
                {
                    var actualEnforceStateTransitions = verification.VerifiedEnforceStateTransitions;
                    var otherChangesCount = changes.Count - 1;
                    var otherNote = otherChangesCount > 0 ? $"; {otherChangesCount} other table change(s) were submitted" : "";
                    var failureStructured = new ManageTableResult
                    {
                        DisplayName = effectiveDisplayName,
                        DisplayCollectionName = effectiveDisplayCollectionName,
                        SchemaName = existingMetadata.SchemaName,
                        LogicalName = existingMetadata.LogicalName,
                        OwnershipType = existingMetadata.OwnershipType?.ToString() ?? "",
                        MetadataId = existingMetadata.MetadataId?.ToString() ?? "",
                        EntitySetName = existingMetadata.EntitySetName,
                        SolutionName = association?.SolutionUniqueName,
                        IsAddToSolution = association?.IsAddToSolution,
                        AddToSolutionMethod = association?.AddToSolutionMethod,
                        AddToSolutionWarning = association?.AddToSolutionWarning,
                        Published = published,
                        IsAuditEnabled = (updatedMetadata.IsAuditEnabled ?? existingMetadata.IsAuditEnabled)?.Value,
                        IsQuickCreateEnabled = (updatedMetadata.IsQuickCreateEnabled ?? existingMetadata.IsQuickCreateEnabled) == true,
                        EnforceStateTransitions = actualEnforceStateTransitions,
                        IsSearchEnabled = (updatedMetadata.SyncToExternalSearchIndex ?? existingMetadata.SyncToExternalSearchIndex) == true,
                        SyncToExternalSearchIndex = updatedMetadata.SyncToExternalSearchIndex ?? existingMetadata.SyncToExternalSearchIndex,
                        CanEnableSyncToExternalSearchIndex = existingMetadata.CanEnableSyncToExternalSearchIndex?.Value,
                        CanEnableSyncToExternalSearchIndexCanBeChanged = existingMetadata.CanEnableSyncToExternalSearchIndex?.CanBeChanged,
                        Description = string.IsNullOrWhiteSpace(effectiveDescription) ? null : effectiveDescription,
                        Warnings = warnings.Count > 0 ? warnings : null,
                        Status = "verification_failed"
                    };
                    return Error(
                        $"{verification.ErrorMessage}{otherNote}",
                        verification.ErrorHint,
                        failureStructured);
                }

                effectiveEnforceStateTransitions = verification.VerifiedEnforceStateTransitions;
            }

            var summary = $"Updated table '{entityName}' ({existingMetadata.MetadataId}) — {changes.Count} change(s), published={(published ? "yes" : "no")}.";
            if (warnings.Count > 0)
                summary += $" {warnings.Count} warning(s).";

            var structured = new ManageTableResult
            {
                DisplayName = effectiveDisplayName,
                DisplayCollectionName = effectiveDisplayCollectionName,
                SchemaName = existingMetadata.SchemaName,
                LogicalName = existingMetadata.LogicalName,
                OwnershipType = existingMetadata.OwnershipType?.ToString() ?? "",
                MetadataId = existingMetadata.MetadataId?.ToString() ?? "",
                EntitySetName = existingMetadata.EntitySetName,
                ActivityTypeMask = isActivity ? (readbackMetadata ?? existingMetadata).ActivityTypeMask : null,
                EntityColor = entityColorChanged
                    ? (readbackMetadata != null ? readbackMetadata.EntityColor : normalizedEntityColor)
                    : (HasEntityColor ? existingMetadata.EntityColor : null),
                SolutionName = association?.SolutionUniqueName,
                IsAddToSolution = association?.IsAddToSolution,
                AddToSolutionMethod = association?.AddToSolutionMethod,
                AddToSolutionWarning = association?.AddToSolutionWarning,
                Published = published,
                IsAuditEnabled = (updatedMetadata.IsAuditEnabled ?? existingMetadata.IsAuditEnabled)?.Value,
                IsQuickCreateEnabled = (updatedMetadata.IsQuickCreateEnabled ?? existingMetadata.IsQuickCreateEnabled) == true,
                EnforceStateTransitions = effectiveEnforceStateTransitions,
                IsSearchEnabled = (updatedMetadata.SyncToExternalSearchIndex ?? existingMetadata.SyncToExternalSearchIndex) == true,
                SyncToExternalSearchIndex = updatedMetadata.SyncToExternalSearchIndex ?? existingMetadata.SyncToExternalSearchIndex,
                CanEnableSyncToExternalSearchIndex = existingMetadata.CanEnableSyncToExternalSearchIndex?.Value,
                CanEnableSyncToExternalSearchIndexCanBeChanged = existingMetadata.CanEnableSyncToExternalSearchIndex?.CanBeChanged,
                Description = string.IsNullOrWhiteSpace(effectiveDescription) ? null : effectiveDescription,
                Changes = structuredChanges.Count > 0 ? structuredChanges : null,
                Warnings = warnings.Count > 0 ? warnings : null,
                Icons = (legacyIconChanged || iconChanged)
                    ? (readbackMetadata != null
                        ? TableOptionsHelper.BuildIcons(readbackMetadata)
                        : new TableIconsEntry
                        {
                            IconVectorName = iconChanged ? updatedMetadata.IconVectorName : existingMetadata.IconVectorName,
                            IconSmallName = iconSmallName.Length > 0 ? updatedMetadata.IconSmallName : existingMetadata.IconSmallName,
                            IconMediumName = iconMediumName.Length > 0 ? updatedMetadata.IconMediumName : existingMetadata.IconMediumName,
                            IconLargeName = iconLargeName.Length > 0 ? updatedMetadata.IconLargeName : existingMetadata.IconLargeName
                        })
                    : null,
                IsValidForQueue = autoRouteChanged ? (readbackMetadata ?? existingMetadata).IsValidForQueue?.Value : null,
                AutoRouteToOwnerQueue = autoRouteChanged ? (readbackMetadata != null ? readbackMetadata.AutoRouteToOwnerQueue : updatedMetadata.AutoRouteToOwnerQueue) : null,
                IsMsTeamsIntegrationEnabled = (teamsChanged || externalChannelsChanged) ? (readbackMetadata != null ? readbackMetadata.IsMSTeamsIntegrationEnabled : (updatedMetadata.IsMSTeamsIntegrationEnabled ?? existingMetadata.IsMSTeamsIntegrationEnabled)) : null,
                IsEnabledForExternalChannels = (teamsChanged || externalChannelsChanged) ? (readbackMetadata != null ? readbackMetadata.IsEnabledForExternalChannels : (updatedMetadata.IsEnabledForExternalChannels ?? existingMetadata.IsEnabledForExternalChannels)) : null,
                IsArchivalEnabled = (archivalChanged || retentionChanged) ? (readbackMetadata != null ? readbackMetadata.IsArchivalEnabled : (updatedMetadata.IsArchivalEnabled ?? existingMetadata.IsArchivalEnabled)) : null,
                IsRetentionEnabled = (archivalChanged || retentionChanged) ? (readbackMetadata != null ? readbackMetadata.IsRetentionEnabled : (updatedMetadata.IsRetentionEnabled ?? existingMetadata.IsRetentionEnabled)) : null,
                ManagedProperties = managedPropsChanged ? TableOptionsHelper.BuildManagedProperties(readbackMetadata ?? updatedMetadata) : null,
                Status = "updated"
            };

            return Success(summary, structured);
        }

        private bool TryValidateEntityColor(out string normalizedColor, out CallToolResult errorResult)
        {
            normalizedColor = null;
            errorResult = null;
            if (!HasEntityColor)
                return true;

            var raw = EntityColor?.Trim();
            if (string.IsNullOrEmpty(raw) || !HexColorRegex.IsMatch(raw))
            {
                var displayVal = EntityColor == null ? "null" : $"'{EntityColor}'";
                errorResult = Error(
                    $"Invalid entity_color {displayVal}. Must be a 6-digit hex color in '#RRGGBB' format (e.g. '#005A9C').",
                    "Pass a 6-digit hex color starting with '#' (e.g. '#005A9C'), preserving leading zeros, or omit entity_color to keep the current value.");
                return false;
            }

            normalizedColor = raw;
            return true;
        }

        private static string FormatNullableBool(bool? value) =>
            value.HasValue ? value.Value.ToString().ToLowerInvariant() : "null";

        private static BooleanManagedProperty ToManagedProperty(bool? value) =>
            value.HasValue ? new BooleanManagedProperty(value.Value) : null;

        private CallToolResult ValidateTableOptions(EntityMetadata options, bool isActivity, EntityMetadata existing = null)
        {
            if (isActivity && options.IsMailMergeEnabled?.Value == true)
                return Error("Custom activity tables cannot enable mail merge.");
            if (isActivity && options.IsAvailableOffline == false)
                return Error("Custom activity tables require offline availability.");

            var oneNoteEnabled = options.IsOneNoteIntegrationEnabled ?? existing?.IsOneNoteIntegrationEnabled;
            var documentManagementEnabled = options.IsDocumentManagementEnabled ?? existing?.IsDocumentManagementEnabled;
            if ((options.IsOneNoteIntegrationEnabled == true || options.IsDocumentManagementEnabled == false) &&
                oneNoteEnabled == true && documentManagementEnabled != true)
                return Error("OneNote integration requires SharePoint document management on the table.",
                    "Enable document management with OneNote, or turn off OneNote before disabling document management.");

            return null;
        }

        private static void ApplyTableOptions(EntityMetadata options, EntityMetadata existing, EntityMetadata target,
            Dictionary<string, UpdateAttributeChange> structuredChanges, List<string> changes = null)
        {
            void RecordChange(string name, string oldValue, string newValue)
            {
                structuredChanges[name] = new UpdateAttributeChange { OldValue = oldValue, NewValue = newValue };
                changes?.Add($"{name}: {oldValue ?? "unknown"} -> {newValue}");
            }

            void ApplyBoolean(string name, bool? previous, bool? requested, Action<bool> write)
            {
                if (requested is not bool value || previous == value)
                    return;

                write(value);
                RecordChange(name, previous?.ToString().ToLowerInvariant(), value.ToString().ToLowerInvariant());
            }

            ApplyBoolean("isAccessTeamsEnabled", existing?.AutoCreateAccessTeams, options.AutoCreateAccessTeams, value => target.AutoCreateAccessTeams = value);
            ApplyBoolean("isDocumentManagementEnabled", existing?.IsDocumentManagementEnabled, options.IsDocumentManagementEnabled, value => target.IsDocumentManagementEnabled = value);
            ApplyBoolean("isOneNoteIntegrationEnabled", existing?.IsOneNoteIntegrationEnabled, options.IsOneNoteIntegrationEnabled, value => target.IsOneNoteIntegrationEnabled = value);
            ApplyBoolean("isMailMergeEnabled", existing?.IsMailMergeEnabled?.Value, options.IsMailMergeEnabled?.Value, value => target.IsMailMergeEnabled = new BooleanManagedProperty(value));
            ApplyBoolean("isCustomHelpEnabled", existing?.EntityHelpUrlEnabled, options.EntityHelpUrlEnabled, value => target.EntityHelpUrlEnabled = value);
            ApplyBoolean("isMobileOfflineEnabled", existing?.IsOfflineInMobileClient?.Value, options.IsOfflineInMobileClient?.Value, value => target.IsOfflineInMobileClient = new BooleanManagedProperty(value));
            ApplyBoolean("isAvailableOffline", existing?.IsAvailableOffline, options.IsAvailableOffline, value => target.IsAvailableOffline = value);
            ApplyBoolean("isVisibleInMobile", existing?.IsVisibleInMobile?.Value, options.IsVisibleInMobile?.Value, value => target.IsVisibleInMobile = new BooleanManagedProperty(value));
            ApplyBoolean("isVisibleInMobileClient", existing?.IsVisibleInMobileClient?.Value, options.IsVisibleInMobileClient?.Value, value => target.IsVisibleInMobileClient = new BooleanManagedProperty(value));
            ApplyBoolean("isReadOnlyInMobileClient", existing?.IsReadOnlyInMobileClient?.Value, options.IsReadOnlyInMobileClient?.Value, value => target.IsReadOnlyInMobileClient = new BooleanManagedProperty(value));
            ApplyBoolean("isRetentionEnabled", existing?.IsRetentionEnabled, options.IsRetentionEnabled, value => target.IsRetentionEnabled = value);
            ApplyBoolean("isInteractionCentricEnabled", existing?.IsInteractionCentricEnabled, options.IsInteractionCentricEnabled, value => target.IsInteractionCentricEnabled = value);
            ApplyBoolean("enforceStateTransitions", existing?.EnforceStateTransitions, options.EnforceStateTransitions, value => StatusTransitionHelper.SetEnforceStateTransitions(target, value));

            if (options.EntityHelpUrl != null && options.EntityHelpUrl != existing?.EntityHelpUrl)
            {
                target.EntityHelpUrl = options.EntityHelpUrl;
                RecordChange("customHelpUrl", existing?.EntityHelpUrl, options.EntityHelpUrl);
            }
        }

        private CallToolResult ValidateTransitionFields(McpPayload fields, string path, params string[] allowed)
        {
            var error = fields.ValidateAllowedKeys(allowed, path);
            if (error != null) return error;
            var duplicate = allowed.FirstOrDefault(fields.HasDuplicateKey);
            return duplicate == null ? null : Error($"Duplicate field '{duplicate}' in {path}.", "Pass each field only once.");
        }

        internal CallToolResult UpdateStatusTransitionsBatch(JsonNode statusTransitionsNode, string solutionName)
        {
            if (statusTransitionsNode is not JsonArray arr || arr.Count == 0)
                return Error(
                    "payload.status_transitions must be a non-empty JSON array of entity transition specifications.",
                    "Example: {\"status_transitions\":[{\"entity_name\":\"ab_invoice\",\"enforce_state_transitions\":true,\"update_options\":[{\"value\":1,\"allowed_transitions\":[2]},{\"value\":2,\"allowed_transitions\":[]}]}]}");

            var solutionUniqueName = "";
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var solResult = SolutionResolverHelper.Resolve(_orgService, solutionName.Trim(), requireUnmanaged: true);
                if (!solResult.IsSuccess)
                    return Error(solResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='solution_components') to find valid solution names.");
                solutionUniqueName = solResult.UniqueName;
            }

            var specs = new List<StatusTransitionEntitySpec>();
            var seenEntities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < arr.Count; i++)
            {
                if (arr[i] is not JsonObject item)
                    return Error($"payload.status_transitions[{i}] must be a JSON object.", "Provide entity_name, optional enforce_state_transitions, and optional update_options.");

                var path = $"payload.status_transitions[{i}]";
                var fields = McpPayload.From(item);
                var fieldError = ValidateTransitionFields(fields, path,
                    "entity_name", "name", "logical_name", "enforce_state_transitions", "update_options");
                if (fieldError != null) return fieldError;

                string rawEntity = null;
                foreach (var selector in new[] { "entity_name", "name", "logical_name" })
                {
                    if (!fields.TryGetNode(selector, out var node)) continue;
                    if (node is not JsonValue value || !value.TryGetValue<string>(out var name) || string.IsNullOrWhiteSpace(name))
                        return Error($"{path}.{selector} must be a non-empty table name.");
                    if (rawEntity != null && !string.Equals(rawEntity, name.Trim(), StringComparison.OrdinalIgnoreCase))
                        return Error($"Conflicting table names in {path}.", "Pass one table name using entity_name.");
                    rawEntity = name.Trim();
                }
                if (rawEntity == null)
                    return Error($"{path}.entity_name is required.", "Provide the table logical or display name for each entry.");

                var resolvedEntity = DisplayNameFirstResolver.ResolveEntity(_orgService, rawEntity, "manage_schema(resource='table')");
                if (!resolvedEntity.IsSuccess)
                    return Error($"payload.status_transitions[{i}]: {resolvedEntity.Error}", "Verify the table name and try again.");

                var logicalName = resolvedEntity.Value.LogicalName;
                if (!seenEntities.Add(logicalName))
                    return Error($"Duplicate table '{logicalName}' in payload.status_transitions.", "List each table only once in payload.status_transitions.");

                bool? requestedEnforce = null;
                if (fields.TryGetNode("enforce_state_transitions", out var enforceNode))
                {
                    if (enforceNode is not JsonValue flag || !flag.TryGetValue<bool>(out var enforce))
                        return Error($"{path}.enforce_state_transitions must be a boolean (true or false).", "Pass true or false.");
                    requestedEnforce = enforce;
                }

                var liveEntity = StatusTransitionSolutionHelper.TryRetrieveEntityMetadata(_orgService, logicalName);
                if (liveEntity == null)
                    return Error($"Could not retrieve EntityMetadata for table '{logicalName}'.", "Verify the table logical name and permissions.");

                var liveStatus = StatusTransitionSolutionHelper.TryRetrieveStatusAttribute(_orgService, logicalName);
                var liveStatusOptions = liveStatus?.OptionSet?.Options?.OfType<StatusOptionMetadata>().ToList()
                    ?? new List<StatusOptionMetadata>();
                var baseLcid = 1033;
                try { baseLcid = McpHelper.GetBaseLanguageCode(_orgService); } catch { }

                Dictionary<int, List<int>> transitionUpdates = null;
                if (fields.TryGetNode("update_options", out var optionsNode))
                {
                    if (optionsNode is not JsonArray optArr)
                        return Error($"payload.status_transitions[{i}].update_options must be a JSON array.", "Each item requires 'value' (or 'label') and 'allowed_transitions' (array of integer values or labels).");

                    transitionUpdates = new Dictionary<int, List<int>>();
                    for (int j = 0; j < optArr.Count; j++)
                    {
                        if (optArr[j] is not JsonObject optObj)
                            return Error($"payload.status_transitions[{i}].update_options[{j}] must be a JSON object.", "Provide {\"value\": 1, \"allowed_transitions\": [2]} or {\"label\": \"Draft\", \"allowed_transitions\": [\"Posted\"]}.");

                        var optionPath = $"{path}.update_options[{j}]";
                        var option = McpPayload.From(optObj);
                        var optionError = ValidateTransitionFields(option, optionPath, "value", "label", "allowed_transitions");
                        if (optionError != null) return optionError;

                        int? source = null;
                        if (option.TryGetNode("value", out var valNode) && valNode != null)
                        {
                            using var valDoc = System.Text.Json.JsonDocument.Parse(valNode.ToJsonString());
                            var (resolvedSrc, srcErr) = StatusTransitionHelper.ResolveStatusOptionReference(
                                liveStatusOptions, valDoc.RootElement, baseLcid, logicalName, $"{optionPath}.value");
                            if (srcErr != null)
                                return Error(srcErr, "Pass an integer statuscode value or an unambiguous status label.");
                            source = resolvedSrc;
                        }
                        if (option.TryGetNode("label", out var labelNode) && labelNode != null)
                        {
                            if (labelNode is not JsonValue label || !label.TryGetValue<string>(out var labelText))
                                return Error($"{optionPath}.label must be a status label string.");
                            var (resolvedSrc, srcErr) = StatusTransitionHelper.ResolveStatusOptionByLabel(
                                liveStatusOptions, labelText, baseLcid, logicalName, $"{optionPath}.label");
                            if (srcErr != null)
                                return Error(srcErr, "Pass an integer statuscode value or an unambiguous status label.");
                            if (source.HasValue && source != resolvedSrc)
                                return Error($"{optionPath}.label and value identify different statuses.", "Pass one source status.");
                            source = resolvedSrc;
                        }
                        if (!source.HasValue)
                            return Error($"{optionPath}.value (or label) is required.", "Provide the integer statuscode value or status label.");

                        var sourceVal = source.Value;
                        if (transitionUpdates.ContainsKey(sourceVal))
                            return Error($"{optionPath} repeats source status {sourceVal}.", "List each source status only once.");

                        if (!option.TryGetNode("allowed_transitions", out var atNode) || atNode is not JsonArray atArr)
                            return Error($"payload.status_transitions[{i}].update_options[{j}].allowed_transitions must be an array of integer values or status labels (use [] for terminal status).", "Provide \"allowed_transitions\": [2] or [\"Posted\"] or [].");

                        var targets = new List<int>();
                        var seenTargets = new HashSet<int>();
                        for (int k = 0; k < atArr.Count; k++)
                        {
                            var t = atArr[k];
                            if (t == null)
                                return Error($"payload.status_transitions[{i}].update_options[{j}].allowed_transitions[{k}] cannot be null.", "All target entries must be integer statuscode values or status labels.");
                            using var tDoc = System.Text.Json.JsonDocument.Parse(t.ToJsonString());
                            var (resolvedTarget, targetErr) = StatusTransitionHelper.ResolveStatusOptionReference(
                                liveStatusOptions, tDoc.RootElement, baseLcid, logicalName, $"payload.status_transitions[{i}].update_options[{j}].allowed_transitions[{k}]");
                            if (targetErr != null)
                                return Error(targetErr, "Pass integer statuscode values or unambiguous status labels in allowed_transitions.");
                            if (seenTargets.Add(resolvedTarget!.Value))
                                targets.Add(resolvedTarget.Value);
                        }

                        transitionUpdates[sourceVal] = targets;
                    }
                }

                if (!requestedEnforce.HasValue && (transitionUpdates == null || transitionUpdates.Count == 0))
                    return Error(
                        $"payload.status_transitions[{i}] ('{logicalName}') specifies neither enforce_state_transitions nor update_options.",
                        "Provide enforce_state_transitions (boolean) and/or update_options with allowed_transitions.");

                var effectiveEnforce = requestedEnforce ?? liveEntity.EnforceStateTransitions ?? false;

                var (valErr, valHint) = StatusTransitionSolutionHelper.ValidateTransitions(
                    logicalName, liveStatus, effectiveEnforce, transitionUpdates);
                if (valErr != null)
                    return Error(valErr, valHint);

                specs.Add(new StatusTransitionEntitySpec
                {
                    EntityMetadata = liveEntity,
                    StatusAttribute = liveStatus,
                    EnforceStateTransitions = effectiveEnforce,
                    RequestedEnforceStateTransitions = requestedEnforce,
                    TransitionUpdates = transitionUpdates
                });
            }

            if (_options.DryRun)
            {
                var dryRunEntities = specs.Select(s => new
                {
                    logicalName = s.EntityMetadata.LogicalName,
                    enforceStateTransitions = s.EnforceStateTransitions,
                    transitionOptionCount = s.TransitionUpdates?.Count ?? 0
                }).ToList();
                return DryRun(
                    $"Would UPDATE status reason transitions for {specs.Count} table(s) via minimal unmanaged solution '{StatusTransitionSolutionHelper.TempSolutionUniqueName}' ({string.Join(", ", specs.Select(s => s.EntityMetadata.LogicalName))}).",
                    new
                    {
                        status = "not_executed",
                        tempSolution = StatusTransitionSolutionHelper.TempSolutionUniqueName,
                        published = false,
                        count = specs.Count,
                        entities = dryRunEntities
                    });
            }

            var batchResult = StatusTransitionSolutionHelper.ApplyAndVerifyBatch(
                _context,
                _orgService,
                specs,
                publishAfterImport: true,
                deleteTempSolution: true);

            var warnings = new List<string>();
            if (!string.IsNullOrWhiteSpace(batchResult.CleanupWarning))
                warnings.Add(batchResult.CleanupWarning);

            if (!string.IsNullOrWhiteSpace(solutionUniqueName))
            {
                foreach (var spec in specs)
                {
                    var assoc = SolutionComponentCreateHelper.AddExistingComponent(
                        _context,
                        _orgService,
                        spec.EntityMetadata.MetadataId.GetValueOrDefault(),
                        TableComponentType,
                        solutionUniqueName,
                        doNotIncludeSubcomponents: true);
                    if (assoc?.AddToSolutionWarning != null)
                        warnings.Add($"Could not add table '{spec.EntityMetadata.LogicalName}' to solution '{assoc.SolutionUniqueName}'. {assoc.AddToSolutionWarning}");
                }
            }

            var entitySummaries = batchResult.Entities.Select(e => new
            {
                logicalName = e.LogicalName,
                previousEnforceStateTransitions = e.PreviousEnforceStateTransitions,
                enforceStateTransitions = e.VerifiedEnforceStateTransitions,
                verifiedTransitions = e.VerifiedTransitions,
                failures = e.Failures.Count > 0 ? e.Failures : null
            }).ToList();

            var structured = new
            {
                status = batchResult.IsSuccess ? "updated" : (batchResult.IsVerificationFailure ? "verification_failed" : "failed"),
                tempSolution = StatusTransitionSolutionHelper.TempSolutionUniqueName,
                tempSolutionDeleted = batchResult.TempSolutionDeleted,
                rolledBackEnforceStateTransitions = batchResult.RolledBackEnforceStateTransitions ? (bool?)true : null,
                solutionName = string.IsNullOrWhiteSpace(solutionUniqueName) ? null : solutionUniqueName,
                published = batchResult.Published,
                count = specs.Count,
                entities = entitySummaries,
                warnings = warnings.Count > 0 ? warnings : null
            };

            if (!batchResult.IsSuccess)
                return Error(batchResult.ErrorMessage, batchResult.ErrorHint, structured);

            var summary = $"Updated status reason transitions for {specs.Count} table(s) via '{StatusTransitionSolutionHelper.TempSolutionUniqueName}' (deleted={(batchResult.TempSolutionDeleted ? "yes" : "no")}, published={(batchResult.Published ? "yes" : "no")}).";
            if (warnings.Count > 0)
                summary += $" {warnings.Count} warning(s).";

            return Success(summary, structured);
        }
    }
}
