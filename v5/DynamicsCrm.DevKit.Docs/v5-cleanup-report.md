# Báo cáo rà soát "rác" đang bind vào Git trong `v5`

- **Ngày kiểm chứng:** 2026-12-29
- **Phạm vi:** Chỉ rà soát các file **đang tracked trong Git (`git ls-files`) bên trong `v5`** (không quét ngoài `v5`, chỉ đối chiếu `../README.md` cho link ảnh `v5/images/*`; bỏ qua toàn bộ file local gitignored như `bin/`, `obj/`, `node_modules/`, `.devkit/`, `Published/`, `TestResults/`, `.vs/`, `*.csproj.user`).
- **Đã xử lý theo xác nhận người dùng:**
  - Đã xóa 4 thư mục báo cáo test cũ trong `DynamicsCrm.DevKit.Docs/` (`TestAllMcpCall`, `TestAllMcpCall2`, `TestAllMcpCall3`, `Vsix2CliAndMcp` — 110 file).
  - Đã xóa/dọn toàn bộ **Mức 0 (`0.1`)** và **Mức 1 (`1.1`–`1.12`)** (13 file rác + gỡ tham chiếu trong `Shared.projitems` + dọn `.gitignore`).
  - **Mức 2 (`2.1`–`2.5`)** vẫn giữ nguyên, chờ quyết định.
- **Phương pháp:** Kiểm tra toàn bộ file tracked trong `v5` (3.470+ file) đối chiếu với `.csproj`, `.shproj`, `.projitems`, `.nuspec`, `.slnx`, `.gitignore`, quét toàn bộ 836 file source `.cs`, và đọc trực tiếp từng file nghi vấn.

---

## 1. Mức 0 — Rò rỉ credential / cấu hình debug hỏng (Ưu tiên cao nhất)

### [0.1] `DynamicsCrm.DevKit.Cli/Properties/launchSettings.json`
- **Vấn đề đã xác minh:**
  - Chứa **ClientSecret dạng plaintext** (`29-DEVKITV4.ClientSecret.PlainText`) cùng hàng loạt profile chứa `clientsecret` đã mã hóa và `clientid` thật (`1a60a5c2-...`) commit thẳng vào Git.
  - Phần lớn profile (~30 profile) trỏ tới các thư mục **không còn tồn tại** trong `v5/DynamicsCrm.DevKit.Tests/` (`TestServerCode`, `TestWebResource`, `TestProxyTypes`, `TestSolutionPackager`, `TestReports`, `TestSdkProjects`).
  - Dùng các lệnh CLI cũ đã bỏ/deprecated (`proxytype`, `downloadreport`, `uploadreport`) và hardcode đường dẫn máy cá nhân `D:\github\Dynamics-Crm-DevKit\v5\...`.
- **Đề xuất:** Gỡ khỏi Git + thêm `**/Properties/launchSettings.json` vào `v5/.gitignore` (hoặc thay bằng file mẫu sạch không có secret/đường dẫn cứng). Nếu App Registration đó vẫn dùng thì nên **rotate ClientSecret**.

---

## 2. Mức 1 — Rác Git xác minh 100% (An toàn xóa/dọn ngay)

### 2.1. File build/config thừa trong `DynamicsCrm.DevKit.Analyzers/` (SDK-style `netstandard2.0`)
| # | Đường dẫn | Bằng chứng |
|---|---|---|
| **1.1** | `DynamicsCrm.DevKit.Analyzers/DynamicsCrm.DevKit.Analyzers.GeneratedMSBuildEditorConfig.editorconfig` | File trung gian do MSBuild tự sinh (lẽ ra chỉ nằm trong `obj/`), bị commit nhầm vào thư mục gốc của project. |
| **1.2** | `DynamicsCrm.DevKit.Analyzers/packages.config` | File `packages.config` cũ cho `net462`; `DynamicsCrm.DevKit.Analyzers.csproj` đã là SDK-style `netstandard2.0` dùng `<PackageReference>`, MSBuild/NuGet hoàn toàn bỏ qua file này. |
| **1.3** | `DynamicsCrm.DevKit.Analyzers/app.config` | Chứa binding redirect và `<supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.6.2" />` — hoàn toàn không có tác dụng với thư viện `netstandard2.0`. |
| **1.4** | `DynamicsCrm.DevKit.Analyzers/Nuget/pack.bat` | Script đóng gói đã hỏng: đọc `..\..\version.txt` (không tồn tại trong `v5`), hardcode `ren DynamicsCrm.DevKit.Analyzers.4.0.0.nupkg`, 0 tham chiếu toàn `v5` (đã thay bằng `Release-DynamicsCrm-DevKit.ps1`). |

