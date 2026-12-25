# Phân tích So sánh `LiveMcpTest/suites` vs `TestMCP` & Khả năng Test Automation không qua MCP Pipe

- **Ngày phân tích:** `2026-12-25`
- **Nhánh gốc đối chiếu:** `v5.5` (commit `368027d`)
- **Phạm vi đối chiếu:**
  - `v5/DynamicsCrm.DevKit.Tests/LiveMcpTest/suites/` (`suite-00..06`, `CatalogChecklist.md`, `LiveTestReport.md`, `Measure-LiveTestTokens.ps1`)
  - `v5/DynamicsCrm.DevKit.Tests/TestMCP/` (`McpStdioClient.ps1`, `TestHarness.ps1`, `Suites/01..14.ps1`, `Run-LiveSuite1..3.ps1`)
  - `v5/DynamicsCrm.DevKit.Cli/Mcp/` (`McpServerHost.cs`, `McpToolInvocation.cs`, `InteractiveConfirmation.cs`, `Program.cs`)

---

## 1. Kết luận nhanh: Có test automation KHÔNG cần qua MCP pipe được không?

**CÓ — hoàn toàn khả thi cho ~90–95% toàn bộ 77 cases trong `LiveMcpTest/suites/`**, nhưng cần hiểu đúng 2 điểm then chốt:

1. **`TestMCP/` hiện tại VẪN đang đi qua MCP stdio pipe** (`McpStdioClient.ps1` spawn tiến trình `devkit mcp` và giao tiếp JSON-RPC 2.0 qua `stdin`/`stdout`). Nó chỉ bỏ lớp AI (LLM), chưa bỏ lớp MCP pipe.
2. **`devkit` CLI chưa có lệnh gọi lẻ từng MCP tool** (trong `Program.cs`, nhánh `mcp` chỉ khởi chạy stdio server). Tuy nhiên, toàn bộ 14 Router Tool (`ManageSchemaTool`, `ManageUiTool`, `ManageDataTool`, `ManageAdminTool`, ...) là các C# class bình thường trong `DynamicsCrm.DevKit.Cli` (`InvokeAsync(...)`) — hoàn toàn có thể gọi **trực tiếp in-process bằng C# (MSTest / .NET 10 Console Runner) không cần stdio pipe**, kết hợp **in-memory `McpServer` (`StreamServerTransport` trong RAM)** cho các case bắt buộc Elicitation / 2FA.

> **Khuyến nghị tối ưu (Hybrid):**
> - **Functional & Regression Automation (77 cases `LiveMcpTest`):** Chạy **C# In-Process Runner (không qua MCP stdio pipe)** → nhanh, 0 chi phí LLM, debug thẳng bằng breakpoint Visual Studio, xử lý sạch cả 1-click và 2FA Elicitation.
> - **Protocol Smoke Test (~5–10%):** Giữ 1 bộ smoke test gọn qua **MCP stdio pipe** (`initialize`, `tools/list`, `prompts/list`, `resources/read`, kiểm tra stdout sạch không rò rỉ log, 1 case elicitation `accept`/`decline`).
> - **Black-box AI UX Test (`LiveMcpTest` qua Antigravity):** Chỉ cần chạy trước mỗi release lớn để kiểm chứng LLM thật có hiểu `description` / `inputSchema` / error hints mà không cần đọc source hay không.

---

## 2. So sánh tổng quan `LiveMcpTest/suites` vs `TestMCP`

