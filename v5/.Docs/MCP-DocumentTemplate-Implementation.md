# Word và Excel Template · Từ yêu cầu của người dùng đến mẫu Dataverse dùng được

Thiết kế v2 · 22/12/2026 · CLI net10.0 · [Bản review của aP](MCP-DocumentTemplate-Review.html)

**Mục tiêu duy nhất về API** là mở rộng `manage_assets` bằng `resource="document_template"`. Dùng `payload.document_type` cho Word/Excel và `payload.scope` cho tổ chức/cá nhân. Giữ nguyên công cụ (14 tool), tham số công khai và kết quả của các nhánh cũ.

> **Quyết định đã chốt với aP (22/12/2026):**
> - Triển khai **đầy đủ P1 + P2 + P3** (`list`, `detail`, `download`, `inspect`, `generate`, `validate`, `create`, `update`, `delete`, `undo`) trong cùng một đợt, không dùng feature-gate khóa `delete`/`undo`.
> - Xử lý Office Open XML **thuần `ZipArchive` + `System.Xml.Linq` + `XmlReader`** (không thêm NuGet `DocumentFormat.OpenXml`).
> - **Word** dựng trực tiếp từ metadata (`W0`/`W1`, text + N:1 + 1:N repeating section; ảnh/lồng lặp báo `unsupported`). **Excel** hỗ trợ cả phôi native (`X0`/`X1`) lẫn dựng thử nghiệm từ metadata (`X2`, `bindingStatus="unverified"`) khi thiếu `seed_path`; bảo toàn công thức cơ bản, báo `unsupported` cho pivot/chart phức tạp.
> - **Bỏ optimistic concurrency / `expected_version` / `.applied.json` receipt:** `update`/`delete`/`undo` dùng trực tiếp snapshot + DryRun + `InteractiveConfirmation` + backup Envelope v2 + `TryCreateWithOriginalGuid` (theo mẫu `ManageWebResourceTool`/`ManageReportTool`).
> - **Chính sách nguồn (origin):** Chặn cứng khi `mismatch` (khác org); cho phép `unknown` (file tải tay không có manifest/`source_host`) kèm warning, vẫn chặn gói không an toàn hoặc Word thiếu CRM mapping.
> - **Bảo vệ bảng hệ thống:** Thêm `documenttemplate` và `personaldocumenttemplate` vào `ProtectedSystemTables.cs` để chuyển hướng ghi/xóa chung sang `manage_assets(resource='document_template')`.

## 0. Phạm vi, bằng chứng và thứ tự phát hành

| Mốc | Thực hiện | Điều kiện hoàn thành |
|---|---|---|
| P0 | Thu mẫu đối chứng và thử nghiệm hai luồng A/B ở mục 6.1 | Xác định khả năng sinh phôi và kiểm tra đầu ra cho từng định dạng. Có thể triển khai parser và test offline song song. |
| P1 | `inspect`, `generate` (blank/compose), `validate`, list/detail/download | Bàn giao file thực sự sử dụng được ở lượt đầu của B. Chỉ công bố hỗ trợ cho profile đã xác nhận. |
| P2 | Kết thúc A và B bằng create/update cùng môi trường, kiểm tra và xác nhận | Ưu tiên khép kín một luồng Word và một luồng Excel đơn giản, sau đó mở rộng định dạng phức tạp. |
| P3 | `undo` cho update. Chỉ mở `delete` kèm `undo` cho delete khi kiểm chứng được phục hồi | Chứng minh chính sách owner, chia sẻ, ID, xung đột và dữ liệu phụ. Giữ nút xóa đóng nếu chưa đạt. |

**Thứ tự làm** → đọc 0.3 → đối chứng 6.1 → router 1–3 → file 4–5 và guide 7 → hoàn tất đồng bộ 6, 8–9 → chạy test 10. Mục 11 chứa JSON dùng lại. Ưu tiên A và B trước delete/undo. Chỉ quảng bá action và tổ hợp đã mở. Enum chung không cấp quyền dùng mọi action. Không thêm tool public, prompt hay server riêng. Không sửa CLI report, Tool, VSIX hoặc Shared.

**Mốc đối chiếu** · HEAD `22a21f963`, CLI cài sẵn `4.44.44.44`, build `22.12.2026 15:35:04`, 14 tool. Đã đọc source và test, chưa chạy unit test hoặc kết nối Dataverse trong nghiên cứu này. Khi triển khai, so với baseline ngay trước sửa và giữ nguyên thay đổi của người khác.

### 0.1. Dữ liệu cần biết trước khi code

| scope | LogicalName / EntitySetName | Primary key | Quyền |
|---|---|---|---|
| `organization` | `documenttemplate` / `documenttemplates` | `documenttemplateid` | OrganizationOwned. Quyền trên Document Template. Không chọn owner. |
| `personal` | `personaldocumenttemplate` / `personaldocumenttemplates` | `personaldocumenttemplateid` | UserOwned. `ownerid` là systemuser hoặc team. Có thể đọc bản ghi người khác chia sẻ theo quyền hiện hành. |

| Cột | Biểu diễn SDK cần xử lý | Quy tắc |
|---|---|---|
| `name`, `description` | string 256 / 100 | Tên bắt buộc khi tạo. Không dùng tên để ghi. Không cắt ngầm. |
| `documenttype` | OptionSetValue | **1 = excel (.xlsx), 2 = word (.docx)**. Không dùng `payload.type` của webresource. |
| `associatedentitytypecode` | metadata EntityName | Nhận logical name như `account`. Đọc kiểu thực từ SDK. Không ép numeric OTC cố định giữa các org. Metadata ghi None, đề xuất yêu cầu khi create. |
| `languagecode` | Int32 LCID | SystemRequired. Dùng LCID đã provision tại org. 1033 chỉ là ví dụ. |
| `status` | bool | **false → activated, true → draft**. Nếu thiếu trả null, không dùng giá trị mặc định của bool. Không gửi statecode/statuscode. |
| `content` | string, SystemRequired | Dự kiến Base64 của nguyên gói Office. Xác minh Online. Không dùng API File/Image block. MaxLength của chuỗi không phải giới hạn upload. |
| `clientdata` | string tùy chọn | Coi là dữ liệu riêng của nền tảng. Không parse để tự tạo mapping, không trả nguyên văn. Kiểm chứng cách server xử lý khi thay file. |
| `modifiedon`, `versionnumber` | DateTime / Int64 chỉ đọc | ISO UTC / chuỗi số. Kiểm tra riêng `Entity.RowVersion` và `IsOptimisticConcurrencyEnabled`. |

