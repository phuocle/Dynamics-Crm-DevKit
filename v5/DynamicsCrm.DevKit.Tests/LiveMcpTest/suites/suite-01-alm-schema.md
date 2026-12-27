# Suite 1 — Mini App Schema & ALM Foundation (13 cases)

> **Folder đọc:** `suites/suite-01-alm-schema.md`  
> **Folder lưu kết quả:** `results/<RUN_ID>/01.schema.md`  
> **Mục tiêu End-to-End:** Dựng tầng dữ liệu thật cho Mini App **`VN Family Calendar — Quản Lý Ngày Sinh Nhật & Ngày Giỗ`**: Publisher `PhuocLe` (`phuocle`, prefix `pll`, option value prefix `98765`), Solution `live_mcp_test` (`Live Mcp Test`), 2 bảng liên kết `pll_family_event` (Sự kiện Gia đình: Sinh nhật Dương lịch & Ngày giỗ Âm lịch) & `pll_event_expense` (Chi phí tiệc / mâm cỗ), đầy đủ AutoNumber, Rollup, Power Fx Formula, Global/Local Choice, Secured Column, File, Alternate Key, 1:N, N:N và AttributeMap.

---

### `S1-01` · `manage_admin(resource="publisher")` (`create`, `detail`, `update`, `list`)
- **Mini App:** tạo publisher `phuocle` (`prefix="pll"`, `option_value_prefix=98765`, `display_name="PhuocLe"`) → `detail` → `update(description="Publisher for VN Family Calendar — Live Mcp Test")`.
- **Negative `[Isolated]`:** `create` trên `env="dry-test"` → `not_executed`; `create` trùng `unique_name="phuocle"` → `[Error]`.
- **Readback / Assert:** `detail` khớp `prefix="pll"`, `option_value_prefix=98765` và `description`.

### `S1-02` · `manage_admin(resource="solution")` (`create`, `detail`, `update`)
- **Mini App:** tạo unmanaged solution `live_mcp_test` (`display_name="Live Mcp Test"`, `publisher="phuocle"`, `version="1.0.0.0"`) → `detail` → `update(description="VN Family Calendar — Quản lý ngày sinh nhật (Dương lịch) và ngày giỗ (Âm lịch)")`.
- **Negative `[Isolated]`:** publisher không tồn tại → `[Error]`.
- **Readback / Assert:** `isManaged=false`.

### `S1-03` · `manage_schema(resource="table")` — Tạo 2 bảng của Mini App (`pll_family_event` & `pll_event_expense`)
- **Mini App:**
  1. `pll_family_event` (`display_name="Family Event"`, `display_collection_name="Family Events"`, `primary_attribute_name="pll_name"`, `primary_attribute_display_name="Event Name"`, `ownership_type="User"`, `entity_color="#10598d"`, `is_audit_enabled=true`, `is_quick_create_enabled=true`, `is_duplicate_detection_enabled=true`, `is_access_teams_enabled=true`, `is_connections_enabled=true`, `is_queues_enabled=true`, `solution_name="live_mcp_test"`).
  2. `pll_event_expense` (`display_name="Event Expense"`, `display_collection_name="Event Expenses"`, `primary_attribute_name="pll_name"`, `primary_attribute_display_name="Expense Title"`, `ownership_type="User"`, `entity_color="#066453"`, `is_audit_enabled=true`, `is_quick_create_enabled=true`, `solution_name="live_mcp_test"`).
- **Negative `[Isolated]`:** `create` trên `env="dry-test"` → `not_executed`.
- **Readback / Assert:** cả 2 bảng xuất hiện trong `live_mcp_test`.

### `S1-04` · `manage_schema(resource="table")` — `update` & `enable_capabilities`
- **Mini App:** trên `pll_family_event`: `update` (`entity_color="#8b1e3f"`, `description="Quản lý ngày sinh nhật (Dương lịch) và ngày giỗ (Âm lịch Việt Nam)"`, `is_valid_for_advanced_find=true`) + `enable_capabilities(has_notes=true, change_tracking=true)`.
- **Negative `[Isolated]`:** cập nhật bảng không tồn tại → `[Error]`.
- **Readback / Assert:** `inspect_metadata(resource="tables", name="pll_family_event", detail_level="full")` khớp `entityColor`, `hasNotes`, `changeTracking`, `entitySetName`, `metadataId`.

### `S1-05` · `manage_schema(resource="column")` — AutoNumber (`pll_code`) + `get_auto_number_seed`
- **Mini App:**
  - `pll_family_event.pll_code`: `auto_number_format="EVT-{SEQNUM:4}"`, `auto_number_seed=1000`, display `"Event Code"`.
  - `pll_event_expense.pll_code`: `auto_number_format="EXP-{SEQNUM:4}"`, `auto_number_seed=5000`, display `"Expense Code"`.
  - Gọi `inspect_metadata(resource="tables", name="pll_family_event", options={action:"get_auto_number_seed", attribute_name:"pll_code"})`.
