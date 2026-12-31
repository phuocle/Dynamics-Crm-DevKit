# Suite 08 — Honest Live-Write Verification & Cleanup (High-Risk Mutations)

> **Mục tiêu:** Xác minh **ghi thật (live-write) + đọc lại (readback) + dọn sạch (cleanup)** trên môi trường Sandbox `live-test` (`ple-devkit`) cho các nhóm mutating actions rủi ro cao mà trước đó Suite 7 chỉ kiểm tra qua `dry-test` hoặc GUID kiểm thử.
>
> **Nguyên tắc vàng:**
> 1. **Một lệnh elicitation mỗi lần (Sequential):** Không chạy song song nhiều lệnh có xác nhận tương tác (`record delete`, `queue delete`, `sharepoint_site delete`, `business_unit delete`, v.v.) để tránh timeout 10 phút của client.
> 2. **Tách bạch trung thực trong báo cáo:** Chỉ đánh dấu `[x]` cho các thao tác đã **live-write + readback** thành công; đánh dấu `[D]` cho các thao tác chỉ mới chạy ở chế độ `dry-test` hoặc kiểm thử guardrail.
> 3. **Dọn sạch 100% dữ liệu tạm (`S8*`)** sau khi xác minh; giữ nguyên các cờ bật tính năng org-level (Auditing, Position Hierarchy, Recycle Bin, Plugin Trace Log, Dataverse Search).

## Danh sách Test Cases

| Case ID | Tool / Resource | Scope Live-Write + Readback + Cleanup |
|---|---|---|
| `S8-01` | `manage_data` (`import`) | `submit` inline CSV (`max_wait_seconds=30`) → `query_data` readback tài khoản mới → `record delete` dọn sạch |
| `S8-02` | `manage_admin` (`business_unit`) | `create` (`S8 Live BU`) → `update` → `disable` → `enable` → `disable` → `delete` |
| `S8-03` | `manage_admin` (`queue`) | `create` Public (`S8 Live Queue`) & Private (`S8 Private Queue`) → `add_member` → `list_members` → `delete` cả 2 queue |
| `S8-04` | `manage_admin` (`sharepoint_site`) | `create` (`S8 Live SP Site`) → `delete` |
| `S8-05` | `manage_ui` (`theme`) | `clone` → `update` (`navbar_background_color`) → `delete` (tự động backup) |
| `S8-06` | `manage_ui` (`table_grid`) | `bind_control(publish=false)` (phát hiện & fix **Bug #10**) → `bind_control(publish=true)` → `detail` (3 bindings) → `update_control(publish=true)` → `unbind_control(publish=true)` → `detail` (0 bindings) |
| `S8-07` | `manage_data` (`bulk` & `duplicates`) | `bulk transaction` (atomic `create` + `update` + `delete` trên `account`) + `duplicates bulk_detect` → `results` |
