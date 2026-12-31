# Roles, environment variables, organization and user settings, solution layers, and publishing with `manage_admin`

## `user_setting` — Personal options

Use `resource='user_setting'`. Optionally select the connection with `env`. Omit `entity_name` and `solution_name`. Identify users by GUID, exact email or domain name. For `detail` and `set`, omit `target` and `payload.user_id` for the WhoAmI caller (including impersonation or an application user). If supplied together, both must identify the same user.

- `detail` (default, alias `list`) returns the target and settings. Disabled users are read-only. In `effectiveValues`, stored values have source `user`. Missing values have source `unknown` and null `effectiveValue`, with no inferred defaults.
- `set` writes all changes in one update. Supply a nonempty `payload.settings` object or `payload.setting` plus typed `payload.value`. Dataverse checks permissions. Changing another user's settings also requires direct System Administrator.
- `undo` uses `payload.backup_path` from set, copy, import, apply_preset or bulk writes. The backup selects the user. Host and organization must match. Only bulk manifests accept optional `payload.targets`. Review current values on conflict.

Use `user_setting_regional` for date, time, locale, language, number, currency and calendar values. For preview, `bulk_set` or `bulk_copy` see `user_setting_bulk`. For export, import, presets or `reset_regional` see `user_setting_profiles`.

For list_targets, bulk_compare, validate, history and prepare_batch through resume_batch, read the `user_setting_batches` section. Use a prepared plan for organization-wide writes or more than 100 users.

### Compare and copy

Specify one `target` and a different `payload.source_user` in the same environment. Both rows must be readable. Supply `payload.groups`, `payload.setting_names` or both as nonempty string arrays. Their union replaces the defaults. Send As and read-only fields are excluded.

- `compare` reports differences and their count. Set `payload.only_differences=false` to include matches. Missing source values are `skipped` and leave targets unchanged on copy.
- `copy` applies selected fields with the same permissions, validation, paired-field checks, backup, readback and undo as `set`. Select both date pattern and separator to transfer both.

### Lookups

Omit user selectors. All four actions accept optional `payload.filter` and a positive integer `payload.max_records` (default 50).

- `list_timezones` matches active zones. Offsets use base bias and ignore daylight saving. For ambiguous matches, ask the user to choose and retry with the code.
- `list_currencies` returns active IDs, ISO codes, names and symbols. `list_languages` lists provisioned UI and Help LCIDs. `list_locales` lists supported formatting cultures for `locale_id`. These three use case-insensitive substring filters and count matches before truncation.

### Settings and default groups

| Group | Included by default | Setting names |
|---|---|---|
| `timezone` | Yes | `time_zone` |
| `regional` | Yes | `locale_id`, `date_format_string`, `date_format_code`, `date_separator`, `long_date_format_code`, `time_format_string`, `time_separator`, `am_symbol`, `pm_symbol` |
| `language` | Yes | `ui_language_id`, `help_language_id` |
| `number` | Yes | `number_separator`, `decimal_symbol`, `number_group_format`, `negative_format_code` |
| `currency` | No | `transaction_currency_id`, `currency_format_code`, `currency_decimal_precision`, `negative_currency_format_code` |
| `calendar` | No | `workday_start_time`, `workday_stop_time`, `show_week_number`, `default_calendar_view` |
| `display` | No | `paging_limit`, `default_pane`, `default_tab`, `advanced_find_mode`, `default_search_experience`, `enable_high_contrast`, `country_code_prefixing_enabled`, `default_country_code`, `report_script_errors` |

| Setting | Accepted input |
|---|---|
| `paging_limit` | Integer 25, 50, 75, 100 or 250. |
| `default_pane`, `default_tab` | Homepage area/subarea string (`""` allowed). |
| `advanced_find_mode` | `1` (Simple) or `2` (Detailed). |
| `default_search_experience` | `0` (Relevance), `1` (Categorized), `2` (Use last search) or `3` (Custom). |
| `enable_high_contrast` | Boolean (inverted `useimagestrips`). |
| `country_code_prefixing_enabled` | Boolean for personal country/region code prefixing. |
| `default_country_code` | String up to 10 chars (`""` to clear). |
| `report_script_errors` | `1` (Ask), `2` (Automatically send) or `3` (Never send). |
| `is_send_as_allowed` | Boolean allowing others to send email as this user. Changes and undo require direct System Administrator even for self, plus separate confirmation under server policy. |

Team roles alone never satisfy the admin check. Dry runs and no-ops skip confirmation. Declining Send As cancels the entire update. Avoid direct record, bulk and Web API writes to `usersettings`.

Examples

- `{"resource":"user_setting"}`
- `{"resource":"user_setting","action":"list_timezones","payload":{"filter":"+07:00"}}`
- `{"resource":"user_setting","action":"compare","target":"newuser@example.com","payload":{"source_user":"template@example.com","groups":["regional","timezone"],"setting_names":["paging_limit"]}}`
- `{"resource":"user_setting","action":"copy","target":"newuser@example.com","payload":{"source_user":"template@example.com","groups":["regional","timezone"],"setting_names":["paging_limit"]}}`
- `{"resource":"user_setting","action":"list_currencies","payload":{"filter":"VND"}}`
- `{"resource":"user_setting","action":"list_languages","payload":{"filter":"1066"}}`
- `{"resource":"user_setting","action":"list_locales","payload":{"filter":"vi-VN"}}`
- `{"resource":"user_setting","action":"undo","payload":{"backup_path":"<backupPath from set>"}}`

No-ops and server `--dry-run` write no records or files. Live set/copy saves a v2 backup in `.devkit/{env}/user_setting/`. If verification fails, check `detail` and `backupPath` before retrying. For `details.status=update_failed`, keep `details.backupPath` and check `detail` too. A timed-out write may have succeeded.

## `user_setting_regional` — Personal date, language, currency, number and calendar settings

For `resource='user_setting'`, use `action='set'` with `payload.settings` or `payload.setting` plus `payload.value`. Changing another user's settings requires direct System Administrator. See `user_setting` for user selection, lookups and undo. For `reset_regional` see `user_setting_profiles`.

| Setting | Accepted input |
|---|---|
| `time_zone` | Active integer code, standard name, city or offset string such as `"+7 GMT"` or `"UTC+07:00"`. |
| `date_format_string` | Case-sensitive short date pattern for the current or supplied `locale_id`. Sets `date_format_code` automatically. Unsupported patterns fail before writing. Supply a compatible locale or use `apply_preset`. `validate` flags incompatible patterns as US018. |
| `date_format_code` | Zero-based index in the locale's Short Date Format list. For en-US (1033), `M/d/yyyy` is 2. For `dd/MM/yyyy`, en-GB (2057) uses 2 and vi-VN (1066) uses 1. If supplying both, the code must match the pattern (`validate` flags mismatches as US017). |
| `date_separator` | `/`, `-` or `.`. Defaults to the pattern's separator. To override, pass `payload.sync_date_separator=false` with the pattern. |
| `long_date_format_code` | Non-negative integer (`0` = locale default). |
| `time_format_string` | `HH:mm`, `H:mm`, `h:mm tt`, `hh:mm tt`, `HH:mm:ss` or `h:mm:ss tt`. |
| `time_separator` | `:` or `.`. |
| `am_symbol`, `pm_symbol` | AM/PM string (`""` allowed for 24-hour locales). |
| `locale_id` | Specific Windows LCID such as 1066. |
| `ui_language_id`, `help_language_id` | Provisioned language LCIDs. |
| `currency_format_code` | `0`–`3` (`$123`, `123$`, `$ 123`, `123 $`). |
| `currency_decimal_precision` | Integer `0`–`4`. |
| `negative_currency_format_code` | Integer `0`–`15` (Windows/Dataverse layout). |
| `number_separator`, `decimal_symbol` | `,`, `.` or space. Must differ; send both to swap. |
| `number_group_format` | Comma-separated group sizes (`"3"`, `"0"`, `"3,2"`). |
| `negative_format_code` | `0`–`4` (`(1.1)`, `-1.1`, `- 1.1`, `1.1-`, `1.1 -`). |
| `transaction_currency_id` | Active currency GUID or 3-letter ISO code. |
| `workday_start_time`, `workday_stop_time` | Same-day 24-hour `HH:mm` (start < stop). |
| `show_week_number` | Boolean for calendar week numbers. |
| `default_calendar_view` | `0` (Day), `1` (Week) or `2` (Month). |

- `{"resource":"user_setting","action":"set","target":"user@example.com","payload":{"settings":{"date_format_string":"dd/MM/yyyy"}}}`
- `{"resource":"user_setting","action":"set","payload":{"setting":"time_zone","value":"Hanoi"}}`
- `{"resource":"user_setting","action":"set","payload":{"settings":{"transaction_currency_id":"VND","number_separator":".","decimal_symbol":",","paging_limit":100}}}`
- `{"resource":"user_setting","action":"set","payload":{"settings":{"workday_start_time":"08:00","workday_stop_time":"17:00","show_week_number":true}}}`

## `user_setting_bulk` — Preview and bulk operations

Use `resource='user_setting'`. See `user_setting` for copy groups and field selection, `user_setting_profiles` for import and presets. Use `user_setting_batches` for all users or more than 100 users.

For `preview`, pass the intended arguments and set `payload.operation` to `set`, `copy`, `bulk_set`, `bulk_copy`, `apply_preset`, `reset_regional`, `import` or `undo`. Review `counts`, `items` and `failures`. Preview writes nothing, reserves no values and cannot confirm write access. Submit the action separately. Server `--dry-run` still applies. Only individual set and its undo support Send As.

