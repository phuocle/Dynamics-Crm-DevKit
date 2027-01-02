# FormXML Manipulation Rules

## `create_form` — Form Lifecycle, Roles, Order, State, Delete & Rollback

### Read Main Form security roles and fallback

```json
{"resource":"form","action":"get_roles","id":"11111111-1111-1111-1111-111111111111"}
```

Use the GUID of a Main Form (type 2) from `action='list'`. Omit other selectors and payload. The read-only action returns the published FormXML configuration. `accessMode` reflects the explicit `DisplayConditions` selector and is `everyone`, `specific_roles`, or `unspecified`. `isFallback` is `true` or `false` when set and `null` when `FallbackForm` is absent. Each assigned role has a `roleId` and a `name` when the role lookup returns one.

### Set Main Form security roles

```json
{"resource":"form","action":"set_roles","id":"11111111-1111-1111-1111-111111111111","payload":{"role_ids":["22222222-2222-2222-2222-222222222222"]}}
```

Pass the complete desired list of role GUIDs from `manage_admin(resource='role', action='list')`. An explicit empty array selects `Everyone`. Check `rolesAdded`, `rolesRemoved` and the desired access mode. Server-level dry-run previews without writing. A live update requires System Administrator. The tool preserves the form's fallback and order, blocks existing unpublished FormXML changes, and returns `backupPath` after saving the original FormXML. It publishes the selected table and verifies the published role configuration. Table publishing can include other pending customizations on that table.

### Set the Form order (Main, Quick View, Quick Create, Card)

```json
{"resource":"form","action":"set_order","entity_name":"account","payload":{"form_type":2,"form_ids":["11111111-1111-1111-1111-111111111111","22222222-2222-2222-2222-222222222222"]}}
```

Use the table logical name and optional `payload.form_type` (`2` Main [default], `6` Quick View, `7` Quick Create, `11` Card). `Preview (4)`, `Mobile Express (5)`, and `MainInteractive (12)` are read-only and blocked on write actions. Model-driven form footers are deprecated (since Oct 2021): legacy `<footer>` XML is preserved when editing other parts of a form, while footer-authoring operations are blocked. Omit `form_ids` to discover `currentOrder`, including inactive forms. A missing stored order is shown as `null`. Ties and missing orders are listed by GUID within their group. Pass every Form GUID of that type on that table once in the desired sequence. Positions start at 1. Check `currentOrder`, `desiredOrder`, and `changedCount`. Server-level dry-run previews without writing.

A live update requires System Administrator. It blocks pre-existing unpublished FormXML or state changes and changes to protected forms. It preserves security roles and fallback, backs up each changed FormXML in `backups[].backupPath`, and saves the order in one transaction with row-version checks (never using private `GetFormsOrderInfo`/`SetFormsOrderInfo` messages). It publishes and verifies the table. Table publishing can include other pending customizations on that table.

### Activate or deactivate a Main Form

```json
{"resource":"form","action":"set_state","id":"11111111-1111-1111-1111-111111111111","payload":{"state":"inactive"}}
```

Use the Main Form GUID. To find an inactive form, call `set_order` with the table logical name and omit `form_ids`. Pass `state` as `active` or `inactive`. Server-level dry-run previews without writing (`previousState`, `requestedState`, `isFallback`). Deactivation keeps at least one active Main Form and preserves the last active fallback.

A live change requires System Administrator. The tool blocks protected forms and pre-existing unpublished Main Form XML or state changes on the table. It updates only `formactivationstate` with a row-version check, publishes the table, and verifies the published state and FormXML. Table publishing can include other pending customizations on that table.

### Delete an unmanaged Form (Main, Quick View, Quick Create, Card)

```json
{"resource":"form","action":"delete","id":"11111111-1111-1111-1111-111111111111"}
```

Use the Form GUID (`type` 2, 6, 7, or 11; read-only types 4, 5, 12 are blocked) as the sole selector. Server-level dry-run shows the dependency check without writing a backup or publishing. The tool rejects managed, protected, system default, and last forms early. It also preserves the last active Main Form and fallback coverage, and blocks pre-existing unpublished Form changes. Review blockers with `inspect_metadata(resource='dependencies', options={"component_type":60, "object_id":"<form GUID>", "mode":"for_delete"})`.

Live execution requires System Administrator access with server dry-run disabled and follows the MCP Elicitation confirmation policy. The tool saves the exact FormXML and form metadata to `backupPath` (Envelope v2), deletes with a row-version check, emits MCP progress notifications, publishes the table, and verifies that the form is gone. Table publishing can include other pending customizations on that table. Pass `backupPath` to `action='undo'` (`payload.backup_path`) to recreate the deleted form (original GUID preserved when supported) and republish.

### CRITICAL: Backup Before Modifying an Existing Form
- Read the current FormXML with `manage_ui(resource='form', action='detail', id=...)` before editing.
- `manage_ui(resource='form')` automatically saves the current FormXML before update, rename, set_roles, or undo and returns `backupPath`. Keep that path for rollback.
- Backup file naming (manage_ui(resource='form') update/rename/pre_undo auto-backup): {form_id:N}-{yyyyMMddHHmmss}-{action}.formxml.json
  Example: 8448b78f8f42e61180ff001dd8a1c3f9-20260329180000-update.formxml.json
- Backup location: {working_directory}/.devkit/{envId}/form/{entity}/
- A corrupted FormXML can break the entire entity form -- without backup, you must restore the environment

### Rollback Procedure (If Form Breaks)
1. Call `manage_ui(resource='form', action='undo', payload={backup_path:'<backupPath>'})` (optionally passing `entity_name` and `id` to assert target match) using the Envelope v2 backup path returned by update, rename, or delete.
2. Cross-environment backups are hard-blocked (`blocked_cross_environment`). Undo updates existing forms (saving a `pre_undo` backup first) or recreates deleted forms with original GUID preservation and publishes.
3. Check the result's publish status and verify the form loads correctly.
- Undo restores FormXML. Use `rename` with the form `id`, `entity_name`, and the desired top-level `name` to restore a previous name.

