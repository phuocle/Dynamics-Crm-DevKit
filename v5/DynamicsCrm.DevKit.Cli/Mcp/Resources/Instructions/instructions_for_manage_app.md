# Instructions for manage_ui(resource='app')

Use `manage_ui(resource='app')` for model-driven app metadata, navigation, security roles, settings, and table, system view, form, chart, and dashboard membership.

## `app_settings` — App Security Roles & App Settings

### App Security Roles

```json
{"resource":"app","action":"get_roles","id":"11111111-1111-1111-1111-111111111111"}
```

```json
{"resource":"app","action":"set_roles","id":"11111111-1111-1111-1111-111111111111","payload":{"role_ids":["22222222-2222-2222-2222-222222222222"]}}
```

Both actions accept `id` or `name`. `get_roles` returns all explicit app role associations, including each role's GUID, name, and Business Unit GUID. `set_roles` replaces configurable associations with the `role_ids` array and preserves existing System Administrator and System Customizer associations, identified by their stable role template GUIDs. Discover role IDs with `manage_admin(resource='role', action='list')`. An explicit `[]` clears configurable associations while retaining those system roles. A missing array, invalid or duplicate GUID, or unknown role returns an error before any write.

Results include `roles` (current assignments), `requestedRoles`, `rolesAdded`, `rolesRemoved`, `rolesKept`, and `systemRolesPreserved`. `requestedRoles` includes the preserved system roles. Server dry-run returns the proposed difference and `status="not_executed"` when changes are needed. Repeating an already applied list returns `status="no_changes"`. Writes use a single transaction through `appmoduleroles_association` and then read back the assignments. Failed post-write verification reports that changes were saved and directs the caller to `get_roles`.

User and Team role assignments use `manage_admin(resource='role', action='assign'|'unassign', target=<role GUID or name>, payload={user_id or team_id})`. App role associations govern App access alongside Dataverse's other access rules. [Microsoft app role documentation](https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/create-manage-model-driven-apps-using-code), [system role templates](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/security-roles).

### App Settings

```json
{"resource":"app","action":"get_settings","id":"11111111-1111-1111-1111-111111111111","payload":{"filter":"Notification","overridable_only":true,"overridden_only":false,"include_hidden":true,"max_records":100}}
```

```json
{"resource":"app","action":"set_setting","id":"11111111-1111-1111-1111-111111111111","payload":{"setting_name":"AsyncOnSave","value":true}}
```

```json
{"resource":"app","action":"set_settings","id":"11111111-1111-1111-1111-111111111111","payload":{"settings":{"AsyncOnSave":true,"AppChannel":1,"HideQuickCreate":false}}}
```

```json
{"resource":"app","action":"reset_setting","id":"11111111-1111-1111-1111-111111111111","payload":{"setting_name":"AsyncOnSave"}}
```

Use the App GUID in `id` or its display/unique name in `name`. Omit `setting_name` from `get_settings` to discover definitions (defaults to `overridable_only: true` so non-overridable environment-only definitions are excluded; pass `overridable_only: false` to list all, `overridden_only: true` to list only active app overrides, `include_hidden: false` to hide hidden definitions, or `filter` to match unique/display name). The response includes `defaultValue`, `environmentValue`, `appValue`, `effectiveValue`, `source` (app, environment, or default), `dataType`, `canOverrideForApp`, `description`, `releaseLevel` (`GA`, `Preview`, or `Early Access`), and curated `allowedValues` hints for common dropdown settings. Lists default to 100 entries, with a maximum of 500.

`set_setting` requires an exact definition unique name and a JSON value matching `dataType`. `set_settings` updates 1–50 settings in one call (`payload.settings` map), validating every key and value type before any write, saving a single Envelope v2 `.app.json` backup (`backupPath` for `action='undo'`), and publishing the App once by default. Use `payload.publish=false` to defer supported setting changes. When a draft cannot be read, inspect the override before retrying. Use `true` or `false` for Boolean, a JSON 32-bit integer for Number, and a JSON string for String. Decimal numbers, quoted Boolean/Number values, null, arrays, and objects are rejected. Settings that prohibit App overrides are rejected. Optional `solution_name` must resolve to an unmanaged solution.

