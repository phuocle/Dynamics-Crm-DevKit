# Suite 2 — Mini App UI & Commanding (11 cases)

> **Folder đọc:** `suites/suite-02-ui-commanding.md`  
> **Folder lưu kết quả:** `results/<RUN_ID>/02.ui-commanding.md`  
> **Mục tiêu End-to-End:** Dựng giao diện hoàn chỉnh cho Model-Driven App **`DevKit Project Tracker`** (Forms có Subgrid Expenses + JS script, Views, Chart, Dashboard, App + SiteMap, Ribbon/Command, Theme, Offline) — giữ nguyên app sống cho anh Phước mở trình duyệt xem ở Suite 6A; mọi test phá hủy chạy trên đối tượng `[Isolated]`.

---

### `S2-01` · `manage_assets(resource="webresource")` + `manage_ui(resource="form")` — Form `Project` & `Expense` + Subgrid + Event
- **Mini App:**
  1. Tạo JS Web Resource `dkt_/scripts/project_form_<RUN_ID>.js` (`solution_name="DevKitMiniApp_<RUN_ID>"`, chứa hàm `onLoad` / `onBudgetChange` đơn giản) → `publish`.
  2. Trên Main Form `dkt_project_<RUN_ID>`: thêm các tab/section `General` (`dkt_code`, `dkt_name`, `dkt_status`, `dkt_isvip`, Lookup Customer), `Financials` (`dkt_budget`, `dkt_totalspent`, cột Formula, **Subgrid Expenses**), `Files & Security` (`dkt_charter`, `dkt_secretcode`, `dkt_notes`). Gắn `manage_event` (`onLoad`) → `update` handler.
  3. Trên Main Form `dkt_expense_<RUN_ID>`: thêm `dkt_expcode`, `dkt_name`, Lookup Project, `dkt_amount`, `dkt_category`, `dkt_justification`, `dkt_notes`.
- **Negative `[Isolated]`:** thử thao tác cấu trúc Footer (giới hạn `L268.1`) → giữ nguyên giới hạn, không tạo thao tác giả.
- **Readback / Assert:** `detail(include_formxml=true)` thấy đủ field, Subgrid và event handler.

### `S2-02` · `manage_ui(resource="form")` — Copy, State, Roles, Order, Delete & Undo `[Isolated]`
- **Isolated:** `copy` Main Form `dkt_project_<RUN_ID>` thành `dkt_tmp_form` → `set_order` → `set_state(inactive → active)` → `get_roles` / `set_roles(is_fallback=true)` → `delete` → `undo(backup_path=...)` → `delete` lại cho sạch *(Main Form chính của Mini App không bị ảnh hưởng)*.
- **Negative `[Isolated]`:** `delete` trên `env="dry-test"` → `not_executed` (0 write).

### `S2-03` · `manage_ui(resource="dialog")` `[Isolated]`
- **Isolated:** `list(max_records=10)` → `create` global dialog `dkt_tmp_dialog_<RUN_ID>` → `detail(include_spec=true)` → `copy` → `delete` cả 2.
- **Negative `[Isolated]`:** `set_state` trên dialog và tạo entity-bound dialog → bị từ chối rõ ràng đúng nhánh `[B]` (0 write).

### `S2-04` · `manage_ui(resource="view")` — System Views của Mini App + Personal View `[Isolated]`
- **Mini App:** tạo System View **`Active Projects`** (`query_type=0`, cột `dkt_code`, `dkt_name`, `dkt_status`, `dkt_budget`, `dkt_totalspent`, `dkt_isvip`) và **`Over-Budget Projects`** trên `dkt_project_<RUN_ID>` → `update(cell_updates_json=...)`. *(Giữ lại cho App!)*
- **Isolated:** tạo Personal View `dkt_tmp_my_projects` (`is_personal_view=true`) → `set_state` → `list_shares` → `share_batch` (nếu có user/team thứ 2) → `delete`.
- **Negative `[Isolated]`:** tạo system view loại không hỗ trợ hoặc bind control vượt giới hạn trên Personal View → trả lỗi đúng đặc tả `[P]`.

