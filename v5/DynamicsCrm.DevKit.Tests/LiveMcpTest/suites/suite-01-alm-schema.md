# Suite 1 — Mini App Schema & ALM Foundation (13 cases)

> **Folder đọc:** `suites/suite-01-alm-schema.md`  
> **Folder lưu kết quả:** `results/<RUN_ID>/01.schema.md`  
> **Mục tiêu End-to-End:** Dựng tầng dữ liệu thật cho Mini App **`DevKit Project & Expense Tracker`**: Solution `DevKitMiniApp_<RUN_ID>`, 2 bảng liên kết `dkt_project_<RUN_ID>` (Dự án) & `dkt_expense_<RUN_ID>` (Khoản chi), đầy đủ AutoNumber, Rollup, Power Fx Formula, Global/Local Choice, Secured Column, File, Alternate Key, 1:N, N:N và AttributeMap.

---

### `S1-01` · `manage_admin(resource="publisher")` (`create`, `detail`, `update`, `list`)
- **Mini App:** tạo publisher `dkt_pub_<RUN_ID>` (`prefix="dkt"`, `option_value_prefix=10000`, `display_name="DevKit MiniApp Publisher"`) → `detail` → `update(description="Publisher for DevKit Project & Expense Tracker")`.
- **Negative `[Isolated]`:** `create` trên `env="dry-test"` → `not_executed`; `create` trùng `unique_name` → `[Error]`.
- **Readback / Assert:** `detail` khớp `prefix="dkt"` và `description`.

### `S1-02` · `manage_admin(resource="solution")` (`create`, `detail`, `update`)
- **Mini App:** tạo unmanaged solution `DevKitMiniApp_<RUN_ID>` (`display_name="DevKit Project & Expense Tracker"`, `publisher="dkt_pub_<RUN_ID>"`, `version="1.0.0.0"`) → `detail` → `update(description="End-to-end MCP live test mini app")`.
- **Negative `[Isolated]`:** publisher không tồn tại → `[Error]`.
- **Readback / Assert:** `isManaged=false`.

### `S1-03` · `manage_schema(resource="table")` — Tạo 2 bảng của Mini App (`dkt_project_<RUN_ID>` & `dkt_expense_<RUN_ID>`)
- **Mini App:**
  1. `dkt_project_<RUN_ID>` (`display_name="Project"`, `display_collection_name="Projects"`, `primary_attribute_display_name="Project Name"`, `ownership_type="User"`, `entity_color="#10598d"`, `is_audit_enabled=true`, `is_quick_create_enabled=true`, `is_duplicate_detection_enabled=true`, `is_access_teams_enabled=true`, `is_connections_enabled=true`, `is_queues_enabled=true`, `solution_name="DevKitMiniApp_<RUN_ID>"`).
  2. `dkt_expense_<RUN_ID>` (`display_name="Project Expense"`, `display_collection_name="Project Expenses"`, `primary_attribute_display_name="Expense Title"`, `ownership_type="User"`, `entity_color="#066453"`, `is_audit_enabled=true`, `is_quick_create_enabled=true`, `solution_name="DevKitMiniApp_<RUN_ID>"`).
- **Negative `[Isolated]`:** `create` trên `env="dry-test"` → `not_executed`.
- **Readback / Assert:** cả 2 bảng xuất hiện trong `DevKitMiniApp_<RUN_ID>`.

### `S1-04` · `manage_schema(resource="table")` — `update` & `enable_capabilities`
- **Mini App:** trên `dkt_project_<RUN_ID>`: `update` (`entity_color="#0b5d3f"`, `description="Tracks projects, budgets, and expenses"`, `is_valid_for_advanced_find=true`) + `enable_capabilities(has_notes=true, change_tracking=true)`.
- **Negative `[Isolated]`:** cập nhật bảng không tồn tại → `[Error]`.
- **Readback / Assert:** `inspect_metadata(resource="tables", name="dkt_project_<RUN_ID>", detail_level="full")` khớp `entityColor`, `hasNotes`, `changeTracking`, `entitySetName`, `metadataId`.