### CRITICAL: Verify Field Names Before Modifying Forms
- Before adding ANY field to a form, you MUST call `inspect_metadata(resource='tables')` first to verify the field's logical name exists on the entity.
- Do NOT guess or assume field names. User-provided names may not match the actual logical name (e.g., "fpt site" could be "ftpsiteurl", "websiteurl", or a custom field with a publisher prefix).
- After calling `inspect_metadata(resource='tables')`, search the attributes list for the field by display name or logical name to find the exact match.
- If the field does not exist, inform the user and list similar fields as suggestions.

### Before Making Changes
- When editing an existing form, read its FormXML using `manage_ui(resource='form', action='detail', id=...)`.
- Understand the existing structure before modifying
- Validate changes against schema://formxml XSD before writing

### Create a table form

`form_type` is 2 (Main), 6 (Quick View), 7 (Quick Create), or 11 (Card). Supply `entity_name`, `name`, and the complete FormXML inline or as a file path. To reuse a layout, read `formXml` from a form of the same type with `action='detail'`. Use the Card layout for type 11. The target table and referenced fields and web resources must already exist.

```json
{"resource":"form","action":"create","entity_name":"account","name":"Account Main",
 "payload":{"form_type":2,"formxml":"C:/customizations/account-main.formxml"}}
```

Server-level dry-run previews creation without writing. Enable Quick Create on the table to use that form in the app.

Supply `solution_name` to add the form to an unmanaged solution. Check `formId`, `published`, and `isAddToSolution` when a solution was supplied. For Main, Quick View, and Card, the tool checks for a duplicate name on the same table and type, including unpublished forms, and reads back the new form after publish. If publish failed after creation, use the returned `formId` to identify the existing form and retry publish with `manage_admin(resource='publish')`.

## `dashboards` — System & Personal Dashboards

Dashboards use `manage_ui(resource='dashboard', action='list'|'detail'|'create'|'update'|'rename'|'set_default'|'delete'|'undo'|'get_roles'|'set_roles')`. Do not use `resource='form'` with `form_type=0`.

- **Scope**: `payload.scope='system'` (default, `systemform`) or `payload.scope='personal'` (`userform`, Standard `type=0` only; never writes `systemform`, does not publish or accept `solution_name`, and rejects `set_default` and `interactive_*`).
- **Power BI dashboards (`type=103`, `kind='powerbi'`)**: Read-only (`list` and `detail` on `scope='system'`). `create`, `update`, `delete`, `rename`, `set_default`, `undo`, `get_roles`, `set_roles`, and all `scope='personal'` calls with `kind='powerbi'` are blocked with maker portal guidance (`make.powerapps.com`).
- **Security roles (`get_roles` / `set_roles`)**: Available only on `scope='system'` when environment metadata exposes a public role relationship on `systemform` (never substitutes `GrantAccess` or private `RetrieveDashboardForms`); returns `unsupported` when unavailable or on `scope='personal'` (`userform` uses sharing, not security roles).
- System Dashboard `delete` checks `ismanaged`, `isdefault`, `canbedeleted`, and dependencies (`component_type=60`), saves a backup, publishes, and emits MCP progress.
- **Dashboard payload keys (`create` / `update`)**: `formxml` (raw XML) or declarative `layout` (`2_column_regular` | `3_column_regular` | `3_column_overview` | `4_column_overview` | `focal_left`), `kind` (`standard` [default] | `interactive_multi` | `interactive_single` | `powerbi` | `all`), `tiles` (`[{kind: 'chart'|'view'|'tile'|'webresource'|'iframe', label, column (1-based, min 1), rowspan, control_id, entity, view_id, chart_id, show_as_tile, rows_per_page, enable_view_picker, enable_chart_picker, enable_quick_find, webresource, url, pass_parameters, border, security}]`), interactive `filter_by_column` and `timeframe` (`Today`|`Yesterday`|`ThisWeek`|`LastWeek`|`ThisMonth`|`LastMonth`|`MonthToDate`|`ThisQuarter`|`LastQuarter`), `description`, `role_ids` (`set_roles`), `backup_path` (`undo`), and `publish`.

## `operation_contract` — Operation JSON Contract
Call `manage_ui(resource='form')` with tool-level `action='update'` and pass the JSON array in `payload.operations`. Each operation object uses:

| Field | Meaning | Example |
|-------|---------|---------|
| `action` | Operation family | `"manage_subgrid"`, `"manage_webresource"`, `"manage_fields"`, `"manage_tab"`, `"manage_section"`, `"manage_form_properties"`, `"manage_navigation"`, `"manage_custom_control"`, `"manage_quick_view"`, `"manage_form_component"`, `"manage_timeline"`, `"manage_iframe"`, `"manage_event"`, `"manage_library"`, `"manage_lookup"`, `"manage_spacer"`, `"manage_timer"`, `"manage_kb_search"` |
| `manage_action` | Verb within that family | `"add"`, `"update"`, `"rename"`, `"move"`, `"remove"`, `"delete"` |

Do not put verbs like `"add"` or `"remove"` in operation `action`.

```json
{"resource":"form","action":"update","entity_name":"account","id":"11111111-1111-1111-1111-111111111111",
 "payload":{"operations":[{"action":"manage_tab","manage_action":"add","label":"Details",
 "sections":[{"label":"Summary"}]}]}}
```

### Naming Conventions
- Tab names: `tab_$label` (lowercase, no spaces/special chars)
  Example: tab_general, tab_details, tab_address
- Section names: `$tablabel_sec_$label`
  Example: general_sec_contact_info, details_sec_timeline

### Placement Rules
- New tabs: add as the LAST tab (unless user specifies otherwise)
- New sections: add as the LAST section in the first tab (unless user specifies)
- New fields: add to the last row in the target section

### Tab & Section Operations

Valid tab actions: `add`, `update`, `rename`, `move`, `remove`, `delete`.
Valid section actions: `add`, `update`, `rename`, `move`, `remove`, `delete`.

`rename` is an alias of `update`. Use `tab` to identify a tab and `section` to identify a section; `name` is also accepted for compatibility. Set `label` to rename the display label, or set `new_name` to rename the FormXML logical name.

`delete` is an alias of `remove`.

### manage_section add and update properties

Set these properties directly on the operation object. Both actions require `tab`. For `add`, supply `label` and optionally `name`. For `update`, identify the section with `section` or `name` and supply the changes. Unsupported properties produce an error that lists the supported keys for the action.