- **Negative `[Isolated]`:** gọi `get_auto_number_seed` trên cột string thường (`pll_name`) → `[Error]` "not an AutoNumber column" (0 write).
- **Readback / Assert:** trả đúng `seed=1000` cho `pll_family_event.pll_code`.

### `S1-06` · `manage_schema(resource="column")` — Các cột nghiệp vụ Sinh Nhật (DL) & Ngày Giỗ (ÂL)
- **Mini App (`pll_family_event`):**
  - `pll_is_lunar` (`boolean`, display `"Is Lunar Calendar"`, `true_label="Âm lịch (Lunar)"`, `false_label="Dương lịch (Solar)"`, `true_color="#9b2c2c"`, `false_color="#12805c"`, `true_description="Ngày giỗ / sự kiện tính theo Âm lịch Việt Nam (UTC+7)"`, `false_description="Ngày sinh nhật / sự kiện tính theo Dương lịch"`)
  - `pll_event_day` (`integer`, `min_value=1`, `max_value=31`, display `"Event Day"`) — ngày gốc (1–31 DL hoặc 1–30 ÂL)
  - `pll_event_month` (`integer`, `min_value=1`, `max_value=12`, display `"Event Month"`) — tháng gốc (1–12)
  - `pll_is_leap_month` (`boolean`, display `"Lunar Leap Month"`, `true_label="Tháng nhuận"`, `false_label="Tháng thường"`)
  - `pll_origin_year` (`integer`, `min_value=1900`, `max_value=2100`, display `"Origin Year"`) — năm sinh hoặc năm mất
  - `pll_next_solar_date` (`datetime`, `format="DateOnly"`, `behavior="DateOnly"`, display `"Next Solar Date"`) — ngày Dương lịch sắp tới (do Plugin quy đổi ÂL ↔ DL tự cập nhật)
  - `pll_lunar_date_text` (`string`, `max_length=100`, display `"Lunar Date Text"`) — chuỗi ngày Âm lịch quy đổi (VD: `"15/07 ÂL"`, do Plugin quy đổi DL → ÂL tự cập nhật)
  - `pll_budget` (`money`, `min_value=0`, `max_value=50000000`, `precision=2`, display `"Planned Budget"`)
  - `pll_notes` (`memo`, `max_length=4000`, display `"Event Notes"`)
  - `pll_memorial_photo` (`file`, display `"Invitation / Memorial File"`)
  - `pll_private_note` (`string`, `max_length=200`, `is_secured=true`, display `"Private Family Note"`)
  - `pll_external_id` (`string`, `max_length=100`, display `"External Event ID"`)
  - `pll_debug_context` (`string`, `max_length=500`, display `"Debug Context"`)
- **Mini App (`pll_event_expense`):**
  - `pll_amount` (`money`, `min_value=0`, `max_value=10000000`, `precision=2`, display `"Amount"`)
  - `pll_justification` (`string`, `max_length=500`, display `"Justification"`)
  - `pll_notes` (`memo`, `max_length=4000`, display `"Expense Notes"`)
  - `pll_external_ref` (`string`, `max_length=100`, display `"External Expense Ref"`)
  - `pll_debug_context` (`string`, `max_length=500`, display `"Debug Context"`)
- **Negative `[Isolated]`:** `auto_number_format` sai cú pháp (`EVT-{BAD:1}`) → `[Error]` validation client-side.
- **Readback / Assert:** `pll_private_note` có `isSecured=true`, `pll_is_lunar` khớp màu & mô tả, cả 2 bảng có `pll_debug_context`.

### `S1-07` · `manage_schema(resource="choice")` & `column` — Global/Local Choice, Reorder & State Labels
- **Mini App:**
  - Global Choice `pll_event_type` (option value prefix `98765`): `Birthday (Dương lịch)`, `Death Anniversary (Âm lịch)`, `Family Gathering`, `Other Memorial` → `update_option_descriptions` → `update` nhãn theo integer value → `reorder` → gắn vào `pll_family_event.pll_event_type`.
  - Local Picklist `pll_event_expense.pll_category`: `Food & Feast (Cỗ / Tiệc)`, `Offerings & Flowers (Lễ vật / Hoa)`, `Gift (Quà tặng)`.
  - `update_state_labels` trên `pll_family_event.statecode` và đặt display name `statecode` = `"State"`, `statuscode` = `"Status"` (đúng quy ước `AGENTS.md`).
- **Negative `[Isolated]`:** gọi `reorder` trên `statuscode` → `[Error]` từ chối đúng hợp đồng API.
- **Readback / Assert:** thứ tự và mô tả option khớp readback.

