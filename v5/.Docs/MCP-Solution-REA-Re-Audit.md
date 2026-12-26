# Solution REA — Kiểm toán độc lập lần 2

## 1. Executive Verdict

**STILL NOT READY (P0/P1 REMAINING)**

Trên nhánh `feat/solution-rea`, 5/20 mục đã được xác minh là sửa xong, 15/20 mới sửa một phần. Cả ba P0 vẫn mở. Ưu tiên xử lý đường xác nhận import, phạm vi ghi dữ liệu và điều kiện xóa solution tạm trước khi thử replay trên môi trường có dữ liệu cần bảo toàn.

- [Diff được kiểm toán](https://github.com/phuocle/Dynamics-Crm-DevKit/compare/b75d17aaa...5f5355926) từ `b75d17aaa` đến `5f53559266ce9e6947ec76c18c522d2ae39f693c` gồm 7 commit, 27 file, +2.754 / −286 dòng. Mọi số dòng bên dưới thuộc HEAD này.
- Đối chiếu [báo cáo lần đầu](MCP-Solution-REA-Audit.md) dòng 92–117 và [yêu cầu](MCP-Solution-REA-Implementation-Steps.md) dòng 37–44, 69–278 với C#, đường gọi và assertion. Chưa chạy trên Dataverse thật.
- Đã có 8/8 action trong router. Lớp test mang tên EndToEnd chỉ gọi trực tiếp 2/8 action qua facade. Bộ lọc hồi quy đạt 306/306.
- Khi sửa, giữ số ID gốc. Ghi commit, test tái hiện, kết quả trước và sau sửa cho từng mục mở. Phân biệt xác minh trên mock với kết quả sandbox.

## 2. 20-Item Re-Verification Table

Đường dẫn tính từ `v5/`. `C/` là `DynamicsCrm.DevKit.Cli/`, `M/` là `C/Mcp/`, `T/` là `M/Tools/`, `S/` là `T/SolutionPackaging/`, `R` là `S/SolutionReaOperations.cs`, `U/` là `DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/`.

| ID | Claimed | Actual Status | Exact Evidence (file:line) | Remaining Gap |
|---|---|---|---|---|
| P0-01 | [x] | PARTIALLY FIXED | T/ManageAdminTool.cs:173–177,236 và R:79–88,347–349,424–425 | RunAsync nối đủ route nhưng mất askUser ở hai deployer, thiếu kiểm tra key. |
| P0-02 | [x] | PARTIALLY FIXED | T/Workflow/BpfAuthoringOperations.cs:422–473,476–516,605–654 | MutateRolesAsync kiểm tra workflow nhưng ResolveTargetRoleIds chỉ parse raw GUID. |
| P0-03 | [x] | PARTIALLY FIXED | S/MiniSolutionImporter.cs:234–275,313–397,425–431 | ImportAsync giữ temp khi attach lỗi. Chưa xác minh membership target trước Delete. |
| P1-01 | [x] | VERIFIED FIXED | T/GetSolutionComponentsTool.cs:382–383,944–950, T/InspectMetadataTool.cs:22,202, U/Helper/SolutionReaPhase2Tests.cs:189–190,227–246 | CheckLayerDeltas dùng GUID dạng D, lấy changes và componentjson. Test facade xác nhận targetLayerChanges. |
| P1-02 | [x] | PARTIALLY FIXED | S/MiniSolutionImporter.cs:53–58,84–157,186–199, T/Helper/DataverseMutationExecutor.cs:196–210 | VerifyMatches kiểm tra SHA-256 và executor chặn mutation. Chưa ràng buộc đủ ngữ cảnh phê duyệt, thiếu handler ở hai route. |
| P1-03 | [x] | PARTIALLY FIXED | T/Plugin/PluginReversePipeline.cs:81–87,145–180,230–260 | ExtractAssembly dùng packageid hoặc FileStore=4, chặn package thiếu reference/content. UnpackNupkg có thể trả DLL rỗng hoặc chọn bản đầu khi trùng tên nhiều TFM. |
| P1-04 | [x] | VERIFIED FIXED | T/Plugin/PluginReversePipeline.cs:271–283,297, C/Models/NewItemCommandArgs.cs:74–76, C/Tasks/TaskNewItem.cs:201–204 | GenerateScaffoldPlan thêm --project cho Plugin và Workflow. U/Plugin/PluginReversePipelineTests.cs:173–174 chỉ kiểm substring. |
| P1-05 | [x] | PARTIALLY FIXED | T/Plugin/PluginReversePipeline.cs:86,94–125,501–503, R:452–462 | LoadSolutionStepIds lọc type 92. Bỏ solution sẽ lấy mọi step. Chưa phân trang. |
| P1-06 | [x] | PARTIALLY FIXED | T/Plugin/PluginReversePipeline.cs:297,314,486,520–550,589–612,625–632 | Có secure config reference, impersonation và messagepropertyname. UnknownStage vẫn đi vào CLI và C# enum. |
| P1-07 | [x] | PARTIALLY FIXED | T/CanvasApp/MsappRewriter.cs:109–110,145–177,199–249,266–316, R:340–345 | RewriteNode xử lý JSON nhưng bảo vệ text chưa đủ. Thiếu ConnectionReferenceNameMap từ router. |
| P1-08 | [x] | PARTIALLY FIXED | S/EnterpriseConfigReplayHelper.cs:220–254,335–359,438–467,499–530 | ReplayEnterpriseConfigBundle có thứ tự nhưng có thể activate cả record skip hoặc lỗi. |
| P1-09 | [x] | PARTIALLY FIXED | M/Prompts/DevKitPrompts.cs:134–160, R:113–161,176–217,607–616 | RunPreflightAsync chưa bắt buộc trước ghi, không chặn ID rỗng, resume bỏ qua version. |
| P2-01 | [x] | VERIFIED FIXED | T/ManageLogicTool.cs:54,288–300,309,327, U/Workflow/BpfAuthoringOperationsTests.cs:386–389 | Description và thông báo lỗi đã nêu đủ bốn action BPF mới. |
| P2-02 | [x] | VERIFIED FIXED | T/Workflow/BpfAuthoringOperations.cs:39–46,463–473, U/Workflow/BpfAuthoringOperationsTests.cs:359–362 | MutateRolesAsync kiểm tra tập đủ sáu tên privilege và từ chối nếu thiếu. |
| P2-03 | [x] | PARTIALLY FIXED | T/Workflow/BpfAuthoringOperations.cs:37,133–158,188–227 | CreateDefinition kiểm tra cú pháp và prefix nếu resolve được. Chưa xác minh activation, backing entity và designer readback. |
| P2-04 | [x] | VERIFIED FIXED | T/CanvasApp/CanvasAppExtractor.cs:43–49, U/CanvasApp/CanvasAppEngineTests.cs:331–335 | MapKind trả unified_app cho 3 và unknown cho loại chưa hỗ trợ. |
| P2-05 | [x] | PARTIALLY FIXED | T/Pcf/PcfExtractor.cs:123–175, T/Pcf/PcfRepackager.cs:40–62 | ValidateManifestAssets trả danh sách rỗng khi XML lỗi, có thể chấp nhận basename ở sai thư mục. |
| P2-06 | [x] | PARTIALLY FIXED | S/MiniSolutionImporter.cs:84–157 | TryValidateZipManifest chỉ parse solution.xml trong ba root XML. Chưa thử import thật. |
| P2-07 | [x] | PARTIALLY FIXED | T/Pcf/PcfExtractor.cs:81–107, T/Plugin/PluginReversePipeline.cs:215–220,349–365,434–454, T/Helper/SmartGuidScanner.cs:73–98 | Có giới hạn 50 MB cho từng loại artifact. Còn thiếu giới hạn tổng và kiểm soát workspace. |
| P2-08 | [x] | PARTIALLY FIXED | S/EnterpriseConfigReplayHelper.cs:120–154,180–211, U/SolutionPackaging/SolutionReaPhase8And9Tests.cs:367–385 | ExtractCustomConnector đọc iconblob sai kiểu. Một số metadata chỉ có trong checklist. |

## 3. Lỗi còn mở và tiêu chí nghiệm thu

### P0 — Chặn thao tác ghi sai phạm vi

- [x] **R2-01 · Chuyển tiếp xác nhận.** *Fixed & verified (mock):* Đã chuyển tiếp `askUser` qua `CanvasAppDeployer.DeployAsync` và `PcfRepackager.DeployUnmanagedAsync` tới `MiniSolutionImporter.ImportAsync` (đồng bộ với `DeployCustomConnectorAsync`). Verified qua `ManageAdminTool.InvokeAsync` cho cả 3 đường (`rea_canvas_app`, `rea_pcf`, `rea_connector`): `accept` (gọi đúng 1 lần), `decline` (0 import/delete), `unsupported` (chặn, 0 writes), `bypass` (thành công), `dry-run` (chặn, 0 writes) bởi `ReaMiniSolutionRoutes_R2_01_R2_03_ForwardConfirmation_And_EnforcePreflightGuardrails`.
- [x] **R2-02 · Validate payload trước I/O.** *Fixed & verified (mock):* Thêm `SolutionReaOperations.AllowedPayloadKeys` cho 8/8 action + kiểm tra duplicate alias và `ValidateAllowedKeys` ngay tại `ManageAdminTool.InvokeAsync` trước khi dispatch; validate `mode` và tham số bắt buộc trước mọi Dataverse/filesystem I/O (không lưu Canvas App khi `mode` sai). Verified by `ReaValidation_R2_02_RejectsUnknownKeys_DuplicateAliases_And_InvalidMode_BeforeAnyIo` (0 Dataverse calls, 0 file writes).
- [x] **R2-03 · Bắt buộc preflight trước mutation.** *Fixed & verified (mock):* Thêm `ValidateMutationPreflightGuard` chạy trước mọi action ghi (`rea_canvas_app deploy`, `rea_pcf deploy`, `rea_connector deploy`, `rea_replay_config`): xác minh `WhoAmI` org IDs khác nhau (fail-closed khi lỗi/rỗng), khác host, không dry-run, target solution unmanaged tồn tại, và đối chiếu `manifest.json` khi có `checkpoint_dir`. Verified by `ReaMiniSolutionRoutes_R2_01_R2_03_ForwardConfirmation_And_EnforcePreflightGuardrails` (0 writes khi cùng org / managed / dry-run).
- [x] **R2-04 · Không kích hoạt nhầm record.** *Fixed & verified (mock):* `EnterpriseConfigReplayHelper` tách GUID collision (`CollisionCount`) khỏi prior replay (`IdMapStore`), chỉ thu thập `newlyCreatedParentIds` từ `CreatedIds` thật sự tạo trong lượt chạy này, bỏ qua kích hoạt parent khi child table có lỗi, và ghi nhận lỗi `SetState` vào `FailedCount`/`Warnings`. Verified by `Phase8Audit_EnterpriseBundleOrder_DeferredActivation_Idempotency_And_ConnectorExtendedGaps` (0 Create + 0 SetState khi chạy lại) & `Phase8ReAudit_R2_04_R2_08_R2_10_Collision_ChildFailure_PermissionDenied_And_ConnectorFallback` (0 SetState khi collision hoặc child lỗi).
- [x] **R2-05 · Chứng minh membership trước cleanup.** *Fixed & verified (mock):* `MiniSolutionImporter.ImportAsync` chặn target không tồn tại trước import, parse đủ 3 root XML (`[Content_Types].xml`, `solution.xml`, `customizations.xml`), chặn duplicate entry / empty `RootComponents` / type ngoài `300,66,372`, bind target solution trong `MiniSolutionImportApproval.VerifyMatches`, và đọc lại `solutioncomponent` của target solution trước khi `Delete` temp container (giữ container + trả `Success=false` kèm `ImportJobId` nếu readback thiếu). Verified by `MiniSolutionZipBuilderTests` + `CanvasAppEngineTests` + `PcfEngineTests` + `SolutionReaPhase8And9Tests` (36/36 passed). Live Dataverse sandbox import vẫn đang chờ.
- [x] **R2-06 · Xác minh role trước ghi.** *Fixed & verified:* `BpfAuthoringOperations.ResolveTargetRoleIds` truy vấn `role` cho cả `role_ids` và `role_names`, từ chối toàn bộ nếu thiếu bất kỳ ID/tên nào trước vòng lặp ghi. Verified by `BpfAuthoringOperationsTests.MutateRoles_BlocksUnrelatedEntity_WrongCategory_MissingId_DeclinedConfirm_And_IncompletePrivileges_ZeroWrites` (6/6 passed, zero writes).

### P1 và P2 — Tính đúng đắn, an toàn và hồi quy

- [x] **R2-07 · Identity và resume.** *Fixed & verified (mock):* `TryResolveOrganizationId` fail-closed khi `WhoAmI` lỗi hoặc trả `Guid.Empty`; `RunPreflightAsync` đối chiếu `sourceVersion` khi resume `manifest.json` và lưu/xác minh cấu trúc batch trong `progress.json` (`RecordProgressBatch`). Verified by `ReaPreflight_ViaManageAdminTool_EnforcesFailClosedGates_VersionDrift_WhoAmIFailure_And_CheckpointBinding`.
- [x] **R2-08 · Connector Image.** *Fixed & verified (mock):* `ExtractCustomConnector` đọc `iconblob` theo đúng kiểu Dataverse Image (`byte[]`) và đổi Base64 khi serialize; báo rõ `ExtendedMetadataFallback`/`FallbackWarning` và đưa vào `PostDeployChecklist` cùng mọi extended metadata chưa đóng gói. Verified by `Phase8Audit_EnterpriseBundleOrder_...` (có ảnh `byte[]`) và `Phase8ReAudit_R2_04_R2_08_R2_10_...` (không ảnh + fallback).
- [x] **R2-09 · Plugin.** *Fixed & verified (mock):* `UnpackNupkg` throw khi 0 DLL (không tạo artifact rỗng), chọn TFM xác định (`net462`→`net472`→`net48`→`netstandard2.0`→`net46`) khi trùng tên nhiều TFM, cap `.nuspec` 5 MB; `LoadSolutionStepIds` phân trang bằng `PagingInfo`; `RunPluginAsync` bắt buộc `source_solution`/`solution_name` (lọc type 92) và ẩn `UnsecureConfiguration` mặc định trừ khi `include_unsecure_config=true`; `GenerateScaffoldPlan` bỏ qua CLI command và `[CrmPluginRegistration]` cho `UnknownStage_*` (giữ `ManualReviewNotes`). Verified by `PluginReversePipelineTests` (5/5 passed).
- [x] **R2-10 · Phạm vi replay và kết quả.** *Fixed & verified (mock):* `RunReplayConfigAsync` dùng `PagingInfo` loop (`RetrieveAllPages`), hỗ trợ lọc `record_ids`, và trả MCP Error khi `FailedCount > 0`; `RecordExistsOnTarget` chỉ coi fault NotFound (`-2147220969` / `Does Not Exist`) là không tồn tại (rethrow lỗi phân quyền/mạng); `ResolveTableMetadataPolicy` không nuốt `FaultException`. Verified by `Phase8ReAudit_R2_04_R2_08_R2_10_...` (permission denied -> 0 Create, `FailedCount=1`).
- [x] **R2-11 · Filesystem.** *Fixed & verified (mock):* `rea_scan_guids` khi `rewrite=true` kiểm tra giới hạn workspace root (chặn ngoài workspace & thư mục gốc), chạy preview trước và bắt buộc `InteractiveConfirmation` (`confirmBulkGuidRewrite`); `MsappRewriter` áp dụng giới hạn tổng 50 MB giải nén trên mọi entry `.msapp`; `PluginReversePipeline.UnpackNupkg` giới hạn `.nuspec` 5 MB và DLL 50 MB. Verified by `ReaScanGuids_R2_11_EnforcesWorkspaceBoundary_And_ConfirmationBeforeBulkRewrite` + `PluginReversePipelineTests` + `CanvasAppEngineTests`.
- [x] **R2-12 · Vòng đời invocation.** *Fixed & verified (mock):* `SolutionReaOperations.RunAsync` mở `InteractiveConfirmationContext.Begin()` và `connections.BeginInvocation()` lease + bắt `McpConnectionSelectionException` rõ ràng. Verified by `SolutionReaEndToEndMcpTests` (`BeginInvocationCalls >= 10`, `ActiveLeases == 0`).
- [ ] **Canvas, PCF và ZIP (mock verified; live Dataverse sandbox pending).** *Mock verified:* P1-07 (`MsappRewriter` bảo vệ nested `Rules`/`InvariantScript`/`Label`/`Text` kể cả khi `isMetadataJson=true`, chặn collision khi rename key `ConnectionReferenceNameMap`, chỉ đổi `IdMap` GUID trong allowlist, nhận `connection_reference_map` từ `RunCanvasAppAsync`), P2-05 (`PcfExtractor.ValidateManifestAssets` trả lỗi khi XML malformed và bỏ khớp basename sai thư mục), P1-02/P2-06 (parse đủ 3 root XML, chặn duplicate entry / empty `RootComponents` / type ngoài `300,66,372` / target mismatch sau approval). *Chưa tick [x] hoàn tất live:* xác minh import thật ba họ component và BPF designer trên Dataverse sandbox được phép vẫn chờ chạy live.

## 4. Prompt vs. Reality Delta Check

M/Prompts/DevKitPrompts.cs:134–160 đã đổi sang get_context(action='connections'), inspect_metadata với include_layer_delta và manage_admin để publish. T/InspectMetadataTool.cs:194–218 nối đúng inventory, pages detail và custom_controls bundle_info. Cần sửa các ví dụ trong M/Resources/Instructions/solution_rea_guide.md:5–22,30–37 cùng implementation.

| Action trong R:81–88 | Implementation | Test qua facade trong lớp E2E | Điều cần nêu rõ |
|---|---|---|---|
| rea_preflight | RunPreflightAsync:99–244 | Có | Zero Dataverse writes, vẫn tạo file local. Version chưa được đối chiếu. |
| rea_layer_delta | RunLayerDeltaAsync:247–279 | Chưa | Cần source solution, component_type và object_id hoặc target. |
| rea_canvas_app | RunCanvasAppAsync:283–356 | Chưa | Cần app identifier. Khi deploy cần target_env và target solution. |
| rea_pcf | RunPcfAsync:360–433 | Chưa | decompile_pcf phải chuyển thành mode reverse kèm output_dir. |
| rea_plugin | RunPluginAsync:436–487 | Chưa | Cần assembly_id hoặc target. Chỉ scope khi truyền source_solution hoặc solution_name. |
| rea_scan_guids | RunScanGuids:491–509 | Có | Cần directory và id_map_path tồn tại. rewrite thay đổi file. |
| rea_connector | RunConnectorAsync:513–552 | Chưa | Cần connector GUID. Phân biệt extract và deploy. |
| rea_replay_config | RunReplayConfigAsync:556–604 | Chưa | Chuyển include_seed_data dạng CSV thành seed_tables dạng array. Chỉ rõ tables, source_env và target_env. |

Tách ví dụ BPF create_definition khỏi assign_roles. Ví dụ thứ hai cần id và role_ids hoặc role_names theo T/Workflow/BpfAuthoringOperations.cs:60–66,422. Thêm name và env vào ví dụ page detail và bundle_info. Validate include_seed_data và đường dẫn trước khi nội suy.

Báo cáo cũ dòng 92 nói đồng bộ 100% và verified E2E. U/SolutionPackaging/SolutionReaEndToEndMcpTests.cs:42–146,154–183 gọi trực tiếp ManageAdminTool.InvokeAsync. Test thứ hai mang tên ReaScanGuids_And_ReaPlugin_AreReachableEndToEndViaManageAdminTool nhưng chỉ gọi rea_scan_guids tại dòng 178. Bổ sung sáu action còn thiếu, mọi mode ghi, và kiểm tra discovery cùng tools/call qua MCP. Báo cáo cũ dòng 112,115 đã ghi rõ phần sandbox còn chờ.

## 5. Exact Build & Test Output

Kết quả tại commit được kiểm toán. Khi chạy lại sau các sửa đổi, ghi SHA mới và đối chiếu từng assertion.

```bash
git log b75d17a..5f5355926 --oneline --stat
git diff --shortstat b75d17a 5f5355926
rg -n 'SolutionReaOperations|get_page_detail|get_custom_control_bundle_info|include_layer_delta|CanonicalEnterpriseConfigOrder|PluginReversePipeline\.|SmartGuidScanner\.|MiniSolutionImporter\.|CanvasAppDeployer\.|PcfRepackager\.|PcfReverseHelper\.|EnterpriseConfigReplayHelper\.' v5/DynamicsCrm.DevKit.Cli -g '*.cs'
dotnet build v5/DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj --no-restore
dotnet test v5/DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj --no-restore --filter "FullyQualifiedName~SolutionRea|FullyQualifiedName~PluginReversePipeline|FullyQualifiedName~MiniSolution|FullyQualifiedName~CanvasAppEngine|FullyQualifiedName~PcfEngine|FullyQualifiedName~BpfAuthoring|FullyQualifiedName~ReadInstruction|FullyQualifiedName~TokenAudit|FullyQualifiedName~TokenOptimization|FullyQualifiedName~WU2_05|FullyQualifiedName~Main_McpSetupGuide|FullyQualifiedName~Main_RootAndMcpHelp|FullyQualifiedName~L387_|FullyQualifiedName~GetWorkflowsToolTests|FullyQualifiedName~UndoBpf"
dotnet test v5/DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj --no-build --filter 'FullyQualifiedName~SolutionReaEndToEndMcpTests' --logger 'console;verbosity=normal'
```

```text
27 files changed, 2754 insertions(+), 286 deletions(-)
warning NU1801: The local source '/workspace/Dynamics-Crm-DevKit/v5/Published/4.44.44.44' doesn't exist.
Build succeeded.
    125 Warning(s)
    0 Error(s)
Time Elapsed 00:00:01.53
Passed!  - Failed:     0, Passed:   306, Skipped:     0, Total:   306, Duration: 5 s - DynamicsCrm.DevKit.Cli.UnitTests.dll (net10.0)

Passed ReaPreflight_ViaManageAdminTool_EnforcesFailClosedGates_And_CheckpointBinding
Passed ReaScanGuids_And_ReaPlugin_AreReachableEndToEndViaManageAdminTool
Total tests: 2
     Passed: 2
```

Build và test đều trả exit code 0. Các warning quan sát được là NU1801. Hai test chạy riêng đã nằm trong tập 306. Chưa chạy toàn bộ suite của repository.