- `bulk_set` requires nonempty `settings`. `bulk_copy` reads `source_user` once, uses copy selection and skips the source.
- Choose one `payload` selector. Basic options are `targets` (1–100 user identifiers), `team_id` or `business_unit_id` (GUIDs). Groups include enabled humans only, excluding child units. Use an explicit GUID for application users. Direct writes allow up to 100 distinct eligible users. For advanced selectors, see `user_setting_batches`.
- Bulk writes require direct System Administrator and confirmation under server policy. Above 20 affected users, type the count and confirm interactively.
- All users are validated before writing. Processing stops on error unless `continue_on_error=true` allows other eligible users to proceed. Systemic errors always block execution. Writes run sequentially in chunks of 20. Earlier writes may succeed.
- Check `counts` and up to 20 inline items. Changes produce `manifest.json`, individual v2 backups and a final `result.json`. After interruption or partial success, preview undo using the manifest and review uncertain writes. Undo checks host, organization, checksums, current values and permissions. Conflicts block the selected undo. Use `targets` to restrict recovery within the original batch and environment.

Examples of arguments for manage_admin

- `{"resource":"user_setting","action":"preview","payload":{"operation":"bulk_set","targets":["an@example.com","binh@example.com"],"settings":{"time_zone":"Hanoi","paging_limit":100}}}`
- `{"resource":"user_setting","action":"bulk_set","payload":{"targets":["an@example.com","binh@example.com"],"settings":{"time_zone":"Hanoi","paging_limit":100}}}`
- `{"resource":"user_setting","action":"bulk_copy","payload":{"source_user":"template@example.com","team_id":"11111111-1111-1111-1111-111111111111","groups":["regional","timezone"]}}`
- `{"resource":"user_setting","action":"undo","payload":{"backup_path":".devkit/dev/user_setting/bulk/20261214-143000-a8f325b186bd4551ade019fb9b3db9a1/manifest.json","targets":["an@example.com"]}}`

## `user_setting_profiles` — Portable profiles, presets and regional reset

Use `resource='user_setting'`. For field selection see `user_setting`. Check `user_setting_bulk` for selectors, permissions and recovery, or `user_setting_batches` for prepared plans.

- `export` accepts one target (default self) or a bulk selector. Select fields as for copy. Set `output_path` to a new workspace JSON file (default folder `.devkit/{env}/user_setting/exports/`). Profiles use keys like `user-001`. Emails require `include_identity=true` and, for bulk exports, confirmation.
- `import` requires confirmation and a workspace `file_path` to a v1 `user_settings_export` (≤5 MB, ≤100 profiles). Backups and presets are invalid. Supply `profile` with an explicit target or bulk selector, or `user_mapping` with profile/target pairs. Destinations must be unique. Imported emails never select users. Narrow fields with `groups` or `setting_names`. The destination resolves active currency ISO codes and exact time zone standard names.
- `list_presets` accepts `filter` and `max_records`. Built-ins include vi-VN, en-US, en-GB, ja-JP, ko-KR, zh-CN, fr-FR, de-DE, en-AU and en-SG.
- `apply_preset` accepts self, one target or a bulk selector. Other users require confirmation. Built-ins set regional and number formats. All except en-US and en-AU also set the time zone. Select currency and language explicitly. Custom presets default to saved fields. Field selection precedes optional `overrides`.
- `save_preset` takes `preset` and either `settings` or a source user (default self) with optional field selection. IDs start with an ASCII letter or digit and contain 1–64 ASCII letters, digits, underscores or hyphens. Files live in `.devkit/presets/user_setting/`. Overwrite (`overwrite=true`) and `delete_preset` require confirmation, preserve old files in `backups/` and exclude built-ins.
- `reset_regional` restores number, currency, time and date defaults for self, `target` or a bulk selector. Omit `payload.locale_id` for each user's locale or pass an LCID to switch and reset. Supports `groups`, `setting_names`, `preview`, `prepare_batch`, backups and `undo`.

Examples of arguments for manage_admin

- `{"resource":"user_setting","action":"export","target":"template@example.com","payload":{"output_path":"profiles/vietnam.json","groups":["regional","timezone","currency"]}}`
- `{"resource":"user_setting","action":"import","env":"uat","target":"an@example.com","payload":{"file_path":"profiles/vietnam.json","profile":"user-001"}}`
- `{"resource":"user_setting","action":"import","payload":{"file_path":"profiles/staff.json","user_mapping":[{"profile":"user-001","target":"an@example.com"},{"profile":"user-002","target":"binh@example.com"}]}}`
- `{"resource":"user_setting","action":"list_presets","payload":{"filter":"Vietnam"}}`
- `{"resource":"user_setting","action":"apply_preset","payload":{"preset":"vi-VN","overrides":{"paging_limit":100}}}`
- `{"resource":"user_setting","action":"save_preset","payload":{"preset":"company-sales","source_user":"template@example.com","groups":["regional","display"]}}`
- `{"resource":"user_setting","action":"reset_regional"}`
- `{"resource":"user_setting","action":"reset_regional","target":"an@example.com","payload":{"locale_id":1066}}`
- `{"resource":"user_setting","action":"delete_preset","payload":{"preset":"company-sales"}}`

## `user_setting_batches` — Advanced user selection and reports

Use `resource='user_setting'` for these actions.

Use one selector per request. A role GUID (`role_id`) defaults to `role_scope=exact`. A `role_name` defaults to `role_family` across business units. If multiple roots match, choose a GUID. `role_membership` accepts `direct`, `team` or the default `effective` union. Team membership never grants the caller permission to run bulk operations. `fetch_xml` accepts a restricted systemuser query with only systemuserid projected, approved filters and inner joins, up to 64 KiB, 5 links and 50 conditions. Omit paging, aggregate and order clauses.

Use `all_users=true` deliberately. Organization-wide selection excludes direct and team administrators by default. Advanced group selectors exclude disabled, application, integration, non-interactive and unclassified accounts. Refine selection with `exclude_self`, `exclude_admins` and `exclude_user_ids`. Review `list_targets` with optional `include_excluded`, `include_reason` and `include_identity`. Use 1-based `page` and `max_records` (default 50, maximum 100) on paged results.

- `bulk_compare` compares one of `settings`, `source_user` or `preset` against selected users. Unknown values are excluded from the compliance percentage. Use `only_differences=false` to include compliant users.
- `validate` reads self by default, one top-level target or a bulk selector. Optional `checks` groups are timezone, language, currency, regional, number, display, calendar, identity, email and effective. Review findings US001–US018. No automatic fixes. Both reports support `output_path` for a new workspace JSON file. Saving a validation report about another user requires direct System Administrator.
- `history` searches local environment files over `days` (default 30). A single explicit target limits results to that user. Unfiltered or other-user history requires direct System Administrator. Treat `backup_only` as evidence of a backup, not proof of success. Prepared plans are caller-specific.

### Prepared batches

1. Run `list_targets` and `preview`. Use `prepare_batch` for more than 100 users, all_users or organization-wide FetchXML. Choose `operation` from bulk_set, bulk_copy, apply_preset, reset_regional or import. Up to 5,000 users. Review `counts` and `batch_detail` before writing. Keep the returned `planPath` and `batchId`. Preparation freezes IDs and values under the current workspace, environment and caller.
2. Within 60 minutes call `apply_batch` with `plan_path` set to that planPath. Each call processes one segment of up to 100 sequentially in chunks of 20. Interactive confirmation is mandatory. Above 20 planned changes type the segment count. Append the environment for more than 100 or any organization-wide plan. Above 1,000 append the batch ID too. Use the exact string shown.
3. Use `batch_status`, `batch_detail` (optional `status_filter`) and `resume_batch` with `batch_id`. Resume only after reviewing uncertain results. The tool rechecks membership and current values before writing. It never adds newly matched users. A changed value can block execution. Keep the plan, progress files and backups together.
4. To undo, preview `operation=undo` and then call `undo` with `backup_path` set to the batch manifest from `backupPath`. Optional `targets` restricts recovery. Repeat undo one segment at a time. Once recovery starts, forward resume is disabled. Startup dry-run creates no plans, backups or reports.

- `{"resource":"user_setting","action":"list_targets","payload":{"role_name":"Sales","include_reason":true,"include_excluded":true}}`
- `{"resource":"user_setting","action":"bulk_compare","payload":{"all_users":true,"preset":"vi-VN"}}`
- `{"resource":"user_setting","action":"prepare_batch","payload":{"operation":"bulk_set","all_users":true,"exclude_self":true,"settings":{"paging_limit":100}}}`
- `{"resource":"user_setting","action":"validate","payload":{"checks":["language","timezone"]}}`

## `role` — Role

For `list`, optional payload filters are `role_name` (contains), `business_unit_id`, and integer `max_records`. For `detail`, select a role by GUID or name in `target` and optionally filter its privileges by `entity_name`. For `user`, pass an email or GUID in `target` (or `payload.user_id`) and optionally filter by `entity_name`. For `effective_privileges`, pass a User GUID/email/domain name in `target` (or `payload.user_id`) and optional `entity_name` to compute merged Max Depth across direct and team roles with `grantedBy`. For `compare`, pass Role A in `target` and Role B in `payload.compare_role` (optional `entity_name`, `payload.only_differences` default `true`).

Create

```json
{"resource":"role","action":"create","solution_name":"MySolution","payload":{"role_name":"Ticket Reviewer"}}
```

Optional `payload.business_unit_id` is a GUID string and defaults to the root business unit.

Update

```json
{"resource":"role","action":"update","target":"11111111-1111-1111-1111-111111111111",
 "payload":{"privileges":[{"entity":"account","right":"Read","depth":"User"}]}}
```

