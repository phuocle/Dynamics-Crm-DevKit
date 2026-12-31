# Suite 6 — Assets, Solution Export, Review Pause & Optional Cleanup (10 cases)

> **Folder đọc:** `suites/suite-06-assets-upgrade-cleanup.md`  
> **Folder lưu kết quả:** `results/<RUN_ID>/06.assets-cleanup.md` + `exports/*.zip` + `token-summary.txt`.  
> **Thiết kế 2 chặng:**
> - **Suite 6A (`S6-01` → `S6-06`):** Kiểm thử Assets, Export trọn gói Mini App ZIP (`live_mcp_test`), chạy báo cáo Token, rồi **DỪNG lại cho anh Phước mở trình duyệt vào thẳng App `VN Family Calendar` bấm thử thực tế!**
> - **Suite 6B (`S6-07` → `S6-09` — TÙY CHỌN):** Chỉ chạy khi anh Phước xác nhận đã review xong và muốn dọn sạch 100% `pll_*` khỏi org Sandbox.

---

## Chặng 6A — Assets, Export Mini App & Báo cáo tổng kết (KHÔNG xóa Mini App)

### `S6-01` · `manage_assets(resource="webresource")` — Delete & Undo `[Isolated]`
- **Isolated:** tạo JS web resource tạm `pll_/scripts/tmp_undo_<RUN_ID>.js` → `detail` → `update` → `publish` → `delete` (lấy `backupPath`) → `undo(backup_path=...)` → xác nhận nội dung nguyên vẹn → `delete` lại *(giữ nguyên `pll_/scripts/family_event_form.js` của Mini App!)*.
- **Negative `[Isolated]`:** `create` trên `env="dry-test"` → `not_executed`.

### `S6-02` · `manage_assets(resource="report")`
- **Calls & Keys:** `list` → `detail` (nếu có report mẫu trong org) → kiểm tra đọc `reportcategory` và đường `update` với `solution_name`.
- **Negative `[Isolated]`:** `detail` với GUID sai → `[Error]`.

### `S6-03` · `manage_assets(resource="document_template")`
- **Calls & Keys:** `list` → kiểm tra các action `activate`/`deactivate`/`share`/`unshare` (nếu có mẫu).
- **Negative `[Isolated]`:** truyền `solution_name` cho nhánh bị chặn `[B]` (thiếu mã component) → bị từ chối với **0 request ghi**.

### `S6-04` · `manage_admin(resource="service_endpoint")` & `sharepoint_site` / `document_location`
- **Calls & Keys:** `service_endpoint` `list` → `sharepoint_site` `list` → `validate` URL thử nghiệm (không ghi nếu không có SharePoint thật).
- **Negative `[Isolated]`:** `service_endpoint` `unregister` GUID sai → `[Error]`.

### `S6-05` · `manage_admin(resource="solution")` — Export trọn gói Mini App ZIP + `solution_history` + `preflight_upgrade`
- **Mini App:**
  1. `export` `live_mcp_test` ra cả **Unmanaged ZIP** và **Managed ZIP** lưu vào `results/<RUN_ID>/exports/`.
  2. Gọi `inspect_diagnostics(resource="solution_history", max_records=10)`.
  3. Gọi `preflight_upgrade` trên 1 managed solution sẵn có (chỉ đọc phụ thuộc & rủi ro, **0 request ghi**).
- **Negative `[Isolated]`:** `uninstall` trên `env="dry-test"` → `not_executed`; `uninstall` trên unmanaged solution `live_mcp_test` → `[Error]` (không fallback `Delete`).
- **Readback / Assert:** cả 2 file ZIP tồn tại > 0 bytes trong `results/<RUN_ID>/exports/`.