### Common App Settings Quick Reference

| `setting_name` | Type | Common Values / Purpose |
|---|---|---|
| `AppChannel` | Number | `0` = Auto, `1` = Monthly channel, `2` = Semi-annual channel |
| `ChannelAvailability` | String | `"PowerAppsMobile"`, `"FieldServiceMobile"`, `"SalesMobile"` |
| `HeaderAndNavigationRefresh` | Number | `0` = Default, `1` = Off, `2` = On (New look / modern header & nav) |
| `DisplayDensity` | Number | `0` = Compact, `1` = Comfortable |
| `AppLandingPage` | Number | `0` = Default, `1` = Home, `2` = First navigation item |
| `AsyncOnLoad` / `AsyncOnSave` | Boolean | Async form OnLoad / OnSave handlers |
| `HideQuickCreate` | Boolean | Hide Quick Create (`+`) button |
| `HideShowAs` | Boolean | Hide "Show As" control switcher |
| `EnablePowerBIQuickReport` | Boolean | Enable "Visualize this view" Power BI quick report |
| `AllowNotificationsEarlyAccess` | Boolean | Enable In-App Notifications |
| `EnableRoleBasedOfflineProfileAccess` | Boolean | Enable "Can be used offline" (pair with `offline_profile_ids`) |
| `m365copilotmodelappenabled` | Number | `0` = Default, `1` = Off, `2` = On (M365 Copilot in app) |
| `FormFillBarUXEnabled` | Number | `0` = Default, `1` = Off, `2` = On (AI form fill assist toolbar) |

> **Out of scope for MCP:** *Open Integrations / Declarative Agent package* for M365 Copilot is an App Portal workflow and is not exposed via Dataverse API. Manage solution membership via `manage_admin(resource='solution')` or `manage_data(resource='record', action='list_solutions'|'add_to_solution'|'remove_from_solution')`.

`reset_setting` removes the unmanaged app-level `appsetting` override so the app falls back to the environment or default value. Managed overrides are blocked. Before deleting, `reset_setting` saves a `.app.json` backup (`backupPath`) for `action='undo'`, then publishes the app and verifies readback. Direct `appsetting` writes via `execute_webapi` are blocked; use `set_setting` / `reset_setting` instead.

Server dry-run returns `status="not_executed"`, `previousValue`, `previousAppValue`, and the requested `value` without writing or publishing. An existing equal App override returns `no_changes`. Writes use `SaveSettingValue` with the selected App's unique name, then publish that App and verify the stored override. Check `published` and `nextStep` if publication fails. Failed post-write verification reports that the setting was saved.

[Microsoft setting precedence and API documentation](https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/get-update-setting-value-using-code), [SaveSettingValue](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/webapi/reference/savesettingvalue?view=dataverse-latest).

## `read_before_write` — Golden Rules, App Components & Read-Before-Write Workflow

### Golden Rules

