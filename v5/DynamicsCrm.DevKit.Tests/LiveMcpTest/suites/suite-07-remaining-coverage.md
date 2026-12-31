# Suite 7 — Remaining Catalog Coverage (Batch 1: 10 cases)

> **Folder đọc:** `suites/suite-07-remaining-coverage.md`  
> **Folder lưu kết quả:** `results/<RUN_ID>/07.remaining-coverage.md`  
> **Mục tiêu:** Phủ nốt toàn bộ 4 `resource` còn lại chưa chạy ở Suites 0–6 (`manage_ui.table_grid`, `manage_data.deleted`, `manage_data.demo`, `manage_admin.search_index`) cùng các `export_format`, `method`, `detail_level`, `action` và `options/payload keys` còn lại trong `CatalogChecklist.remaining.md` — **không để lại rác trên Dataverse**.

---

### `S7-01` · `query_data` — Full `export_format` Matrix (`auto`, `none`, `csv`, `json`, `import_json`)
- **Calls:** Chạy FetchXML nhẹ trên `systemuser` (`max_records=2`, có `<order>`) với lần lượt `export_format="csv"`, `"json"`, `"import_json"`, `"none"`, `"auto"`.
- **Assert:** `csv`/`json`/`import_json` ghi file vào `.devkit/<env>/exports/` và trả `exportPath`; `none`/`auto` trả inline.

### `S7-02` · `execute_webapi` — Remaining HTTP Methods (`PATCH`, `PUT`, `DELETE`)
- **Calls:** Chạy `PATCH` và `DELETE` trên `env="dry-test"` (`statusText="Not executed"`), và kiểm tra guardrail `PUT` trên single-property endpoint (`Only verified Dataverse row CRUD endpoints are allowed`).

### `S7-03` · `inspect_metadata` — `detail_level="standard"`, `names`, `table_type` & Full `impact` Flags
- **Calls:** `tables(detail_level="standard", options={names:["account","contact"], table_type:"standard"})` và `impact(name="account", options={include_sdk_dependencies:true, include_formulas:true, include_plugins:true, include_workflows:true, max_items_per_category:5})`.

### `S7-04` · `inspect_automation` — Step Filters (`message_name`, `stage`, `mode`, `type_name`, `include_config`), `workflows` & `flows` Filters
- **Calls:** `plugins(entity_name="account", options={message_name:"Update", stage:"preoperation", mode:"sync", type_name:"Plugin", include_config:true})`, `workflows(options={mode:"background", trigger_field:"name"})`, `flows(options={status_filter:"active", owner_filter:"DEVKIT"})`.

### `S7-05` · `inspect_diagnostics` — Filter Options on `audit`, `plugin_traces`, `health_check`
- **Calls:** `audit(options={from_date, to_date, operation:"create", user_filter:"DEVKIT"})`, `plugin_traces(options={type_name:"Plugin", message_name:"Update"})`, `health_check(options={checks:["active_layers","env_vars"], severity_filter:"warning"})`.

### `S7-06` · `manage_data(resource="deleted")` — Recycle Bin (`status` & `set_retention`)
- **Calls:** `status` trên `live-test`, `set_retention(retention_days=30)` trên `dry-test` (`no_changes` / `not_executed`).

### `S7-07` · `manage_data(resource="demo")` — Demo Data Generator (`generate` on `dry-test`)
- **Calls:** `generate` trên `account` (`env="dry-test"`, `payload={count:2, from_date:"2026-01-01", to_date:"2026-12-31", fields:"name,telephone1", seed:42}`).
- **Assert:** Trả `status="not_executed"` với 2 bản ghi mẫu sinh deterministic theo `seed=42`.

### `S7-08` · `manage_admin(resource="search_index")` — `search_status`, `reindex` & `set_find_columns`
- **Calls:** `search_status` trên `live-test`; `reindex(entity_name="account")` trên `dry-test` (xác nhận `[Blocked]` `unsupported`); `set_find_columns(entity_name="account", payload={add_columns:["accountnumber"]})` trên `dry-test`.

### `S7-09` · `manage_ui(resource="table_grid")` — `detail` & `bind_control` (Dry-Run)
- **Calls:** `detail(entity_name="account")` trên `live-test`; `bind_control(entity_name="account", payload={custom_control_name:"MscrmControls.Grid.GridControl", form_factors:[0]})` trên `dry-test` (`status="not_executed"`).

