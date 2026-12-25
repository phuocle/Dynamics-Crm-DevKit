# Step 2 — Real MCP Checklist (~10% còn lại sau khi chạy Step 1 Automation)

Sau khi **Bước 1 (`.\automation\Run-Step1-Automation.ps1`)** đã tự động phủ ~90% (77 cases chức năng, 0 token LLM) và dựng sẵn Mini App **`DevKit Project Tracker`** sống trên org `live-test`, mở cửa sổ **Antigravity** vào thư mục `LiveMcpTest`, kết nối **real MCP (`devkit mcp anti-live-mcp-test`)** và chỉ cần kiểm chứng **5 hạng mục ~10%** mà script tự động không thay thế được:

---

## 1. Real MCP Elicitation UI trên Antigravity (~3 phút)
Kiểm chứng hộp thoại xác nhận thật trên UI Antigravity (không phải auto-accept của script):
- **1-click checkbox:** Nhắn AI xóa 1 bản ghi tạm hoặc 1 web resource tạm (`dkt_/scripts/tmp_ui_elicit.js`) → kiểm tra modal checkbox hiện rõ message + nút **Approve / Decline** → bấm **Decline** trước để xác nhận không ghi gì, rồi bấm **Approve**.
- **2FA typed-text:** Nhắn AI chạy `manage_schema(resource="table", action="delete")` trên 1 bảng nháp nhỏ (hoặc chạy Bước 6B xóa bảng Mini App ở cuối) → xác nhận ô nhập text `Type '<logical_name>' to confirm` hiện đúng và nhập sai bị chặn `TextMismatch`.

## 2. Black-Box AI UX & Schema Discoverability (~3 phút)
Kiểm chứng LLM thật có tự hiểu `tools/list` + `description` + `read_instruction` mà không cần kịch bản JSON cứng:
- Đưa 1 yêu cầu tự nhiên bằng tiếng Việt trên Mini App hiện có (ví dụ: *"Thêm 1 cột Priority (Choice: Low/Medium/High) vào bảng Project của RUN_ID `<RUN_ID>`, đưa lên Form chính và View Active Projects, rồi cập nhật 1 dự án thành High"*).
- Ghi nhận nếu AI gọi sai tham số vì mô tả tool/schema hoặc error hint chưa rõ → báo lại như MCP UX bug.

## 3. Kiểm tra trực quan Model-Driven App trên trình duyệt (`S6-06`) (~2 phút)
Mở link `Mini App` in ra ở cuối `Run-Step1-Automation.ps1` (hoặc trong `results/<RUN_ID>/step1-summary.md`):
- Kiểm tra Dashboard **`Project Executive Overview`** (View `Active Projects` + Chart `Budget by Status`).
- Mở **`PRJ-EXT-01`**: kiểm tra `AutoNumber`, Rollup `Total Spent`, Formula `Contingency Reserve`, Subgrid `Project Expenses`, File đính kèm `project-charter.txt`, nút Modern Command `Recalculate Summary`.
- Tạo thử 1 Expense có `Amount = 6000` → xác nhận Business Rule bắt buộc nhập `Justification` (dấu `*` đỏ).

## 4. (Tùy chọn) Kiểm tra Flow thật cho `DEVKIT-RUNS-001` (`S4-06`)
Nếu Bước 1 báo `EXPECTED_LIMIT` ở `S4-06` (vì Sandbox trống chưa có Cloud Flow chạy):
- Tạo nhanh 1 Instant/Automated Cloud Flow trong solution `DevKitMiniApp_<RUN_ID>` và chạy 1 lần → nhờ AI gọi `inspect_automation(resource="flows", id="<flow_id>", options={action:"runs"})` đối chiếu `flowrun` vs `flowsession`.

## 5. (Tùy chọn) Real VS 2026 / CLI Integration & Teardown 6B
- Nếu muốn test thêm luồng code local theo `AGENTS.md`: chạy `devkit new-project` / `devkit new-item` / `devkit dataversetest`.
- Khi đã review xong và muốn dọn sạch 100% `dkt_*` khỏi org Sandbox:
  ```powershell
  .\automation\Run-Step1-Automation.ps1 -RunId "<RUN_ID>" -Suites 6 -IncludeTeardown
  ```