### 2.2. Dead code (0 tham chiếu trong toàn bộ `v5`)
| # | Đường dẫn | Bằng chứng |
|---|---|---|
| **1.5** | `DynamicsCrm.DevKit.Shared/Logic/CSharpEarlyBound.cs` | **Không có trong `DynamicsCrm.DevKit.Shared.projitems`** (không bao giờ được biên dịch), 0 tham chiếu toàn `v5`, hardcode đường dẫn máy cá nhân `D:\github\...\Entities4`. |
| **1.6** | `DynamicsCrm.DevKit.Cli/Mcp/Tools/Models/FormulaRelationshipMapping.cs` | `internal sealed class FormulaRelationshipMapping` — 0 tham chiếu trong toàn bộ source lẫn mọi project `*.UnitTests`. |
| **1.7** | `DynamicsCrm.DevKit.Shared/Models/DynamicsCrmDevKitPluginAssemblyAttribute.cs` | Đang nằm trong `Shared.projitems` nhưng **0 tham chiếu** trong toàn bộ `Shared`, `Cli`, `Vsix`, `Vsix.2019`, `Analyzers` và `*.UnitTests` (bản dùng trong project mẫu nằm độc lập ở `ProjectTemplates/CSharp/01.SharedProjectTemplate/PluginCore.cs`). *(Lưu ý: nếu xóa file này thì gỡ kèm 1 dòng `<Compile Include=...>` trong `DynamicsCrm.DevKit.Shared.projitems`.)* |

### 2.3. Script nháp & tài liệu lỗi thời bị commit nhầm vào `DynamicsCrm.DevKit.Cli.UnitTests/`
| # | Đường dẫn | Bằng chứng |
|---|---|---|
| **1.8** | `DynamicsCrm.DevKit.Cli.UnitTests/cov-byfile.js` | Script JS chạy 1 lần, hardcode đường dẫn 1 lần chạy coverage cũ (`D:/github/.../TestResults/9aced0a9-b349-4c3e-b77e-99915b7f4471/coverage.cobertura.xml`), 0 tham chiếu. |
| **1.9** | `DynamicsCrm.DevKit.Cli.UnitTests/cov-method.js` | Script JS chạy 1 lần, hardcode cùng đường dẫn `coverage.cobertura.xml` cũ ở trên, 0 tham chiếu. |
| **1.10** | `DynamicsCrm.DevKit.Cli.UnitTests/Cli/Walkthrough.md` | Tài liệu nháp cũ (liệt kê 5 file test và ghi sai lệnh `cd DynamicsCrm.DevKit.Vsix.UnitTests; dotnet test --framework net10.0`), 0 tham chiếu. |

### 2.4. File vi phạm `.gitignore` & dòng thừa trong `.gitignore`
| # | Đường dẫn | Bằng chứng |
|---|---|---|
| **1.11** | `DynamicsCrm.DevKit.Tests/TestAllInOne/Dev.AllInOne.Report/Dev.AllInOne.Report.rptproj.rsuser`<br>`DynamicsCrm.DevKit.Tests/TestAllInOne/Dev.AllInOne.Report.2/Dev.AllInOne.Report.2.rptproj.rsuser` | File user-state của VS Report Designer; `git ls-files -i -c --exclude-standard` xác nhận 2 file này đã bị rule `*.rptproj.rsuser` trong `v5/.gitignore` chặn nhưng vẫn đang tracked. |
| **1.12** | 5 dòng cuối `v5/.gitignore` và 1 dòng cuối `DynamicsCrm.DevKit.Tests/LiveMcpTest/.gitignore` | Các dòng `# DynamicsCrm.DevKit local project environment` hardcode đường dẫn máy cá nhân `E:/src/.../.env` và `D:/github/.../.env` — hoàn toàn thừa vì cả 2 file đều đã có `.env`. |

---

## 3. Mức 2 — Kết quả chạy test / cấu hình cần bạn quyết định (Giữ hay Bỏ)