- Read the app with `manage_ui(resource='app', action='detail', name='...')` before changing metadata, navigation, or components.
- Create requires `solution_name` and `payload.display_name`.
- Create automatically creates a starter sitemap with an Account item so Dataverse app validation can pass.
- Automatic publishing defaults to `true`. Set `payload.publish=false` on supported mutations only when later reads include drafts and the final publish targets are known. A skipped publish reports `published=false` without a publish failure. Check validation and backup details separately.
- Unless deferred, after saving changes, `create`, `update`, `update_navigation`, `add_components`, `remove_components`, and `undo` attempt to publish the app automatically. `published: true` confirms success. If publishing fails after saving, the result includes `published: false`, a status ending in `_publish_failed`, and a `nextStep` for retrying publish. `no_changes` results skip publish.
- `list`, `detail`, and `validate` omit `published` because they do not check the app's publication state.
- `unique_name` on create always gets the solution publisher prefix prepended (e.g. 'MyApp' in a solution with prefix 'all' becomes 'all_MyApp').
- To delete an unmanaged model-driven app, use `manage_ui(resource='app', action='delete', id=... or name=...)`. Live deletion fast-fails on managed apps and `RetrieveDependenciesForDelete` blockers (component type `80`), requires two-factor MCP Elicitation confirmation (`confirmDeleteApp` + typing `uniqueName` into `confirmAppName`), saves a fail-closed `.app.json` backup (including components and SiteMap XML), and does NOT delete the associated SiteMap record.
- App deletion and `update_navigation` never delete SiteMap records (use `manage_ui(resource='sitemap', action='delete')` only for unmanaged, unreferenced, non-default standalone SiteMaps).
- `remove_area`, `remove_group`, and `remove_item` only remove navigation nodes from sitemap XML.
- `add_item` accepts one target per SubArea. Use `entity`, `url`, `dashboard_id` (alias `default_dashboard`), or `webresource`.
- `update_item` finds the SubArea by `area`, `group`, and `item`. Pass a new `label`, a new target, or both. Use the SubArea ID for reliable matching. `move_item` and `remove_item` accept SubArea IDs for every type.
- Dashboard and WebResource items accept `icon` on `add_item` and `update_item`. Pass the exact name of an existing SVG web resource, its `$webresource:` reference, or its `/WebResources/` path.
- Combine related changes into one `payload.operations` array. By default `update_navigation` publishes the app and its SiteMap by ID in one request. With `payload.publish=false`, later edits use the current draft. Repeating a no-op does not publish it. To finish via `manage_admin(resource='publish')`, supply `payload.appmodules` and `payload.include_sitemap=true` in the same env only if the broader SiteMap scope is intended (no SiteMap ID). Omitting all targets starts org-wide PublishAll. If publish fails after saving, follow `nextStep` to publish the app from Power Apps App Designer.
- All move/order positions are 1-based when numeric. Visual order is left-to-right, then top-to-bottom.

### App component membership

Use `add_components` or `remove_components` with the app's display name, unique name, or GUID. Pass one or more of `view_ids`, `form_ids`, `chart_ids`, and `dashboard_ids` as JSON arrays of GUID strings or exact names. View, form, and chart selectors require `entity_name`, which accepts the table's display or logical name. Chart selectors resolve system charts (`savedqueryvisualization`, component type `59`) for that table. Use `manage_ui(resource='chart', action='list', entity_name=...)` to discover them. Dashboard-only calls can omit `entity_name`. When supplied, dashboard lookup includes dashboards for that table and global dashboards.

`add_components` adds the table to the app if `entity_name` is supplied and the table is missing, including for tables outside the sitemap. Pass `entity_name` alone to add or remove the table component. With view, form, chart, or dashboard selectors, `remove_components` targets only the selected components.

```json
{"resource":"app","action":"add_components","name":"Sales Hub","entity_name":"account",
 "payload":{"view_ids":["Active Accounts"],"form_ids":["Account"],
 "chart_ids":["Accounts by Industry"],"dashboard_ids":["Sales Activity Dashboard"]}}
```

Use a GUID when a name is ambiguous. The actions use Dataverse's AddAppComponents and RemoveAppComponents messages to change explicit app membership. When a table has no explicit view or form selections, Dataverse can expose all of them by default.

When a table in the app displays all its system charts by default, `remove_components` with `chart_ids` explicitly selects the remaining charts. The result lists the charts kept as explicit selections in `addedAppComponents` and the charts removed from display in `removedAppComponents`. New system charts for that table then need to be added to the app explicitly. Keep at least one chart selected, since an empty selection displays all the charts again.

The mutation reports `addedAppComponents`, `removedAppComponents`, and `published` as applicable. Pass the returned `backupPath` in `payload.backup_path` with `action='undo'` to restore component memberships, navigation sitemap, or recreate a deleted model-driven app (including SiteMap, components, roles, and settings; cross-environment backups are hard-blocked).

### Read Before Write Workflow

