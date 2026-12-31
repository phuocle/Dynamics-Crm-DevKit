# Suite 3 — Mini App Data, Bulk, Files & Sharing (12 cases)

> **Folder đọc:** `suites/suite-03-data-bulk-sharing.md`  
> **Folder lưu kết quả:** `results/<RUN_ID>/03.data-sharing.md`  
> **Mục tiêu End-to-End:** Nạp dữ liệu thật cho Mini App **`VN Family Calendar — Sinh Nhật & Ngày Giỗ`** (2 Chi Họ `account`, **5 Sự kiện Gia đình** gồm 2 Ngày giỗ Âm lịch & 3 Sinh nhật Dương lịch, **10 Khoản chi**), kiểm chứng AutoNumber, Rollup `pll_total_spent`, Power Fx Formula `pll_event_summary`, File `giay-moi-gio.txt` + Undo, Sharing (`set_share` thu hẹp quyền), Queue, Access Team, Connection, Duplicate Detection & Import.

---

### `S3-01` · `manage_data(resource="record")` & `bulk upsert` — Nạp dữ liệu thật cho Mini App
- **Mini App:**
  1. Tạo 2 `account` thật (Chi / Họ): `"Gia đình Họ Lê — Nội (<RUN_ID>)"` và `"Gia đình Họ Nguyễn — Ngoại (<RUN_ID>)"`.
  2. Dùng `bulk upsert(key_fields=["pll_external_id"])` nạp **5 Sự kiện Gia đình** vào `pll_family_event` (`EVT-EXT-01`..`05`):
     - `EVT-EXT-01`: `"Giỗ Ông Nội"` — `Death Anniversary (Âm lịch)`, `pll_is_lunar=true`, `pll_event_day=15`, `pll_event_month=7`, `pll_origin_year=2015`, `pll_lunar_date_text="15/07 ÂL"`, `pll_next_solar_date="2026-08-27"`, `pll_budget=15000`, `pll_private_note="Quỹ họ Lê đóng góp 2026"`, gắn Họ Lê — Nội.
     - `EVT-EXT-02`: `"Giỗ Bà Ngoại"` — `Death Anniversary (Âm lịch)`, `pll_is_lunar=true`, `pll_event_day=23`, `pll_event_month=12`, `pll_origin_year=2018`, `pll_lunar_date_text="23/12 ÂL"`, `pll_next_solar_date="2027-01-30"`, `pll_budget=12000`, `pll_private_note="Cúng tại nhà dì Hai"`, gắn Họ Nguyễn — Ngoại.
     - `EVT-EXT-03`: `"Sinh nhật Ba"` — `Birthday (Dương lịch)`, `pll_is_lunar=false`, `pll_event_day=12`, `pll_event_month=5`, `pll_origin_year=1960`, `pll_lunar_date_text="26/03 ÂL"`, `pll_next_solar_date="2026-05-12"`, `pll_budget=8000`, gắn Họ Lê — Nội.
     - `EVT-EXT-04`: `"Sinh nhật Mẹ"` — `Birthday (Dương lịch)`, `pll_is_lunar=false`, `pll_event_day=20`, `pll_event_month=10`, `pll_origin_year=1964`, `pll_lunar_date_text="11/09 ÂL"`, `pll_next_solar_date="2026-10-20"`, `pll_budget=8000`, gắn Họ Lê — Nội.
     - `EVT-EXT-05`: `"Sinh nhật Bé An"` — `Birthday (Dương lịch)`, `pll_is_lunar=false`, `pll_event_day=1`, `pll_event_month=6`, `pll_origin_year=2020`, `pll_lunar_date_text="16/04 ÂL"`, `pll_next_solar_date="2026-06-01"`, `pll_budget=5000`, gắn Họ Nguyễn — Ngoại.
     Chạy lại lần 2 xác nhận **idempotent (vẫn đúng 5 sự kiện, không trùng)**.
  3. Dùng `bulk upsert(key_fields=["pll_external_ref"])` nạp **10 Khoản chi** vào `pll_event_expense` (`EXP-EXT-01`..`10`, mỗi sự kiện 2 khoản chi: VD `"Đặt 3 mâm cỗ giỗ"`, `"Hoa quả & hương đèn"`, `"Bánh kem sinh nhật"`, `"Quà tặng gia đình"`, tổng chi rõ ràng để đối chiếu).
  4. Gọi `read_by_key` theo `pll_external_id="EVT-EXT-01"`.
- **Negative `[Isolated]`:** `read_by_key` key không tồn tại → `[Error]`; truyền cả `records_json` & `records_file_path` → `[Error]`.
- **Readback / Assert:** `pll_family_event.pll_code` tự sinh từ `EVT-1000`..`EVT-1004`, `pll_event_expense.pll_code` từ `EXP-5000`..`EXP-5009`.

### `S3-02` · **CHECKPOINT — `calculate_rollup` & kiểm chứng số liệu Chi phí & Formula của Mini App**
- **Mini App:** gọi `manage_data(resource="record", action="calculate_rollup")` cho `pll_total_spent` trên cả 5 bản ghi `pll_family_event`.
- **Negative `[Isolated]`:** gọi `calculate_rollup` trên cột thường (`pll_name`) → `[Error]`.
- **Readback / Assert:** `pll_total_spent` của từng sự kiện khớp **chính xác 100%** tổng `pll_amount` của 2 khoản chi thuộc sự kiện đó, và cột Formula `pll_event_summary` tự tính khớp (hiển thị đúng `ÂL` cho Ngày giỗ và `DL` cho Sinh nhật)! Ghi bằng chứng vào `LiveTestReport.md`.

