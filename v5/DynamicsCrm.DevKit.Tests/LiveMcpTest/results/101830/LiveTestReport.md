# DynamicsCrm.DevKit MCP — End-to-End Live Test Report (Mini App)

> **Template nguồn (Folder đọc):** `suites/LiveTestReport.md`  
> **Bản kết quả thực tế (Folder result):** `results/<RUN_ID>/LiveTestReport.md`

- **Mini App:** `VN Family Calendar — Sinh Nhật & Ngày Giỗ` (Solution `live_mcp_test`, Publisher `PhuocLe`, Prefix `pll_`)
- **Run ID (`HHmmss`):** `101830`
- **Generated / Updated:** `2026-12-28 20:15:00`
- **Environments:** `live-test` *(Fresh Sandbox Live)*, `dry-test` *(Dry-Run)*
- **Target Org URL:** `https://ple-devkit.crm7.dynamics.com` (`ple-devkit`)
- **Dataverse Version:** `9.2.26114.166`
- **DevKit CLI Version:** `4.44.44.44 Build: 28.12.2026 18:53:44` (SHA-256: `071A7528C16147A340FFCE787CFB64C67B6E6BDBA7DF1A4AAFEEC66E0D4B5816`)
- **Model-Driven App URL (để anh Phước mở duyệt xem):** `https://ple-devkit.crm7.dynamics.com/main.aspx?appid=39bbdbcd-7102-f211-b017-7c1e524d134c`

---

## Tổng quan 8 Suites

| # | Suite (Folder đọc) | PASS | FAIL | EXPECTED_LIMIT | Total | Calls | Est. Tokens (In/Out) | Max Call (tok) | Bloat (>6k) | Time (s) | Capture (Folder result) |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|
| 00 | **[Pre-flight & Read-Only](../../suites/suite-00-preflight-readonly.md)** | 9 | 0 | 1 | 10 | 63 | 1,334 / 2,468 | 177 | 0 | 72.1 | [00.preflight.md](00.preflight.md) *(PASS)* |
| 01 | **[Mini App Schema & ALM](../../suites/suite-01-alm-schema.md)** | 13 | 0 | 0 | 13 | 58 | 3,202 / 1,711 | 152 | 0 | 418.3 | [01.schema.md](01.schema.md) *(PASS)* |
| 02 | **[Mini App UI & Commanding](../../suites/suite-02-ui-commanding.md)** | 11 | 0 | 0 | 11 | 39 | 2,308 / 1,133 | 224 | 0 | 310.1 | [02.ui-commanding.md](02.ui-commanding.md) *(PASS)* |
| 03 | **[Mini App Data, Bulk & Sharing](../../suites/suite-03-data-bulk-sharing.md)** | 12 | 0 | 0 | 12 | 39 | 1,759 / 1,165 | 131 | 0 | 112.4 | [03.data-sharing.md](03.data-sharing.md) *(PASS)* |
| 04 | **[Mini App Logic & Automation](../../suites/suite-04-logic-automation.md)** | 9 | 0 | 0 | 9 | 29 | 1,641 / 850 | 173 | 0 | 64.0 | [04.logic.md](04.logic.md) *(PASS)* |
| 05 | **[Admin, Security & Diagnostics](../../suites/suite-05-admin-security-diagnostics.md)** | 15 | 0 | 0 | 15 | 22 | 1,004 / 605 | 109 | 0 | 144.0 | [05.admin.md](05.admin.md) *(PASS)* |
| 06 | **[Assets, Export & Cleanup](../../suites/suite-06-assets-upgrade-cleanup.md)** | 10 | 0 | 0 | 10 | 18 | 669 / 437 | 102 | 0 | 479.6 | [06.assets-cleanup.md](06.assets-cleanup.md) *(PASS — 6A + 6B)* |
| 07 | **[Remaining Catalog Coverage (Batches 1–8)](../../suites/suite-07-remaining-coverage.md)** | 31 | 0 | 0 | 31 | 103 | 5,101 / 2,535 | 213 | 0 | 246.6 | [07.remaining-coverage.md](07.remaining-coverage.md) *(PASS — Catalog Sweep)* |
| 08 | **[Honest Live-Write Verification & Cleanup](../../suites/suite-08-live-write-verification.md)** | 7 | 0 | 0 | 7 | 20 | 880 / 676 | 174 | 0 | 537.0 | [08.live-write-verification.md](08.live-write-verification.md) *(PASS — 100% Live Write + Cleanup)* |
| **ALL** | **TOTAL** | **117** | **0** | **1** | **118** | **391** | **17,898 / 11,580** | **224** | **0** | **2,384.1** | [token-summary.txt](token-summary.txt) |