### `S1-05` · `manage_schema(resource="column")` — AutoNumber (`dkt_code`, `dkt_expcode`) + `get_auto_number_seed`
- **Mini App:**
  - `dkt_project_<RUN_ID>.dkt_code`: `auto_number_format="PRJ-{SEQNUM:4}"`, `auto_number_seed=1000`.
  - `dkt_expense_<RUN_ID>.dkt_expcode`: `auto_number_format="EXP-{SEQNUM:4}"`, `auto_number_seed=5000`.
  - Gọi `inspect_metadata(resource="tables", name="dkt_project_<RUN_ID>", options={action:"get_auto_number_seed", attribute_name:"dkt_code"})`.
- **Negative `[Isolated]`:** gọi `get_auto_number_seed` trên cột string thường (`dkt_name`) → `[Error]` "not an AutoNumber column" (0 write).
- **Readback / Assert:** trả đúng `seed=1000` cho `dkt_code`.

### `S1-06` · `manage_schema(resource="column")` — Các cột nghiệp vụ của `Project` & `Expense`
- **Mini App (`dkt_project_<RUN_ID>`):**
  - `dkt_budget` (`money`, `min_value=0`, `max_value=50000000`, `precision=2`, display `"Budget"`)
  - `dkt_notes` (`memo`, `max_length=4000`, display `"Project Notes"`)
  - `dkt_isvip` (`boolean`, `true_label="VIP"`, `false_label="Standard"`, `true_color="#12805c"`, `false_color="#658092"`, `true_description="Executive priority"`, `false_description="Standard project"`)
  - `dkt_charter` (`file`, display `"Project Charter"`)
  - `dkt_secretcode` (`string`, `max_length=100`, `is_secured=true`, display `"Finance Audit Code"`)
  - `dkt_externalid` (`string`, `max_length=100`, display `"External Project ID"`)
- **Mini App (`dkt_expense_<RUN_ID>`):**
  - `dkt_amount` (`money`, `min_value=0`, `max_value=10000000`, `precision=2`, display `"Amount"`)
  - `dkt_justification` (`string`, `max_length=500`, display `"Justification"`)
  - `dkt_notes` (`memo`, `max_length=4000`, display `"Expense Notes"`)
  - `dkt_expref` (`string`, `max_length=100`, display `"External Expense Ref"`)
- **Negative `[Isolated]`:** `auto_number_format` sai cú pháp (`PRJ-{BAD:1}`) → `[Error]` validation client-side.
- **Readback / Assert:** `dkt_secretcode` có `isSecured=true`, `dkt_isvip` khớp màu & mô tả.

### `S1-07` · `manage_schema(resource="choice")` & `column` — Global/Local Choice, Reorder & State Labels
- **Mini App:**
  - Global Choice `dkt_projectstatus_<RUN_ID>`: `Draft`, `Active`, `On Hold`, `Completed` → `update_option_descriptions` → `update` nhãn theo integer value → `reorder` → gắn vào `dkt_project_<RUN_ID>.dkt_status`.
  - Local Picklist `dkt_expense_<RUN_ID>.dkt_category`: `Travel`, `Software`, `Hardware`.
  - `update_state_labels` trên `dkt_project_<RUN_ID>.statecode`.
- **Negative `[Isolated]`:** gọi `reorder` trên `statuscode` → `[Error]` từ chối đúng hợp đồng API.
- **Readback / Assert:** thứ tự và mô tả option khớp readback.

