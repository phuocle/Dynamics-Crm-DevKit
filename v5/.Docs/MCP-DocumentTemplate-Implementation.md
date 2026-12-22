# Word và Excel template trong DevKit MCP · Hướng dẫn triển khai cho AI

Bản đề xuất ngày 22/12/2026 · CLI net10.0 · [Bản review của aP](MCP-DocumentTemplate-Review.html)

**Mục tiêu duy nhất về API** là mở rộng `manage_assets` bằng `resource="document_template"`. Dùng `payload.document_type` cho Word/Excel và `payload.scope` cho tổ chức/cá nhân. Giữ nguyên công cụ, tham số công khai và kết quả của các nhánh cũ. Các ví dụ dưới đây là hợp đồng đề xuất, chưa gọi được trên bản hiện tại. Không suy ra aP đã duyệt việc ghi/xóa thật từ tài liệu này.

## 0. Phạm vi, bằng chứng và thứ tự phát hành

| Mốc | Thực hiện | Điều kiện hoàn thành |
|---|---|---|
| P1 | `list`, `detail`, `download`, `validate` cho cả 2 loại × 2 phạm vi | Test offline + build/install. Trước khi tuyên bố chạy được trên Online, QA độc lập xác nhận 4 tổ hợp bằng mẫu tải từ đúng môi trường. |
| P2 | `create`, `update` cùng môi trường, backup trước update | Có bằng chứng Online cho từng tổ hợp được bật. Phải thử dùng mẫu trong ứng dụng sau khi ghi. |
| P3 | `undo` cho update. Chỉ mở `delete` kèm `undo` cho delete khi kiểm chứng được phục hồi | Chứng minh chính sách owner, chia sẻ, ID, xung đột và dữ liệu phụ. Giữ nút xóa đóng nếu chưa đạt. |

Khi yêu cầu là hiện thực bản đầu, làm trọn P1. Có thể viết thử nghiệm nội bộ cho P2/P3 nhưng chỉ quảng bá và dispatch các action đã mở. Đừng hiểu enum chung của `manage_assets` là quyền gọi mọi action trên mọi resource. Không thêm tool public, prompt hay server riêng. Không sửa CLI report, Tool, VSIX hoặc Shared.

**Mốc đối chiếu.** Working tree dựa trên `0e47a73e5`, có sửa cục bộ, gồm cả schema. CLI cài sẵn `4.44.44.44`, build `22.12.2026 13:37:21`, liệt kê 14 tool. Đây là hai nguồn riêng. Đã đọc source và test, chưa chạy unit test hay kết nối Dataverse cho nghiên cứu này. Khi triển khai, so với baseline ngay trước sửa và giữ nguyên mọi thay đổi của người khác.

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

