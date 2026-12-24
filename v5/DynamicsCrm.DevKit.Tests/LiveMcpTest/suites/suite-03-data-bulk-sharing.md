# Suite 3 — Mini App Data, Bulk, Files & Sharing (12 cases)

> **Folder đọc:** `suites/suite-03-data-bulk-sharing.md`  
> **Folder lưu kết quả:** `results/<RUN_ID>/03.data-sharing.md`  
> **Mục tiêu End-to-End:** Nạp dữ liệu thật cho Mini App **`DevKit Project & Expense Tracker`** (2 Khách hàng, **5 Dự án**, **10 Khoản chi**), kiểm chứng AutoNumber, Rollup `dkt_totalspent`, Formula, File Charter + Undo, Sharing (`set_share` thu hẹp quyền), Queue, Access Team, Connection, Duplicate Detection & Import.

---

### `S3-01` · `manage_data(resource="record")` & `bulk upsert` — Nạp dữ liệu thật cho Mini App
- **Mini App:**
  1. Tạo 2 `account` thật: `"Contoso Aviation <RUN_ID>"` và `"Fabrikam Retail <RUN_ID>"`.
  2. Dùng `bulk upsert(key_fields=["dkt_externalid"])` nạp **5 Dự án** vào `dkt_project_<RUN_ID>` (`PRJ-EXT-01`..`05`, ngân sách từ `10,000` đến `100,000`, gắn Customer, `dkt_status`, `dkt_isvip`, `dkt_secretcode="AUD-2026-0X"`). Chạy lại lần 2 xác nhận **idempotent (vẫn đúng 5 dự án, không trùng)**.
  3. Dùng `bulk upsert(key_fields=["dkt_expref"])` nạp **10 Khoản chi** vào `dkt_expense_<RUN_ID>` (`EXP-EXT-01`..`10`, mỗi dự án 2 khoản chi, tổng chi rõ ràng để đối chiếu).
  4. Gọi `read_by_key` theo `dkt_externalid="PRJ-EXT-01"`.
- **Negative `[Isolated]`:** `read_by_key` key không tồn tại → `[Error]`; truyền cả `records_json` & `records_file_path` → `[Error]`.
- **Readback / Assert:** `dkt_code` tự sinh từ `PRJ-1000`..`PRJ-1004`, `dkt_expcode` từ `EXP-5000`..`EXP-5009`.

### `S3-02` · **CHECKPOINT — `calculate_rollup` & kiểm chứng số liệu Tài chính của Mini App**
- **Mini App:** gọi `manage_data(resource="record", action="calculate_rollup")` cho `dkt_totalspent` trên cả 5 bản ghi `dkt_project_<RUN_ID>`.
- **Negative `[Isolated]`:** gọi `calculate_rollup` trên cột thường (`dkt_name`) → `[Error]`.
- **Readback / Assert:** `dkt_totalspent` của từng dự án khớp **chính xác 100%** tổng `dkt_amount` của 2 khoản chi thuộc dự án đó, và cột Formula tự tính khớp! Ghi bằng chứng vào `LiveTestReport.md`.

### `S3-03` · `manage_data(resource="record")` — `set_state`, `update`, `merge` `[Isolated]`
- **Mini App:** `update` ghi chú cho `PRJ-EXT-01`; `set_state(Inactive → Active)` trên `PRJ-EXT-05`.
- **Isolated:** tạo 2 `account` tạm `dkt_tmp_merge_master` & `dkt_tmp_merge_sub` → `merge` → xóa sạch sau khi kiểm chứng.

### `S3-04` · **CHECKPOINT — `share`, `set_share` (thu hẹp quyền), `unshare` & `record_access`**
- **Mini App:** dùng 1 user/team khác owner (hoặc Owner Team `dkt_tmp_share_team` tạo tạm) trên bản ghi `PRJ-EXT-01`:
  1. `share(access_rights=["Read", "Write"])` → `inspect_diagnostics(resource="record_access")`.
  2. **`set_share(access_rights=["Read"])`** → xác nhận `previousAccessRights="ReadAccess, WriteAccess"`, `directAccessRights="ReadAccess"`, `effectiveAccessNote` có mặt.
  3. Gọi lại `set_share(access_rights=["Read"])` → `status="no_changes"`.
  4. `set_share(access_rights=["None"])` (hoặc `unshare`) → `status="unshared"`.
