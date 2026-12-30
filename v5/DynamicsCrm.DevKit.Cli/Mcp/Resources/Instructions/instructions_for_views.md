# View (SavedQuery) Manipulation Rules

## `auto_backup` — CRITICAL: Auto Backup
- update/rename/undo auto-back-up the current FetchXML AND LayoutXML (one pair, same timestamp) to {workspace}/.devkit/{envId}/view/{entity}/ BEFORE overwrite (workspace auto-resolved from MCP roots or server cwd — no parameter needed)
- A broken FetchXML hides ALL data from users. A broken LayoutXML crashes the grid — without backup you may need to restore the entire environment.

## `rollback` — Rollback (If View Breaks)
1. Call `manage_ui(resource='view', action='undo', id=...)` with `payload.backup_path` (`fetchXmlBackupPath`) and `payload.backup_path2` (`layoutXmlBackupPath`) for update rollback, OR `payload.backup_path` (`.view.json` / `.personal-view.json`) for delete undo. Cross-environment backups are hard-blocked.
2. The tool reads both backups, validates them, restores both fields, and publishes. It saves a new backup pair before restoring. The FetchXML validator accepts Dataverse's `savedqueryid` on `<fetch>` and validates `distinct` as a boolean.
3. To revert a description change, call `update` with the previous description. The XML backups cover FetchXML and LayoutXML.

## `view_names` — System View Names

```json
{"resource":"view","action":"create","entity_name":"account","name":"Account Directory",
 "payload":{"fetchxml":"<fetch><entity name='account'><attribute name='name'/></entity></fetch>"}}
```

- `create` and `rename` accept a name already used by another system view on the same table. A create returns a new `viewId`, and a rename changes the view identified by `id`.
- Use `list` to find views that share a name, then pass the intended `id` in your next call. Each system view has its own `savedqueryid`.
- List summaries include `modifiedOn` when Dataverse returns a modification timestamp for the view.
- Use top-level `entity_name` for view actions other than `delete`, `share`, and `unshare`, where the GUID is sufficient. For `list` and `detail`, set `payload.is_personal_view=true` to inspect personal views or `payload.include_layoutjson=true` to include grid JSON in the text result when available.
- For column names and widths only, use payload.include_view_definition=false on list/detail. This omits FetchXML, LayoutXML, layout JSON and conditional formatting from detail results. Do not combine it with include_layoutjson=true.
- For `rename`, pass the view GUID as `id` and the new display name as `name`. For `set_default`, pass a public system view's `id` or unique `name`.

## `set_state` — Activate or deactivate a Public View or Personal View

Use `set_state` with the table in `entity_name`, the view GUID in `id`, and `payload.state` set to `active` or `inactive`. Optionally pass an unmanaged `solution_name` to apply the change in that solution.

```json
{"resource":"view","action":"set_state","entity_name":"account","id":"11111111-1111-1111-1111-111111111111",
 "payload":{"state":"inactive"}}
```

For system views (`savedquery`), only Public Views (`querytype=0`) support `create` and `set_state`. System view `create` blocks `AdvancedFind (1)`, `Associated (2)`, `QuickFind (4)`, and `Lookup (64)` — use `update` on existing views instead (passing exact `id` when multiple views share a `query_type`, e.g. multiple Associated views). For Personal Views (`userquery`, pass `payload.is_personal_view=true` or `payload.scope='personal'`), `set_state` updates `statecode` (`0`/`1`) and optional `status_code` (`1` Active, `2` Inactive, `3` All) without publishing. Custom control actions (`bind_control`, `update_control`, `unbind_control`) are blocked on Personal Views (0 writes). To deactivate the default Public View, first use `set_default` to select another active Public View. An already matching state returns `no_changes`.

Server dry-run previews the change without updating or publishing. The result shows `isActive` for the current state and `requestedState` for the target. A state change publishes the table. If the result is `state_changed_publish_failed`, retry publishing the table with `manage_admin(resource='publish', target=...)`.

## `delete_view` — Delete a Public View

Live deletion follows the MCP Elicitation confirmation policy.

```json
{"resource":"view","action":"delete","id":"11111111-1111-1111-1111-111111111111"}
```