### `S6-05B` · `manage_admin(resource="solution")` — Solution REA (`rea_*`) Preflight, Layer Delta & Guardrails `[Isolated]`
- **Calls & Keys:**
  1. `rea_preflight` (`source_env="live-test"`, `target_env="dry-test"`, `source_solution="live_mcp_test"`, `target_solution="live_mcp_test_rea"`, `checkpoint_dir="results/<RUN_ID>/exports/rea-ckpt"`, `allow_reuse_unmanaged=true`).
  2. `rea_layer_delta` (`source_env="live-test"`, `source_solution="live_mcp_test"`, `include_changes=true`, `include_component_json=false`).
  3. `rea_scan_guids` (`directory="results/<RUN_ID>/exports"`, `rewrite=false`).
  4. Kiểm tra guardrail / dry-run của `rea_canvas_app`, `rea_pcf`, `rea_plugin`, `rea_connector`, `rea_replay_config` (chạy trên `env="dry-test"` hoặc thiếu preflight/tham số bắt buộc → trả cấu trúc rõ ràng, **0 request ghi**).
- **Negative `[Isolated]`:** truyền raw connection string vào `source_env`/`target_env` → `[Error]` bị chặn.

### `S6-06` · **CHECKPOINT REVIEW — Xuất báo cáo Token & Dừng cho anh Phước mở Mini App**
- **Calls:**
  1. Chạy `.\suites\Measure-LiveTestTokens.ps1 -RunId "<RUN_ID>"` → kiểm tra `results/<RUN_ID>/token-summary.txt`.
  2. Cập nhật đầy đủ bảng PASS/FAIL/Token vào `results/<RUN_ID>/LiveTestReport.md` và hoàn tất tick `[x]`/`[~]` trong `CatalogChecklist.checked.md`.
  3. **DỪNG tại đây** và báo cho anh Phước:
     - Link mở Model-Driven App **`VN Family Calendar`** (có 5 Sự kiện: 2 Ngày giỗ Âm lịch + 3 Sinh nhật Dương lịch, 10 Khoản chi, Rollup `Total Spent`, Power Fx Formula `Event Summary`, Business Rule `>5000`, Custom API `pll_convert_lunar_solar`, File `giay-moi-gio.txt`, Chart, Dashboard, Ribbon/Command!).
     - Tóm tắt PASS/FAIL/EXPECTED_LIMIT + tổng Token + danh sách lệnh `BLOAT` (nếu có).
     - Hỏi anh Phước có muốn chạy **Chặng 6B (Teardown Cleanup)** sau khi xem xong không.

---

## Chặng 6B — Teardown Cleanup (CHỈ CHẠY KHI ANH PHƯỚC XÁC NHẬN)

### `S6-07` · Dọn dữ liệu & thành phần phụ thuộc
- Xóa bản ghi `pll_event_expense`, `pll_family_event`, 2 `account` (Chi/Họ) & 1 `contact` mẫu; xóa Cloud Flow `S4-05`, Business Rule, Custom API `pll_convert_lunar_solar`, Queue `pll_family_reminder_queue`, Connection, Connection Role, App `pll_vn_family_calendar`, Dashboard, Chart, Views, JS Web Resource `pll_/scripts/family_event_form.js`.

### `S6-08` · Dọn Schema, Security & Config
- Xóa bảng `pll_event_expense` → xóa bảng `pll_family_event` → xóa Global Choice `pll_event_type`, Access Team Template `Family Event Co-Hosts`, Field Security Profile `Family Elders <RUN_ID>`, Team `Family Organizers <RUN_ID>`, Environment Variables `pll_*`, Connection Reference `pll_dataverse_ref`.

### `S6-09` · Dọn Solution, Publisher & Xác minh org sạch 100%
- Xóa unmanaged solution `live_mcp_test` → xóa publisher `phuocle` → `manage_admin(resource="publish")` → gọi `inspect_metadata(resource="tables", filter="pll_")` xác nhận trả **0 bảng `pll_*`**. Cập nhật dòng cuối trong `results/<RUN_ID>/LiveTestReport.md`.