| Tiêu chí | `LiveMcpTest/suites/` | `TestMCP/` |
|---|---|---|
| **Cách chạy hiện tại** | AI Tester (Antigravity) đọc playbook Markdown & gọi `devkit mcp` | PowerShell automation (`McpStdioClient.ps1`) gọi `devkit mcp` qua **stdio JSON-RPC pipe** |
| **Chi phí LLM / Tốc độ** | Tốn token & thời gian tương tác (7 chat riêng) | 0 token LLM, chạy 14 suites hết ~25 phút |
| **Quy mô** | **7 suites / 77 cases** (`S0-01`..`S6-09`) theo kịch bản xuyên suốt Mini App (`DevKit Project & Expense Tracker`) | Track cũ: 3 scripts (**34 cases** `T01..D10`)<br>Track mới: `Suites/01..14.ps1` (**86 cases** hiện tại; lần chạy cuối `Results/*.json` ngày `2026-12-02/03` là 80/80 PASS) |
| **Độ mới của coverage** | **Cập nhật 100%** theo `McpInputSchemaEnricher.cs` mới nhất (`CatalogChecklist.md`) | **Đã cũ** (từ `2026-12-03`), thiếu hàng chục resource/action mới; `Suites/14` & `Run-LiveSuite3` vẫn gọi tên cũ `org_setting` (đã đổi thành `env_setting`) |
| **Elicitation 1-click** | Dùng client thật (Antigravity) hoặc `DEVKIT_BYPASS_ELICITATION=true` | `McpStdioClient.ps1` auto-trả `accept`/`decline`/`cancel` |
| **Elicitation 2FA (gõ tên xác nhận)** | Người dùng / AI xử lý trên UI | **Đang BUG** (`McpStdioClient.ps1:50` hardcode `"confirmed"` thay vì parse tên cần gõ → mọi 2FA delete bị `TextMismatch`, phải né bằng `execute_webapi DELETE EntityDefinitions`) |
| **Multi-env** | 2 nhóm: `live-test` + `dry-test` (`DRY_RUN=true`) | 3 nhóm: `mcp-0` (Live) + `mcp-1`, `mcp-2` (Dry-Run) |
| **Đo token & checklist** | Có `Measure-LiveTestTokens.ps1`, `CatalogChecklist.checked.md`, `LiveTestReport.md` | Chỉ xuất `Results/*.json` và capture Markdown (`TestAllMcpCall3`, cắt response >6.000 ký tự), không đo token |
| **Protocol-level test** | Không test trực tiếp `tools/list`, `prompts/list`, `prompts/get` | **Có** test `initialize`, `tools/list` (14), `prompts/list` (6), `prompts/get`, `elicitation` decline/accept |

*(Lưu ý: project `v5/DynamicsCrm.DevKit.TestMCP/` không phải live test runner cho Dataverse mà là một MCP server giả lập dùng để benchmark các AI client như Antigravity, Claude, Codex, Copilot.)*

---

## 3. Phân loại 77 cases trong `LiveMcpTest/suites/` theo mức độ tự động hóa

Rà soát toàn bộ `suite-00` → `suite-06` cho thấy:

- **0 / 77 cases** trong `suites/suite-00..06` chạy lệnh local CLI (`devkit new-project`, `devkit new-item`, `dotnet build`, `devkit deploy`, `devkit dataversetest`) — những lệnh này chỉ nằm ở quy ước trong `AGENTS.md`, còn bản thân 77 cases trong `suites/` là **100% lời gọi MCP tool + readback + negative assert** (ngoài lệnh chạy `Measure-LiveTestTokens.ps1` ở `S6-06`).