### `S7-10` · `manage_commanding(ribbon)` (`buttons`, `rebuild_cache`) & `manage_admin(role)` (`compare`, `list_bu_roles`, `get_misc_privileges`)
- **Calls:** `ribbon buttons` trên `account` (`live-test`), `ribbon rebuild_cache` trên `account` (`dry-test`); `role compare` (`App Opener` vs `Basic User`, `only_differences=true`), `list_bu_roles(target="App Opener")`, `get_misc_privileges(target="App Opener")`.

---

## Batch 2 — Org-Level Admin Toggles (Turn ON & Verify — Kept ON)

### `S7-11` · `manage_admin(resource="audit")` — Turn ON Org Auditing (`set_org`, `set_retention` Dry-Run)
- **Calls:** `set_org(is_audit_enabled=true, is_user_access_audit_enabled=true, is_read_audit_enabled=true)` → `status` xác nhận `isAuditEnabled=True` → `set_retention(retention_days=90)` trên `dry-test` (`not_executed`). *(Giữ ON trên org Sandbox theo yêu cầu.)*

### `S7-12` · `manage_admin(resource="hierarchy")` — Turn ON Position Hierarchy (`configure_model`, `list_positions`)
- **Calls:** `configure_model(enabled=true, use_position_hierarchy=true, max_depth=3)` → xác nhận `disabled → position` → `list_positions`. *(Giữ ON trên org Sandbox.)*

### `S7-13` · `manage_data(resource="deleted")` — Turn ON Recycle Bin (`turn="on"`, `list`)
- **Calls:** `turn(turn="on")` → xác nhận bật Soft-Delete (`retention=30 days`) → `list(entity_name="account")` trả về các bản ghi đã xóa có thể khôi phục (`canRestore=true`). *(Giữ ON trên org Sandbox.)*

### `S7-14` · `manage_admin(resource="env_setting")` — Turn ON `plugin_trace_log="all"` & Setting Definition (`list_definitions`, `set`)
- **Calls:** `list(filter="trace")` → `set(target="plugin_trace_log", value="all")` (`off → all`); `list_definitions(filter="Grid")` → `set(target="setting:EnableNLGridSearch", value=true)`. *(Giữ ON trên org Sandbox.)*

### `S7-15` · `manage_admin(resource="user_setting")` — `list_currencies`, `preview`, `validate`, `bulk_compare`
- **Calls:** `list_currencies` (`USD`), `preview(all_users=true, operation="apply_preset", preset="vi-VN")`, `validate(all_users=true)`, `bulk_compare(all_users=true, preset="vi-VN")`.

### `S7-16` · `manage_admin(search_index, set_org)` + `query_data` (`search`, `suggest`, `autocomplete`) — 100% Section 3 Coverage
- **Calls:** `manage_admin(resource="search_index", action="status")` → `set_org(enabled=true)` (giữ ON trên Sandbox) → `status(custom_only=true)` (`12` custom indexed tables) → `query_data(mode="search_status")` (`provisioned`) → `query_data(mode="search", query="account")` & `entities="account", orderby="name asc", skip=0, max_records=10` → `query_data(mode="suggest", query="acc")` & `fuzzy=true` → `query_data(mode="autocomplete", query="acc")` & `fuzzy=true`.
- **Assert:** Dataverse Search bật `isExternalSearchIndexEnabled=true` và `search`, `suggest`, `autocomplete` trả `PASS` trực tiếp trên `live-test`, đưa mục `3. query_data` lên **100% `[x]`** (0 `[~]`).

---

## Batch 3 — 100% Coverage for Sections 5, 6 & 7 (Clear ALL `[~]` Expected Limits)

### `S7-17` · `inspect_metadata` — 100% Remaining Options (`option_value`, `provider_id`, `data_source_id`, `active_layers_only`, `data_type`, `solution_name`, `target`)
- **Calls:** `tables(get_labels, option_value=1)`, `virtual_providers(detail, provider_id, data_source_id)`, `solution_components(active_layers_only=true)`, `custom_controls(data_type="SingleLine.Text")`, `pages(solution_name="Default")`, `env_diff(compare_env="dry-test", scope="table", target="account")`.
- **Assert:** Section `5. inspect_metadata` đạt **100% `[x]`**.

