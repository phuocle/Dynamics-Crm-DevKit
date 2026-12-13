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

- `add_button`: required `surface`, `label`, `library`, `function`, `enable_library`, `enable_function`. Optional `parameters` (click JS parameter list), `enable_parameters` (CustomRule parameter list; defaults to click `parameters`), `dependency_libraries`, `modern_image` (image web resource), `tooltip_title`, `tooltip_description`, `sequence` (integer; default 85). On `main_grid` or `sub_grid` only, `selection_min` and `selection_max` are optional nonnegative integers for a selection count rule; minimum must not exceed maximum. These selection fields are supported on add, not update.
- `update_button`: identify a custom button using `button_id` or `label`. With `button_id`, `label` is the new label; when using `label` to identify it, use `new_label` to rename. Supply at least one of the new label, `library`, `function`, `parameters`, `enable_library`, `enable_function`, `enable_parameters`, `dependency_libraries`, `modern_image`, `tooltip_title`, `tooltip_description`, or `sequence`. Updating OOB buttons is unsupported.
- `hide_button`, `show_button`: require `button_id` from `buttons`; work with OOB or custom buttons. For custom buttons hide uses an always-disabled enable rule; for OOB it adds a HideCustomAction.
- `add_split_button`: required `surface`, `label`, `library`, `function`, `enable_library`, `enable_function`, and non-empty `items` array. The handler fields describe the split button's main action. Each item requires `label`, `library`, `function`, `enable_library`, and `enable_function`; optional item fields are `dependency_libraries`, `modern_image`, `tooltip_title`, `sequence`. Parent optional fields are `dependency_libraries`, `modern_image`, `tooltip_title`, `tooltip_description`, and `sequence` (default 85).
- `add_flyout_static`: required `surface`, `label`, and non-empty `items` array. Each item has the same required and optional fields as an `add_split_button` item. Parent optional fields: `modern_image`, `tooltip_title`, `tooltip_description`, `sequence` (default 85).
- `update_split_button`: identify by `split_button_id` or `label`; `update_flyout_static`: identify by `flyout_id` or `label`. With an ID, `label` is the new label; when identifying by label, use `new_label` to rename. Both accept `modern_image`, `tooltip_title`, `tooltip_description`, `sequence`, and `items` updates. The split button also accepts `library`, `function`, `enable_library`, `enable_function`, and `dependency_libraries` for its main action. Each item update identifies an existing item by `item_label` and can set `label` (new label), `modern_image`, `tooltip_title`, `sequence`, `library`, `function`, `enable_library`, `enable_function`, or `dependency_libraries`. These item updates do not add new items.
- `hide_flyout_item`, `show_flyout_item`: require `item_label` and either `flyout_id` or `flyout_label` for an existing flyout anchor. These operations target the item's generated button and toggle its always-disabled rule.

### JavaScript dependency libraries

Set `dependency_libraries` to an ordered array of existing JavaScript web resource display names or unique names. Unique names can be passed with or without the `$webresource:` prefix. Each distinct library produces an `isNaN` `CustomRule` with `Default="true"` and an `isNaN` `JavaScriptFunction` before the main handlers. List prerequisite libraries first. Set the array separately for each split button action or menu item that needs dependencies. This lets a `main_grid` or `sub_grid` button load dependencies when no form has been opened.

On updates, supplying `dependency_libraries` replaces the current preload list. Omit the field to keep that list, or supply `[]` to clear it.

The tool validates XSD and pre-publish semantic rules (empty rules, invalid `OrRule`, invalid JS identifiers, bare `$webresource:`, invalid `Url` parameters), backs up, imports, then publishes. By default (`payload.publish_scope='all'`), it starts PublishAll asynchronously; follow the returned wait/poll instructions using `inspect_diagnostics(resource='system_jobs')` before reading back with `buttons` or `detail`. Set `payload.publish_scope='entity'` for a faster targeted `PublishXml` on just the updated table. Pass the returned `backupPath` in `payload.backup_path` for `action='undo'` (cross-environment backups are hard-blocked). On update, `payload.ribbonxml` accepts inline RibbonDiffXml or a file path and preserves existing elements absent from the patch. `payload.operations` takes precedence when both are supplied. `buttons` and `detail` read published `ribbondiffs`/`ribboncommands`/`ribbonrules` without mutating the org and enrich OOB buttons with managed `$LocLabels:` and `managedSolutionName` provenance.
