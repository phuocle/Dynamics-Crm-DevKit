# Suite 4 — Mini App Logic & Automation (8 cases)

> **Folder đọc:** `suites/suite-04-logic-automation.md`  
> **Folder lưu kết quả:** `results/<RUN_ID>/04.logic.md`  
> **Mục tiêu End-to-End:** Bổ sung nghiệp vụ tự động hóa cho **`DevKit Project & Expense Tracker`** (Business Rule bắt buộc nhập lý do cho chi phí lớn, Classic Workflow, Custom API `dkt_ApproveProject`, BPF, và **1 Cloud Flow thật chạy trong Solution để chốt live `DEVKIT-RUNS-001`**).

---

### `S4-01` · `manage_logic(resource="business_rule")` — Bắt buộc nhập `Justification` khi `Amount > 5000`
- **Mini App:** `validate` DSL trên `dkt_expense_<RUN_ID>` (nếu `dkt_amount > 5000` thì đặt `dkt_justification` = Required) → `create` → `detail` → `activate` *(giữ Active trên Mini App để anh Phước nhập thử `6000` trên Form thấy nó báo đỏ thật!)*.
- **Negative `[Isolated]`:** `validate`/`create` với điều kiện **BPF stage** hoặc **cột bảng liên kết (related entity)** (nhánh `[B]`) → bị từ chối với **0 request ghi**.

### `S4-02` · `manage_logic(resource="workflow")` + `inspect_diagnostics(resource="workflow_log")`
- **Mini App / Isolated:** `validate` → `create` classic workflow `dkt_wf_<RUN_ID>` trên `dkt_project_<RUN_ID>` → `activate` → `execute_workflow` trên `PRJ-EXT-02` → đọc `inspect_diagnostics(resource="workflow_log")` → `deactivate` → `delete` (nếu là workflow thử nghiệm).
- **Negative `[Isolated]`:** `execute_workflow` trên workflow đang Draft → `[Error]`.

### `S4-03` · `manage_logic(resource="classic_action")`
- **Calls & Keys:** `list` → `detail` (nếu có) → `validate` (xác minh hướng dẫn authoring qua solution, trạng thái activate/deactivate/delete theo hợp đồng `[P]`/`[C]`).
- **Negative `[Isolated]`:** `delete` GUID sai → `[Error]`.

### `S4-04` · `manage_logic(resource="custom_api")` — `dkt_ApproveProject_<RUN_ID>`
- **Mini App:** `create` Custom API `dkt_ApproveProject_<RUN_ID>` (`solution_name="DevKitMiniApp_<RUN_ID>"`, input `ProjectId`, output `ApprovedStatus`) → `detail` → `update` *(giữ lại trong Solution, dọn ở 6B)*.
- **Negative `[Isolated]`:** `create` trên `env="dry-test"` → `not_executed` (0 write).

### `S4-05` · `manage_logic(resource="flow")` — Cloud Flow thật trong `DevKitMiniApp_<RUN_ID>`
- **Mini App:** `validate_definition` → `create_definition` (hoặc bật 1 Cloud Flow đơn giản nằm trong `DevKitMiniApp_<RUN_ID>`, trigger khi tạo `dkt_expense_<RUN_ID>` hoặc manual) → tạo thêm 1 khoản chi `EXP-FLOW-TEST` (hoặc trigger flow) để phát sinh **ít nhất 1 lần chạy thật** → ghi lại `flow_id` + UTC timestamp.
- **Negative `[Isolated]`:** `validate_definition` với JSON hỏng → `[Error]` trước khi ghi.

### `S4-06` · **CHECKPOINT TRỌNG ĐIỂM — Chốt live `DEVKIT-RUNS-001` (`flowrun` vs `flowsession`)**
- **Calls & Keys:**
  1. `inspect_automation(resource="flows", id="<flow_id từ S4-05>", options={action:"runs", minutes_ago:60, max_records:20})`
  2. `query_data(mode="fetchxml")` trực tiếp trên **`flowrun`** (`workflowid = <flow_id>`)
  3. `query_data(mode="fetchxml")` trực tiếp trên **`flowsession`** (`regardingobjectid = <flow_id>`)
- **Readback / Assert:** ghi chính xác số dòng trả về từ cả 3 nguồn vào `results/<RUN_ID>/LiveTestReport.md` để chốt kết luận live cho `DEVKIT-RUNS-001`!

### `S4-07` · `manage_logic(resource="bpf")` + `inspect_automation(resource="bpfs")`
- **Calls & Keys:** `inspect_automation(resource="bpfs", options={include_stages:true, include_details:true})` → `manage_logic(resource="bpf", action="validate")`.
- **Negative `[Isolated]`:** `manage_logic(resource="bpf", action="undo")` → `[Error]`.

### `S4-08` · `inspect_automation(resource="plugins")` & `messages`
- **Calls & Keys:** `plugins(active_only=true, include_images=true, max_records=10)` và `messages(include_custom_actions=true, max_records=10)`.
- **Readback / Assert:** thấy cả Custom API `dkt_ApproveProject_<RUN_ID>` mới tạo trong `messages` (nếu published).