| Property | Value and effect |
|----------|------------------|
| `showlabel` or `show_label` | Boolean. Sets the section's `showlabel` attribute. |
| `showbar` or `show_bar` | Boolean. Sets the section's `showbar` attribute. |
| `columns` | Integer `1`, `2`, or `3`, or FormXML string `"1"`, `"11"`, or `"111"`. The XML uses one `1` per column. On update, this sets the attribute and leaves existing rows in place. |
| `celllabelposition` or `cell_label_position` | `"Top"` or `"Left"`. Sets the position of field labels, with `"Left"` as the default on add. |
| `labelwidth` or `label_width` | Non-negative integer. Sets `labelwidth`, with `115` as the default on add. |
| `visible`, `hide_on_phone` | Booleans that control section visibility and availability on phones. |
| `label`, `new_name` | Set the display label with `label`. On update, set the FormXML name with `new_name`. |
| `fields`, `tab_column`, `position`, `reference_section` | On add, optionally set the initial fields, the one-based tab column, and placement within that tab column. |
| `section_columns` | Legacy integer column count on add. Use `columns` to write the FormXML column encoding. |

```json
[
  { "action": "manage_section", "manage_action": "add",
    "tab": "tab_general", "name": "general_sec_info", "label": "Info",
    "columns": 2, "show_label": false },
  { "action": "manage_section", "manage_action": "update",
    "tab": "tab_general", "section": "general_sec_info",
    "columns": "11", "showbar": true, "cell_label_position": "Top", "label_width": 140 }
]
```

### manage_tab columns

`manage_tab` with `manage_action="add"` accepts `columns` as an integer from `1` to `3` or an explicit array of percentage width strings. Omitted `columns` defaults to `1`. Integer defaults are `1` → `["100%"]`, `2` → `["50%", "50%"]`, and `3` → `["34%", "33%", "33%"]`; explicit arrays can set widths such as `["67%", "33%"]`. Each section in the tab's `sections` array accepts a one-based `tab_column` (defaults to `1`) and is placed inside that column. Values outside the available columns return a validation error.

For `manage_tab` with `manage_action="update"`, `columns` changes the widths and count. Expanding adds empty columns. Shrinking fails if any removed column still contains a section.

`manage_section` with `manage_action="move"` accepts an optional one-based `tab_column` to move a section to another column in the same tab. It must be between `1` and the target tab's column count.

```json
[
  { "action": "manage_tab", "manage_action": "add", "name": "tab_administrator", "label": "Administrator", "columns": 2,
    "sections": [
      { "name": "administrator_sec_audit", "label": "Audit & Status", "tab_column": 1 },
      { "name": "administrator_sec_system", "label": "System", "tab_column": 2 }
    ] },
  { "action": "manage_tab", "manage_action": "update", "tab": "tab_general", "columns": ["67%", "33%"] },
  { "action": "manage_section", "manage_action": "move", "tab": "tab_general", "section": "general_sec_info", "tab_column": 2, "position": "last" }
]
```

### Tab & Section Positioning

The `position` field controls where a tab or section is inserted/moved.
Accepted values:
- `"last"` (default) — append after all existing siblings
- `"first"` — insert before all existing siblings
- `"before:<name>"` — insert immediately before the sibling whose `name` attribute or label matches `<name>`
- `"after:<name>"` — insert immediately after the matching sibling

You may also split `position` and the reference into two fields:

| Field | Value |
|-------|-------|
| `position` | `"before"` or `"after"` |
| `reference_tab` | name or label of the target tab (for manage_tab) |
| `reference_section` | name or label of the target section (for manage_section) |

Both forms are equivalent. Use whichever is clearer in context.

If the reference name is not found, the operation throws an error listing all available names — it never silently falls back to appending at the end.

To add a tab before `tab_administrator`, set `position` to `before:tab_administrator` or set `position` to `before` and `reference_tab` to `tab_administrator`. To move an existing tab instead, set `manage_action` to `move` and supply its name in `tab`.

## `structure_reference` — Structure Reference
```
<form>
  <tabs>
    <tab name="tab_general" id="{guid}" showlabel="true" locklevel="0">
      <labels><label description="General" languagecode="1033" /></labels>
      <columns>
        <column width="100%">
          <sections>
            <section name="general_sec_info" showlabel="true" columns="11">
              <labels><label description="Info" languagecode="1033" /></labels>
              <rows>
                <row>
                  <cell id="{guid}">
                    <labels><label description="Name" languagecode="1033" /></labels>
                    <control id="name" classid="{4273EDBD-AC1D-40d3-9FB2-095C621B552D}" datafieldname="name" />
                  </cell>
                </row>
              </rows>
            </section>
          </sections>
        </column>
      </columns>
    </tab>
  </tabs>
</form>
```

### Common Control ClassIds
- Text/String: {4273EDBD-AC1D-40d3-9FB2-095C621B552D}
- Lookup: {270BD3DB-D9AF-4782-9025-509E298DEC0A}
- OptionSet: {3EF39988-22BB-4f0b-BBBE-64B5A3748AEE}
- DateTime: {5B773807-9FB2-42db-97C3-7A91EFF8ADFF}
- Boolean: {B0C6723A-8503-4fd7-BB28-C8A06AC933C2}
- Money: {533B9E00-756B-4312-95A0-DC888637AC78}
- SubGrid: {E7A81278-8635-4d9e-8D4D-59480B391C5B}

## `manage_fields` — manage_fields

### Field item properties

The `fields` array accepts the following item properties for `add`, `update`, `add_header`, and `update_header`. For either add action, a field name string is also accepted when you want the defaults. Both update actions reject unsupported field-item keys and list the accepted keys in the error.

| Property | Value and effect |
|----------|------------------|
| `field` | Field logical name or display name. |
| `label` | Display label for the cell. |
| `visible` | Boolean. Controls cell visibility. |
| `disabled` | Boolean. Disables the control when true. |
| `showlabel`, `show_label`, or `showLabel` | Boolean. Sets `showlabel="true"` or `showlabel="false"` on the cell. |
| `hide_on_phone` | Boolean. Hides the cell on phones when true. |
| `locklevel` | Non-negative integer for the cell's `locklevel` attribute. Defaults to `0` on add. |
| `rowspan`, `colspan` | Integer cell spans. The default span is `1`. |

