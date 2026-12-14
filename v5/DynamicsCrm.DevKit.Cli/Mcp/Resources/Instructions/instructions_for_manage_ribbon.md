# manage_commanding(resource='ribbon'): classic RibbonDiffXml operations

## `operation_contract` — Operation contract

Use `manage_commanding(resource='ribbon')` for classic ribbon customizations; `manage_commanding(resource='command')` manages modern appaction commands. First use `buttons` or `detail` for the entity to inspect existing controls and obtain IDs. Verify JS and image web resources with `manage_assets(resource='webresource')`. Do not invent IDs, names, functions, or operation fields.

Use tool-level `action='update'` and a non-empty JSON array in `payload.operations`. Each operation has its own `action`. JSON property names below are case-sensitive. Operations execute in array order.

```json
{"resource":"ribbon","action":"update","entity_name":"account",
 "payload":{"operations":[{"action":"add_flyout_static","surface":"main_grid","label":"Actions",
 "items":[{"label":"Review","library":"prefix_/review.js","function":"Example.review",
 "enable_library":"prefix_/review.js","enable_function":"Example.canReview",
 "dependency_libraries":["prefix_/shared.js"]}]}]}}
```

`surface` is `form`, `main_grid`, or `sub_grid`. JS `library` and `enable_library` are web resource names; `function` is the click handler and `enable_function` is the enable-rule handler. Resource names resolve by display name first, then logical/unique/schema name; ambiguous matches fail.

- `add_button`: required `surface`, `label`, `library`, `function`, and either `enable_library`+`enable_function` or at least one structured/platform rule (`enable_rules`, `display_rules`, `platform_enable_rules`). Optional `parameters` (click JS parameter list), `enable_parameters` (CustomRule parameter list; defaults to click `parameters`), `translations` (e.g. `{"1033":"Approve","1066":"Duyệt"}`), `tooltip_title_translations`, `tooltip_description_translations`, `dependency_libraries`, `modern_image` (image web resource), `tooltip_title`, `tooltip_description`, `sequence` (integer; default 85). On `main_grid` or `sub_grid` only, `selection_min` and `selection_max` are optional nonnegative integers for a selection count rule; minimum must not exceed maximum. These selection fields are supported on add, not update.
- `update_button`: identify a custom button using `button_id` or `label`. With `button_id`, `label` is the new label; when using `label` to identify it, use `new_label` to rename. Supply at least one of the new label, `translations`, `tooltip_title_translations`, `tooltip_description_translations`, `library`, `function`, `parameters`, `enable_library`, `enable_function`, `enable_parameters`, `enable_rules`, `display_rules`, `platform_enable_rules`, `dependency_libraries`, `modern_image`, `tooltip_title`, `tooltip_description`, or `sequence`. Updating OOB buttons is unsupported.
- `hide_button`, `show_button`: require `button_id` from `buttons`; work with OOB or custom buttons. For custom buttons hide uses an always-disabled enable rule; for OOB it adds a HideCustomAction.
- `uncustomise_button`: requires `button_id`. Removes any unmanaged `HideCustomAction` or `CustomAction` for that button along with unreferenced `CommandDefinition`, `EnableRule`/`DisplayRule`, and `LocLabel` entries (restoring OOB behavior cleanly; idempotent).
- `add_split_button`: required `surface`, `label`, `library`, `function`, non-empty `items` array, and either `enable_library`+`enable_function` or at least one structured/platform rule (`enable_rules`, `display_rules`, `platform_enable_rules`). The handler fields describe the split button's main action. Each item requires `label`, `library`, `function`, and either `enable_library`+`enable_function` or structured/platform rules; optional item fields are `parameters`, `enable_parameters`, `enable_rules`, `display_rules`, `platform_enable_rules`, `translations`, `tooltip_title_translations`, `tooltip_description_translations`, `dependency_libraries`, `modern_image`, `tooltip_title`, `tooltip_description`, `sequence`. Parent optional fields are `parameters`, `enable_parameters`, `enable_rules`, `display_rules`, `platform_enable_rules`, `translations`, `tooltip_title_translations`, `tooltip_description_translations`, `dependency_libraries`, `modern_image`, `tooltip_title`, `tooltip_description`, and `sequence` (default 85).
- `add_flyout_static`: required `surface`, `label`, and non-empty `items` array. Each item has the same required and optional fields as an `add_split_button` item. Parent optional fields: `enable_rules`, `display_rules`, `platform_enable_rules`, `translations`, `tooltip_title_translations`, `tooltip_description_translations`, `modern_image`, `tooltip_title`, `tooltip_description`, `sequence` (default 85).
- `update_split_button`: identify by `split_button_id` or `label`; `update_flyout_static`: identify by `flyout_id` or `label`. With an ID, `label` is the new label; when identifying by label, use `new_label` to rename. Both accept `translations`, `tooltip_title_translations`, `tooltip_description_translations`, `enable_rules`, `display_rules`, `platform_enable_rules`, `modern_image`, `tooltip_title`, `tooltip_description`, `sequence`, and `items` updates. The split button also accepts `library`, `function`, `parameters`, `enable_library`, `enable_function`, `enable_parameters`, and `dependency_libraries` for its main action. Each item update identifies an existing item by `item_label` and can set `label` (new label), `translations`, `tooltip_title_translations`, `tooltip_description_translations`, `enable_rules`, `display_rules`, `platform_enable_rules`, `modern_image`, `tooltip_title`, `tooltip_description`, `sequence`, `library`, `function`, `parameters`, `enable_library`, `enable_function`, `enable_parameters`, or `dependency_libraries`. These item updates do not add new items.
- `hide_flyout_item`, `show_flyout_item`: require `item_label` and either `flyout_id` or `flyout_label` for an existing flyout anchor. These operations target the item's generated button and toggle its always-disabled rule.