For `list`, use optional `name` (top-level) as a contains filter and `payload.max_records` as an integer cap. For `detail` and `validate`, supply `id` (GUID) or `name` (display or unique name).

1. Inspect the app:

```json
{"resource":"app","action":"detail","name":"Sales App"}
```

2. Apply metadata updates, component changes, or navigation operations.
3. Check validation warnings or errors.
4. Check `published` in the mutation result. If the status ends in `_publish_failed`, follow `nextStep` to retry publish.

## `create_app` — Create App

```json
{"resource":"app","action":"create","solution_name":"MySolution",
 "payload":{"display_name":"Sales App","unique_name":"SalesApp","description":"Sales workspace","welcome_page_webresource":"prefix_/html/welcome.html"}}
```

### Update App Metadata

```json
{"resource":"app","action":"update","name":"Sales App",
 "payload":{"description":"Updated description","icon_webresource":"prefix_/icons/app.svg","welcome_page_webresource":"prefix_/html/welcome.html"}}
```

Pass `welcome_page_webresource: ""` or `"none"` on `update` to clear the app welcome page. `welcome_page_webresource` must resolve to an HTML web resource (`webresourcetype = 1`). Pass `description: ""` to clear description, and `icon_webresource: "default"` to reset to the default app icon. `detail` returns `iconWebResourceId`, `iconWebResourceName`, `navigationType`, `welcomePageId`, `welcomePageName`, and `navigationOptions`.

## `nav_examples` — Navigation Positions, SiteMap Operations, Pages/BPF Wiring & Notifications

### Navigation Position Values

`position` supports `first`, `last`, `before:<target>`, `after:<target>`, `index:<n>`, or a plain 1-based number.

### Navigation Examples

For `action='update_navigation'`, pass a non-empty array in `payload.operations`.

```json
{"resource":"app","action":"update_navigation","name":"Sales App",
 "payload":{"operations":[
   {"action":"add_area","label":"Invoicing","id":"area_invoicing","show_groups":true},
   {"action":"add_group","area":"area_invoicing","label":"Transactions","id":"group_transactions"},
   {"action":"add_item","area":"area_invoicing","group":"group_transactions","entity":"v5_invoice","label":"Invoices","id":"sa_v5_invoice"}
 ]}}
```

Add a URL, a system dashboard, and a web resource to an existing group:

```json
[
  {
    "action": "add_item",
    "area": "area_default",
    "group": "group_default",
    "id": "sa_support",
    "label": "Support",
    "url": "https://example.com/support"
  },
  {
    "action": "add_item",
    "area": "area_default",
    "group": "group_default",
    "id": "sa_sales_dashboard",
    "label": "Sales Overview",
    "dashboard_id": "e768c201-a0c8-4194-b027-5324a51e628b",
    "icon": "ab_/icons/dashboard.svg"
  },
  {
    "action": "add_item",
    "area": "area_default",
    "group": "group_default",
    "id": "sa_help_page",
    "label": "Help",
    "webresource": "ab_/html/page.html",
    "icon": "ab_/icons/help.svg"
  }
]
```

