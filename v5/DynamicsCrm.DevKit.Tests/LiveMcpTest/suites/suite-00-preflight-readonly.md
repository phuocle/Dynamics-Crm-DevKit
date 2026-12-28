# Suite 0 — Pre-flight & Read-Only Smoke (10 cases)

> **Folder đọc:** `suites/suite-00-preflight-readonly.md`  
> **Folder lưu kết quả:** `results/<RUN_ID>/00.preflight.md` (đồng thời khởi tạo `LiveTestReport.md` và `CatalogChecklist.checked.md` trong cùng folder này).  
> **Mục tiêu:** Xác nhận đúng org Sandbox (`live-test`) + Dry-Run (`dry-test`), và phủ toàn bộ 6 tool chỉ đọc + `execute_webapi` (`GET` & guardrails). **0 lệnh ghi.**

---

### `S0-01` · `get_context` (`whoami`, `connections`, `parse_url`)
- **Calls & Keys:** `whoami` trên `live-test` và `dry-test`, `connections`, `parse_url` với `main.aspx` URL và raw GUID.
- **Negative `[Isolated]`:** `get_context(action="invalid_action")` → `[Error]` kèm danh sách action hợp lệ.
- **Readback / Assert:** xác nhận đúng URL org Sandbox mới, user có **System Administrator**, `dry-test` báo `dry-run: mutations blocked`. Ghi `RUN_ID`, URL org & Dataverse version vào `results/<RUN_ID>/LiveTestReport.md`.

### `S0-02` · `read_instruction`
- **Calls & Keys:** `read_instruction()` (catalog), `docs://schema_tools_guide` (`table`), `docs://data_operations_guide` (`fetchxml_query`), `docs://instructions_for_manage_admin` (`connection_ref, field_security`), `docs://solution_rea_guide` (`preflight_gate`).
- **Negative `[Isolated]`:** truyền `section` không tồn tại → trả lỗi có cấu trúc.
- **Readback / Assert:** nội dung có `get_auto_number_seed`, `continuation_token` và `solution_rea_guide` tải thành công.

### `S0-03` · `inspect_metadata` (`tables`, `virtual_providers`, `custom_controls`, `pages`)
- **Calls & Keys:** `tables(max_records=10, options={custom_only:false, include_intersect:false})`, `tables(name="account", detail_level="full", options={include_relationships:true, lcids:[1033]})`, `virtual_providers(options={include_sources:true, include_virtual_tables:true})`, `custom_controls(options={name_match:"contains", kind:"field"}, max_records=10)` → lấy 1 control gọi `custom_controls(name="<control>", options={action:"bundle_info"})`, và `pages(max_records=5)` → nếu có page gọi `pages(name="<page>", options={action:"detail"})`.
- **Negative `[Isolated]`:** `tables(name="nonexistent_xyz_table")` → `[Error]`.
- **Readback / Assert:** `detail_level="full"` trả đủ `entitySetName`, `metadataId`, `capabilities`, `attributes`, `relationships`; `bundle_info` và `pages` trả JSON có cấu trúc.

### `S0-04` · `inspect_metadata` (`solution_components`, `component_layers`, `dependencies`, `impact`, `env_diff`)
- **Calls & Keys:** `solution_components(name="Default", max_records=10, options={component_type:1, include_active_layers:true, include_layer_delta:true})` → lấy 1 `objectId` gọi `component_layers(include_changes=true, include_component_json=true, max_json_chars=4000)` & `dependencies(mode="for_delete")` → `impact(name="account", options={include_forms:true, include_views:true, max_items_per_category:10})` → `env_diff(options={compare_env:"dry-test", scope:"roles"})`.
- **Negative `[Isolated]`:** `component_layers` với `object_id="not-a-guid"` → `[Error]`.
- **Readback / Assert:** tất cả trả JSON có cấu trúc, không crash.

### `S0-05` · `inspect_automation` (8 resources)
- **Calls & Keys:** gọi list đủ `plugins`, `workflows`, `flows`, `bpfs`, `business_rules`, `slas`, `duplicate_rules`, `messages` (`include_custom_actions=true`).
- **Negative `[Isolated]`:** `flows(options={action:"runs"})` thiếu `id` → `[Error]`.
- **Readback / Assert:** cấu trúc hợp lệ kể cả khi danh sách rỗng.

### `S0-06` · `inspect_diagnostics` (read-only checks)
- **Calls & Keys:** `health_check(include_findings=true)`, `poa_report(scope="organization", top_n=5)`, `audit(max_records=5)`, `plugin_traces(errors_only=true, min_duration_ms=0)`, `system_jobs(status="failed", max_records=5)`, `solution_history(max_records=5)`, `workflow_log(max_records=5)`, `import_log(max_records=5)`.
- **Negative `[Isolated]`:** `poa_report(top_n=0)` → `[Error]`.
- **Readback / Assert:** 0 mutation, không crash.

### `S0-07` · `query_data` (`mode="fetchxml"` + `continuation_token`)
- **Calls & Keys:** trang 1 trên `systemuser` (`max_records=2`, có `<order attribute='fullname'/>`) → nếu `hasMore=true` gọi trang 2 với `continuation_token` → gọi query không `<order>` kiểm tra `pagingWarning`.
- **Negative `[Isolated]`:** (1) `continuation_token` + `get_all=true` → `[Error]`; (2) `continuation_token` với FetchXML khác → `[Error]`; (3) raw `<cookie page="1" />` → `[Error]`; (4) `continuation_token` sang `env="dry-test"` → `[Error]`; (5) `<fetch top='5'>` → `[Error]`.
- **Readback / Assert:** phân trang không trùng dòng, cả 5 negative case bị từ chối rõ ràng.

### `S0-08` · `query_data` (`mode="sql"`)
- **Calls & Keys:** `SELECT TOP 5 fullname FROM systemuser ORDER BY fullname` ở cả `detail_level="compact"` và `"full"`.
- **Negative `[Isolated]`:** truyền `continuation_token` vào `mode="sql"` → `[Error]`; `SELECT *` → `[Error]`.
- **Readback / Assert:** trả tối đa 5 dòng đúng định dạng.

### `S0-09` · `query_data` (`search_status`, `search`, `suggest`, `autocomplete`)
- **Calls & Keys:** `search_status` → `search(query="admin", max_records=5)` → `suggest` → `autocomplete`.
- **Expected Limit:** nếu Dataverse Search chưa bật trên org Sandbox mới → ghi `EXPECTED_LIMIT` và đánh dấu `[~]` trong `CatalogChecklist.checked.md`.

### `S0-10` · `execute_webapi` (`GET` & Guardrails)
- **Calls & Keys:** `GET WhoAmI()` và `GET systemusers?$top=2&$select=fullname`.
- **Negative `[Isolated]`:** `POST DeleteAndPromote` → `[Error]` bị chặn; `POST accounts` trên `env="dry-test"` → bị chặn (0 mutation).
- **Readback / Assert:** `GET` thành công, guardrails hoạt động đúng.

