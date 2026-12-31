# DynamicsCrm.DevKit MCP — End-to-End Live Test Report (Mini App)

> **Template nguồn (Folder đọc):** `suites/LiveTestReport.md`  
> **Bản kết quả thực tế (Folder result):** `results/<RUN_ID>/LiveTestReport.md`

- **Mini App:** `VN Family Calendar — Sinh Nhật & Ngày Giỗ` (Solution `live_mcp_test`, Publisher `PhuocLe`, Prefix `pll_`)
- **Run ID (`HHmmss`):** *(ví dụ `171500`)*
- **Generated / Updated:** *(YYYY-MM-DD HH:mm:ss)*
- **Environments:** `live-test` *(Fresh Sandbox Live, `DEVKIT_BYPASS_ELICITATION=true` or `DEVKIT_BYPASS_UNSUPPORTED_ELICITATION=true`)*, `dry-test` *(Dry-Run)*
- **Target Org URL:** *(điền sau `S0-01`)*
- **Dataverse Version:** *(điền sau `S0-01`)*
- **DevKit CLI Version:** *(điền kết quả `devkit --version`)*
- **Model-Driven App URL (để anh Phước mở duyệt xem):** *(điền sau `S2-07`)*

---

## Tổng quan 9 Suites

*(Khi copy template này sang `results/<RUN_ID>/LiveTestReport.md`, cập nhật đường dẫn suite sang `../../suites/suite-*.md` và đường dẫn capture sang `00.preflight.md` … `08.live-write-verification.md`.)*

| # | Suite (Folder đọc) | PASS | FAIL | EXPECTED_LIMIT | Total | Calls | Est. Tokens (In/Out) | Max Call (tok) | Bloat (>6k) | Time (s) | Capture (Folder result) |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|
| 00 | **[Pre-flight & Read-Only](suite-00-preflight-readonly.md)** | 0 | 0 | 0 | 10 | 0 | 0 / 0 | 0 | 0 | 0.0 | `00.preflight.md` *(PENDING)* |
| 01 | **[Mini App Schema & ALM](suite-01-alm-schema.md)** | 0 | 0 | 0 | 13 | 0 | 0 / 0 | 0 | 0 | 0.0 | `01.schema.md` *(PENDING)* |
| 02 | **[Mini App UI & Commanding](suite-02-ui-commanding.md)** | 0 | 0 | 0 | 11 | 0 | 0 / 0 | 0 | 0 | 0.0 | `02.ui-commanding.md` *(PENDING)* |
| 03 | **[Mini App Data, Bulk & Sharing](suite-03-data-bulk-sharing.md)** | 0 | 0 | 0 | 12 | 0 | 0 / 0 | 0 | 0 | 0.0 | `03.data-sharing.md` *(PENDING)* |
| 04 | **[Mini App Logic & Automation](suite-04-logic-automation.md)** | 0 | 0 | 0 | 9 | 0 | 0 / 0 | 0 | 0 | 0.0 | `04.logic.md` *(PENDING)* |
| 05 | **[Admin, Security & Diagnostics](suite-05-admin-security-diagnostics.md)** | 0 | 0 | 0 | 15 | 0 | 0 / 0 | 0 | 0 | 0.0 | `05.admin.md` *(PENDING)* |
| 06 | **[Assets, Export & Cleanup](suite-06-assets-upgrade-cleanup.md)** | 0 | 0 | 0 | 10 | 0 | 0 / 0 | 0 | 0 | 0.0 | `06.assets-cleanup.md` *(PENDING)* |
| 07 | **[Remaining Coverage](suite-07-remaining-coverage.md)** | 0 | 0 | 0 | — | 0 | 0 / 0 | 0 | 0 | 0.0 | `07.remaining-coverage.md` *(PENDING)* |
| 08 | **[Live Write Verification](suite-08-live-write-verification.md)** | 0 | 0 | 0 | — | 0 | 0 / 0 | 0 | 0 | 0.0 | `08.live-write-verification.md` *(PENDING)* |
| **ALL** | **TOTAL** | **0** | **0** | **0** | **80+** | **0** | **0 / 0** | **0** | **0** | **0.0** | `token-summary.txt` |

> **Ngưỡng Token / 1 MCP Call** *(chạy `.\suites\Measure-LiveTestTokens.ps1 -RunId "<RUN_ID>"`)*:
> 🟢 **OK:** `< 2,000` tok (`< 8 KB`) · 🟡 **WATCH:** `2,000 – 6,000` tok (`8–24 KB`) · 🔴 **BLOAT:** `>= 6,000` tok (`>= 24 KB`).

---

## 8 Mốc Xác Minh Trọng Điểm (End-to-End Checkpoints)

| Checkpoint | Case ID | Trạng thái | Ghi chú kết quả live |
|---|---|---|---|
| FetchXML `continuation_token` phân trang 2+ trang | `S0-07` | PENDING | |
| `GetAutoNumberSeed` đọc đúng seed `1000` của `pll_family_event.pll_code` | `S1-05` | PENDING | |
| Khởi tạo `Pll.LiveMcpTest.slnx` + project WebResource (`devkit.js` + `UiAddLoaded`) bằng DevKit CLI (không viết JS rời) | `S2-01` | PENDING | |
| Rollup `pll_total_spent` + Power Fx Formula `pll_event_summary` tính đúng từ 5 sự kiện (Sinh nhật DL / Giỗ ÂL) & 10 khoản chi | `S3-02` | PENDING | |
| `set_share` thu hẹp quyền trực tiếp (`ModifyAccessRequest`) | `S3-04` | PENDING | |
| **`DEVKIT-RUNS-001` chốt live `flowrun` vs `flowsession` trên Cloud Flow thật** | `S4-06` | PENDING | |
| **`field_security` delete + undo giữ nguyên `canReadUnmasked=3`** (`pll_family_event.pll_private_note`) | `S5-04` | PENDING | |
| Anh Phước mở Model-Driven App `VN Family Calendar` kiểm tra thực tế (trước 6B Teardown) | `S6-06` | PENDING | |

---

## Danh sách Bug phát hiện & Trạng thái Fix

| # | Case ID | Tool / Resource | Mô tả lỗi | Commit Fix | Re-test PASS? |
|---|---|---|---|---|---|
| — | — | — | *(chưa có)* | | |