### `S3-03` · `manage_data(resource="record")` — `set_state`, `update`, `merge` `[Isolated]`
- **Mini App:** `update` ghi chú (`pll_notes`) cho `EVT-EXT-01` ("Đặt xôi gấc, gà luộc, canh măng"); `set_state(Inactive → Active)` trên `EVT-EXT-05`.
- **Isolated:** tạo 2 `account` tạm `pll_tmp_merge_master_<RUN_ID>` & `pll_tmp_merge_sub_<RUN_ID>` → `merge` → xóa sạch sau khi kiểm chứng.

### `S3-04` · **CHECKPOINT — `share`, `set_share` (thu hẹp quyền), `unshare` & `record_access`**
- **Mini App:** dùng 1 user/team khác owner (hoặc Owner Team `pll_tmp_share_team_<RUN_ID>` tạo tạm) trên bản ghi `EVT-EXT-01`:
  1. `share(access_rights=["Read", "Write"])` → `inspect_diagnostics(resource="record_access")`.
  2. **`set_share(access_rights=["Read"])`** → xác nhận `previousAccessRights="ReadAccess, WriteAccess"`, `directAccessRights="ReadAccess"`, `effectiveAccessNote` có mặt.
  3. Gọi lại `set_share(access_rights=["Read"])` → `status="no_changes"`.
  4. `set_share(access_rights=["None"])` (hoặc `unshare`) → `status="unshared"`.
- **Negative `[Isolated]`:** `set_share(access_rights=["None", "Read"])` → `[Error]`; `share` cho chính owner → `[Error]`; `set_share` trên `env="dry-test"` → `not_executed`.

### `S3-05` · `manage_data(resource="bulk")` — `update_only`, `set_state`, `associate`
- **Mini App:** gọi `bulk` `update_only` cập nhật `pll_notes` cho 2 sự kiện; tạo 1 `contact` mẫu `"Lê Minh Anh"` và `associate` N:N vào `EVT-EXT-01`.
- **Readback / Assert:** `query_data(mode="fetchxml")` khớp dữ liệu sau lô.

### `S3-06` · `manage_data(resource="bulk")` — `count`, `delete` (`preview=true` → `false`), `delete_job` `[Isolated]`
- **Isolated:** tạo 3 bản ghi `pll_event_expense` tạm (`pll_external_ref="TMP-DEL-1..3"`) → `count` → `delete(record_ids=[...], preview=true)` (xác nhận vẫn còn 3!) → `delete(record_ids=[...], preview=false)` (xác nhận còn 0!) → kiểm tra `list_schedules` / `delete_job(preview=true)`.
- **Negative `[Isolated]`:** `delete(record_ids=[])` → `[Error]`.

### `S3-07` · `manage_data(resource="file")` — Đính kèm `giay-moi-gio.txt`, Delete & Undo
- **Mini App:** `upload(column_name="pll_memorial_photo", file_name="giay-moi-gio.txt", content_base64="R2lheSBNb2kgR2lvIE9uZyBOb2kgLSAxNS8wNyBBbSBMaWNoIChWTiBGYW1pbHkgQ2FsZW5kYXIp")` lên `EVT-EXT-01` → `info` → `download` → `delete` (lấy `backupPath`) → **`undo(backup_path=...)`** → `info`.
- **Negative `[Isolated]`:** `undo` với `backup_path` sai → `[Error]`.
- **Readback / Assert:** sau `undo`, file `giay-moi-gio.txt` vẫn còn nguyên trên `EVT-EXT-01` để anh Phước thấy khi mở App!

### `S3-08` · `manage_admin(resource="queue")` + `record` (`add_to_queue`, `pick`, `release`, `remove_from_queue`)
- **Mini App:** tạo Queue **`Family Reminder Queue`** (`pll_family_reminder_queue`) → `add_to_queue` `EVT-EXT-01` → `pick` → `release` → `remove_from_queue` *(giữ Queue cho App hoặc xóa ở Suite 6B)*.

### `S3-09` · `manage_schema(resource="team_template")` + `add_to_access_team` / `remove_from_access_team`
- **Mini App:** tạo Access Team Template **`Family Event Co-Hosts`** cho `pll_family_event` → `add_to_access_team` user hiện tại trên `EVT-EXT-01` → `remove_from_access_team`.
- **Negative `[Isolated]`:** tạo template trên bảng chưa bật `is_access_teams_enabled` → `[Error]`.

### `S3-10` · `manage_admin(resource="connection_role")` + `manage_data(resource="connection")`
- **Mini App:** tạo Connection Role **`Event Host (Chủ trì)`** → tạo Connection nối `EVT-EXT-01` với `"Lê Minh Anh"` (`contact`) → `detail` *(giữ Connection cho App, dọn ở 6B)*.

### `S3-11` · `manage_logic(resource="duplicate_rule")` + `manage_data(resource="duplicates")`
- **Mini App:** tạo Duplicate Detection Rule chặn trùng `pll_name` trên `pll_family_event` → `publish` → `duplicates` `retrieve` / `bulk_detect` → `unpublish` (để không cản test khác) → xóa rule tạm nếu cần.

### `S3-12` · `manage_data(resource="import")` + `inspect_diagnostics(resource="import_log")` `[Isolated]`
- **Isolated:** `import` `list` → tạo Import Map tạm `pll_tmp_map_<RUN_ID>` → `validate` → `detail` → `delete` → đọc `import_log(max_records=5)`.
- **Negative `[Isolated]`:** nhánh dataflow giới hạn `[P]` báo rõ ràng.
