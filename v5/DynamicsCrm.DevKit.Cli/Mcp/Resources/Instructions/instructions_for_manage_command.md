# Modern command bar commands with `manage_commanding(resource='command')`

## `create` — Create

```json
{"resource":"command","action":"create","entity_name":"account","solution_name":"MySolution",
 "payload":{"app_name":"Sales Hub","location":"form","label":"Review","onclick_type":"javascript",
 "javascript_webresource":"prefix_/review.js","javascript_function":"Example.review","sequence":100}}
```

For create, `scope` defaults to `app` and requires `app_id` or `app_name`. For `table` scope supply `entity_name` and omit the app fields. For `global` scope omit both the entity and app fields. Passing `solution_name` adds the created/updated `appaction` record(s) (including flyout/split-button container, group, and child items) to the unmanaged solution using the environment's dynamic `appaction` solution component type from `solutioncomponentdefinition`.

Locations are `form`, `main_grid`, `sub_grid`, `associated_grid`, `quick_form`, `global_header`, and `dashboard`. Click types are `none`, `javascript`, and `formula`.
For `onclick_type='formula'`, supply the same-app Component Library reference (`formula_component_library_id`, `formula_component_name`, `formula_function_name`). These fields store references, not raw Power Fx body text — raw formulas in `powerfx_formula` or name fields are rejected with Command Designer guidance, and cross-app library bindings are rejected without overwriting existing `onclick`.
For `javascript` commands (`create`, `update`, `add_split_button`, `update_split_button`, `add_flyout_item`, or inside `items[]`), pass `javascript_parameters` as a JSON array of `CrmParameter` strings (`"PrimaryControl"`, `"SelectedControl"`, `"FirstPrimaryItemId"`, `"SelectedControlSelectedItemIds"`, `"SelectedControlSelectedItemReferences"`, ...) and/or typed static objects (`{"type":"string"|"bool"|"int"|"decimal","value":...}` or `{"string":"..."}`). Omitting it defaults to `["PrimaryControl"]` on `form` and `["SelectedControl","SelectedControlSelectedItemIds"]` on grids. Pass `[]` for zero parameters. Before wiring a JS command, verify the JS web resource exists and inspect its source (local workspace or `manage_assets(resource='webresource', action='detail')`) to confirm `javascript_function` exists and map exact `javascript_parameters` (pass `[]` for 0-arg functions; ask the user if minified or ambiguous).

## `update` — Update

```json
{"resource":"command","action":"update","id":"11111111-1111-1111-1111-111111111111",
 "payload":{"label":"Review account","tooltip_title":"Review","sequence":110,"expected_version":"123456"}}
```

Pass `payload.expected_version` (`versionnumber` from `detail`) to enforce optimistic concurrency before updating.

## `revert` — Revert Managed Command

Use `manage_commanding(resource='command', action='revert', id='<appaction-guid>')` (with optional `solution_name`) to remove the Active customization layer on a managed Microsoft `appaction` via `RemoveActiveCustomizations` (removing it from `solution_name` first if present) and re-publish the table.

## `delete` — Delete

Use `manage_commanding(resource='command', action='delete')` to remove an unmanaged Dataverse `appaction`, including migrated and Enhanced Migrated commands. A real `appaction` GUID is sufficient. Use `action='list'` with the appropriate scope and `include_children=true`, or `action='detail'`, to inspect commands before deleting them.

```json
{"resource":"command","action":"delete","id":"11111111-1111-1111-1111-111111111111"}
```

Top-level `id` takes precedence. Without it, supply an exact `payload.label` or `payload.uniquename` and `payload.location`. If more than one record matches, use a GUID. Name lookup includes hidden and inactive records. Supply the scope and app selectors in `payload` and `entity_name` at the top level.

| Scope | Selectors besides `label` or `uniquename` and `location` |
| --- | --- |
| `app` | `app_id` or `app_name` (display or unique name). Supply `entity_name` for an app command on a specific table. Omit it for a command across that app. |
| `table` | `entity_name` (display or logical name). Omit the app fields to select a row whose `appmoduleid` is null. |
| `global` | Omit `entity_name` and both app fields to select a row with no app or table context. |

When `scope` is omitted, the lookup selects `app` if an app is supplied, `table` if only a table is supplied, or `global` if neither is supplied. `origin` and `name_filter` are list filters and do not restrict deletion.

## `dependencies_publishing` — Dependencies and publishing

Live `delete` and `remove_flyout_item` follow the MCP Elicitation confirmation policy, save a fail-closed JSON backup of deleted `appaction` and exclusive `appactionrule` records (`backupPath`), and emit MCP progress notifications. For deletion the tool checks the entire child tree, including flyout and split button groups. A managed target or child blocks deletion (including managed flyout items in `remove_flyout_item`). Rules used only by the commands being deleted are removed first. Shared rules remain available to the other commands that use them. A managed rule that would need to be deleted also blocks the operation. The rule and command deletes run in one transaction, with children deleted before parents.