| Suite | Số case | Phạm vi chính | Điểm cần lưu ý khi tự động hóa không qua MCP pipe |
|---|---:|---|---|
| **Suite 0** (`suite-00-preflight-readonly.md`) | 10 (`S0-01`..`S0-10`) | Preflight read-only, `get_context`, `read_instruction`, `inspect_*`, `query_data` (`continuation_token`, 5 negative cases), `execute_webapi` guardrails | **100% tự động hóa trực tiếp**, 0 write, 0 elicitation |
| **Suite 1** (`suite-01-alm-schema.md`) | 13 (`S1-01`..`S1-13`) | Publisher, Solution, 2 bảng, `enable_capabilities`, AutoNumber/Seed, Columns, Choices/`reorder`/`update_state_labels`, 1:N/N:N, Rollup, Power Fx, `attribute_map`, Keys, Publish | `S1-04` (`enable_capabilities`) **bắt buộc Elicitation.Form** (không bypass được); `S1-10` có nhánh fallback nếu Dataverse hạn chế Power Fx trên Rollup |
| **Suite 2** (`suite-02-ui-commanding.md`) | 11 (`S2-01`..`S2-11`) | JS WebResource, Forms + Subgrid, Form copy/order/roles/delete/undo, Dialog, Views (System/Personal), Charts, Dashboards, App + SiteMap, Offline Profile, Theme, Ribbon, Modern Command | Nhiều bước `delete` gọi **1-click Elicitation**; payload FormXML / RibbonXML / JS trong playbook viết dạng mô tả tự nhiên → cần chuyển thành payload JSON cố định trong code test |
| **Suite 3** (`suite-03-data-bulk-sharing.md`) | 12 (`S3-01`..`S3-12`) | Record CRUD/`read_by_key`/`calculate_rollup`/`merge`/`share`/`set_share`, Bulk upsert/update/delete/`delete_job`, File delete+undo, Queue, TeamTemplate, Connection, DuplicateRule, ImportMap | `S3-06` (`bulk delete` / `delete_job`) kích hoạt **2FA Elicitation** (`confirmTableName`); `S3-03`/`S3-07`/`S3-11`/`S3-12` gọi 1-click Elicitation |
| **Suite 4** (`suite-04-logic-automation.md`) | 8 (`S4-01`..`S4-08`) | Business Rule, Classic Workflow + `workflow_log`, Classic Action, Custom API, Cloud Flow + `DEVKIT-RUNS-001` (`flowrun` vs `flowsession`), BPF, Plugins/Messages | Cần payload JSON cố định cho Business Rule DSL (`S4-01`) & Cloud Flow `clientdata` (`S4-05`); `S4-02` xóa workflow cần 1-click Elicitation |
| **Suite 5** (`suite-05-admin-security-diagnostics.md`) | 14 (`S5-01`..`S5-14`) | EnvVar batch, EnvSetting, ConnectionRef, FieldSecurity (`can_read_unmasked=3` delete/undo + batch), Team, Role, BU & User, Hierarchy, Currency, Audit, Traces/Jobs/Cleanup, RetentionPolicy, Translations | `S5-04` (`field_security delete`) & `S5-07` (`role delete` có member) kích hoạt **2FA Elicitation** (`confirmProfileName`, `confirmRoleName`); `S5-14` (`import_translation`) cần 1-click Elicitation |
| **Suite 6** (`suite-06-assets-upgrade-cleanup.md`) | 9 (`S6-01`..`S6-09`) | WebResource, Report, DocumentTemplate, ServiceEndpoint/SharePoint, Solution export/history/preflight/uninstall guards, Review Pause (`S6-06`), Teardown 6B (`S6-07`..`S6-09`) | `S6-06` là điểm dừng kiểm tra thủ công (có thể thành cờ `--teardown`); `S6-07` (`app delete`), `S6-08` (`table`/`choice delete`), `S6-09` (`solution delete`) kích hoạt **2FA Elicitation** (`confirmAppName`, `confirmTableName`, `confirmChoiceName`, `confirmSolutionName`) |

### Các điểm coverage chênh lệch giữa 2 bên
- **`LiveMcpTest` có mà `TestMCP` đang thiếu (rất lớn):** `query_data` `continuation_token` + 5 negative tests, `virtual_providers`, `get_auto_number_seed`, Rollup + `check_rollup_limits` + `calculate_rollup`, Power Fx Formula + `validate_formula` + `inspect_prompt`, `attribute_map`, `choice` `reorder`/`update_state_labels`/`update_option_descriptions`, `dialog`, `sitemap`, `set_share`, `merge`, `queue`, `team_template`, `connection_role`/`connection`, `duplicate_rule`/`duplicates`, `import`/`import_log`, `file` delete+undo, `manage_logic` authoring (`business_rule`, `workflow`, `classic_action`, `flow` + `DEVKIT-RUNS-001`, `bpf`), `env_var` batch, `env_setting`, `connection_ref` CRUD/undo, `field_security` `can_read_unmasked=3` + batch, `team`, `business_unit`/`user`, `hierarchy`, `currency`, `retention_policy`, `solution` translations & `preflight_upgrade`/`uninstall` guards, `document_template`, `service_endpoint`/`sharepoint_site`/`document_location`.
- **`TestMCP` có mà `LiveMcpTest` chưa có:** `tools/list` / `prompts/list` / `prompts/get`, test đảo chiều Elicitation `decline` → `accept`, quét 100% `docs://` & `schema://`, `query_data` export CSV/`import_json` round-trip, `PowerAppsOneGrid` bind/unbind, SSRS `.rdl` local dataset CRUD, `manage_data(demo)`, `search_index` live.

---

## 4. Phân tích kỹ thuật: 3 phương án bỏ MCP pipe (hoặc thay đổi kiến trúc test)

### Phương án A — C# In-Process Live Runner (KHÔNG qua MCP stdio pipe) ★ Khuyến nghị cho Functional Suite

**Cách hoạt động:**
- Tạo 1 project test .NET 10 (hoặc thêm vào `DynamicsCrm.DevKit.Cli.UnitTests` với `[TestCategory("Live")]` / hoặc tách project `DynamicsCrm.DevKit.Cli.LiveTests` được thêm vào `InternalsVisibleTo` trong `DynamicsCrm.DevKit.Cli.csproj`).
- Dùng trực tiếp `McpStartupConfiguration.Resolve(...)` + `McpConnectionRegistry` (đọc thẳng `.env` của `LiveMcpTest` với 2 nhóm `live-test` và `dry-test`) để khởi tạo `ConnectionBundle` cho 14 Router Tool (`new ManageSchemaTool(connections)`, `new ManageUiTool(connections)`, ...).
- Gọi trực tiếp `await tool.InvokeAsync(server, resource, action, ..., payload, env, ct)` ngay trong cùng tiến trình — **không spawn `devkit mcp`, không stdio pipe, không JSON-RPC process IPC**.