- Tải file **mẫu đã lưu** khác tạo phôi từ bảng/view và khác tạo tài liệu có dữ liệu record. P1–P3 chỉ quản lý mẫu. Không đưa `ExportWordTemplate`, `ExportToExcel`, `SetWordTemplate` hay xuất PDF vào scope. Nếu nghiên cứu sau, cần hợp đồng public được hỗ trợ riêng cho từng message. [Quy tắc SDK về private message](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/org-service/use-messages).
- Không chép giữa môi trường, tự sửa GUID, đóng gói solution, publish, chuyển personal → organization, gán owner, share, tạo trống từ Open XML, hỗ trợ mail merge/email/import, hay tự động chạy Office. Tạo phôi mới bằng UI của **môi trường đích**. [Hướng dẫn Word](https://learn.microsoft.com/en-us/power-platform/admin/using-word-templates-dynamics-365) · [hướng dẫn Excel](https://learn.microsoft.com/en-us/power-platform/admin/analyze-your-data-with-excel-templates).
- Giữ quyền của kết nối và impersonation. Không tự chuyển user, env hoặc scope khi gặp lỗi. Không mở rộng quyền và không log nội dung tài liệu.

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
| P1 validate | — | file_path, document_type, entity_name?, source_host? | valid, checks, warnings, issues, origin, sizeBytes, sha256 nếu tính được |
| P2 create | name | file_path, document_type, entity_name, language_code, description?, source_host? | id, version, templateStatus, verified |
| P2 update | id, name? | file_path?, description?, source_host?, expected_version | id, version, changedFields, backupPath, verified |
| P3 delete | id | expected_version | id, backupPath, verified |
| P3 undo | — | backup_path, expected_version? | id, restoredAction, verified, backupPath nếu ghi đè |

- `scope` = organization hoặc personal. `document_type` = word hoặc excel. Trim và chuẩn hóa case cho enum. `entity_name` chỉ logical name. `max_records` integer 1..200, mặc định 50, lấy dư 1. `language_code` integer dương. `expected_version` chuỗi số từ detail, bắt buộc cho undo update, cấm cho undo delete. Đây là lựa chọn DevKit.
- `name` tìm chuỗi con ở list, đặt tên khi create, đổi tên khi update. Update yêu cầu ít nhất một trong name, description, file_path. Bỏ description giữ nguyên, `""` xóa bằng null sau khi kiểm chứng cột cho phép. Từ chối JSON null cho mọi key payload được truyền. Không đổi loại, bảng, scope hoặc LCID tại update. `source_host` chỉ khi có file.
- Dùng `McpToolBase.Success/Error/DryRun/Partial` và `McpToolResults` hiện hành. Trả object camelCase, các trường chung `action, scope`, giữ `summary` do helper thêm. Lỗi cho mã ổn định tại `details.code` và hint cụ thể. Không tự gắn prefix. Xem lại vị trí serialize của details trong helper khi viết assert. Không embedding Base64, raw XML, clientdata, đường dẫn tùy ý do server gửi, giá trị ô, token hoặc stack trace.
- Item list tối thiểu `id, name, documentType, entityName, languageCode, templateStatus, modifiedOn`. Detail thêm `description, version, ownerId, ownerType` (hai trường owner chỉ personal). Unknown choice → null + warning, không đoán đuôi file. Phân biệt `templateStatus` với trạng thái thực thi. Không trả tổng số toàn hệ thống khi chỉ lấy một trang.
- Lỗi dữ liệu đầu vào/IO/SDK → Error. Validate đọc được file nhưng gói sai → Success kèm `valid=false`, `issues` có code và part an toàn. `valid=true` chỉ nói qua kiểm tra tĩnh. Lỗi sau khi server đã ghi → Partial kèm id, backupPath nếu có, verified=false và cách đọc lại. Nếu timeout không biết đã ghi chưa, báo `outcome_unknown`, không tự retry.

## 3. Thêm router và schema P1

1. Trong `ManageAssetsTool`, giữ attribute tool hiện có. Cập nhật Title/Description và mô tả id/name. Mở guard và danh sách hợp lệ của lỗi resource. Thêm nhánh `if (normalizedResource == "document_template")` riêng sau normalize, trước chọn keys của 2 nhánh cũ. Không đổi cách xử lý action rỗng của nhánh cũ.
2. Tạo `Tools/DocumentTemplate/DocumentTemplateRequest.cs` với bảng action → keys đúng mục 2. Dùng `McpPayload.From`, `ValidateAllowedKeys` kèm tên tool, URI mục 7 và danh sách top-level như router hiện tại. Dùng `HasDuplicateKey` để chặn `filePath` cùng `file_path`. Kiểm tra JsonValueKind trước GetInt vì helper nhận cả chuỗi số. Chặn `publish, force, include_content, type, language, fetchxml, dry_run, ownerid, content, clientdata`. Bắt ArgumentException ngay tại nhánh mới, trước resolve khi có thể.
3. Gọi `McpToolInvocation.InvokeAsync(connections, env, async conn => …, cancellationToken)` một lần. Tạo worker nội bộ `Tools/DocumentTemplate/DocumentTemplateWorker.cs` kế thừa McpToolBase, truyền `conn.OrgServiceAsync, conn.Options, conn.Context, conn.EnvFolderName, conn.EnvironmentHost` và server/token theo nhu cầu. Không gắn attribute MCP. Worker giữ tên biến `orgServiceAsync`, không cache connection toàn cục. Dùng `WorkspaceFolderHelper.GetAsync` khi cần file. Validate chỉ dùng workspace và ngữ cảnh connection, không gọi CRUD.
4. `McpInputSchemaEnricher.cs` giữ Required chung là resource. Thêm document_template vào resource, thêm validate vào action chung (list/detail/download đã có). Thêm `scope`, `document_type` bằng StrEnum, `language_code` bằng Int, `source_host` bằng Str, cập nhật mô tả entity_name, file_path, max_records. Khi mở P2 thêm expected_version dạng Str. Không lặp key trong ObjectProperties. Không đưa scope vào required toàn tool, không đổi enum type hay language cũ.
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

## 5. Validate và kiểm tra nguồn

Thêm `Tools/DocumentTemplate/OfficePackageValidator.cs`. Bắt đầu với System.IO.Compression.ZipArchive và XmlReader. Dùng chung cho validate và upload. Download cho phép lưu bản gốc khi chỉ có cảnh báo mapping, chặn lỗi an toàn hoặc sai định dạng. Không cần cài Office trên server.

1. Resolve file_path tương đối theo workspace, cho path tuyệt đối nằm bên trong. Từ chối thoát root, UNC, URL, alternate stream, reparse point dẫn ra ngoài. Áp dụng cả cho env folder, manifest, file backup và thư mục output. Dùng Path.GetFullPath, so sánh theo biên thư mục và kiểm tra symlink/junction. Không copy file tùy ý vào workspace.
2. **Ngưỡng khởi điểm do DevKit đề xuất**, chưa phải giới hạn Dataverse. 10 MiB file nén, 100 MiB tổng giải nén, 2.000 ZIP entry, 16 MiB mỗi XML, 1 MiB manifest nguồn. Dùng hằng riêng và test tại biên. Kiểm tra khi đọc stream, không chỉ tin header. Với content Base64 chuẩn kiểm tra trước theo 4 × ceil(maxBytes/3). Đọc file một lần có giới hạn. Kiểm tra, băm và upload chính những byte đó.
3. Chỉ nhận .docx và .xlsx. Chặn trống, hỏng, mã hóa, đuôi giả, entry trùng/thoát thư mục, VBA, macro-enabled, DTD, external entity. Không giải nén ra đĩa, không truy cập URL hoặc chạy macro/công thức. Đọc [Content_Types].xml và _rels/.rels theo namespace, kiểm tra relationship officeDocument nội bộ trỏ đúng main part và MIME. Phát hiện external link, OLE, data connection, pivot cache bằng cấu trúc. Báo warnings có mã và số lượng, không in URI hoặc dữ liệu. Dừng upload nếu có nội dung thực thi/nhúng không được duyệt. Không bảo đảm quét virus.
4. **Word** cần word/document.xml, content type `application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml`. Tìm URI bắt đầu `urn:microsoft-crm/document-template/` trong custom XML/schema refs. Đếm content control, dataBinding và repeating section ở body/header/footer, đối chiếu storeItemID với itemProps khi có. Nếu thiếu dấu CRM, báo `missing_crm_mapping` và chặn upload Word. Nếu không đủ bằng chứng về bảng thì cảnh báo `entity_unverified`. Không suy GUID hoặc OTC từ chuỗi URI. Không sửa XML.
5. **Excel** cần xl/workbook.xml, content type `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml`, ít nhất một worksheet được trỏ qua workbook relationships. Đếm bảng/cột, defined names, hidden sheets, external links, pivot cache. Không yêu cầu namespace Word, không tự sinh clientdata. Khi chưa có fingerprint từ mẫu Online, trả `binding_unverified` kể cả khi ZIP hợp lệ. Chỉ mở P2 Excel sau khi QA chứng minh round trip dùng được với cột và view thật, bao gồm một workbook thường làm đối chứng âm. Nếu chưa phân biệt được workbook thường thì chỉ cho sửa file có nguồn từ template cùng org đã kiểm tra và giữ nguyên cấu trúc liên kết được xác nhận.
6. **Nguồn**. Ưu tiên manifest cùng stem .source.json. Nếu có thì kiểm tra schema, scope, type, bảng, LCID khi biết và normalized host của connection. Update có manifest phải khớp ID. Nếu thay file sau khi download, hash khác là bình thường, trả `contentChanged`, không coi là giả mạo backup. Với phôi từ UI không có manifest, nhận `source_host` dạng DNS host trần do người dùng khai báo, không nhận URL hoặc credential. Nếu cả hai có mặt phải đồng nhất. Origin = `manifest_match | declared_match | unknown | mismatch`. Unknown/mismatch cho cảnh báo khi validate, **chặn ghi file lên Dataverse**. Không dùng env alias để xác thực host. Metadata nguồn có thể bị sửa, đây là biện pháp chống nhầm chứ không chứng minh xuất xứ. Kiểm tra với user về nguồn nếu chưa rõ, không tự điền host đích cho khớp.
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

## 7. Hướng dẫn nhúng và khả năng tìm thấy tính năng

Làm ngay cùng P1. Không cần chờ QA của P2. Mỗi lần mở action bổ sung guide và description trong cùng thay đổi.

1. Thêm `Resources/Instructions/instructions_for_manage_document_template.md`, một H1 và H2 theo định dạng bên dưới. Viết tiếng Anh như các guide hiện có. Mỗi key có quy tắc và ví dụ arguments ngắn, không đưa nội dung hướng dẫn trước H2 đầu. `DynamicsCrm.DevKit.Cli.csproj` đã embed wildcard `Mcp\Resources\Instructions\*.md`.
2. Tạo `InstructionResources.ManageDocumentTemplateInstructions()` trong `Resources/InstructionResources.cs` gọi ReadInstruction với filename trên. Thêm một GuideEntry vào `Tools/ReadInstructionTool.cs` giống report, name = filename bỏ .md, URI trùng dòng index. Không thêm [McpServerResource].
3. Thêm **một dòng index** sau dòng report của ManageAssetsTool.Description. Giữ các chuỗi `local .rdl`, `devkit report --type upload --create` và hướng dẫn cũ. Ghi rõ create template là ghi live khi đã mở P2. Không áp dụng quy tắc create local của report.
4. Test `ReadInstruction/ReadInstructionToolTests.cs` hiện đếm **13 GuideEntries** → 14 nếu baseline chưa đổi. **Giữ 13 methods.Count** trong kiểm tra IndexedToolMethods vì không thêm tool. Kiểm tra mọi H2 được quảng bá. Mỗi lần read_instruction tối đa 4 key, giới hạn nhiều section tổng 16 KiB UTF-8.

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
3. Với update/delete/undo update, kiểm tra `expected_version` so với bản mới nhất. Khi table hỗ trợ, chuyển RowVersion sang Target Entity/EntityReference, dùng `ConcurrencyBehavior.IfRowVersionMatches`. Nếu thiếu version hoặc không hỗ trợ, mặc định chặn các thao tác cần chống ghi đè và báo `concurrency_unavailable`. Không retry kiểu overwrite. Đây là chính sách an toàn đề xuất, có thể giới hạn tính năng trên bảng hệ thống. [Tài liệu concurrency](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/optimistic-concurrency).
4. Nếu `Options.DryRun || Context.MutationsBlocked` trả DryRun kế hoạch và trường thay đổi sau preflight, không tạo file, không hỏi confirmation, không gọi mutation. Không nhận dry-run từ payload. Khi được ghi, dùng `InteractiveConfirmation.FormHandler(server)` và `InteractiveConfirmation.ConfirmAsync` theo policy `Context.BypassElicitation` cho create, update, delete và undo. Nêu host, scope, type, tên/ID và ảnh hưởng. Từ chối hoặc hủy thì kết thúc. Không tự bypass. Kiểm tra token sau chờ.
5. Backup update trước ghi theo bước 9. Thực thi duy nhất qua `Tools/Helper/DataverseMutationExecutor.CreateAsync` hoặc `ExecuteAsync(context, orgServiceAsync, request, cancellationToken)` cho CreateRequest/UpdateRequest/DeleteRequest. Không gọi trực tiếp SDK mutation. Bắt lỗi version, permission, IO, cancel, timeout và service fault đã lọc. Không đưa content vào exception.
6. Đọc lại theo GUID. Đối chiếu tên, bảng, LCID, loại, status, owner personal, version và hash content nếu có upload. Nếu khác, báo Partial cụ thể. Không tự đổi trạng thái hoặc xóa để bù trừ. Cần ghi nhận version vừa đọc lại để undo. Người dùng muốn tạo tài liệu thật thì hướng dẫn thao tác qua giao diện ứng dụng.
7. Xem `Tools/Helper/ProtectedSystemTables.cs`, `Tools/ManageRecordTool.cs`, `Tools/UpsertRecordsTool.cs`, `Tools/ExecuteWebApiTool.cs`. Hiện chưa có mục chuyên biệt cho hai bảng này. **Không chặn CRUD chung ở P1**. Việc thay đổi hành vi tool khác cần quyết định riêng của aP. Nếu được duyệt khi tính năng tương ứng đã sẵn sàng, chặn đúng mutation record/upsert/bulk và đường Web API POST collection, PATCH/DELETE theo key của cả hai entity set, test GET vẫn chạy và gợi ý đúng scope. Không tuyên bố đã khóa mọi đường truy cập.

## 9. Backup P2 và undo/delete P3

- Gọi `Tools/Delete/McpUndoPipeline.SaveEnvelopeBinaryBackup` với workspace, envFolder, host, tool = manage_assets, resource = document_template, action = update/delete, objectId, objectName, undoSupported theo khả năng thật, contentExtension (.docx hoặc .xlsx), contentBytes gốc, metadata và subSegments = scope, backups. Dùng overload tường minh, tránh nhánh suy tool từ resource của McpDeletePipeline. Trả `MetaPath` dưới `backupPath`. Không gán undoSupported=true cho backup P2 khi chưa có undo.
- Envelope v2 đã có environmentHost, objectId, objectName, action, tool, resource. data gồm scope, logicalName, documentType, entityName, languageCode, description, status, ownerId/ownerType nếu có, contentExtension, sha256, beforeVersion và danh sách trường đã thay đổi. Nếu phải giữ clientdata để khôi phục đầy đủ thì giữ trong backup cục bộ có giới hạn, tránh trả ra MCP. Không ghi field chỉ đọc về server. Kiểm tra đọc lại được cả cặp trước mutation, lỗi backup chặn ghi.
- Để undo update an toàn, lưu version và hash kết quả đã xác nhận sau update trong receipt cùng stem `.applied.json`, ghi nguyên tử không đè, chứa objectId, hash của meta và version sau ghi. Thiếu receipt thì chặn undo update. Nếu ghi receipt thất bại sau mutation trả Partial kèm backupPath để phục hồi thủ công. Không tự động dùng backup P2 cũ chưa hỗ trợ undo.
- Undo chỉ nhận `.meta.json` trong thư mục đúng scope. Kiểm tra đường dẫn, kích thước trước khi đọc. Dùng `LoadEnvelope` với allowedActions update/delete, xác minh tool, resource, undoSupported, host thật khớp và không rỗng cả hai, scope, ID và logicalName. Helper cho qua nếu cả hai host null, cần chặn riêng. Chọn **đúng** companion cùng stem từ enum loại, không fallback tìm file bất kỳ. `LoadBinaryEnvelope` có fallback và đọc toàn file nên kiểm tra trước hoặc đọc bounded sau LoadEnvelope. So hash, kiểm tra package. Không tin đường dẫn từ metadata.
- Undo update yêu cầu version hiện tại = expected_version = version trong receipt và đúng ID/hash sau update. Lưu backup của trạng thái sắp bị ghi đè, restore chỉ field đã đổi qua gateway và đọc lại. Không chấp nhận bản sao cũ để ghi đè lần sửa mới hơn.
- Delete chỉ mở khi có thử nghiệm GUID gốc tái tạo được, không ghi đè bản ghi còn tồn tại, không mất owner/quyền, và kiểm tra phụ thuộc phù hợp. Không gán component type của report. Chặn personal có share/owner không phục hồi được, chặn khi không xác định được. Lặp quy trình dry-run → confirmation → backup → gateway → kiểm tra. Undo delete chỉ khi xác định bản ghi thực sự vắng mặt, không coi access denied là đã xóa. Tạo lại theo whitelist, kiểm tra ID và quyền. Không hứa khôi phục lịch sử audit hay thời điểm tạo gốc. Nếu chưa bảo đảm được, tiếp tục tắt delete và undo tương ứng.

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

Thay GUID, version, đường dẫn và host bằng dữ liệu đã xác nhận. Các ví dụ độc lập. `org.example.com` là host minh họa. Lấy id bằng list, lấy version mới bằng detail. Dùng filePath của download hoặc phôi chính chủ từ UI. Không gửi chuỗi Base64 vào chat.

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
    "source_host": "org.example.com",
    "expected_version": "4201"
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
    "scope": "organization",
    "expected_version": "4202"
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
    "backup_path": ".devkit/default/document_template/organization/backups/11111111111141118111111111111111-20261222143000-update.meta.json",
    "expected_version": "4202"
  }
}
```

Ví dụ undo dùng backup của update. Khi phục hồi sau delete, bỏ expected_version và dùng backupPath của delete đã xác minh. Đọc lại bằng detail sau mọi lần ghi. Không thử ghi vào GUID ví dụ.
