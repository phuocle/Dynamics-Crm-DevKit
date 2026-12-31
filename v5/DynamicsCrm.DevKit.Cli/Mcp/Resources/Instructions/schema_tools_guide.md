# Schema Tools Guide

Reference for `manage_schema(resource='table')`, `column`, `relationship`, `attribute_map`, `key`, `choice`, and `team_template`. Delete supports unmanaged custom tables, columns, relationships, attribute maps, keys, choices, and team templates.

## `dependencies` — inspect_metadata(resource='dependencies')

Use `options.component_type` (positive integer) and `options.object_id` (the component object's GUID from `solution_components`, not the solution component row ID). Note: `inspect_metadata(resource='solution_components')` supports `options.include_layer_delta` and `options.output_path`, and automatically spills responses over 128 KB to `options.output_path` or `.devkit/{envId}/metadata/` (`truncated`, `savedToFile`). Set `options.mode` to `for_delete` (default) for dependencies that can block deletion, `dependent` for direct consumers, or `required` for direct prerequisites.

```json
{"resource":"dependencies","options":{"component_type":61,"object_id":"11111111-1111-1111-1111-111111111111","mode":"for_delete"}}
```

Each returned dependency includes its `dependent` and `required` endpoints, with object ID, component type and any parent or base solution ID supplied by Dataverse. An empty list means no dependencies were returned for the selected mode. The tool only inspects dependencies.

## `component_layers` — inspect_metadata(resource='component_layers')

```json
{"resource":"component_layers","options":{"component_type":1,"object_id":"11111111-1111-1111-1111-111111111111"}}
```

Use the integer `typeId` and component `objectId` from `solution_components` as `options.component_type` and `options.object_id`. For a table, its object ID is the table metadata GUID (`metadataId`, also returned alongside `entitySetName` in `inspect_metadata(resource='tables', name='...')` detail). Each layer has its Dataverse `order`, `solutionName` and `isActiveLayer`. Layers appear from highest order to lowest, with missing orders last. `isActiveLayer` identifies the unmanaged layer named `Active`. `hasActiveLayer` summarizes whether it appears anywhere in the stack. Pass opt-in `options.include_changes=true` and/or `options.include_component_json=true` (optional `options.max_json_chars`, default 8000) to inspect `msdyn_changes` and `msdyn_componentjson` per layer read-only without calling `remove_active_layer` (distinguishes `missing`, `empty`, `valid`, `malformed`, and `truncated`, and redacts sensitive fields).

To inspect virtual table providers and data sources read-only (never exposes connection strings or secrets), use `inspect_metadata(resource='virtual_providers')` with `options.action='list_providers'` (default), `'list_sources'`, or `'detail'`, plus optional `options.provider_id`, `options.data_source_id`, `options.include_sources`, `options.include_virtual_tables`, and `max_records`. It separates `providerId`, `dataSourceTableLogicalName`/`dataSourceTableMetadataId`, `dataSourceRecordId`, and registered `pluginHandlers`.

## `table` — manage_schema(resource='table')

For optional flags and `enable_capabilities` see `table_options`. Use `table_virtual_events` for external events and `table_delete` for deletion checks. For `status_transitions` use `update` on existing tables, never `create`. See `column_status`.

To read the current environment-specific AutoNumber seed of a string AutoNumber column (read-only `GetAutoNumberSeed`, never calls `SetAutoNumberSeed`):
```json
{"resource":"tables","name":"account","options":{"action":"get_auto_number_seed","attribute_name":"new_code"}}
```
Pass only `name` and `options.attribute_name` (do not combine with list/detail parameters such as `filter`, `detail_level`, `max_records`, `custom_only`, `names`, `table_type`, `include_intersect`). The returned seed is environment-specific and does not guarantee the next generated value under concurrent writes.

### Three-Field Name Model
- `payload.display_name` and `payload.display_collection_name` are human labels, required on create and mutable on update.
- Top-level `name` (fallback `entity_name`) selects the table by logical name. On create, omit it or use the lowercase schema name.
- `payload.schema_name` overrides the PascalCase schema name on create only. Otherwise DataverseNamer derives it from the label. Top-level `solution_name` is required on create and supplies the publisher prefix.

### Create Mode

`create` fails if the table already exists. `update` fails if the table does not exist. `upsert` (default) updates an existing table or creates a new one when all required creation fields are supplied.

```json
{"resource":"table","action":"create","solution_name":"MySolution",
 "payload":{"display_name":"Ticket","display_collection_name":"Tickets","schema_name":"prefix_Ticket","table_type":"Standard"}}
```

- With all create inputs, only an exact logical name matches (case-insensitive). An explicit match rejects `create` and selects update for `update` or `upsert`.
- Without `name` or `entity_name`, a derived name collision fails even for `upsert` or omitted `action`. Pass the existing table's logical name to update it.
- Auto-creates the primary name column. Standard and elastic tables default to `Name`. Activity tables use `Subject`. Creating an Activity table (including via `upsert`) also enables fixed Notes, Feedback, Connections and Queues. Live creation follows the MCP Elicitation policy (`confirmCreateActivityTable=true`).
- `is_duplicate_detection_enabled` maps to the table's `IsDuplicateDetectionEnabled` property and defaults to `false`.
- `activity_type_mask` (`0` hidden, `1` shown in activity menu — default `1`) is create-only for custom Activity tables and rejected on non-Activity tables or `update`.
- `entity_color` (`#RRGGBB` hex, case-insensitive, preserving leading zeros such as `#005A9C`) is supported on `create` and `update`; omit to preserve existing color.
- Elastic row properties (`ttlinseconds`, `partitionid` / `partition_id`) belong to `manage_data(resource='record')` (`create`/`read`/`delete`; `partitionid` cannot be changed on `update`), not `manage_schema(resource='table')`.
- `is_audit_enabled` can be set on create; to change auditing on an existing table, use `manage_admin(resource='audit', action='set_table')`.
- To enable or disable Dataverse Search on a table, use `manage_admin(resource='search_index', action='set_table')`.

### Create-Only Properties (Immutable After Creation)
| Property | Default | Notes |
|----------|---------|-------|
| ownership_type | 'User' | 'User' (supports sharing/assigning) or 'Organization' (no row-level security; required/default for Virtual tables) |
| table_type | 'Standard' | 'Standard', 'Elastic' (Cosmos DB, limited charting), 'Activity' (custom activity table), or 'Virtual' (external data provider table) |
| data_provider_id | none | Virtual tables: required EntityDataProvider GUID (`EntityMetadata.DataProviderId`). Mutable on update. |
| data_source_id | none | Virtual tables: optional EntityDataSource GUID (`EntityMetadata.DataSourceId`). Mutable on update. |
| external_name | none | Virtual tables: required external entity/type name (`EntityMetadata.ExternalName`). Mutable on update. |
| external_collection_name | none | Virtual tables: required external collection/set name (`EntityMetadata.ExternalCollectionName`). Mutable on update. |
| primary_id_external_name | none | Virtual tables (create only): sets `ExternalName` on the auto-created primary key `<logicalname>id` column. |
| primary_attribute_external_name | none | Virtual tables (create only): sets `ExternalName` on the primary name column. |
| primary_attribute_name | auto-derived | From display_name |
| primary_attribute_display_name | 'Name' | Display name of primary field |
| primary_attribute_schema_name | auto-derived | String with the solution publisher prefix. |
| primary_attribute_max_length | 100 | Integer, 1–850. |

Use `table_type="Activity"` to create a custom activity table. It uses `User` ownership and the `Subject` primary column. Dataverse requires offline availability and a Notes relationship for a new activity table. Creation leaves the separate Activities relationship disabled and keeps mail merge disabled.

Use `table_type="Virtual"` to create a Virtual Table backed by an external data provider. Virtual tables enforce `Organization` ownership (rejecting `User`), require `data_provider_id`, `external_name`, and `external_collection_name` (with optional `data_source_id`, `primary_id_external_name`, and `primary_attribute_external_name`), and disable unsupported flags (`HasActivities=false`, `HasNotes=false`, `IsAuditEnabled=false`, `IsDuplicateDetectionEnabled=false`). On `update`, `external_name`, `external_collection_name`, `data_provider_id`, and `data_source_id` can be updated on existing Virtual tables:

```json
{"resource":"table","action":"create","solution_name":"MySolution",
 "payload":{"display_name":"External Order","display_collection_name":"External Orders","table_type":"Virtual",
  "data_provider_id":"11111111-1111-1111-1111-111111111111","data_source_id":"22222222-2222-2222-2222-222222222222",
  "external_name":"Order","external_collection_name":"Orders",
  "primary_id_external_name":"OrderId","primary_attribute_external_name":"OrderNumber"}}
```

### Update Mode
```json
{"resource":"table","action":"update","name":"prefix_ticket",
 "payload":{"description":"Support tickets","is_quick_create_enabled":true}}
```

- Pass the table logical name as top-level `name` (fallback `entity_name`).
- An exact logical name takes precedence. If a required create input is absent, lookup can fall back to a display name or partial match. Ambiguous matches require an exact logical name.
- Only provided params are updated; omitted ones keep current values
- Set `is_duplicate_detection_enabled` to `true` or `false` to toggle Duplicate Detection. Omit it or pass `null` to keep the current value.
- To change auditing on an existing table, use `manage_admin(resource='audit', action='set_table')`. To toggle Dataverse Search, use `manage_admin(resource='search_index', action='set_table')`.
- Set `icon_vector_name` to the name of an existing SVG web resource, such as `ab_/images/svg/ab_bank.svg`. Omit it or pass an empty string to keep the current icon.
- Pass `solution_name` to associate the update with an unmanaged solution. The tool publishes the table after applying changes.
- Omit create-only inputs on update. The tool can warn about explicit inputs that it ignores.

## `table_options` — Table options and irreversible capabilities

Use `resource='table'`. See `table` for create and update selectors. Use `enable_capabilities` for one-way changes.

Optional booleans accept `true` or `false`. On update, omit an option or pass `null` to preserve its current value. Omitted settings on create use Dataverse defaults, subject to the requirements of the selected table type.

| Parameter | Dataverse setting |
|---|---|
| `is_quick_create_enabled` | Enable Quick Create. |
| `is_access_teams_enabled` | Access Teams (`AutoCreateAccessTeams`) |
| `is_document_management_enabled` | SharePoint document management (`IsDocumentManagementEnabled`) |
| `is_onenote_integration_enabled` | OneNote (`IsOneNoteIntegrationEnabled`). Requires document management. |
| `is_mail_merge_enabled` | Mail merge (`IsMailMergeEnabled`) |
| `is_custom_help_enabled`, `custom_help_url` | Enable table-specific help and configure its URL (`EntityHelpUrlEnabled`, `EntityHelpUrl`). |
| `is_mobile_offline_enabled` | Mobile offline (`IsOfflineInMobileClient`). Enabling requires published Change Tracking. |
| `is_available_offline` | Legacy offline availability (`IsAvailableOffline`). Enabling on an existing table requires published Change Tracking. Activity tables require offline availability. |
| `is_visible_in_mobile` | Visibility in Dynamics 365 for phones (`IsVisibleInMobile`) |
| `is_visible_in_mobile_client` | Visibility in the mobile client (`IsVisibleInMobileClient`) |
| `is_read_only_in_mobile_client` | Read-only mode in the mobile client (`IsReadOnlyInMobileClient`) |
| `is_retention_enabled` | Table eligibility for long-term retention (`IsRetentionEnabled`). Enable it using `update` after table creation. Retention policies run separately. Data already retained cannot be made active by switching this setting off. |
| `is_archival_enabled` | Table archival flag (`IsArchivalEnabled`), independent of `is_retention_enabled`. Update reads back both flags and warns if the server mutates the companion flag. |
| `auto_route_to_owner_queue` | Auto-route created/assigned records to owner queue (`AutoRouteToOwnerQueue`). Enabling requires `IsValidForQueue.Value=true` and never modifies `IsValidForQueue`. |
| `is_ms_teams_integration_enabled` | Teams integration (`IsMSTeamsIntegrationEnabled`) on customizable tables; independent of `is_enabled_for_external_channels`. |
| `is_enabled_for_external_channels` | External channels (`IsEnabledForExternalChannels`); independent of Teams and preserves `TaskDataSource` default `false`. |
| `icon_small_name`, `icon_medium_name`, `icon_large_name` | Legacy raster web resource names (not GUIDs or binary/base64); preserves `icon_vector_name` when omitted. Modern Unified Interface clients may not render all three legacy raster icons. |
| `managed_properties` | Object map of allowlisted writable `BooleanManagedProperty` values (e.g. `is_customizable`, `can_create_attributes`, `can_create_views`). Blocked if `CanBeChanged=false` (even when `Value=true`); `CanBeChanged` is never mutated. |
| `is_interaction_centric_enabled` | Legacy Interactive Experience metadata (`EntityMetadata.IsInteractionCentricEnabled`). Both Boolean values are accepted. Unified Interface no longer exposes this option. |

**Read-only / blocked table properties:** `inspect_metadata(resource='tables', detail_level='full')` exposes symmetric readback (`tableOptions`, `draftTableOptions`, `pendingOptionChanges`, `managedProperties` with `value` and `canBeChanged`), distinguishing `false`, `true`, `null`, and `""` vs `null` for icon names (`compact` and `standard` stay unchanged). Table-level writes to `is_reading_pane_enabled` (internal), `is_valid_for_advanced_find` (getter-only on `EntityMetadata` — use `resource='column'` for column Advanced Find), `is_knowledge_management_enabled` (legacy Parature), and `has_email_addresses` (read-only; distinct from `IsActivityParty`) are blocked with zero writes.
| `enforce_state_transitions` | Enforce status reason transitions (`EntityMetadata.EnforceStateTransitions`). Applied synchronously on update via an in-memory minimal unmanaged solution ZIP (`devkit_temp` / `DEVKIT_TEMP`, reusing the existing `devkit` publisher or creating it if absent) + `ImportSolutionRequest` + auto-delete of `devkit_temp` + publish (preserving all existing `statuscode` options, colors, labels, descriptions, and `solution_name` membership), followed by live readback verification. When `true`, every Active (`state=0`) status must have at least one transition path to an Inactive (`state=1`) status (validated before import). |
| `status_transitions` | Use `action='update'` for existing tables. The batch rejects `create`. One `devkit_temp` import and publish covers all entries. See `column_status`. Each item: `{"entity_name":"...","enforce_state_transitions":true,"update_options":[{"value":1,"allowed_transitions":[2]}]}`. |

### Irreversible Table Settings (`enable_capabilities`)
Use only `action='enable_capabilities'` for `has_notes`, `has_activities`, `has_feedback`, `change_tracking`, `is_bpf_enabled`, `is_connections_enabled`, `is_queues_enabled`, `is_sending_email_enabled`, `is_sla_enabled`. Direct flags on create, update or upsert are rejected.

```json
{"resource":"table","action":"enable_capabilities","entity_name":"prefix_ticket","solution_name":"MySolution",
 "payload":{"has_notes":true,"change_tracking":true}}
```

- Each flag requires Boolean `true`. No duplicate keys or aliases. `name` and `entity_name` must agree.
- Requires System Administrator and MCP Elicitation confirmation (`confirmEnableTableCapabilities=true`, governed by startup elicitation bypass policy). Missing host/form (unless bypassed), decline, cancel, unchecked, invalid or late responses block execution. Never retry via another tool.
- SLA (`IsSLAEnabled`) adds `SLAId` and `SLAInvokedId` on [eligible tables](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/apply-slas-entities). Sending email may add an email column.
- Unsupported flags, locked Queues/Connections (`CanBeChanged=false`) or missing required Virtual bindings block the batch before prompting. Virtual updates preserve both external names and provider/source IDs.
- `inspect_metadata(resource='tables', name='...')` returns `table.capabilities` (published), `draftCapabilities` and `pendingPublish` (draft-only keys). Null means unknown.
- No-op and dry-run skip form and write. Table publish includes `pendingPublishBefore` and `otherPendingPublish`. Changed identity or flags invalidate approval (`confirmation_stale`).
- Readback checks published metadata (`enabled`) or draft after deferral (`publish=false`, `enabled_unpublished`) or failure (`enabled_publish_failed`). For `verification_failed` (see `unverified`) or `post_create_failed`, the write succeeded. Inspect the table by ID before further action. Do not repeat the write.
- Retry publish via `manage_admin(resource='publish', target='<table>', env='<env_id>')`. Pending flags require fresh confirmation (`confirmPublishTableCapabilities`, governed by startup elicitation bypass policy).
- `execute_webapi` allows writes to verified row CRUD endpoints and virtual table external event actions (`POST` `<entitySet>/Microsoft.Dynamics.CRM.OnExternalCreated|OnExternalUpdated|OnExternalDeleted`) only. Direct metadata writes, solution import and upgrade actions, other write actions, and `$batch` are blocked, including URL-encoded paths.

## `table_virtual_events` — Virtual table events (`resource='table'`, `action='virtual_events'`)

Use `manage_schema` with a virtual table's display or logical name in `entity_name`. The table must have a data provider. For example, to enable update notifications only on a new configuration, call

```json
{"resource":"table","action":"virtual_events","entity_name":"prefix_externalorder","solution_name":"MySolution",
 "payload":{"on_external_updated":true}}
```

- Supply at least one boolean flag. Use `true` to enable a message or `false` to disable it. Omitted flags retain their values on update.
- `solution_name` is required to create Virtual Entity Metadata and optional on update. Pass an unmanaged solution display or unique name to ensure the metadata row belongs to that solution, even if the flags already match.
- The tool publishes the target table by default. Set `payload.publish` to `false` to defer publishing. The result includes `published`, `virtual_entity_metadata_id` and the three flags read back from Dataverse.
- To check the current settings, call `inspect_metadata(resource="tables", name="prefix_externalorder")`. The detail contains `table.virtual_events` when a Virtual Entity Metadata row exists.

| Payload flag | Dataverse message |
|---|---|
| `on_external_created` | `OnExternalCreated` |
| `on_external_updated` | `OnExternalUpdated` |
| `on_external_deleted` | `OnExternalDeleted` |

Register plug-ins on these messages only as **Asynchronous Post-Operation**, or use Power Automate triggers. This configuration does not enable synchronous Create, Update or Delete plug-ins. The external system must call the enabled message to notify Dataverse of each change; agents can live-test notifications via `execute_webapi(method='POST', url='<entitySet>/Microsoft.Dynamics.CRM.OnExternalUpdated', body={"Target":{"@odata.type":"Microsoft.Dynamics.CRM.<virtual_table>", ...}})` (collection-bound to the virtual table's entity set, with `@odata.type` serialized first in `Target`). See [Microsoft's virtual table event guide](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/virtual-entities/enable-virtual-table-event-support).

## `table_delete` — Delete a table

```json
{"resource":"table","action":"delete","name":"prefix_legacyticket"}
```

- Pass the exact table logical name or SchemaName in top-level `name` (fallback `entity_name`). Fuzzy and display-name matching are disabled for table deletion.
- **Fast-fail protection:** Managed tables (`IsManaged=true`), system/OOB tables (`IsCustomEntity=false`), intersect N:N tables (`IsIntersect=true` — delete via `manage_schema(resource='relationship', action='delete')`), and tables with unverified managed/custom status fail immediately before dependency queries or confirmation.
- **Mandatory dependency gate:** Before dry-run preview or confirmation, the tool calls `RetrieveDependenciesForDelete` (component type `1`). If **any** dependency exists (or `hasMore=true`), deletion fails immediately with `status="blocked_dependencies"` and the blocker list — remove all dependencies (relationships, apps/sitemaps, forms/subgrids, views, charts, workflows/flows, plugin steps, etc.), publish affected components with `manage_admin(resource='publish')`, then retry.
- Server-level dry-run runs all protection and dependency checks and returns `not_executed` (with best-effort estimated record count) without writing.
- Live deletion follows the MCP Elicitation policy (`confirmDeleteTable` + typing the exact logical name in `confirmTableName`; mismatch returns `confirmation_text_mismatch`). Deletion requires a `delete.table.json` snapshot (`backupPath`, `undoSupported=false`) and permanently removes schema and records. No Recycle Bin recovery.

## `key` — manage_schema(resource='key') — Composite Alternate Keys

Use `resource='key'` with `action='list'` (default), `'detail'`, `'create'`, `'delete'`, `'undo'`, or `'reactivate'` to manage 1–5 column Alternate Keys on a table.
- **`payload.lcid`**: Optional provisioned language LCID verified via `RetrieveProvisionedLanguagesRequest` (falls back to org default / `1033` when omitted; `undo` preserves all multilingual `localizedLabels` from backup).
- **`payload.wait_for_index`** (`timeout_seconds`, `poll_interval_ms`): After `create` or `reactivate`, polls the created/reactivated key's `EntityKeyIndexStatus` until `Active`, `Failed` (with `asyncJobId` and indexing error), timeout (`timedOut: true`, never re-creating the key), or cancellation.

### Naming contract (`action='create'`)

- **Explicit name:** Pass `payload.schema_name` or top-level `name` with the publisher prefix, e.g. `"abizt_mcp_fixture_name_key"`. If both are supplied, they must match case-insensitively. With `solution_name`, use that solution's publisher prefix.
- **Derived name:** Omit both fields to derive the schema name from the prefix and display name, preserving case. For example, `display_name="MCP Fixture Name Key"` with prefix `abizt` produces `schemaName="abizt_MCPFixtureNameKey"` and `logicalName="abizt_mcpfixturenamekey"`.

Example — create with explicit `snake_case` schema & logical name:

```json
{"resource":"key","action":"create","entity_name":"abizt_mcp_target_a","solution_name":"MySolution",
 "payload":{"display_name":"MCP Fixture Name Key","schema_name":"abizt_mcp_fixture_name_key","key_attributes":["abizt_name"]}}
```

Read back with `key/detail`:

```json
{"resource":"key","action":"detail","entity_name":"abizt_mcp_target_a","name":"abizt_mcp_fixture_name_key"}
```

- Live key deletion fast-fails on managed keys (`IsManaged=true`), `InProgress` index builds, or `RetrieveDependenciesForDelete` blockers (component type `14`), follows the MCP Elicitation confirmation policy, saves a fail-closed JSON backup (`backupPath`), and emits MCP progress notifications. Use `undo` with `payload.backup_path` to restore a deleted key, or `reactivate` when an alternate key index enters `Failed` state. Server-level dry-run previews without writing.

### Post-Create Workflow
1. `manage_schema(resource='table')` -- create entity
2. `manage_schema(resource='column')` -- add columns
3. Customize the form with `manage_ui(resource='form', action='update')` and a JSON array in `payload.operations`. See `docs://instructions_for_formxml` section `operation_contract`.
4. Check each tool's published status. If publishing is needed, pass the table in `manage_admin(resource='publish', target=...)`.

---

## `column` — manage_schema(resource='column')

For Power Fx, Calculated or Rollup columns and formula backups, read `column_formula`. For `statuscode` options and status transitions, read `column_status`.

### Create

`create` fails if the column already exists. `update` fails if the column does not exist. `upsert` (default) updates an existing column or creates a new one when all required creation fields are supplied.

```json
{"resource":"column","action":"create","entity_name":"prefix_ticket","solution_name":"MySolution",
 "payload":{"display_name":"Priority","schema_name":"prefix_Priority","attribute_type":"picklist",
 "options":[{"label":"Low","value":100000000},{"label":"Medium","value":100000001},{"label":"High","value":100000002}]}}
```

### Update

```json
{"resource":"column","action":"update","entity_name":"prefix_ticket","name":"prefix_priority",
 "payload":{"add_options":[{"label":"Urgent","value":100000003}],
 "update_options":[{"value":100000000,"label":"Very Low"}],"delete_options":[100000001]}}
```

### Batch Create / Update (`payload.items[]`)

Pass `payload.items` (array of column objects) with `action='create'` or `action='update'` to run sequential metadata writes in a single call. Each item accepts standard column payload keys plus optional `entity_name`, `name`, and `solution_name` overrides (inheriting top-level `entity_name`/`solution_name` when omitted). Batch defaults: `payload.continue_on_error=true`, `payload.publish=false` (pass `publish: true` to publish all affected tables **once** at the end). Returns a compact summary (`status`, `total`, `succeeded`, `failed`, `published`, `results[]`).

```json
{"resource":"column","action":"create","entity_name":"prefix_ticket","solution_name":"MySolution",
 "payload":{"publish":true,"continue_on_error":true,"items":[
   {"schema_name":"prefix_Code","display_name":"Code","attribute_type":"string","max_length":50,"required_level":"ApplicationRequired"},
   {"schema_name":"prefix_Score","display_name":"Score","attribute_type":"integer","is_audit_enabled":true}
 ]}}
```

### Delete

```json
{"resource":"column","action":"delete","entity_name":"prefix_ticket","name":"prefix_legacycode"}
```

- Pass the table in `entity_name` and the exact column logical name or SchemaName in top-level `name`. Fuzzy name matching is disabled for deletion.
- Only unmanaged custom columns can be deleted. System columns, managed columns or backing relationships, primary ID/name columns and companion attributes (`AttributeOf`, e.g. `*_base`) are rejected.
- For custom polymorphic lookups with multiple targets (`blocked_multiple_targets`), use `resource='relationship', action='remove_target'` until one target remains, then retry deletion. This restriction excludes Customer lookups.
- **Mandatory dependency gate:** Before dry-run confirmation or execution, the tool calls `RetrieveDependenciesForDelete` for the column (component type `2`) and any associated 1:N relationships (component type `10`), and checks table alternate keys. If **any** dependency exists (or `hasMore=true`), deletion fails immediately with `status="blocked_dependencies"` and the blocker list — remove all dependencies (forms, views, charts, workflows, business rules, formulas, keys, subgrids, etc.), publish affected components with `manage_admin(resource='publish')`, then retry.
- Server-level dry-run runs all protection and dependency checks and returns `not_executed` without writing.
- Live deletion requires two-factor **MCP Elicitation** confirmation (`confirmDeleteColumn` checkbox + typing the exact column logical name into `confirmColumnName`; a mismatch returns `status="confirmation_text_mismatch"`), saves a fail-closed `delete.column.json` backup (`backupPath`, `undoSupported=false`), permanently deletes the column (and associated 1:N relationships for lookups) along with all data stored in it, invalidates cached table metadata, emits MCP progress notifications, and publishes affected table(s) unless `payload.publish=false` (which returns `status="deleted"`, `published=false` for batched edits).
- On `update`, `delete_options` fast-fails on non-existent or managed (`IsManaged=true`) option values, requires MCP Elicitation confirmation, and saves a fail-closed JSON backup before deleting option values.

### Column names
- Top-level `name` identifies the existing column by logical name on UPDATE. On CREATE it is optional and must match the lowercase schema name, including publisher prefix.
- `payload.display_name` is the human label (required on CREATE, mutable on UPDATE).
- `payload.schema_name` overrides the PascalCase schema name on CREATE only. If omitted, DataverseNamer derives it from the label. The logical name defaults to its lowercase form.
- Top-level `solution_name` is required on CREATE. It supplies the publisher prefix and identifies the solution to receive the column.

Optional column payload fields include string `description`, `external_name` (Virtual tables only — required on create, mutable on update including Primary Key / Primary Name columns; virtual columns default `is_audit_enabled=false` and reject `is_audit_enabled=true` or `is_secured=true`), and booleans `is_audit_enabled` (create only — use `manage_admin(resource='audit', action='set_column')` on update), `is_valid_for_advanced_find`, `is_secured`, `is_sortable` (where supported), and `is_global_filter_enabled` (Interactive Dashboard global filter). For image columns, use `max_length` (1–30720 KB, default 10240), boolean `can_store_full_image`, and boolean `is_primary_image` (create: omit/null = Dataverse default, true = promote to primary, false = keep non-primary when a primary image already exists — Dataverse still designates the first image column on a table as primary and `create` reports the actual saved value with a warning; update: true = promote to primary). For picklist or boolean columns, `default_value` is a string such as `"100000000"` or `"true"`. To manage Alternate Keys (single-column or composite), use `manage_schema(resource='key')`.

### Attribute Type Matrix

| Type | Required Params (Create) | Optional Params | Defaults |
|------|-------------------------|-----------------|----------|
| string | entity_name, attribute_type, display_name, solution_name | name, schema_name, max_length, format, required_level, auto_number_format, auto_number_seed | max_length=100, format='Text' |
| memo | same | max_length, format | max_length=2000 |
| integer | same | min_value, max_value, format | format='None' |
| bigint | same | -- | No range limits |
| decimal | same | min_value, max_value, precision | precision=2 (max 10) |
| money | same | min_value, max_value, precision, precision_source | precision=2 (max 4), source=0 (Attribute) |
| float / double | same | min_value, max_value, precision | precision=2 (max 5) |
| boolean | same | true_label, false_label | 'Yes'/'No' |
| datetime | same | format, behavior | format='DateAndTime', behavior='UserLocal' |
| lookup | same + lookup_target | lookup_relationship_name, cascade_preset, cascade_delete/assign/merge/reparent/share/unshare | Single target = 1:N lookup; comma-separated targets (e.g. `account,contact`) = custom polymorphic lookup (supports `add_target`/`remove_target`). Cascade options apply to all generated 1:N relationship(s) (default: `Referential` / `RemoveLink`). |
| customer | same | cascade_preset, cascade_delete/assign/merge/reparent/share/unshare | Fixed Customer lookup (`CustomerType`: `account` + `contact` only; cannot use `add_target`). Cascade options apply to both `account` and `contact` 1:N relationships. |
| picklist | same + options OR global_optionset_name | -- | Local or global option set |
| multipicklist | same + options OR global_optionset_name | -- | Multi-select version of picklist |
| image | same | max_length, can_store_full_image, is_primary_image | max_length=10240 (KB, max 30720) |
| file | same | max_length | max_length=32768 (KB) |

### Format Values by Type

| Type | Valid Formats |
|------|-------------|
| string | Text (default), Email, Url, Phone, TextArea, TickerSymbol, RichText, Json, VersionNumber |
| memo | Text (default), TextArea, RichText, Email, Json |
| integer | None (default), Duration, TimeZone, Language, Locale |
| datetime format | DateOnly, DateAndTime (default) |
| datetime behavior | UserLocal (default), DateOnly, TimeZoneIndependent |

### Column Visualization

Set `payload.visualization` on create, update or upsert. DevKit checks the actual type of an existing column and the resulting format before writing. These checks follow the [recommended data shapes for Power Apps grid visualizations (preview)](https://learn.microsoft.com/en-us/power-apps/maker/data-platform/column-visualizations-grids).

| Visualization | DevKit column types | Expected cell data |
|---|---|---|
| `HeatMap` | Numeric or single choice (`picklist`) | One number, default range 0–100. Color follows the choice value. |
| `LineChart` | Plain `string` or `memo` (Text or TextArea), excluding autonumbers | Comma-separated numbers such as `10,20,30,45` |
| `RadialDial` | Numeric | Percentage on a 0–100 scale |
| `StarRating` | Whole number | Integer rating, default range 0–5 |
| `None` | Any | Remove a recognized renderer, including one on a mismatched column |

Whole numbers are `integer` with format None or `bigint`. Numeric also includes `decimal`, `float` and `double`. DevKit excludes currency and special integer formats to avoid symbols or units. It does not scan row values or change bounds. Omit the key to keep the current renderer.

```json
{"resource":"column","action":"update","entity_name":"account","name":"prefix_score",
 "payload":{"visualization":"StarRating"}}
```

Read `table.attributes[].visualization` with `inspect_metadata(resource='tables', detail_level='full')`. Dataverse stores the renderer in a separate `controlconfiguration` row. Unknown or duplicate configurations appear as `Unknown` and cannot be overwritten. If a renderer write fails after column creation, retry the visualization with `action='update'`.

### Money Precision Source
| Value | Meaning |
|-------|---------|
| 0 | Attribute (use column's precision setting) |
| 1 | Organization (use org-level pricing precision) |
| 2 | Currency (use currency record's precision) |

### Create-Only Properties (Cannot Change After Creation)
- attribute_type -- type is permanently set
- lookup_target -- target entity fixed
- global_optionset_name -- option set binding fixed

Autonumber columns (`auto_number_format`, `auto_number_seed`) have their own rules and examples: read section `column_autonumber` of this guide.

## `column_formula` — Formula columns (manage_schema, resource='column')

Pass `entity_name`, the column's logical name in top-level `name` on update, and `solution_name` on create. Put formula fields in `payload`.

```json
{"resource":"column","action":"update","entity_name":"prefix_ticket","name":"prefix_total","payload":{"formula_expression":"=1+2"}}
```

- In `inspect_metadata(resource='tables', detail_level='full')`, all formula kinds (`Calculated`, `Rollup`, `PowerFx`, `Prompt`) return unified **`formulaText`** (+ `sourceType`, `formulaDependencies` for 1/2/3); raw XAML is never returned. To adapt a formula column across tables/environments, read `formulaText` and author via `calculated_definition`, `rollup_definition`, or `formula_expression` (mutually exclusive).
- **Calculated (`calculated_definition`, `SourceType=1`)**: JSON object with `value` or ordered `branches` (`IF`/`ELSE IF`/optional `{"is_else":true}`). Output types: `string`, `integer`, `decimal`, `money`, `boolean`, `datetime`, `picklist`.
  - **Conditions**: `{ "field": "col"|"lookup.col", "operator": "equal|not_equal|greater_than|greater_equal|less_than|less_equal|contains|does_not_contain|begins_with|does_not_begin_with|ends_with|does_not_end_with|null|not_null", "value": <lit>|"value_field": "col" }`, `logic: "and"|"or"`.
  - **Expressions**: `{"field"}`, `{"literal"}`, `{"op":"+|-|*|/|negate","left","right"}`, `{"fn","args"}`. 17 functions: `Concat`, `TrimLeft`/`TrimRight`, `Now`, `Add*`/`Subtract*` (`Hours|Days|Weeks|Months|Years`), `DiffIn*` (`Minutes|Hours|Days|Months|Years`).
  - **Guardrails**: Live metadata check (1-level N:1 lookups); rejects `Memo`/polymorphic `Customer`; enforces `DateTimeBehavior`; detects cycles & depth > 5; round-trip decompile check.
  ```json
  {"resource":"column","action":"create","entity_name":"account","solution_name":"MySolution",
   "payload":{"display_name":"Contact Label","schema_name":"prefix_contactlabel","attribute_type":"string",
    "calculated_definition":{"branches":[
      {"logic":"and","conditions":[{"field":"primarycontactid.emailaddress1","operator":"not_null"}],
       "value":{"fn":"Concat","args":[{"literal":"Contact: "},{"field":"primarycontactid.emailaddress1"}]}},
      {"is_else":true,"value":{"literal":"No Contact"}}
    ]}}}
  ```
- **Rollup (`rollup_definition`, `SourceType=2`)**: JSON object with `aggregate` (`{"function":"count|sum|average|minimum|maximum","field":"<col>"}`; `avg`/`min`/`max` aliases; `field` optional for `count`), plus optional `use_hierarchy`, `hierarchy_relationship`, `source_filter`, `related_entity`, `relationship`, `related_filter`. Output types: `integer`, `decimal`, `money`, `datetime`.
  - **Modes**: Related 1:N (`related_entity`), Hierarchy + Related 1:N (`use_hierarchy:true` + `related_entity`), or Self-Hierarchy (`use_hierarchy:true`, omit `related_entity`).
  - **Filters & guardrails**: Same condition operators as Calculated (option labels/ints accepted). `datetime` allows `min`/`max` only with matching `DateTimeBehavior`; `count` requires `integer`; rejects Rollup-over-Rollup, time-dependent/cross-table Calculated, and `Memo`/`Customer`/`File`/`Image`/`MultiSelectPicklist` in filters; round-trip decompile check.
  ```json
  {"resource":"column","action":"create","entity_name":"account","solution_name":"MySolution",
   "payload":{"display_name":"Active Contact Credit","schema_name":"prefix_activecontactcredit","attribute_type":"money",
    "rollup_definition":{
      "use_hierarchy":true,
      "source_filter":{"logic":"or","conditions":[{"field":"statecode","operator":"equal","value":0}]},
      "related_entity":"contact",
      "relationship":"contact_customer_accounts",
      "related_filter":{"logic":"and","conditions":[
        {"field":"statecode","operator":"equal","value":0},
        {"field":"emailaddress1","operator":"not_null"}
      ]},
      "aggregate":{"function":"sum","field":"creditlimit"}
    }}}
  ```
- **Power Fx (`formula_expression`, `SourceType=3`)**: Pass `formula_expression` on create/update. Supports `string`, `integer`, `decimal`, `float`/`double`, `boolean`, `datetime`, `picklist` (blocks `money` and `memo` as target types; referencing money columns inside expressions outputting decimal/string is allowed). When `attribute_type` is omitted on create, only deterministic inference from table metadata is used; ambiguous/conflicting types are rejected. Use read-only `action='validate_formula'` to check syntax, references, types, and locale warnings with 0 writes.
- **Rollup quota (`action='check_rollup_limits'`)**: Read-only check of `organization.maxrollupfieldsperorg`/`maxrollupfieldsperentity` (default 200/50) vs unique `SourceType=2` columns by `MetadataId` (distinguishes `organization_config`, `default_fallback`, and `unknown`). To recalculate a record's rollup value, use `manage_data(resource='record', action='calculate_rollup')`.
- **AI Prompt (`action='inspect_prompt'`, `SourceType=4`)**: Read-only inspection of prompt column metadata; prompt creation/editing is blocked (`writeSupported=false`, 0 writes) — author prompt bindings in Power Apps maker portal.
- **Extended column formats & guards**: String accepts `Json`/`VersionNumber` (provider-checked; `PhoneticGuide` blocked for custom create/update); Memo accepts `Email` and `Json` (Elastic/non-SQL only); `ime_mode` (`Auto|Inactive|Active|Disabled`) applies only to `string`/`memo`/`datetime`/`decimal`/`double`/`money`; Boolean supports `true_color`/`false_color` and `true_description`/`false_description`; BigInt rejects arbitrary `min_value`/`max_value` setters; Picklist rejects `default_value=-1` sentinel.
- **Mandatory backup & undo on formula update**: Every formula update saves `{workspaceFolder}/.devkit/{envId}/column/{entity_name}/*.formula.json` (`backupPath`) and returns DSL diffs in `changes.formulaText`. Restore via `manage_schema(resource='column', action='undo', payload={"backup_path":"<backupPath>"})`.
- **Replacing a Formula Column with a Plugin**: Inspect with `inspect_metadata(resource='tables', detail_level='full')`, then derive dependencies and Plugin steps from `formulaText` + `formulaDependencies`:
  - **Dependencies**: Separate main-table columns from linked columns (`lookup.col` via `viaLookup`, or `childTable.col` for Rollup). If `timeDependent: true`, warn that Plugins do not fire on time passage (`Now()`/`Today()`) and need a scheduled/batch job.
  - **Plugin Steps (`Entity`, `Message`, `FilteringAttributes`, `PreImage`) — leave Sync/Async to the user**:
    - *Calculated / Power Fx*: Main table `Create` + `Update` (`FilteringAttributes` = `byTable[main]` columns incl. lookups); for each `viaLookup`, add `Update` on target table (`FilteringAttributes` = referenced target columns).
    - *Rollup*: Child table `Create` + `Update` (`FilteringAttributes` = child filter + aggregate + parent lookup; `PreImage` with parent lookup for reparenting) + `Delete` (`PreImage` with parent lookup). If `SOURCE WHERE` or `[HIERARCHY ...]`, add `Update` on parent table (`FilteringAttributes` = `SourceFilter` columns + self-parent lookup).
- If Dataverse rejects an SDK formula update, use the Power Apps editor. [Specialized columns using code](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/specialized-columns)

## `column_status` — StatusType (statuscode) Options
`statuscode` is a system attribute of type StatusType. Use `manage_schema(resource='column')` with
top-level `name='statuscode'` and `payload.options`, `payload.add_options`, `payload.update_options`, or `payload.delete_options`.

Each option in `add_options` (or new items in `options`) can include a `"state"` field (integer) that links the
status to a `statecode` value (0=Active, 1=Inactive by default). Defaults to 0 if omitted.

Use one of these independent `payload` examples for the requested operation:

```json
{"add_options":[{"label":"Under Review","value":100000001,"state":0,"color":"#008000","allowed_transitions":[2]}]}
```

```json
{"update_options":[{"label":"Renamed Status","value":100000001,"color":"#008000","allowed_transitions":[100000002,2]}]}
```

```json
{"delete_options":[100000001]}
```

- On `update`, `delete_options` fast-fails on non-existent or managed (`IsManaged=true`) option values, requires MCP Elicitation confirmation, and saves a fail-closed JSON backup before deleting option values.

### Status Reason Transitions (`allowed_transitions`, `enforce_state_transitions`, & multi-table `status_transitions`)
Because Dataverse's `UpdateEntityRequest` and `UpdateAttributeRequest` silently ignore `EnforceStateTransitions` and `StatusOptionMetadata.TransitionData`, `manage_schema` applies status reason transitions synchronously via an in-memory minimal unmanaged solution ZIP (`devkit_temp` / `DEVKIT_TEMP`, reusing the existing `devkit` publisher from `DEVKIT_RIBBON` or creating it if absent) + `ImportSolutionRequest` + automatic deletion of the temporary `devkit_temp` solution container + `PublishXmlRequest` (respecting `payload.publish`). All existing `statuscode` options (`value`, `state`, `Color`, `IsHidden`, labels, and descriptions) and entity/column membership in `solution_name` are preserved.

To configure and enforce a state machine on one or more tables:
1. **Single table:** Pass `allowed_transitions` (array of target `statuscode` integers **or** localized status labels; `[]` for terminal statuses) on items in `options`, `add_options`, or `update_options` for `name='statuscode'`, and optionally pass `"enforce_state_transitions": true` (or `false`) in the same `column` update payload — or toggle `enforce_state_transitions` separately via `manage_schema(resource='table', action='update', name='prefix_invoice', payload={"enforce_state_transitions":true})`. When setting transitions in `update_options`, source status can be identified by integer `value` or by `label` (when `value` is omitted).
2. **Label resolution order (no hardcoded 1033):** String labels resolve case-insensitively in order: (a) `UserLocalizedLabel` (connected user's UI language), (b) organization base language (`organization.languagecode`), (c) any installed `LocalizedLabel`. Ambiguous labels fail fast with matching integer values.
3. **Multiple tables in one import:** Pass `payload.status_transitions` on `manage_schema(resource='table', action='update')`. The batch updates existing tables only and rejects `create`. One `devkit_temp` import covers all tables, followed by cleanup, publish and verification.
4. **Pre-import validation:** Whenever `enforce_state_transitions` is `true`, the tool validates Dataverse's rule that every Active (`state=0`) status option has at least one directed transition path to an Inactive (`state=1`) status option, failing fast with an actionable error if violated.
5. **Post-import verification:** After `ImportSolutionRequest` and publish, the tool re-reads live `EntityMetadata` and `StatusAttributeMetadata` (`RetrieveAsIfPublished=true`) and verifies that `EnforceStateTransitions` and every requested `allowed_transitions` persisted; otherwise it returns `status="verification_failed"`.
6. Verify live with `inspect_metadata(resource='tables', name='prefix_invoice', filter='statuscode', detail_level='standard')` (or `'full'`) — returns `enforceStateTransitions` on the table and `allowedTransitions: int[]` on each `statuscode` option.

```json
{"resource":"column","action":"update","entity_name":"prefix_invoice","name":"statuscode","solution_name":"MySolution",
 "payload":{"enforce_state_transitions":true,"update_options":[
   {"value":1,"label":"Draft","allowed_transitions":[288720001]},
   {"value":288720001,"label":"Ready for Posting","allowed_transitions":[2]},
   {"value":2,"label":"Posted","allowed_transitions":[]}
 ]}}
```

Multi-table batch example:
```json
{"resource":"table","action":"update","solution_name":"MySolution",
 "payload":{"status_transitions":[
   {"entity_name":"prefix_invoice","enforce_state_transitions":true,"update_options":[{"value":1,"allowed_transitions":[2]},{"value":2,"allowed_transitions":[]}]},
   {"entity_name":"prefix_order","enforce_state_transitions":true,"update_options":[{"value":1,"allowed_transitions":[2]},{"value":2,"allowed_transitions":[]}]}
 ],"publish":true}}
```

`state` is required to control which statecode the new status appears under. Set `"color"` (`#RRGGBB`) directly on `options`, `add_options`, or `update_options` items (do not pass `option_colors`, which is for `resource='choice'` only).
`statecode` option values cannot be added or deleted via `manage_schema(resource='column')`; use `action='update_state_labels'` (`name='statecode'`, `payload.state_labels`) to update existing state labels/descriptions/default status codes, or `action='update'` to update column-level `display_name`/`description`.

## `column_autonumber` — Autonumber (string)

An autonumber column is a plain `string` column with an `auto_number_format` pattern.
Only `string` supports it (not memo or any other type); `format` must stay `Text`
(Email/Phone/TextArea/... are rejected together with a pattern).

Placeholders (patterns are validated client-side — Dataverse itself only rejects a
bad pattern when the first record is saved):

| Placeholder | Rule |
|-------------|------|
| `{SEQNUM:n}` | n >= 1 — a MINIMUM zero-padded length; the number keeps growing beyond n |
| `{RANDSTRING:n}` | n must be 1-6 (7+ fails at record save time); may appear multiple times |
| `{DATETIMEUTC:format}` | any .NET date/time format string (e.g. `yyyyMMddhhmmss`) |

- Literal text around placeholders is allowed: `WID-{SEQNUM:5}-{RANDSTRING:6}-{DATETIMEUTC:yyyyMMddhhmmss}`.
- A pattern without `{SEQNUM:n}` is accepted with a warning (values may not be unique).
- `max_length` must exceed the pattern's minimum output length and leave room for the
  sequence to grow (the default 100 is usually fine).
- `auto_number_seed` (>= 1) sets the start value via `SetAutoNumberSeed` after the
  metadata create/update succeeds. The default sequence starts at 1000. The seed is
  environment-only: it is NOT carried in solutions and needs no publish.
- UPDATE: change the pattern with `auto_number_format`, remove it with
  `clear_auto_number=true` (back to plain text); a seed-only update is valid and sends
  no metadata update.
- In model-driven forms, set controls bound to autonumber columns read-only.

Examples:
- Create: use `payload.attribute_type="string"`, `payload.auto_number_format="TKT-{SEQNUM:5}-{RANDSTRING:3}"`, and optionally an integer `payload.auto_number_seed`.
- Convert an existing Text column: use its logical name as top-level `name` and pass the pattern in `payload.auto_number_format`.
- inspect_metadata(resource='tables') shows the current pattern in `autoNumberFormat`.

---

## `chart` — manage_ui(resource='chart')

Manage Dataverse System Charts (`savedqueryvisualization`).

### Create

```json
{"resource":"chart","action":"create","entity_name":"account","name":"Accounts by Status",
 "payload":{"chart_type":"Pie","group_by_column":"statecode","aggregate_column":"accountid",
 "aggregate_type":"count","confirmed":false}}
```

### Update

```json
{"resource":"chart","action":"update","id":"11111111-1111-1111-1111-111111111111",
 "payload":{"description":"Counts accounts by status"}}
```

### Delete

```json
{"resource":"chart","action":"delete","id":"11111111-1111-1111-1111-111111111111"}
```

Live deletion follows the MCP Elicitation confirmation policy. Use the System Chart GUID in `id`. Optional `entity_name` must match the chart's table. Managed charts are rejected first, followed by default or protected charts. The `for_delete` dependency check for component type `59` must succeed and find no blockers. A dry-run performs those checks and returns `not_executed` before any file or Dataverse writes.

The tool writes an Envelope v2 `.chart.json` backup before deleting and returns `backupPath`. Pass `backupPath` in `payload.backup_path` to `action='undo'` to restore an existing chart or recreate a deleted chart (cross-environment backups are hard-blocked). The tool publishes the table by default. Set `payload.publish` to `false` to defer publishing. If the result is `deleted_publish_failed`, retry the publish using `manage_admin(resource='publish')`.

### Overview
Charts are **not** bound to a View. FetchXML (`datadescription`) is built from the resolved entity logical name. No `view_name` parameter.

### Supported OOB Chart Types
Column, Bar, Line, Pie, Doughnut (Donut), Funnel, Area, Bubble, Radar, StackedColumn, StackedColumn100, StackedBar, StackedBar100, StackedArea, StackedArea100.

### Defaults
- `chart_type` omitted → **Pie**
- Pie category (`group_by_column`) omitted → **statecode**
- Pie legend (`aggregate_column`) omitted → **importsequencenumber** + aggregate **count**

### User Interaction Pattern (Pie Chart Creation)
Required from user (error if missing):
1. `entity_name` (Display Name or logical name; resolved like other tools)
2. Top-level `name` (chart name)

Optional:
- `chart_type` (default Pie; defaults to **Column** when `measures` has 2+ entries and `chart_type` is omitted)
- `group_by_column` / category (default statecode), optional `secondary_group_by_column`, and optional `date_grouping` (`day` | `week` | `month` | `quarter` | `year`)
- `top_count` / `bottom_count` (positive integer `>= 1` for Top-X / Bottom-X rules) and `series_colors` (array or CSV of `#RRGGBB` hex colors)
- `aggregate_column` / legend (default importsequencenumber)
- `aggregate_type` (default count)
- `measures` (multi-series: `column:aggregate_type[:label]; ...`, e.g. `estimatedvalue:sum:Revenue; importsequencenumber:count`. Mutually exclusive with `aggregate_column`/`aggregate_type`. Optional label becomes the series legend name. Pie/Doughnut/Funnel reject 2+ measures.)
- `filter` (structured datadescription filter: `field op value; ...`; ops `=`, `!=`, `>`, `>=`, `<`, `<=`, `like`, `in` (comma list), `null`, `not-null`; e.g. `statecode=0; estimatedvalue>1000000`)
- `solution_name` (optional; null-check before add)
- `payload.scope`: `'system'` (`savedqueryvisualization`, default) or `'personal'` (`userqueryvisualization`, with optional `payload.owner_id`). Personal charts never fall back to system charts and reject `set_default` and `solution_name`.
- `payload.datadescription`: raw `<datadescription>` XML for `create` or `update` (both system and personal charts; DTD/XXE blocked; mutually exclusive with XML-generating spec params such as `group_by_column`, `aggregate_column`, `aggregate_type`, `measures`, `filter`).
- `payload.presentationdescription` (custom presentation XML string for create/update).
- Boolean `payload.validate` (create/update XML validation) and `payload.publish` (publish after writes) default to true. For deferred publishing, set `publish=false` and publish the affected table separately.

Workflow:
1. Call `manage_ui(resource='chart', action='create', entity_name=..., name=...)` with `payload.confirmed=false` (default).
2. Tool returns `status=needs_confirmation` + full proposed plan (including defaults) — for Pie, and for **any** create with `measures` or `filter`. **Do not create yet.**
3. Show the plan to the user. If they want different category/legend, re-call with updated fields and `confirmed=false` again.
4. After user approves, re-call the same create with `payload.confirmed=true`.
5. Tool builds entity-based aggregate FetchXML, presentation XML, creates chart, adds to solution when `solution_name` is non-empty, and publishes.

### Actions
- `list`: List system charts for an entity (`entity_name`).
- `detail`: Get the full chart definition by `id` or `name`. For `detail`, `update`, and `set_default`, supply `entity_name` to scope a name lookup. If multiple charts match, use `id`.
- `update`: Update the chart type, data fields, or description. For a description-only edit, omit `aggregate_type` and the other chart configuration fields to preserve both XML definitions.
- `rename`: Pass the chart GUID in `id` and its new display name in `name`.
- `set_default`: Pass the chart GUID in `id` or use `entity_name` and the chart's `name`.
- `delete`: Pass the System Chart GUID in `id`. See the checks and backup behavior above.
- `undo`: Pass the Envelope v2 `.chart.json` backup path as `payload.backup_path`. If you supply `id`, it must match the ID in the backup. Undo restores existing charts (XML + description) or recreates deleted charts with original GUID preservation. Cross-environment backups are hard-blocked.

---

## `relationship` — manage_schema(resource='relationship')

Live `delete` and `remove_target` fast-fail on system/managed relationships and `RetrieveDependenciesForDelete` blockers (component type `10`, plus the backing lookup attribute type `2` for 1:N), save a fail-closed JSON backup (`backupPath`), emit MCP progress notifications, and auto-publish affected tables unless `payload.publish=false` on `delete` (`status="deleted"`, `published=false`). `delete` requires two-factor **MCP Elicitation** confirmation (`confirmDeleteRelationship` + typing the exact relationship schema name into `confirmRelationshipName`). `remove_target` requires two-factor **MCP Elicitation** confirmation (`confirmRemoveLookupTarget` + typing the exact `referenced_entity` logical name into `confirmTargetEntityName`), re-checks the target count before mutation, blocks removing the last remaining target on a polymorphic lookup, and reads back remaining targets and any retained orphaned lookup references after publish. To delete an entire multi-target custom polymorphic lookup column, first reduce it to 1 target with `remove_target`, then call `column`/`delete` (which confirms with the column's exact logical name).

### Actions

| Action | Required Params | Description |
|--------|----------------|-------------|
| create_1n | solution_name, referenced_entity, referencing_entity | Create 1:N + lookup column |
| create_nn | solution_name, entity1, entity2 | Create N:N + intersect entity |
| update | name | Update cascade/menu config |
| delete | name | Delete relationship (saves Envelope v2 snapshot with lookup/link metadata) |
| undo | backup_path | Recreate deleted relationship and restore links where both endpoints still exist (`partial` when links are missing/skipped; `metadataIdChanged=true`) |
| add_target | solution_name, entity_name, attribute_name, referenced_entity | Add target to polymorphic lookup |
| remove_target | entity_name, attribute_name, referenced_entity | Remove target (2FA typed target name; metadata removed, existing records may retain orphaned refs) |

Top-level `name` takes precedence over `payload.relationship_name`. On `create_nn`, `payload.intersect_entity_name` is an optional string.

### Create 1:N

```json
{"resource":"relationship","action":"create_1n","name":"prefix_account_ticket","solution_name":"MySolution",
 "payload":{"referenced_entity":"account","referencing_entity":"prefix_ticket","attribute_name":"prefix_accountid","lookup_display_name":"Account"}}
```

### Create N:N

```json
{"resource":"relationship","action":"create_nn","name":"prefix_contact_ticket","solution_name":"MySolution",
 "payload":{"entity1":"contact","entity2":"prefix_ticket"}}
```

### Update

```json
{"resource":"relationship","action":"update","name":"prefix_account_ticket",
 "payload":{"cascade_delete":"Restrict","menu_order":10000}}
```

### Delete

```json
{"resource":"relationship","action":"delete","name":"prefix_account_ticket"}
```

### Cascade Presets

Set `payload.cascade_preset` on `create_1n`, 1:N `update`, or `add_target`. You can also set individual overrides.

| Preset | Assign | Delete | Merge | Reparent | Share | Unshare |
|--------|--------|--------|-------|----------|-------|---------|
| Parental | Cascade | Cascade | Cascade | Cascade | Cascade | Cascade |
| Referential (default) | NoCascade | RemoveLink | NoCascade | NoCascade | NoCascade | NoCascade |
| ReferentialRestrictDelete | NoCascade | Restrict | NoCascade | NoCascade | NoCascade | NoCascade |

### Cascade Types (Individual Overrides)
Use `cascade_assign`, `cascade_delete`, `cascade_merge`, `cascade_reparent`, `cascade_share`, `cascade_unshare`, and `cascade_rollup_view` in `payload`. Supported values depend on the operation (`Cascade`, `Active`, `UserOwned`, `NoCascade`, `RemoveLink`, `Restrict`); `cascade_rollup_view` allows only `NoCascade` or `Cascade` (Activity Associated View). `CascadeConfiguration.Archive` is internal — writing `cascade_archive` is blocked on both create and update, and existing `Archive` values are preserved on round-trip update.

### Menu Configuration
- `menu_behavior`: `'UseCollectionName'` (default), `'UseLabel'`, `'DoNotDisplay'`
- `menu_label` + `menu_label_lcid` (default `1033`): required when `menu_behavior='UseLabel'` (missing label is blocked with 0 writes).
- `menu_group`: `'Details'` (default), `'Sales'`, `'Service'`, `'Marketing'`
- `menu_order`: integer (default `10000`)
- **N:N menus (`entity1_menu`, `entity2_menu`, `menu_side`)**: configure or update `Entity1AssociatedMenuConfiguration` and `Entity2AssociatedMenuConfiguration` independently without swapping entity roles. For self-referencing N:N (`entity1 == entity2`), specify the side explicitly (`entity1_menu`/`entity2_menu` or `menu_side='entity1'|'entity2'`); ambiguous table names are rejected.

### Hierarchy Relationship
- `is_hierarchical`: nullable bool. Only valid for self-referential 1:N (`referenced_entity == referencing_entity`). On `update`, pass explicit `false` to disable (`true -> false`), or omit (`null`) to preserve the current value.
- Only ONE hierarchy relationship per entity is allowed at a time.
- Enabling hierarchy unlocks OOB features: Hierarchy visualization chart, rollup columns (Sum/Count/Min/Max/Avg over children), position hierarchy security.
- Works with create_1n (set at creation time) and update (enable on existing self-referential relationship).
- Example: account entity uses 'account_parent_account' as its OOB hierarchy relationship.

### Polymorphic Lookup Notes
- `add_target`: Creates a new 1:N relationship pointing an existing **custom multi-table (polymorphic) lookup** to a new target entity.
- `remove_target`: Deletes the 1:N target relationship metadata for `referenced_entity` (requires 2FA checkbox + typing `referenced_entity` logical name, and blocks when only 1 target remains). Dataverse does **not** automatically clear existing record lookup values pointing to the removed target; post-publish readback reports remaining metadata targets and whether existing records still retain orphaned references.
- Deleting a multi-target custom polymorphic lookup column via `column`/`delete` is blocked while more than 1 target remains; remove extra targets with `remove_target` until 1 target remains, then confirm `column`/`delete` with the column logical name.
- Only custom multi-table polymorphic lookups created via `manage_schema(resource='column', action='create')` with `attribute_type='lookup'` and comma-separated `lookup_target` (e.g., `"account,contact"`) support `add_target`/`remove_target`. Regular single-target lookups, `Customer` columns (`attribute_type='customer'`, fixed to `account` + `contact`), `Owner` columns, and system lookups do **not** support `add_target`.
- Both use top-level `entity_name` and string fields `payload.attribute_name` and `payload.referenced_entity` (optional top-level `name` / `payload.relationship_name` on `add_target`).

## `choice` — manage_schema(resource='choice')

Global choice options are strings. Local column picklist options use the arrays shown above.

For `list`, pass an optional contains filter in `payload.filter`. For `detail`, use top-level `name` to select the choice.

### Create

```json
{"resource":"choice","action":"create","name":"prefix_reviewstate","solution_name":"MySolution",
 "payload":{"display_name":"Review State","options":"Draft;Ready;Closed","option_colors":"Draft:#808080"}}
```

### Update

```json
{"resource":"choice","action":"update","name":"prefix_reviewstate","solution_name":"MySolution",
 "payload":{"add_options":"On Hold","update_options":"Ready:Approved","remove_options":"Closed",
 "option_colors":"Approved:#008000"}}
```

Use `Label;Label` or `value:label` entries for `options` and `add_options`. Label-only additions require `solution_name`. Use `Old:New;Old:New` for `update_options`, comma-separated labels or numeric values for `remove_options`, and semicolon-separated `label:#RRGGBB` or `value:#RRGGBB` entries for `option_colors`. `remove_options` fast-fails on managed (`IsManaged=true`) options, requires MCP Elicitation confirmation, and saves a fail-closed JSON backup before removing values.

### Delete

```json
{"resource":"choice","action":"delete","name":"prefix_reviewstate"}
```

Live `delete` targets unmanaged custom global option sets only (`IsGlobal=true`, `IsCustomOptionSet=true`, `IsManaged=false`), fast-fails on `RetrieveDependenciesForDelete` blockers (component type `9`), requires two-factor MCP Elicitation confirmation (`confirmDeleteChoice` + typing the choice name into `confirmChoiceName`), saves a fail-closed `.choice.json` backup (`backupPath`), emits MCP progress notifications, and publishes unless `payload.publish=false` (`status="deleted"`, `published=false`).

`payload.description` is an optional string on create or update.

### Extended Choice, State & Attribute Map Operations
- **`reorder`** (`choice` or `column` Local Picklist): Calls `OrderOptionRequest` with `payload.option_order` (exact permutation of integer values; strictly blocks `statuscode` and `statecode`).
- **`update_external_values`** (`choice` or `column` Local/Virtual Table Picklist): Calls Web API `UpdateOptionValue` with `payload.external_values` (`[{value, external_value}]`) without overwriting labels, and reads back metadata.
- **`update_state_labels`** (`column`, `name='statecode'`): Calls `UpdateStateValueRequest` with `payload.state_labels` (`[{value, label, description?, lcid?, default_status_code?}]`, `MergeLabels=true`), preserving column `DisplayName` and other LCIDs.
- **`update_option_descriptions`** (`choice`, or `payload.option_descriptions` on `choice` `update`): Updates per-option descriptions by integer value while preserving set-level description and all LCID labels. `update_options` also accepts integer value syntax (`"20:B"` or `[{"value":20,"label":"B"}]`) to disambiguate duplicate labels.

## `attribute_map` — manage_schema(resource='attribute_map')

Manages `entitymap` / `attributemap` column mappings (`list`, `detail`, `create`, `delete`):
- Resolves exact `source_entity` → `target_entity` direction (rejects reversed direction), validates compatible data types and lengths (`target.MaxLength >= source.MaxLength`), blocks system/managed columns, is idempotent for identical duplicate pairs, and `delete` removes only the `attributemap` (never deletes the shared parent `entitymap`). Payload keys: `source_entity`, `target_entity`, `source_attribute`, `target_attribute`, `entity_map_id`, `attribute_map_id`, `include_system` (bool, default `false` on `list`), `max_records` (int, default `100` on `list`).
- **Access Team Templates (`resource='team_template'`)**: supports `list` (default), `detail`, `create`, `update`, and `delete` for `teamtemplate` records (`entity_name`, `name`, `payload.team_template_id`, `payload.access_rights` string[], `payload.default_access_rights_mask` int, `payload.description`).