**Xử lý Elicitation (1-click & 2FA) không cần stdio pipe:**
- Trong `InteractiveConfirmation.cs:151-155, 205-241`:
  - Nếu truyền `server = null` và `DEVKIT_BYPASS_ELICITATION=true`, các lệnh `bypassWhenUnsupported: true` sẽ tự bypass.
  - **NHƯNG** các lệnh bảo mật cao (`enable_capabilities`, `solution import`, `table delete`, `user_setting` bulk >20, ...) đặt `bypassWhenUnsupported: false` nên `server = null` sẽ trả về `ConfirmationDecision.Unsupported`!
- **Giải pháp đã có sẵn pattern trong repo** (`DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageRecord/BulkRecordDeleteTests.cs:89`):
  - Khởi tạo một **`McpServer` in-memory trên `System.IO.Pipelines.Pipe` / `StreamServerTransport` trong RAM** với client capability `elicitation.form = {}` và handler tự động:
    - Với trường `boolean`: trả `true` (hoặc `false` khi test nhánh `decline`).
    - Với trường `string` (2FA): tự trích xuất giá trị mong đợi từ `prop.Title` theo mẫu `InteractiveConfirmation.cs:270` (`Type '<expectedTextValue>' to confirm`) bằng regex `Type '([^']+)' to confirm` (hoặc cho phép test truyền override).
  - Bọc mỗi lần gọi trong `InteractiveConfirmationContext.Begin()` để giữ nguyên audit trail giống `McpServerHost.AddCallToolFilter`.
- **Tái sử dụng công cụ báo cáo của `LiveMcpTest`:**
  - Logger trong C# ghi capture ra `results/<RUN_ID>/00.preflight.md`..`06.assets-cleanup.md` đúng format `### Call N — \`<tool>\` (\`isError: ...\`)` → vẫn chạy được `Measure-LiveTestTokens.ps1` và cập nhật tự động `CatalogChecklist.checked.md` + `LiveTestReport.md`.

**Ưu điểm:**
- **0 MCP stdio pipe**, **0 chi phí LLM**, chạy cực nhanh (dùng chung 1 `ServiceClient` pool trong bộ nhớ).
- Debug trực tiếp bằng breakpoint Visual Studio vào bất kỳ dòng code nào của `DynamicsCrm.DevKit.Cli`.
- Kiểm soát chính xác cả 1-click lẫn 2FA Elicitation (`accept`, `decline`, `cancel`, `TextMismatch`).

**Hạn chế (những gì KHÔNG phủ được nếu chỉ chạy in-process):**
- Không kiểm tra tiến trình thật `devkit.exe mcp` (startup args parsing trong `Program.cs`/`McpCommand.cs`, đóng gói global tool NuGet).
- Không kiểm tra lớp transport stdio JSON-RPC (lỗi `Console.WriteLine` rò rỉ ra `stdout` làm hỏng JSON-RPC, encoding UTF-8, `McpInputSchemaEnricher` trên `tools/list`, `roots/list`).
- Không kiểm tra black-box AI UX (LLM có hiểu mô tả tool/schema để tự tạo payload đúng hay không).

---

### Phương án B — Nâng cấp `TestMCP/` PowerShell (Vẫn qua MCP stdio pipe, không qua AI)

**Cách hoạt động:**
- Giữ nguyên mô hình `McpStdioClient.ps1` gọi `devkit mcp` qua stdio pipe, 0 chi phí LLM.
- Cần sửa 4 lỗi/khoảng trống đang có trong `TestMCP/`:
  1. **Sửa bug 2FA trong `McpStdioClient.ps1:45-54`:** Thay vì hardcode `$content[$prop.Name] = "confirmed"`, parse regex `Type '([^']+)' to confirm` từ `$prop.Value.title` (hoặc nhận callback/override per-call).
  2. **Sửa `StandardInputEncoding`:** Đảm bảo ghi UTF-8 không BOM cho tiếng Việt / ký tự đặc biệt.
  3. **Sửa tên cũ:** Đổi `org_setting` → `env_setting` trong `Suites/14.Test-ManageAdmin.ps1` và `Run-LiveSuite3-DeepCoverage.ps1`.
  4. **Port 77 cases của `LiveMcpTest`** sang PowerShell scripts (hoặc gộp 2 track `Run-LiveSuite*` và `Suites/01..14` thành 1 bộ thống nhất) + xuất capture không cắt quá ngắn để chạy `Measure-LiveTestTokens.ps1`.