### `S7-18` · `inspect_automation` — 100% Remaining Options (`download`, `package_id`, `package_name`, `include_definition`, `run_id`, `action_name`)
- **Calls:** `plugins(download=true)` tải `Pll.LiveMcpTest.Server.dll` (`126,976` bytes); `plugins(download=true, package_id / package_name)` xác nhận guardrail không có `.nupkg`; `flows(include_definition=true)` đọc định nghĩa trigger/actions; `flows(action="action_io", run_id, action_name)` xác nhận guardrail `external_channel_required`.
- **Assert:** Section `6. inspect_automation` đạt **100% `[x]`**.

### `S7-19` · `inspect_diagnostics` — Clear `[~] import_log` & 100% Remaining Options (+ `manage_data.import` `validate`/`submit` Dry-Run)
- **Calls:** `import_log(import_file_id, import_id, line_number, error_number)` trên `importfile` thật (`Sample Data Account`); `audit(action="list", action_code="1")` & `audit(record_id, attribute_name="name")`; `plugin_traces(mode="sync", pluginstepid)`; `system_jobs(name_filter="System")`; `solution_history(page=1, solution_name="Default")`, `solution_history(action="import_log", import_job_id, async_operation_id)` & `cursor`; `record_access(user_id)`; `workflow_log(workflow_id, instance_id)`; `manage_data(import, validate)` (`live-test`) + `submit(csv_content, target_entity_name)` (`dry-test`).
- **Assert:** Section `7. inspect_diagnostics` đạt **100% `[x]`**, toàn bộ catalog đạt **`[~] = 0`**!

---

## Batch 4 — 100% `manage_logic` + `manage_assets` (+ Bug #7 Fix) + `manage_commanding`

### `S7-20` · `manage_logic` — 100% Remaining Actions & Payload Keys
- **Calls:** `flow` (`run`, `resubmit`, `cancel`, `update_definition` với `expected_version`, `run_id`, `trigger_name`, `inputs_json`, `idempotency_key`, `environment_id`); `bpf` (`validate` `check_active_instances`, `create_definition` `preserve_id`, `revoke_roles` `role_ids`); `custom_api` (`list` `include_microsoft`/`status`, `create` `workflow_sdk_step_enabled`/`execute_privilege_name`, `invoke` `redact_fields`); `classic_action` (`validate` `input_parameters`/`output_parameters`); `duplicate_rule` (`create` `exclude_inactive_records`/`is_case_sensitive`, `publish` `wait_for_completion`); `workflow` (`create` `template_id`, `undo` `backup_path`).
- **Assert:** Section `11. manage_logic` đạt **100% `[x]`** (8 resources, 23 actions, 57 payload keys).

### `S7-21` · `manage_assets` — WebResource, Local RDL Datasets & Full Document Template Lifecycle (Bug #7 Fixed & Re-Verified)
- **Calls:** `webresource` (`list` `type_filter`/`include_managed`/`max_records`, `detail` `include_content`); `report` (`list` `name_filter`, `create` local `.rdl`, `download`, `list_datasets`, `validate_dataset`, `add_dataset`, `update_dataset`, `delete_dataset` `force=true`, `update` `language`/`visibility`/`related_entities`/`parent_report`/`categories`/`category_codes`); `document_template` (`generate` Word `blank` + `compose` + Excel `blank` với `view_id`/`is_personal_view`, `inspect`, `validate` `source_path`/`source_host`, `create` personal template trên `live-test`, `download`, `deactivate`, `activate`, `share` `team_id`/`access_rights`/`replace`, `unshare`, `delete`).
- **Bug #7 Fixed:** `WordTemplateBuilder.BuildComposeFromLayout` bị trùng `customXml/itemProps1.xml` với `customXML/itemProps1.xml` của blank seed — đã fix, thêm unit test hồi quy (17/17 PASS), build Release CLI và re-verify live `validate=true` + `create` PASS.
- **Assert:** Toàn bộ 19 actions của `12. manage_assets` đạt **100% `[x]`**, không để lại bản ghi rác trên Dataverse.

### `S7-22` · `manage_commanding` — All Remaining `ribbon` & `command` Actions (Dry-Run)
- **Calls:** `ribbon` (`update` `ribbonxml`, `undo` `backup_path`); `command` (`list` với `action_type`/`origin`/`name_filter`/`include_rules`/`include_children`/`max_records`, `add_flyout`, `update_flyout`, `add_flyout_item`, `remove_flyout_item`, `add_split_button`, `update_split_button`, `create_group`, `update_group`, `reorder_group`, `delete_group`, `hide`, `show`, `revert`, `set_visibility`, `create_rule`, `update_rule`, `delete_rule`).
- **Assert:** Toàn bộ 25 actions của `10. manage_commanding` đạt **100% `[x]`** trên `dry-test` (0 writes).

