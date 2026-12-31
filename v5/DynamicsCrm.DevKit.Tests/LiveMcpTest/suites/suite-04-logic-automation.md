# Suite 4 — Mini App Logic & Automation (9 cases)

> **Folder đọc:** `suites/suite-04-logic-automation.md`  
> **Folder lưu kết quả:** `results/<RUN_ID>/04.logic.md`  
> **Mục tiêu End-to-End:** Bổ sung nghiệp vụ tự động hóa cho **`VN Family Calendar — Sinh Nhật & Ngày Giỗ`** (Business Rule bắt buộc nhập lý do cho khoản chi lớn, Classic Workflow, Custom API `pll_convert_lunar_solar` quy đổi Dương lịch ↔ Âm lịch UTC+7, ghi nhận kiến trúc C# Plugin cho quy đổi lịch trên `Pll.LiveMcpTest.slnx`, BPF, và **1 Cloud Flow thật chạy trong Solution `live_mcp_test` để chốt live `DEVKIT-RUNS-001`**).

---

### `S4-01` · `manage_logic(resource="business_rule")` — Bắt buộc nhập `Justification` khi `Amount > 5000`
- **Mini App:** `validate` DSL trên `pll_event_expense` (nếu `pll_amount > 5000` thì đặt `pll_justification` = Required) → `create` → `detail` → `activate` *(giữ Active trên Mini App để anh Phước nhập thử `6000` trên Form thấy nó báo đỏ thật!)*.
- **Negative `[Isolated]`:** `validate`/`create` với điều kiện **BPF stage** hoặc **cột bảng liên kết (related entity)** (nhánh `[B]`) → bị từ chối với **0 request ghi**.

### `S4-02` · `manage_logic(resource="workflow")` + `inspect_diagnostics(resource="workflow_log")`
- **Mini App / Isolated:** `validate` → `create` classic workflow `pll_wf_sync_reminder_<RUN_ID>` trên `pll_family_event` (kèm trigger/execution flags: `triggeroncreate`, `triggerondelete`, `triggeronupdateattributelist`, `subprocess`, `runas`, `asyncautodelete`, `syncworkflowlogonfailure`) → `update` kiểm tra readback các flag → `activate` → `execute_workflow` trên `EVT-EXT-02` (`Giỗ Bà Ngoại`) → đọc `inspect_diagnostics(resource="workflow_log")` → `deactivate` → `delete` (nếu là workflow thử nghiệm).
- **Negative `[Isolated]`:** `execute_workflow` trên workflow đang Draft → `[Error]`.

### `S4-03` · `manage_logic(resource="classic_action")`
- **Calls & Keys:** `list` → `detail` (nếu có) → `validate` (xác minh hướng dẫn authoring qua solution, trạng thái activate/deactivate/delete theo hợp đồng `[P]`/`[C]`).
- **Negative `[Isolated]`:** `delete` GUID sai → `[Error]`.

### `S4-04` · `manage_logic(resource="custom_api")` + DevKit CLI (`Pll.LiveMcpTest.slnx`) — `pll_convert_lunar_solar` *(Quy đổi Dương lịch ↔ Âm lịch Việt Nam UTC+7)*
- **Mini App:**
  1. `create` Custom API `pll_convert_lunar_solar` (`solution_name="live_mcp_test"`, input: `EventDay`, `EventMonth`, `TargetYear`, `IsLunar`, `IsLeapMonth`; output: `SolarDate`, `LunarLabel`) → `detail` → `update` *(giữ lại trong Solution `live_mcp_test`, dọn ở 6B)*.
  2. **BẮT BUỘC — DevKit CLI Project (`Pll.LiveMcpTest.slnx`, KHÔNG đi đường tắt):** dùng `devkit new-project` & `devkit new-item` (`LateBound`, `Plugin` / Custom API) trong `Pll.LiveMcpTest.slnx` để sinh LateBound cho `pll_family_event` / `pll_event_expense` và khung C# Plugin/Custom API quy đổi Dương lịch ↔ Âm lịch Việt Nam (UTC+7) tuân thủ đầy đủ `AGENTS.md` §5 (dùng LateBound wrapper, không kiểm tra `context.Depth`, `<entity>.Fields.<field>` trong `CrmPluginRegistration`, logic trong `static` `[DocumentMethod(...)]`, set `pll_debug_context`, không dùng `top='...'` trên FetchXML).
- **Negative `[Isolated]`:** `create` trên `env="dry-test"` → `not_executed` (0 write).

### `S4-05` · `manage_logic(resource="flow")` — Cloud Flow thật trong `live_mcp_test`
- **Mini App:** `validate_definition` → `create_definition` (hoặc bật 1 Cloud Flow đơn giản nằm trong `live_mcp_test`, trigger khi tạo `pll_event_expense` hoặc manual để nhắc chuẩn bị lễ/tiệc) → tạo thêm 1 khoản chi `EXP-FLOW-TEST` (hoặc trigger flow) để phát sinh **ít nhất 1 lần chạy thật** → ghi lại `flow_id` + UTC timestamp.
- **Negative `[Isolated]`:** `validate_definition` với JSON hỏng → `[Error]` trước khi ghi.

### `S4-06` · **CHECKPOINT TRỌNG ĐIỂM — Chốt live `DEVKIT-RUNS-001` (`flowrun` vs `flowsession`)**
- **Calls & Keys:**
  1. `inspect_automation(resource="flows", id="<flow_id từ S4-05>", options={action:"runs", minutes_ago:60, max_records:20})`
  2. `query_data(mode="fetchxml")` trực tiếp trên **`flowrun`** (`workflowid = <flow_id>`)
  3. `query_data(mode="fetchxml")` trực tiếp trên **`flowsession`** (`regardingobjectid = <flow_id>`)
- **Readback / Assert:** ghi chính xác số dòng trả về từ cả 3 nguồn vào `results/<RUN_ID>/LiveTestReport.md` để chốt kết luận live cho `DEVKIT-RUNS-001`!

### `S4-07` · `manage_logic(resource="bpf")` (Authoring & Roles) + `inspect_automation(resource="bpfs")`
- **Calls & Keys:** `inspect_automation(resource="bpfs", options={include_stages:true, include_details:true})` → `manage_logic(resource="bpf", action="validate")` → kiểm tra nhóm BPF Authoring (`create_definition`, `update_definition` với `uniquename`/`preserve_id`, và `assign_roles`/`revoke_roles` với `backing_entity`, `role_ids`/`role_names`, `depth` trên `dry-test` hoặc BPF Draft thử nghiệm).
- **Negative `[Isolated]`:** `manage_logic(resource="bpf", action="undo")` → `[Error]`; truyền `id` vào `create_definition` → `[Error]` (yêu cầu dùng `preserve_id`).

### `S4-08` · `inspect_automation(resource="plugins")` & `messages`
- **Calls & Keys:** `plugins(active_only=true, include_images=true, max_records=10)` và `messages(include_custom_actions=true, max_records=10)`.
- **Readback / Assert:** thấy cả Custom API `pll_convert_lunar_solar` mới tạo trong `messages` (nếu published), và nếu đã deploy C# Plugin quy đổi Âm/Dương từ `Pll.LiveMcpTest.slnx` thì xác nhận step xuất hiện trong `plugins`.

### `S4-09` · `manage_logic(resource="function")` (`capabilities`, `list`, `list_automated`)
- **Calls & Keys:** `capabilities` (kiểm tra năng lực Dataverse Functions trên org) → `list(include_managed=false, max_records=10)` → `list_automated(max_records=10)` → `detail` (nếu có function trong org).
- **Negative `[Isolated]`:** `create` trên `env="dry-test"` → `not_executed` (0 write).
- **Expected Limit:** nếu org Sandbox chưa bật Dataverse Functions (Low-Code Plug-ins) → ghi nhận trạng thái từ `capabilities` và đánh dấu `[~]` nếu không thể tạo/invoke.