Use a Public View GUID (`savedquery`, `querytype=0`). Optional `entity_name` must match its table. The tool rejects managed views first, then checks the default flag, deletion protection, and dependencies (`inspect_metadata(resource='dependencies')`, `component_type=26`, `mode='for_delete'`). Dry-run returns `not_executed` after these checks without writing a file or changing Dataverse.

Deletion requires a successful Envelope v2 `.view.json` (or `.personal-view.json`) backup, emits MCP progress notifications, and returns its path as `backupPath`. Pass `backupPath` in `payload.backup_path` to `action='undo'` to recreate the deleted view (original GUID preserved when supported; personal view sharing is never auto-re-shared). The tool publishes by default. Set `payload.publish` to `false` to defer publishing. If the result is `deleted_publish_failed`, retry publishing the table with `manage_admin(resource='publish', target=...)`.

For Personal Views (`payload.is_personal_view=true`), `delete` checks sharing (`principalobjectaccess`) to warn if shared with other users/teams, requires MCP Elicitation confirmation, saves a fail-closed JSON backup (FetchXML + LayoutXML, `backupPath`), and emits MCP progress notifications.

## `share_personal_view` — Share or unshare a Personal View

```json
{"resource":"view","action":"share","id":"11111111-1111-1111-1111-111111111111","payload":{"user_id":"22222222-2222-2222-2222-222222222222"}}
```

```json
{"resource":"view","action":"unshare","id":"11111111-1111-1111-1111-111111111111","payload":{"team_id":"33333333-3333-3333-3333-333333333333"}}
```

Both actions use a Personal View (`userquery`) GUID and exactly one Dataverse `user_id` (`systemuserid`) or `team_id` (`teamid`). You can supply either recipient type for each action. Find Personal View IDs with `list` and `payload.is_personal_view=true`. Optional `entity_name` must match the view's table.

`share` grants Read on the view and preserves existing shared rights. `unshare` removes the specified recipient's direct share. Access from roles, ownership, or other team shares can still apply. Sharing the view does not grant access to records returned by the view. An already satisfied request returns `no_changes`. Server dry-run reads current sharing permissions and previews the change without writing. These record-level actions require no publish.

For bulk sharing and inspecting direct shares on a Personal View (`userquery`):
- `action='list_shares'` (read-only, 0 writes): returns direct shares per `systemuser` and `team` with paging (`payload.max_records`, `payload.page`), separating direct vs effective access.
- `action='share_batch'`: accepts `payload.recipients` (`[{user_id|team_id, access_rights?, replace?}]`) or `user_ids`/`team_ids` + `access_rights`, deduplicates repeated principal IDs, reports per-principal outcomes/errors, and supports dry-run.

## `description_solution` — System View Description and Solution Membership

- Pass `payload.description` on `create` or `update` to write the system view's description. Omitting it or passing `null` on `update` keeps the current description. Pass an empty string to remove the description.
- For a description-only edit, call `update` with `entity_name`, `id` (or a unique `name`), and `payload.description`. You can also include it with a FetchXML rebuild or a cell patch.
- Pass `solution_name` on `create`, `update`, `rename`, or `set_default` to add the system view to an unmanaged solution. Use the solution display name or unique name. The tool adds the view as component type 26 using `AddSolutionComponentRequest`.
- To add an existing view to a solution, call `update` with the view identifier and `solution_name`. Add it to a model-driven app separately with `manage_ui(resource='app', action='add_components')`.
- Check `isAddToSolution` for the result and `addToSolutionMethod` for the method used. If the add request fails, `addToSolutionWarning` describes the failure and any changes to the view have already been saved. A dry run previews the request and reports `isAddToSolution: false`.

## `verify_fields` — CRITICAL: Verify Field Names Before Modifying Views
- Before adding ANY field to a view (FetchXML attributes/conditions, Quick Find columns), you MUST call `inspect_metadata(resource='tables')` first to verify the field's logical name exists on the entity.
- Do NOT guess or assume field names. User-provided names like "fpt site" may not match the actual logical name (e.g., it could be "ftpsiteurl", "websiteurl", or a custom field with a publisher prefix).
- After calling `inspect_metadata(resource='tables')`, search the attributes list for the field by display name or logical name to find the exact match.
- If the field does not exist, inform the user and list similar fields as suggestions.