`right`: `Create`, `Read`, `Write`, `Delete`, `Append`, `AppendTo`, `Assign`, `Share`, or `*`. `depth`: `User`, `BusinessUnit`, `Parent:ChildBU`, `Organization`, or `None` to remove the privilege. Use `payload.role_name` to rename.

Delete

```json
{"resource":"role","action":"delete","target":"11111111-1111-1111-1111-111111111111"}
```

Role mutations require System Administrator. Live role deletion fast-fails on managed roles, inherited child business unit roles (`parentroleid != null`), and `RetrieveDependenciesForDelete` blockers (component type `20`), follows the MCP Elicitation confirmation policy (requiring two-factor typing of `confirmRoleName` when the role is currently assigned to users or teams), saves a backup before deletion, and emits MCP progress notifications. For `assign` or `unassign`, pass the role GUID (or exact root role name) in `target` and select the user or team in `payload.user_id` or `payload.team_id` (singular). For batch `assign` or `unassign`, pass `payload.user_ids` (array of GUIDs or emails) and/or `payload.team_ids` (array of GUIDs or exact team names) instead of the singular key (combining `user_id`+`user_ids` or `team_id`+`team_ids` is rejected); inputs are deduplicated, existing assignments (or missing assignments on `unassign`) are reported as `status: "skipped"`, optional `payload.continue_on_error` defaults to `true`, optional `payload.max_parallelism` (`1–8`, default `1`), and the response returns `{ roleId, roleName, total, succeeded, skipped, failed, items[] }`. For `copy`, use the source role GUID as `target` and the new name in `payload.role_name`. For `undo`, pass the update or delete result's `backupPath` in `payload.backup_path` (cross-environment backups are hard-blocked; user/team assignments are never auto-reassigned). `field_security`, `env_var`, `solution`, `connection_ref`, and `publisher` also support `action='undo'` with `payload.backup_path`.

### Governance, BU hierarchy & miscellaneous privileges

- `list_members`: lists both `users` and `teams` holding a role (`target` or `payload.role_id`/`role_name`, optional `payload.business_unit_id`, `payload.scope` = `'exact'` [default] or `'role_family'`, `payload.include_disabled` default `false`, `payload.page` & `payload.page_size`). Preserves `assignmentSource` (`direct` | `team` | `both`), `directRoles`, `teamRoles`, and `isInherited` (`0` = Team privileges only, `1` = Direct User (Basic) + Team) without merging away sources; reports ambiguity when the same role name exists across multiple BUs.
- `list_bu_roles`: lists inherited child BU roles grouped by `parentrootroleid` (`payload.scope` = `'role_family'` [default] or `'exact'`), returning both flat `roles` and a `tree` hierarchy while isolating same-name roles in different families.
- `get_misc_privileges` / `set_misc_privileges`: allowlist-scoped non-entity privileges (`prvExportToExcel`, `prvBulkDelete`, `prvPublishCustomization`) via `payload.privilege_names` (read filter) and `payload.misc_privileges` (`[{name, operation: 'grant'|'revoke', depth}]`). `prvPublishCustomization` is deprecated — readable and revocable, but granting it is blocked by default. Validates caller privileges via `RetrieveUserPrivilegesRequest` (never escalates above caller depth), uses targeted `AddPrivilegesRoleRequest` / `RemovePrivilegeRoleRequest` (never replaces the whole role), and honors dry-run and MCP Elicitation confirmation.

## `env_var` — Environment variable

For `list`, use optional `solution_name` and integer `payload.max_records`. For `detail`, `update`, `delete`, or `clear`, select the variable in `target`. `clear` removes the current value so the default can take effect (returning `no_changes` if no override value exists). Live `delete` fast-fails on managed definitions and `RetrieveDependenciesForDelete` blockers (component type `380`) before touching any value record; both `delete` and `clear` follow the MCP Elicitation confirmation policy, save a fail-closed JSON backup (`backupPath`, masking Secret values), and emit MCP progress notifications. Optional definition fields on `create` or `update`: `payload.description` (string), `payload.is_required` (boolean), `payload.hint` (string, `string` type only, max 2000 chars), `payload.learn_more_url` (http/https URL, max 2000 chars), and `payload.input_control_config` (OOB Dataverse `inputcontrolconfig` JSON object or string, max 10000 chars — supports `inputcontroltype` (`dropdown`/`toggle` for `boolean`, `textbox`/`slider` for `number`), `control` (`minvalue`, `maxvalue`, `step`, `customerrormessage`), and `validation` (`minlength`, `maxlength`, `regex`, `minvalue`, `maxvalue`, `maxdecimalplaces`)). On `update`, omitting these optional fields keeps their existing values; passing `""` or `null` for `hint`, `learn_more_url`, or `input_control_config` clears them.

Create

```json
{"resource":"env_var","action":"create","solution_name":"MySolution",
 "target":"SharePointSiteUrl","payload":{"display_name":"SharePoint Site URL","type":"string","is_required":true,"hint":"https://contoso.sharepoint.com/sites/hr","learn_more_url":"https://docs.contoso.com/env-vars","input_control_config":{"control":{"customerrormessage":"Enter a full SharePoint site URL"},"validation":{"minlength":30,"maxlength":200,"regex":"^https://[a-z0-9-]+\\.sharepoint\\.com/sites/[^/]+/?$"}}}}
```

`type` accepts `string`, `number`, `boolean`, `json`, `datasource`, and `secret`. Use strings for `default_value` and `value`.
- `secret`: optional create-only `payload.secret_store="azure_key_vault"` (0). Classified by `type` first; secret values are masked as `(secret)` in outputs/backups/exports and only Key Vault locators are preserved.
- `datasource`: optional `payload.connection_reference` and `payload.parameter_key` (cannot be mixed with `secret`).
- Batch actions: `export_batch` (optional `solution_name`, `payload.output_path`), `validate_batch`, and `apply_batch` (`payload.variables` array or `payload.file_path`). Rejects duplicate `schema_name` keys and schema mixing before writing; re-applying an unchanged batch returns `no_changes`.

On `create`, top-level `target` overrides the schema name derived from `display_name`. The tool adds the solution publisher prefix followed by `_` when missing, checks for an existing prefix case-insensitively, and preserves the exact casing of the name after the prefix. Schema names may contain only ASCII letters, digits, and underscores. When `target` is omitted or blank, the tool derives the schema name from the publisher prefix and `display_name` with spaces removed. `display_name` remains required.

Update

```json
{"resource":"env_var","action":"update","target":"prefix_ReviewEnabled","payload":{"value":"false"}}
```

Delete

```json
{"resource":"env_var","action":"delete","target":"prefix_ReviewEnabled"}
```

## `field_security` — Field Security Profiles

```json
{"resource":"field_security","action":"list"}
```

```json
{"resource":"field_security","action":"detail","target":"11111111-1111-1111-1111-111111111111"}
```

Both actions are read-only. Omit payload, entity_name and solution_name. List returns profile GUIDs, names, descriptions and managed flags. Detail uses a profile GUID and returns column permissions (including `canReadUnmasked`: `0` = Not Allowed, `1` = One Record, `3` = All Records) plus directly assigned users and teams, with full paging. Read/Create/Update permission values are 0 (Not Allowed) or 4 (Allowed). Missing or unfamiliar values have label Unknown and retain their raw value. These are profile grants. Effective access also depends on other profiles, team membership and administrator privileges.

Create a profile with a name of up to 100 characters and optional description of up to 2000 characters. Pass optional top-level `solution_name` (unmanaged solution Display or unique name) to validate the solution before creating, add the created profile (component type `70`) via `AddSolutionComponentRequest` (`AddRequiredComponents=false`, `DoNotIncludeSubcomponents=true`), and verify membership in `solutioncomponent`. When `solution_name` is supplied, the response includes `solutionUniqueName` and `addedToSolution`.

```json
{"resource":"field_security","action":"create","solution_name":"MySolution","payload":{"name":"Finance","description":"Finance column grants"}}
```

Update by profile GUID. Omitted fields keep their current values. An empty description clears it.

```json
{"resource":"field_security","action":"update","target":"11111111-1111-1111-1111-111111111111","payload":{"description":"Reviewed grants"}}
```

Set permission tuples for 1–100 distinct secured columns by profile GUID. `can_read`, `can_create`, and `can_update` are required JSON Booleans; `can_read_unmasked` is optional (`"NotAllowed"` / `0`, `"OneRecord"` / `1`, or `"AllRecords"` / `3` — omit to preserve existing value). Columns omitted from the list keep their grants. Use table and column logical names.

```json
{"resource":"field_security","action":"set_permissions","target":"11111111-1111-1111-1111-111111111111","payload":{"permissions":[{"entity_name":"contact","attribute_name":"abiz_client_secret","can_read":true,"can_create":false,"can_update":false,"can_read_unmasked":"OneRecord"}]}}
```

Server-level dry-run previews previous/requested values without writing. Live calls require System Administrator. Managed profiles and the System Administrator profile are protected. The tool validates secured-column capabilities before submitting a transaction, uses row versions for updates, and reads back the affected rows. Existing User/Team assignments are preserved.

Assign or unassign one User or Team by GUID (`user_id` or `team_id`), or batch assign/unassign multiple principals via `payload.user_ids` and/or `payload.team_ids` (returns per-principal status: `updated`, `no_changes`, `duplicate`, `error`; partial failure returns `[Partial]`). Server-level dry-run previews without writing. Live changes require System Administrator.

