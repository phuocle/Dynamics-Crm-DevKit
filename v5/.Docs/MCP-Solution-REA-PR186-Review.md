# PR #186 · Kiểm tra chéo với SDK giả lập

[PR #186](https://github.com/phuocle/Dynamics-Crm-DevKit/pull/186) từ `feat/solution-rea` vào `v5.5`. Bản xem xét là `1cb2024e539935990885142dc4a53e58f88f2f83`, base `423d26e27b1f49ffc46cffb5a5ed22dcb3c2b3cb`.

## Phạm vi và cách đọc

Diff GitHub và local khớp 55 file gồm 33 file CLI, 12 file test và 10 tài liệu. Đã rà các tuyến chính của 9 pha và chạy lại bộ test CLI. Các probe bổ sung tập trung vào những chỗ có thể so sánh hành vi qua hai lời gọi gần giống nhau. Chưa thử trên Dataverse thật. Chỉ có thể kết luận về yêu cầu SDK được tạo và phản hồi của MCP trong các ca này.

**Đủ điều kiện thử sandbox có kiểm soát. Trước khi merge, đề nghị sửa PR186-01 đến PR186-03.** PR186-04 có thể hoãn. Kết quả dưới đây thuộc lần review trên commit nêu trên. Chưa chạy Live Sandbox.

## PR186-01 · Gắn BPF vào solution đích

Ví dụ trong prompt và guide truyền `env` nhưng thiếu `solution_name`. Hai tham số chọn hai đối tượng khác nhau. Khi gọi `manage_logic(resource='bpf', action='create_definition')` với cùng loại dữ liệu đầu vào, cả hai ca đều trả về Draft thành công.

| Tham số cấp ngoài | Create | AddSolutionComponent |
|---|---:|---:|
| Chỉ truyền env đích | 1 | 0 |
| Thêm `solution_name='ContosoUnmanaged'` | 1 | 1 |

**Nghiệm thu.** Cập nhật cả `DevKitPrompts.SolutionRea` và `solution_rea_guide.md`. Truyền tên unmanaged solution đích ở cấp ngoài, giữ `env` đích và tách `assign_roles` thành lời gọi riêng. Kiểm tra `addedToSolution` và `solutionWarning` trước khi báo hoàn tất. Test qua `ManageLogicTool.InvokeAsync` phải kiểm tra đúng một yêu cầu gắn component loại 29 với ID vừa tạo và đúng solution. Giữ khả năng tạo BPF độc lập ngoài REA.

## PR186-02 · Ghi DLL trước khi chạy ilspycmd

Gọi `manage_admin(resource='solution', action='rea_plugin')` bằng assembly giả lập có binary và 0 step. Tên solution dùng để lọc step là solution nguồn. Trong thư mục làm việc trống, ví dụ hiện tại trả Success nhưng có 0 DLL. Thêm `payload.output_dir` thì ghi được 1 DLL. Probe chỉ kiểm tra đầu ra của bước trích xuất.

**Nghiệm thu.** Khi hướng dẫn decompile, thêm `output_dir` vào payload, chẳng hạn `.solution-rea/<src_sol>/09-plugins/<assembly_name>`. Xác nhận file theo `primaryDllFileName` có dữ liệu trước khi chạy `ilspycmd`. Giữ chế độ chỉ đọc metadata nếu không cần file. Test qua `ManageAdminTool.InvokeAsync` so sánh byte của DLL với fixture, kiểm tra cả ca không truyền thư mục.

## PR186-03 · Bảo vệ file mapping khi thay GUID

Tạo một workspace tạm có `config.js` chứa GUID A và một file mapping JSON v2 ánh xạ A → B. Gọi `rea_scan_guids` với `directory` là workspace, `id_map_path` trỏ tới file này, `rewrite=true` và chấp nhận xác nhận.

| File đầu vào | Số file bị sửa | config.js | Mapping sau khi chạy |
|---|---:|---|---|
| `id-map.json` | 1 | B | A → B |
| `mapping.json` | 2 | B | B → B, mất khóa A |

`IsCheckpointMetadataFile` loại trừ một số tên cố định. **Nghiệm thu.** Loại trừ chính đường dẫn vật lý của file đầu vào trong preview và rewrite. Giữ các kiểm tra workspace, symlink, confirmation và các tên checkpoint đã được bảo vệ. Test với cả hai tên trên. Preview chỉ liệt kê `config.js`, rewrite chỉ sửa file này và mapping giữ nguyên từng byte. Sau đó nạp lại mapping và xác minh A vẫn tra được B.

## PR186-04 · Backlog khi bản ghi đích bị xóa thủ công

Sau `rea_preflight`, replay một queue có bộ lọc ID. Chạy lại bình thường giữ đúng một bản ghi. Xóa queue khỏi kho giả lập, giữ checkpoint và replay lại. MCP vẫn báo thành công với `rows=0` và `batches.replay_config.status=done`. Code bỏ qua record khi tìm thấy mapping theo bảng. Khi xử lý mục này, kiểm tra ID đã map ở đích và báo partial nếu thiếu. Tránh tự tạo lại bản ghi người dùng đã xóa.

Quan sát phụ ở scanner với A → A là 1 hit và 0 file bị sửa. Không tính đây là lỗi mất dữ liệu hay điều kiện chặn merge.

## Đối chiếu mã

Đường dẫn dưới `v5/DynamicsCrm.DevKit.Cli/Mcp/`. Các số dòng thuộc HEAD nêu trên.

- Hướng dẫn cho AI ở Resources/Instructions/solution_rea_guide.md dòng 34–35 và Prompts/DevKitPrompts.cs dòng 176–179.
- BPF ở Tools/ManageLogicTool.cs dòng 288–301, Tools/Workflow/BpfAuthoringOperations.cs dòng 145–155, 211–224, 251–270.
- Plugin ở Tools/SolutionPackaging/SolutionReaOperations.cs dòng 695–718 và Tools/Plugin/PluginReversePipeline.cs dòng 394–448.
- Scanner ở Tools/SolutionPackaging/SolutionReaOperations.cs dòng 733–754, 829–872 và Tools/Helper/SmartGuidScanner.cs dòng 225–228, 265–279, 287–305, 321–327.
- Replay ở Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs dòng 441–448 và Tools/SolutionPackaging/SolutionReaOperations.cs dòng 1166–1194.

## Đường gọi đã rà theo 9 pha

Bảng này ghi phạm vi kiểm tra mã và mock, không chứng nhận tương thích tenant. Các file trong Tools có thể nằm ở thư mục con.

| Pha | Đường gọi và điểm kiểm tra | Giới hạn |
|---|---|---|
| 1. Workflow | [InspectAutomationTool.cs:120](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/InspectAutomationTool.cs#L120) → [GetWorkflowsTool.cs:302–339](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/GetWorkflowsTool.cs#L302-L339). [ManageLogicTool.cs:141–167](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageLogicTool.cs#L141-L167) → [ClassicWorkflowOperations.cs:856–870](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Workflow/ClassicWorkflowOperations.cs#L856-L870). | Kiểm tra field trigger, runas, sync log trong detail. Cần thử workflow thật. |
| 2. Layer và GUID | [InspectMetadataTool.cs:194–202](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/InspectMetadataTool.cs#L194-L202) → [GetSolutionComponentsTool.cs:941–970](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/GetSolutionComponentsTool.cs#L941-L970). [SolutionReaOperations.cs:398–424](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L398-L424) → SolutionLayerDeltaHelper. | Cần kiểm tra đầu ra msdyn_componentlayer trên tenant có nhiều layer. |
| 3. ZIP | [MiniSolutionImporter.cs:172–175](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/MiniSolutionImporter.cs#L172-L175), 229–241, 419–452. Phê duyệt, membership đích trước khi xóa temp. | Mock không thực thi trình import của Dataverse. |
| 4. Canvas | [InspectMetadataTool.cs:205](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/InspectMetadataTool.cs#L205), [SolutionReaOperations.cs:498–542](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L498-L542), [CanvasAppDeployer.cs:48–71](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/CanvasApp/CanvasAppDeployer.cs#L48-L71). | Rewriter nhận tham số URL, môi trường và mapping tùy chọn. Cần mở app đã deploy thật. |
| 5. PCF | [InspectMetadataTool.cs:217–219](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/InspectMetadataTool.cs#L217-L219), [PcfExtractor.cs:123–172](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Pcf/PcfExtractor.cs#L123-L172), [PcfRepackager.cs:43–81](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Pcf/PcfRepackager.cs#L43-L81). | Kiểm asset và route import. Cần chạy control sau import. |
| 6. BPF | [ManageLogicTool.cs:288–301](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageLogicTool.cs#L288-L301) → [BpfAuthoringOperations.cs:220–224](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Workflow/BpfAuthoringOperations.cs#L220-L224), 459–551. | Đã đếm request gắn solution. Mock chưa chứng minh có backing table, privilege hay mở Designer được. |
| 7. Plugin và scanner | [PluginReversePipeline.cs:94–128](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Plugin/PluginReversePipeline.cs#L94-L128), 555–556 và [SmartGuidScanner.cs:225–279](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/SmartGuidScanner.cs#L225-L279). | Có lọc bước theo solution. Probe riêng chỉ đo ghi DLL và thay GUID. |
| 8. Connector và replay | [EnterpriseConfigReplayHelper.cs:193–224](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs#L193-L224), 441–448, 573–646, 689–714. | Đối chứng với queue. Cần xác minh OAuth, quan hệ và trạng thái thực trên tenant. |
| 9. Prompt | [DevKitPrompts.cs:124](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Prompts/DevKitPrompts.cs#L124), 167–179, [ReadInstructionTool.cs:96](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/ReadInstructionTool.cs#L96), [InstructionResources.cs:50](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Resources/InstructionResources.cs#L50). [ManageAdminTool.cs:174–190](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageAdminTool.cs#L174-L190) → [SolutionReaOperations.cs:158–168](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/1cb2024e539935990885142dc4a53e58f88f2f83/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L158-L168). | Đủ 8 route. Ví dụ BPF và plugin thiếu tham số để hoàn thành bước kế tiếp. |

## Tiêu chí kết luận

- Cần chỉnh trước merge khi lời gọi được hướng dẫn bỏ sót bước cần thiết hoặc làm thay đổi chính dữ liệu đầu vào dùng để khôi phục.
- Với dữ liệu đích bị xóa thủ công, cần ghi nhận giới hạn và tránh kết luận dựa riêng vào done. Ca này không chặn thử nghiệm sandbox có kiểm soát.
- Không suy ra mọi ca mock pass sẽ hoạt động thật, cũng không quy lỗi môi trường cho PR khi chưa có bằng chứng.

## Kết quả chạy lại

| Lệnh | Pass | Fail | Skip | Thời gian từ dotnet |
|---|---:|---:|---:|---|
| Build | — | 0 lỗi | — | 1 phút 40,53 giây, 125 NU1801 |
| Lọc REA và hồi quy | 333 | 0 | 0 | 16 giây |
| MCP E2E | 17 | 0 | 0 | 15,2169 giây |
| Toàn bộ CLI | 10.648 | 10 | 2 | 3 phút 49 giây |

Bốn lệnh chạy lần lượt trong 501 giây tính cả biên dịch. Các bộ test lồng nhau nên không cộng dồn. 8 ca scaffold thiếu DynamicsCrm.DevKit.Analyzers >= 4.44.44.44 (NU1102) và 2 ca CodeSignerProcessGapCoverageTests dòng 236, 268 đã xuất hiện trong log R5 và R6. Heartbeat ở R6 không lặp lại. Đối chiếu [audit R5](MCP-Solution-REA-Audit-R5.md) và [audit R6](MCP-Solution-REA-Audit-R6.md). Không sửa source, không gọi Dataverse thật.

<details>
<summary>Bốn lệnh chạy trên Linux với .NET SDK 10.0.403</summary>

```bash
dotnet build v5/DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj --no-restore
dotnet test v5/DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj --no-restore --filter "FullyQualifiedName~SolutionRea|FullyQualifiedName~PluginReversePipeline|FullyQualifiedName~MiniSolution|FullyQualifiedName~CanvasAppEngine|FullyQualifiedName~PcfEngine|FullyQualifiedName~BpfAuthoring|FullyQualifiedName~ReadInstruction|FullyQualifiedName~TokenAudit|FullyQualifiedName~TokenOptimization|FullyQualifiedName~WU2_05|FullyQualifiedName~Main_McpSetupGuide|FullyQualifiedName~Main_RootAndMcpHelp|FullyQualifiedName~L387_|FullyQualifiedName~GetWorkflowsToolTests|FullyQualifiedName~UndoBpf"
dotnet test v5/DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj --no-build --filter "FullyQualifiedName~SolutionReaEndToEndMcpTests" --logger "console;verbosity=normal"
COLUMNS=120 LINES=40 dotnet test v5/DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj --no-build
```

</details>