### `S1-08` · `manage_schema(resource="relationship")` — 1:N (`Account → Family Event`, `Family Event → Event Expense`) & N:N (`Family Event ↔ Contact`)
- **Mini App:**
  1. `create_1n`: `account` → `pll_family_event` (`lookup_display_name="Family Branch"`, `cascade_preset="Referential"`, `menu_behavior="UseLabel"`, `menu_label="Family Events"`). *(Mỗi Account đại diện 1 Chi / Họ: Họ Lê — Nội, Họ Nguyễn — Ngoại).*
  2. `create_1n`: `pll_family_event` → `pll_event_expense` (`lookup_display_name="Family Event"`, `cascade_preset="Parental"`, `menu_behavior="UseLabel"`, `menu_label="Expenses"`).
  3. `create_nn`: `pll_family_event` ↔ `contact` *(Khách mời / Con cháu tham dự)*.
  4. `update` quan hệ `account → pll_family_event` đổi `cascade_assign`.
- **Negative `[Isolated]`:** `referenced_entity="invalid_table"` → `[Error]`.
- **Readback / Assert:** `inspect_metadata(detail_level="full")` hiển thị đủ 1:N, N:N, cascade và menu label.

### `S1-09` · `manage_schema(resource="column")` — Rollup (`pll_total_spent`) & `check_rollup_limits`
- **Mini App:**
  - Gọi `check_rollup_limits` trên `pll_family_event`.
  - Tạo cột **Rollup** `pll_family_event.pll_total_spent` (`money`, SUM `pll_event_expense.pll_amount` qua quan hệ `Family Event → Event Expense` ở `S1-08`, display `"Total Spent"`).
- **Negative `[Isolated]`:** `rollup_definition` thiếu source entity → `[Error]`.
- **Readback / Assert:** `check_rollup_limits` tăng thêm 1; cột rollup đọc được ở `detail_level="full"`.

### `S1-10` · `manage_schema(resource="column")` — Power Fx Formula (`pll_event_summary`) & `inspect_prompt`
> **Lưu ý kiến trúc Lịch Âm / Dương:** Power Fx Formula Column trên Dataverse (`SourceType = 3`) **không hỗ trợ** chuyển đổi trực tiếp Dương lịch ↔ Âm lịch Việt Nam (thiếu hàm lượng giác `Sin`/`Cos`, vòng lặp và bảng sóc UTC+7). Do đó:
> - **Power Fx Formula** đảm nhận hiển thị tóm tắt `pll_event_summary` (và có thể tính khoảng cách ngày `DateDiff` với `pll_next_solar_date`).
> - **Chuyển đổi Dương lịch ↔ Âm lịch (UTC+7)** được thực hiện ở tầng **C# Plugin** (`Pll.LiveMcpTest.slnx`, PreOperation trên `pll_family_event`) và **Custom API** `pll_convert_lunar_solar` (Suite 4).
- **Mini App:**
  - `validate_formula` cho `Concatenate(pll_code, " | ", If(pll_is_lunar, Text(pll_event_day) & "/" & Text(pll_event_month) & " ÂL", Text(pll_event_day) & "/" & Text(pll_event_month) & " DL"))` (hoặc kiểm tra thêm `pll_budget - pll_total_spent` — nếu Dataverse giới hạn formula trừ cột rollup thì ghi rõ `EXPECTED_LIMIT`).
  - `create` cột Power Fx Formula `pll_family_event.pll_event_summary` (String, display `"Event Summary"`).
  - `inspect_prompt` trên `pll_family_event`.
- **Negative `[Isolated]`:** `validate_formula` với kiểu bị chặn `[B]` hoặc cú pháp lỗi → `[Error]` (0 write).
- **Readback / Assert:** `detail_level="full"` hiển thị `formulaText` / `sourceType="PowerFx"`.

### `S1-11` · `manage_schema(resource="attribute_map")` — Kế thừa Notes từ `Family Event → Event Expense`
- **Mini App:** `list` theo `pll_family_event` → `pll_event_expense` → `create` ánh xạ `pll_family_event.pll_notes` → `pll_event_expense.pll_notes` → `detail`. *(Giữ lại map này cho Mini App!)*
- **Negative `[Isolated]`:** `create` trùng cặp source/target → `[Error]`.

### `S1-12` · `manage_schema(resource="key")` — Alternate Keys cho `bulk upsert`
- **Mini App:** tạo Alternate Key trên `pll_family_event.pll_external_id` và `pll_event_expense.pll_external_ref` (`lcid=1033`, `wait_for_index=true`) → `list` → `detail`.
- **Negative `[Isolated]`:** `key_attributes=["nonexistent_col"]` → `[Error]`.
- **Readback / Assert:** key hiển thị trong `detail` với trạng thái index (`Active` hoặc `Pending`).

### `S1-13` · `manage_admin(resource="publish")`
- **Mini App:** `publish(target="pll_family_event,pll_event_expense,account")`.
- **Readback / Assert:** hết `pendingPublish` trên cả 2 bảng.