- A URL item writes the supplied path or URL to the SiteMap and requires no app component. The tool accepts legacy paths such as `/workplace/home_dashboards.aspx`. Microsoft documents a limitation for generic [SiteMap links to .aspx pages](https://learn.microsoft.com/en-us/power-apps/maker/model-driven-apps/create-site-map-app).
- Use the `formId` returned by `manage_ui(resource='form')` or the GUID of an existing system dashboard. The operation writes `Url="/workplace/home_dashboards.aspx"` and `DefaultDashboard` with the GUID without braces. To repair an existing Dashboard SubArea, pass its `item` ID and the same `dashboard_id` in `update_item`. The system form is associated with the app if needed.
- Pass an existing web resource's exact name. The `$webresource:` prefix is optional in input and always appears in the SiteMap URL, which establishes a Dataverse dependency. When the environment exposes app component type `61`, the tool also adds the web resource directly to the app if needed.

Set or replace the icon on an existing Dashboard or WebResource item with `update_item`, `area`, `group`, and `item`. For example, set the icon on the WebResource item above.

```json
[
  {
    "action": "update_item",
    "area": "area_default",
    "group": "group_default",
    "item": "sa_help_page",
    "icon": "$webresource:ab_/icons/help.svg"
  }
]
```

The tool validates that the icon exists and is an SVG before saving. It sets both `VectorIcon` and `Icon` on the SubArea to `/WebResources/ab_/icons/help.svg`. App detail returns `VectorIcon` in `navigationAreas[].groups[].items[].icon` when present and falls back to `Icon` for existing entries.

Move item:

```json
[
  {
    "action": "move_item",
    "item": "v5_invoice",
    "from_area": "Invoicing",
    "from_group": "Transactions",
    "to_area": "Sales",
    "to_group": "Customers",
    "position": "after:account"
  }
]
```

Toggle SiteMap navigation bar options (`show_home`, `show_recents`, `show_pinned`, `enable_collapsible_groups`) on the app's `sitemap` record:

```json
[
  {
    "action": "set_navigation_options",
    "show_home": true,
    "show_recents": true,
    "show_pinned": true,
    "enable_collapsible_groups": true
  }
]
```

`detail` returns the current values in `navigationOptions`, and `action='undo'` restores previous navigation option values alongside the sitemap XML.

Undo:

```json
{"resource":"app","action":"undo","name":"Sales App",
 "payload":{"backup_path":".devkit/{envId}/app/sales_app/...app.json"}}
```


### Custom Pages, Generative Pages & BPF App Wiring
- Discover available pages via `inspect_metadata(resource='pages', options={"kind": "custom_page|generative_page|canvas_app|all"})`.
- Add a page to SiteMap navigation using `update_navigation` with `{"action": "add_item", "area": "...", "group": "...", "page": "<canvasapp.name>", "label": "...", "icon": "<optional_svg>"}` (automatically adds the `canvasapp` component type `300` to the app).
- Add or remove pages and Business Process Flows on an app via `add_components` / `remove_components` with `payload.page_ids` (GUID or name, component type `300`) and `payload.bpf_ids` (GUID or name, component type `29`). Direct Web Resource (`component_type=61` / `webresource_ids`) addition via `add_components` is blocked (0 writes) — use `update_navigation` to add a Web Resource SubArea instead.
- `update_navigation` (and `manage_ui(resource='sitemap', action='update')`) also supports `<Privilege>` rules (`add_privilege` / `remove_privilege` with `subarea_id`, `entity`, `privilege` in `Read|Write|Create|Delete|Append|AppendTo|Share|Assign|All`) and localized Area/Group edits (`rename_area`/`update_area`, `rename_group`/`update_group` by ID with `title`, optional `lcid`, preserving other LCIDs, Groups, and SubAreas).
- Standalone/org SiteMaps: `manage_ui(resource='sitemap')` supports `list` (default, optional `payload.is_app_aware` boolean filter and `payload.max_records`), `detail` (optional `payload.include_xml`, default `true`), `update` (`payload.operations` or raw `payload.sitemap_xml` [DTD/XXE blocked], blocks managed and suspected org-default SiteMaps unless `payload.confirm_default_sitemap=true`, preserves extension XML, supports `payload.dry_run=true` and `payload.publish`), and `delete` (unmanaged, unreferenced, non-default only; optional `payload.publish`).

### In-App Notifications Setting
To enable or disable In-App Notifications for a Model-Driven App, call `manage_ui(resource='app', action='set_setting', id='<app_id>', payload={"setting_name": "AllowNotificationsEarlyAccess", "value": true})`.

## `theme` — Classic & Modern Themes (`manage_ui(resource='theme')`)
- Only `apply_modern` and `reset_modern` accept `payload.publish=false`. This defers the XML web resource publish on apply and the app publish for app overrides. Verify the binding and explicitly publish affected `webresources` and `appmodules` as applicable. Environment-scoped setting changes may still take effect immediately. A failed readback is not permission to repeat a write.
- Actions: `list` (default), `detail`, `create_classic`, `get_modern`, `reset_modern`, `apply_modern`, `clone`, `update`, `publish`, `delete`, `undo`.
- **Classic from scratch (`create_classic`):** creates a new unpublished Classic `theme` (`isdefaulttheme=false`) without cloning; validates `#RRGGBB` hex colors and optional image/SVG `logo_id`/`logo_webresource` and leaves the default theme unchanged.
- **Modern inspect & reset (`get_modern`, `reset_modern`):** `get_modern` reads effective app/org modern theme overrides (`CustomThemeDefinition`/`OverrideAppHeaderColor`, 0 writes); `reset_modern` is idempotent when already unset, never deletes shared XML/SVG web resources or org settings, and fails closed (`status='unsupported'`) if `DeleteSettingValue` is unavailable.
- **Modern theme (`apply_modern`):** pass `payload.webresource_name` (custom theme XML web resource), optional `payload.font`, `payload.colors` (9 Modern keys: `base_palette_color`, `background`, `foreground`, `background_hover`, `foreground_hover`, `background_pressed`, `foreground_pressed`, `background_selected`, `foreground_selected`), `payload.app_unique_name`, and `solution_name`.
- **Classic theme (`detail`, `clone`, `update`, `publish`, `delete`):** select by top-level `id` or `name`. `clone` takes `payload.new_name`; `update` accepts `payload.colors` (16 Classic keys: `navbar_background_color`, `navbar_shelf_color`, `main_color`, `accent_color`, `global_link_color`, `header_color`, `page_header_background_color`, `panel_header_background_color`, `hover_link_effect`, `selected_link_effect`, `process_control_color`, `default_entity_color`, `default_custom_entity_color`, `control_border`, `control_shade`, `background_color`), `payload.logo_webresource`, `payload.logo_tooltip`. `undo` takes `payload.backup_path`.

## `offline_profile` — Mobile Offline Profiles (`manage_ui(resource='offline_profile')`)
- Actions: `list` (default), `detail`, `create`, `update_profile`, `add_entity`, `update_item_filter`, `remove_entity`, `assign`, `unassign`, `add_association`, `remove_association`, `publish`, `delete`, `undo`.
- `create` takes top-level `name` (required), optional `solution_name`, and optional `payload.description`.
- `update_profile` updates `new_name` / `description` without dropping items or associations and without implicit publishing (`pendingPublish=true`).
- `update_item_filter` updates `criteria` / `filter_xml` for one `mobileofflineprofileitem` (by `entity_name` or `payload.item_id`); rejects DTD/XXE or FetchXML targeting a different table than the item before any write.
- `assign` / `unassign` associate or disassociate a `systemuser` (`payload.user_id`) or `team` (`payload.team_id`) via `AssociateRequest` / `DisassociateRequest` (never patching `mobileofflineprofileid` directly), checking profile conflicts (`payload.allow_multiple`, default `false`).
- `add_association` / `remove_association` manage `mobileofflineprofileitemassociation` records (`relationship_name`, optional `target_entity` / `association_name` / `association_id`), verifying both endpoints exist in the same profile without deleting items or implicitly publishing.
- Select an existing profile by top-level `id` or `name` (optional `payload.max_records`, default 50, on `list`).
- `add_entity` and `remove_entity` require top-level `entity_name`. `add_entity` accepts `payload.criteria`: `'related_only'`, `'all_records'` (default), `'other'`, or `'custom_filter'` (requires `payload.filter_xml` FetchXML). `undo` takes `payload.backup_path`.
- Attach or detach a Mobile Offline Profile on a Model-Driven App via `manage_ui(resource='app', action='add_components'|'remove_components', payload={"offline_profile_ids": ["<profileId or name>"]})` (component type `161`), and toggle offline mode via `manage_ui(resource='app', action='set_setting', id='<app_id>', payload={"setting_name": "EnableRoleBasedOfflineProfileAccess", "value": true|false})`.