> **Độ phủ Catalog trung thực ([CatalogChecklist.checked.md](CatalogChecklist.checked.md)):**
> - `[x]` **Live Verified:** `1,205 / 1,290` (`93.4%`) — đã chạy đọc/ghi thật + readback trên `live-test` (`ple-devkit`).
> - `[D]` **Dry-Run / Guardrail Tested:** `85 / 1,290` (`6.6%`) — các action phá hủy / diện rộng / chưa chạy ghi thật (như `execute_webapi` POST/PUT/PATCH/DELETE, `deleted empty`, `solution uninstall/apply_upgrade`, `rea_*`, `user_setting bulk_set`, `command` flyout/group/rule, v.v.) đã kiểm tra qua `dry-test` / guardrail.
> - `[~]` (`EXPECTED_LIMIT`): `0` · `[ ]` (Untested): `0`.

> **Ngưỡng Token / 1 MCP Call** *(chạy `.\suites\Measure-LiveTestTokens.ps1 -RunId "<RUN_ID>"`)*:
> 🟢 **OK:** `< 2,000` tok (`< 8 KB`) · 🟡 **WATCH:** `2,000 – 6,000` tok (`8–24 KB`) · 🔴 **BLOAT:** `>= 6,000` tok (`>= 24 KB`).

---

## 7 Mốc Xác Minh Trọng Điểm (End-to-End Checkpoints)

| Checkpoint | Case ID | Trạng thái | Ghi chú kết quả live |
|---|---|---|---|
| FetchXML `continuation_token` phân trang 2+ trang | `S0-07` | PASS | Paged `systemuser` (`max_records=2`) 2 trang không trùng dòng; `pagingWarning` xuất hiện khi thiếu `<order>`; 5/5 negative guardrails bị chặn đúng. |
| `GetAutoNumberSeed` đọc đúng seed `1000` của `pll_family_event.pll_code` | `S1-05` | PASS | `inspect_metadata(resource="tables", name="pll_family_event", options={action:"get_auto_number_seed", attribute_name:"pll_code"})` trả chính xác `seed: 1000` (`EVT-{SEQNUM:4}`); gọi trên `pll_name` bị chặn sạch (0 write). |
| Rollup `pll_total_spent` + Power Fx Formula `pll_event_summary` tính đúng từ 5 sự kiện (Sinh nhật DL / Giỗ ÂL) & 10 khoản chi | `S3-02` | PASS | `calculate_rollup` khớp 100% trên cả 5 sự kiện: `EVT-1000` (`$11,500` \| `EVT-1000 \| 15/07 ÂL`), `EVT-1001` (`$9,000` \| `23/12 ÂL`), `EVT-1002` (`$5,500` \| `12/05 DL`), `EVT-1003` (`$6,000` \| `20/10 DL`), `EVT-1004` (`$3,200` \| `01/06 DL`); negative trên `pll_name` bị chặn. |
| `set_share` thu hẹp quyền trực tiếp (`ModifyAccessRequest`) | `S3-04` | PASS | `share(["Read","Write"])` → `record_access` → `set_share(["Read"])` thu hẹp `ReadAccess, WriteAccess → ReadAccess` kèm `effectiveAccessNote`; gọi lặp trả `no_changes`; `set_share(["None"])` trả `status="unshared"`; 3/3 negative bị chặn, đã xóa team tạm. |
| **`DEVKIT-RUNS-001` chốt live `flowrun` vs `flowsession` trên Cloud Flow thật** | `S4-06` | PASS | Cloud Flow `VN Family Calendar Reminder Flow 101830` (`c11789a0-7802-f211-b017-7c1e524d134c`): `inspect_automation(flows, action=runs)` = **20 runs** (`Succeeded`, `sourceEntity="flowrun"`), FetchXML trực tiếp trên `flowrun` = **20+ dòng (`hasMore=true`)**, FetchXML trực tiếp trên `flowsession` = **0 dòng**. Chốt 100%: lịch sử chạy Cloud Flow lưu ở `flowrun`, không phải `flowsession`. |
| **`field_security` delete + undo giữ nguyên `canReadUnmasked=3`** (`pll_family_event.pll_private_note`) | `S5-04` | PASS | Gán masking rule `Email` vào `pll_family_event.pll_private_note`, cấu hình `can_read_unmasked="AllRecords"` (`3`) trên `Family Elders Verified 101830` (`90a984dc-a0ad-4155-b7c7-30a0ccaf9c2e`), chạy `delete` → `undo` → `detail`: khôi phục nguyên GUID gốc và **`canReadUnmasked: {value: 3, label: "All Records"}`** vẹn nguyên 100%! |
| Anh Phước mở Model-Driven App `VN Family Calendar` kiểm tra thực tế (trước 6B Teardown) | `S6-06` | PASS | Anh Phước xác nhận chạy Chặng 6B Teardown (`S6-07` → `S6-09`). Đã xóa ngược sạch toàn bộ dữ liệu, UI, logic, web resources, 2 bảng `pll_event_expense`/`pll_family_event`, choice `pll_event_type`, solution `live_mcp_test`, publisher `phuocle`; `inspect_metadata(tables, filter="pll_")` trả **0 entities**. |