For body field `add` and `move`, put `position` on the operation object. Use `"first"`, `"last"`, `"before:<field>"`, or `"after:<field>"` to place the fields as a group. Use `move` to change the placement of existing body fields.

```json
{ "action": "manage_fields", "manage_action": "update",
  "tab": "tab_general", "section": "general_sec_info",
  "fields": [{ "field": "name", "show_label": false }] }
```

### Header operations

To add, update, or remove fields in the **form header** (the strip at the top of the form), use
`manage_action: "add_header"`, `"update_header"`, or `"remove_header"`.

**Do NOT use `"tab": "header"`** — the tool auto-routes `tab="header"` to `add_header`, but using
`manage_action: "add_header"` directly is clearer and always works.

### Add Header Fields
```json
{
  "action": "manage_fields",
  "manage_action": "add_header",
  "fields": [
    { "field": "v5_name" },
    { "field": "ownerid" },
    { "field": "statecode" },
    { "field": "statuscode" }
  ]
}
```

No `tab` or `section` required for header operations.

### Update Header Fields
```json
{
  "action": "manage_fields",
  "manage_action": "update_header",
  "fields": [{ "field": "ownerid", "visible": false }]
}
```

### Remove Header Fields
```json
{
  "action": "manage_fields",
  "manage_action": "remove_header",
  "fields": ["statecode", "statuscode"]
}
```

### Header Density & Flyout (`<form headerdensity="...">`)

To configure the root `<form headerdensity="...">` attribute (for example, turning off the header flyout via `HighReadOnlyValues`), use **`manage_form_properties`** (`manage_action: "update"`). Do not pass `header_density` or `show_header_flyout` on `manage_fields`.

- `header_density`: `"HighReadOnlyValues"` (high density read-only, header flyout off), `"HighWithControls"` (high density with flyout on), or `"Low"`. (`"HighReadOnly"` is accepted as an alias for `"HighReadOnlyValues"`.)
- `show_header_flyout`: boolean convenience option (`false` sets `headerdensity="HighReadOnlyValues"`, `true` sets `headerdensity="HighWithControls"`). Do not combine with `header_density` in the same operation.

```json
{
  "action": "manage_form_properties",
  "manage_action": "update",
  "header_density": "HighReadOnlyValues"
}
```

### Valid manage_action values for manage_fields
`add`, `update`, `move`, `remove`, `delete` (body fields). Both `manage_action: "remove"` and `manage_action: "delete"` require `tab` and `section` to identify the section containing the fields to remove. For `update`, either or both may be omitted to widen the search.
`add_header`, `update_header`, `remove_header` (header fields — no `tab`/`section` needed)

`delete` is an alias of `remove`. For body field moves, use `target_tab` and/or `target_section` when moving to another location. Omit them to move within the same section.

---

### manage_subgrid Operation
Use `manage_subgrid` instead of raw FormXML when adding, updating, or removing a subgrid.

### Add Subgrid
```json
{
  "action": "manage_subgrid",
  "manage_action": "add",
  "tab": "tab_lines",
  "section": "lines_sec_invoice_lines",
  "label": "Invoice Lines",
  "control_id": "v4_invoice_invoiceline",
  "relationship_name": "v4_invoice_invoiceline",
  "target_entity": "v4_invoiceline",
  "view_id": "{15b9a1e7-9c8c-475d-a775-2318d7a5e275}",
  "rows_per_page": 10,
  "rowspan": 10
}
```

Required: `tab`, `section`, `label`, `control_id`, `relationship_name`, `target_entity`.
Optional: `view_id` (auto-resolves the default active public view), `rows_per_page`, `rowspan`,
`enable_view_picker`, `enable_quick_find`, `position`.

### Update Subgrid
```json
{
  "action": "manage_subgrid",
  "manage_action": "update",
  "control_id": "v4_invoice_invoiceline",
  "view_id": "9e3cdca1-812a-4a10-9767-df0477649f24",
  "enable_view_picker": false,
  "rows_per_page": 25,
  "enable_quick_find": true
}
```

Pass `view_id` to change the default view. Update writes it to `ViewId` as an uppercase GUID in braces.
Pass `view_ids` as a JSON array of GUID strings or a comma-separated string to replace `ViewIds` explicitly.
When you disable the view picker or change the default view while the picker is disabled, omitting `view_ids` sets `ViewIds` to the effective default view.

### Remove Subgrid
```json
{
  "action": "manage_subgrid",
  "manage_action": "remove",
  "control_id": "v4_invoice_invoiceline"
}
```

### Bind / Update / Unbind Power Apps Grid Control on Subgrid
Use `manage_subgrid` with `manage_action="bind_control"`, `"update_control"`, or `"unbind_control"` for clean typed Power Apps Grid Control options (defaults `custom_control_name` to `Microsoft.PowerApps.PowerAppsOneGrid` and `form_factors` to `[0, 1, 2]`, while preserving native subgrid `<parameters>` and the OOB ReadOnly fallback).

Supported typed options include: `enable_dropdown_color`, `enable_status_icons`, `enable_type_icons`, `enable_status_column`, `enable_editing`, `disable_child_items_editing`, `enable_filtering`, `enable_sorting`, `enable_grouping`, `enable_aggregation`, `enable_column_moving`, `enable_multiple_selection`, `enable_range_selection`, `enable_jump_bar`, `enable_pagination`, `navigation_types_allowed`, `reflow_behavior`, `show_avatar`, `show_column_names_for_list_view`, `enable_banded_rows_for_list_view`, `number_of_list_columns`, `show_footer`, `show_column_headers`, `date_time_format`, `date_only_format`, `grid_customizer_control_full_name`, `nested_grid`, `form_factors`, `custom_control_name`, and `parameters`.

```json
[
  {
    "action": "manage_subgrid",
    "manage_action": "bind_control",
    "control_id": "Contacts_Subgrid",
    "enable_dropdown_color": true,
    "enable_editing": true,
    "enable_grouping": true,
    "reflow_behavior": "Reflow",
    "grid_customizer_control_full_name": "Contoso.ContactGridCustomizer"
  },
  {
    "action": "manage_subgrid",
    "manage_action": "update_control",
    "control_id": "Contacts_Subgrid",
    "enable_jump_bar": "auto",
    "form_factors": [2]
  },
  {
    "action": "manage_subgrid",
    "manage_action": "unbind_control",
    "control_id": "Contacts_Subgrid"
  }
]
```