---

## Batch 5 — 100% Actions for `manage_schema` & `manage_ui`

### `S7-23` · `manage_schema` — All 7 Remaining Actions (`upsert`, `virtual_events`, `undo`, `add_target`, `remove_target`, `reactivate`, `update_external_values`)
- **Calls:** `table` (`upsert` với `primary_attribute_max_length`, `table_type`, `is_document_management_enabled`, `is_onenote_integration_enabled`, `is_mail_merge_enabled`, `is_custom_help_enabled`, `is_visible_in_mobile*`, `is_read_only_in_mobile_client`, `is_interaction_centric_enabled`; `virtual_events` với `on_external_created/updated/deleted`); `column` (`undo` `backup_path`, `update_external_values` `external_values`); `relationship` (`add_target`, `remove_target`); `key` (`reactivate` với `timeout_seconds`, `poll_interval_ms`) trên `dry-test`.
- **Assert:** Toàn bộ 21 actions của `8. manage_schema` đạt **100% `[x]`** (0 writes).

### `S7-24` · `manage_ui` — All 20 Remaining Actions + 21 Power Apps Grid Control Options
- **Calls:** `form` (`list` `form_type=2`, `navigation_list` `19` items trên `live-test`); `theme` (`clone`, `publish`, `reset_modern`, `apply_modern` với `app_unique_name`/`webresource_name`/`font`); `app` (`get_settings` với `include_hidden`/`overridable_only`/`overridden_only`, `set_setting`, `set_settings`, `reset_setting`, `remove_components`); `view` (`set_default`, `share`, `unshare`, `share_batch` với `recipients`/`user_id`/`access_rights`/`replace`); `table_grid` (`bind_control` với toàn bộ 21 tùy chọn Power Apps Grid Control, `update_control`, `unbind_control`); `offline_profile` (`assign`, `unassign`, `add_association`, `remove_association` với `allow_multiple`/`association_name`/`relationship_name`/`target_entity`/`association_id`) trên `dry-test`.
- **Assert:** Toàn bộ 43 actions của `9. manage_ui` đạt **100% `[x]`** (0 writes trên `live-test`).

---

## Batch 6 — 100% Remaining Actions for `manage_data` (66/66) & `manage_admin` (123/123) (+ Bug #8 Fix)

### `S7-25` · `manage_data` — All 26 Remaining Actions (`record`, `import`, `bulk`, `deleted`, `duplicates`)
- **Calls:** `record` (`disassociate`, `list_solutions`, `add_to_solution`, `remove_from_solution`, `add_solution_component`, `unshare`, `assign`, `qualify_lead`, `win_opportunity`, `close_incident`, `send_email`, `pick_from_queue`, `release_to_queue`, `route_to_queue`, `route`); `import` (`update_map`, `replace_mappings`, `detail_dataflow`); `bulk` (`async_delete`, `delete_job_status`, `schedule_delete`, `cancel_schedule`, `transaction`); `deleted` (`empty`); `duplicates` (`bulk_detect`, `results`) trên `dry-test` / `live-test`.
- **Assert:** Toàn bộ 66 actions của `13. manage_data` đạt **100% `[x]`** (0 writes trên `live-test`).

### `S7-26` · `manage_admin` — All 57 Remaining Actions (+ Bug #8 Fixed & Re-Verified Live)
- **Calls:** `role` (`user`, `set_misc_privileges`); `user` (`provision_app_user`, `enable`, `move`, `reassign`); `business_unit` (`set_parent`); `retention_policy` (`suspend`, `resume`); `env_setting` (`reset_override`); `service_endpoint` (`check_steps`, `register`); `user_setting` (`bulk_set`, `bulk_copy`, `apply_preset`, `save_preset`, `delete_preset`, `reset_regional`, `prepare_batch`, `batch_status`, `resume_batch`, `batch_detail`); `solution` (`import`, `clone_patch`, `clone_solution`, `preflight_upgrade`, `apply_upgrade`, `stage_and_upgrade`, `import_log`, `validate_settings`, `update_labels`, `add_component`, `remove_component`, `remove_active_layer`, `rea_canvas_app`, `rea_pcf`); `masking_rule` (`unassign_column`, `list_bindings`, `test`); `audit` (`set_table`, `set_column`, `delete_record_history`, `purge_logs`); `diagnostics` (`cancel_job`, `pause_job`, `resume_job`, `retry_job`, `list_schedules`, `create_schedule`, `cancel_schedule`); `queue` (`add_member`, `remove_member`); `connection_role` (`associate_roles`, `disassociate_roles`); `hierarchy` (`detail_position`, `update_position`, `assign_position`).
- **Bug #8 Fixed:** `SystemJobControlOperations.ReadAsyncOperation` và `QueryCleanupScheduleJobs` truy vấn cột `issystemmanaged` không tồn tại trên `asyncoperation` (`0x80041103`) — đã fix, thêm unit test hồi quy (11/11 PASS), build Release CLI và re-verify live `list_schedules` (`9` schedules) + `create_schedule` (`[DryRun]`) + `cancel_job`/`pause_job`/`resume_job`/`retry_job`/`cancel_schedule` PASS.
- **Assert:** **100% toàn bộ resources & actions của cả 14/14 MCP tools đạt `[x]`** (`0` action còn lại, `0 [~]`)!

