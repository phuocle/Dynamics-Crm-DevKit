# Suite 2 — Mini App UI & Commanding (11 cases)

> **Folder đọc:** `suites/suite-02-ui-commanding.md`  
> **Folder lưu kết quả:** `results/<RUN_ID>/02.ui-commanding.md`  
> **Mục tiêu End-to-End:** Dựng giao diện hoàn chỉnh cho Model-Driven App **`VN Family Calendar`** (Forms đúng chuẩn `AGENTS.md` có Header 4 trường readonly, tab `Administrator`, Subgrid `Event Expenses`, JS script tự ẩn/hiện `pll_is_leap_month` theo Âm/Dương lịch, Views công khai, Chart, Dashboard, App + SiteMap, Ribbon/Command, Theme, Offline) — giữ nguyên app sống cho anh Phước mở trình duyệt xem ở Suite 6A; mọi test phá hủy chạy trên đối tượng `[Isolated]`.

---

### `S2-01` · DevKit CLI (`Pll.LiveMcpTest.slnx`) + `manage_assets(resource="webresource")` + `manage_ui(resource="form")` — Form `Family Event` & `Event Expense` + Subgrid + Event
- **BẮT BUỘC — KHÔNG đi đường tắt viết file JS rời hoặc chỉ upload 1 file thiếu dependencies:**
  1. Kiểm tra `devkit --help` / `devkit new-project --help` / `devkit new-item --help`, khởi tạo VS 2026 Solution **`Pll.LiveMcpTest.slnx`**, project **Shared** (`Pll.LiveMcpTest.Shared`, sinh `DynamicsCrm.DevKit.Cli.json`) và project **WebResource** (`Pll.LiveMcpTest.WebResource`) ngay trong workspace `LiveMcpTest`.
  2. Dùng `devkit new-item --type JsForm --entity pll_family_event --project Pll.LiveMcpTest.WebResource --plain` sinh đủ 3 file (`pll_family_event.js`, `pll_family_event.form.js`, `pll_family_event.d.ts`) kèm `lib/devkit.js`. Viết code trong `entities/pll_family_event.js` đúng chuẩn `AGENTS.md` §5 (`formFamily_Event`, `LiveMcpTest.FormFamily_Event`, `form.UiAddLoaded(UiAddLoaded)`, `form.Body.pll_is_lunar.AddOnChange(...)` ẩn/hiện `pll_is_leap_month`).
  3. Cấu hình **`DynamicsCrm.DevKit.Cli.json`** (`webresources` profile `DEBUG`: `solution: "live_mcp_test"`, `dependencies`: `pll_/entities/[entity].js` → `pll_/entities/[entity].form.js` → `pll_/lib/devkit.js`) rồi chạy **`devkit webresource --json "..\DynamicsCrm.DevKit.Cli.json" --profile "DEBUG"`** (từ thư mục `Pll.LiveMcpTest.WebResource`) để deploy trọn bộ web resource **kèm `dependencyxml`** lên Dataverse! *(Tuyệt đối không viết file `.js` rời vào `results/` và không upload đơn lẻ 1 file thiếu chuỗi dependency `pll_family_event.js` → `pll_family_event.form.js` → `devkit.js`.)*
  4. Dùng `manage_assets(resource="webresource", action="detail")` kiểm tra lại web resource đã lên Dataverse và có đủ dependencies; trên Form `Family Event` chỉ cần gắn `onload` → `formFamily_Event.OnLoad` trên `pll_/entities/pll_family_event.js` (Dataverse tự nạp chuỗi dependency).
