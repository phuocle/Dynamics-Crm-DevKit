# LiveMcpTest — Standalone End-to-End Live Test Workspace

Mở trực tiếp thư mục này (`DynamicsCrm.DevKit.Tests/LiveMcpTest`) trong **1 cửa sổ Antigravity riêng** để test live **14 MCP tool** của `DynamicsCrm.DevKit` (Mini App **`VN Family Calendar — Quản Lý Ngày Sinh Nhật & Ngày Giỗ`** + các `[Isolated]` exception cases) hoàn toàn độc lập với mã nguồn `v5`.

- **VS 2026 Solution:** `Pll.LiveMcpTest.slnx`
- **Dataverse Solution:** `Live Mcp Test` (`live_mcp_test`)
- **Publisher:** `PhuocLe` (`phuocle`) · Prefix: `pll` · Option Value Prefix: `98765`
- **Nghiệp vụ:** Quản lý **Ngày Sinh Nhật (Dương lịch)**, **Ngày Giỗ (Âm lịch Việt Nam UTC+7)** và chi phí tổ chức tiệc / mâm cỗ.

---

## 1. Cấu trúc thư mục

```text
LiveMcpTest/
├── .agents/plugins/live-mcp-test/ # Cấu hình MCP riêng cho workspace này (devkit mcp anti-live-mcp-test)
├── .env                          # Credentials org Sandbox mới (đã gitignore)
├── .env.example                  # Mẫu cấu hình .env (tracked)
├── .gitignore                    # Ignore .env, results/, .devkit/, bin/, obj/, *.zip, node_modules/
├── AGENTS.md                     # Tự động nạp vào mọi lượt chat (black-box mặc định, cấm đọc .env, tự fix bug MCP trong v5 + rebuild CLI)
├── README.md                     # File này
├── suites/                       # Playbook nguồn (chỉ đọc)
│   ├── CatalogChecklist.md       # Ma trận 100% 14 tool / resource / action / keys
│   ├── LiveTestReport.md         # Template report
│   ├── Measure-LiveTestTokens.ps1# Script đo token & xuất token-summary.txt
│   └── suite-00..08-*.md         # 9 Suite End-to-End (suite-00..06 core + suite-07 remaining coverage + suite-08 live write verification)
└── results/<RUN_ID>/             # Kết quả từng lần chạy (đã gitignore)
```

---

## 2. Thiết lập nhanh (~3 phút)

1. Mở `.env` trong thư mục này và điền thông tin org Sandbox mới cho `live-test` (nhóm default) và `dry-test` (nhóm 1, `DRY_RUN=true`).
2. Mở thư mục `<repo-root>\v5\DynamicsCrm.DevKit.Tests\LiveMcpTest` bằng **1 cửa sổ Antigravity riêng**.
3. Xác nhận plugin `live-mcp-test` (`.agents/plugins/live-mcp-test/mcp_config.json`) đã kết nối.

---

## 3. Mẫu Prompt chạy từng Suite (mỗi Suite = 1 chat mới)

*(AI đã tự động nạp `AGENTS.md` nên prompt siêu gọn!)*

```text
Chạy suites/suite-00-preflight-readonly.md trên env "live-test" (và "dry-test" cho các bước dry-run/env_diff).
Tạo mới RUN_ID dạng HHmmss, khởi tạo results/<RUN_ID>/LiveTestReport.md và results/<RUN_ID>/CatalogChecklist.checked.md, lưu capture vào results/<RUN_ID>/00.preflight.md, và chạy .\suites\Measure-LiveTestTokens.ps1 -RunId "<RUN_ID>" khi xong.
```

Từ **Suite 1 → Suite 6A**, chỉ cần thay tên file `suite-0X-*.md` và truyền lại cùng `RUN_ID`:

```text
Tiếp tục với RUN_ID="<RUN_ID>": chạy suites/suite-01-alm-schema.md trên env "live-test" (và "dry-test" cho dry-run). Lưu capture vào results/<RUN_ID>/01.schema.md, cập nhật LiveTestReport.md + CatalogChecklist.checked.md và chạy .\suites\Measure-LiveTestTokens.ps1 -RunId "<RUN_ID>" khi xong.
```

---

## 4. Khi gặp Bug thật
1. AI Tester ghi `FAIL` vào report/capture, sau đó **tự động vào `<repo-root>\v5`** để reproduce bằng unit test, sửa code, chạy focused tests và chạy skill `devkit-skill-build-release-cli` (Release) để build & cài đặt lại CLI.
2. Sau khi build xong, AI sẽ dừng và in khối **`[MCP BUG FIXED — READY FOR CONNECTOR RESTART]`**.
3. Anh Phước restart MCP connector ở cửa sổ `LiveMcpTest` này rồi xác nhận:
   > *"Đã restart MCP rồi, chạy tiếp từ `<mã case>` với `RUN_ID="<RUN_ID>"`."*