## `structure` — Structure
A view has TWO XML parts:

1. **FetchXML** -- WHICH records/columns to retrieve (you supply this)
2. **LayoutXML** -- HOW columns appear in the grid (AUTO-GENERATED from FetchXML: columns follow attribute order, width by data type)

## `fetchxml_query` — FetchXML (Query)
```xml
<fetch version="1.0" output-format="xml-platform" mapping="logical">
  <entity name="account">
    <attribute name="name" />
    <attribute name="primarycontactid" />
    <attribute name="telephone1" />
    <attribute name="accountid" />
    <order attribute="name" descending="false" />
    <filter type="and">
      <condition attribute="statecode" operator="eq" value="0" />
    </filter>
  </entity>
</fetch>
```

## `layoutxml` — LayoutXML (auto-generated when omitted, or custom override)
When `payload.layoutxml` is omitted on `create`/`update`, the tool builds LayoutXML from FetchXML: one `<cell>` per `<attribute>` (same order), `row id` = primary key, `jump` = primary name column, `object` = entity type code (auto-populated), with widths in pixels by data type (100 narrow .. 300 extra wide). On `update` with `fetchxml`, regenerating LayoutXML preserves existing `<cell>` attributes (`width`, `ishidden`, `imageproviderwebresource`, `imageproviderfunctionname`, etc.), custom `<grid>`/`<row>` attributes, and `<controlDescriptions>` (PCF/grid controls) — and emits `validationWarnings` if a removed/renamed column dropped custom attributes. Pass `payload.layoutxml` explicitly on `create` or `update` when you need full custom layout control (validated against XSD and FetchXML sync), or use `cell_updates_json` for targeted cell patches.

## `quick_find` — Quick Find Views (querytype=4) -- Find Columns

Quick Find views have THREE types of columns:
1. **View columns** -- `<attribute>` elements in FetchXML -> shown in grid results
2. **Find columns** -- `<filter isquickfindfields="1">` -> searched when user types in search bar
3. **Filter columns** -- `<filter type="and">` -> pre-filter records (e.g., statecode=Active)

Find columns and View columns are INDEPENDENT. A field can be a Find column without being a View column.

### Find Column Structure (isquickfindfields)
```xml
<filter type="or" isquickfindfields="1">
  <condition attribute="name" operator="like" value="{0}" />
  <condition attribute="emailaddress1" operator="like" value="{0}" />
  <condition attribute="telephone1" operator="like" value="{0}" />
</filter>
```

### Quick Find Rules
- Find columns use `operator="like"` with `value="{0}"` (placeholder for user input)
- The filter MUST have `type="or"` and `isquickfindfields="1"` — sits alongside the normal `<filter type="and">` in the same `<entity>`
- NEVER remove the `isquickfindfields` filter -- it disables search entirely
- Add/remove Find columns by adding/removing `<condition>` inside that filter (keep at least one)
- Any field type is allowed as a Find column; keep only essential fields for search performance

Source: https://learn.microsoft.com/en-us/power-apps/developer/data-platform/quick-find

## `hidden_columns` — Hidden Columns (ishidden)
- Use `ishidden="1"` on a `<cell>` to include a column in the query but hide it from the grid
- The column's `<attribute>` MUST still be in FetchXML (sync rule still applies)
- Valid values: `0` or omitted = visible, `1` = hidden
- Common use cases:
  - Custom icon rendering — hidden column provides data for `imageproviderwebresource`/`imageproviderfunctionname`
  - JavaScript web resource data — column fetched for client-side logic but not displayed
  - Sort/filter support — column used in `<order>` or `<filter>` but not shown to users

## `custom_icons` — Custom Icons in Views (imageproviderwebresource / imageproviderfunctionname)

Dataverse supports custom icon graphics alongside cell values in list views.

### Cell Attributes
- `imageproviderwebresource` — JS web resource name (e.g., `new_/js/ratingicons.js`)
- `imageproviderfunctionname` — JS function name (e.g., `displayIconTooltip`)
- Both are set via `cell_updates_json`; the resulting cell looks like:
  `<cell name="opportunityratingcode" width="100" imageproviderwebresource="new_/js/ratingicons.js" imageproviderfunctionname="displayIconTooltip" />`