| # | Đường dẫn | Quy mô | Phân tích thực tế |
|---|---|---|---|
| **2.1** | `DynamicsCrm.DevKit.Tests/LiveMcpTest/results/101830/` | 16 file (~282 KB) | `LiveMcpTest/README.md` (dòng 18 & 27) ghi `results/<RUN_ID>/` là output từng lần chạy đáng lẽ bị gitignore, nhưng `LiveMcpTest/.gitignore` chỉ có `captures/` (thiếu `results/`) nên đợt chạy `101830` (gồm cả `exports/tmp_undo_101830.js` và `token-summary.txt` có đường dẫn máy cá nhân) bị commit. Nếu không cần lưu log chạy đó trong Git thì gỡ và thêm `results/` vào `LiveMcpTest/.gitignore`. |
| **2.2** | `DynamicsCrm.DevKit.Tests/TestMCP/Results/01.json` .. `14.json` | 14 file (~31 KB) | Output runtime do `TestHarness.ps1` ghi ra khi chạy live suite; không có script nào đọc lại làm fixture. Nếu không cần lưu kết quả chạy trong Git thì gỡ và ignore `Results/`. |
| **2.3** | `DynamicsCrm.DevKit.Tests/TestAllInOne/Dev.AllInOne.SolutionPackager/all_in_one/`:<br>`Solutions-Pack/*.zip` (2), `Solutions-Extract/*.zip` (2), `Both/PluginAssemblies/*.dll` (2), `Both/pluginpackages/*.nupkg` (2) | 8 file (~2.9 MB) | Artifact đóng gói/giải nén solution mẫu, không có unit test tự động nào tham chiếu. Chỉ giữ nếu bạn dùng lại trực tiếp khi test thủ công `devkit solution`. |
| **2.4** | `.agents/plugins/devkit/mcp_config.json` (dòng 16) | 1 dòng | Hardcode đường dẫn tuyệt đối `D:\github\Dynamics-Crm-DevKit\v5\DynamicsCrm.DevKit.TestMCP\DynamicsCrm.DevKit.TestMCP.csproj` (các file `.mcp.json`, `.vscode/mcp.json`, `.codex/config.toml`, `.zcode/config.json` đều dùng relative path `"DynamicsCrm.DevKit.TestMCP"`). Chỉ sửa lại đường dẫn nếu Antigravity hỗ trợ relative path. |
| **2.5** | `DynamicsCrm.DevKit.Analyzers.slnx` | 1 file | Ngoài `Analyzers` và `Analyzers.UnitTests`, file `.slnx` này còn gắn thêm `DynamicsCrm.DevKit.Cli.UnitTests` và `DynamicsCrm.DevKit.Vsix.UnitTests`. Kiểm tra xem có chủ đích không hay bỏ bớt 2 project test không thuộc Analyzers. |

---

## 4. Đã kiểm chứng là ĐANG DÙNG trong `v5` (Giữ nguyên — KHÔNG phải rác)

- **`images/` (8 file):** Toàn bộ 8 file đều có tham chiếu thực tế (`deploy.server.gif`, `deployed.server.png`, `deployed.server.update.png`, `form.gif`, `report.gif`, `webresource.gif` trong `../README.md` dưới đường dẫn `v5/images/...`; `icon.png` trong `Analyzers.nuspec` và toàn bộ Project/Item Templates; `icon32.png` trong `Vsix`, `Vsix.2019`, `FormReportMapping.xaml.cs` và unit tests).
- **`DynamicsCrm.DevKit.Tests/` (11 thư mục tracked):** Mỗi thư mục phục vụ 1 kịch bản kiểm thử riêng (`AllConnectionTypes`, `AllInOneCli-Ubuntu`, `AllInOneCli-Window`, `AllInOneVsix`, `LiveMcpTest`, `TestAddCrmPluginRegistration` [gồm `lib/*.dll` được `.csproj` tham chiếu qua `<HintPath>`], `TestAllInOne`, `TestAnalyzers`, `TestClientCode`, `TestMCP`, `TestSolutionREA`).
- **`DynamicsCrm.DevKit.Analyzers/tools/{install,uninstall}.ps1`:** Được đóng gói bởi `DynamicsCrm.DevKit.Analyzers.nuspec`.
- **`DynamicsCrm.DevKit.Analyzers.UnitTests/App.config`:** Cung cấp binding redirect `System.Text.Encodings.Web` cho target `net48`.
- **`DynamicsCrm.DevKit.Cli/icon.ico`:** Được `DynamicsCrm.DevKit.Cli.csproj` dùng làm `<ApplicationIcon>`.
- **`DynamicsCrm.DevKit.Cli.UnitTests/Cli/Account.FormXrml.xml`**, **`Fixtures/`**, **`TokenAudit/`**, **`NOTICE.md`:** Đều đang được test/csproj/gitignore sử dụng.
- **`DynamicsCrm.DevKit.Vsix/System.Runtime.CompilerServices.Unsafe.dll`:** Đang được `DevKitPackage.cs` và `DynamicsCrm.DevKit.Vsix.csproj` tham chiếu.
- **`ItemTemplates/` & `ProjectTemplates/`** (gồm `18.ReportItemTemplate` và các file `*.sh`), **`.agents/skills/`** (toàn bộ 13 script trong `devkit-skill-shared/scripts/`), **`.mcp.json` / `.vscode/mcp.json` / `.codex/config.toml` / `.zcode/config.json`**: Đều đang được tham chiếu/cấu hình có chủ đích.
