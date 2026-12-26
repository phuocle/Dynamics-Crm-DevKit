# Kiểm toán độc lập Solution REA trên feat/solution-rea

## 1. Executive Summary & Go/No-Go Verdict

**NOT READY — MAJOR GAPS.** MCP client có thể đọc prompt nhưng không thể hoàn thành chuyển đổi managed → unmanaged bằng các engine mới. Ưu tiên sửa phạm vi thay đổi quyền BPF và tính an toàn của cleanup trước khi mở đường ghi qua MCP.

- Repository `phuocle/Dynamics-Crm-DevKit`, [commit được kiểm toán](https://github.com/phuocle/Dynamics-Crm-DevKit/commit/8ef880a8d84e8fa92fb835af54a3d9451bf6a256) trên `feat/solution-rea`. Mọi số dòng dưới đây thuộc commit này. Khi sửa, tìm lại theo symbol nếu dòng đã dịch chuyển.
- Baseline và merge base `v5.5` cùng trỏ đến `423d26e27b1f49ffc46cffb5a5ed22dcb3c2b3cb`. Phạm vi gồm 9 commit, 43 file, +6.780 / −60 dòng.
- Đối chiếu [kế hoạch](MCP-Solution-REA-Implementation-Steps.md) dòng 37–44, 50–278 và [phân tích](MCP-Solution-REA-Analysis.html) dòng 256–507. Các dấu hoàn thành trong kế hoạch chưa đủ để chứng minh khả năng gọi qua MCP.
- Kiểm tra tĩnh, đối chiếu metadata và chạy hai bộ lọc unit test. Chưa chạy chuyển đổi trên Dataverse thật. PASS chỉ áp dụng trong phạm vi đã kiểm tra.
- Quy ước đường dẫn tính từ `v5/`. `C/` là `DynamicsCrm.DevKit.Cli/`, `M/` là `C/Mcp/`, `T/` là `M/Tools/`, `U/` là `DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/`.

## 2. Phase-by-Phase Audit Table

| Phase | Status | Wired into MCP Tool? | Real Dataverse Viability | Key Evidence (file:line) |
|---|---|---|---|---|
| 1 Classic Workflow | PASS | Yes | Có route đọc và ghi, kiểu SDK phù hợp. Chưa thử activation thật. | T/InspectAutomationTool.cs:120, T/ManageLogicTool.cs:141–167, T/Workflow/ClassicWorkflowOperations.cs:528–552,850–870, T/GetWorkflowsTool.cs:300–339 |
| 2 Layer delta và GUID | PARTIAL | Partial | BPF dùng preservation. Không bật được delta qua facade. | T/InspectMetadataTool.cs:22,194–201, T/GetSolutionComponentsTool.cs:65–70,939–968, T/Workflow/BpfAuthoringOperations.cs:196–198 |
| 3 Mini ZIP | FAIL | No | Có structural test. Cleanup có thể báo thành công khi attach lỗi. | T/SolutionPackaging/MiniSolutionImporter.cs:52–69,91–156 |
| 4 Canvas App | FAIL | No | Block download đúng hướng. Rewrite JSON chưa có kiểm chứng ngữ nghĩa. | T/GetPagesTool.cs:100–114, T/CanvasApp/CanvasAppExtractor.cs:137–140, T/CanvasApp/MsappRewriter.cs:96–143 |
| 5 PCF | FAIL | No | Có extract, analysis, ZIP và skeleton. Chưa kiểm đủ dependency. | T/GetCustomControlsTool.cs:97–108, T/Pcf/PcfExtractor.cs:154–190, T/Pcf/PcfRepackager.cs:25 |
| 6 BPF | PARTIAL | Yes | Bốn action có route. Chưa giới hạn quyền theo backing entity thực. | T/ManageLogicTool.cs:288–308, T/Workflow/BpfAuthoringOperations.cs:86–95,412–494 |
| 7 Plugin | FAIL | No | Source type và CLI sinh ra có lỗi. Filter phụ thuộc caller. | T/Plugin/PluginReversePipeline.cs:101–125,193–216,334–354, C/Tasks/TaskNewItem.cs:201–204 |
| 8 Enterprise config | FAIL | No | Có helper generic. Thiếu orchestration và policy theo bảng. | T/SolutionPackaging/EnterpriseConfigReplayHelper.cs:44–55,83–109,165–261 |
| 9 Prompt và guide | PARTIAL | Partial | Đọc được guide. Một số lệnh không có trong public API. | M/McpServerHost.cs:105–107, M/Prompts/DevKitPrompts.cs:124–146, T/ReadInstructionTool.cs:96–118 |

## 3. Unwired / Dead Code Inventory

### Các entry point không tìm thấy caller thực thi trong CLI ngoài UnitTests

Tìm declaration và reference trong toàn bộ `v5/DynamicsCrm.DevKit.Cli/`, kiểm tra caller, attribute và facade. Host dùng `WithToolsFromAssembly`, `WithResourcesFromAssembly`, `WithPromptsFromAssembly` tại `M/McpServerHost.cs:105–107`. Không tính method được MCP discover bằng attribute là dead chỉ vì thiếu lời gọi C# trực tiếp.

| File | Symbol và dòng | Hệ quả |
|---|---|---|
| T/Helper/SolutionLayerDeltaHelper.cs | ExtractTargetLayer:31 | Không có route lấy nội dung layer qua helper này. |
| T/Helper/GuidPreservationHelper.cs | IdMapStore.SaveToFile:103, LoadFromFile:115 | Chưa lưu và resume ID map. |
| T/GetPagesTool.cs | get_page_detail:100 | Chỉ worker C# mới gọi extractor và inspector. |
| T/CanvasApp/CanvasAppExtractor.cs | SaveToDirectory:88 | Không có đường lưu workspace mới. |
| T/CanvasApp/CanvasAppDeployer.cs | DeployAsync:29 | Không có route deploy. |
| T/GetCustomControlsTool.cs | get_custom_control_bundle_info:97 | Không có route phân tích bundle. |
| T/Pcf/PcfRepackager.cs | DeployUnmanagedAsync:25 | Không có route Mode 1. |
| T/Pcf/PcfReverseHelper.cs | PrepareReverseWorkspace:119 | Không có route Mode 2. |
| T/Plugin/PluginReversePipeline.cs | ExtractAssembly:75, SaveReverseWorkspace:259 | Không có lệnh khởi động pipeline mới. |
| T/Helper/SmartGuidScanner.cs | ScanDirectory:42, RewriteDirectory:48 | Prompt không thể gọi scanner. |
| T/SolutionPackaging/EnterpriseConfigReplayHelper.cs | ExtractCustomConnector:83, DeployCustomConnectorAsync:109, ReplayTableRecords:201 | Không có route extract, deploy hoặc seed replay. |

`CanonicalEnterpriseConfigOrder` tại `T/SolutionPackaging/EnterpriseConfigReplayHelper.cs:46–56` chỉ có khai báo, kể cả khi tìm trong UnitTests.

### Các helper có caller nội bộ nhưng chuỗi gọi không tới MCP hoặc CLI

- **Phase 2.** `T/Helper/SolutionLayerDeltaHelper.cs:60` FilterByTargetSolution nằm sau flag chưa expose. `T/Helper/GuidPreservationHelper.cs:49,62,74,97,249` Record, TryResolve, RewriteGuidsInText, ToJson và RecordIfChanged thuộc các luồng chưa được nối. Riêng ApplyCreateId tại dòng 234 có caller BPF thật.
- **Phase 3.** Trong `T/SolutionPackaging/`, MiniSolutionZipBuilder.cs:34,40,73,119,159,200 chứa GenerateTempSolutionUniqueName, NormalizeAndValidateEntryPath, BuildZipBytes, BuildCanvasAppZip, BuildPcfControlZip, BuildCustomConnectorZip. SolutionXmlTemplates.cs:53,75,138 chứa BuildContentTypesXml, BuildSolutionXml, BuildCustomizationsXml. MiniSolutionImporter.ImportAsync:33 gọi `T/Helper/DataverseMutationExecutor.cs:196` ExecuteApprovedMiniSolutionImport. Ba caller thuộc CanvasAppDeployer, PcfRepackager và EnterpriseConfigReplayHelper đều thiếu route.
- **Phase 4.** Trong `T/CanvasApp/`, CanvasAppExtractor.cs:43,52,64 MapKind, Extract, ExtractByName. MsappInspector.cs:46 Inspect. MsappRewriter.cs:33 Rewrite. CanvasAppDeployer.cs:90 BuildPostDeployChecklist.
- **Phase 5.** Trong `T/Pcf/`, PcfExtractor.cs:45,57,81,198 Extract, ExtractByName, SaveToDirectory, StripControlPrefix. PcfReverseHelper.cs:39 AnalyzeBundle.
- **Phase 7.** `T/Plugin/PluginReversePipeline.cs:138,186,227` UnpackNupkg, GenerateScaffoldPlan, BuildCrmPluginRegistrationAttribute.
- **Phase 8.** `T/SolutionPackaging/EnterpriseConfigReplayHelper.cs:165` PrepareTargetRecord chỉ phục vụ replay engine.

Các record input/output có reference nội bộ. Ví dụ PluginStepSpec và PluginScaffoldPlan tại `T/Plugin/PluginReversePipeline.cs:25,62`, MiniSolutionImportResult tại `T/SolutionPackaging/MiniSolutionImporter.cs:16`. Không tính chúng là entry point độc lập.

### Cách tái kiểm tra

```bash
git diff --name-status v5.5 8ef880a8d
rg -n 'get_page_detail|get_custom_control_bundle_info|include_layer_delta|CanonicalEnterpriseConfigOrder|PluginReversePipeline\.|SmartGuidScanner\.' v5/DynamicsCrm.DevKit.Cli -g '*.cs'
rg -n 'get_page_detail|get_custom_control_bundle_info|include_layer_delta' v5/DynamicsCrm.DevKit.Cli.UnitTests -g '*.cs'
```

Kết quả tiêu biểu ở commit audit gồm khai báo `GetPagesTool.cs:100`, `GetCustomControlsTool.cs:97` và flag `GetSolutionComponentsTool.cs:70,128`. Các test gọi thẳng worker tại `U/CanvasApp/CanvasAppEngineTests.cs:198`, `U/Pcf/PcfEngineTests.cs:91`, `U/Helper/SolutionReaPhase2Tests.cs:220`. Facade `T/InspectMetadataTool.cs:194–214` chỉ gọi inventory và list cũ.

## 4. Prompt vs. Reality Mismatch Check

Đối chiếu `M/Prompts/DevKitPrompts.cs:124–146` với `M/Resources/Instructions/solution_rea_guide.md:5–42`.

| Lời hướng dẫn | Thực tế và cách sửa |
|---|---|
| `connection_list()` | Worker tại T/ConnectionListTool.cs:11–17. Dùng `get_context(action='connections')` tại T/GetContextTool.cs:17,43–48. |
| `get_solution_components(include_layer_delta=true)` | Worker tại T/GetSolutionComponentsTool.cs:65–75 yêu cầu solution name. Public route là `inspect_metadata(resource='solution_components', name=...)`. T/InspectMetadataTool.cs:22,194–201 thiếu option và không truyền đối số thứ năm. Sửa cả schema và dispatch trước khi hướng dẫn gọi. |
| `manage_logic(resource='bpf', action='create_definition')` | Action có thật. Cần bổ sung name, entity_name, payload.xaml, payload.uniquename theo T/Workflow/BpfAuthoringOperations.cs:100–135. assign_roles có tại dòng 91. |
| `GuidPreservationHelper`, `SmartGuidScanner` | Internal C# tại T/Helper/GuidPreservationHelper.cs:147 và T/Helper/SmartGuidScanner.cs:31. Chưa có callable scanner. |
| `devkit new-project`, `devkit new-item` | Template ID hợp lệ tại DynamicsCrm.DevKit.Shared/Templates/TemplateCatalog.cs:26–31,42. C/Tasks/TaskNewProject.cs:45–47 cần type, name, solution. C/Tasks/TaskNewItem.cs:201–204 cần project khi không tương tác. |
| `PublishAll`, `ExportSolution` | Đây là tên thao tác. Public route qua `manage_admin` với resource publish/action publish không có target hoặc resource solution/action export tại T/ManageAdminTool.cs:123,132,546. |
| `ilspycmd`, `dotnet build`, `pac solution export` | Công cụ bên ngoài, phụ thuộc môi trường client. T/Plugin/PluginReversePipeline.cs:295–309 chỉ ghi hướng dẫn ra Markdown. |

Cả sáu prompt parameter source_env, target_env, solution_name, target_solution_name, decompile_pcf, include_seed_data đều có tại DevKitPrompts.cs:127–132. Hai option cuối chỉ ảnh hưởng chuỗi trả về. Guide được đọc qua `read_instruction(name='docs://solution_rea_guide', section='preflight_gate, checkpoint_layout, replay_order, hard_limitations')` theo T/ReadInstructionTool.cs:96–118 và M/Resources/InstructionResources.cs:13–20,50. Không có attribute đăng ký resource riêng cho loader này.

Guide dòng 5–16 yêu cầu alias hợp lệ, không nhận connection string, khác org URL, target không dry-run, source tồn tại và managed, loại Default/Active/Basic/System, chặn managed target và kiểm tra reuse unmanaged target. DevKitPrompts.cs:134–146 chỉ nội suy văn bản. Không có preflight bắt buộc cấp server. M/McpConnectionRegistry.cs:59–72 cung cấp Env, Alias, Url và DryRun để triển khai gate.

## 5. Detailed Bug & Gap List

### P0 — Chặn merge

- [ ] **P0-01 · Phase 2–5, 7–9 · Thiếu đường thực thi.** Xem inventory mục 3 và T/InspectMetadataTool.cs:22,194–214. Nối các engine qua facade phù hợp, expose schema và cập nhật prompt đồng thời. Kiểm thử từ `tools/list` và `tools/call` tới SDK mock, gồm inventory, extract, deploy, replay và verify. Giữ nguyên public API cũ.
- [x] **P0-02 · Phase 6 · Quyền BPF vượt phạm vi.** *Fixed & verified:* `BpfAuthoringOperations.MutateRolesAsync` bắt buộc BPF workflow `id`, kiểm tra `category == 4`, đối chiếu `payload.backing_entity` với `uniquename` thực của BPF, yêu cầu đủ 6 privilege và chạy `InteractiveConfirmation.ConfirmAsync` qua `ManageLogicTool` (`FormHandler(server)`). Verified by `BpfAuthoringOperationsTests.MutateRoles_BlocksUnrelatedEntity_WrongCategory_MissingId_DeclinedConfirm_And_IncompletePrivileges_ZeroWrites` (41/41 tests passed).
- [x] **P0-03 · Phase 3 · Cleanup sau attach lỗi.** *Fixed & verified:* `MiniSolutionImporter.ImportAsync` chặn trùng tên temp/target, kiểm tra temp chưa tồn tại trước import và target không phải managed; khi `AddExistingComponent` thất bại thì giữ nguyên temp container để phục hồi và trả `Success=false` kèm `ImportJobId`; khi `Delete`/readback thất bại hoặc `ismanaged=true` cũng trả `Success=false`. Verified by `ImportAsync_AttachFailure_PreservesTempContainerAndReportsPartialFailureWithJobId` và `ImportAsync_BlocksPreExistingTemp_SameTargetName_DeclinedApproval_And_InvalidZip_ZeroExecutes` (32/32 passed).

### P1 — Lỗi ảnh hưởng tính đúng đắn và an toàn

- [ ] **P1-01 · Phase 2 · Layer delta.** T/GetSolutionComponentsTool.cs:939–968 có đủ hai filter Equal cho msdyn_solutioncomponentname và msdyn_componentid. [Metadata Microsoft](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/reference/entities/msdyn_componentlayer) công bố componentid là String, order là Integer và không liệt kê msdyn_solutionversion. Query truyền Guid trực tiếp và select version. Dùng định dạng D như T/Metadata/SolutionLayerInspector.cs:180, xác minh cột tùy chọn trên org. Dòng 366–383 của GetSolutionComponentsTool chỉ xuất thứ tự và các layer khác. Select và trả actual changes/component JSON khi cần như T/Helper/SolutionLayerDeltaHelper.cs:121–127. Chưa có bằng chứng live rằng provider từ chối Guid.
- [x] **P1-02 · Phase 3 · Approval import.** *Fixed & verified:* `MiniSolutionImportApproval` xác minh manifest ZIP (`[Content_Types].xml`, `solution.xml`, `customizations.xml`, `<Managed>0</Managed>`, chống ZipSlip, khớp `UniqueName`, SHA-256 payload) và chạy `InteractiveConfirmation.ConfirmAsync`; `DataverseMutationExecutor.ExecuteApprovedMiniSolutionImport` bắt buộc token `MiniSolutionImportApproval` khớp SHA-256 trước khi gọi `orgService.Execute`. Verified by `ImportAsync_BlocksPreExistingTemp_SameTargetName_DeclinedApproval_And_InvalidZip_ZeroExecutes` (0 `Execute` khi từ chối approval hoặc ZIP sai).
- [ ] **P1-03 · Phase 7 · Nhận diện package.** T/Plugin/PluginReversePipeline.cs:92–114,124–125 dùng sourceType==2 cho cả unpack và IsPackage. [PluginAssembly.SourceType](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/reference/entities/pluginassembly#sourcetype) ghi 2 là Normal, 4 là File Store. C/Tasks/TaskServer.cs:336 cũng dùng 4 cho FileStore. Fixture U/Plugin/PluginReversePipelineTests.cs:91–93 đặt 2 cùng packageid. Phân biệt storage với quan hệ packageid. Test 0, 2, 4, thiếu reference, thiếu content và nhiều DLL. Dòng 165–183 có fallback chọn DLL đầu khi không khớp tên, cần báo ambiguity thay vì chọn nhầm.
- [ ] **P1-04 · Phase 7 · CLI thiếu --project.** T/Plugin/PluginReversePipeline.cs:193–216 sinh cả Plugin và Workflow thiếu project. C/Models/NewItemCommandArgs.cs:18–46,74–76 có các option stage, execution, order và project. C/Tasks/TaskNewItem.cs:201–204 throw khi không thể prompt. Truyền project đích và test qua validator thật. U/Plugin/PluginReversePipelineTests.cs:171–172 chỉ kiểm substring.
- [ ] **P1-05 · Phase 7 · Step scope.** T/Plugin/PluginReversePipeline.cs:315–354 lọc đúng ID trước khi load image nếu allowedStepIds khác null. Null lấy mọi step. Tạo tập từ solutioncomponent của đúng solution với [type 92](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/reference/entities/solutioncomponent). Trong REA, phân biệt chưa có inventory với tập rỗng. Test hai solution dùng chung assembly, step ngoại lai và image tương ứng.
- [ ] **P1-06 · Phase 7 · Registration chưa đủ.** T/Plugin/PluginReversePipeline.cs:334–347,362–384,417–440,455–461 có message/filter, unsecure configuration, stage 10/20/40, mode, rank, image alias và attributes. Thiếu sdkmessageprocessingstepsecureconfigid, impersonatinguserid và image messagepropertyname. Stage lạ mặc định PostOperation. Giữ metadata, đánh dấu manual review và yêu cầu cấu hình lại secret an toàn. Không đưa secret vào blueprint. [Schema step](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/reference/entities/sdkmessageprocessingstep).
- [ ] **P1-07 · Phase 4 · Rewrite chuỗi toàn cục.** T/CanvasApp/MsappRewriter.cs:96–143 thay text trong Properties.json, References/DataSources.json và Controls/*.json. Có thể thay nhầm label hoặc Power Fx, hay làm sai escaping. Header.json không thuộc danh sách rewrite. Chưa xác minh checksum/AppChecker trên app thật. Parse JSON, sửa đúng field, test chuỗi trùng tên, ký tự đặc biệt và mở/lưu lại app sau import.
- [ ] **P1-08 · Phase 8 · Replay generic.** T/SolutionPackaging/EnterpriseConfigReplayHelper.cs:46–80,165–193,201–261 suy primary key từ logical name, bỏ danh sách cố định, chỉ remap EntityReference trực tiếp rồi Create và tùy chọn SetState. Dùng PrimaryIdAttribute, IsValidForCreate, policy theo bảng, resolve lookup và activation theo dependency. Kiểm thử queue → template → sla → slaitem → routingrule → routingruleitem → convertrule → convertruleitem, seed custom table, collision và chạy lại không nhân đôi record.
- [ ] **P1-09 · Phase 9 · Preflight và resume.** M/Prompts/DevKitPrompts.cs:134–146 phản chiếu input vào prompt, kể cả raw connection string nếu được truyền. Guide dòng 5–27 mô tả gate và checkpoint. Validate trước khi nội suy, fail closed trước mọi ghi, so sánh org ID đã resolve, kiểm tra managed/system/dry-run và target collision. Ràng buộc manifest với source/target, ID và version. Lưu progress.json, id-map.json và báo cáo theo trạng thái thực. Test alias khác nhưng cùng org, raw input, checkpoint sai target và resume sau lỗi.

### P2 — Độ phủ và hồi quy

- [x] **P2-01 · Phase 6.** *Fixed & verified:* Đã đồng bộ description (`ManageLogicTool.cs:54`) và thông báo lỗi (`ManageLogicTool.cs:307,324`) với đủ 4 action `create_definition`, `update_definition`, `assign_roles`, `revoke_roles`. Verified by `CreateDefinition_RejectsMissingOrMismatchedPublisherPrefix_And_ManageLogicDescriptionIncludesAllBpfActions` + `TokenAudit` (41/41 passed).
- [x] **P2-02 · Phase 6.** *Fixed & verified:* `BpfAuthoringOperations.MutateRolesAsync` đối chiếu tập privilege tìm được với đủ 6 prefix bắt buộc, từ chối kèm danh sách privilege thiếu và zero writes khi thiếu bất kỳ privilege nào. Verified by `MutateRoles_BlocksUnrelatedEntity_WrongCategory_MissingId_DeclinedConfirm_And_IncompletePrivileges_ZeroWrites`.
- [x] **P2-03 · Phase 6.** *Fixed & verified:* `UniqueNamePattern` bắt buộc format có publisher prefix (`^[a-z][a-z0-9]{1,7}_[a-z0-9_]+$`) và kiểm tra khớp `solRes.Prefix` khi truyền `solution_name`. Verified by `CreateDefinition_RejectsMissingOrMismatchedPublisherPrefix_And_ManageLogicDescriptionIncludesAllBpfActions`. (Ghi chú: activation backing entity & designer readback vẫn cần verify thêm trên sandbox Dataverse thật).
- [ ] **P2-04 · Phase 4.** T/CanvasApp/CanvasAppExtractor.cs:137–140 và T/Helper/FileColumnTransferHelper.cs:104–126 dùng InitializeFileBlocksDownload và DownloadBlock cho [document kiểu File](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/reference/entities/canvasapp#document). MapKind:43–50 đúng 0/1/2 nhưng 3 được ghi generative_page thay vì [Unified App](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/reference/entities/canvasapp#canvasapptype). Sửa mapping và test loại chưa hỗ trợ.
- [ ] **P2-05 · Phase 5.** T/Pcf/PcfExtractor.cs:154–190 tìm webresource qua prefix cc_ hoặc /cc_ và decode Base64. T/SolutionPackaging/MiniSolutionZipBuilder.cs:159–195 ghi `Controls/<name>/ControlManifest.xml` và assets. Đối chiếu manifest với bundle.js, CSS, resx và dependency, chặn package thiếu file. Kiểm chứng bằng export/import thật.
- [x] **P2-06 · Phase 3–5, 8.** *Fixed (static/manifest verified; live sandbox import pending manual test):* `MiniSolutionImportApproval.TryValidateZipManifest` kiểm tra cấu trúc OPC (`[Content_Types].xml`, `solution.xml`, `customizations.xml`), `<Managed>0</Managed>`, `UniqueName`, `RootComponent` type > 0 và chặn ZipSlip trước mọi import. Verified by `MiniSolutionZipBuilderTests` (32/32 passed). Live import 3 họ component (300/66/372) cần xác minh thêm trên sandbox Dataverse thật.
- [ ] **P2-07 · Phase 3–5, 7.** MiniSolutionZipBuilder.cs:49–70 chặn rooted path và parent traversal. T/Plugin/PluginReversePipeline.cs:165–183 đọc DLL trong bộ nhớ. Không thấy ZipSlip trực tiếp ở đường unpack này. T/Pcf/PcfExtractor.cs:91–102 và T/Plugin/PluginReversePipeline.cs:259–274 cần kiểm tra canonical destination, tên artifact và giới hạn dung lượng giải nén trước khi ghi.
- [ ] **P2-08 · Phase 8.** T/SolutionPackaging/EnterpriseConfigReplayHelper.cs:89–106 lấy connectorid, name, displayname, openapidefinition, connectionparameters, policytemplateinstances, ismanaged. Đối chiếu [connector](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/reference/entities/connector), bổ sung hoặc báo gap cho connectionparametersets, customcodeblobcontent, scriptoperations, iconblob, iconbrandcolor và capabilities.

### Các invariant cần giữ và chất lượng test

- Phase 1 dùng bool cho triggeroncreate, triggerondelete, subprocess, asyncautodelete, syncworkflowlogonfailure, ondemand. triggeronupdateattributelist là string/Memo. runas, scope, mode, category dùng OptionSetValue. [Workflow](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/reference/entities/workflow) có runas 0 Owner và 1 Calling User. T/Workflow/ClassicWorkflowOperations.cs:46–61,528–552,850–870 và T/GetWorkflowsTool.cs:230–244,270–271,300–339. U/GetWorkflows/GetWorkflowsToolTests_ClassicWorkflow.cs:598–600,637–659,703–705 kiểm tra create, update, clear và omission.
- Phase 2–5 có logic thật được test tại U/Helper/SolutionReaPhase2Tests.cs:104–124,220–228,330–349, U/SolutionPackaging/MiniSolutionZipBuilderTests.cs:59–63,99,124,231–239,284,305–307, U/CanvasApp/CanvasAppEngineTests.cs:113–116,180–198,300 và U/Pcf/PcfEngineTests.cs:87–96,183–188,236–252. Bổ sung test public routing và lỗi attach sau import.
- Phase 6 giữ guard tại T/ManageLogicTool.cs:303–308. U/GetBusinessProcessFlows/GetBusinessProcessFlowsToolTests_Step7B.cs:380,490,659–675,688–723 kiểm tra L387_1, L387_3 và AutomationDelete.UndoAsync với zero writes. U/Workflow/BpfAuthoringOperationsTests.cs:105–123,244–252 kiểm tra ID, category, solution link và privilege requests.
- Phase 7–9 có assertion lọc step tại U/Plugin/PluginReversePipelineTests.cs:314–317 và U/SolutionPackaging/SolutionReaPhase8And9Tests.cs:89–92. File sau dòng 108–171,216–228,232–274 kiểm tra connector mock, seed lookup, reflection và nội dung guide. Chưa kiểm chứng trọn chuỗi từ prompt tới public MCP schema.

## 6. Build & Test Verification Output

Kết quả audit trên SDK 10.0.403. Git trả về `Already up to date.`, `## feat/solution-rea` và `43 files changed, 6780 insertions(+), 60 deletions(-)` qua các lệnh dưới đây khi đã lấy đủ hai ref.

```bash
git fetch origin
git checkout feat/solution-rea
git pull --ff-only origin feat/solution-rea
git status -sb
git log v5.5..HEAD --oneline --stat
git diff --shortstat v5.5 HEAD
```

Lần đầu --no-restore thiếu Mono.Cecil, NUglify và project.assets.json (CS0234, CS0246, NETSDK1004). Restore thành công. VSTest ban đầu bị SocketException (13) trong sandbox, sau đó chạy lại với quyền mở socket nội bộ.

```bash
dotnet restore v5/DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj
dotnet build v5/DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj --no-restore
dotnet test v5/DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj --no-restore --filter "FullyQualifiedName~SolutionRea|FullyQualifiedName~PluginReversePipeline|FullyQualifiedName~MiniSolution|FullyQualifiedName~CanvasAppEngine|FullyQualifiedName~PcfEngine|FullyQualifiedName~BpfAuthoring|FullyQualifiedName~ReadInstruction|FullyQualifiedName~TokenAudit|FullyQualifiedName~TokenOptimization|FullyQualifiedName~WU2_05|FullyQualifiedName~Main_McpSetupGuide|FullyQualifiedName~Main_RootAndMcpHelp"
dotnet test v5/DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj --no-build --filter "FullyQualifiedName~L387_|FullyQualifiedName~GetWorkflowsToolTests|FullyQualifiedName~UndoBpf"
```

```text
Build succeeded.
    125 Warning(s)
    0 Error(s)
Time Elapsed 00:00:40.60
Passed!  - Failed: 0, Passed: 200, Skipped: 0, Total: 200, Duration: 4 s
Passed!  - Failed: 0, Passed: 96, Skipped: 0, Total: 96, Duration: 1 s
```

Các cảnh báo build quan sát được là NU1801 do thiếu local source `v5/Published/4.44.44.44`. Hai lượt test gồm 296 lượt đạt, chưa chạy toàn bộ suite. Bộ lọc gồm TokenAudit, TokenOptimization, ReadInstruction và prompt catalog. Sau khi sửa, chạy lại cả hai bộ lọc, bổ sung test từ MCP public API và xác minh trên hai sandbox được phép sử dụng. Đối chiếu inventory, GUID, quyền, component membership và temporary solutions sau publish trước khi kết luận sẵn sàng merge.