### `S2-05` · `manage_ui(resource="chart")` — System Chart `Budget by Status` + Personal Chart `[Isolated]`
- **Mini App:** tạo System Chart **`Budget by Status`** trên `dkt_project_<RUN_ID>` (`chart_type="Column"`, `group_by_column="dkt_status"`, `aggregate_column="dkt_budget"`, `aggregate_type="sum"`). *(Giữ lại cho Dashboard!)*
- **Isolated:** tạo Personal Chart (`scope="personal"`, truyền raw `datadescription`) → `detail` → `delete`.
- **Negative `[Isolated]`:** `datadescription` XML hỏng → `[Error]` validation.

### `S2-06` · `manage_ui(resource="dashboard")` — `Project Executive Overview` + Personal Dashboard `[Isolated]`
- **Mini App:** tạo System Dashboard **`Project Executive Overview`** hiển thị View `Active Projects` + Chart `Budget by Status` → `get_roles` → `set_roles`. *(Giữ lại cho App!)*
- **Isolated:** tạo Personal Dashboard (`scope="personal"`) → `delete`.
- **Negative `[Isolated]`:** thử tạo Power BI Embedded type bị chặn (`type=103`) → `[Error]`.

### `S2-07` · `manage_ui(resource="app")` & `sitemap` — Model-Driven App **`DevKit Project Tracker`**
- **Mini App:**
  1. `app` `create` `dkt_tracker_<RUN_ID>` (`display_name="DevKit Project Tracker"`, `solution_name="DevKitMiniApp_<RUN_ID>"`).
  2. `add_components` thêm `dkt_project_<RUN_ID>`, `dkt_expense_<RUN_ID>`, `account`, `contact`, Dashboard `Project Executive Overview`.
  3. `update_navigation` tạo SiteMap 2 Group: **Projects & Expenses** (Dashboard + `dkt_project_<RUN_ID>` + `dkt_expense_<RUN_ID>`, kèm `<Privilege>`) và **Customers** (`account`, `contact`) → `navigation_list` → `validate` → `publish`.
  4. Ghi URL mở Model-Driven App vào `results/<RUN_ID>/LiveTestReport.md`!
  5. `sitemap` `list` → `detail(include_xml=true)`.
- **Negative `[Isolated]`:** `add_components` truyền Web Resource (nhánh `[B]`) → bị chặn (0 write); sửa default org sitemap thiếu `confirm_default_sitemap=true` → bị chặn.

### `S2-08` · `manage_ui(resource="offline_profile")`
- **Mini App / Isolated:** `create` `dkt_offline_<RUN_ID>` → `add_entity(dkt_project_<RUN_ID>)` → `update_item_filter(criteria="all_records")` → `update_profile` → `remove_entity` → `delete`.
- **Negative `[Isolated]`:** `criteria` không hợp lệ → `[Error]`.

### `S2-09` · `manage_ui(resource="theme")`
- **Mini App / Isolated:** `list` → `create_classic` `dkt_theme_<RUN_ID>` (màu brand `#10598d`) → `detail` → `get_modern` → `delete` `dkt_theme_<RUN_ID>` *(không publish đè theme mặc định org)*.

### `S2-10` · `manage_commanding(resource="ribbon")`
- **Mini App / Isolated:** `detail` ribbon của `dkt_project_<RUN_ID>` → `update(operations=[...])` thêm nút `Open Docs` (`<Url>` action + `PageRule`/`EntityPropertyRule`) → `detail` xác nhận XML → giữ nút hoặc test `uncustomise_button` trên 1 nút phụ `dkt_tmp_btn` → `publish`.
- **Negative `[Isolated]`:** operation sai schema → `[Error]` trước khi gửi.

### `S2-11` · `manage_commanding(resource="command")`
- **Mini App:** `list` trên `dkt_tracker_<RUN_ID>` → `create` Modern Command button **`Recalculate Summary`** (`location="main_grid"`, `onclick_type="javascript"` hoặc `"none"`) → `detail` → `update` → giữ hoặc dọn nút phụ `[Isolated]`.
- **Negative `[Isolated]`:** `onclick_type="formula"` thiếu biểu thức/ràng buộc giới hạn `[P]` → báo rõ.