Additional actions:
- `copy`: duplicates a profile (`target` = source profile GUID, `payload.name`, optional `payload.description`, optional `solution_name`) and all column permissions including `canreadunmasked`. Memberships are NOT copied unless `payload.include_members=true`.
- `remove_permissions`: removes only the specified `payload.permissions` (`[{entity_name, attribute_name}]`) from `target` without deleting the profile.
- `effective_permissions`: read-only lookup for a user (`target` or `payload.user_id`) using `RetrievePrincipalAttributePrivilegesRequest`, separating `effectivePrivileges`, `directProfiles`, and `teamProfiles`.
- `undo`: restores a `.fieldsecurity.json` backup including `canreadunmasked` (`0`, `1`, `3`, `null`). Legacy backups missing `canReadUnmasked` never escalate unmasked access and return `[Partial]` (`undone_partial`) for review.

```json
{"resource":"field_security","action":"assign","target":"11111111-1111-1111-1111-111111111111","payload":{"user_id":"22222222-2222-2222-2222-222222222222"}}
```

```json
{"resource":"field_security","action":"unassign","target":"11111111-1111-1111-1111-111111111111","payload":{"team_id":"22222222-2222-2222-2222-222222222222"}}
```

Delete an unmanaged profile by GUID (`action='delete'`):

```json
{"resource":"field_security","action":"delete","target":"11111111-1111-1111-1111-111111111111"}
```

Live deletion requires System Administrator, fast-fails on the built-in System Administrator profile, managed profiles, and `RetrieveDependenciesForDelete` blockers (component type `70`), follows the MCP Elicitation confirmation policy (two-factor typing of `confirmProfileName` when users or teams are assigned), saves a fail-closed `.fieldsecurity.json` backup (`backupPath`), and emits MCP progress notifications.

## `masking_rule` — Column-Level Masking Rules (`maskingrule` & `attributemaskingrule`)

Manage Dataverse Secured Masking Rules (`maskingrule`) and bind them to secured columns (`attributemaskingrule`, requires `IsSecured = true`).

- `list` (default): list `maskingrule` records (optional `payload.filter`, `payload.max_records`).
- `detail`: inspect one rule by GUID or `name` (`target`), including bound columns (`attributemaskingrule`).
- `test`: locally preview `regular_expression` + `masked_character` (default `*`) against `sample_input` or `sample_inputs` (or an existing rule via `target`). Read-only; no Dataverse write.
- `create`: create an unmanaged `maskingrule` (`unique_name` → `maskingrule.name`, `display_name`, `regular_expression`, optional `description` [defaults to `display_name` since Dataverse requires it], `masked_character`, `solution_name`, `publish`). Validates .NET regex syntax.
- `update`: update `description`, `regular_expression`, or `masked_character` by GUID or `name` (saves `.maskingrule.json` backup for `undo`). Note: `displayname` is create-only in Dataverse (`IsValidForUpdate=false`).
- `delete`: delete an unmanaged `maskingrule` (blocks if still bound to columns or dependencies exist; requires SysAdmin + MCP Elicitation; saves `.maskingrule.json` backup).
- `bind` (alias `assign_column`): bind a `maskingrule` (`target` or `payload.rule`) to `(entity_name, payload.attribute_name)` via `attributemaskingrule` (`entityname` + `attributelogicalname`). Validates that the column has `IsSecured = true`. Optional `payload.unique_name`, `solution_name`, `payload.publish` (default `true`).
- `unbind` (alias `unassign_column`): remove an `attributemaskingrule` binding by GUID (`target`) or `(entity_name, payload.attribute_name)` (requires SysAdmin + MCP Elicitation; saves `.maskingrule.json` backup).
- `list_bindings`: list `attributemaskingrule` bindings (optional filter by `entity_name` and/or `target`/`payload.rule`).
- `undo`: restore a deleted/updated masking rule or unbound column binding from `payload.backup_path` (`.maskingrule.json`).

```json
{"resource":"masking_rule","action":"test","payload":{"regular_expression":"(?<=^.{4}).+","masked_character":"*","sample_input":"Abcd123456"}}
```

```json
{"resource":"masking_rule","action":"create","solution_name":"abiz_union_hub","payload":{"unique_name":"abiz_show_first_4","display_name":"Show First 4 Chars","regular_expression":"(?<=^.{4}).+","masked_character":"*"}}
```

```json
{"resource":"masking_rule","action":"bind","target":"abiz_show_first_4","entity_name":"contact","solution_name":"abiz_union_hub","payload":{"attribute_name":"abiz_client_secret"}}
```

## `env_settings` — Environment settings

Use `resource='env_setting'`. Call `list` without a target (optional `payload.filter` substring match on key/label/column) to read curated settings (direct `organization` columns, curated `OrgDBOrgSettings` XML flags, and curated `settingdefinition` catalog entries) plus a read-only map of existing `orgdborgsettings` keys in the environment. Use `detail` with a curated key, `orgdb_raw`, or `setting:<UniqueName>`. Use `list_definitions` (optional `payload.filter`, `payload.max_records`) to discover all environment-overridable `settingdefinition` rows. Use top-level `env` to select the environment.

```json
{"resource":"env_setting","action":"set","target":"is_auto_save_enabled","payload":{"value":true}}
```

> Environment-level auditing (`is_audit_enabled`, `is_user_access_audit_enabled`) is managed exclusively via `manage_admin(resource='audit', action='set_org')`. Dataverse Search indexing is managed via `manage_admin(resource='search_index')`. Deleted records / Recycle Bin is managed via `manage_data(resource='deleted')`.

Server-level dry-run previews previous and requested values without writing or creating a backup. Live updates require System Administrator. Setting the same value returns `no_changes` without writing or creating a backup. Before mutating any environment setting, a JSON backup is saved to `.devkit/{envId}/env_setting/{yyyyMMddHHmmss}-{settingName}.json` (`backupPath` in `[Detail]`), followed by readback verification. For `date_format_string`, `date_separator`, `time_format_string`, and `locale_id`, individual users' Personal Options (`usersettings`) override org-level defaults if customized.

For app experience, lookup limits, grid wildcards, flow TTL, Teams, Azure Maps and AI columns see `env_apps_teams_ai`. See `env_orgdb` for XML flags, `env_overrides` for setting definitions and form fill assistance, and `env_mcp_clients` for allowed clients or PPAC limits.

### Direct `organization` columns

| Setting key | JSON value |
|---|---|
| `quick_find_record_limit_enabled` | Boolean. Controls the Quick Find record limit. |
| `is_auto_save_enabled` | Boolean. AutoSave for model-driven forms. |
| `modern_advanced_find_enabled` | Boolean. Modern Advanced Find experience. |
| `allow_users_hiding_system_views` | Boolean. Allow users to hide System Views in their view selector. |
| `is_duplicate_detection_enabled` | Boolean. Environment duplicate detection switch. |
| `duplicate_detection_on_create_update` | Boolean. Online create/update duplicate detection. Enabling requires environment duplicate detection. Published rules and table-level configuration also apply. |
| `max_records_for_export_to_excel` | Integer from 0 to 2147483647, matching Organization metadata. Other export service limits also apply. |
| `plugin_trace_log` | String. `"off"`, `"exception"`, or `"all"`. |
| `max_upload_file_size_bytes` | Integer from 1 to 131072000, in bytes. Applies to attachment and note uploads. |
| `max_rollup_fields_per_entity` | Integer from `0` to `50` (columns; `null` = platform default). Maximum rollup columns per table (`maxrollupfieldsperentity`). Higher limits increase async rollup job load. |
| `max_rollup_fields_per_org` | Integer from `0` to `500` (columns; `null` = platform default). Maximum rollup columns per organization (`maxrollupfieldsperorg`). Microsoft recommends `<= 200` to avoid async rollup calculation bottlenecks. |
| `date_format_string` | String (case-sensitive). Allowed: `"dd/MM/yyyy"`, `"MM/dd/yyyy"`, `"yyyy-MM-dd"`, `"d/M/yyyy"`, `"M/d/yyyy"`, `"dd-MM-yyyy"`, `"MM-dd-yyyy"`, `"dd.MM.yyyy"`, `"yyyy/MM/dd"`. |
| `date_separator` | String. Allowed: `"/"`, `"-"`, `"."`. |
| `time_format_string` | String (case-sensitive). Allowed: `"HH:mm"`, `"H:mm"`, `"h:mm tt"`, `"hh:mm tt"`, `"HH:mm:ss"`, `"h:mm:ss tt"`. |
| `locale_id` | Integer. Positive Windows LCID validated via `CultureInfo.GetCultureInfo(lcid)` (e.g., `1033`, `1066`, `2057`). |
| `pricing_decimal_precision` | Integer from `0` to `4`. Lowering precision affects display immediately and rounds values when records are subsequently saved. |
| `full_name_convention` | Integer from `0` to `7` (`0` = Last Name, First Name; `1` = First Name Last Name; `2` = Last Name, First Name Middle Initial; `3` = First Name Middle Initial Last Name; `4` = Last Name, First Name Middle Name; `5` = First Name Middle Name Last Name; `6` = Last Name First Name; `7` = Last NameFirst Name). Applies to newly created or updated records; existing records keep their stored `fullname` until saved. |
| `currency_display_option` | String. `"currency_symbol"` (`0`) or `"currency_code"` (`1`). |
| `currency_format_code` | Integer from `0` to `3` (`0` = `$123`, `1` = `123$`, `2` = `$ 123`, `3` = `123 $`). |
| `enable_bing_maps` | Boolean. Bing Maps integration (`enablebingmapsintegration`). |
| `enable_power_bi_embedding` | Boolean. Power BI visualization embedding (`powerbifeatureenabled`). |
| `prevent_social_data` | Boolean. Prevent social data in Dynamics (`disablesocialcare`). |
| `country_code_prefixing_enabled` | Boolean. Country/region code prefixing for numbers (`isdefaultcountrycodecheckenabled`). |
| `default_country_code` | String (max 10 chars, `""` to clear). Default country/region code (`defaultcountrycode`). |
| `enable_pcf_for_canvas_apps` | Boolean. Allow publishing of canvas apps with code components (`iscustomcontrolsincanvasappsenabled`). |
| `enable_async_merge` | Boolean. Allow records to be merged asynchronously in UCI (`enableasyncmergeapiforuci`). |
| `global_help_url_enabled` | Boolean. Custom help for customizable entities (`globalhelpurlenabled`). |
| `global_help_url` | String (http/https URL, max 500 chars, `""` to clear). Global custom help URL (`globalhelpurl`). |
| `enable_custom_help_panes` | Boolean. Enable Custom Help Panes (`iscontextualhelpenabled`). |
| `use_quick_find_view_for_grid_search` | Boolean. Use Quick Find view for searching on grids and sub-grids (`usequickfindviewforgridsearch`). |
| `single_table_search_enabled` | Boolean. Single table search option (`tablescopeddvsearchinapps`). |
| `show_edit_columns_on_views` | Boolean. Show the Edit columns button on views (`advancedcolumneditorenabled`). |
| `show_edit_filters_on_views` | Boolean. Show the Edit filters button on views (`advancedcolumnfilteringenabled`). |
| `show_app_activities_only` | Boolean. Show only activities configured in the app on the New activity button (`activitytypefilterv2`). |
| `advanced_settings_redirection` | Boolean. Advanced Settings redirection (`enableredirectiontomodernsettings`). |
| `mobile_offline_conflict_detection` | Boolean. Enable conflict detection for mobile offline synchronization (`isconflictdetectionenabledformobileclient`). |
| `create_canvas_apps_in_solutions` | Boolean. Create new canvas apps in Dataverse solutions (`enablecanvasappsinsolutionsbydefault`). |
| `create_flows_in_solutions` | Boolean. Create new cloud flows in Dataverse solutions (`enableflowsinsolutionbydefault`). |
| `append_help_url_parameters` | Boolean. Append parameters to custom help URL (`globalappendurlparametersenabled`). |
| `share_reassigned_records_with_original_owner` | Boolean. Share reassigned records with original owner (`sharetopreviousowneronassign`). |

