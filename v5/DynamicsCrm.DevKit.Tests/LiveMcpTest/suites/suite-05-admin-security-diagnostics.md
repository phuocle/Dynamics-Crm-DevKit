# Suite 5 — Admin, Security & Diagnostics (15 cases)

> **Folder đọc:** `suites/suite-05-admin-security-diagnostics.md`  
> **Folder lưu kết quả:** `results/<RUN_ID>/05.admin.md`  
> **Mục tiêu End-to-End:** Thiết lập cấu hình vận hành & bảo mật cho **`VN Family Calendar — Sinh Nhật & Ngày Giỗ`** (`env_var`, `connection_ref`, `field_security` với **`can_read_unmasked`**, `team`, `role`, `business_unit`, `hierarchy`, `audit`, `translations`), kết hợp các test `[Isolated]` cho delete/undo và negative guardrails.

---

### `S5-01` · `manage_admin(resource="env_var")` — `pll_expense_approval_threshold` + Batch Validate/Apply/Export & Undo
- **Mini App:** `create` `pll_expense_approval_threshold` (Decimal/String, `default_value="5000"`, `is_required=true`, `hint="Chi phí tổ chức tiệc / mâm cỗ vượt ngưỡng này cần nhập Justification"`, `solution_name="live_mcp_test"`) và `pll_calendar_config` (JSON, VD `{"timezone":"UTC+7","lunarRemindDaysBefore":7,"solarRemindDaysBefore":3}`) → `export_batch` (lưu ra `results/<RUN_ID>/exports/`) → `validate_batch` → `apply_batch` → `clear`.
- **Isolated:** tạo biến tạm `pll_tmp_ev_<RUN_ID>` → `delete` → `undo` → `delete` lại.
- **Negative `[Isolated]`:** `validate_batch` chứa 2 phần tử trùng `schema_name` → `[Error]` (0 write); nếu test `type="secret"`, xác nhận **không lộ bí mật** trong output/backup/export.

### `S5-02` · `manage_admin(resource="env_setting")` — `list`, `detail`, `set`, `reset_override`, `undo` `[Isolated]`
- **Isolated:** `list` → chọn 1 setting an toàn → `detail` (ghi giá trị gốc) → `set` → `reset_override` / `undo` → `detail` xác nhận trả đúng giá trị gốc.
- **Negative `[Isolated]`:** `set` trên `env="dry-test"` → `not_executed` (0 write).

### `S5-03` · `manage_admin(resource="connection_ref")` — `pll_dataverse_ref` + Full Lifecycle
- **Mini App:** `create` `pll_dataverse_ref` (`connector_id="/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps"`, `display_name="VN Family Calendar Dataverse"`, `solution_name="live_mcp_test"`) → `update(display_name="VN Family Calendar Dataverse Ref", description="Used by birthday & death anniversary reminder flow")` → `unbind` (đang unbound → `no_changes`).
- **Isolated:** tạo `pll_tmp_cr_<RUN_ID>` → `delete` → `undo` → `delete`.
- **Negative `[Isolated]`:** (1) `update` cố đổi `logical_name` → `[Error]` immutable; (2) `bind` lệch `connector_id` → `[Error]` "Connector mismatch" (0 update); (3) `create` trùng `logical_name` → `[Error]`.

### `S5-04` · **CHECKPOINT TRỌNG ĐIỂM — `field_security` (`Family Elders` + `can_read_unmasked` Delete/Undo Round-Trip)**
- **Mini App:**
  1. `create` profile **`Family Elders <RUN_ID>`** (`solution_name="live_mcp_test"`).
  2. `set_permissions` trên `pll_family_event.pll_private_note`: `can_read=true, can_create=true, can_update=true, can_read_unmasked="AllRecords"` (code `3`).
  3. `detail` xác nhận `canReadUnmasked.value == 3`.
  4. `copy` sang `pll_tmp_fsp_copy_<RUN_ID>` (`include_members=false`) → xác nhận đủ permission & 0 member → `remove_permissions` gỡ `pll_private_note` (xác nhận profile vẫn tồn tại!) → `delete` `pll_tmp_fsp_copy_<RUN_ID>`.
  5. `delete` `Family Elders <RUN_ID>` (lấy `backupPath`) → **`undo(backup_path=...)`** → `detail`.
- **Negative `[Isolated]`:** `delete` profile `System Administrator` → `[Error]` protected.
- **Readback / Assert:** sau `undo`, `Family Elders <RUN_ID>` khôi phục **nguyên vẹn `canReadUnmasked.value == 3` (`AllRecords`)**! Ghi bằng chứng vào `LiveTestReport.md`.

