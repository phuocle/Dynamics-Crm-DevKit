# LiveMcpTest — Standalone End-to-End Live Test Workspace (2-Step Workflow)

Thư mục `DynamicsCrm.DevKit.Tests/LiveMcpTest` hỗ trợ quy trình test live **14 MCP tool** của `DynamicsCrm.DevKit` (Mini App **`DevKit Project & Expense Tracker`** + các `[Isolated]` exception cases) theo mô hình **2 bước nhanh gọn**:

- **Bước 1 — PowerShell Automation (`automation/`, ~90% coverage, 0 token LLM):** Chạy toàn bộ 7 suites (77 cases, đã nâng cấp đầy đủ 2FA Elicitation & resource mới nhất) chỉ bằng 1 lệnh PowerShell, tự dựng xong Mini App sống, xuất capture chuẩn + báo cáo token rồi **dừng ở Checkpoint 6A**.
- **Bước 2 — Real MCP trên Antigravity (`Step2-RealMcp-Checklist.md`, ~10% còn lại):** Mở Antigravity kết nối real MCP để kiểm tra UI Elicitation thật, trải nghiệm black-box AI UX, xem trực quan Model-Driven App trên trình duyệt, rồi mới chạy dọn dẹp 6B nếu muốn.

- **VS 2026 Solution:** `Pll.LiveMcpTest.slnx`
- **Dataverse Solution (AI manual):** `Live Mcp Test` (`live_mcp_test`) · **Publisher:** `PhuocLe` (`pll`)
- **Dataverse Solution (Step 1 Automation):** `DevKitMiniApp_<RUN_ID>` · **Publisher:** `dkt_pub_<RUN_ID>` (`dkt`)

---

## 1. Cấu trúc thư mục

```text
LiveMcpTest/
├── .agents/plugins/devkit/       # Cấu hình real MCP cho cửa sổ Antigravity này
├── .env                          # Credentials org Sandbox mới (đã gitignore)
├── .env.example                  # Mẫu cấu hình .env (tracked)
├── .gitignore                    # Ignore .env, results/, .devkit/, bin/, obj/, *.zip
├── AGENTS.md                     # Luật cho AI Tester ở Bước 2 (black-box, fail-fast)
├── README.md                     # File này
├── Step2-RealMcp-Checklist.md    # Checklist ~10% còn lại để test với real MCP
├── automation/                   # BƯỚC 1: PowerShell Automation (~90% coverage, 0 LLM)
│   ├── McpStdioClient.ps1        # JSON-RPC stdio client (đã fix 2FA Elicitation + UTF-8)
│   ├── TestHarness.ps1           # Harness chung, lưu run-state.json & xuất capture chuẩn
│   ├── Verify-McpEnvironments.ps1# Kiểm tra nhanh live-test & dry-test trong .env
│   ├── Run-Step1-Automation.ps1  # Lệnh chạy 1 phát toàn bộ Bước 1 (Suites 00..06A)
│   └── Suites/
│       ├── 00.Preflight-ReadOnly.ps1
│       ├── 01.Alm-Schema.ps1
│       ├── 02.Ui-Commanding.ps1
│       ├── 03.Data-Bulk-Sharing.ps1
│       ├── 04.Logic-Automation.ps1
│       ├── 05.Admin-Security-Diagnostics.ps1
│       └── 06.Assets-Upgrade-Cleanup.ps1
├── suites/                       # Playbook nguồn (chỉ đọc) & script đo token
│   ├── CatalogChecklist.md       # Ma trận 100% 14 tool / resource / action / keys
│   ├── LiveTestReport.md         # Template report
│   ├── Measure-LiveTestTokens.ps1# Script đo token & xuất token-summary.txt
│   └── suite-00..06-*.md         # 7 Suite End-to-End (77 cases)
└── results/<RUN_ID>/             # Kết quả từng lần chạy (đã gitignore)
```

---

## 2. Thiết lập nhanh (~2 phút)

1. Copy `.env.example` thành `.env` trong thư mục này và điền thông tin org Sandbox mới cho `live-test` (nhóm default) và `dry-test` (nhóm 1, `DRY_RUN=true`).
2. Kiểm tra kết nối:
   ```powershell
   .\automation\Verify-McpEnvironments.ps1
   ```

---

## 3. Quy trình Test 2 Bước

### Bước 1 — Chạy Automation PowerShell (~90% coverage, 0 token LLM)

```powershell
# Chạy trọn bộ Suites 00 -> 06A (dừng ở S6-06 Review Pause, giữ Mini App sống)
.\automation\Run-Step1-Automation.ps1 -VerifyFirst

# Hoặc chạy lại riêng 1-2 suite trên cùng RUN_ID:
.\automation\Run-Step1-Automation.ps1 -RunId "<RUN_ID>" -Suites 3,4
```

Kết quả tự động lưu tại `results/<RUN_ID>/`:
- `LiveTestReport.md` & `step1-summary.md` — bảng tổng hợp PASS / FAIL / EXPECTED_LIMIT, Checkpoints + link mở Model-Driven App
- `bugs-to-fix.txt` — tự động sinh khi có `FAIL`, chứa sẵn từng block `[MCP BUG / MISSING FEATURE — PROMPT TO FIX]` để copy-paste sang cửa sổ `v5`
- `00.preflight.md` … `06.assets-cleanup.md` — log verbatim tương thích `Measure-LiveTestTokens.ps1`
- `token-summary.txt` — thống kê token ước lượng & cảnh báo `BLOAT`
- `CatalogChecklist.checked.md` — tự động đánh dấu `[x]` / `[~]` đúng theo từng tool đã chạy
- `run-state.json` — toàn bộ ID/tên của Mini App để chạy tiếp hoặc dọn dẹp

### Bước 2 — Kết nối Real MCP trên Antigravity (~10% còn lại)

1. Mở thư mục `v5\DynamicsCrm.DevKit.Tests\LiveMcpTest` bằng **1 cửa sổ Antigravity riêng** và xác nhận plugin `devkit` đã kết nối.
2. Thực hiện 5 hạng mục ngắn gọn trong [`Step2-RealMcp-Checklist.md`](./Step2-RealMcp-Checklist.md) (Real UI Elicitation 1-click & 2FA, Black-box AI UX, mở trình duyệt xem Mini App, `DEVKIT-RUNS-001` nếu cần).
3. Khi đã review xong và muốn dọn sạch 100% dữ liệu/schema test trên Sandbox:
   ```powershell
   .\automation\Run-Step1-Automation.ps1 -RunId "<RUN_ID>" -Suites 6 -IncludeTeardown
   ```

---

## 4. Khi gặp Bug thật (AI Tester ở Bước 2)
1. AI Tester trong cửa sổ này sẽ **dừng ngay** và in khối **`[MCP BUG / MISSING FEATURE — PROMPT TO FIX]`**.
2. Anh Phước copy khối đó dán sang **cửa sổ `v5`** (AI Fixer) → sửa code + unit test + chạy `devkit-skill-build-release-cli`.
3. Restart MCP connector ở cửa sổ `LiveMcpTest` này (hoặc chạy lại đúng suite bị fail ở Bước 1 bằng `-RunId "<RUN_ID>" -Suites <N>`).