## `env_apps_teams_ai` — App experience, Teams and AI

Direct `organization` columns for `resource='env_setting'`. Use `target` for the key and `payload.value` for `set`. Live changes require System Administrator. See `env_settings` for backup and readback. For setting definitions see `env_overrides`.

| Setting key | JSON value |
|---|---|
| `app_release_channel` | String. `"auto"` (`0`), `"monthly"` (`1`), `"inner"` (`2`), or `"semi_annual"` (`3`) (`releasechannel`). |
| `load_static_content_from_cdn` | Boolean. Load default static content from Content Delivery Network (`servestaticresourcesfromazurecdn`). |
| `lookup_min_chars_for_typeahead` | Integer `>= 0`. Minimum characters to trigger lookup typeahead search (`lookupcharactercountbeforeresolve`). |
| `lookup_typeahead_delay_ms` | Integer `>= 250` (ms). Delay between character inputs that trigger lookup search (`lookupresolvedelayms`). |
| `modern_readonly_grid_enabled` | String. `"on"`, `"off"`, or `""` (empty string for default) (`pcfdatasetgridenabled`). |
| `allow_leading_wildcards_in_grid_search` | Boolean. Allow leading wildcards in grid search; set `false` to prevent slow keyword filters on view pages (`allowleadingwildcardsingridsearch`). |
| `enable_email_address_validation` | Boolean. Enable Smart Email Address Validation at org level (`isemailaddressvalidationenabled`). |
| `flow_run_ttl_seconds` | Integer `>= 0` (seconds). Cloud flow run history TTL (`flowruntimetoliveinseconds`; default `2419200` = 28 days, `0` disables retention). |
| `redirect_admin_settings_to_modern_ui` | Boolean. Redirect admin settings to modern UI (`allowredirectadminsettingstomodernui`). |
| `enable_maker_switch_to_classic` | Boolean. Allow makers to switch to classic designer (`enablemakerswitchtoclassic`). |
| `allow_users_see_app_download_message` | Boolean. Show Dynamics 365 mobile app download message (`allowusersseeappdownloadmessage`). |
| `allow_legacy_client_experience` | Boolean. Allow legacy web client experience (`allowlegacyclientexperience`). |
| `legacy_app_toggle` | Boolean. Legacy app toggle (`legacyapptoggle`). |
| `default_crm_custom_name` | String (max 100 chars, `""` to clear). Default custom app name (`defaultcrmcustomname`). |
| `display_navigation_tour` | Boolean. Display navigation tour for users (`displaynavigationtour`). |
| `is_app_mode` | Boolean. Enable app mode (`isappmode`). |
| `bound_dashboard_default_card_expanded` | Boolean. Expand bound dashboard cards by default (`bounddashboarddefaultcardexpanded`). |
| `enable_microsoft_flow_integration` | Boolean. Show Power Automate on forms and sitemaps (`enablemicrosoftflowintegration`). |
| `collaboration_experience_enabled` | Boolean. Show other people viewing the same form (`iscollaborationexperienceenabled`). |
| `presence_enabled` | Boolean. Enable user presence indicators (`ispresenceenabled`). |
| `allow_read_only_record_links` | Boolean. Allow read-only record links between users (`issharinginorgallowed`). |
| `teams_meetings_from_appointments` | Boolean. Let users add and join Teams meetings from appointments (`appointmentwithteamsmeetingv2`). |
| `auto_install_d365_app_for_teams` | Boolean. Auto-install Dynamics 365 app for Teams (`isautoinstallappford365inteamsenabled`). |
| `teams_activity_feed_notifications` | Boolean. Teams activity feed notifications for sharing events (`isnotificationford365inteamsenabled`). |
| `ms_teams_enabled` | Boolean. Basic Microsoft Teams integration (`ismsteamsenabled`). |
| `ms_teams_collaboration_enabled` | Boolean. Enhanced Microsoft Teams collaboration (`ismsteamscollaborationenabled`). |
| `geospatial_limited_enabled` | Boolean. Map and address services — Limited (`isbasicgeospatialintegrationenabled`). |
| `geospatial_full_azure_maps_enabled` | Boolean. Map and address services — Full / Azure Maps (`isgeospatialazuremapsintegrationenabled`; requires third-party terms acceptance in PPAC). |
| `power_apps_maker_bot_enabled` | Boolean. Enable Copilot features for app makers (`powerappsmakerbotenabled`). |
| `ai_prompts_enabled` | Boolean. Enable AI prompts in Power Platform and Copilot Studio (`aipromptsenabled`). |
| `block_copilot_studio_session_transcripts` | Boolean (inverted). `true` blocks viewing Copilot Studio session transcripts (`blockaccesstosessiontranscriptsforcopilotstudio`). |
| `block_copilot_studio_transcript_recording` | Boolean (inverted). `true` blocks saving transcripts in Dataverse (`blocktranscriptrecordingforcopilotstudio`). |
| `copilot_studio_share_viva_insights` | Boolean. Share Copilot Studio agent data with Viva Insights (`enablecopilotstudiosharedatawithvivainsights`). |
| `copilot_studio_cross_geo_viva_insights` | Boolean. Cross-geo Viva Insights analytics sharing (`enablecopilotstudiocrossgeosharedatawithvivainsights`). |
| `block_copilot_author_authentication` | Boolean. Block maker-provided credentials in Copilot Studio (`blockcopilotauthorauthentication`). |

## `env_orgdb` — Curated `OrgDBOrgSettings` XML flags

Use `resource='env_setting'` with the curated key in `target`. Live changes require System Administrator. See `env_settings` for the write contract and backup.

Stored in `organization.orgdborgsettings`. Writes are restricted to curated keys (preserving all other XML elements); use `action='detail', target='orgdb_raw'` for read-only inspection of all XML keys present in the environment.

| Setting key | XML element (`orgdborgsettings`) | JSON value |
|---|---|---|
| `disable_empty_address_record_creation` | `CreateOnlyNonEmptyAddressRecordsForEligibleEntities` | Boolean (default `false`). |
| `enable_deletion_of_address_records` | `EnableDeleteAddressRecords` | Boolean (default `false`). |
| `block_deletion_of_oob_attribute_maps` | `BlockDeleteManagedAttributeMap` | Boolean (default `true`). |
| `enable_tds_endpoint` | `EnableTDSEndpoint` | Boolean (default `true`). |
| `enable_attachment_security` | `EnableAttachmentSecurity` | Boolean (default `false`). |
| `always_move_record_to_owner_business_unit` | `AlwaysMoveRecordToOwnerBusinessUnit` | Boolean (default `true`). |
| `enable_ownership_across_business_units` | `EnableOwnershipAcrossBusinessUnits` | Boolean (default `false`). Publish customizations after changing. |
| `search_and_copilot_index_mode` | `SearchAndCopilotIndexMode` | Integer `0..2` (default `0`). Dataverse Search & Copilot indexing mode. |

## `env_overrides` — Environment `settingdefinition` overrides (`SaveSettingValue`)

Use `resource='env_setting'`. Live changes require System Administrator. See `env_settings` for backup and readback.