### Pre-check JS functions and parameter mapping

Before calling `add_button`, `add_split_button`, `add_flyout_static`, or changing JS handlers on `update_*`:
1. Verify the JS web resource exists and inspect its JS source (from the local workspace if present, or via `manage_assets(resource='webresource', action='detail')`) to confirm both the click `function` and `enable_function` exist with exact spelling/namespace.
2. Inspect each function's parameter list and body separately (click vs enable) and pass explicit `parameters` and `enable_parameters` matching the actual signature:
   - 0-argument function `()` → pass `[]` explicitly (omitting falls back to Smart Defaults: `["PrimaryControl"]` on `form`, `["SelectedControl","SelectedControlSelectedItemIds"]` on `main_grid`/`sub_grid`).
   - Map each argument to the matching `CrmParameter` (`"PrimaryControl"` for `formContext`/`primaryControl`, `"SelectedControl"` for `gridControl`, `"SelectedControlSelectedItemIds"` for GUID array, `"SelectedControlSelectedItemReferences"` for `{Id, Name, TypeName}` array, `"SelectedControlSelectedItemCount"` for count, `"PrimaryEntityTypeName"`/`"SelectedEntityTypeName"` for table name, `"FirstPrimaryItemId"`/`"FirstSelectedItemId"` for single record ID) or typed static object (`{"string":...}`, `{"bool":...}`, `{"int":...}`, `{"decimal":...}`).
   - If the click and enable functions take different arguments, specify `parameters` and `enable_parameters` independently.
3. If the JS is minified or a static parameter value cannot be inferred safely, ask the user before calling `update`.

### Structured rules, platform rules, and translations

- `platform_enable_rules`: array of OOB App Ribbon enable rule IDs (`"Mscrm.ShowOnGridAndQuickAction"`, `"Mscrm.ShowOnGrid"`, `"Mscrm.ShowOnQuickAction"`).
- `enable_rules` / `display_rules`: arrays of structured rule objects with `kind` (and optional `default` / `invert` booleans). Supported kinds:
  - `FormStateRule` (Enable & Display): `state` (`Create`, `Existing`, `ReadOnly`, `Disabled`, `BulkEdit`)
  - `ValueRule` (Enable & Display): `field`, `value`
  - `EntityPrivilegeRule` (Display-only): `privilege_type` (`Create|Read|Write|Delete|Assign|Share|Append|AppendTo`), `privilege_depth` (`None|Basic|Local|Deep|Global`), optional `entity_name`, `applies_to` (`PrimaryEntity|SelectedEntity`)
  - `RecordPrivilegeRule` (Enable-only): `privilege_type`, optional `applies_to` (`PrimaryEntity`)
  - `SelectionCountRule` (Enable-only): `minimum`, `maximum`, optional `applies_to`
  - `CustomRule` (Enable-only): `library`, `function`, optional `parameters`
  - `OrRule` (Enable & Display): `or` array of >= 2 branches (each a rule object or non-empty array of rule objects; no nested `OrRule`)
- `translations` (plus `tooltip_title_translations`, `tooltip_description_translations`): JSON object mapping positive integer LCID strings to localized text (e.g. `{"1033":"Approve","1066":"Duyệt"}`). On `update_button`, `update_split_button`, and `update_flyout_static`, existing LCID titles are preserved and merged.

### JavaScript dependency libraries

Set `dependency_libraries` to an ordered array of existing JavaScript web resource display names or unique names. Unique names can be passed with or without the `$webresource:` prefix. Each distinct library produces an `isNaN` `CustomRule` with `Default="true"` and an `isNaN` `JavaScriptFunction` before the main handlers. List prerequisite libraries first. Set the array separately for each split button action or menu item that needs dependencies. This lets a `main_grid` or `sub_grid` button load dependencies when no form has been opened.

On updates, supplying `dependency_libraries` replaces the current preload list. Omit the field to keep that list, or supply `[]` to clear it.

The tool validates XSD and pre-publish semantic rules (empty rules, invalid `OrRule`, invalid JS identifiers, bare `$webresource:`, invalid `Url` parameters), backs up, imports (with automatic retry on `0x8004f00e` customization locks), then publishes. By default (`payload.publish_scope='all'`), it starts PublishAll asynchronously; follow the returned wait/poll instructions using `inspect_diagnostics(resource='system_jobs')` before reading back with `buttons` or `detail`. Set `payload.publish_scope='entity'` (supported on both `update` and `undo`) for a faster targeted `PublishXml` (`<entities>` + `<ribbons>`) with post-publish layer verification and conditional re-import if the layer is stale. Pass the returned `backupPath` in `payload.backup_path` for `action='undo'` (cross-environment backups are hard-blocked). On update, `payload.ribbonxml` accepts inline RibbonDiffXml or a file path and preserves existing elements absent from the patch. `payload.operations` takes precedence when both are supplied. `list`, `buttons`, `detail`, and `dry_run` read published `ribbondiffs`/`ribboncommands`/`ribbonrules` without mutating the org and enrich OOB buttons with managed `$LocLabels:` and `managedSolutionName` provenance.