### JavaScript Function Signature
```javascript
function displayIconTooltip(rowData, userLCID) {
    var str = JSON.parse(rowData);
    var coldata = str.opportunityratingcode_Value;
    // Return: [imageWebResourceName, tooltipText]
    return ["new_Hot", "Opportunity is Hot"];
}
```

### Rules
- The JS function receives the row as JSON + user locale (LCID); values via `{columnname}_Value` (integer for option sets); return `[imageWebResourceName, tooltipText]` — imageWebResourceName is the image **web resource name** (not a URL); async OK (may return a Promise), never sync XHR
- The view references only the **JS web resource + function name** (the function returns image names at runtime) — create the JS web resource FIRST (`manage_assets(resource='webresource')`), then attach it to the cell (`manage_ui(resource='view')`)
- Pass the plain web resource name for `imageproviderwebresource` — the tool stores it with the required `$webresource:` prefix automatically (a value already prefixed is kept as-is)
- Both attributes must be set on the same `<cell>`; `imageproviderwebresource` is the JS logic file, NOT the icon image (icons are separate 16x16 web resources named in the JS return value)
- Works on primary (replaces default icon) and non-primary columns; use a hidden cell for extra data
- An update with new `fetchxml` keeps cell attributes on surviving columns. A `cell_updates_json` patch in the same call runs after the layout is rebuilt and can override those attributes or set attributes on new columns.

### Cell Attribute Patching (cell_updates_json)
Use `cell_updates_json` with `action='create'` (to patch the auto-generated or custom layout) or `action='update'` (to patch the current layout or the regenerated layout when combined with `fetchxml`), or pass `payload.layoutxml` directly for full custom LayoutXML control. For `action='undo'`, use `payload.backup_path` (and `payload.backup_path2` for `.fetchxml.xml`/`.layoutxml.xml` pairs).

To add a column and set its width in one call, pass the complete FetchXML string and the cell patch array in `payload`.

```json
{"resource":"view","action":"update","entity_name":"account","name":"Account Directory",
 "payload":{"fetchxml":"<fetch><entity name='account'><attribute name='name'/><attribute name='telephone1'/></entity></fetch>",
 "cell_updates_json":[{"cell_name":"telephone1","set_attributes":{"width":"125"}}]}}
```

The following cell patch sets a custom icon:

```json
[{"cell_name":"statuscode","set_attributes":{"imageproviderwebresource":"new_/js/viewIcons.js","imageproviderfunctionname":"displayIconTooltip"}}]
```

Detach attributes with `remove_attributes` (JSON array of attribute names) — each item must carry `set_attributes`, `remove_attributes`, or both. Example (detach a custom icon from a cell):
```json
[{"cell_name":"statuscode","remove_attributes":["imageproviderwebresource","imageproviderfunctionname"]}]
```

Rules:
- `cell_name` must match a cell in the layout being patched. With `fetchxml`, that means the regenerated layout, including any new columns.
- Each item must have at least one of `set_attributes` or `remove_attributes`
- Protected attributes (`name`) cannot be set or removed
- `width` cannot be removed but can be set (to resize)
- Unknown/custom attributes are allowed
- Backup + validation still enforced

### Workflow
1. Create icon image web resources (16x16 PNG) — use `manage_assets(resource='webresource')` action='create'
2. Create JS web resource with the icon logic function — use `manage_assets(resource='webresource')` action='create'
3. Attach to the target cell via `manage_ui(resource='view')` action='update' with `cell_updates_json`. Include `fetchxml` if the same update adds the target column.

Source: https://learn.microsoft.com/en-us/power-apps/maker/data-platform/display-custom-icons-instead

## `after_changes` — After Making Changes
- manage_ui(resource='view') auto-handles: backup > validate > sync-check > update > publish
- If something breaks: action='undo' with `payload.backup_path` + `payload.backup_path2` (update pair) or `payload.backup_path` (`.view.json` / `.personal-view.json` delete backup) from the response
- Verify the view loads correctly in the browser