---

## Batch 7 — 100% Remaining Payload Keys for `manage_assets`, `manage_commanding`, `manage_schema` & `manage_ui` (+ Bug #9 Fix)

### `S7-27` · `manage_assets` (100%) & `manage_commanding` (100% + Bug #9 Fixed & Re-Verified Live)
- **Calls:** `manage_assets(document_template, share, user_id)` (`dry-test`); `manage_commanding(command, create, onclick_type="formula", app_name, icon_webresource, formula_component_library_id, formula_component_name, formula_function_name)` + `set_visibility(visibility_type="formula", visibility_component_library_id/name/function_name, visibility_formula)` (`dry-test`).
- **Bug #9 Fixed:** `CommandFormulaOperations.VerifyComponentLibraryBelongsToApp` truy vấn cột `uniquename` không tồn tại trên `canvasapp` (`0x80041103`) — đã fix, thêm unit test hồi quy (28/28 PASS), build Release CLI và re-verify live PASS.
- **Assert:** Sections `10. manage_commanding` và `12. manage_assets` đạt **100% `[x]`**.

### `S7-28` · `manage_schema` — 100% Remaining Payload Keys (61 keys, Dry-Run)
- **Calls:** Virtual table create (`data_provider_id`, `data_source_id`, `external_name`, `external_collection_name`, `primary_id_external_name`, `primary_attribute_external_name`); Activity & table update (`activity_type_mask`, `custom_help_url`, `icon_*_name`, `is_mobile_offline_enabled`, `is_available_offline`, `is_retention_enabled`, `is_archival_enabled`, `auto_route_to_owner_queue`, `is_ms_teams_integration_enabled`, `is_enabled_for_external_channels`, `managed_properties`, `enforce_state_transitions`, `status_transitions`); `enable_capabilities` (`has_activities`, `has_feedback`, `is_bpf_enabled`, `is_sending_email_enabled`, `is_sla_enabled`); columns (`required_level`, `ime_mode`, `precision_source`, `lookup_target`, `lookup_relationship_name`, `add_options`, `delete_options`, `is_valid_for_advanced_find`, `is_sortable`, `is_global_filter_enabled`, `can_store_full_image`, `is_primary_image`, `clear_auto_number`, `calculated_definition`); relationships (`cascade_*`, `menu_group`, `menu_order`, `menu_label_lcid`, `entity1_menu`, `entity2_menu`, `menu_side`, `is_hierarchical`); choice (`filter`, `remove_options`); attribute_map (`entity_map_id`, `include_system`, `max_records`); team_template (`access_rights`, `default_access_rights_mask`).
- **Assert:** Section `8. manage_schema` đạt **100% `[x]`** (7 resources · 21 actions · 142 keys).

### `S7-29` · `manage_ui` — 100% Remaining Payload Keys (46 keys, Dry-Run)
- **Calls:** `form` (`formxml`); `view` (`backup_path2`, `layoutxml`, `include_layoutjson`, `include_view_definition`, `team_id`, `user_ids`, `team_ids`, `page`, `view_type`); `table_grid` (`disable_child_items_editing`, `show_column_names_for_list_view`, `enable_banded_rows_for_list_view`, `number_of_list_columns`, `grid_customizer_control_full_name`, `nested_grid`, `parameters`); `chart` (`secondary_group_by_column`, `date_grouping`, `top_count`, `bottom_count`, `series_colors`, `measures`, `filter`, `presentationdescription`, `owner_id`, `validate`); `app` (`icon_webresource`, `welcome_page_webresource`, `page_ids`, `bpf_ids`, `offline_profile_ids`); `dialog` (`include_managed`, `expected_version`, `expected_digest`, `continuation_token`); `dashboard` (`filter_by_column`, `timeframe`); `theme` (`logo_id`, `logo_webresource`, `logo_tooltip`); `offline_profile` (`filter_xml`, `item_id`); `sitemap` (`is_app_aware`, `confirm_default_sitemap`, `dry_run`).
- **Assert:** Section `9. manage_ui` đạt **125/126 keys `[x]`** (12/14 MCP tools hoàn tất 100%!).