## `form_pcf` — Web Resources, PCF Custom Controls, Related Navigation, Events & Specialized Controls

### manage_webresource Operation

Pass these operation objects in the `payload.operations` JSON array of `manage_ui(resource='form', action='update')`. They place existing HTML or image web resources (PNG, JPG, GIF, ICO, SVG) in the body of an entity form. The operation resolves the unique name in Dataverse on add or replacement and writes `Url` and `WebResourceId`. The form is validated against `schema://formxml` before saving and publishing.

### Add

```json
{
  "action": "manage_webresource",
  "manage_action": "add",
  "tab": "General",
  "section": "Preview",
  "webresource_name": "abiz_/html/PreviewXtl.html",
  "rowspan": 22,
  "data": "mode=mapping&embedded=true",
  "position": "last"
}
```

`tab` and `section` accept a name or label. Supply the resource's unique name in `webresource_name`, `url`, or `webresource`. Pass `data` as plain text. XML serialization escapes characters such as `&`.

| Optional property | Default or accepted values |
|---|---|
| `control_id` | Generated as `WebResource_<sanitized filename stem>`, with a numeric suffix when needed for uniqueness |
| `label` | The resource's display name, or its filename |
| `show_label` (alias `showlabel`) | `false` |
| `rowspan`, `colspan` | Positive integers. Defaults are `10` rows and `1` column |
| `visible`, `hide_on_phone` | `true`, `false` |
| `data`, `preload` | An optional string and an optional boolean |
| `pass_parameters`, `security`, `border`, `show_on_mobile_client` | `false` for each. `security: true` restricts cross-frame scripting |
| `scrolling` | `auto` (default), `yes`, or `no` |
| `position` | `first`, `last` (default), `before:<control_id>`, or `after:<control_id>`. An anchor must be in the destination section |

Images can also use `alt_text`, `height` and `width` (nonnegative integers), and these FormXML values:

- `size_type`: `StretchToFit`, `StretchMaintainAspectRatio`, `Original`, `Specific`
- `horizontal_alignment`: `Left`, `Right`, `Center`, `NotSet`
- `vertical_alignment`: `Top`, `Middle`, `Bottom`, `NotSet`

### Update

```json
{
  "action": "manage_webresource",
  "manage_action": "update",
  "control_id": "WebResource_PreviewXtl",
  "data": "mode=detail&embedded=true",
  "pass_parameters": true
}
```

Only supplied properties are patched. With `control_id`, supply `webresource_name` to replace the resource and resolve its new ID. Without `control_id`, the name selects the existing resource when it appears exactly once in the body. The same rule for selection by name applies to remove and move. Use the layout and parameter properties from add to change the selected control's settings.

### Remove

```json
{
  "action": "manage_webresource",
  "manage_action": "remove",
  "webresource_name": "abiz_/html/PreviewXtl.html"
}
```

`delete` is an alias for `remove`. Removing a control deletes its cell from the form. The Dataverse web resource can still be used elsewhere.

### Move

```json
{
  "action": "manage_webresource",
  "manage_action": "move",
  "control_id": "WebResource_PreviewXtl",
  "target_tab": "Details",
  "target_section": "Document Preview",
  "position": "after:description"
}
```

Supply `target_tab` and `target_section` by name or label to move across tabs. Omit `target_tab` to stay in the current tab. Omit both to reorder within the current section. If only `target_tab` is supplied, the destination tab must have a section with the source section's name. The control keeps its ID and settings.

### PCF custom controls on fields and subgrids

> **Tip**: For **Power Apps Grid Control (`Microsoft.PowerApps.PowerAppsOneGrid`)** on a subgrid, prefer `manage_subgrid` with `manage_action="bind_control"|"update_control"|"unbind_control"` (clean typed options like `enable_dropdown_color`, `enable_editing`, `reflow_behavior`, `grid_customizer_control_full_name`, `nested_grid`). Use `manage_custom_control` below for field PCFs or custom dataset PCFs with custom `property_sets`.

1. Call `inspect_metadata(resource='custom_controls')` in the form's environment. Filter by `name` with `name_match` set to `contains`, `prefix`, or `exact`. Use `kind=field` with a compatible `data_type` such as `SingleLine.Text`, or `kind=dataset` to find subgrid controls. Read the properties, dataset name, and property sets returned from the manifest.
2. Call `manage_ui(resource='form', action="detail")` to find the exact target `control_id` in the form. You may use `field` alone if it appears once. For a repeated field, supply the selected instance's `control_id`. A subgrid always requires `control_id`.
3. Call `manage_ui(resource='form', action='update')` with `entity_name`, the form GUID in `id`, and the array in `payload.operations`. Use the registered `name` from discovery as `custom_control_name`.

FormXML uses `0` for Phone, `1` for Tablet, and `2` for Web. These numbers are specific to FormXML. When a binding is active, clients without a selected PCF use an explicit default control entry.

The first example binds a field PCF for Web and the second binds a dataset PCF for Tablet and Web. Replace control, property, and dataset names with those from discovery and form detail.

```json
[
  {
    "action": "manage_custom_control",
    "manage_action": "bind",
    "control_id": "abiz_targetentity",
    "custom_control_name": "abiz_Abiz.Controls.EntityLookup",
    "form_factors": [2],
    "parameters": {
      "value": { "field": "abiz_targetentity" },
      "onlyAdvancedFind": { "value": true }
    }
  },
  {
    "action": "manage_custom_control",
    "manage_action": "bind",
    "control_id": "Contacts_Subgrid",
    "custom_control_name": "contoso_Controls.ContactGrid",
    "form_factors": [1, 2],
    "parameters": {
      "Items": {
        "source": "subgrid",
        "property_sets": { "HighlightColumn": { "field": "statuscode" } }
      }
    }
  }
]
```

