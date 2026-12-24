# Suite 6 — Assets, Solution Export, Review Pause & Optional Cleanup (9 cases)

> **Folder đọc:** `suites/suite-06-assets-upgrade-cleanup.md`  
> **Folder lưu kết quả:** `results/<RUN_ID>/06.assets-cleanup.md` + `exports/*.zip` + `token-summary.txt`.  
> **Thiết kế 2 chặng:**
> - **Suite 6A (`S6-01` → `S6-06`):** Kiểm thử Assets, Export trọn gói Mini App ZIP, chạy báo cáo Token, rồi **DỪNG lại cho anh Phước mở trình duyệt vào thẳng App `DevKit Project Tracker` bấm thử thực tế!**
> - **Suite 6B (`S6-07` → `S6-09` — TÙY CHỌN):** Chỉ chạy khi anh Phước xác nhận đã review xong và muốn dọn sạch 100% `dkt_*` khỏi org Sandbox.

---

## Chặng 6A — Assets, Export Mini App & Báo cáo tổng kết (KHÔNG xóa Mini App)

### `S6-01` · `manage_assets(resource="webresource")` — Delete & Undo `[Isolated]`
- **Isolated:** tạo JS web resource tạm `dkt_/scripts/tmp_undo_<RUN_ID>.js` → `detail` → `update` → `publish` → `delete` (lấy `backupPath`) → `undo(backup_path=...)` → xác nhận nội dung nguyên vẹn → `delete` lại *(giữ nguyên `project_form_<RUN_ID>.js` của Mini App!)*.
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
  1. `export` `DevKitMiniApp_<RUN_ID>` ra cả **Unmanaged ZIP** và **Managed ZIP** lưu vào `results/<RUN_ID>/exports/`.
  2. Gọi `inspect_diagnostics(resource="solution_history", max_records=10)`.
  3. Gọi `preflight_upgrade` trên 1 managed solution sẵn có (chỉ đọc phụ thuộc & rủi ro, **0 request ghi**).
- **Negative `[Isolated]`:** `uninstall` trên `env="dry-test"` → `not_executed`; `uninstall` trên unmanaged solution `DevKitMiniApp_<RUN_ID>` → `[Error]` (không fallback `Delete`).
- **Readback / Assert:** cả 2 file ZIP tồn tại > 0 bytes trong `results/<RUN_ID>/exports/`.

### `S6-06` · **CHECKPOINT REVIEW — Xuất báo cáo Token & Dừng cho anh Phước mở Mini App**
- **Calls:**
  1. Chạy `.\suites\Measure-LiveTestTokens.ps1 -RunId "<RUN_ID>"` → kiểm tra `results/<RUN_ID>/token-summary.txt`.
  2. Cập nhật đầy đủ bảng PASS/FAIL/Token vào `results/<RUN_ID>/LiveTestReport.md` và hoàn tất tick `[x]`/`[~]` trong `CatalogChecklist.checked.md`.
  3. **DỪNG tại đây** và báo cho anh Phước:
     - Link mở Model-Driven App **`DevKit Project Tracker`** (có 5 Dự án, 10 Khoản chi, Rollup `Total Spent`, Formula, Business Rule `>5000`, File `project-charter.txt`, Chart, Dashboard, Ribbon/Command!).
     - Tóm tắt PASS/FAIL/EXPECTED_LIMIT + tổng Token + danh sách lệnh `BLOAT` (nếu có).
     - Hỏi anh Phước có muốn chạy **Chặng 6B (Teardown Cleanup)** sau khi xem xong không.

---

## Chặng 6B — Teardown Cleanup (CHỈ CHẠY KHI ANH PHƯỚC XÁC NHẬN)

### `S6-07` · Dọn dữ liệu & thành phần phụ thuộc
- Xóa bản ghi `dkt_expense_<RUN_ID>`, `dkt_project_<RUN_ID>`, 2 `account` & 1 `contact` mẫu; xóa Cloud Flow `S4-05`, Business Rule, Custom API, Queue, Connection, Connection Role, App `dkt_tracker_<RUN_ID>`, Dashboard, Chart, Views, JS Web Resource `project_form_<RUN_ID>.js`.

### `S6-08` · Dọn Schema, Security & Config
- Xóa bảng `dkt_expense_<RUN_ID>` → xóa bảng `dkt_project_<RUN_ID>` → xóa Global Choice `dkt_projectstatus_<RUN_ID>`, Access Team Template, Field Security Profile `Finance Auditors`, Team `Project Auditors`, Environment Variables `dkt_*`, Connection Reference `dkt_dataverse_ref_<RUN_ID>`.

### `S6-09` · Dọn Solution, Publisher & Xác minh org sạch 100%
- Xóa unmanaged solution `DevKitMiniApp_<RUN_ID>` → xóa publisher `dkt_pub_<RUN_ID>` → `manage_admin(resource="publish")` → gọi `inspect_metadata(resource="tables", filter="dkt_")` xác nhận trả **0 bảng `dkt_*`**. Cập nhật dòng cuối trong `results/<RUN_ID>/LiveTestReport.md`.