### `S5-05` · `manage_admin(resource="field_security")` — Batch `assign`/`unassign` & `effective_permissions`
- **Mini App:** gán user hiện tại vào `Family Elders <RUN_ID>` bằng `assign(user_ids=[U1, U1])` (test tự khử trùng!) → `effective_permissions(user_id=U1)` → `unassign(user_ids=[U1])`.
- **Negative `[Isolated]`:** truyền cả `user_id` & `user_ids` → `[Error]`; truyền 1 GUID hỏng trong `user_ids` → báo lỗi theo từng principal.

### `S5-06` · `manage_admin(resource="team")` — `Family Organizers` CRUD, Members & Guardrails
- **Mini App:** `create` Owner Team **`Family Organizers <RUN_ID>`** (`team_type=0`) → `detail` → `update(description="Điều phối tổ chức sinh nhật và ngày giỗ trong gia đình")` → `add_members(user_ids=[U1, U1])` → `list_members` → `remove_members(user_ids=[U1])`.
- **Negative `[Isolated]`:** `update` cố đổi `team_type` → `[Error]` immutable; `delete` default team của Root BU → `[Error]` protected.

### `S5-07` · `manage_admin(resource="role")` — `Family Calendar Manager Role`
- **Mini App / Isolated:** `list` → `copy` 1 role cơ bản thành `pll_role_<RUN_ID>` → `detail` → `list_members` → `effective_privileges` cho user hiện tại → `delete` `pll_role_<RUN_ID>`.
- **Negative `[Isolated]`:** `delete` role `System Administrator` → `[Error]` protected.

### `S5-08` · `manage_admin(resource="business_unit")` & `user` `[Isolated]`
- **Isolated:** `business_unit` `list` → `create` BU con `pll_tmp_bu_<RUN_ID>` → `detail` → `update` → `disable` → `delete`. `user` `list` → `detail` user hiện tại.
- **Negative `[Isolated]`:** `disable`/`delete` Root BU → `[Error]` protected.

### `S5-09` · `manage_admin(resource="hierarchy")` `[Isolated]`
- **Isolated:** `inspect_model` → `create` position `pll_tmp_pos_<RUN_ID>` → `detail` → `update` → `delete`.
- **Negative `[Isolated]`:** `create` trên `env="dry-test"` → `not_executed`.

### `S5-10` · `manage_admin(resource="currency")`
- **Calls & Keys:** `list` → `detail` base currency.
- **Negative `[Isolated]`:** thử `set_rate` trên base currency → `[Error]` đúng hợp đồng Dataverse.

### `S5-11` · `manage_admin(resource="audit")` & `inspect_diagnostics(resource="audit")`
- **Calls & Keys:** `audit status` → `list_partitions` → `inspect_diagnostics(resource="audit", max_records=5)` → `detail(audit_id=...)` (nếu có dòng audit).
- **Negative `[Isolated]`:** `detail` với `audit_id` sai → `[Error]`.

### `S5-12` · `inspect_diagnostics` (`plugin_traces`, `system_jobs`) & `manage_admin(resource="diagnostics")`
- **Calls & Keys:** `plugin_traces(errors_only=true, min_duration_ms=0)`, `system_jobs(operation_type="rollup_calculate", max_records=5)`, `diagnostics cleanup(preview=true)` (0 xóa thật).

### `S5-13` · `manage_admin(resource="retention_policy")`
- **Calls & Keys:** `list` → `validate` policy thử nghiệm cho `pll_event_expense`.
- **Negative `[Isolated]`:** `validate` thiếu bảng/tiêu chí → `[Error]`.

### `S5-14` · `manage_admin(resource="solution")` — `export_translation`, `validate_translation`, `import_translation`
- **Mini App:** `export_translation` cho `live_mcp_test` ra `results/<RUN_ID>/exports/` → `validate_translation` → `import_translation`.
- **Negative `[Isolated]`:** `validate_translation` file không tồn tại → `[Error]`.

### `S5-15` · `manage_admin(resource="user_setting")` — Read-Only, Presets, Targets & Batch Lifecycle `[Isolated]`
- **Isolated:** `detail` (user hiện tại) → `list_timezones`, `list_currencies`, `list_languages`, `list_locales`, `list_presets` → `list_targets(page=1)` → `bulk_compare` / `preview` / `validate` → `history` → thử `prepare_batch` trên `env="dry-test"` (hoặc 1 target an toàn với `batch_status` / `batch_detail`, không làm lệch thiết lập người dùng thật).
- **Negative `[Isolated]`:** `set` trên `env="dry-test"` → `not_executed`; `apply_batch` với `batch_id` không tồn tại → `[Error]`.