- Use `{"field":"logical_name"}` for column mappings, or `{"value":false}` for an input literal. Supply `type` when a literal matches multiple manifest types. A field PCF can infer the primary binding if the manifest has exactly one compatible bound property and the remaining required inputs have defaults.
- A dataset inherits the subgrid's table, relationship, view and view picker. Property-set mappings refer to columns of the subgrid's table. Use the primary dataset name from discovery as the parameter key. Required secondary datasets must already have a binding on the form.
- Use `manage_action="update"` with the current `custom_control_name`, explicit `form_factors` and the parameters to patch. Existing parameters such as a PCF-specific view are preserved. For example, set `"parameters":{"onlyAdvancedFind":{"value":false}}` to patch the field example on Web.
- Use `manage_action="bind"` with `"replace":true` and the new component name to replace a different PCF on a requested device. Pass any required mappings for the new component.
- Use `manage_action="unbind"` with the target and device array to restore the default control on those devices. For example, `{"action":"manage_custom_control","manage_action":"unbind","control_id":"Contacts_Subgrid","form_factors":[2]}` removes only the Web binding. Omitting the device array removes all bindings when the target uses one PCF. If different devices use different PCFs, specify the devices.
- **PCF on BPF stage steps (PCF-to-BPF)**: On a Business Process Flow backing entity Main Form (for example `abiz_document_approval_bpf`), stage step `<control>` elements reference columns on the stage's target entity via `relationship="..."` and `id="<relationship>:<field>"`. Pass `control_id="<relationship>:<field>"` with `manage_custom_control` (`bind`, `update`, or `unbind`); when the same column appears in multiple stages with the same `control_id`, scope with `tab`, `section`, and/or `cell_id`. The tool resolves the stage target entity from the form table's relationship metadata to validate `parameters.*.field` types and preserves `relationship`, `isrequired`, and `disabled` on `<control>`:

```json
{
  "action": "manage_custom_control",
  "manage_action": "bind",
  "control_id": "bpf_abiz_document_abiz_document_approval_bpf:abiz_debug_context",
  "custom_control_name": "abiz_Abiz.Controls.GridCellCustomizer",
  "form_factors": [0, 1, 2],
  "parameters": {
    "value": { "field": "abiz_debug_context" }
  }
}
```

The usual backup, dry-run, publish, and undo flow applies to all three operations.

### Related Navigation

Call `manage_ui(resource='form', action='navigation_list', entity_name='account', id='<form GUID>')` and use the `navigation` array in `structuredContent` to show the current items for confirmation before making changes. Each entry has `id`, `type` (`relationship` or `system`), `relationshipName`, `label`, `area`, `sequence`, and `visible`. `relationshipName` is null for system entries. `area` and `sequence` can be null when neither metadata nor FormXML supplies a value.

The list combines relationship menu settings, available built-in items, and the form's explicit `Navigation/NavBar` items. FormXML overrides take precedence. Inherited relationships use the table-side menu settings, with `Details` mapped to `Info` and the menu order used as the sequence. The `<entity>_connection1` relationship uses `navConnections`. Built-in entries include `navAudit`, `navAsyncOperations`, `navProcessSessions`, and `navSPDocuments` when supported by the entity metadata. Record access and app settings can also affect what users see in the app.

Use `manage_navigation` with `manage_ui(resource='form', action='update')`. Put `relationship_name` or `nav_id` directly on a single-item operation, or supply a non-empty `items` array of selector objects. Use the exact relationship schema name or ID from `navigation_list`. Each item in a batch uses the same `manage_action`.

| `manage_action` | Effect |
|---|---|
| `hide` / `show` | Set `Show` to `false` / `true`. If the item is inherited, create a FormXML override using its metadata defaults. |
| `update` | Set any supplied `area`, `sequence` (non-negative integer), `label`, or `visible` (boolean). A `label` updates one `Titles/Title` entry. Use `language_code` to select its LCID, or omit it to use the organization base language. |
| `remove` | Remove the item's explicit FormXML override. An inherited item can reappear with its default settings. Use `hide` to keep it out of the Related menu. |

Dataverse FormXML defines `Show` on `NavBarByRelationshipItem`. For inherited `navAudit`, `navAsyncOperations`, and `navProcessSessions`, `manage_navigation` creates `NavBarByRelationshipItem` overrides using the `hardcoded_` relationship names from Dataverse form exports. The items still appear as `type="system"` in `navigation_list`. An existing `NavBarByRelationshipItem` is edited in place.

Custom `NavBarItem` links support `update` for `area`, `sequence`, and `label`. `hide`, `show`, and `update` with `visible` return an error for these links. Use `remove` to delete a custom link. For an inherited built-in item without a supported override mapping, such as `navSPDocuments`, the tool reports an error when asked to create an override.

```json
[
  {
    "action": "manage_navigation",
    "manage_action": "hide",
    "items": [
      {"relationship_name": "account_employees"},
      {"nav_id": "navConnections"},
      {"nav_id": "navAudit"},
      {"nav_id": "navAsyncOperations"}
    ]
  },
  {
    "action": "manage_navigation",
    "manage_action": "update",
    "relationship_name": "account_employees",
    "area": "Info",
    "sequence": 120,
    "label": "Employees",
    "language_code": 1033
  }
]
```

### manage_library and manage_event Operations
Use `manage_event` to attach or remove JavaScript handlers. Adding an event automatically ensures the
referenced library exists in `<formLibraries>`.

The FormXML schema requires root `<events>` to appear before `<formLibraries>`. The tool maintains that
order automatically.

### Add OnLoad Handler
```json
{
  "action": "manage_event",
  "manage_action": "add",
  "event_name": "onload",
  "function_name": "Namespace.onLoad",
  "library_name": "new_/js/account.js",
  "pass_execution_context": true,
  "target": "form"
}
```

Required for add: `event_name`, `function_name`, `library_name`.
Optional: `pass_execution_context` (default `true`), `parameters`, `enabled`, `target`.

Valid `event_name` values are `onload`, `onsave`, `onchange`, `ontabstatechange`, `onrecordselect`.
The tool accepts casing like `OnLoad` but writes the normalized lowercase value used by the form designer.

Accepted aliases: `library`, `libraryName`; `function`, `functionName`; `event`, `eventName`;
`passExecutionContext`.

