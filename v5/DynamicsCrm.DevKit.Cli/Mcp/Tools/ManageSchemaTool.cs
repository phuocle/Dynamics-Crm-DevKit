#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    [McpServerToolType]
    public sealed class ManageSchemaTool(IMcpConnectionResolver connections) : McpToolBase
    {
        private static readonly string[] TopLevelKeys = ["resource", "action", "entity_name", "name", "solution_name", "env"];
        private static readonly string[] TableKeys =
        [
            "display_name", "display_collection_name", "description", "primary_attribute_name",
            "primary_attribute_display_name", "ownership_type", "table_type", "is_quick_create_enabled",
            "is_audit_enabled", "primary_attribute_max_length", "schema_name",
            "primary_attribute_schema_name", "icon_vector_name",
            "is_duplicate_detection_enabled", "is_access_teams_enabled", "is_document_management_enabled",
            "is_onenote_integration_enabled", "is_mail_merge_enabled", "is_custom_help_enabled",
            "custom_help_url", "is_mobile_offline_enabled", "is_available_offline",
            "is_visible_in_mobile", "is_visible_in_mobile_client", "is_read_only_in_mobile_client",
            "is_retention_enabled", "is_interaction_centric_enabled", "enforce_state_transitions", "status_transitions",
            "icon_small_name", "icon_medium_name", "icon_large_name",
            "is_reading_pane_enabled", "is_valid_for_advanced_find", "is_knowledge_management_enabled",
            "auto_route_to_owner_queue", "is_ms_teams_integration_enabled", "is_enabled_for_external_channels",
            "has_email_addresses", "is_archival_enabled", "managed_properties",
            "activity_type_mask", "entity_color",
            "data_provider_id", "data_source_id", "external_name", "external_collection_name",
            "primary_id_external_name", "primary_attribute_external_name", "publish"
        ];

        private static readonly string[] ColumnKeys =
        [
            "attribute_type", "display_name", "description", "required_level",
            "max_length", "min_value", "max_value", "precision", "format", "behavior",
            "precision_source", "options", "global_optionset_name", "lookup_target",
            "lookup_relationship_name", "true_label", "false_label", "add_options",
            "update_options", "delete_options", "is_audit_enabled", "is_valid_for_advanced_find",
            "is_secured", "is_sortable", "is_global_filter_enabled", "default_value", "schema_name",
            "can_store_full_image", "is_primary_image", "auto_number_format",
            "clear_auto_number", "auto_number_seed", "formula_expression",
            "calculated_definition", "rollup_definition", "cascade_preset", "cascade_assign",
            "cascade_delete", "cascade_merge", "cascade_reparent",
            "cascade_share", "cascade_unshare", "enforce_state_transitions", "external_name",
            "visualization", "ime_mode", "true_color", "false_color", "true_description", "false_description",
            "source_type", "prompt_definition", "publish", "items", "continue_on_error"
        ];

        private static readonly string[] RelationshipKeys =
        [
            "referenced_entity", "referencing_entity", "entity1", "entity2",
            "intersect_entity_name", "attribute_name", "cascade_preset", "cascade_assign",
            "cascade_delete", "cascade_merge", "cascade_reparent", "cascade_share",
            "cascade_unshare", "cascade_rollup_view", "cascade_archive",
            "menu_behavior", "menu_group", "menu_order", "menu_label", "menu_label_lcid",
            "entity1_menu", "entity2_menu", "menu_side", "backup_path",
            "lookup_display_name", "is_hierarchical", "publish"
        ];

        private static readonly string[] ChoiceKeys =
        [
            "display_name", "filter", "description", "options",
            "add_options", "update_options", "remove_options", "option_colors", "option_descriptions", "backup_path", "publish"
        ];

        private static readonly string[] ChoiceDeleteKeys = ["publish"];

        private static readonly string[] ChoiceUndoKeys = ["backup_path", "publish"];
        private static readonly string[] ColumnUndoKeys = ["backup_path", "publish"];

        private static readonly string[] TableDeleteKeys = [];

        private static readonly string[] ColumnDeleteKeys = ["publish"];

        private static readonly string[] KeyPayloadKeys =
        [
            "display_name", "schema_name", "key_attributes", "backup_path",
            "lcid", "wait_for_index", "timeout_seconds", "poll_interval_ms"
        ];

        [McpServerTool(
            Name = "manage_schema",
            Title = "Manage Dataverse tables, columns, relationships, alternate keys, and global choices",
            ReadOnly = false,
            Idempotent = false,
            Destructive = true,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Dataverse tables, columns (lookup, choice, autonumber, Power Fx/calculated/rollup), relationships, attribute_map, alternate keys and global choices.\n" +
            "- table: upsert (default) | create | update | delete (two-factor MCP Elicitation) | enable_capabilities (one-way) | virtual_events\n" +
            "- column: upsert (default) | create | update | delete | undo | reorder | update_external_values | update_state_labels | validate_formula | check_rollup_limits | inspect_prompt\n" +
            "- relationship: create_1n | create_nn | update | delete | undo | add_target | remove_target\n" +
            "- attribute_map: list (default) | detail | create | delete (entitymap/attributemap column mappings)\n" +
            "- key: list (default) | detail | create | delete | undo | reactivate (optional lcid and wait_for_index)\n" +
            "- choice: list | detail | create | update | delete | undo | reorder | update_external_values | update_option_descriptions\n" +
            "- team_template: list (default) | detail | create | update | delete (access team templates by entity)\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://schema_tools_guide | sections: table, table_options; table_virtual_events, table_delete; column; column_formula; column_status; column_autonumber; relationship, attribute_map, key, choice\n" +
            "Inspect: inspect_metadata(resource='tables'). Publish: manage_admin(resource='publish').")]
        public async Task<CallToolResult> InvokeAsync(
            McpServer? server = null,
            string? resource = null,
            string? action = null,
            [Description("Display/logical name for column, key, virtual_events (or name for events)")] string? entity_name = null,
            [Description("Target logical name, relationship name or global optionset_name")] string? name = null,
            [Description("Unmanaged display/unique name for creates and label-only choice adds")] string? solution_name = null,
            JsonObject? payload = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Error("resource is required.", "Valid values: 'table', 'column', 'relationship', 'attribute_map', 'key', 'choice', 'team_template'.");

            var normalizedResource = resource.Trim().ToLowerInvariant();
            if (normalizedResource is not ("table" or "column" or "relationship" or "attribute_map" or "key" or "choice" or "team_template"))
                return Error($"Invalid resource '{resource.Trim()}'.", "Valid values: 'table', 'column', 'relationship', 'attribute_map', 'key', 'choice', 'team_template'.");

            var normalizedAction = action?.Trim().ToLowerInvariant() ?? "";
            var p = McpPayload.From(payload);
            var allowedKeys = normalizedResource switch
            {
                "table" when normalizedAction == "enable_capabilities" => TableCapabilitiesOperation.AllowedKeys,
                "table" when normalizedAction == "virtual_events" => VirtualTableEventsOperation.AllowedKeys,
                "table" when normalizedAction == "delete" => TableDeleteKeys,
                "table" => TableKeys,
                "column" when normalizedAction == "delete" => ColumnDeleteKeys,
                "column" when normalizedAction == "undo" => ColumnUndoKeys,
                "column" when normalizedAction == "update_state_labels" => ChoiceExtendedOperations.UpdateStateLabelsAllowedKeys,
                "column" when normalizedAction == "update_external_values" => ChoiceExtendedOperations.UpdateExternalValuesAllowedKeys,
                "column" when normalizedAction == "reorder" => ChoiceExtendedOperations.ReorderAllowedKeys,
                "column" when normalizedAction == "validate_formula" => FormulaValidationOperations.ValidateFormulaAllowedKeys,
                "column" when normalizedAction == "check_rollup_limits" => RollupLimitsOperations.AllowedKeys,
                "column" when normalizedAction == "inspect_prompt" => PromptColumnOperations.InspectPromptAllowedKeys,
                "column" when normalizedAction is "create_prompt" or "update_prompt" => PromptColumnOperations.PromptMutationAllowedKeys,
                "column" => ColumnKeys,
                "relationship" => RelationshipKeys,
                "attribute_map" => AttributeMapOperations.AllowedKeys,
                "team_template" => TeamTemplateOperations.AllowedKeys,
                "key" => KeyPayloadKeys,
                "choice" when normalizedAction == "delete" => ChoiceDeleteKeys,
                "choice" when normalizedAction == "undo" => ChoiceUndoKeys,
                "choice" when normalizedAction == "update_external_values" => ChoiceExtendedOperations.UpdateExternalValuesAllowedKeys,
                "choice" when normalizedAction == "reorder" => ChoiceExtendedOperations.ReorderAllowedKeys,
                "choice" when normalizedAction == "update_option_descriptions" => ChoiceExtendedOperations.UpdateOptionDescriptionsAllowedKeys,
                _ => ChoiceKeys
            };
            var keyError = p.ValidateAllowedKeys(allowedKeys, $"manage_schema({normalizedResource})", "docs://schema_tools_guide", TopLevelKeys);
            if (keyError != null)
                return keyError;

            if (normalizedResource == "column" && p.HasKey("items"))
            {
                var batchErr = ColumnBatchOperations.ValidateBatchEnvelope(
                    normalizedAction,
                    name,
                    p,
                    out var batchItems,
                    out var batchPublish,
                    out var continueOnError);
                if (batchErr != null)
                    return batchErr;

                return await McpToolInvocation.InvokeAsync(connections, env, conn =>
                    ColumnBatchOperations.RunAsync(
                        conn,
                        connections,
                        normalizedAction,
                        entity_name,
                        solution_name,
                        batchItems!,
                        batchPublish,
                        continueOnError,
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                        InteractiveConfirmation.FormHandler(server),
                        cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            string? visualization = null;
            if (normalizedResource == "column" && p.HasKey("visualization"))
            {
                visualization = ColumnVisualization.Parse(p.GetNullableString("visualization"));
                if (visualization == null || p.HasDuplicateKey("visualization"))
                    return Error("Invalid payload.visualization.",
                        $"Pass one of {string.Join(", ", ColumnVisualization.Names)}. Omit visualization to keep the current setting.");
            }

            // Route by key presence so even a null or malformed batch cannot fall through to table creation.
            var hasStatusTransitions = p.TryGetNode("status_transitions", out var statusTransitionsNode);
            if (normalizedResource == "table" && hasStatusTransitions)
            {
                if (normalizedAction == "create")
                    return Error(
                        "payload.status_transitions cannot be used with action='create'.",
                        "Omit status_transitions to create a table. Use action='update' for transitions on existing tables.");
                if (p.HasDuplicateKey("status_transitions"))
                    return Error("Duplicate payload key 'status_transitions'.",
                        "Pass the batch once using payload.status_transitions.");
            }

            if (normalizedResource == "table")
            {
                foreach (var key in allowedKeys)
                    if (p.HasDuplicateKey(key))
                        return Error($"Duplicate payload key '{key}'.", $"Pass payload.{key} only once.");
            }

            bool publish;
            try
            {
                publish = p.GetBool("publish", true);
            }
            catch (ArgumentException ex)
            {
                return Error(ex.Message, "payload.publish must be a boolean (true or false).");
            }

            using var publishScope = publish ? null : PublishHelper.SuppressPublish();

            if (normalizedResource == "table" && normalizedAction == "virtual_events")
            {
                var tableName = !string.IsNullOrWhiteSpace(entity_name) ? entity_name : name;
                return await McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                    VirtualTableEventsOperation.Run(conn, tableName, solution_name, p, cancellationToken)), cancellationToken).ConfigureAwait(false);
            }

            if (normalizedResource == "table" && normalizedAction == "enable_capabilities")
            {
                return await McpToolInvocation.InvokeAsync(connections, env, conn => TableCapabilitiesOperation.RunAsync(
                    conn, entity_name, solution_name, p, InteractiveConfirmation.FormHandler(server), cancellationToken, name), cancellationToken).ConfigureAwait(false);
            }

            if (normalizedResource == "table" && normalizedAction == "delete")
            {
                return await McpToolInvocation.InvokeAsync(connections, env, conn => TableDeleteOperation.RunAsync(
                    conn, entity_name, name, p, InteractiveConfirmation.FormHandler(server), cancellationToken,
                    () => WorkspaceFolderHelper.GetAsync(server, cancellationToken)), cancellationToken).ConfigureAwait(false);
            }

            if (normalizedResource == "column" && normalizedAction == "delete")
            {
                return await McpToolInvocation.InvokeAsync(connections, env, conn => ColumnDeleteOperation.RunAsync(
                    conn, entity_name, name, p, InteractiveConfirmation.FormHandler(server), cancellationToken,
                    () => WorkspaceFolderHelper.GetAsync(server, cancellationToken)), cancellationToken).ConfigureAwait(false);
            }

            if (normalizedResource == "column" && normalizedAction == "undo")
            {
                return await McpToolInvocation.InvokeAsync(connections, env, async conn =>
                {
                    var worker = new ManageColumnTool(conn.OrgService, conn.Options, conn.Context, conn.WebApi, connections)
                    {
                        _envFolder = conn.EnvFolderName,
                        _environmentHost = conn.EnvironmentHost,
                        _workspaceFolder = await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false),
                        AskUser = InteractiveConfirmation.FormHandler(server)
                    };
                    return worker.HandleUndo(p.GetString("backup_path"), solution_name ?? "");
                }, cancellationToken).ConfigureAwait(false);
            }

            if (normalizedResource == "attribute_map")
            {
                return await McpToolInvocation.InvokeAsync(connections, env, conn =>
                    AttributeMapOperations.RunAsync(conn, normalizedAction, entity_name, name, solution_name, p,
                        InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            if (normalizedResource == "column" && normalizedAction == "update_state_labels")
            {
                return await McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                    ChoiceExtendedOperations.RunUpdateStateLabels(conn, entity_name, name, solution_name, p, cancellationToken)), cancellationToken).ConfigureAwait(false);
            }

            if (normalizedResource is "choice" or "column" && normalizedAction == "update_external_values")
            {
                return await McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                    ChoiceExtendedOperations.RunUpdateExternalValues(conn, normalizedResource, entity_name, name, solution_name, p, cancellationToken)), cancellationToken).ConfigureAwait(false);
            }

            if (normalizedResource is "choice" or "column" && normalizedAction == "reorder")
            {
                return await McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                    ChoiceExtendedOperations.RunReorder(conn, normalizedResource, entity_name, name, solution_name, p, cancellationToken)), cancellationToken).ConfigureAwait(false);
            }

            if (normalizedResource == "choice" && normalizedAction == "update_option_descriptions")
            {
                return await McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                    ChoiceExtendedOperations.RunUpdateOptionDescriptions(conn, name, solution_name, p, cancellationToken)), cancellationToken).ConfigureAwait(false);
            }

            if (normalizedResource == "column" && normalizedAction == "validate_formula")
            {
                return await McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                    FormulaValidationOperations.RunValidateFormula(conn, entity_name, p, cancellationToken)), cancellationToken).ConfigureAwait(false);
            }

            if (normalizedResource == "column" && normalizedAction == "check_rollup_limits")
            {
                var tableName = !string.IsNullOrWhiteSpace(entity_name) ? entity_name : name;
                return await McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                    RollupLimitsOperations.Run(conn, tableName, cancellationToken)), cancellationToken).ConfigureAwait(false);
            }

            if (normalizedResource == "column" && normalizedAction == "inspect_prompt")
            {
                return await McpToolInvocation.InvokeAsync(connections, env, conn =>
                    PromptColumnOperations.InspectPromptAsync(conn, entity_name, name, cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            if (normalizedResource == "column" && PromptColumnOperations.IsPromptMutationRequest(normalizedAction, p))
            {
                return PromptColumnOperations.BlockPromptMutation(normalizedAction, entity_name, name);
            }

            if (normalizedResource == "team_template")
            {
                return await McpToolInvocation.InvokeAsync(connections, env, conn =>
                    TeamTemplateOperations.RunAsync(conn, normalizedAction, entity_name, name, p,
                        InteractiveConfirmation.FormHandler(server), cancellationToken, solution_name), cancellationToken).ConfigureAwait(false);
            }

            if (normalizedResource == "key")
            {
                return await McpToolInvocation.InvokeAsync(connections, env, conn =>
                    ManageEntityKeyTool.RunAsync(conn, normalizedAction, entity_name, name, solution_name, p, cancellationToken,
                        InteractiveConfirmation.FormHandler(server),
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken)), cancellationToken).ConfigureAwait(false);
            }

            if (normalizedResource is "table" or "column" &&
                !string.IsNullOrEmpty(normalizedAction) &&
                normalizedAction is not ("upsert" or "create" or "update"))
            {
                return Error(
                    $"Invalid action '{action?.Trim()}' for resource '{normalizedResource}'.",
                    normalizedResource == "table"
                        ? "Valid values: 'upsert' (default), 'create', 'update', 'delete', 'enable_capabilities', or 'virtual_events'."
                        : "Valid values: 'upsert' (default), 'create', 'update', 'delete', or 'undo'.");
            }

            return await McpToolInvocation.InvokeAsync(connections, env, async conn =>
            {
                try
                {
                    switch (normalizedResource)
                    {
                        case "table":
                        {
                            if (hasStatusTransitions)
                            {
                                return new ManageTableTool(conn.OrgService, conn.Options, conn.Context) { RequestedAction = normalizedAction }
                                    .UpdateStatusTransitionsBatch(statusTransitionsNode, solution_name ?? "");
                            }

                            var logicalName = !string.IsNullOrWhiteSpace(name) ? name : (entity_name ?? "");
                            p.TryGetNode("managed_properties", out var managedPropertiesNode);

                            return await new ManageTableTool(conn.OrgService, conn.Options, conn.Context)
                            {
                                Connection = conn,
                                AskUser = InteractiveConfirmation.FormHandler(server),
                                CancellationToken = cancellationToken,
                                RequestedAction = normalizedAction,
                                DataProviderId = p.GetString("data_provider_id"),
                                DataSourceId = p.GetString("data_source_id"),
                                ExternalName = p.GetString("external_name"),
                                ExternalCollectionName = p.GetString("external_collection_name"),
                                PrimaryIdExternalName = p.GetString("primary_id_external_name"),
                                PrimaryAttributeExternalName = p.GetString("primary_attribute_external_name"),
                                IconSmallName = p.GetNullableString("icon_small_name"),
                                IconMediumName = p.GetNullableString("icon_medium_name"),
                                IconLargeName = p.GetNullableString("icon_large_name"),
                                IsReadingPaneEnabled = p.GetNullableBool("is_reading_pane_enabled"),
                                IsValidForAdvancedFind = p.GetNullableBool("is_valid_for_advanced_find"),
                                IsKnowledgeManagementEnabled = p.GetNullableBool("is_knowledge_management_enabled"),
                                AutoRouteToOwnerQueue = p.GetNullableBool("auto_route_to_owner_queue"),
                                IsMsTeamsIntegrationEnabled = p.GetNullableBool("is_ms_teams_integration_enabled"),
                                IsEnabledForExternalChannels = p.GetNullableBool("is_enabled_for_external_channels"),
                                HasEmailAddresses = p.GetNullableBool("has_email_addresses"),
                                IsArchivalEnabled = p.GetNullableBool("is_archival_enabled"),
                                ManagedPropertiesNode = managedPropertiesNode,
                                ActivityTypeMask = p.HasKey("activity_type_mask") ? p.GetInt("activity_type_mask", -1) : null,
                                HasEntityColor = p.HasKey("entity_color"),
                                EntityColor = p.GetNullableString("entity_color")
                            }.ManageTableAsync(
                                p.GetString("display_name"),
                                p.GetString("display_collection_name"),
                                solution_name ?? "",
                                p.GetString("description"),
                                p.GetString("primary_attribute_name"),
                                p.GetString("primary_attribute_display_name"),
                                p.GetString("ownership_type"),
                                p.GetString("table_type"),
                                p.GetNullableBool("is_quick_create_enabled"),
                                p.GetNullableBool("is_audit_enabled"),
                                null,
                                p.GetInt("primary_attribute_max_length", 100),
                                p.GetString("schema_name"),
                                logicalName,
                                p.GetString("primary_attribute_schema_name"),
                                p.GetString("icon_vector_name"),
                                p.GetNullableBool("is_duplicate_detection_enabled"),
                                p.GetNullableBool("is_access_teams_enabled"),
                                p.GetNullableBool("is_document_management_enabled"),
                                p.GetNullableBool("is_onenote_integration_enabled"),
                                p.GetNullableBool("is_mail_merge_enabled"),
                                p.GetNullableBool("is_custom_help_enabled"),
                                p.GetNullableString("custom_help_url"),
                                p.GetNullableBool("is_mobile_offline_enabled"),
                                p.GetNullableBool("is_available_offline"),
                                p.GetNullableBool("is_visible_in_mobile"),
                                p.GetNullableBool("is_visible_in_mobile_client"),
                                p.GetNullableBool("is_read_only_in_mobile_client"),
                                p.GetNullableBool("is_retention_enabled"),
                                p.GetNullableBool("enforce_state_transitions"),
                                p.GetNullableBool("is_interaction_centric_enabled"),
                                alternateSelector: entity_name).ConfigureAwait(false);
                        }

                        case "column":
                        {
                            var logicalName = name ?? "";
                            p.TryGetNode("calculated_definition", out var calculatedDefinitionNode);
                            p.TryGetNode("rollup_definition", out var rollupDefinitionNode);
                            var worker = new ManageColumnTool(conn.OrgService, conn.Options, conn.Context, conn.WebApi, connections)
                            {
                                _envFolder = conn.EnvFolderName,
                                _environmentHost = conn.EnvironmentHost,
                                _workspaceFolder = await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false),
                                AskUser = InteractiveConfirmation.FormHandler(server),
                                RequestedAction = normalizedAction,
                                CalculatedDefinitionNode = calculatedDefinitionNode,
                                RollupDefinitionNode = rollupDefinitionNode,
                                CascadePreset = p.GetString("cascade_preset"),
                                CascadeAssign = p.GetString("cascade_assign"),
                                CascadeDelete = p.GetString("cascade_delete"),
                                CascadeMerge = p.GetString("cascade_merge"),
                                CascadeReparent = p.GetString("cascade_reparent"),
                                CascadeShare = p.GetString("cascade_share"),
                                CascadeUnshare = p.GetString("cascade_unshare"),
                                EnforceStateTransitions = p.GetNullableBool("enforce_state_transitions"),
                                ExternalName = p.GetString("external_name"),
                                Visualization = visualization,
                                ImeModeValue = p.GetString("ime_mode"),
                                TrueColor = p.GetString("true_color"),
                                FalseColor = p.GetString("false_color"),
                                TrueDescription = p.GetString("true_description"),
                                FalseDescription = p.GetString("false_description"),
                                RawMinValue = p.TryGetNode("min_value", out var minNode) ? minNode?.ToString() ?? "" : "",
                                RawMaxValue = p.TryGetNode("max_value", out var maxNode) ? maxNode?.ToString() ?? "" : ""
                            };
                            return await worker.manage_column_async(
                                entity_name ?? "",
                                logicalName,
                                p.GetString("attribute_type"),
                                p.GetString("display_name"),
                                solution_name ?? "",
                                p.GetString("description"),
                                p.GetString("required_level"),
                                p.GetInt("max_length", 0),
                                p.GetNullableDouble("min_value"),
                                p.GetNullableDouble("max_value"),
                                p.GetInt("precision", -1),
                                p.GetString("format"),
                                p.GetString("behavior"),
                                p.GetInt("precision_source", -1),
                                p.GetJsonString("options"),
                                p.GetString("global_optionset_name"),
                                p.GetString("lookup_target"),
                                p.GetString("lookup_relationship_name"),
                                p.GetString("true_label"),
                                p.GetString("false_label"),
                                p.GetJsonString("add_options"),
                                p.GetJsonString("update_options"),
                                p.GetJsonString("delete_options"),
                                p.GetNullableBool("is_audit_enabled"),
                                p.GetNullableBool("is_valid_for_advanced_find"),
                                p.GetNullableBool("is_secured"),
                                p.GetNullableBool("is_sortable"),
                                p.GetString("default_value"),
                                p.GetString("schema_name"),
                                p.GetNullableBool("can_store_full_image"),
                                p.GetString("auto_number_format"),
                                p.GetNullableBool("clear_auto_number"),
                                p.GetNullableLong("auto_number_seed"),
                                null,
                                p.GetNullableString("formula_expression"),
                                p.GetNullableBool("is_primary_image"),
                                cancellationToken,
                                p.GetNullableBool("is_global_filter_enabled")).ConfigureAwait(false);
                        }

                        case "relationship":
                        {
                            var relationshipName = name ?? "";
                            var relWorker = new ManageRelationshipTool(conn.OrgService, conn.Options, conn.Context)
                            {
                                AskUser = InteractiveConfirmation.FormHandler(server),
                                EnvironmentLabel = conn.EnvFolderName,
                                EnvironmentHost = conn.EnvironmentHost
                            };
                            if (normalizedAction is "delete" or "remove_target" or "undo")
                                relWorker.WorkspaceFolder = await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false);
                            return await relWorker.manage_relationship_async(
                                action ?? "",
                                relationshipName,
                                p.GetString("referenced_entity"),
                                p.GetString("referencing_entity"),
                                p.GetString("entity1"),
                                p.GetString("entity2"),
                                p.GetString("intersect_entity_name"),
                                entity_name ?? "",
                                p.GetString("attribute_name"),
                                p.GetString("cascade_preset"),
                                p.GetString("cascade_assign"),
                                p.GetString("cascade_delete"),
                                p.GetString("cascade_merge"),
                                p.GetString("cascade_reparent"),
                                p.GetString("cascade_share"),
                                p.GetString("cascade_unshare"),
                                p.GetString("menu_behavior"),
                                p.GetString("menu_group"),
                                p.GetInt("menu_order", 10000),
                                p.GetString("lookup_display_name"),
                                solution_name ?? "",
                                p.GetNullableBool("is_hierarchical"),
                                cancellationToken,
                                cascade_rollup_view: p.GetString("cascade_rollup_view"),
                                cascade_archive: p.GetString("cascade_archive"),
                                menu_label: p.GetString("menu_label"),
                                menu_label_lcid: p.HasKey("menu_label_lcid") ? p.GetInt("menu_label_lcid", 1033) : null,
                                entity1_menu: p.GetJsonString("entity1_menu"),
                                entity2_menu: p.GetJsonString("entity2_menu"),
                                menu_side: p.GetString("menu_side"),
                                backup_path: p.GetString("backup_path")).ConfigureAwait(false);
                        }

                        default:
                        {
                            var optionsetName = name ?? "";
                            var choiceWorker = new ManageChoiceTool(conn.OrgService, conn.Options, conn.Context)
                            {
                                AskUser = InteractiveConfirmation.FormHandler(server),
                                EnvironmentLabel = conn.EnvFolderName,
                                EnvironmentHost = conn.EnvironmentHost
                            };
                            if (normalizedAction is "delete" or "undo" || (normalizedAction == "update" && p.HasKey("remove_options")))
                                choiceWorker.WorkspaceFolder = await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false);
                            return await choiceWorker.manage_choice_async(
                                action ?? "",
                                optionsetName,
                                p.GetString("display_name"),
                                p.GetString("filter"),
                                p.GetString("description"),
                                p.GetJsonString("options"),
                                p.GetJsonString("add_options"),
                                p.GetJsonString("update_options"),
                                p.GetJsonString("remove_options"),
                                solution_name ?? "",
                                p.GetJsonString("option_colors"),
                                cancellationToken,
                                backup_path: p.GetString("backup_path"),
                                option_descriptions: p.GetJsonString("option_descriptions")).ConfigureAwait(false);
                        }
                    }
                }
                catch (ArgumentException ex)
                {
                    return Error(ex.Message, "Check payload types and retry. See the tool description for optional docs://schema_tools_guide sections.");
                }
            }, cancellationToken).ConfigureAwait(false);
        }
    }
}