### `S1-08` · `manage_schema(resource="relationship")` — 1:N (`Account → Project`, `Project → Expense`) & N:N (`Project ↔ Contact`)
- **Mini App:**
  1. `create_1n`: `account` → `dkt_project_<RUN_ID>` (`lookup_display_name="Customer"`, `cascade_preset="Referential"`, `menu_behavior="UseLabel"`, `menu_label="Projects"`).
  2. `create_1n`: `dkt_project_<RUN_ID>` → `dkt_expense_<RUN_ID>` (`lookup_display_name="Project"`, `cascade_preset="Parental"`, `menu_behavior="UseLabel"`, `menu_label="Expenses"`).
  3. `create_nn`: `dkt_project_<RUN_ID>` ↔ `contact` *(Project Team Members)*.
  4. `update` quan hệ `account → dkt_project_<RUN_ID>` đổi `cascade_assign`.
- **Negative `[Isolated]`:** `referenced_entity="invalid_table"` → `[Error]`.
- **Readback / Assert:** `inspect_metadata(detail_level="full")` hiển thị đủ 1:N, N:N, cascade và menu label.

### `S1-09` · `manage_schema(resource="column")` — Rollup (`dkt_totalspent`) & `check_rollup_limits`
- **Mini App:**
  - Gọi `check_rollup_limits` trên `dkt_project_<RUN_ID>`.
  - Tạo cột **Rollup** `dkt_project_<RUN_ID>.dkt_totalspent` (`money`, SUM `dkt_expense_<RUN_ID>.dkt_amount` qua quan hệ `Project → Expense` ở `S1-08`).
- **Negative `[Isolated]`:** `rollup_definition` thiếu source entity → `[Error]`.
- **Readback / Assert:** `check_rollup_limits` tăng thêm 1; cột rollup đọc được ở `detail_level="full"`.

### `S1-10` · `manage_schema(resource="column")` — Power Fx Formula (`dkt_remaining`) & `inspect_prompt`
- **Mini App:**
  - `validate_formula` cho `dkt_budget - dkt_totalspent` (hoặc `Concatenate(dkt_code, " - ", dkt_name)` nếu Dataverse giới hạn formula trừ cột rollup — ghi rõ `EXPECTED_LIMIT` nếu gặp giới hạn formula-on-rollup và dùng `dkt_budget * 0.1` làm `dkt_contingency`!).
  - `create` cột Power Fx Formula `dkt_project_<RUN_ID>.dkt_summary` / `dkt_contingency`.
  - `inspect_prompt` trên `dkt_project_<RUN_ID>`.
- **Negative `[Isolated]`:** `validate_formula` với kiểu bị chặn `[B]` hoặc cú pháp lỗi → `[Error]` (0 write).
- **Readback / Assert:** `detail_level="full"` hiển thị `rawFormulaDefinition`.

### `S1-11` · `manage_schema(resource="attribute_map")` — Kế thừa Notes từ `Project → Expense`
- **Mini App:** `list` theo `dkt_project_<RUN_ID>` → `dkt_expense_<RUN_ID>` → `create` ánh xạ `dkt_project_<RUN_ID>.dkt_notes` → `dkt_expense_<RUN_ID>.dkt_notes` → `detail`. *(Giữ lại map này cho Mini App!)*
- **Negative `[Isolated]`:** `create` trùng cặp source/target → `[Error]`.

### `S1-12` · `manage_schema(resource="key")` — Alternate Keys cho `bulk upsert`
- **Mini App:** tạo Alternate Key trên `dkt_project_<RUN_ID>.dkt_externalid` và `dkt_expense_<RUN_ID>.dkt_expref` (`lcid=1033`, `wait_for_index=true`) → `list` → `detail`.
- **Negative `[Isolated]`:** `key_attributes=["nonexistent_col"]` → `[Error]`.
- **Readback / Assert:** key hiển thị trong `detail` với trạng thái index (`Active` hoặc `Pending`).

### `S1-13` · `manage_admin(resource="publish")`
- **Mini App:** `publish(target="dkt_project_<RUN_ID>,dkt_expense_<RUN_ID>,account")`.
- **Readback / Assert:** hết `pendingPublish` trên cả 2 bảng.