### Update Event Handler In-Place
```json
{
  "action": "manage_event",
  "manage_action": "update",
  "event_name": "onload",
  "function_name": "Namespace.onLoad",
  "library_name": "new_/js/account.js",
  "enabled": false,
  "pass_execution_context": true,
  "target": "form"
}
```

Updates the matching handler in-place (preserving handler position, untouched flags, and sibling handlers). Also accepts `event_action: "update"` or top-level operation `action: "update_event"` / `"update_handler"`, optional `control_name` for `onchange`, `new_function_name`, `new_library`, and `parameters`. When multiple libraries define the same function name on the same event, `library_name` is required (ambiguous calls fail with 0 writes).

### Remove Event Handler
```json
{
  "action": "manage_event",
  "manage_action": "remove",
  "event_name": "onload",
  "function_name": "Namespace.onLoad",
  "library_name": "new_/js/account.js",
  "target": "form"
}
```

Omit `function_name` to remove the entire event entry.

### Add Library Only
```json
{
  "action": "manage_library",
  "manage_action": "add",
  "library_name": "new_/js/account.js"
}
```

### Specialized Form Controls & Form Designer Operations

Use these operation families in `payload.operations` to manage specialized MDA controls and Form Designer properties without raw XML:

- **`manage_quick_view`** (`add` | `update` | `move` | `remove`): requires `tab`, `section`, `lookup_field`, `related_entity`, `quick_form_id` (Quick View Form GUID or exact name). Optional: `control_id`, `label`, `show_label`, `rowspan`, `colspan`, `visible`, `position`.
- **`manage_form_component`** (`add` | `update` | `move` | `remove`): embeds an editable related Main Form (`MscrmControls.ModelForm.ModelFormControl`). Requires `tab`, `section`, `lookup_field`, and either `related_entity` + `related_form_id` (Main Form GUID or exact name) or `related_forms` (array of `{"entity":"...","form_id":"..."}` for polymorphic lookups). Optional: `control_id`, `label`, `form_factors` (default `[0,1,2]`), `rowspan`, `colspan`, `visible`, `position`. `move` accepts `control_id`, `target_tab`, `target_section`, `position`. Note: If the target Model-Driven App uses explicit form selection, also add the embedded related Main Form to the app via `manage_ui(resource='app', action='add_components')`; users also need read/write privileges on the related table to edit and save inline.
- **`manage_timeline`** (`add` | `update` | `move` | `remove`): adds/configures the single `notescontrol` Timeline. Optional: `control_id` (default `notescontrol`), `label`, `rowspan` (default `15`), `default_tab` (`Activities`|`Notes`|`Posts`), `show_activities`, `show_notes`, `show_posts` (mapped to XSD-valid `<UClientModules>` — avoid setting all three to `false` because UCI falls back to `Activities,Notes,Posts`), `show_persona` (`default`|`show`|`hide` → `<UClientShowPersona>`), `activities` (CSV or string array → `<UClientActivities>`; note: empty `<UClientActivities>` falls back to ALL native activity tables in UCI, so for Custom-Connector-only Timelines use the proven pattern `show_activities: true` + `activities: "fax"`), `remove_activities` (CSV or string array removed from `<UClientActivities>` and `<UClientActivityCardMap>`), `record_sources` (JSON string/object/array → `<UClientRecordSourcesJSON>`), `custom_connectors` (string/array/object → `<UClientCustomConnectors>`), `position`.
- **`manage_iframe`** (`add` | `update` | `move` | `remove`): requires `tab`, `section`, `url` (`http://` or `https://`). Auto-prefixes `IFRAME_` on `control_id`. Optional: `label`, `pass_parameters`, `security` (default `true`), `scrolling` (`auto`|`yes`|`no`), `border` (default `true`), `rowspan` (default `12`), `position`.
- **`manage_lookup`** (`update`): configures Lookup control parameters on an existing lookup field (`field` or `control_id`). Optional: `default_view_id`, `available_view_ids` (array or CSV), `disable_view_picker` (bool), `disable_mru` (bool), `disable_quick_find` (bool), `filter_relationship_name`, `dependent_attribute_name`, `dependent_attribute_type`, `allow_filter_off` (bool), `clear_filter` (bool).
- **`manage_form_properties`** (`update`): configures root `<form>` properties: `header_density` (`HighReadOnlyValues`|`HighWithControls`|`Low`; `HighReadOnly` alias maps to `HighReadOnlyValues`), `show_header_flyout` (bool — `false` → `HighReadOnlyValues`, `true` → `HighWithControls`), `show_image` (bool), `show_navigation_bar` (bool — sets root `<form shownavigationbar="true|false">` to show/hide the Related tab; alias: `show_navigation_items`), `max_width` (positive int in pixels, or `0`/`null` to clear).
- **`manage_spacer`** (`add` | `remove`): adds or removes an empty layout spacer cell in a section (`tab`, `section`, optional `rowspan`, `colspan`, `position` for `add`; `cell_id` or `tab`+`section` for `remove`).
- **`manage_timer`** (`add` | `update` | `move` | `remove`): adds/configures an SLA Timer control (`{9C5CA0A1-AB4D-4781-BE7E-89DF86AF5F51}`). Parameters: `failure_time_field`, `success_condition_name`, `success_condition_value`, `failure_condition_name`, `failure_condition_value`, `warning_condition_name`, `warning_condition_value`, `cancel_condition_name`, `cancel_condition_value`, `pause_condition_name`, `pause_condition_value`.
- **`manage_kb_search`** (`add` | `update` | `move` | `remove`): adds/configures a Knowledge Base Search control (`{F093D5E1-76C1-43D9-82A1-493860514454}`). Optional: `search_for_auto_suggestions_using` (`title` etc.), `filter_results`, `allow_changing_filters_on_search`, `show_rating_using`, `number_of_results`, `show_contextual_actions`, `action_list`, `select_default_language`, `select_default_language_cbo`.