## `view_pcf` — Power Apps Grid Control & View Custom Controls
Bind, patch, or remove `Microsoft.PowerApps.PowerAppsOneGrid` (or any dataset PCF) on both **Table Homepage/Associated Grids** (`resource='table_grid'`) and **System Views** (`resource='view'`).

### Precedence (Homepage Grid vs Associated Grid vs System View)
- **`resource='table_grid'` (`customcontroldefaultconfig`)**: Applies to **both** the table's Homepage Grid **and** its Associated Grid (Related tab) by default unless overridden on the Associated View (`querytype=2`).
- **`resource='view'` (`savedquery`)**: Overrides the table-level grid configuration for a specific Public View (`querytype=0`), Associated View (`querytype=2`), Quick Find View (`querytype=4`), etc.
- Target a view by `id` (GUID), or omit `id` and pass `entity_name` with `name` or `payload.view_type` (`"public"`, `"associated"`, `"quick_find"`, `"lookup"`, `"advanced_find"`).

### Table Homepage & Associated Grid (`resource='table_grid'`)
```json
// Inspect current table grid config
{"resource":"table_grid","action":"detail","entity_name":"abiz_holiday"}

// Bind Power Apps Grid Control with OptionSet/StatusCode colors
{"resource":"table_grid","action":"bind_control","entity_name":"abiz_holiday",
 "solution_name":"MySolution",
 "payload":{"enable_dropdown_color":true,"enable_editing":true,"enable_filtering":true,"reflow_behavior":"Reflow"}}

// Merge a single option without wiping existing parameters/nested_grid
{"resource":"table_grid","action":"update_control","entity_name":"abiz_holiday",
 "payload":{"enable_grouping":true,"form_factors":[2]}}

// Unbind (omit form_factors to reset to <controlDescriptions />) and undo
{"resource":"table_grid","action":"unbind_control","entity_name":"abiz_holiday"}
{"resource":"table_grid","action":"undo","payload":{"backup_path":"<backupPath>"}}
```

### System & Associated View Grid (`resource='view'`)
```json
// Bind directly to a table's Associated View (querytype=2) in one call
{"resource":"view","action":"bind_control","entity_name":"abiz_holiday",
 "payload":{"view_type":"associated","enable_dropdown_color":true,"enable_editing":true}}

// Bind with nested child grid by view GUID
{"resource":"view","action":"bind_control","id":"<savedquery-guid>",
 "payload":{"enable_editing":true,"enable_grouping":true,
  "nested_grid":{"target_entity":"contact","view_id":"<guid>","relationship_name":"contact_customer_accounts"}}}
```

### Shared Power Apps Grid Control Options
- `custom_control_name` (default `Microsoft.PowerApps.PowerAppsOneGrid`), `form_factors` (default `[0,1,2]` for Phone/Tablet/Web), `publish` (default `true`; for `table_grid`, passing `publish=false` skips publishing, reports `published: false`, and `detail` reads unpublished `customcontroldefaultconfig` drafts automatically).
- **Colors & Status**: `enable_dropdown_color`, `enable_status_icons`, `enable_type_icons`, `enable_status_column`.
- **Editing**: `enable_editing`, `disable_child_items_editing`.
- **Data Interaction**: `enable_filtering`, `enable_sorting`, `enable_grouping`, `enable_aggregation`, `enable_column_moving`, `enable_multiple_selection`, `enable_range_selection`, `enable_jump_bar` (boolean or `"yes"|"auto"|"no"`), `enable_pagination`.
- **Navigation & Layout**: `navigation_types_allowed` (`"all"|"primaryOnly"|"none"`), `reflow_behavior` (`"Reflow"|"GridOnly"|"ListOnly"`), `show_avatar`, `show_column_names_for_list_view`, `enable_banded_rows_for_list_view`, `number_of_list_columns` (int), `show_footer`, `show_column_headers`.
- **Formatting & Extensibility**: `date_time_format` (`"longDate"|"shortDate"|"shortDateTime"|"none"`), `date_only_format` (`"longDate"|"shortDate"|"none"`), `grid_customizer_control_full_name`.
- **Nested Grid & Escape Hatch**: `nested_grid` (`target_entity`, `view_id`, `relationship_name`, optional `parent_entity_reference`), `parameters` (validated against the live PCF manifest when available).