- **Negative `[Isolated]`:** `set_share(access_rights=["None", "Read"])` → `[Error]`; `share` cho chính owner → `[Error]`; `set_share` trên `env="dry-test"` → `not_executed`.

### `S3-05` · `manage_data(resource="bulk")` — `update_only`, `set_state`, `associate`
- **Mini App:** gọi `bulk` `update_only` cập nhật `dkt_notes` cho 2 dự án; tạo 1 `contact` mẫu `"Alice Project Lead"` và `associate` N:N vào `PRJ-EXT-01`.
- **Readback / Assert:** `query_data(mode="fetchxml")` khớp dữ liệu sau lô.

### `S3-06` · `manage_data(resource="bulk")` — `count`, `delete` (`preview=true` → `false`), `delete_job` `[Isolated]`
- **Isolated:** tạo 3 bản ghi `dkt_expense_<RUN_ID>` tạm (`dkt_expref="TMP-DEL-1..3"`) → `count` → `delete(record_ids=[...], preview=true)` (xác nhận vẫn còn 3!) → `delete(record_ids=[...], preview=false)` (xác nhận còn 0!) → kiểm tra `list_schedules` / `delete_job(preview=true)`.
- **Negative `[Isolated]`:** `delete(record_ids=[])` → `[Error]`.

### `S3-07` · `manage_data(resource="file")` — Đính kèm `project-charter.txt`, Delete & Undo
- **Mini App:** `upload(column_name="dkt_charter", file_name="project-charter.txt", content_base64="UHJvamVjdCBDaGFydGVyIC0gRGV2S2l0IE1pbmlBcHA=")` lên `PRJ-EXT-01` → `info` → `download` → `delete` (lấy `backupPath`) → **`undo(backup_path=...)`** → `info`.
- **Negative `[Isolated]`:** `undo` với `backup_path` sai → `[Error]`.
- **Readback / Assert:** sau `undo`, file `project-charter.txt` vẫn còn nguyên trên `PRJ-EXT-01` để anh Phước thấy khi mở App!

### `S3-08` · `manage_admin(resource="queue")` + `record` (`add_to_queue`, `pick`, `release`, `remove_from_queue`)
- **Mini App:** tạo Queue **`Project Approval Queue`** (`dkt_queue_<RUN_ID>`) → `add_to_queue` `PRJ-EXT-01` → `pick` → `release` → `remove_from_queue` *(giữ Queue cho App hoặc xóa ở Suite 6B)*.

### `S3-09` · `manage_schema(resource="team_template")` + `add_to_access_team` / `remove_from_access_team`
- **Mini App:** tạo Access Team Template **`Project Collaborators`** cho `dkt_project_<RUN_ID>` → `add_to_access_team` user hiện tại trên `PRJ-EXT-01` → `remove_from_access_team`.
- **Negative `[Isolated]`:** tạo template trên bảng chưa bật `is_access_teams_enabled` → `[Error]`.

### `S3-10` · `manage_admin(resource="connection_role")` + `manage_data(resource="connection")`
- **Mini App:** tạo Connection Role **`Project Sponsor`** → tạo Connection nối `PRJ-EXT-01` với `"Alice Project Lead"` (`contact`) → `detail` *(giữ Connection cho App, dọn ở 6B)*.

### `S3-11` · `manage_logic(resource="duplicate_rule")` + `manage_data(resource="duplicates")`
- **Mini App:** tạo Duplicate Detection Rule chặn trùng `dkt_name` trên `dkt_project_<RUN_ID>` → `publish` → `duplicates` `retrieve` / `bulk_detect` → `unpublish` (để không cản test khác) → xóa rule tạm nếu cần.

### `S3-12` · `manage_data(resource="import")` + `inspect_diagnostics(resource="import_log")` `[Isolated]`
- **Isolated:** `import` `list` → tạo Import Map tạm `dkt_tmp_map` → `validate` → `detail` → `delete` → đọc `import_log(max_records=5)`.
- **Negative `[Isolated]`:** nhánh dataflow giới hạn `[P]` báo rõ ràng.