### Tab, Section, Subgrid, Fallback & Copy Enhancements
- **Tab `content_type`**: pass `"content_type": "singleComponent"` on `manage_tab` (`add` or `update`) for full-page component tabs (e.g. a single subgrid/PCF filling the tab); pass `"default"` to clear.
- **Section `cell_label_alignment` & `is_reference_panel`**: pass `"cell_label_alignment": "Left"|"Right"|"Center"` and `"is_reference_panel": true|false` on `manage_section` (`add` or `update`).
- **Subgrid enhancements**: `relationship_name` is now optional on `manage_subgrid` (`add`) — omit it for **All Record Types** subgrids. Also supports `auto_expand` (`Fixed`|`Auto`), `chart_grid_mode` (`Grid`|`Chart`|`All`), `enable_chart_picker` (bool), `visualization_id` (GUID), `team_template_id` (GUID), `show_label` (bool), `colspan` (int), `view_ids`, and `manage_action: "move"` (`control_id`, `target_tab`, `target_section`, `position`).
- **Fallback Form flag**: pass `"is_fallback": true|false` in `manage_ui(resource='form', action='set_roles', id=<guid>, payload={...})` (with or without `role_ids`). Disabling fallback on the last active fallback Main Form is blocked.
- **Copy / Save As Form**: `manage_ui(resource='form', action='copy', id=<sourceFormGuid>, solution_name=<optional>, payload={"new_name": "Account Copy", "description": "..."})` clones a Main (2), Quick View (6), Quick Create (7), or Card (11) form cleanly.

### After Making Changes
- Use the dedicated manage_ui(resource='form') tool to apply changes
- manage_ui(resource='form') auto-handles: backup > validate > update > publish
- Verify the form loads correctly in the browser

## `timeline_custom_connector` — Timeline Custom Connector (`IRecordSource`) Guide

### Form Wiring (All via MCP)
1. Deploy the generic JS connector WebResource (`<prefix>_/js/<connector>.js`) and per-table JSON config WebResource (`<prefix>_/js/<connector>_<entity>.config.js`) to Dataverse via `manage_assets(resource='webresource', action='create'|'update')`, and declare a WebResource dependency (`<connector>.js` → `<entity>.config.js`) so Dataverse tracks dependencies and prevents accidental deletion or missing files on solution export.
2. Add the JS connector to `<formLibraries>` via `manage_library(manage_action='add', library_name='<prefix>_/js/<connector>.js')`.
3. Configure `manage_timeline` (`add` or `update`) with:
   - `record_sources`:
     ```json
     {
       "recordSources": [
         {
           "name": "<prefix>_/js/<connector>.js",
           "constructor": "<Namespace.ClassName>",
           "configurationPath": "/WebResources/<prefix>_/js/<connector>_<entity>.config.js"
         }
       ]
     }
     ```
   - **Live-proven `configurationPath` rules**:
     - Exact JSON key is `"configurationPath"` (optional). Using `"config"` or `"configPath"` is silently ignored by UCI and `init(context, config)` receives `undefined`.
     - `"configurationPath"` **must start with `/WebResources/`** (unlike `"name"`, which omits `/WebResources/`). Dataverse fetches the file, runs `JSON.parse()`, and passes the parsed object as the 2nd parameter `config` to `init(context, config)`.
     - **Best practice**: Keep the JS connector (`name`) 100% generic (no hardcoded entity/column names) and store per-table JSON configuration in its own WebResource referenced via `configurationPath`.
   - **Proven Custom-Connector-only pattern** (suppresses both `Enter a note...` and duplicate native Activity cards): set `show_activities: true` (`<UClientModules>Activities</UClientModules>`) and **`activities: "fax"`** (an unused OOB activity with 0 records).
   - **UCI fallback traps to avoid**:
     - Empty `<UClientModules></UClientModules>` (`show_activities=false, show_notes=false, show_posts=false`) causes UCI to fall back to default `Activities,Notes,Posts` (re-showing `Enter a note...`).
     - Empty `<UClientActivities></UClientActivities>` (e.g. `activities: []` / `activities: ""` or removing the last activity via `remove_activities`) causes UCI to fall back to **ALL** native activity tables enabled, re-showing native OOB cards and duplicating Custom Connector cards.
   - Optional: `show_persona: "default" | "show" | "hide"` (`<UClientShowPersona>`).
4. Enable `msdyn_TimelineModernization = true` ("Enable a modern Timeline control experience") on the target Model-Driven App:
   `manage_ui(resource='app', action='set_setting', name='<app_unique_name>', payload={'setting_name':'msdyn_TimelineModernization','value':true})`

### Exact JS `IRecordSource` Contract (Microsoft UCI / `SecondaryRecordSource`)
- **Required methods**: `init(context, config)`, `getRecordSourceInfo()` (`return { name: "<ModuleName>" }`), `getFilterDetails(filter)`, `getRecordsData(request, filter)`, `getRecordUX(recordData, recordState)`, optional `getRecordCreate()`.
- **Prevent ID collision / silent deduplication**: When querying a Dataverse Activity table that could also appear natively, prefix `id` (e.g., `"cc_" + row.activityid`); otherwise UCI deduplicates by GUID and hides the custom card.
- **Paging & sorting**: Read `request.lastItem` (not `request.pageNumber`) and `request.isAscending`; return `{ requestId: request.requestId, records, filtersData }`.
- **Parent record ID & display name**: Read ID from `context.page?.entityId || context.mode?.contextInfo?.entityId || context.parameters?.tableContext?.entityId` (strip `{}`), and read display name via `context.page?.entityRecordName` or `context.webAPI.retrieveRecord(...)`. Do not use deprecated `Xrm.Page`.
- **Card UX (`getRecordUX`)**:
  - Return `{ id, moduleName, accessibleName, sortDateValue, icon: { type: 205, accessibleName }, bubbleIcon, header: { components }, body: { components }, footer: { components }, commands }`.
  - `context.factory.createElement` supports `"CONTAINER"`, `"Label"`, and `"IMG"`.
  - For bold key-value layouts: use `"CONTAINER"` (`display: "flex", flexWrap: "wrap"`) containing a bold `"Label"` (`fontWeight: "700"`) + value `"Label"`.
  - For colored semantic icons and channel pill badges: use inline SVG data URIs (`data:image/svg+xml;utf8,...`) inside `"IMG"`; place a `20x20` icon in `header` too so it stays visible even when `UClientShowPersona = hide`.
  - **`commands` schema**: `[{ iconType: 203 | 205, label, command, commandType: "HYPERLINK", href }]` — do NOT use `commandName`/`onClick` (invalid command objects cause cards to fail silently).

