# Kế Hoạch & Đề Xuất Quy Trình Release `DynamicsCrm.DevKit v4.44.44.44`

> **Ngày lập / cập nhật:** 31/12/2026 (đã cập nhật sau commit `4c1502e92` + `ef9f45e2c` cho `devkit ai init`)  
> **Trạng thái:** Sẵn sàng rà soát lần cuối trước khi chạy Release Build  
> **Mục tiêu:** Đảm bảo phát hành `4.44.44.44` (`Build: 31.12.2026 23.59.59`) **đúng ngay trong 1 lần duy nhất** trên cả 3 kênh công khai (**GitHub**, **NuGet.org**, **Visual Studio Marketplace**), không lỗi version, không sót `README.md`, không dính placeholder `xxxx.yy.zz HH.mm.ss`.

---

## 0. Tóm tắt hiện trạng thực tế của Repository (Pre-Release Audit)

### A. Các hạng mục đã hoàn tất
- **Tính năng `devkit ai init` đã commit & pass test trên `v5.5`:**
  - `4c1502e92` `feat(cli): add devkit ai init for multi-client AI workspace setup` (dùng chung `McpClientConfigBuilder` & `McpSkillExporter` với `devkit mcp --setup-guide` và `devkit mcp --export-skills`, hỗ trợ 5 client: Antigravity, Codex, Claude Code, ZCode, GitHub Copilot).
  - `ef9f45e2c` `test(cli): add unit tests for devkit ai init` (`9/9` passed + các suite `McpCommandCoverageTests`, `McpLazyStartupAndPromptDiscoveryTests`, `ProgramAndCommandCoverageTests` passed).
- **Toàn bộ `README.md` & `AGENTS.md` đã đồng bộ cho `devkit ai init` + `--export-skills`:**
  - `README.md` (repo root): đã cập nhật `devkit ai init`, `devkit mcp --export-skills`, và thống nhất format `Build: 31.12.2026 23.59.59`.
  - `README.MCP.md`: đã bổ sung `devkit ai init` vào luồng setup + bảng tùy chọn `--export-skills <dir>`.
  - `v5/DynamicsCrm.DevKit.Cli/README.md`: đã thêm command `ai`, hướng dẫn `devkit ai init`, và `--export-skills <DIR>` (giữ nguyên placeholder `xxxx.yy.zz HH.mm.ss`).
  - `v5/DynamicsCrm.DevKit.Vsix/README.md`: đã đổi link tương đối `../DynamicsCrm.DevKit.Vsix.2019/README.md` sang URL GitHub tuyệt đối để không bị 404 trên Visual Studio Marketplace.
  - `v5/AGENTS.md`: đã thêm `ai` → `AiInitCommand` vào bảng CLI commands.
- **Wiki submodule (`v5/DynamicsCrm.DevKit.Wiki`):** đang ở `cab8e64` (`master...origin/master`), đã đồng bộ cho `v4.44.44.44`. *(Lưu ý nhỏ: nếu muốn có trang Wiki riêng cho `devkit ai init` và dòng mới trong `CLI-Commands`, có thể bổ sung thêm vào Wiki repo trước hoặc ngay sau release).*

### B. Các điểm còn lại cần chốt/dọn trước khi chạy Build Final & PR

| # | Hạng mục còn lại | Mức độ | Hành động đề xuất trước khi Release |
|---|---|---|---|
| **1** | **File rác ở repo root đã commit trên `v5.5`:** `results/101830/exports/s7_rdl/S7_Local_Test_Report.rdl` (từ commit `1836800f0`) nằm trong diff `master..v5.5`. | **Cao** | Nên `git rm` khỏi `v5.5` trước khi tạo PR vào `master` để tránh đưa file test tạm lên nhánh chính. |
| **2** | **File gói cũ thừa trong `v5/Published/4.44.44.44/`:** còn sót `DynamicsCrm.DevKit.Tool.4.44.44.44.nupkg` (từ `20/12/2026`). Trong `v5.5`, `DynamicsCrm.DevKit.Tool` đã được gộp vào `devkit tool` và gỡ khỏi solution & `README.md`. | **Cao** | **Tuyệt đối không upload** file này lên NuGet hay GitHub Release. Xóa khỏi `v5/Published/4.44.44.44/` trên máy trước khi release. |
| **3** | **Metadata gói tùy chọn (nên cân nhắc trước khi pack final):**<br>• `DynamicsCrm.DevKit.Cli.csproj` đang có `<PackageDescription>` và `<PackageTags>` khá cũ (chưa nhắc tới Dataverse, Power Platform, MCP server, `ai init`).<br>• `DynamicsCrm.DevKit.Vsix/source.extension.cs` thiếu tag `Dataverse` so với `source.extension.vsixmanifest`.<br>• 4 file config AI client (`v5/.mcp.json`, `v5/.codex/config.toml`, `v5/.vscode/mcp.json`, `v5/.zcode/config.json`) đang được track trên `v5.5` — cần xác nhận không chứa secret/cấu hình riêng. | **Trung bình** | Rà soát & tinh chỉnh 1 lần trước khi chạy `Release-DynamicsCrm-DevKit.ps1 -Clean` (vì metadata `.nuspec` trên NuGet bị khóa theo version `4.44.44.44`). |
| **4** | **Tên nhánh & trạng thái lịch sử Git:**<br>• Nhánh phát triển thực tế là **`v5.5`** (không có dấu chấm sau `v`).<br>• `master` đang ở `3f1c1b5c7` (`0` commit ahead), `v5.5` ahead `master` >1,620 commits → merge sạch không conflict. | **Thông tin** | Chờ GitHub Action `MCP token audit` xanh trên PR trước khi merge vào `master`. |