- **Mini App:**
  1. Trên Main Form `Family Event` (`pll_family_event`):
     - **Header** (4 trường readonly, flyout off): `pll_code`, `ownerid`, `pll_name`, `statuscode`.
     - **Tab `General`**: `pll_code`, `pll_name`, `pll_event_type`, `pll_is_lunar`, `pll_event_day`, `pll_event_month`, `pll_is_leap_month`, `pll_origin_year`, `pll_lunar_date_text`, `pll_next_solar_date`, `pll_event_summary`, Lookup `Family Branch` (`account`).
     - **Tab `Budget & Expenses`**: `pll_budget`, `pll_total_spent`, **Subgrid `Event Expenses`**.
     - **Tab `Files & Notes`**: `pll_memorial_photo`, `pll_private_note`, `pll_notes`.
     - **Tab cuối `Administrator`** (2 cột readonly theo `AGENTS.md`): Trái `createdon`, `createdby`, `modifiedon`, `modifiedby`, `statecode`, `statuscode`; Phải `pll_name`, `pll_debug_context`, `ownerid`.
     - Gắn `manage_event` (`onLoad`) trỏ đúng web resource vừa tạo từ project `Pll.LiveMcpTest.slnx` → `update` handler.
  2. Trên Main Form `Event Expense` (`pll_event_expense`): Header 4 trường (`pll_code`, `ownerid`, `pll_name`, `statuscode`), Tab `General` (`pll_code`, `pll_name`, Lookup `Family Event`, `pll_amount`, `pll_category`, `pll_justification`, `pll_notes`), Tab cuối `Administrator` (readonly).
- **Negative `[Isolated]`:** thử thao tác cấu trúc Footer (giới hạn `L268.1`) → giữ nguyên giới hạn, không tạo thao tác giả.
- **Readback / Assert:** xác nhận `Pll.LiveMcpTest.slnx` + project WebResource + file JS nguồn tồn tại trong workspace; `detail(include_formxml=true)` thấy đủ field, Subgrid và event handler.

### `S2-02` · `manage_ui(resource="form")` — Copy, State, Roles, Order, Delete & Undo `[Isolated]`
- **Isolated:** `copy` Main Form `pll_family_event` thành `pll_tmp_form_<RUN_ID>` → `set_order` → `set_state(inactive → active)` → `get_roles` / `set_roles(is_fallback=true)` → `delete` → `undo(backup_path=...)` → `delete` lại cho sạch *(Main Form chính của Mini App không bị ảnh hưởng)*.
- **Negative `[Isolated]`:** `delete` trên `env="dry-test"` → `not_executed` (0 write).

### `S2-03` · `manage_ui(resource="dialog")` `[Isolated]`
- **Isolated:** `list(max_records=10)` → `create` global dialog `pll_tmp_dialog_<RUN_ID>` → `detail(include_spec=true)` → `copy` → `delete` cả 2.
- **Negative `[Isolated]`:** `set_state` trên dialog và tạo entity-bound dialog → bị từ chối rõ ràng đúng nhánh `[B]` (0 write).

### `S2-04` · `manage_ui(resource="view")` — System Views của Mini App + Personal View `[Isolated]`
- **Mini App:** tạo/cập nhật System Views trên `pll_family_event`:
  - **`Active Family Events`** (`query_type=0`, cột `pll_code`, `pll_name`, `pll_event_type`, `pll_is_lunar`, `pll_event_summary`, `pll_next_solar_date`, `pll_budget`, `pll_total_spent`).
  - **`Upcoming Lunar Death Anniversaries`** (lọc `pll_is_lunar = true`, sắp xếp theo `pll_next_solar_date`) → `update(cell_updates_json=...)`. *(Giữ lại cho App!)*
- **Isolated:** tạo Personal View `pll_tmp_my_events_<RUN_ID>` (`is_personal_view=true`) → `set_state` → `list_shares` → `share_batch` (nếu có user/team thứ 2) → `delete`.
- **Negative `[Isolated]`:** tạo system view loại không hỗ trợ hoặc bind control vượt giới hạn trên Personal View → trả lỗi đúng đặc tả `[P]`.

### `S2-05` · `manage_ui(resource="chart")` — System Chart `Budget by Event Type` + Personal Chart `[Isolated]`
- **Mini App:** tạo System Chart **`Budget by Event Type`** trên `pll_family_event` (`chart_type="Column"`, `group_by_column="pll_event_type"`, `aggregate_column="pll_budget"`, `aggregate_type="sum"`). *(Giữ lại cho Dashboard!)*
- **Isolated:** tạo Personal Chart (`scope="personal"`, truyền raw `datadescription`) → `detail` → `delete`.
- **Negative `[Isolated]`:** `datadescription` XML hỏng → `[Error]` validation.