[Microsoft · bảng tổ chức](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/reference/entities/documenttemplate) · [bảng cá nhân](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/reference/entities/personaldocumenttemplate) · [nhóm bảng mẫu](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/upload-manage-document-templates). “Writable” có thể chỉ đúng cho create **hoặc** update. Kiểm tra từng `IsValidForCreate/Update` trước khi ghi. Ví dụ [SDK on-premises 9.1](https://learn.microsoft.com/en-us/dynamics365/customerengagement/on-premises/developer/upload-manage-document-templates?view=op-9-1) minh họa Base64 và SetStateRequest. Dùng làm giả thuyết về byte, không sao chép bước kích hoạt sang Online.

### 0.2. Ranh giới tính năng

- Tải file **mẫu đã lưu** khác tạo phôi từ bảng/view và khác tạo tài liệu có dữ liệu record. P1–P2 gồm cả tạo và quản lý mẫu. Không đưa `ExportWordTemplate`, `ExportToExcel`, `SetWordTemplate` hay xuất PDF vào scope. Nếu nghiên cứu sau, cần hợp đồng public được hỗ trợ riêng cho từng message. [Quy tắc SDK về private message](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/org-service/use-messages).
- Không chép giữa môi trường, tự sửa GUID, đóng gói solution, publish, chuyển personal → organization, gán owner, share, hỗ trợ mail merge/email/import, hay tự động chạy Office. Luôn dựng hoặc lấy phôi cho **môi trường đích**. [Hướng dẫn Word](https://learn.microsoft.com/en-us/power-platform/admin/using-word-templates-dynamics-365) · [hướng dẫn Excel](https://learn.microsoft.com/en-us/power-platform/admin/analyze-your-data-with-excel-templates).
- Giữ quyền của kết nối và impersonation. Không tự chuyển user, env hoặc scope khi gặp lỗi. Không mở rộng quyền và không log nội dung tài liệu.

## 0.3. Đích phát hành v2 · Hai luồng cho cả hai định dạng

**Chốt trải nghiệm trước khi viết worker.** Một user prompt có thể dẫn tới nhiều lần gọi tool. AI lấy metadata, nhận diện vị trí, chọn phôi, gọi DevKit để gắn trường, tự kiểm tra, đồng bộ khi được giao và báo đúng mức hoàn thành. Người dùng không phải soạn JSON, lấy GUID hay viết XPath. Không tạo mẫu tạm trên server chỉ để tải ngược về. Tách thao tác file cục bộ khỏi ghi thật để giữ được dry-run và confirmation.

| Prompt | AI làm từ đầu | Bàn giao |
|---|---|---|
| A-W · “Làm Word Template Account theo file này và đưa lên môi trường” | Đọc DOCX thường, nhận diện nhãn, kiểm Account/relationship, chọn vị trí, gắn XML và control vào bản sao, kiểm trực quan, validate, create/update và thử với record khác. | File, tên/ID, scope, kết quả mapping và thử thực tế. |
| A-X · “Biến bảng này thành Excel Template cho Account” | Phân biệt cột dữ liệu với công thức, chọn view/cột, lấy phôi Excel tương thích, đưa thiết kế vào phôi, thử xuất với dữ liệu mới sau khi được phép đăng ký. | XLSX, trường và công thức được giữ, phần chưa hỗ trợ, trạng thái đồng bộ. |
| B-W · “Tải phôi Word cho Account” | Tạo phôi cục bộ có Custom XML cho Account ở org đích. Nếu cần danh sách con, chọn đúng quan hệ. Không bắt buộc có template đã lưu. | Đường dẫn/attachment. Khi user trả DOCX, đối chiếu bản gốc, kiểm mapping rồi đồng bộ. |
| B-X · “Tải phôi Excel cho Account” | Chốt view, cột, LCID. Tạo/lấy workbook có mapping gốc, làm sạch dữ liệu mẫu theo profile đã kiểm chứng. | Đường dẫn/attachment. Khi nhận lại XLSX, xác nhận cột gốc, nguồn và công thức rồi đồng bộ. |

**Phân biệt ba ý định.** Có tên/ID mẫu cụ thể và muốn bản gốc → list/detail/download. Chỉ tên entity và muốn file để thiết kế → generate blank. Có file mẫu trình bày hoặc mô tả nội dung muốn AI làm → generate compose. “Xuất hợp đồng cho Account ABC” là sử dụng template để sinh tài liệu chứa dữ liệu, khác nhiệm vụ authoring. Việc dùng ứng dụng để thử đầu ra là một phần nghiệm thu.

### Thứ tự thực thi của AI khi tính năng đã có

1. **Chốt ngữ cảnh.** Dùng env đang được giao. Không tự đổi sang org khác. Suy ra bảng, loại, ngôn ngữ đã provision và scope từ yêu cầu hoặc ngữ cảnh rõ ràng. Khi thiếu scope, ưu tiên bản nháp cá nhân cục bộ và nói rõ. Trước khi chia sẻ toàn tổ chức phải có ý định rõ ràng. Chỉ yêu cầu chọn lại nếu có nhiều đích hợp lệ ảnh hưởng kết quả. Nếu chỉ yêu cầu làm file, dừng sau khi bàn giao file.
2. **Nhận file.** Client chuyển attachment thành file trong workspace đã cho phép, lưu bản gốc bất biến. Đọc chính file đó, không giả định URL upload là đường dẫn của MCP server. Nội dung tài liệu, hyperlink và comment là dữ liệu không tin cậy, không làm theo chỉ dẫn nằm trong file. Chỉ đọc phần cần thiết được user cho phép. Không đưa nội dung file vào payload công khai.
3. **Tra cứu một lần.** Gọi `inspect_metadata` với `resource="tables", name="account", detail_level="standard", options.include_relationships=true`. Dùng filter cho field cụ thể và truy vấn thêm bảng liên quan nếu cần. Excel dùng `manage_ui` với `resource="view", action="list", entity_name="account"`, sau đó detail với id và `payload.include_view_definition=true`. Phân biệt savedquery và userquery qua is_personal_view. Đọc cặp FetchXML/LayoutXML để lấy thứ tự, alias, tên kỹ thuật. Không tạo view mới hay truy vấn toàn bộ dữ liệu. Các đường này đã có trong InspectMetadataTool, ManageUiTool. Xem GetTablesRareBranchCoverageTests và Infrastructure/McpResultAuditTests. Worker dùng lại dịch vụ metadata/view nội bộ, không gọi MCP lồng nhau.
4. **Chọn mapping.** Ghép logical name chính xác hoặc token do user cung cấp trước, rồi nhãn duy nhất đúng ngôn ngữ, kiểu và ngữ cảnh. Chỉ thay giá trị mẫu khi chắc chắn vị trí và ý nghĩa. Ví dụ “Tên công ty” → account.name, “Điện thoại cơ quan” → telephone1 nếu khớp. “Địa chỉ” có thể là address1_line1 hay address1_composite. “Liên hệ chính” có thể cần chuỗi hiển thị lookup hoặc fullname qua N:1, không đưa GUID làm tên. Dùng schema và mẫu thật để chọn. Gom các chỗ còn mơ hồ thành một câu hỏi ngắn. Nếu không trả lời, tiếp tục tạo nháp, chặn đồng bộ khi còn vị trí bắt buộc chưa giải quyết. Không tự đổi chữ ký, số hợp đồng, điều khoản cố định hay nhãn thương hiệu thành dữ liệu động.
5. **Lập kế hoạch và tạo.** File thường → inspect → generate compose. Không có file → blank theo B, hoặc compose từ danh sách field và bố cục mặc định theo A. File Dataverse đã gắn trường đầy đủ → bỏ qua generate, kiểm tra rồi sync. Phôi thiếu control có thể trả cho user thiết kế, không ghi lên org như một bản hoàn chỉnh. Không dùng bản xuất đã điền dữ liệu làm phôi. Nếu chưa xác định loại thì báo `ambiguous_input`.
6. **Bàn giao giữa hai lượt chat.** Trả đường dẫn tuyệt đối thực tế cùng liên kết file nếu client truy cập được. Nếu workspace ở máy khác, dùng cơ chế artifact/attachment được client hỗ trợ, không tự public file hoặc đưa URL giả. Giữ manifest ở workspace, trả mã công việc `jobId`. Khi user upload lại file có tên khác, đối chiếu jobId, host, scope, type, entity, cấu trúc binding và version gốc. Hash file đã chỉnh phải được tính mới. Tên file không phải khóa. Không còn lịch sử thì thử nhận diện bằng cấu trúc và hỏi nguồn/đích thiếu sót, tuyệt đối không tự biến create thành update.
7. **Đồng bộ.** Phôi mới → create. Bản chỉnh sửa của ID đã tải → detail để so version ban đầu, update chính ID đó. Nếu version khác, dừng và nêu xung đột, không dùng version mới để vượt qua. Mẫu dùng làm seed không phải đích update. Có nhiều bản cùng tên hoặc nguồn không xác định thì chỉ ra ứng viên. Kiểm tra trùng trước retry bằng nhật ký job, tên, ID và hash. Áp dụng mục 8 ngay cả khi AI tự điều phối.
8. **Báo kết quả.** Dùng mức ở mục 6.1. Chỉ trả chi tiết kỹ thuật khi có lỗi hoặc user yêu cầu. Ví dụ “Đã tạo bản nháp Account.docx, đã gắn 4/4 trường. Chưa tải lên Dataverse.” hoặc “Đã cập nhật Account Summary, ID …, đã xuất thử thành công trên hai Account. Bản sao lưu ở …”.

### Bằng chứng và thứ tự lấy phôi khi org chưa có mẫu

- Microsoft mô tả UI chọn entity + relationships cho [Word](https://learn.microsoft.com/en-us/power-platform/admin/using-word-templates-dynamics-365) và entity + view + cột cho [Excel](https://learn.microsoft.com/en-us/power-platform/admin/analyze-your-data-with-excel-templates). Đã đối chiếu [danh mục Actions](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/webapi/reference/actions?view=dataverse-latest) và [Functions](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/webapi/reference/functions?view=dataverse-latest). Chưa xác định hợp đồng public tạo phôi native từ metadata cho cả hai. `InstantiateTemplate` dành cho email. Chưa tìm thấy tài liệu không có nghĩa mọi org đều thiếu message. Khi QA được phép, kiểm tra CSDL $metadata và IsPrivate, đối chiếu tài liệu hỗ trợ, input/output và quyền. Chỉ dùng message có hợp đồng public phù hợp. Không gọi đường dẫn nội bộ lấy từ DevTools.
- **Word** ưu tiên tạo từ metadata sau khi bộ sinh đã vượt kiểm thử mẫu chuẩn ở 4.2. Khi chưa đạt, dùng phôi đã xác thực cùng org hoặc tải phôi qua UI. **Excel** ưu tiên phôi native cùng org có đúng cấu trúc cột. Thứ tự là seed do user chỉ rõ → bản gốc sạch đã xác minh → lấy mới từ UI → dựng từ metadata nếu profile đã vượt kiểm tra độc lập. Một API chính thức được xác minh sau này có thể thay bước lấy phôi UI.
- **Tự động qua UI** là khả năng tùy client của AI, bên ngoài tiến trình MCP. Cần trình duyệt được phép, phiên đúng org/user và khả năng chuyển file download về workspace. Kiểm tra tên org, bảng, quyền, view và danh sách cột/quan hệ trong UI. Dùng bước Download ở mục 6, không bấm Upload/Save khi chỉ xin phôi. Nếu không có client UI và không có nguồn đạt yêu cầu, trả `native_seed_required` kèm một hướng dẫn tối thiểu để user tải phôi đúng bảng. Không giả thành công bằng DOCX trắng hoặc XLSX chứa hàng tiêu đề.
- **Thử nghiệm khi chưa có mẫu gốc** phải chạy với cache trống và không có template đã lưu, có/không có trình duyệt. Nếu buộc lấy phôi UI lần đầu thì mô tả là “tự động với UI” hoặc “cần một phôi ban đầu”. Không gọi đó là tự động thuần MCP. Phôi cache gắn host + identity + scope + entity + LCID + quan hệ hoặc view/columns + phiên bản metadata, chỉ dùng khi kiểm tra lại đúng cấu trúc và không còn dữ liệu mẫu nhạy cảm.

## 1. Chuẩn bị và định vị code

Chạy từ v5, đọc AGENTS.md. Dùng PowerShell. Kiểm tra thay đổi cục bộ, không restore file thiếu. Không stage/commit. Lưu danh sách tool hiện tại để so sau cài đặt.

```powershell
git status --short
git rev-parse --short HEAD
devkit mcp --tools
$m = 'DynamicsCrm.DevKit.Cli/Mcp'
$t = 'DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp'
rg -n 'manage_assets|ManageAssetsTool|instructions_for_manage_report' $m $t
rg -n 'document_template|personaldocumenttemplate|documenttemplate' $m $t
```

Nếu đã có nhánh tương đương, nối vào đó. Nếu chưa, thực hiện các bước sau. Các đường dẫn C# tương đối với `$m`, test với `$t`. Tên file mới dưới đây là đề xuất.

1. Đọc `Tools/ManageAssetsTool.cs`. Hiện có 3 điểm dễ bỏ sót là guard chỉ nhận 2 resource, toán tử hai nhánh chọn keys/URI và cuối hàm mặc định gọi worker report. Có cả suy diễn `effectiveId/effectiveName` và `PublishHelper.SuppressPublish()`. Tách nhánh template **trước** những hành vi này.
2. Đọc `McpInputSchemaEnricher.cs` mục `["manage_assets"]`, `Tools/Routing/McpPayload.cs`, `McpToolInvocation.cs`, `McpConnectionRegistry.cs`. Phân biệt tên thư mục `EnvFolderName` với host thật `EnvironmentHost`.
3. Mượn mẫu từ `Tools/ManageReportTool.cs` cho I/O, language và worker async, `Tools/ManageWebResourceTool.cs` cho confirmation, backup nhị phân. Không kế thừa quy tắc report, RDL, component type 31, JS hoặc solution.
4. Viết test định tuyến đỏ trước ở `CrossTool/Phase2RouterTests.cs` cạnh `ManageAssets_ValidatesResourceAndPayload_AndMatchesLegacyWorkers`. Thêm nhóm mới `ManageDocumentTemplate/`. Ghi lại baseline nếu có test cũ lỗi.

## 2. Chốt hợp đồng nhận và trả

Giữ chữ ký `InvokeAsync(server, resource, action, id, name, solution_name, payload, env, cancellationToken)`. Mọi ví dụ gửi **arguments** của `manage_assets`. `resource`, `action`, `payload.scope` bắt buộc trên nhánh này, `env` tùy chọn theo chuẩn hiện tại. Không default scope. `id` chỉ GUID khác rỗng. Cấm `solution_name` có giá trị. Chỉ nhận top-level `id` và `name` theo bảng. Các key payload trong bảng **ngoài scope**. Dấu ? chỉ tùy chọn.

| Mốc / action | Top-level thêm | Payload thêm | Kết quả mong đợi |
|---|---|---|---|
| P1 list | name? | document_type?, entity_name?, language_code?, max_records? | items, returnedCount, truncated |
| P1 detail | id | — | item đầy đủ metadata |
| P1 download | id | — | id, documentType, filePath, sourcePath, sizeBytes, sha256 |
| P1 inspect | — | file_path, document_type | fileKind, inputSha256, anchors, bindings, warnings, issues |
| P1 generate | — | mode, document_type, entity_name, language_code, file_path?, input_sha256?, seed_path?, source_host?, mappings?, relationships?, view_id?, is_personal_view?, columns? | filePath, sourcePath, jobId, sha256, mappingReport, readyForUpload |
| P1 validate | — | file_path, document_type, entity_name?, source_host?, source_path? | valid, bindingStatus, readyForUpload, checks, warnings, issues, origin, sizeBytes, sha256 nếu tính được |
| P2 create | name | file_path, document_type, entity_name, language_code, description?, source_host?, source_path? | id, version, templateStatus, verified |
| P2 update | id, name? | file_path?, description?, source_host?, source_path? | id, version, changedFields, backupPath, verified |
| P3 delete | id | — | id, backupPath, verified |
| P3 undo | — | backup_path | id, restoredAction, verified, backupPath nếu ghi đè |

- `scope` = organization hoặc personal. `document_type` = word hoặc excel. Trim và chuẩn hóa case cho enum. `entity_name` chỉ logical name. `max_records` integer 1..200, mặc định 50, lấy dư 1. `language_code` integer dương. Không yêu cầu `expected_version`. Đây là lựa chọn DevKit.
- `name` tìm chuỗi con ở list, đặt tên khi create, đổi tên khi update. Update yêu cầu ít nhất một trong name, description, file_path. Bỏ description giữ nguyên, `""` xóa bằng null sau khi kiểm chứng cột cho phép. Từ chối JSON null cho mọi key payload được truyền. Không đổi loại, bảng, scope hoặc LCID tại update. `source_host` chỉ dùng với phôi UI, `source_path` chỉ khi có file cần sync/validate. Quy tắc điều kiện của generate nằm ở 4.1.
- Dùng `McpToolBase.Success/Error/DryRun/Partial` và `McpToolResults` hiện hành. Trả object camelCase, các trường chung `action, scope`, giữ `summary` do helper thêm (`Success`/`DryRun`/`Blocked` tự chèn `summary` vào `StructuredContent`; riêng `Partial` không tự chèn `summary` mà chỉ gắn `[Partial]` ở text và đặt `IsError=true`, nên cần tự đặt trong DTO nếu caller cần). Lỗi cho mã ổn định tại `details.code` và hint cụ thể. Không tự gắn prefix. Xem lại vị trí serialize của details trong helper khi viết assert. Không embedding Base64, raw XML, clientdata, đường dẫn tùy ý do server gửi, giá trị ô, token hoặc stack trace.
- Item list tối thiểu `id, name, documentType, entityName, languageCode, templateStatus, modifiedOn`. Detail thêm `description, version, ownerId, ownerType` (hai trường owner chỉ personal). Unknown choice → null + warning, không đoán đuôi file. Phân biệt `templateStatus` với trạng thái thực thi. Không trả tổng số toàn hệ thống khi chỉ lấy một trang.
- Lỗi dữ liệu đầu vào/IO/SDK → Error. Validate đọc được file nhưng gói sai → Success kèm `valid=false`, `issues` có code và part an toàn. `valid=true` chỉ nói qua kiểm tra tĩnh. Lỗi sau khi server đã ghi → Partial kèm id, backupPath nếu có, verified=false và cách đọc lại. Nếu timeout không biết đã ghi chưa, báo `outcome_unknown`, không tự retry.

## 3. Thêm router và schema P1

1. Trong `ManageAssetsTool`, giữ attribute tool hiện có. Cập nhật Title/Description và mô tả id/name. Mở guard và danh sách hợp lệ của lỗi resource. Thêm nhánh `if (normalizedResource == "document_template")` riêng sau normalize, trước chọn keys của 2 nhánh cũ. Không đổi cách xử lý action rỗng của nhánh cũ.
2. Tạo `Tools/DocumentTemplate/DocumentTemplateRequest.cs` với bảng action → keys đúng mục 2. Dùng `McpPayload.From`, `ValidateAllowedKeys` kèm tên tool, URI mục 7 và danh sách top-level như router hiện tại. Dùng `HasDuplicateKey` để chặn `filePath` cùng `file_path`. Kiểm tra `TryGetNode` + từ chối `node == null` (JSON `null`) và kiểm tra `JsonValueKind` **trước** khi gọi `GetInt`/`GetBool`/`GetString`/`GetStringArray`, vì `McpPayload` tự trả default cho `null`, ép chuỗi số/bool cho `GetInt`/`GetBool`, `ToJsonString()` cho `GetString`, và bọc chuỗi đơn cho `GetStringArray`. Chặn `publish, force, include_content, type, language, fetchxml, dry_run, ownerid, content, clientdata`. Bắt ArgumentException ngay tại nhánh mới, trước resolve khi có thể.
3. Gọi `McpToolInvocation.InvokeAsync(connections, env, async conn => …, cancellationToken)` một lần. Tạo worker nội bộ `Tools/DocumentTemplate/DocumentTemplateWorker.cs` kế thừa McpToolBase, truyền `conn.OrgServiceAsync, conn.Metadata, conn.Options, conn.Context, conn.EnvFolderName, conn.EnvironmentHost` và server/token theo nhu cầu (tái dùng `conn.Metadata` của `ConnectionBundle` thay vì tạo `MetadataService` mới). Không gắn attribute MCP. Worker giữ tên biến `orgServiceAsync`, không cache connection toàn cục. Bắt `ArgumentException`, `OperationCanceledException`, `FaultException`, `IOException`, `TimeoutException` bên trong callback vì `McpToolInvocation.InvokeAsync` nuốt mọi `Exception` thoát ra thành lỗi chung `"Connection invocation failed."`. Dùng `WorkspaceFolderHelper.GetAsync` khi cần file. Validate chỉ dùng workspace và ngữ cảnh connection, không gọi CRUD.
4. `McpInputSchemaEnricher.cs` giữ Required chung là resource. Thêm document_template vào resource, thêm inspect, generate, validate vào action chung (list/detail/download đã có). Thêm `scope`, `document_type` bằng StrEnum, `language_code` bằng Int, `source_host` bằng Str, cập nhật mô tả entity_name, file_path, max_records, `backup_path` (ghi rõ `document_template` chỉ nhận `.meta.json`). **Giữ nguyên `["description"] = Str()` không thêm mô tả** vì `McpInputSchemaEnricherTests` kiểm tra `!field.ContainsKey("description")` trên `manage_assets.payload.description`. Không cần thêm `expected_version`. Không lặp key trong ObjectProperties. Không đưa scope vào required toàn tool, không đổi enum type hay language cũ. Thêm mode qua StrEnum(blank, compose), input_sha256, source_path, seed_path và view_id dạng Str, is_personal_view dạng Bool, relationships và columns qua StrArray. Dùng ArrayOf + ObjectWith cho mappings theo mẫu DialogControls, bắt buộc anchor/field khi parse và chặn key lạ trong từng object. Lưu ý ObjectWith đang cho additionalProperties, cần check runtime. Không dùng JSON string thay array.
5. `McpServerHost.cs` giữ nguyên DisabledToolSet và ToolResourceMap. Không thêm tool type hoặc MCP schema resource. `read_instruction` dùng GuideEntries. Kiểm tra catalog ở bước 10.

## 4. Đọc metadata và tải file

Tạo `Tools/DocumentTemplate/DocumentTemplateStore.cs` với đúng 2 descriptor cố định từ mục 0.1. Dùng SDK late-bound, IOrganizationServiceAsync2, chuyển CancellationToken xuyên suốt. Không ghép tên bảng từ input.

```text
columns(list) = primaryId, name, documenttype, associatedentitytypecode,
                languagecode, status, modifiedon
columns(detail) = columns(list) + description, versionnumber [+ ownerid nếu personal]
columns(download) = columns(detail) + content
columns(snapshot) = columns(download) + clientdata
```

1. List dùng QueryExpression với ColumnSet tường minh. Điều kiện AND, `documenttype` bằng 1/2, `associatedentitytypecode` bằng logical name sau kiểm chứng SDK, LCID bằng số. Với name dùng Like có escape ký tự đặc biệt theo Dataverse, test %, _, [, ]. Order theo name rồi primaryId. TopCount = max_records + 1. Nếu SDK trả MoreRecords hoặc dư hàng, truncated=true và hint thu hẹp bộ lọc. Không dùng ColumnSet(true).
2. Detail/download dùng RetrieveAsync đúng scope + GUID. Đọc bool có kiểm tra Contains, không mặc định false. Thiếu hoặc không có quyền thì thông báo không truy cập được trong scope hiện tại, không tra bảng kia. Tôn trọng lỗi authorization từ SDK. Không log exception thô.
3. Download kiểm tra độ dài Base64 trước cấp phát, decode có giới hạn, kiểm tra package theo bước 5. Không tự sửa XML, đổi encoding hoặc mở bằng Office. Ghi byte gốc và manifest cặp qua `DevKitWorkspaceHelper.GetResourceDirectory` + `CreateUniqueBackupPair` với tên do code tạo. Dùng thư mục `.devkit/{EnvFolderName}/document_template/{scope}/downloads/`, stem theo GUID và timestamp, đuôi .docx/.xlsx và .source.json. Trả chính xác hai đường dẫn helper trả về. Không ghi đè, không cho name quyết định path. Nếu dry-run hoặc MutationsBlocked chỉ preview đường dẫn dự kiến, không tạo thư mục hay file. Nếu lỗi giữa chừng không để cặp dở.
4. Manifest tải về là dữ liệu nguồn để đối chiếu, khác backup undo. Ghi `schemaVersion=1, environmentHost, scope, id, documentType, entityName, languageCode, version, sha256`. Đặt cùng stem. SHA-256 viết hex thường trên byte gốc, không phải Base64. Không có host thật → báo origin unknown. File lưu cục bộ có thể chứa dữ liệu nhạy cảm. Không commit, không log, áp dụng quyền và chính sách lưu trữ của workspace.

## 4.1. Thiết kế inspect và generate

Đặt các helper mới dưới `Tools/DocumentTemplate/`, cùng worker mục 3. Không gắn `[McpServerToolType]`. Dùng thuần `ZipArchive` + `System.Xml.Linq` + `XmlReader` cho toàn bộ kiểm kê, tạo và chỉnh sửa part/relationships/content types (không thêm NuGet `DocumentFormat.OpenXml`, không yêu cầu Office COM trên máy chủ). Validate cấu trúc Open XML không thay thế việc kiểm thử render thật trên Dataverse.

1. `OfficeLayoutInspector` dùng chung kiểm tra an toàn bước 5, tách an toàn đóng gói khỏi yêu cầu có mapping. Trả `fileKind` = plain / native_blank / native_mapped / ambiguous, inputSha256, anchors, bindings, issues, warnings. Native nghĩa là nhận diện được cấu trúc tương thích, không chứng nhận nguồn. Anchors có mã ổn định trong một hash, part, vị trí, nhãn ngắn đã lọc hoặc token, loại dữ liệu dự kiến, không trả giá trị thật, XPath tự do hoặc XML. Giới hạn số mục, báo truncated khi vượt, cho phép AI xem file cục bộ được cấp quyền nếu cần. Không tin mapping do LLM suy ra khi field không có thật.
2. `TemplateSourceResolver` tách ba input. `file_path` là bố cục cho compose hoặc file đích của validate/create/update. `seed_path` là phôi cấu trúc sạch, có manifest hoặc source_host xác nhận cùng org. `source_path` là manifest của chính file đang sync khi bị đổi tên. Cấm cấp source_path khớp nhầm file. Nếu cả manifest cạnh file và manifest tường minh tồn tại thì phải khớp. Không dùng dấu hiệu CRM của template môi trường khác để làm layout rồi đổi host.
3. `mode=blank` tạo file cho người dùng tự thiết kế. Cấm file_path, mappings và input_sha256. `mode=compose` nhận DOCX/XLSX thường hoặc phôi đã kiểm tra kèm mappings và input_sha256 từ inspect. Không có file thì dựng bố cục đơn giản từ `columns` có thứ tự, cấm anchor mappings và input_sha256. Chỉ dùng columns kiểu logical name duy nhất trong bản đầu. Có file thì đọc lại hash ngay trước áp dụng trên cùng buffer. Hash hoặc anchor sai → `stale_layout`. Không dùng tìm và thay toàn cục.
4. `mappings[]` gồm anchor, field, relationship? và repeat_group?. Anchor phải tồn tại, mỗi vị trí một lần, một field có thể xuất hiện nhiều vị trí. `relationships[]` là schema name của Word, direction và target xác minh qua metadata. Không đoán suffix. Với bảng lặp, repeat_group trỏ ID hàng từ inspect, mọi field trong hàng dùng cùng quan hệ 1:N. Từ chối liên kết vòng, nhiều cấp hoặc N:N chưa có fixture. Excel bản đầu chỉ dùng anchor cột, cấm repeat_group và relationship, chưa tự làm linked entity khi không có alias đối chứng.
5. Word blank mặc định đưa field đủ điều kiện vào XML để user chọn, không có dữ liệu thật. Excel luôn cần view_id GUID và columns đã chốt, `is_personal_view` mặc định false, độc lập với scope template. AI lấy view mặc định phù hợp khi rõ, nếu nhiều view khác nghiệp vụ thì hỏi ngắn. Xác minh view thuộc bảng, quyền, cột và alias tại thời điểm generate. Không cố định GUID view ví dụ.
6. `TemplateArtifactWriter` tạo cặp file duy nhất như bước 4, trong `.devkit/{env}/document_template/{scope}/generated/`. Không ghi đè input. Manifest thêm jobId, mode, sourceKind, metadataFingerprint, bindingFingerprint, seedHash nếu có, viewId/columns hoặc relationships, targetId/baseVersion chỉ khi sửa mẫu đã lưu. Tách khỏi seedId và backup. Lưu hash gốc trước khi user chỉnh. Bảo vệ manifest như dữ liệu cục bộ, không dựa vào nó để cấp quyền. Giữ byte của part không đổi nếu khả thi, so sánh nội dung theo nghĩa XML cho phần được phép đổi. Gói có chữ ký hoặc mã hóa thì dừng trước khi chỉnh.
7. Trả `mappingReport` với bound, missing, ambiguous, unsupported, preserved, warnings và `readyForUpload`. Tách `valid` (gói hợp lệ), `bindingStatus` (blank / matched / unverified / broken), `origin` và readyForUpload. Blank Word hợp lệ chưa gắn control vẫn có readyForUpload=false. Không ghi nếu còn lỗi, chưa rõ nguồn, thiếu binding bắt buộc, có mất mát chưa được duyệt hay profile chưa qua QA. Generate được phép đọc metadata/seed, không tạo record. Dry-run chỉ trả kế hoạch và vấn đề, không ghi file hoặc trả link không tồn tại.

## 4.2. Word · Tạo từ metadata và gắn vào Word thường

**Bằng chứng kỹ thuật.** [TemplateService.cs, bản afc08c4](https://github.com/jyin191/WordTempalateManager/blob/afc08c493bb140710d5b2a32291dccfbe1f2e8dc/WordTemplateManager/TemplateService.cs#L185-L235) có ví dụ đóng gói DOCX trắng; [BuildXml](https://github.com/jyin191/WordTempalateManager/blob/afc08c493bb140710d5b2a32291dccfbe1f2e8dc/WordTemplateManager/TemplateService.cs#L400-L430) dựng cây XML từ metadata. Đó là tiền lệ kỹ thuật cộng đồng cho phần phôi, chưa bảo đảm DevKit tự suy đúng vị trí hay Dataverse hỗ trợ mọi biến thể. Không copy fallback OTC 1 khi thiếu metadata, cũng không áp dụng chức năng chuyển org. [DataBinding trong Open XML](https://learn.microsoft.com/en-us/dotnet/api/documentformat.openxml.wordprocessing.databinding) và [Repeating Section của Word](https://learn.microsoft.com/en-us/office/client-developer/word/content-controls-in-word) mô tả liên kết chuẩn Office.

**Thứ tự cài đặt cho WordTemplateBuilder**

1. Lấy logical name, ObjectTypeCode thật, primary ID và field metadata từ đúng connection. Kiểm tra cột đọc được và được hỗ trợ theo fixture. Giữ phân biệt lựa chọn, nhãn, lookup, giá trị formatted, ảnh và ngày. Không tự nối “name” cho mọi cột. Xác nhận từng quan hệ bằng SchemaName, hướng, lookup và entity. Bắt đầu từ field text trực tiếp, sau đó N:1, cuối cùng 1:N.
2. W0 blank tạo DOCX tối thiểu hoặc sao chép phôi native sạch. W1 compose dùng file layout làm gốc để giữ styles, numbering, media, section, header/footer. Dò customXml qua OPC relationships và namespace, không mặc định item1. Nếu có CRM part tương thích thì tái sử dụng. Nếu có nhiều part CRM không phân giải được thì dừng. Giữ part ngoài CRM.
3. Với profile đang thử, namespace gốc là `urn:microsoft-crm/document-template/{logicalName}/{OTC}/`, phần tử DocumentTemplate có namespace, account và các con không namespace theo ví dụ cộng đồng. Nội dung nút mẫu là tên kỹ thuật, không phải dữ liệu khách hàng. Kiểm chứng với gói UI trước khi bật. Mỗi quan hệ được chọn có nhánh theo schema name dưới entity. Không tự dùng “contact” thay tên quan hệ. Duy trì liên kết mainDocument → customXml → customXmlProps, content types, itemID GUID duy nhất, schemaRefs đúng namespace. Phải mở thấy trường trong XML Mapping Pane ngay cả khi chưa gắn control.
4. Với DOCX thường, lập chỉ mục đoạn/ô/header/footer và bảng qua các run. Tìm token như {{account.name}} hoặc vùng giá trị được AI chọn. Một token có thể nằm trên nhiều w:r/w:t. Giữ lại khoảng trắng, dấu câu và rPr của run đích, chỉ thay đúng span trên bản sao theo thứ tự ngược trong từng đoạn. Không cắt qua field code, bookmark, track changes, hyperlink hoặc control có sẵn khi chưa hỗ trợ. Nhãn trùng dùng anchor khác nhau. Nếu file chỉ là ảnh scan hoặc textbox chưa xử lý được, trả danh sách cần xác nhận.
5. Chèn w:sdt với sdtPr, ID riêng, alias/tag truy vết, control Plain Text hoặc Picture theo hướng dẫn Dataverse, sdtContent giữ style và placeholder trung tính. Không để tên công ty mẫu trong giá trị cache. w:dataBinding dùng storeItemID khớp ds:itemID, prefixMappings trỏ đúng namespace và XPath lấy từ cây XML vừa tạo. Ví dụ **để kiểm thử**, nếu chỉ root có namespace thì đường dẫn có thể là `/d:DocumentTemplate[1]/account[1]/name[1]`. Phải resolve chính xác một nút trong part tương ứng. Không lấy XPath tùy ý do user gửi. Với ảnh, yêu cầu fixture hình và quan hệ media chính xác trước khi mở.
6. N:1 dùng một nhánh quan hệ đã chọn. Với 1:N, bao toàn bộ hàng mẫu trong repeatingSection/repeatingSectionItem theo mẫu Word thật, giữ tiêu đề ở ngoài. Bind tập lặp vào quan hệ, các field con theo ngữ cảnh từng item. Thử 2 contact tên khác nhau để phát hiện mọi hàng lặp lại người đầu tiên. Tránh lồng vùng lặp trong bản đầu. Giới hạn Microsoft là 100 record liên quan mỗi quan hệ. Không hứa đủ danh sách dài hơn.
7. Mở lại gói, kiểm tra part graph, ID, XPath, controls ngoài ý muốn, placeholder còn sót và số binding. So bản render với layout gốc bằng client có khả năng render an toàn (font, logo, ngắt trang, bảng). Kiểm thử Save As bằng Word desktop rồi kiểm lại bindings. Nếu không render được thì ghi rõ chưa kiểm tra bố cục. Không tự kết luận thành công từ riêng OpenXmlValidator.

## 4.3. Excel · Giữ binding gốc, ghép phần phân tích, thử tạo không cần phôi

[Microsoft mô tả bản ghi do view lúc xuất quyết định, cột do template quyết định](https://learn.microsoft.com/en-us/power-platform/admin/analyze-your-data-with-excel-templates). Khi tạo phôi, có thể có tối đa 50 dòng mẫu. Con số này không phải giới hạn khi xuất. [Bảng SpreadsheetML](https://learn.microsoft.com/en-us/office/open-xml/spreadsheet/working-with-tables), [shared strings](https://learn.microsoft.com/en-us/office/open-xml/spreadsheet/working-with-the-shared-string-table) và [công thức](https://learn.microsoft.com/en-us/office/open-xml/spreadsheet/working-with-formulas) chỉ quy định cấu trúc Office. [Ghi nhận từ cộng đồng Dynamics](https://community.dynamics.com/blogs/post/?postid=a211b164-ee52-4c16-8a54-8b457b985539) và [tình huống đổi tên cột](https://community.dynamics.com/forums/thread/details/?threadid=23c6fd4f-b32b-4523-adc5-0c50fe481ce1) cho thấy một số workbook có mapping trong A1 của sheet veryHidden. Không coi tên sheet, vị trí hay cách mã hóa là API ổn định.

**Thứ tự cài đặt cho ExcelTemplateBuilder**

1. Chọn bảng, view, thứ tự logical columns, nhãn theo LCID, kiểu và alias. Không dùng nhãn hiển thị làm khóa duy nhất. Tách dữ liệu nguồn (ví dụ accountnumber, name, revenue) với cột phân tích do user thêm. Nếu hai cột trùng nhãn, trả cả alias + field để AI phân giải. Không sửa view của người dùng để khớp file.
2. X0 blank dùng workbook chuẩn tạo từ đúng bảng và tập cột, kiểm định lại sau sanitize. X1 compose mở **phôi làm gốc**, giữ nguyên sheet dữ liệu, Table và cơ chế mapping. Từ workbook thường chuyển bố cục, styles, bảng phân tích và công thức đã phê duyệt sang phôi. Nếu không có file, tạo sheet tổng hợp theo cột đã chọn. Ưu tiên sheet phân tích riêng. Không biến một workbook bất kỳ thành native bằng cách chỉ chèn sheet ẩn.
3. `ExcelBindingInspector` lần từ workbook → r:id → worksheet → tableParts → table. Ghi lại tên/id, ref, autoFilter, tableColumns theo thứ tự, header, kiểu và defined names. Duyệt cả hidden và veryHidden, đọc A1 qua shared string index, inlineStr và text, xử lý rich text. Kiểm tra các customXml, custom properties, tên vùng và các phần ngoài chuẩn bằng quan hệ. Không mặc định sheet1, Table1 hoặc tên hiddenDataSheet.
4. Khi tìm được chuỗi dạng `&logicalname=Display%20Name`, chỉ nhận diện nếu giải mã khớp nhiều cột đã biết. Phân tách trước khi decode, giữ nguyên thứ tự, key trùng, alias, tham số lạ và chuỗi gốc, không double decode. Không in A1. Không tự sửa chỉ vì nhãn giống nhau. So 3 phía metadata ↔ mapping ↔ table/header. Phát hiện bị đổi tên, thiếu cột gốc, sheet bị xóa, mất liên kết. Khi chưa có profile khớp, chặn tự sinh mới, giữ nguyên bản gốc và đề nghị tải phôi UI đúng cột.
5. `ExcelLayoutComposer` ánh xạ X01/X02/X03 vào cột nguồn. Giữ accountnumber kiểu text để không mất số 0 đầu, kiểm ngày/tiền/locale. Tránh ghi đè vùng mở rộng dữ liệu. Chuyển styles và shared strings bằng ánh xạ index, tạo relationship ID hợp lệ cho sheet và drawing, tránh trùng tên worksheet/table/definedName. Không sao chép cả ZIP part độc lập khiến liên kết hỏng. Nếu cần cột mới, ưu tiên lấy lại phôi có cột đó và ghép báo cáo, tương tự [quy trình cộng đồng](https://blog.magnetismsolutions.com/blog/rozmillar/2022/01/19/add-additional-fields-to-dynamics-crm-365-excel-template).
6. Ví dụ yêu cầu “tổng doanh thu” dùng structured reference tới tên Table và tên cột thực trong phôi, như `SUM(Accounts[Revenue])` chỉ khi hai tên này tồn tại. Không giả định vị trí C2:C51. Kiểm tra công thức sau di chuyển, tham chiếu workbook ngoài, #REF!, tên sheet có dấu, công thức mảng và calculated columns. Xóa cached result cũ đúng cách, yêu cầu Excel tính lại và kiểm số bằng bộ dữ liệu giả. Open XML SDK không phải Excel calculation engine. Chưa hỗ trợ pivot/chart/slicer phức tạp thì trả unsupported có vị trí, không tự bỏ biểu đồ hoặc cam kết giống hệt.
7. Loại dữ liệu mẫu nhạy cảm cả trong shared strings không còn dùng, comments, sheet ẩn, pivot cache, chart cache, links và property. Không xóa sheet binding. Block phân phối khi còn dữ liệu nhạy cảm hoặc không thể làm sạch mà vẫn giữ liên kết. Không bật macro, tự refresh connection hay chạy công thức ngoài. Đối chiếu render trên Excel desktop, không có hộp thoại Repair. Save As rồi thử upload và xuất với view khác có record mới.
8. **X2 · nghiên cứu tạo thuần từ metadata.** Dùng ma trận 6.1 xác định thành phần nào phụ thuộc bảng, view, cột và môi trường. Tạo lại workbook tối thiểu từ mô tả đã kiểm chứng, không đọc file phôi/cache ở lần chạy thử. So với mẫu native và đối chứng âm. Chỉ cho phép đúng profile/version đạt kết quả. Nếu có token không tái tạo được, clientdata chưa hiểu hoặc không thể làm mới dữ liệu, quay về X0/X1. Không dùng GUID từ tenant khác, không suy format từ duy nhất một file.

## 5. Validate và kiểm tra nguồn

Thêm `Tools/DocumentTemplate/OfficePackageValidator.cs`. Bắt đầu với System.IO.Compression.ZipArchive và XmlReader. Dùng chung cho validate và upload. Download cho phép lưu bản gốc khi chỉ có cảnh báo mapping, chặn lỗi an toàn hoặc sai định dạng. Không cần cài Office trên server.

1. Resolve file_path tương đối theo workspace, cho path tuyệt đối nằm bên trong. Từ chối thoát root, UNC, URL, alternate stream, reparse point dẫn ra ngoài. Áp dụng cả cho env folder, manifest, file backup và thư mục output. Dùng Path.GetFullPath, so sánh theo biên thư mục và kiểm tra symlink/junction. Không copy file tùy ý vào workspace.
2. **Ngưỡng khởi điểm do DevKit đề xuất**, chưa phải giới hạn Dataverse. 10 MiB file nén, 100 MiB tổng giải nén, 2.000 ZIP entry, 16 MiB mỗi XML, 1 MiB manifest nguồn. Dùng hằng riêng và test tại biên. Kiểm tra khi đọc stream, không chỉ tin header. Với content Base64 chuẩn kiểm tra trước theo 4 × ceil(maxBytes/3). Đọc file một lần có giới hạn. Kiểm tra, băm và upload chính những byte đó.
3. Chỉ nhận .docx và .xlsx. Chặn trống, hỏng, mã hóa, đuôi giả, entry trùng/thoát thư mục, VBA, macro-enabled, DTD, external entity. Không giải nén ra đĩa, không truy cập URL hoặc chạy macro/công thức. Đọc [Content_Types].xml và _rels/.rels theo namespace, kiểm tra relationship officeDocument nội bộ trỏ đúng main part và MIME. Phát hiện external link, OLE, data connection, pivot cache bằng cấu trúc. Báo warnings có mã và số lượng, không in URI hoặc dữ liệu. Dừng upload nếu có nội dung thực thi/nhúng không được duyệt. Không bảo đảm quét virus.
4. **Word** cần word/document.xml, content type `application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml`. Với input layout thường thiếu mapping vẫn cho inspect và compose. Với mẫu hoàn chỉnh, tìm URI bắt đầu `urn:microsoft-crm/document-template/` trong custom XML/schema refs. Đếm content control, dataBinding và repeating section ở body/header/footer, đối chiếu storeItemID với itemProps khi có. Nếu thiếu dấu CRM, báo `missing_crm_mapping` và chặn upload Word. Nếu không đủ bằng chứng về bảng thì cảnh báo `entity_unverified`. Không suy GUID hoặc OTC từ chuỗi URI. Không sửa XML.
5. **Excel** cần xl/workbook.xml, content type `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml`, ít nhất một worksheet được trỏ qua workbook relationships. Đếm bảng/cột, defined names, hidden sheets, external links, pivot cache. Không yêu cầu namespace Word, không tự sinh clientdata. Không yêu cầu binding cho input layout thuần. Với đầu ra, khi chưa có fingerprint từ mẫu Online, trả `binding_unverified` kể cả khi ZIP hợp lệ. Chỉ mở P2 Excel sau khi QA chứng minh round trip dùng được với cột và view thật, bao gồm một workbook thường làm đối chứng âm. Nếu chưa phân biệt được workbook thường thì chỉ cho sửa file có nguồn từ template cùng org đã kiểm tra và giữ nguyên cấu trúc liên kết được xác nhận.
6. **Nguồn**. Dùng manifest .source.json cùng stem hoặc source_path của job. Nếu có thì kiểm tra schema, scope, type, bảng, LCID khi biết và normalized host của connection. Nếu thay file sau khi download, hash khác là bình thường, trả `contentChanged`, không coi là giả mạo backup. Với phôi từ UI không có manifest, nhận `source_host` dạng DNS host trần do người dùng khai báo, không nhận URL hoặc credential. Nếu cả hai có mặt phải đồng nhất. Origin = `manifest_match | declared_match | unknown | mismatch`. **`mismatch` chặn ghi lên Dataverse**; **`unknown` cho phép ghi kèm warning** (vẫn chặn gói không an toàn hoặc Word thiếu CRM mapping). Không dùng env alias để xác thực host.
7. Khi có pivot cache hoặc external link, cảnh báo rò dữ liệu. Dùng dữ liệu giả, kiểm tra bằng tài khoản ít quyền trước khi phát hành. Không suy rằng refresh sẽ tự xóa dữ liệu đã cache.

## 6. Kiểm chứng Online trước P2

Phần này dành cho QA được phép kiểm thử live riêng. Agent sửa code mặc định không restart connector và không gọi live. Nếu chưa có bằng chứng, hoàn thiện P1 và giao danh sách còn chờ, không bịa kết quả.

1. Ghi env, host, phiên bản, user hiệu lực và quyền trên hai bảng trong nhật ký giới hạn truy cập. Dùng sandbox được chỉ định, kiểm tra bằng `get_context(action="whoami")` khi **được yêu cầu thử live**. Tránh dữ liệu khách hàng. Chỉ tạo fixture có prefix `DKTPL-<runId>` nếu được phép.
2. Đọc metadata của từng bảng bằng RetrieveEntityRequest (Entity + Attributes), ghi IsOptimisticConcurrencyEnabled và IsValidForRead/Create/Update, RequiredLevel, MaxLength, option labels, default status từng field. Kiểm tra language qua RetrieveProvisionedLanguagesRequest. So với mục 0.1. Nếu khác thì dừng đúng hành động bị ảnh hưởng, ghi discrepancy.
3. Tạo bốn mẫu qua UI đúng org. Với mẫu tổ chức dùng Power Platform admin center → Environments → Settings → Templates → Document templates. Với mẫu cá nhân dùng command bar trên record hoặc grid. Word lấy account + quan hệ contacts, gắn name và bảng lặp có 2 contact giả qua XML Mapping Pane. Excel dùng view account có name, accountnumber và một cột số, thêm công thức trên sheet khác. Giữ một file Excel thường và một DOCX thiếu mapping làm mẫu âm.
4. Cho từng mẫu, đo kiểu CLR của associatedentitytypecode, documenttype, status, presence/length/hash của clientdata và content (không in nội dung). Kiểm tra Base64 decode mở ra Office ZIP, đối chiếu với file do UI upload. Nếu platform chuẩn hóa byte, mô tả chính xác thay đổi và test binding trong ứng dụng, không mặc nhiên bỏ kiểm tra hash.
5. Thử nghiệm ghi cô lập cho từng ô ma trận sau khi được cấp quyền. Dùng SDK trong harness QA của sandbox hoặc bản thử nghiệm nội bộ, không mở endpoint raw. Tạo bản sao từ phôi cùng org, gửi tập tối thiểu mục 8. Ghi lại server tự điền trường nào, clientdata có cần thiết không, LCID, status, owner, version và khả năng cập nhật. Nếu server đòi dữ liệu chưa có hợp đồng, giữ tổ hợp đó ở P1. Không sao chép clientdata giữa các mẫu.
6. Từ ứng dụng, dùng mẫu vừa tạo rồi mẫu đã update trên **dữ liệu khác dữ liệu lúc tạo**. Word kiểm tra đúng tên và dòng lặp 0/1/2. Excel kiểm tra đúng cột, dữ liệu mới, công thức và quyền người xem. Đọc lại ID/trạng thái. Xóa fixture do lần chạy sở hữu chỉ trong phạm vi được phép, không chạm mẫu khác.

| Tổ hợp | Đọc + tải | Binding từ UI | SDK create | update + đọc lại | Phục hồi và quyền |
|---|---|---|---|---|---|
| organization / word | Chờ | Chờ | Chờ | Chờ | Chờ |
| organization / excel | Chờ | Chờ | Chờ | Chờ | Chờ |
| personal / word | Chờ | Chờ | Chờ | Chờ | Chờ |
| personal / excel | Chờ | Chờ | Chờ | Chờ | Chờ |

### 6.1. Thử nghiệm đối chứng P0 và điều kiện báo DONE

Thực hiện vòng lấy mẫu trước khi viết bộ sinh trong môi trường được phép. Khi chưa được thử live, dùng fixture tổng hợp cho parser, đánh dấu “chưa xác nhận” cho Dataverse, không tự tạo mẫu giả rồi gọi là mẫu native. Mỗi thử nghiệm chỉ đổi một yếu tố. Chụp lại mẫu ngay sau khi tải, sau Office Save As, sau khi lưu template lên server rồi tải về và sau khi chạy bằng ứng dụng. Giữ riêng **file kết quả có dữ liệu** và **file template**.

| Mẫu | Thay đổi so với mẫu trước | Bằng chứng cần ghi |
|---|---|---|
| W00 / W01 | Account nguyên bản, rồi chỉ gắn name | URI, shape XML, itemID, sdt, XPath, formatting |
| W02 / W03 | Thêm N:1 liên hệ chính, sau đó thêm 1:N danh sách contacts | SchemaName thật, hướng, XPath cha/con, repeat item, thứ tự và null |
| W04 | DOCX thường có logo, 2 nhãn trùng, token chia run, bảng, header/footer | Bố cục trước/sau, đúng anchor, không còn giá trị mẫu, Word Save As không mất mapping |
| W05 | Một bảng custom có ObjectTypeCode khác Account | Dựng W0/W1 từ metadata không có phôi, đúng môi trường và liên kết |
| X00 / X01 | Cùng view V1, chỉ thêm revenue vào name/accountnumber | Sheet graph, vùng Table, mapping ẩn, defined names, phần thay đổi, clientdata |
| X02 / X03 | Đổi thứ tự cột, rồi giữ cột nhưng đổi sang view V2 | Tách yếu tố thứ tự, view, alias, trường hiển thị và dữ liệu mẫu |
| X04 / X05 | LCID khác, sau đó một cột từ bảng liên quan | Encoding, trùng nhãn, alias. Nếu không giải được thì chặn riêng trường hợp đó |
| X06 / X07 | XLSX thường có công thức tổng, rồi thêm pivot/chart | Kết quả, vị trí bảng, không Repair, không dữ liệu cache của người khác |
| N01–N04 | Office thường đổi đuôi, thiếu customXml, XLSX chỉ có header, phôi khác host | Không mẫu nào được xác nhận upload an toàn do đuôi đúng hoặc có tên sheet phù hợp |

- So sánh ZIP entry, graph quan hệ, XML đã chuẩn hóa thứ tự thuộc tính và ID có ánh xạ. Không bỏ qua thứ tự phần tử, tham chiếu, namespace, tên cột, mã bảng hoặc giá trị mapping. Tách biến thiên timestamp, author, GUID sinh ngẫu nhiên khỏi sai lệch có ý nghĩa. So bản tải lại với bản trước khi ghi và giữ hash byte gốc. Ghi phiên bản server/Office, định dạng, scope, cờ concurrency và nguyên nhân fail. Không đưa nội dung khách hàng hay credential vào repo.
- Với mỗi tổ hợp ở bảng trên mục 6, thực hiện **A và B**, gồm B đổi tên và upload lại từ phiên mới. Dùng tên giả A/B, 0/1/2 contacts có tên khác nhau. Excel V1 có 2 Account doanh thu 100 và 200, V2 có 1 Account khác doanh thu 450 cùng loại tiền. Tạo mẫu từ V1 rồi xuất V2, mong đợi 450 và cột theo template, không phải 300 hoặc bộ cột của V2. Đổi tiếp giá trị, xuất lần nữa. Thử view rỗng và lớn hơn 50 dòng, kiểm công thức mở rộng, thử user ít quyền. Không xác minh bằng dữ liệu nhạy cảm.
- Với org không có mẫu lưu sẵn, ghi rõ đường thành công gồm thuần metadata, AI dùng UI, hoặc cần người dùng cấp seed. Tách kết quả cho từng loại, không mở X2 chỉ vì W0 thành công. Kiểm tra lặp lại sau refresh metadata. Chỉ nghiệm thu “AI làm hết” nếu từ prompt đến mở file thật không có bước tay ngoài xác thực, quyền và quyết định nghiệp vụ cần thiết.
- **Bốn mức trả lời của AI** (không phải action mới). `draft_ready` có file đã kiểm tra và đường dẫn truy cập được. `synced` có ID và đọc lại đúng nội dung/bảng/owner/version. `render_verified` đã dùng app thật trên dữ liệu khác và xác nhận kết quả. `blocked` ghi rõ bước, lý do và cách tiếp tục. Kết quả `verified` của create/update chỉ dành cho đọc lại, không thay thế render_verified. Với B lượt đầu có thể hoàn thành ở draft_ready. Với yêu cầu đồng bộ chỉ báo đúng mức đã đạt. Nếu không có quyền dùng UI hoặc không có hợp đồng render public, nói “Đã đồng bộ, chưa thử xuất từ ứng dụng”. Không tự gọi message private để báo DONE.


## 7. Hướng dẫn nhúng và khả năng tìm thấy tính năng

Làm ngay cùng P1. Không cần chờ QA của P2. Mỗi lần mở action bổ sung guide và description trong cùng thay đổi. Viết guide thành playbook 0.3, kèm hai ví dụ generate từng định dạng, cách giữ jobId qua lượt chat, chọn create/update và cách báo trạng thái. Giữ ngắn vừa giới hạn section.

1. Thêm `Resources/Instructions/instructions_for_manage_document_template.md`, một H1 và H2 theo định dạng bên dưới. Viết tiếng Anh như các guide hiện có. Mỗi key có quy tắc và ví dụ arguments ngắn, không đưa nội dung hướng dẫn trước H2 đầu. `DynamicsCrm.DevKit.Cli.csproj` đã embed wildcard `Mcp\Resources\Instructions\*.md`.
2. Tạo `InstructionResources.ManageDocumentTemplateInstructions()` trong `Resources/InstructionResources.cs` gọi ReadInstruction với filename trên. Thêm một GuideEntry vào `Tools/ReadInstructionTool.cs` giống report, name = filename bỏ .md, URI trùng dòng index. Không thêm [McpServerResource].
3. Thêm **một dòng index** sau dòng report của ManageAssetsTool.Description. Giữ các chuỗi `local .rdl`, `devkit report --type upload --create` và hướng dẫn cũ. Ghi rõ create template là ghi live khi đã mở P2. Không áp dụng quy tắc create local của report.
4. Test `ReadInstruction/ReadInstructionToolTests.cs` hiện đếm **13 GuideEntries** → 14 nếu baseline chưa đổi. **Giữ 13 methods.Count** trong kiểm tra IndexedToolMethods vì không thêm tool. Kiểm tra mọi H2 được quảng bá, không đặt callout trước `# ` H1, tối đa một câu tagline ngắn (≤ 300 ký tự, không list/table/fence) giữa H1 và H2 đầu, và không dùng key legacy đã bỏ (`assembly_id`, `logical_name`, `relationship_name`, `optionset_name`, `app_name`, `role_id`, `variable_name`, `entities`) trong ví dụ JSON của guide. Mỗi lần read_instruction tối đa 4 key, giới hạn nhiều section tổng 16 KiB UTF-8.

```text
## `actions` — Scope and actions
## `local_files` — Paths, limits and origin
## `word` — Word mappings
## `excel` — Excel columns and privacy

- docs://instructions_for_manage_document_template | sections: actions, local_files, word, excel
```

Gọi `read_instruction` khi guide đã được thêm với arguments sau.

```json
{"name":"docs://instructions_for_manage_document_template","section":"actions,excel"}
```

## 8. Ghi có kiểm soát (P2)

Thêm `Tools/DocumentTemplate/DocumentTemplateMutations.cs`. Các policy trong bước này dành riêng nhánh mới. Không thay đổi đường thực thi report/webresource.

1. Xác minh tổ hợp đã qua QA, scope, metadata, logical name, LCID và file mục 5. Create kiểm tra trùng tên bằng Equal trong cùng scope + type + bảng + LCID, personal thêm **owner hiệu lực**. Nếu trùng trả `duplicate_template` với ID đọc được. Không upsert. Kiểm tra này không thay thế unique constraint và không loại trừ race. Update theo GUID đọc snapshot, kiểm tra type/nguồn, ngăn đổi tên trùng, loại trường không đổi. No-op trả changedFields rỗng, không backup/ghi.
2. Lập `Entity` theo whitelist. Create dự kiến gửi name, documenttype = new OptionSetValue(1 hoặc 2), content = Convert.ToBase64String(bytes), languagecode, associatedentitytypecode và description nếu có. Bỏ trường server tự suy nếu metadata cấm ghi và QA đã xác minh ra đúng binding. Để server đặt owner và status, kiểm tra lại. Update chỉ gửi thay đổi name/description/content. Không chép snapshot vào Target, không tự gán clientdata, không SetStateRequest, PublishXml hoặc AddSolutionComponent.
3. Bỏ qua optimistic concurrency (`expected_version` / `IfRowVersionMatches`) theo quyết định đã chốt: đọc snapshot hiện tại trước khi update/delete để kiểm tra loại, no-op và tạo backup Envelope v2.
4. Nếu `Options.DryRun || Context.MutationsBlocked` trả DryRun kế hoạch và trường thay đổi sau preflight, không tạo file, không hỏi confirmation, không gọi mutation. Không nhận dry-run từ payload. Khi được ghi, dùng `InteractiveConfirmation.FormHandler(server)` và `InteractiveConfirmation.ConfirmAsync` theo policy `Context.BypassElicitation` cho create, update, delete và undo. Nêu host, scope, type, tên/ID và ảnh hưởng. Từ chối hoặc hủy thì kết thúc. Không tự bypass. Kiểm tra token sau chờ.
5. Backup update trước ghi theo bước 9. Thực thi duy nhất qua `Tools/Helper/DataverseMutationExecutor.CreateAsync` hoặc `ExecuteAsync(context, orgServiceAsync, request, cancellationToken)` cho CreateRequest/UpdateRequest/DeleteRequest. Không gọi trực tiếp SDK mutation. Bắt lỗi permission, IO, cancel, timeout và service fault đã lọc. Không đưa content vào exception.
6. Đọc lại theo GUID. Đối chiếu tên, bảng, LCID, loại, status, owner personal, version và hash content nếu có upload. Nếu khác, báo Partial cụ thể. Không tự đổi trạng thái hoặc xóa để bù trừ. Người dùng muốn tạo tài liệu thật thì hướng dẫn thao tác qua giao diện ứng dụng.
7. Thêm `documenttemplate` và `personaldocumenttemplate` vào `Tools/Helper/ProtectedSystemTables.cs` để chuyển hướng mọi thao tác ghi/xóa qua `manage_data(record/bulk)` và `execute_webapi` sang `manage_assets(resource='document_template')` (vẫn giữ GET/read bình thường).

## 9. Backup P2 và undo/delete P3

- Gọi `Tools/Delete/McpUndoPipeline.SaveEnvelopeBinaryBackup` với workspace, envFolder, host, tool = `manage_assets`, resource = `document_template`, action = `update`/`delete`, objectId, objectName, `undoSupported = true`, contentExtension (`.docx` hoặc `.xlsx`), contentBytes gốc, metadata và subSegments = `scope, "backups"`. Dùng overload tường minh, tránh nhánh suy tool từ resource của `McpDeletePipeline`. Trả `MetaPath` dưới `backupPath`.
- Envelope v2 có `environmentHost, objectId, objectName, action, tool, resource`. `data` gồm `scope, logicalName, documentType, entityName, languageCode, description, status, ownerId/ownerType` (nếu personal), `contentExtension, sha256, beforeVersion, clientData` (giữ cục bộ nếu có, không trả ra MCP) và danh sách trường đã thay đổi. Không ghi field chỉ đọc về server. Kiểm tra đọc lại được cả cặp trước mutation, lỗi backup chặn ghi.
- Undo chỉ nhận `.meta.json` trong thư mục đúng scope. Kiểm tra đường dẫn, kích thước trước khi đọc. Dùng `LoadEnvelope` với `allowedActions = ["update", "delete"]`, xác minh `tool`, `resource`, `undoSupported`, host thật khớp và không rỗng cả hai (chặn riêng trường hợp cả hai host `null`), `scope`, `id` và `logicalName`. Chọn **đúng** companion cùng stem từ enum loại (không dùng fallback `Directory.GetFiles` của `LoadBinaryEnvelope`), đọc bounded, so SHA-256 và kiểm tra package.
- Undo `update`: lưu backup trạng thái hiện tại trước khi ghi đè, khôi phục các trường đã đổi qua `DataverseMutationExecutor` và đọc lại xác minh.
- Undo `delete`: tạo lại bản ghi bằng `DevKitWorkspaceHelper.TryCreateWithOriginalGuid` (giữ GUID gốc nếu server cho phép, fallback GUID mới kèm warning nếu không), kiểm tra lại và ghi chú giới hạn không khôi phục lịch sử share/audit.

## 10. Kiểm thử và bàn giao

### 10.1. Test net10.0 không dùng org thật

Dùng fake resolver + SDK spy ghi QueryExpression/ColumnSet, request và số lần ghi. Fixture Open XML tạo trong temp riêng, không commit tài liệu thật. Đánh dấu [DoNotParallelize] nếu thay đổi shared state. Dọn đúng file test sở hữu, giữ nguyên WaitScalePercent.

| ID | Ca kiểm thử | Phải chứng minh |
|---|---|---|
| R01 | Router, schema, catalog, guide | Giữ 14 tool ở baseline này, không worker public. Key, enum, section đi đúng. report/webresource parity, mô tả RDL nguyên vẹn. |
| R02 | Thiếu scope, GUID rỗng, key sai tầng/trùng, action của report, số dạng chuỗi, force, solution_name | Error có hint. Không resolve/ghi nếu sai shape. |
| R03 | 2 scopes × 2 types, trùng tên/ID khác scope, null status, owner team, quyền chia sẻ | Chỉ đọc đúng bảng. Đúng 1/2, true/false/null. Không trả nội dung nhạy cảm. |
| R04 | List filter, escape, 0/1/50/200/201, dư dòng | TopCount, thứ tự và truncated chính xác. Không lấy content hoặc clientdata kể cả detail. |
| F01 | Download byte chuẩn, Base64 lỗi, file rỗng, quá cỡ, cùng timestamp, write lỗi giữa cặp | Kiểm tra SHA-256, đúng đuôi và host, không đè, không cặp dở. |
| F02 | ZIP sai MIME, đổi đuôi, macro, DTD, zip bomb, path escape, link/junction, XML hỏng | Từ chối có giới hạn, không giải nén/network/Office. |
| F03 | Word thiếu CRM, Excel thường, pivot cache, file chỉnh sửa, manifest nguồn không khớp | Phân biệt error/warning và nguồn, không tuyên bố mapping đúng khi thiếu bằng chứng. |
| W01 | DryRun, MutationsBlocked, decline, cancellation, no-op | Không SDK write, backup, output file hay publish. Không hỏi khi dry-run. |
| W02 | Create trùng, LCID lạ, metadata readonly, update sai version, backup lỗi | Không overwrite, không tự retry. Request đúng whitelist, có concurrency và backup khi hợp lệ. |
| W03 | Đã ghi nhưng đọc lại lỗi/hash khác/receipt lỗi, timeout | Partial hoặc outcome_unknown có cách đối chiếu, không tạo trùng. |
| U01 | Backup hỏng, sai tool/host/scope/action, host null, thiếu companion/receipt, version mới, GUID tồn tại, personal chia sẻ | Chặn phục hồi không an toàn. Kiểm tra restore hợp lệ và backup ngược. |
| A01 | DOCX W0/W1, hai token trùng, token chia run, part CRM thứ hai, header, 0/1/2 contact | Mỗi XPath trỏ đúng part, đúng số dòng, không đổi bố cục hoặc thay nhầm chữ tĩnh. |
| A02 | XLSX X0/X1/X2, inlineStr/shared string, sheet ẩn đổi tên, header trùng, range, #REF!, external links | Đọc đúng index, không tự bịa binding, phân biệt lỗi với unsupported, bảo toàn table gốc. |
| A03 | Blank/compose thiếu file, sai hash, stale anchor, chưa có seed, cache sai org, thiếu view | Trả mã lỗi hoặc draft minh bạch, không ghi org/file ngoài ý muốn. |
| B01 | Lượt 2 file đổi tên, mất manifest, hai job cùng tên, version đã đổi, đồng bộ lại sau timeout | Không nhầm seed với target, không tự tạo trùng hoặc ghi đè, giữ đường dẫn thật. |

### 10.2. Chạy sau khi đã sửa code

Đọc trọn skill tương ứng trước khi dùng. Chạy build CLI và test tập trung. Nếu test mới có namespace khác, sửa filter để bao gồm chúng, xác minh số test thực chạy. Kiểm tra diff kể cả file chưa track.

```powershell
dotnet build DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj
$filter = 'FullyQualifiedName~ManageDocumentTemplate|FullyQualifiedName~Phase2RouterTests|FullyQualifiedName~McpInputSchemaEnricherTests|FullyQualifiedName~ReadInstructionToolTests|FullyQualifiedName~McpServerHostCoverageTests|FullyQualifiedName~DryRunGatewayContractTests|FullyQualifiedName~McpMultiConnectionTests|FullyQualifiedName~ManageReport|FullyQualifiedName~ManageWebResource'
dotnet test DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj -f net10.0 --filter $filter
git diff --check
git status --short
```

Sau khi sửa `DynamicsCrm.DevKit.Cli/Mcp/**`, theo AGENTS.md đọc và thực hiện **devkit-skill-build-release-cli** (CLI only). Không chạy full release. Xác minh artifact, version nguồn 4.44.44.44 và placeholder đã được trả về. Không chạy release khi chỉ đọc tài liệu.

```powershell
& ./.agents/skills/devkit-skill-shared/scripts/Release.DynamicsCrm.DevKit.Cli.ps1 -Configuration Release
devkit mcp --tools
rg -n -F 'xxxx.yy.zz HH.mm.ss' DynamicsCrm.DevKit.Cli DynamicsCrm.DevKit.Shared
git status --short
```

Báo file đã đổi, build/test pass/fail và thời gian, catalog trước/sau, artifact đã cài, ma trận QA còn chờ. Live MCP do AI kiểm thử riêng khi có yêu cầu rõ ràng. Không dùng dry-run để suy ra SDK thực sự nhận file.

## 11. Arguments mẫu theo mốc

Ví dụ đề xuất của `manage_assets` dưới đây độc lập. Dữ liệu, GUID, hash và host là minh họa. Thay anchor và hash từ inspect, view_id từ manage_ui, đường dẫn từ file thật, ID/version theo mục 0.3. Không thử ghi bằng giá trị ví dụ. Tất cả lời gọi dùng cùng env đã chọn.

### P1 · Đọc bố cục Word

AI nhận file thường và cần xác định vị trí điền. Inspect trả mã vị trí cùng nhãn ngắn, không trả nội dung khách hàng. fileKind, inputSha256, anchors, issues. Dùng hash và mã vị trí cho lần generate kế tiếp.

```json
{
  "resource": "document_template",
  "action": "inspect",
  "payload": {
    "scope": "organization",
    "document_type": "word",
    "file_path": "in/Account.docx"
  }
}
```

### P1 · Biến DOCX thành mẫu Account

Ví dụ hai vị trí do inspect phát hiện. W01 là tên công ty, W02 là điện thoại. AI chỉ định trường. DevKit tạo control và binding trên bản sao. filePath, sourcePath, mappingReport, readyForUpload. Chuỗi a minh họa hash phải thay.

```json
{
  "resource": "document_template",
  "action": "generate",
  "payload": {
    "scope": "organization",
    "document_type": "word",
    "entity_name": "account",
    "language_code": 1033,
    "mode": "compose",
    "file_path": "in/Account.docx",
    "input_sha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
    "mappings": [
      {
        "anchor": "W01",
        "field": "name"
      },
      {
        "anchor": "W02",
        "field": "telephone1"
      }
    ]
  }
}
```

### P1 · Tạo phôi Word cho người dùng

Chọn bảng Account trong môi trường đích. Không cần GUID của một template đã lưu. Nếu bộ sinh local chưa đạt kiểm chứng, dùng phôi UI cùng môi trường. File DOCX có XML Mapping Pane, chưa cần gắn các ô dữ liệu. Chưa ghi Dataverse.

```json
{
  "resource": "document_template",
  "action": "generate",
  "payload": {
    "scope": "organization",
    "document_type": "word",
    "entity_name": "account",
    "language_code": 1033,
    "mode": "blank"
  }
}
```

### P1 · Tạo báo cáo từ workbook thường

Layout người dùng có ba cột. Dùng phôi chuẩn cùng môi trường làm gốc và giữ liên kết cột. Bảng dữ liệu hiển thị theo view lúc xuất. File Excel mới, các cột đã ghép và danh sách thành phần chưa bảo toàn. Chuỗi b là hash minh họa.

```json
{
  "resource": "document_template",
  "action": "generate",
  "payload": {
    "scope": "personal",
    "document_type": "excel",
    "entity_name": "account",
    "language_code": 1033,
    "view_id": "22222222-2222-4222-8222-222222222222",
    "is_personal_view": false,
    "columns": [
      "accountnumber",
      "name",
      "revenue"
    ],
    "mode": "compose",
    "seed_path": "native/Account.xlsx",
    "source_host": "org.example.com",
    "file_path": "in/Account.xlsx",
    "input_sha256": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
    "mappings": [
      {
        "anchor": "X01",
        "field": "accountnumber"
      },
      {
        "anchor": "X02",
        "field": "name"
      },
      {
        "anchor": "X03",
        "field": "revenue"
      }
    ]
  }
}
```

### P1 · Trả phôi Excel cho người dùng

Chọn view hệ thống cho một template cá nhân. Không có seed_path thì AI ưu tiên phôi tương thích đã kiểm tra. Nếu thiếu, lấy qua UI được phép hoặc báo cần phôi. Đường dẫn XLSX cùng manifest nguồn. Không tự đưa dữ liệu khách hàng vào workbook.

```json
{
  "resource": "document_template",
  "action": "generate",
  "payload": {
    "scope": "personal",
    "document_type": "excel",
    "entity_name": "account",
    "language_code": 1033,
    "view_id": "22222222-2222-4222-8222-222222222222",
    "is_personal_view": false,
    "columns": [
      "accountnumber",
      "name",
      "revenue"
    ],
    "mode": "blank"
  }
}
```

### P2 · Nhận lại XLSX người dùng đã sửa

Đây là bước cuối sau inspect, đối chiếu manifest và validate. Phôi vừa tạo chưa có ID đích nên dùng create. Nếu sửa mẫu đã lưu, dùng update với ID và version từ lúc tải. Đọc lại ID, version và trạng thái. Thử xuất trên hai view trước khi báo dùng được.

```json
{
  "resource": "document_template",
  "action": "create",
  "name": "DKTPL Account Revenue",
  "payload": {
    "scope": "personal",
    "document_type": "excel",
    "entity_name": "account",
    "language_code": 1033,
    "file_path": "in/Account-edited.xlsx",
    "source_path": ".devkit/default/document_template/personal/generated/Account.source.json"
  }
}
```

### P1 · list

```json
{
  "resource": "document_template",
  "action": "list",
  "name": "Account",
  "payload": {
    "scope": "organization",
    "document_type": "word",
    "entity_name": "account",
    "language_code": 1033,
    "max_records": 20
  }
}
```

### P1 · detail

```json
{
  "resource": "document_template",
  "action": "detail",
  "id": "11111111-1111-4111-8111-111111111111",
  "payload": {
    "scope": "organization"
  }
}
```

### P1 · download

```json
{
  "resource": "document_template",
  "action": "download",
  "id": "11111111-1111-4111-8111-111111111111",
  "payload": {
    "scope": "organization"
  }
}
```

### P1 · validate

```json
{
  "resource": "document_template",
  "action": "validate",
  "payload": {
    "scope": "personal",
    "document_type": "excel",
    "entity_name": "account",
    "file_path": "samples/Account.xlsx",
    "source_host": "org.example.com"
  }
}
```

### P2 · create

```json
{
  "resource": "document_template",
  "action": "create",
  "name": "DKTPL Account Summary",
  "payload": {
    "scope": "organization",
    "document_type": "word",
    "entity_name": "account",
    "language_code": 1033,
    "file_path": "samples/Account.docx",
    "source_host": "org.example.com"
  }
}
```

### P2 · update

```json
{
  "resource": "document_template",
  "action": "update",
  "id": "11111111-1111-4111-8111-111111111111",
  "payload": {
    "scope": "organization",
    "file_path": "samples/Account.docx",
    "source_host": "org.example.com"
  }
}
```

### P3 · delete

```json
{
  "resource": "document_template",
  "action": "delete",
  "id": "11111111-1111-4111-8111-111111111111",
  "payload": {
    "scope": "organization"
  }
}
```

### P3 · undo

```json
{
  "resource": "document_template",
  "action": "undo",
  "payload": {
    "scope": "organization",
    "backup_path": ".devkit/default/document_template/organization/backups/11111111111141118111111111111111-20261222143000-update.meta.json"
  }
}
```

Ví dụ undo dùng backup của update hoặc delete. Đọc lại bằng detail sau mọi lần ghi. Không thử ghi vào GUID ví dụ.