Curated aliases:
- `form_fill_assistance`: `"on"`, `"off"`, or `"default"` (updates all 4 Form Fill Assistance settings atomically, saves a backup, and supports `action='undo'`).
- `natural_language_grid_search` (`NLGridSearchSetting`), `ai_chart_generation` (`NLChartDataVisualizationSetting`), `copilot_in_apps` (`appcopilotenabled`), `ai_insight_cards_forms_mode` (`EnableFormInsightsAppSetting`): `"on"`, `"off"`, or `"default"`.
- `ai_chart_styling` (`NLChartConvergeStylingSetting`), `ai_insight_cards_forms` (`EnableFormInsights`), `ai_insight_cards_views` (`EnableGridInsights`), `enable_copilot_answer_control` (`EnableCopilotAnswerControl`), `enable_generative_pages` (`EnableGenerativePages`), `enable_power_bi_quick_report` (`EnablePowerBIQuickReport`), `allow_mentions_in_rte` (`MentionsInNotes`), `enable_canvas_app_security_roles` (`PowerAppsAppLevelSecurityRolesEnabled`), `enable_plan_security_roles` (`PlanShareSecurityRolesEnabled`), `show_share_button` (`UCIShareButton`): Boolean.

Generic access for any environment-overridable `settingdefinition`:
- `{"resource":"env_setting","action":"list_definitions","payload":{"filter":"Copilot","max_records":50}}`
- `{"resource":"env_setting","action":"detail","target":"setting:EnableGenerativePages"}`
- `{"resource":"env_setting","action":"set","target":"setting:EnableGenerativePages","payload":{"value":false}}`
- `{"resource":"env_setting","action":"reset_override","target":"setting:EnableGenerativePages"}` — removes ONLY the environment-level `organizationsetting` override (never deletes `settingdefinition`, `appsetting`, or `usersettings`), saves a backup compatible with `action='undo'`, and reads back the inherited effective value. No-op (`changed: false`) if no environment override exists; blocks read-only, app-only (`overridablelevel=2`), and unknown definitions.

Form fill assistance uses setting definitions and environment overrides. List advertises the target. Detail reads the four settings and their defaults/overrides. Set submits all changed overrides in one transaction and reads them back. The stored modes are Default (0), Off (1) and On (2). App-specific overrides and platform governance can affect the resulting app experience. Use App `get_settings`/`set_setting` to inspect or change an individual app override. Browser refresh/cache clearing can be required for users to see a change.

```json
{"resource":"env_setting","action":"set","target":"form_fill_assistance","payload":{"value":"off"}}
```