---

## 1. Tại sao thứ tự Release lại cực kỳ quan trọng với `4.44.44.44`?

### Nguyên tắc "Bất biến 1 lần duy nhất" (Immutability)
- **NuGet.org:** Khi `DynamicsCrm.DevKit.Cli.4.44.44.44.nupkg` hoặc `DynamicsCrm.DevKit.Analyzers.4.44.44.44.nupkg` đã push lên NuGet.org, **không thể ghi đè hay xóa** version `4.44.44.44` (chỉ có thể *Unlist* và phải đổi sang version mới như `4.44.44.45`). Toàn bộ **README, icon, license, description, tags, releaseNotes, binary** đóng trong `.nupkg` đều bị khóa vĩnh viễn theo version đó.
- **Visual Studio Marketplace:** Extension `PhuocLe.DynamicsCrmDevKit` (Identity `PL.DynamicsCrm.DevKit.B1629928-D42A-4437-ACFD-D0E417F5FA22`) yêu cầu version mới phải lớn hơn bản đang live (`4.12.34.56`) và không nên upload lại cùng version `4.44.44.44`.
- **Liên kết chéo (Cross-links) tới nhánh `master`:**
  - `DynamicsCrm.DevKit.Cli/README.md` trỏ trực tiếp tới `https://github.com/phuocle/Dynamics-Crm-DevKit/blob/master/README.MCP.md` (file này **chưa tồn tại trên `master`** cho đến khi PR `v5.5 → master` được merge!).
  - `DynamicsCrm.DevKit.Analyzers.nuspec` khai báo `<repository type="git" url="...git" branch="master" />`.
  - Do đó: **PHẢI merge PR `v5.5 → master` TRƯỚC khi upload lên NuGet.org và VS Marketplace**.
- **Trải nghiệm người dùng khi có thông báo Release:**
  - GitHub Release gửi email/notification cho người dùng Watch repo ngay khi bấm **Publish release**.
  - NuGet.org và VS Marketplace cần **5–15 phút** để scan/verify/index gói mới.
  - Do đó: **Nên tạo GitHub Release ở dạng `Draft` trước → Upload NuGet & VS Marketplace → Đợi cả 2 live → Bấm `Publish` GitHub Release**.

### Sơ đồ luồng chuẩn đề xuất (5 Phase)

```mermaid
flowchart LR
    P0["Phase 0\nFreeze v5.5 &\nDọn file rác / Metadata"] --> P1["Phase 1\nBuild Full (-Clean) &\nFull Coverage + Inspect ZIP"]
    P1 --> P2["Phase 2\nPR v5.5 -> master\n(Chờ CI xanh & Merge)"]
    P2 --> P3["Phase 3\nTạo GitHub Release (Draft)\n& Đính kèm 4 Assets"]
    P3 --> P4["Phase 4\nUpload NuGet (2 gói) &\nVS Marketplace (1 VSIX + Overview)"]
    P4 --> P5["Phase 5\nVerify Live trên Store &\nPublish GitHub Release"]
```

---

## 2. Chi tiết từng hạng mục theo 5 ghi chú của aP

### Mục 1: Build sao cho chuẩn bản Release chính thức?

#### A. Các script cần chạy và vai trò của từng script
Theo skill `devkit-skill-build-release` và `devkit-skill-build-release-2019`, bộ sản phẩm `4.44.44.44` gồm **4 artifacts** được build bởi **2 script riêng biệt**:

1. **Bộ 3 artifacts chính (Analyzers + CLI + VSIX VS2022/2026)** — dùng `Release-DynamicsCrm-DevKit.ps1`:
   ```powershell
   & ".\.agents\skills\devkit-skill-shared\scripts\Release-DynamicsCrm-DevKit.ps1" -Clean
   ```
   > **Khuyến nghị dùng `-Clean`:** Mặc định script dùng target `Build` (incremental) cho nhanh khi dev; với bản release công khai, **nên truyền `-Clean`** (`Clean;Build`) để đảm bảo không sót file cũ trong `bin/`/`obj/`.
   - **Cơ chế an toàn của script:**
     - Đọc `version = 4.44.44.44` và `annualRelease = 31.12.2026 23.59.59` từ `DevKit.ReleaseConfig.json`.
     - Tạm thay `xxxx.yy.zz HH.mm.ss` → `31.12.2026 23.59.59` trên toàn bộ **21 file** trong `files.dateReplacement` (gồm `Const.cs`, 3 file `README.md` của CLI/Analyzers/VSIX, `source.extension.vsixmanifest`, `VSPackage.resx`, `source.extension.cs`, và 14 `README.md` của ProjectTemplates).
     - Tự kiểm tra cấu trúc VSIX (`Assert-VsixTemplateContent`: đúng 14 project templates, 17 C# item templates, 1 DataverseTest mỗi loại, và 3 file DevKit Report legacy catalog).
     - Đóng gói ra `v5\Published\4.44.44.44\`:
       - `DynamicsCrm.DevKit.Analyzers.4.44.44.44.nupkg`
       - `DynamicsCrm.DevKit.Cli.4.44.44.44.nupkg`
       - `DynamicsCrm.DevKit.Vsix.4.44.44.44.vsix`
     - Cài global local `devkit` từ gói vừa pack để verify `devkit --version`.
     - Trong khối `finally`: tự động khôi phục lại toàn bộ 21 file từ memory về đúng `xxxx.yy.zz HH.mm.ss`.
   - **Cảnh báo:** Trong lúc script đang chạy, **không chạy song song** `Release.DynamicsCrm.DevKit.Cli.ps1` hay thao tác build khác trên cùng workspace để tránh đụng lock file hoặc ghi đè `Const.cs` / `README.md`.

2. **Artifact thứ 4 — VSIX Visual Studio 2019 Lite** (`Release-DynamicsCrm-DevKit.ps1` **KHÔNG** build file này):
   ```powershell
   & ".\.agents\skills\devkit-skill-shared\scripts\Release-DynamicsCrm-DevKit-2019.ps1" -Configuration Release -Clean
   ```
   - Build bằng MSBuild của Visual Studio 2019 (`[16.0,17.0)`), xuất ra:
     - `v5\Published\4.44.44.44\DynamicsCrm.DevKit.Vsix.2019.4.44.44.44.vsix`
   - Hiện file trong `Published\4.44.44.44\` có timestamp từ `15/09/2026`; nên chạy rebuild `-Clean` để làm mới chắc chắn trước khi release.

3. **Chạy Full Verification (theo `devkit-skill-build-release` + `devkit-skill-code-coverage`):**
   - **Bước 1 (JS/TS Client Code — 100% coverage threshold):**
     ```powershell
     & ".\DynamicsCrm.DevKit.Tests\TestClientCode\06.Unit-Test-Fast.ps1"
     ```
   - **Bước 2 (4 bộ C# UnitTests + Coverage — ~5 phút):**
     ```powershell
     & ".\.agents\skills\devkit-skill-shared\scripts\Run-Coverage.ps1"
     ```
     (Kiểm tra tất cả pass: `Cli`, `Vsix`, `Analyzers`, `Vsix.2019` — trong đó `DynamicsCrm.DevKit.2019` phải giữ 100% line coverage).
   - **Bước 3 (Kiểm tra trạng thái Git sau build):**
     - `git status` phải sạch, không còn timestamp `31.12.2026` bị sót trong các file `dateReplacement` (nếu có bất thường, chạy `RestoreReplacedFiles.ps1`).

#### B. Bước "Soi ruột" 4 Artifacts (Artifact Inspection Gate — BẮT BUỘC trước khi upload)
Vì `.nupkg` và `.vsix` đều là file ZIP, nên kiểm tra trực tiếp nội dung bên trong từng file trước khi đẩy lên bất kỳ store nào:

| File trong `v5\Published\4.44.44.44\` | Phải kiểm tra bên trong ZIP | Tiêu chuẩn đạt |
|---|---|---|
| `DynamicsCrm.DevKit.Cli.4.44.44.44.nupkg` | `DynamicsCrm.DevKit.Cli.nuspec`, `README.md`, `icon.png` | Version `4.44.44.44`; `README.md` chứa `Build: 31.12.2026 23.59.59` (**0** xuất hiện `xxxx.yy.zz`) và đã có mục `devkit ai init`; `icon.png` tồn tại; `license` = `MIT`. |
| `DynamicsCrm.DevKit.Analyzers.4.44.44.44.nupkg` | `DynamicsCrm.DevKit.Analyzers.nuspec`, `README.md`, `images/icon.png`, `license/LICENSE.txt`, `analyzers/dotnet/cs/DynamicsCrm.DevKit.Analyzers.dll` | Version `4.44.44.44`; `README.md` chứa `Build: 31.12.2026 23.59.59` (**0** xuất hiện `xxxx.yy.zz`); `releaseNotes` đúng `4.44.44.44`. |
| `DynamicsCrm.DevKit.Vsix.4.44.44.44.vsix` | `extension.vsixmanifest`, `ProjectTemplates/*`, `ItemTemplates/*`, `License.txt`, `icon32.png` | `Id="PL.DynamicsCrm.DevKit.B1629928-D42A-4437-ACFD-D0E417F5FA22"`; `Version="4.44.44.44"`; `Description` chứa `Build: 31.12.2026 23.59.59` (**0** `xxxx.yy.zz`); target `[17.0,19.0)` cả `amd64` + `arm64`; đúng 14 project + 17 item templates + Report catalog. |
| `DynamicsCrm.DevKit.Vsix.2019.4.44.44.44.vsix` | `extension.vsixmanifest`, `License.txt`, `icon32.png` | `Id="PL.DynamicsCrm.DevKit.2019.c4b2a3cd-da50-41bc-a208-d267a9a7dae5"`; `Version="4.44.44.44"`; `Description` chứa `Build: 31.12.2026 23.59.59`; target `[16.0,16.99)`. |

Sau đó tính **SHA256** cho cả 4 file (để đối chiếu và đưa vào GitHub Release Notes):
```powershell
Get-FileHash `
  "Published\4.44.44.44\DynamicsCrm.DevKit.Vsix.4.44.44.44.vsix",
  "Published\4.44.44.44\DynamicsCrm.DevKit.Vsix.2019.4.44.44.44.vsix",
  "Published\4.44.44.44\DynamicsCrm.DevKit.Cli.4.44.44.44.nupkg",
  "Published\4.44.44.44\DynamicsCrm.DevKit.Analyzers.4.44.44.44.nupkg" `
  -Algorithm SHA256 | Format-Table -AutoSize
```

> **Ghi chú về Build trên `v5.5` vs `master`:** Nếu dùng **Merge Commit** khi merge PR `v5.5 → master`, cây source code trên `master` giống hệt 100% commit cuối của `v5.5`, nên 4 file artifacts đã build và verify ở Phase 1 có thể dùng thẳng. Nếu có chỉnh sửa thêm bất kỳ file nào trong lúc review PR, **bắt buộc rebuild `-Clean` lại toàn bộ** sau commit cuối cùng trên `master`.

---

### Mục 2: PR từ `v5.5` vào `master` sao cho gọn và an toàn?

#### A. Checklist trước khi mở PR
1. Nhánh nguồn là **`v5.5`** (`origin/v5.5`), nhánh đích là **`master`** (`origin/master`).
2. Working tree sạch hoàn toàn (`git status` trống).
3. Đã xử lý file rác `results/101830/exports/s7_rdl/S7_Local_Test_Report.rdl` (khuyến nghị `git rm`) và xác nhận không có file `.env`, credentials, hoặc `Published/` nào bị commit.
4. Push commit cuối cùng lên `origin/v5.5`:
   ```powershell
   git push origin v5.5
   ```
5. Kiểm tra submodule `v5/DynamicsCrm.DevKit.Wiki` trỏ tới commit đã push trên `origin/master` của wiki repo (hiện là `cab8e64` — đã đạt).

#### B. Mở PR và chờ CI
- Tạo Pull Request `v5.5` → `master` (qua GitHub Web hoặc `gh pr create --base master --head v5.5`).
- Lưu ý: Do PR gồm **>1,620 commits / >2,770 files**, tab *Files changed* trên GitHub Web sẽ báo diff quá lớn để hiển thị toàn bộ — đây là bình thường.
- **Bắt buộc chờ workflow `.github/workflows/mcp-token-audit.yml` chạy xanh** trên PR (chạy trên `windows-latest`, kiểm tra MCP contracts, schema, guide sections, token budget).

#### C. Chọn chiến lược Merge PR (so sánh 2 cách cho aP quyết định)

| Chiến lược | Ưu điểm | Nhược điểm | Phù hợp khi |
|---|---|---|---|
| **Option A: `Create a merge commit`** *(Khuyến nghị)* | • Giữ nguyên toàn bộ lịch sử & `git blame` chi tiết.<br>• `v5.5` và `master` không bị lệch lịch sử (diverge).<br>• Không đụng giới hạn độ dài commit message của GitHub khi squash quá nhiều commit. | • Lịch sử `master` hiển thị nhiều commit chi tiết hơn (dù vẫn gộp gọn qua `git log --first-parent master`). | Muốn giữ đầy đủ lịch sử phát triển v5.5 và tránh lỗi khi squash >1,620 commits. |
| **Option B: `Squash and merge`** *(Giống `v4.12.34.56` — commit `08c838bd8`)* | • `master` siêu gọn: mỗi đợt release là đúng 1 commit duy nhất (`🚀 Release DynamicsCrm.DevKit v4.44.44.44`). | • GitHub tự nối >1,620 commit messages lại (phải xóa bớt và tự viết lại body tóm tắt cho gọn).<br>• Sau khi squash, **không dùng tiếp nhánh `v5.5`** để mở PR sau (sẽ bị conflict lặp lại) — phải tạo nhánh mới từ `master`. | Muốn `master` giữ đúng phong cách 1 release = 1 commit như `v4.0` và `v4.12.34.56`. |

#### D. Ngay sau khi Merge PR
```powershell
git checkout master
git pull origin master
```
- Mở `https://github.com/phuocle/Dynamics-Crm-DevKit` trên trình duyệt kiểm tra nhanh:
  - `README.md` hiển thị `4.44.44.44`, hình ảnh `v5/images/*.png|gif` tải đầy đủ.
  - Link `README.MCP.md` mở được, không 404.
  - Link 4 README component (`Vsix`, `Vsix.2019`, `Cli`, `Analyzers`) mở được.

---

### Mục 3: Tạo GitHub Release sao cho chuyên nghiệp & đúng thời điểm?

#### A. Thời điểm & Quy ước Tag
- **Quy ước Tag:** Repo có lịch sử tag gần nhất là `v4.12.34.56` (có tiền tố `v`) → đề xuất dùng **`v4.44.44.44`**, trỏ đúng vào **commit release trên `master`**.
- **Chiến lược Draft-First:**
  1. Tạo GitHub Release ở chế độ **Draft** ngay sau khi merge `master`.
  2. Upload đủ **4 assets** vào bản Draft và rà soát kỹ Release Notes.
  3. Hoàn tất **Mục 4 (NuGet)** và **Mục 5 (VS Marketplace)** và xác nhận cả 2 đã live.
  4. Quay lại bấm **Publish release** (tick **Set as the latest release**).

#### B. Danh sách Assets đính kèm trên GitHub Release (chỉ đúng 4 file)

| # | File Asset | Ghi chú hiển thị cho người dùng |
|---|---|---|
| 1 | `DynamicsCrm.DevKit.Vsix.4.44.44.44.vsix` | Visual Studio 2022 & 2026 (`amd64` + `arm64`) — bản cài offline tương đương VS Marketplace |
| 2 | `DynamicsCrm.DevKit.Vsix.2019.4.44.44.44.vsix` | **Visual Studio 2019 Report Upload Lite VSIX** *(kênh tải chính thức duy nhất vì không lên Marketplace)* |
| 3 | `DynamicsCrm.DevKit.Cli.4.44.44.44.nupkg` | .NET 10 Global Tool (`devkit`) — bản dự phòng offline |
| 4 | `DynamicsCrm.DevKit.Analyzers.4.44.44.44.nupkg` | Roslyn Analyzers (`DEVKIT1001`–`DEVKIT1021`) — bản dự phòng offline |

> **KHÔNG đính kèm:** `DynamicsCrm.DevKit.Tool.4.44.44.44.nupkg`, `*.build-manifest.json`, `CoverageReport.md`.  
> *(Tuỳ chọn: đính kèm thêm `SHA256SUMS.txt` hoặc dán trực tiếp bảng SHA256 vào Release Notes).*

#### C. Lệnh tạo bản Draft nhanh bằng `gh` CLI (đã cài sẵn trên máy)
```powershell
gh release create v4.44.44.44 `
  "v5\Published\4.44.44.44\DynamicsCrm.DevKit.Vsix.4.44.44.44.vsix" `
  "v5\Published\4.44.44.44\DynamicsCrm.DevKit.Vsix.2019.4.44.44.44.vsix" `
  "v5\Published\4.44.44.44\DynamicsCrm.DevKit.Cli.4.44.44.44.nupkg" `
  "v5\Published\4.44.44.44\DynamicsCrm.DevKit.Analyzers.4.44.44.44.nupkg" `
  --target master `
  --title "🚀 DynamicsCrm.DevKit v4.44.44.44" `
  --draft `
  --notes-file "<path-to-release-notes.md>"
```

#### D. Gợi ý khung nội dung GitHub Release Notes (`v4.44.44.44` so với `v4.12.34.56`)
- **Highlights chính:**
  - **MCP Server thế hệ mới:** Hợp nhất từ 33 tools thành **14 consolidated low-token tools** (`6` read-only, `8` mutating), bổ sung **4 XML schema resources**, **15 on-demand `docs://` guides**, **9 built-in prompt playbooks**, **Solution REA** (Managed → Unmanaged), multi-env `.env`, startup `DRY_RUN`, interactive MCP Elicitation + 2FA, Envelope v2 auto-backup & undo, 5,000-row bulk upsert, `--export-skills`, và hướng dẫn chuẩn [README.MCP.md](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/master/README.MCP.md).
  - **CLI (`devkit`):** Thêm **`devkit ai init`** (bootstrap 1 lệnh cho 5 AI clients: Antigravity, Codex, Claude Code, ZCode, GitHub Copilot + managed `AGENTS.md` + `devkit-*` skills); gộp toàn bộ `DynamicsCrm.DevKit.Tool` vào `devkit tool` (`doc`, `doc-code`, `nuglify`, `coverage-to-xml`, `solution-layer`); bổ sung `new-project`, `new-item`, `pcf`, `auth cert`, 11 phương thức auth + Sovereign Cloud auto-detection + cross-platform MSAL cache.
  - **Visual Studio Extension (VS 2022 & VS 2026, `amd64` & `arm64`):** 14 Project Templates (mới: `14. Dataverse Test Project` với `DataverseFakes.Community`), 17 Item Templates + `DevKit Report` (mới: `17. C# Dataverse Test Class`), hỗ trợ **Use project `.env`** trong Connection Dialog, Report Dataset Manager.
  - **Visual Studio 2019 Lite VSIX (`DynamicsCrm.DevKit.2019`):** Đóng gói bản `4.44.44.44` dành cho team thiết kế SSRS Report trên VS 2019.
  - **Roslyn Analyzers (`DynamicsCrm.DevKit.Analyzers`):** 21 rules `DEVKIT1001`–`DEVKIT1021` trên `netstandard2.0`.
- **Breaking Changes / Migration Notes:**
  - `DynamicsCrm.DevKit.Tool` ngừng phát hành gói riêng — người dùng chuyển sang `devkit tool ...` trong `DynamicsCrm.DevKit.Cli`.
  - MCP tool names đã hợp nhất thành 14 tools (dẫn link [MCP Tools Migration Map](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/MCP-Tools)).
- **Quick Install & SHA256 Checksums.**

---

### Mục 4: Upload lên NuGet.org sao cho chuẩn 100% trong 1 lần?

#### A. Đúng 2 gói cần upload
1. `v5\Published\4.44.44.44\DynamicsCrm.DevKit.Cli.4.44.44.44.nupkg`
2. `v5\Published\4.44.44.44\DynamicsCrm.DevKit.Analyzers.4.44.44.44.nupkg`

> **Nhắc lại:** KHÔNG upload `DynamicsCrm.DevKit.Tool.4.44.44.44.nupkg`.

#### B. Cách upload khuyến nghị (An toàn tuyệt đối cho release quan trọng)
- **Cách 1 — NuGet.org Web Portal (Khuyến nghị nhất):**
  1. Truy cập `https://www.nuget.org/packages/manage/upload` (đăng nhập tài khoản owner `PhuocLe`).
  2. Chọn từng file `.nupkg` một.
  3. **Tận dụng màn hình Verify/Preview của NuGet.org trước khi bấm Submit:**
     - Soi kỹ **Package ID**, **Version (`4.44.44.44`)**, **License**, **Icon**, **Project/Repository URL**, **Description**, **Tags**, và **xem trước bản render README**.
     - Nếu thấy bất kỳ lỗi nào (typo, broken image, sai placeholder `xxxx.yy.zz`) → bấm **Cancel**, sửa và rebuild mà **chưa làm "cháy" version `4.44.44.44`**!
  4. Mọi thứ hoàn hảo → bấm **Submit**.
- **Cách 2 — `dotnet nuget push` (khi dùng API key):**
  ```powershell
  dotnet nuget push "v5\Published\4.44.44.44\DynamicsCrm.DevKit.Cli.4.44.44.44.nupkg" `
    --api-key "<NUGET_API_KEY>" `
    --source "https://api.nuget.org/v3/index.json"

  dotnet nuget push "v5\Published\4.44.44.44\DynamicsCrm.DevKit.Analyzers.4.44.44.44.nupkg" `
    --api-key "<NUGET_API_KEY>" `
    --source "https://api.nuget.org/v3/index.json"
  ```
  *(Nếu dùng CLI, lưu ý push xong là ăn ngay không có màn hình preview, nên bắt buộc phải làm thật kỹ bước Artifact Inspection Gate ở Mục 1 trước!)*

#### C. Kiểm tra sau khi push (~5–15 phút để NuGet.org validate & index)
1. Mở kiểm tra live:
   - `https://www.nuget.org/packages/DynamicsCrm.DevKit.Cli/4.44.44.44`
   - `https://www.nuget.org/packages/DynamicsCrm.DevKit.Analyzers/4.44.44.44`
2. Bấm thử các link quan trọng trong tab README trên NuGet.org (đặc biệt link `README.MCP.md` và link Wiki).
3. Test cài trực tiếp từ NuGet.org (không dùng local source):
   ```powershell
   dotnet tool update -g DynamicsCrm.DevKit.Cli --version 4.44.44.44 --no-cache
   devkit --version
   devkit mcp --tools
   devkit ai init --help
   ```
   > **Bonus check:** `UpdateChecker` trong CLI đọc version mới nhất từ `https://api.nuget.org/v3/index.json` (bỏ qua prerelease). Khi `4.44.44.44` live trên NuGet.org, người dùng bản `4.12.34.56` sẽ tự động thấy thông báo update lên `4.44.44.44`.
4. *(Tuỳ chọn — rất nên làm)* Trên trang quản lý gói cũ `DynamicsCrm.DevKit.Tool` trên NuGet.org → vào tab **Deprecation** → đánh dấu **Deprecated (Legacy)**, chọn Alternative Package là `DynamicsCrm.DevKit.Cli`, ghi chú: *"Merged into DynamicsCrm.DevKit.Cli (`devkit tool`)."*

---

### Mục 5: Upload lên Visual Studio Marketplace (VSIX Store) sao cho chính xác?

#### A. Đúng 1 file cần upload
- `v5\Published\4.44.44.44\DynamicsCrm.DevKit.Vsix.4.44.44.44.vsix`
- **KHÔNG upload** `DynamicsCrm.DevKit.Vsix.2019.4.44.44.44.vsix` (chỉ phát hành ở GitHub Releases).

#### B. Kiểm tra định danh trước khi upload
- **Publisher Portal:** `https://marketplace.visualstudio.com/manage/publishers/PhuocLe`
- **Extension item:** `PhuocLe.DynamicsCrmDevKit`
- **Identity Id bên trong `.vsix`:** `PL.DynamicsCrm.DevKit.B1629928-D42A-4437-ACFD-D0E417F5FA22` *(khớp 100% với bản đang live — nếu lệch sẽ tạo extension mới hoặc bị từ chối)*
- **Version:** `4.44.44.44` *(lớn hơn `4.12.34.56`)*
- **Supported Visual Studio:** VS 2022 (`17.x`) & VS 2026 (`18.x`), cả `amd64` và `arm64` (`[17.0,19.0)`).

#### C. Quy trình cập nhật & xử lý "bẫy" Overview / README trên VS Marketplace
Khác với NuGet.org, **file `.vsix` không tự đẩy `README.md` lên phần Overview của Visual Studio Marketplace**. Khi upload `.vsix` mới trên Publisher Portal:

1. Chọn **Edit** trên extension `DynamicsCrm.DevKit`.
2. Chọn **Upload new VSIX** → tải lên `DynamicsCrm.DevKit.Vsix.4.44.44.44.vsix`.
3. **Cập nhật phần Overview (Markdown)** trên Marketplace Portal — kiểm tra 3 bẫy dễ gặp nhất:
   - **Bẫy 1 — Placeholder ngày build:** Nếu copy từ `v5/DynamicsCrm.DevKit.Vsix/README.md` trên đĩa sau khi script chạy xong, banner đang là `Build: xxxx.yy.zz HH.mm.ss` → **bắt buộc đổi thành `Build: 31.12.2026 23.59.59`**.
   - **Bẫy 2 — Relative links:** `v5/DynamicsCrm.DevKit.Vsix/README.md` đã được sửa sạch relative link sang URL GitHub tuyệt đối. Nếu aP ghép thêm hình ảnh từ root `README.md`, nhớ dùng `https://raw.githubusercontent.com/phuocle/Dynamics-Crm-DevKit/master/v5/images/...`.
   - **Bẫy 3 — Nội dung Overview lệch với bản mới:** Đảm bảo Overview thể hiện đủ các con số mới của `4.44.44.44` (**14 project templates**, **17 item templates + DevKit Report**, **VS 2022 & VS 2026 amd64/arm64**, **project `.env`**, **Report Dataset Manager**, và nhắc đến CLI/MCP + `devkit ai init`).
4. Kiểm tra các field metadata trên portal: **Categories**, **Tags** (có `Dataverse`, `Dynamics 365`, `Power Platform`), **Repository URL**, **Q&A / Support**.
5. Bấm **Save & Upload** → chờ trạng thái chuyển từ *Verifying* sang *Public* (~5–15 phút).

#### D. Kiểm tra sau khi Marketplace live
1. Mở `https://marketplace.visualstudio.com/items?itemName=PhuocLe.DynamicsCrmDevKit` (ở tab ẩn danh để tránh cache):
   - Version hiển thị đúng **`4.44.44.44`**.
   - Works with hiển thị **Visual Studio 2022, 2026** (x64 & ARM64).
   - Overview render đẹp, không có ảnh vỡ, không có `xxxx.yy.zz`, không có link 404.
2. Mở Visual Studio 2022 / 2026 → `Extensions` → `Manage Extensions` → xác nhận thấy bản cập nhật `4.44.44.44` và cài thử thành công.

---

## 3. Bảng tổng kiểm tra toàn bộ hệ thống `README.md` (5+1 file)

| File nguồn trong Repo | Hiển thị ở đâu? | Cơ chế thay `Build:` | Trạng thái hiện tại |
|---|---|---|---|
| `README.md` (repo root) | Trang chủ GitHub (`master`) | Cố định `31.12.2026 23.59.59` | **Đã cập nhật** (`devkit ai init`, `--export-skills`, thống nhất `23.59.59`). |
| `README.MCP.md` (repo root) | GitHub (`master`) + link từ NuGet CLI README | Chỉ có Version `4.44.44.44` | **Đã cập nhật** (`devkit ai init`, `--export-skills`). |
| `v5/DynamicsCrm.DevKit.Cli/README.md` | **NuGet.org (`DynamicsCrm.DevKit.Cli`)** + GitHub | Tự động thay lúc pack → restore trong `finally` | **Đã cập nhật** (`ai` command, `devkit ai init`, `--export-skills`; còn nguyên `xxxx.yy.zz HH.mm.ss`). |
| `v5/DynamicsCrm.DevKit.Analyzers/README.md` | **NuGet.org (`DynamicsCrm.DevKit.Analyzers`)** + GitHub | Tự động thay lúc pack → restore trong `finally` | **Đạt** (21 rules `DEVKIT1001`–`DEVKIT1021`, absolute links, còn nguyên `xxxx.yy.zz HH.mm.ss`). |
| `v5/DynamicsCrm.DevKit.Vsix/README.md` | GitHub + nguồn để copy lên **VS Marketplace Overview** | Tự động thay lúc build → restore trong `finally` *(không tự đóng vào Marketplace Overview)* | **Đã sửa** relative link → URL tuyệt đối; nhớ thay `xxxx.yy.zz HH.mm.ss` khi dán lên Marketplace. |
| `v5/DynamicsCrm.DevKit.Vsix.2019/README.md` | GitHub (`master`) | Cố định `31.12.2026 23.59.59` | **Đạt** (`4.44.44.44`, `31.12.2026 23.59.59`, absolute links). |

---

## 4. Checklist thực thi nhanh ngày Release (In-Order Go/No-Go)

### Bước 0 — Chuẩn bị & Freeze trên `v5.5`
- [x] Commit `devkit ai init` + unit tests (`4c1502e92`, `ef9f45e2c`).
- [x] Đồng bộ `README.md`, `README.MCP.md`, `v5/DynamicsCrm.DevKit.Cli/README.md`, `v5/DynamicsCrm.DevKit.Vsix/README.md`, và `v5/AGENTS.md`.
- [ ] Xóa file rác `results/101830/exports/s7_rdl/S7_Local_Test_Report.rdl` khỏi Git (nếu đồng ý dọn trước PR).
- [ ] Xóa file thừa `v5/Published/4.44.44.44/DynamicsCrm.DevKit.Tool.4.44.44.44.nupkg` trên đĩa.
- [ ] *(Tuỳ chọn)* Cập nhật `<PackageDescription>` / `<PackageTags>` trong `DynamicsCrm.DevKit.Cli.csproj` và rà soát 4 file config AI client trong `v5/`.
- [ ] Xác nhận `git status` trên `v5.5` sạch 100%, toàn bộ 21 file `dateReplacement` giữ nguyên `xxxx.yy.zz HH.mm.ss` và version `4.44.44.44`.

### Bước 1 — Build & Full Verification
- [ ] Chạy `Release-DynamicsCrm-DevKit.ps1 -Clean` → ra đủ 3 file trong `v5/Published/4.44.44.44/`.
- [ ] Chạy `Release-DynamicsCrm-DevKit-2019.ps1 -Configuration Release -Clean` → ra file thứ 4 (`Vsix.2019`).
- [ ] Chạy JS/TS unit tests + coverage (`06.Unit-Test-Fast.ps1`) → 100% pass.
- [ ] Chạy C# unit tests + coverage (`Run-Coverage.ps1`) → 4/4 suites pass.
- [ ] Kiểm tra `git status` sau build vẫn sạch 100% (không sót timestamp).
- [ ] **Soi ruột (ZIP inspect)** cả 4 file artifact (`Version=4.44.44.44`, `Build=31.12.2026 23.59.59`, không còn `xxxx.yy.zz`, đủ icon/license/README/templates).
- [ ] Ghi lại bảng SHA256 của 4 file.

### Bước 2 — PR `v5.5` → `master`
- [ ] `git push origin v5.5`.
- [ ] Mở Pull Request `v5.5` → `master`.
- [ ] Đợi CI `MCP token audit` xanh.
- [ ] Merge PR vào `master` (Option A: Merge commit hoặc Option B: Squash & merge).
- [ ] Kiểm tra `README.md`, `README.MCP.md`, và các link README trên GitHub `master` đều hiển thị đúng.

### Bước 3 — Tạo GitHub Release (Draft)
- [ ] Tạo Draft Release với tag `v4.44.44.44` trỏ vào `master`.
- [ ] Đính kèm đúng 4 file artifact + dán Release Notes + bảng SHA256.
- [ ] **Giữ ở trạng thái Draft** cho đến khi Bước 4 và Bước 5 hoàn tất.

### Bước 4 — Upload NuGet.org
- [ ] Upload `DynamicsCrm.DevKit.Cli.4.44.44.44.nupkg` (xem preview kỹ trước khi Submit).
- [ ] Upload `DynamicsCrm.DevKit.Analyzers.4.44.44.44.nupkg` (xem preview kỹ trước khi Submit).
- [ ] Chờ 5–15 phút, kiểm tra 2 trang package live, README render chuẩn, link không 404.
- [ ] Test cài trực tiếp từ NuGet: `dotnet tool update -g DynamicsCrm.DevKit.Cli --version 4.44.44.44 --no-cache` → `devkit --version` & `devkit ai init --help`.
- [ ] *(Tuỳ chọn)* Đánh dấu Deprecate gói `DynamicsCrm.DevKit.Tool` trên NuGet.org trỏ sang `DynamicsCrm.DevKit.Cli`.

### Bước 5 — Upload Visual Studio Marketplace
- [ ] Upload `DynamicsCrm.DevKit.Vsix.4.44.44.44.vsix` lên `PhuocLe.DynamicsCrmDevKit`.
- [ ] Cập nhật **Overview Markdown** trên Portal (đã thay `xxxx.yy.zz HH.mm.ss` → `31.12.2026 23.59.59` và 100% URL tuyệt đối).
- [ ] Chờ trạng thái *Public*, mở trang Marketplace (tab ẩn danh) kiểm tra version `4.44.44.44` và Overview.
- [ ] Kiểm tra cập nhật thử qua `Extensions > Manage Extensions` trong Visual Studio 2022/2026.

### Bước 6 — Publish GitHub Release & Hậu kiểm
- [ ] Bấm **Publish release** cho `v4.44.44.44` (đánh dấu *Latest release*).
- [ ] F5 kiểm tra lại toàn bộ badges ở đầu `README.md` trên GitHub `master` (VS Marketplace, NuGet CLI, NuGet Analyzers).
- [ ] Giữ `v5/Published/4.44.44.44/` ở local làm bản lưu trữ (đã nằm trong `.gitignore`, không commit).
- [ ] Khi bắt đầu chu kỳ phát triển tiếp theo: tạo nhánh mới từ `master` và dùng `Change-Version.ps1` nếu chuyển sang số version mới.