**Ưu điểm:** Test đúng 100% đường đi production thật của `devkit mcp` (CLI args + DI + `McpInputSchemaEnricher` + JSON-RPC stdio + Elicitation).
**Nhược điểm:** Vẫn phụ thuộc MCP stdio pipe; viết & bảo trì 77 cases phức tạp bằng PowerShell hashtable dài và khó debug hơn C# mạnh kiểu (strongly-typed).

---

### Phương án C — Hybrid (Phương án A + Smoke Stdio + AI UX định kỳ) ★ Khuyến nghị tổng thể

| Tầng kiểm thử | Công cụ / Cơ chế | Qua MCP pipe? | Tần suất chạy | Mục tiêu |
|---|---|:---:|---|---|
| **1. Unit & Contract Tests** | `DynamicsCrm.DevKit.Cli.UnitTests` (offline) | Không | Mọi commit / PR | Logic nghiệp vụ, schema enricher, token budget |
| **2. Live Functional Regression (77 cases `LiveMcpTest`)** | **C# In-Process Live Runner** (Phương án A + in-memory `McpServer` cho Elicitation 1-click/2FA) | **Không** | Hằng ngày / trước merge nhánh lớn | Phủ 100% `CatalogChecklist.md` trên Sandbox thật, nhanh, 0 token LLM, debug trực tiếp |
| **3. MCP Protocol Smoke Test (~10 cases)** | `TestMCP/` rút gọn (`McpStdioClient.ps1` đã fix 2FA) | **Có (stdio)** | Trước khi đóng gói CLI | Xác nhận `devkit mcp` khởi động sạch, `tools/list`, `prompts/list`, `resources/read`, 1 write + 1 Elicitation `decline`/`accept` + 1 2FA |
| **4. Black-box AI UX & Token Audit** | `LiveMcpTest` chạy bằng Antigravity (`AGENTS.md`) | **Có (MCP Client thật)** | Trước release phiên bản lớn | Đánh giá khả năng AI tự hiểu tool description/schema/error hints & đo token thực tế |

---

## 5. Checklist việc cần làm nếu chọn triển khai Phương án A (hoặc C)

1. **Cho C# In-Process Live Runner (không qua MCP pipe):**
   - Thêm `<InternalsVisibleTo Include="DynamicsCrm.DevKit.Cli.LiveTests" />` vào `DynamicsCrm.DevKit.Cli.csproj` (hoặc đặt trong `DynamicsCrm.DevKit.Cli.UnitTests` dưới tag `[TestCategory("Live")]` để dùng luôn `InternalsVisibleTo` có sẵn).
   - Tạo helper `InMemoryMcpElicitationServer` (dùng lại pattern `StreamServerTransport` từ `BulkRecordDeleteTests.cs:89`) hỗ trợ `Accept` (tự parse 2FA từ `Type '<value>' to confirm`), `Decline`, `Cancel`, và `WrongText`.
   - Tạo `LiveMcpTestRunner` đọc trực tiếp `.env` của `LiveMcpTest` (`live-test` + `dry-test`), gọi tuần tự 7 suites (77 cases) theo đúng phụ thuộc Mini App (`S0` → `S6A`, tùy chọn `S6B` teardown).
   - Ghi log capture đúng định dạng `TestAllMcpCall3` vào `LiveMcpTest/results/<RUN_ID>/` để chạy thẳng `Measure-LiveTestTokens.ps1` và tự động sinh `CatalogChecklist.checked.md` + `LiveTestReport.md`.
2. **Cho `TestMCP/` (giữ lại làm Protocol Smoke Test):**
   - Fix dòng 50 của `TestMCP/McpStdioClient.ps1` để tự trích xuất 2FA token từ `prop.Value.title`.
   - Sửa `org_setting` → `env_setting` trong `Suites/14.Test-ManageAdmin.ps1` và `Run-LiveSuite3-DeepCoverage.ps1`.
   - Cân nhắc dọn/gộp 2 track trùng lặp (`Run-LiveSuite1..3` vs `Suites/01..14`) để tránh bảo trì song song.