Microsoft documents [AutoSave behavior](https://learn.microsoft.com/en-us/power-apps/maker/model-driven-apps/manage-auto-save), [MDA feature settings](https://learn.microsoft.com/en-us/power-platform/admin/settings-features), and the [Organization columns and ranges](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/reference/entities/organization). Environment setting overrides use the [setting override API](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/webapi/reference/savesettingvalue) and respect [app-level settings](https://learn.microsoft.com/en-us/power-apps/user/form-filling-assistance).

## `env_mcp_clients` — Allowed MCP clients (`allowedmcpclient`) and PPAC limits

- **Allowed MCP clients list:** Manage Dataverse `allowedmcpclient` records directly with `query_data` (read) and `manage_data(resource='record', entity_name='allowedmcpclient', action='create'|'update'|'delete')` (`name`, `uniquename`, `applicationid`, `isenabled`).
- **Control-plane only (not in Dataverse API):** Block unmanaged customizations (use `Set-AdminPowerAppEnvironment`), Anthropic/Mistral/Preview AI models, Dataverse MCP server GA/Preview master toggles, Power Apps Code Apps, TDS user-level access control toggle, Work IQ, and Prompt/Formula AI control-plane toggles must be configured in Power Platform Admin Center / M365 Admin Center.

## `publisher` — Publisher

Use `resource='publisher'` with `action='list'` (default), `'detail'`, `'create'`, `'update'`, `'delete'`, or `'undo'`. Supports optional website (`website_url`) and contact fields (`email`, `phone`, `address_line1`, `address_line2`, `city`, `state_or_province`, `postal_code`, `country`); omitted keys remain untouched, while `null`/`""` clears explicitly without altering `prefix`.
For hierarchy security (distinct from table metadata hierarchy), use `resource='hierarchy'` with `list_positions` (`max_records`), `detail_position` (`target`/`position_id`), `create_position` (`name`, `parent_position_id`, `description`), `update_position` (`position_id`, `name`, `parent_position_id`, `description`; blocks cycles), `delete_position` (blocks when users/child positions exist), `assign_position` (`user_id`, `position_id`; never alters manager), `inspect_model`, and `configure_model` (`enabled`, `model`, `use_position_hierarchy`, `max_depth`; preserves `max_depth` when omitted, previews org-wide impact).

```json
{"resource":"publisher","action":"create",
 "payload":{"display_name":"Contoso Publisher","prefix":"ctr","description":"Core customizations"}}
```

- `prefix` must be 2–8 lowercase ASCII letters/digits starting with a letter and cannot be a reserved prefix (`mscrm`, `crm`, `msdyn`, etc.). `prefix` and `unique_name` are immutable after creation.
- `option_value_prefix` must be `10000`–`99999` (auto-selected when omitted).
- `delete` requires System Administrator, fast-fails on read-only/Microsoft/Default publishers and when any `solution` still references the publisher, follows MCP Elicitation confirmation, saves a fail-closed `.publisher.json` backup (`backupPath`), and emits MCP progress notifications.

## `connection_ref` — Connection References

Use `resource='connection_ref'` with `action='list'` (default; optional `solution_name`, `payload.unbound_only`, `payload.max_records`), `'detail'`, `'create'`, `'update'`, `'bind'`, `'unbind'`, `'delete'`, or `'undo'`.
- `create`: requires `target` (or `payload.logical_name`) and `payload.connector_id`, optional `display_name`, `description`, `connection_id`, and unmanaged `solution_name`. Blocks duplicate logical names.
- `update`: updates `display_name`, `description`, `connector_id`, or `connection_id` on unmanaged references (`connectionreferencelogicalname` is immutable; metadata fields are blocked on managed references).
- `bind`: sets `connection_id` and rejects connector mismatches when `payload.connector_id` is supplied.
- `unbind`: verifies `connectionreference.connectionid` metadata (`IsValidForUpdate` and nullable) and warns about dependent components before clearing `connectionid` via MCP Elicitation confirmation. Preserves both the reference and underlying connection.
- `delete` selects by GUID or logical name in `target`, fast-fails on managed references and dynamic `RetrieveDependenciesForDelete` blockers (such as Cloud Flows referencing the connection reference), follows MCP Elicitation confirmation, saves a fail-closed `.connectionref.json` backup (`backupPath`), and emits MCP progress notifications.

## `solution_lifecycle` — Solution Lifecycle

Use `resource='solution'` with `action='list'` (default), `'detail'`, `'create'`, `'update'`, `'add_component'`, `'remove_component'`, `'export'`, `'import'`, `'validate_settings'`, `'history'`, `'import_log'`, `'export_translation'`, `'validate_translation'`, `'import_translation'`, `'update_labels'`, `'clone_patch'`, `'clone_solution'`, `'preflight_upgrade'`, `'apply_upgrade'`, `'stage_and_upgrade'`, `'uninstall'`, `'delete'`, `'undo'`, `'remove_active_layer'`, or the 11 Managed-to-Unmanaged Solution REA actions (`'rea_preflight'`, `'rea_layer_delta'`, `'rea_canvas_app'`, `'rea_pcf'`, `'rea_plugin'`, `'rea_webresource'`, `'rea_report'`, `'rea_ui'`, `'rea_scan_guids'`, `'rea_connector'`, `'rea_replay_config'` — see `docs://solution_rea_guide`).

```json
{"resource":"solution","action":"create",
 "payload":{"display_name":"Contract Management","unique_name":"ContractManagement","publisher":"ctr","version":"1.0.0.0"}}
```

- `list` returns unmanaged visible solutions by default (`payload.include_managed=true` includes managed).
- `export` saves the `.zip` archive to `{workspace}/.devkit/{envId}/solution/` (or a workspace-scoped `payload.output_path`) and returns `savedPath`, `sizeBytes`, and `sha256`.
- `add_component` adds an existing Dataverse component to an unmanaged custom solution. Pass the solution Display name, unique name, or GUID in `target` (or `solution_name`), and in `payload` pass `component_id` (GUID) and `component_type` (integer, e.g. `70` for Field Security Profile), plus optional `add_required_components` (bool, default `false`), `do_not_include_subcomponents` (bool, defaults to `true` for Entity `component_type: 1` and `false` for all other component types because Dataverse rejects `true` on non-Entity roots), and `included_component_settings_values` (string[]). Rejects managed and protected system solutions, returns `status: "no_changes"` if the component is already in the target solution, and supports server-level dry-run. To find missing required components (`requiredObjectId`, `requiredComponentType`), run `inspect_diagnostics(resource='health_check', options={'solution_name':'...','checks':['missing_dependencies']})`.

```json
{"resource":"solution","action":"add_component","target":"MySolution",
 "payload":{"component_id":"11111111-1111-1111-1111-111111111111","component_type":70}}
```

- `remove_component` removes a component reference from an unmanaged custom solution via `RemoveSolutionComponentRequest` without deleting the underlying component from Dataverse (it remains in the Default solution). Pass the solution Display name, unique name, or GUID in `target` (or `solution_name`), and in `payload` pass `component_id` (GUID) and `component_type` (integer, e.g. `50` for Ribbon Customization / `ApplicationRibbon`, `70` for Field Security Profile). Rejects managed and protected system solutions, returns `status: "no_changes"` when the component is not in the target solution, supports server-level dry-run, and returns `rootComponentBehavior` plus `undo` metadata (`action: "add_component"`) to re-add it.

```json
{"resource":"solution","action":"remove_component","target":"MySolution",
 "payload":{"component_id":"10d157b0-44ef-f111-84e9-6045bd566457","component_type":50}}
```

- Solution import (sync or async) requires System Administrator and follows the MCP Elicitation confirmation policy. Review the environment, package hash and all changes. The detected table flags may be incomplete. Import can permanently enable settings.
- Managed solution upgrades & uninstall (no undo):
  - `preflight_upgrade`: read-only check of managed status, installed vs `_Upgrade` holding version, and `RetrieveDependenciesForUninstallRequest`.
  - `apply_upgrade`: executes `DeleteAndPromoteRequest` on an already-staged `_Upgrade` holding solution after version/dependency checks and 2FA confirmation.
  - `stage_and_upgrade`: executes `StageAndUpgradeAsyncRequest` (`payload.async=true`, default) or `StageAndUpgradeRequest` from `payload.file_path` (never chains `DeleteAndPromote`).
  - `uninstall`: executes `UninstallSolutionAsyncRequest` for managed solutions only (never falls back to unmanaged `delete`), after dependency check and 2FA confirmation.
- Solution history, import logs, deployment settings, export flags, and translations:
  - `history` / `import_log`: reads `msdyn_solutionhistory` (paged/filtered via `from_date`, `to_date`, `status`, `page`, `cursor`, `max_records`) and `importjob` XML errors (`import_job_id`, `async_operation_id`; with separate `asyncoperation` status and fallback ID marking); also available via `inspect_diagnostics(resource='solution_history')`.
  - `validate_settings`: validates `settings_file` / `settings_json` (`EnvironmentVariables`, `ConnectionReferences`) with secret redaction and zero writes. `import` (`file_path`, optional `overwrite_unmanaged_customizations` default `true`, `publish_workflows` default `true`, `holding_solution` default `false`, `async` default `false`) validates optional settings before `ImportSolutionRequest` (`ComponentParameters`). `export` (`managed`, `output_path`) accepts optional `export_settings` for all 11 `Export*` flags without setting `false` for omitted keys. `clone_patch` / `clone_solution` accept `display_name` and `target_version` (and `postpone_until` where applicable).
  - `export_translation` (`output_path`) / `validate_translation` (`file_path`) / `import_translation` (`file_path`) / `update_labels` (`entity_name`, `attribute_name`, `option_value`, `labels` LCID->text map, `lcids`): exports/validates/imports solution translation ZIPs (`ExportTranslationRequest` / `ImportTranslationRequest`) and patches localized labels per LCID (`UpdateEntityRequest` / `UpdateAttributeRequest` / `UpdateOptionValueRequest`) while preserving untouched LCIDs, validating provisioned languages, never touching RESX, and never auto-publishing (`published=false`). Read localized labels via `inspect_metadata(resource='tables', options={action:'get_labels'})`.
- Live `import`, `clone_patch`, `clone_solution`, and `delete` require System Administrator and follow the MCP Elicitation confirmation policy. `delete` targets unmanaged custom solutions only, fast-fails if child patches exist (`parentsolutionid`), requires two-factor confirmation (`confirmDeleteSolution` + typing `unique_name` into `confirmSolutionName`), saves a fail-closed `.solution-manifest.json` backup (`backupPath`), and emits MCP progress notifications. Server-level dry-run previews without writing.

## `remove_active_layer` — Remove an unmanaged Active layer

```json
{"resource":"solution","action":"remove_active_layer","target":"11111111-1111-1111-1111-111111111111","payload":{"component_type":1}}
```

Pass the component's `objectId` in `target` and its integer type in `payload.component_type`. Use `inspect_metadata(resource='component_layers')` to inspect the stack. Server-level dry-run previews the Active layer and the next layer without writing. The only-layer/base case is blocked.

Live removal requires System Administrator and follows the MCP Elicitation confirmation policy. When the client supports forms, the server shows the environment, component, Active layer and next layer. Let the user answer the form. A tool argument or AI-generated response cannot satisfy confirmation. The call stops if the layer stack changes during confirmation. Before removing the Active layer, the tool saves a fail-closed `.activelayer.json` metadata snapshot (`backupPath`) and emits MCP progress notifications. The tool checks for the Active layer after removal. Unmanaged customizations discarded by Dataverse cannot be undone. Use the dedicated action for removal.

## `publish` — Publish

Use `resource='publish'` with `action='publish'` or omit the action. Pass comma-separated table logical names in top-level `target` (or `entity_name`). Payload target lists (`optionset_names`, `dashboards`, `webresources`, `appmodules`) are comma-separated strings. `include_ribbons`, `include_global_optionset`, and `include_sitemap` are booleans. With no targets, the tool runs PublishAll. Pending irreversible table settings require confirmation (`confirmPublishTableCapabilities`, governed by startup elicitation bypass policy). Automatic publish is withheld if the scope is unverified or includes unapproved flags. Review the draft before retrying.

```json
{"resource":"publish","target":"account,contact","payload":{"webresources":"prefix_/review.js"}}
```


## `audit` — Audit Configuration & Cleanup (`resource='audit'`)

Actions: `status` (default), `set_org`, `set_table`, `set_column`, `set_retention`, `list_partitions`, `delete_record_history`, `purge_logs`.
- `status`: inspect org-level `isAuditEnabled`/`isUserAccessAuditEnabled`/`isReadAuditEnabled`/`retentionDays` and audited tables (optional `payload.custom_only`), or pass `entity_name`/`target` to list audited columns on a specific table.
- `set_org` / `set_table` / `set_column`: server-level dry-run previews without writing. `set_org` updates `is_audit_enabled`, `is_user_access_audit_enabled`, and `is_read_audit_enabled` independently (PATCH diff contains only requested flags and re-reads all three). Disabling audit requires System Administrator and **MCP Elicitation** confirmation.
- `set_retention`: updates `organization.auditretentionperiodv2` in days (`1..365000` or `-1` forever); warns when shortening and never invokes `DeleteAuditData`.
- `list_partitions`: executes `RetrieveAuditPartitionListRequest` and distinguishes populated, empty, permission-denied, and unsupported environments.
- `delete_record_history`: GDPR purge of all audit change history for a single record via `DeleteRecordChangeHistoryRequest` (`entity_name` + `target` or `payload.record_id`). Requires System Administrator and **2FA confirmation** (typing exact table logical name). Returns `deletedEntriesCount`.
- `purge_logs`: purges historical audit logs older than a mandatory cutoff (`payload.older_than_days >= 1` OR `payload.before_date` ISO UTC date strictly in the past). Supports `payload.mode='bulk_delete'` (default — submits an asynchronous `BulkDeleteRequest` on `audit`, works on all orgs) or `payload.mode='partitions'` (executes `DeleteAuditDataRequest(EndDate)` for partition-based/CMK audit cleanup, requires `prvDeleteAuditPartitions`, returns `partitionsDeleted`; the active partition is never deleted). Defaults to `payload.preview=true`; live execution (`preview=false`) requires System Administrator and **2FA confirmation** (typing `PURGE_AUDIT_LOGS`).

## `diagnostics` — Operational Logs Cleanup, Job Control & Schedules (`resource='diagnostics'`)

Actions: `cleanup` (default), `cancel_job`, `pause_job`, `resume_job`, `retry_job`, `list_schedules`, `create_schedule`, `cancel_schedule`.
- `cleanup`: submits an asynchronous Dataverse `BulkDeleteRequest` to reclaim DB/Log storage for `target` (or `payload.target_type`): `'plugin_traces'` (`plugintracelog`), `'system_jobs'` (`asyncoperation`), `'bulk_delete_jobs'` (`bulkdeleteoperation`), or `'import_files'` (`importfile`). Always filters `createdon < cutoffUtc` using `payload.older_than_days` (default `30`, minimum `1`). Defaults to `payload.preview=true`; live submission requires System Administrator and MCP Elicitation confirmation.
- `cancel_job` / `pause_job` / `resume_job`: controlled `asyncoperation` state/status transitions via write channel with post-update re-read (dry-run, SysAdmin, confirmation). `retry_job` is blocked (`unsupported_retry`, 0 writes) when no safe dedicated retry message exists.
- `list_schedules` / `create_schedule` / `cancel_schedule`: manages recurring `plugintracelog` BulkDelete schedules (UTC `start_time` + optional `timezone`, `recurrence`, duplicate-schedule guard, preview/dry-run); `cancel_schedule` blocks canceling default system background cleanup jobs.

## `team` — Team Lifecycle & Membership (`resource='team'`)

Actions: `list`, `detail`, `list_members`, `create`, `update`, `delete`, `add_members`, `remove_members` (default when action omitted).
- `list` / `detail` / `list_members`: read-only paginated inspection of teams and direct `teammembership` users (including disabled users).
- `create`: creates Owner (`owner`), Access (`access`), AAD Security Group (`aad_security_group`), or AAD Office Group (`aad_office_group`) teams (`payload.name`, `payload.description`, `payload.business_unit_id`, optional `payload.administrator_id`, `payload.team_type`; Entra types require `payload.aad_object_id` and accept `payload.membership_type`: `members_and_guests`|`members`|`owners`|`guests`). `list` accepts `payload.name_filter`, `business_unit_id`, `team_type`, `max_records`.
- `update` / `delete`: protects default Business Unit teams (`isdefault=true`) and system-managed record Access Teams; blocks mutating create-only `team_type`, `aad_object_id`, and `membership_type`.
- `add_members`: adds users via `AddMembersTeamRequest` (deduplicates input, skips existing members, blocks default/Access/Entra-managed group teams).
- `remove_members`: removes one or more users from an Owner or AAD team via `RemoveMembersTeamRequest` (`target` or `payload.team_id`, plus `payload.user_id` or `payload.user_ids`). Fast-fails on missing teams (404), default Business Unit teams (`isdefault=true`), and Access Teams (`teamtype=1`, use `manage_data(resource='record', action='remove_from_access_team')` instead). Follows MCP Elicitation confirmation and emits progress notifications.
- Related collaboration resources: `resource='queue'` (`list`, `detail`, `create`, `update`, `delete`, `list_members`, `add_member`, `remove_member`; payload keys: `name`, `description`, `email_address`, `queue_view_type`, `owner_id`, `queue_id`, `principal_id`, `principal_type`, `user_id`, `max_records`) manages public/private queues and queue memberships; `resource='connection_role'` (`list`, `detail`, `create`, `update`, `delete`, `associate_roles`, `disassociate_roles`; payload keys: `name`, `description`, `category`, `object_types`, `associated_role_id`, `associated_role_ids`, `solution_name`, `max_records`) manages connection roles and reciprocal role associations.

## `search_index` — Dataverse Search & Quick Find Columns (`resource='search_index'`)

Actions: `status` (default), `search_status`, `reindex`, `set_org`, `set_table`, `set_find_columns`.
- `status`: inspects organization Dataverse Search state and per-table search/Quick Find status (optional `target`/`entity_name` table selector, or `payload.custom_only=true`).
- `search_status`: read-only Dataverse Search provisioning and per-table index sync status via `searchstatus` (`reindexSupported=false`, `isIndexing`, `entityStatuses`; 0 writes).
- `reindex`: read-only guard — checks `searchstatus` (reports `already_indexing` / `not_provisioned` / `unsupported` with 0 writes). Public Dataverse Search APIs do not expose a force re-index command or job ID; DevKit never toggles Search or edits Quick Find views to simulate re-indexing.
- `set_org`: enables or disables Dataverse Search at the organization level via `payload.enabled` (disabling requires MCP Elicitation confirmation).
- `set_table`: enables (requires published Change Tracking) or disables search indexing (`SyncToExternalSearchIndex`) on a table via `target` or `entity_name` and `payload.enabled` (optional `payload.publish=true`).
- `set_find_columns`: updates Quick Find View (`querytype=4`) Find Columns for `target` or `entity_name` using `payload.columns` (replace all), `payload.add_columns`, or `payload.remove_columns` (optional `payload.publish=true`).

## `user` — System Users & Application Users (`resource='user'`)

Actions: `list` (default), `detail`, `provision_app_user`, `enable`, `disable`, `move`, `reassign`. Omit `entity_name` and `solution_name`.
- `list` / `detail`: read-only inspection of `systemuser` records (optional `payload.business_unit_id`, `payload.include_disabled`, `payload.application_users_only`, `payload.name_filter`, `payload.max_records`).
- `provision_app_user`: checks for duplicate `payload.application_id` and enabled `payload.business_unit_id` (plus `first_name`, `last_name`, `email`) before creating an Application User (`Entity("systemuser")`). Does not auto-assign roles or manage Entra/Power Platform tenant state (use `pac admin assign-user --application-user` when appropriate).
- `enable` / `disable`: single-user `isdisabled` update separated from Entra/license management. Blocks self-disable (`WhoAmIRequest`) and disabling the last active System Administrator. Supports `payload.preview`, server dry-run, and MCP Elicitation confirmation.
- `move`: previews BU change and direct role impact, then runs `SetBusinessSystemUserRequest` (`business_unit_id`, optional `reassign_principal_id`, `reassign_principal_type`: `systemuser`|`team`, `do_not_move_all_records`). Never automatically invokes `ReassignObjectsSystemUserRequest`.
- `reassign`: separate operation calling `ReassignObjectsSystemUserRequest` for all applicable records (unfiltered) to `payload.target_owner_id` (`payload.target_owner_type`: `systemuser` | `team`). Surfaces mid-flight faults explicitly.

## `business_unit` — Business Units (`resource='business_unit'`)

Actions: `list` (default), `detail`, `create`, `update`, `set_parent`, `enable`, `disable`, `delete`. Omit `entity_name` and `solution_name`.
- Root BU (`parentbusinessunitid == null`) is hard-protected: `set_parent`, `disable`, and `delete` are always blocked.
- `create` / `update`: validates parent BU (`payload.parent_id`, `name`, `description`, `division_name`, `cost_center`, `website_url`, `email`, `phone`, `address_line1`, `address_line2`, `city`, `state_or_province`, `postal_code`, `country`) and redirects parent changes to `set_parent` (`payload.parent_id`) so cycle checks cannot be bypassed.
- `set_parent`: loads the full BU hierarchy, rejects self-cycles, descendant cycles (e.g., `B1 -> B2 -> B1`), and disabled parents before calling `SetParentBusinessUnitRequest`.
- `disable`: separate from `delete`; blocks when active child BUs or active users still depend on the BU.
- `delete`: requires the BU to be disabled first (`isdisabled == true`) and free of child BUs, users, and non-default teams.

## `retention_policy` — Long-Term Data Retention Policies (`resource='retention_policy'`)

Actions: `list` (default), `detail`, `validate`, `create`, `update`, `suspend`, `resume`, `delete`, `status`. Omit `solution_name`; pass the table logical name in `entity_name` and policy GUID/name in `target`.
- Strictly scoped to `retentionconfig` (`Type=0` Archival) and `retentionoperation` + `asyncoperation` monitoring; separated from Recycle Bin and Bulk Delete (`DEVKIT-DELETE-001`).
- Requires `IsRetentionEnabled=true` on target table metadata, non-empty FetchXML `payload.criteria` with at least one `<condition>`, UTC-normalized `payload.start_time` (with optional `payload.timezone`), and `payload.recurrence`. Blocks duplicate names and conflicting active schedules.
- `validate`: runs local checks plus `ValidateRetentionConfig` with zero writes.
- `suspend` / `resume`: idempotent (`alreadySuspended` / `alreadyActive` with zero writes); `resume` updates the existing policy with a valid future schedule and never creates a duplicate policy. `suspend` notes that in-flight runs are not guaranteed to stop. `list` / `detail` / `status` accept optional `payload.state` (`active`|`inactive`|`suspended`), `payload.include_operations`, `payload.max_records`.
- `delete`: removes only the `retentionconfig` record (`recordsDeleted=false`); never submits record deletions or promises restoration of previously archived/deleted data.

## `currency` — Transaction Currencies & Exchange Rates (`resource='currency'`)

Actions: `list` (default), `detail`, `create`, `update`, `set_rate`. Omit `entity_name` and `solution_name`; pass currency GUID or 3-letter ISO code in `target`.
- Manages Dataverse `transactioncurrency` and identifies the organization's `basecurrencyid`. Never fetches external rates or alters user personal currency defaults (`usersettings`).
- `create`: requires 3-letter ASCII `iso_code`, `name`, `symbol`, integer `precision` (`0..4`), and positive decimal `exchange_rate` (`> 0`). Blocks duplicate ISO codes.
- `update` / `set_rate`: validates positive decimal `exchange_rate` (`name`, `symbol`, `precision`, `exchange_rate`; `list` accepts `include_inactive`, `max_records`) and blocks changing the exchange rate of the organization's base currency. Supports dry-run, System Administrator check, and confirmation.

## `service_endpoint` — Service Endpoints & Webhooks (`resource='service_endpoint'`)

Actions: `list` (default), `detail`, `check_steps`, `register`, `update`, `unregister`. Omit `entity_name` and `solution_name`; pass endpoint GUID or name in `target`.
- Keeps `serviceendpoint` protected from generic CRUD. Supports only `Queue` (`2`/`6`), `Topic` (`5`), `EventHub` (`7`), and `Webhook` (`8`); rejects unsupported contracts (e.g., `10` Managed Data Lake).
- Validates HTTPS `url` + webhook `auth_type`/`auth_value` for Webhook, and `namespace_address` + `path` + `auth_type` + credentials (`sas_key_name`, `sas_key`, `contract`, `message_format` `1|2|3`, `namespace_format` `1|2`, `user_claim` `1|2|3`, `description`) for Service Bus / Event Hub. Never calls `TriggerServiceEndpointCheck` or sends live test events.
- Secrets (`auth_value`, `sas_key`, tokens) are redacted (`[REDACTED]`) in all responses, previews, and errors.
- `unregister`: checks dependent `sdkmessageprocessingstep` rows and blocks with step IDs unless `payload.remove_steps=true` is passed and explicitly confirmed.

## `sharepoint` — SharePoint Sites & Document Locations (`resource='sharepoint_site' | 'document_location'`)

Actions: `list` (default), `detail`, `validate`, `create`, `update`, `delete`. Omit `entity_name` and `solution_name`; pass record GUID or name in `target`.
- Validates `https://` `absolute_url` (same tenant host as `allowed_tenant_host` or existing default `sharepointsite`), rejects path traversal (`..`, `%2e%2e`, backslashes, root-relative paths) in `relative_url`, checks parent chain cycles (`parent_id`, `parent_type`: `sharepointsite`|`sharepointdocumentlocation`), and verifies `regarding_entity`/`regarding_id` (plus optional `name`, `description`, `is_default`, `site_type`, `location_type`, `service_type`, `max_records`).
- `delete`: blocks if child `sharepointsite` or `sharepointdocumentlocation` records exist; deleting a leaf removes ONLY the Dataverse metadata record and never deletes files or folders in SharePoint.