After deletion (`delete` and `remove_flyout_item`), the tool publishes the table linked through `contextentity`, if present. If the publish fails, the response reports that the deletion succeeded and points to `manage_admin(resource='publish')` to retry publishing. The MCP server's dry-run mode validates target existence, managed status, and exclusive rules when connected, then previews without deleting or publishing records.

## `visibility` — Browse and change visibility

- `list` accepts `entity_name` and payload filters `scope`, `location`, `app_name`, `origin`, `action_type`, and `name_filter`. Set `include_rules` or `include_children` to `true` to inspect related records. `max_records` is an integer.
- `detail` accepts an appaction GUID in `id`, or `payload.label` with context (`entity_name`, `payload.location`, and optional `payload.scope`).
- `hide` and `show` accept `id` or `payload.label` with `payload.location`. For app or table context, supply `entity_name`. For an app override, identify the app in `payload.app_id` or `payload.app_name`.
- **Batch `hide`/`show` (`payload.items[]`):** Pass `payload.items` (array of command target objects accepting `id`, `entity_name`, `label`/`name`, `uniquename`, `location`, `scope`, `app_id`, `app_name`, `solution_name`) to process multiple commands in one call. Items inherit top-level `entity_name`/`solution_name` and payload-level `app_id`/`app_name`/`location`/`scope` unless overridden. Batch defaults: `payload.continue_on_error=true`, `payload.publish=false` (pass `publish: true` to publish affected targets **once** at the end). Returns a compact summary (`status`, `total`, `succeeded`, `failed`, `published`, `results[]`).

```json
{"resource":"command","action":"hide","entity_name":"account","solution_name":"MySolution",
 "payload":{"app_name":"Sales Hub","location":"sub_grid","publish":true,"items":[
   {"name":"Delete"},
   {"name":"Add Existing","location":"associated_grid"},
   {"id":"11111111-1111-1111-1111-111111111111"}
 ]}}
```
- `set_visibility` updates command visibility independently of `onclick` (`visibility_type`: `none`, `formula`, or `classic`; for `formula` supply same-app `visibility_component_library_id`, `visibility_component_name`, `visibility_function_name`; preserves existing JS onclick).
- `list_rules` searches existing `appactionrule` records (optional `name_filter`, `rule_type`: `enable`|`display`, `max_records`) returning `ruleId`, `name`, `uniqueName`, `type`, `definition`.
- `associate_rule` attaches an existing OOB `appactionrule` (`payload.rule_id`) to a target `appaction` (`id`) via `appaction_appactionrule_classicrules`, sets `visibilitytype=Classic` when currently `None`, preserves existing JS onclick, and publishes unless `payload.publish=false`.
- `create_rule`, `update_rule`, `delete_rule` manage classic `appactionrule` records (`rule_type`: `enable`|`display`, JSON-only `{...}` `rule_definition` — Dataverse rejects XML and restricts creating new `appactionrule` records to Microsoft first-party solutions; custom orgs should reuse OOB rules via `list_rules` + `associate_rule`, use Power Fx visibility in Command Designer, or use classic `resource='ribbon'`). Shared or managed rules are disassociated rather than deleted by `delete_rule`; other rules and JS onclick are preserved.
- `create_group`, `update_group`, `reorder_group`, `delete_group` manage standalone Groups (`appaction` `type=3`) via `parent_appaction_id`, `sequence`, and `button_sequence_priority`. `location` is create-only (blocked on update), parent cycles and invalid containers are blocked, child commands are preserved on reorder, and `delete_group` refuses deletion while child commands remain (no implicit cascade).

## `flyout_split` — Flyout and split buttons

```json
{"resource":"command","action":"add_flyout","entity_name":"account",
 "payload":{"app_name":"Sales Hub","location":"form","label":"Actions",
 "items":[{"label":"Review","onclick_type":"javascript","javascript_webresource":"prefix_/review.js",
 "javascript_function":"Example.review","sequence":"10000"}]}}
```

- `add_flyout` and `add_split_button` require app, table, location, label, and a non-empty `payload.items` array. For `add_split_button`, set the main click handler with the payload-level click fields.
- Each item requires a string `label`. Optional item fields are strings too: `onclick_type`, `javascript_webresource`, `javascript_function`, and `sequence`. Payload-level `sequence` is an integer.
- `update_flyout` and `update_split_button` use the container's `id` and payload metadata such as `label`, icons, tooltips, or `sequence`. A split button also accepts click fields.
- `add_flyout_item` uses `payload.flyout_command_id`, `payload.label`, and optional click fields and integer `payload.sequence`. `remove_flyout_item` uses the child command's top-level `id`.
- After flyout or split button changes, publish the affected table with `manage_admin(resource='publish', target=...)` if needed.