### `S2-06` · `manage_ui(resource="dashboard")` — `VN Family Calendar Overview` + Personal Dashboard `[Isolated]`
- **Mini App:** tạo System Dashboard **`VN Family Calendar Overview`** hiển thị View `Active Family Events` + Chart `Budget by Event Type` → `get_roles` → `set_roles`. *(Giữ lại cho App!)*
- **Isolated:** tạo Personal Dashboard (`scope="personal"`) → `delete`.
- **Negative `[Isolated]`:** thử tạo Power BI Embedded type bị chặn (`type=103`) → `[Error]`.

### `S2-07` · `manage_ui(resource="app")` & `sitemap` — Model-Driven App **`VN Family Calendar`**
- **Mini App:**
  1. `app` `create` `pll_vn_family_calendar` (`display_name="VN Family Calendar"`, `solution_name="live_mcp_test"`).
  2. `add_components` thêm `pll_family_event`, `pll_event_expense`, `account`, `contact`, Dashboard `VN Family Calendar Overview` *(chỉ chọn các public views, không lộ view nội bộ `Subgrid*`/`Chart*`/`Dashboard*`)*.
  3. `update_navigation` tạo SiteMap 2 Group: **Lịch Gia Đình (Sinh Nhật & Giỗ)** (Dashboard + `pll_family_event` + `pll_event_expense`, kèm `<Privilege>`) và **Gia Phả & Thành Viên** (`account` — Chi/Họ, `contact` — Con cháu/Khách mời) → `navigation_list` → `validate` → `publish`.
  4. Ghi URL mở Model-Driven App vào `results/<RUN_ID>/LiveTestReport.md`!
  5. `sitemap` `list` → `detail(include_xml=true)`.
- **Negative `[Isolated]`:** `add_components` truyền Web Resource (nhánh `[B]`) → bị chặn (0 write); sửa default org sitemap thiếu `confirm_default_sitemap=true` → bị chặn.

### `S2-08` · `manage_ui(resource="offline_profile")`
- **Mini App / Isolated:** `create` `pll_offline_<RUN_ID>` → `add_entity(pll_family_event)` → `update_item_filter(criteria="all_records")` → `update_profile` → `remove_entity` → `delete`.
- **Negative `[Isolated]`:** `criteria` không hợp lệ → `[Error]`.

### `S2-09` · `manage_ui(resource="theme")`
- **Mini App / Isolated:** `list` → `create_classic` `pll_theme_<RUN_ID>` (màu brand `#8b1e3f`) → `detail` → `get_modern` → `delete` `pll_theme_<RUN_ID>` *(không publish đè theme mặc định org)*.

### `S2-10` · `manage_commanding(resource="ribbon")`
- **Mini App / Isolated:** `detail` ribbon của `pll_family_event` → `update(operations=[...])` thêm nút `Xem Lịch Vạn Niên` (`<Url>` action + `PageRule`/`EntityPropertyRule`) → `detail` xác nhận XML → giữ nút hoặc test `uncustomise_button` trên 1 nút phụ `pll_tmp_btn` → `publish`.
- **Negative `[Isolated]`:** operation sai schema → `[Error]` trước khi gửi.

### `S2-11` · `manage_commanding(resource="command")`
- **Mini App:** `list` trên `pll_vn_family_calendar` → `create` Modern Command button **`Quy Đổi Âm / Dương`** (`location="main_grid"`, `onclick_type="javascript"` hoặc `"none"`) → `detail` → `update` → giữ hoặc dọn nút phụ `[Isolated]`.
- **Negative `[Isolated]`:** `onclick_type="formula"` thiếu biểu thức/ràng buộc giới hạn `[P]` → báo rõ.