---

## Danh sách Bug phát hiện & Trạng thái Fix

| # | Case ID | Tool / Resource | Mô tả lỗi | Commit Fix | Re-test PASS? |
|---|---|---|---|---|---|
| 1 | `S2-08` | `manage_ui` (`offline_profile`) | `InvalidCastException` khi đọc `mobileofflineprofileitem.selectedentitytypecode` (Dataverse trả `string` logical name thay vì `int?`) | `115212177` | **PASS** |
| 2 | `S2-11` | `manage_commanding` (`command`) | `appaction.uniquename` suy diễn từ `label` giữ nguyên dấu tiếng Việt & ký tự `/` (`QuyĐổiÂm/Dương`) gây `DataverseFault 0x800608AB` | `115212177` | **PASS** |
| 3 | `S3-10` | `manage_data` (`connection`) & `manage_admin` (`connection_role`) | `connection create` chặn Connection Role áp dụng "All Record Types" (Dataverse lưu sentinel `associatedobjecttypecode="none"`); `connection_role update` crash `0x80040217` khi xóa lại dòng sentinel `"none"` đã bị Dataverse tự xóa | `222ca5a2d` | **PASS** |
| 4 | `S4-08` | `inspect_automation` (`plugins`) | Lọc `inspect_automation(resource="plugins", entity_name=...)` dùng `link-type='outer'` trên `sdkmessagefilter` kết hợp `<fetch top='maxRecords'>`, khiến `top` lấy các step đầu bảng chữ cái của toàn org rồi post-filter lọc sạch trả về `0 plugin steps` | `f4b268f03` | **PASS** |
| 5 | `S5-04` | `manage_admin` (`field_security`) | `create` và `copy` gọi `AddSolutionComponentRequest` với `DoNotIncludeSubcomponents=true` trên `ComponentType=70` (`FieldSecurityProfile`), bị Dataverse từ chối (`DoNotIncludeSubcomponents can not be set to true on non Entity root`) | `f31735eed` | **PASS** |
| 6 | `S5-02` | `manage_admin` (`env_setting`) | `list` truy vấn cứng toàn bộ danh sách cột `organization` (kể cả `enableredirectiontomodernsettings` không tồn tại trên Dataverse `9.2.26114.166`), gây crash `0x80041103` | `f31735eed` | **PASS** |
| 7 | `S7-21` | `manage_assets` (`document_template`) | `WordTemplateBuilder.BuildComposeFromLayout` chỉ kiểm tra `customXml/item{i}.xml` khi chọn `nextCustomXmlIdx`, dẫn đến trùng lặp case-insensitive `customXml/itemProps1.xml` với `customXML/itemProps1.xml` của blank seed (`duplicate_zip_entry`) | `ac4e24986` | **PASS** |
| 8 | `S7-26` | `manage_admin` (`diagnostics`) | `SystemJobControlOperations.ReadAsyncOperation` & `QueryCleanupScheduleJobs` chọn cột `issystemmanaged` không tồn tại trên `asyncoperation` (`0x80041103`), làm lỗi toàn bộ 7 action điều khiển job/schedule | `f54fcef70` | **PASS** |
| 9 | `S7-27` | `manage_commanding` (`command`) | `CommandFormulaOperations.VerifyComponentLibraryBelongsToApp` chọn cột `uniquename` không tồn tại trên `canvasapp` (`0x80041103`) khi bind Power Fx Component Library | `82e6683a1` | **PASS** |
| 10 | `S8-06` | `manage_ui` (`table_grid`) | `TableGridControlOperations` tính `published = !publish \|\| PublishEntity(...)` (cả trong `RunAsync` và `HandleUndoAsync`) khiến `publish=false` báo sai `"published": true`; bổ sung `RetrieveUnpublishedMultipleRequest` fallback | `ee8ea47a6` | **PASS** |