---

## Batch 8 (Final) — 100.0% Catalog Completion (`manage_ui` + `manage_data` + `manage_admin` Final 166 Keys)

### `S7-30` · `manage_ui` (`app`) & `manage_data` — Final 41 Keys (100% Coverage)
- **Calls:** `manage_ui(app, detail, payload={app})` → Section `9. manage_ui` đạt **100%**; `manage_data`: `record` (`keys`, `columns`, `partition_id`, `perform_parenting_checks`, `update_content`, `opportunity_*`, `source_campaign_id`, `replace`, `source_queue_id`); `bulk` (`records`, `continue_on_error`, `bypass_custom_logic`, `items`, `primary_entity_role`, `entities`, `entity_names`, `include_completed`, `operations_json`, `filter`, `to_recipients`, `cc_recipients`, `batch_size`, `max_parallelism`, `importsequencenumber`); `duplicates` (`matching_entity_name`, `cursor`, `template_id`); `file` (`file_path`, `full_size`); `deleted` (`name_filter`, `max_records`, `name_prefix`); `connection` (`record1_role_id`, `effective_start`, `effective_end`); `import` (`import_id`, `import_file_id`); `demo` (`field_overrides`).
- **Assert:** Sections `9. manage_ui` và `13. manage_data` đạt **100% `[x]`**.

### `S7-31` · `manage_admin` — Final 125 Payload Keys (100% Full Catalog)
- **Calls:** `user_setting` (`role_id`, `role_scope`, `role_membership`, `fetch_xml`, `exclude_*`, `include_*`, `team_id`, `days`, `checks`, `profile`, `user_mapping`, `continue_on_error`, `max_parallelism`, `overrides`, `setting_names`); `role` (`privileges`, `scope`, `include_disabled`, `page_size`, `privilege_names`); `env_var` (`learn_more_url`, `input_control_config`, `secret_store`, `connection_reference`, `parameter_key`); `publish` (`optionset_names`, `include_ribbons`, `dashboards`, `webresources`, `include_global_optionset`, `include_sitemap`, `appmodules`); `solution` (`included_component_settings_values`, `include_microsoft`, `include_managed`, `holding_solution`, `async`, `settings_file`, `export_settings`, `from_date`, `to_date`, `status`, `cursor`, `async_operation_id`, `option_value`, `lcids`, cùng toàn bộ `rea_*` keys); `connection_ref` (`unbound_only`); `team` (`administrator_id`, `aad_object_id`, `membership_type`, `name_filter`, `team_ids`); `masking_rule` (`masked_character`, `rule`, `sample_inputs`); `audit` (`before_date`); `diagnostics` (`target_type`, `postpone_until`); `search_index` (`remove_columns`); `user` (`application_users_only`, `first_name`, `last_name`, `email`, `reassign_principal_*`, `do_not_move_all_records`); `business_unit` (`division_name`, `cost_center`, `website_url`); `publisher` (`phone`, `address_line1/2`, `city`, `state_or_province`, `postal_code`, `country`); `retention_policy` (`criteria`, `state`, `include_operations`); `currency` (`iso_code`, `symbol`, `precision`, `include_inactive`); `service_endpoint` (`namespace_address`, `path`, `sas_key*`, `message_format`, `namespace_format`, `user_claim`, `remove_steps`); `sharepoint_site` / `document_location` (`absolute_url`, `relative_url`, `parent_type`, `regarding_*`, `is_default`, `site_type`, `location_type`, `service_type`, `allowed_tenant_host`); `queue` (`queue_view_type`, `email_address`); `hierarchy` (`model`).
- **Assert:** **100.0% toàn bộ 1,290 / 1,290 mục của cả 14/14 MCP tools đạt `[x]` (`0 [ ]`, `0 [~]`)!**
