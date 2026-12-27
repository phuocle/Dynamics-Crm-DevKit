# Solution REA · Kiểm toán độc lập vòng 5

**HOLD — NEEDS ROUND 5 FIXES** · 4 P0, 4 P1, 1 P2 · **PENDING LIVE SANDBOX**

Chưa nên cho phép ghi trên sandbox hoặc đánh dấu PR sẵn sàng merge vào `v5.5`. Qua MCP facade với SDK giả lập, cùng một record đã được tạo hai lần sau lỗi checkpoint kép. Ở một lần thử khác, hệ thống báo `done` dù chưa kích hoạt được SLA. Cả hai lỗi đều lọt qua bộ hồi quy 331 test.

## Ưu tiên thực tế cho maintainer

Các nhãn P0/P1/P2 bên dưới giữ nguyên phân loại của vòng 5 để truy vết. Khi quyết định có chặn bước tiếp theo hay không, cần cân nhắc cả khả năng xảy ra và hậu quả.

- **Ưu tiên sửa trước replay thật** R5-02 và đường khôi phục R5-01/R5-04. Lỗi kích hoạt rồi retry là tình huống vận hành bình thường. Lỗi kép được mô phỏng có chủ đích, nhưng cả hai file cùng phụ thuộc một ổ đĩa. Chưa có số liệu về tần suất.
- **Kiểm tra đầu vào với chi phí thấp** R5-03 và R5-07. Probe dùng file sai cấu trúc được tạo thủ công. Chưa thấy writer hiện tại tự sinh các file này. Không suy ra có đường vượt quyền từ xa.
- **Xác minh theo workflow** R5-05, R5-06 và R5-08. Chỉ yêu cầu cơ chế đồng bộ nhiều tiến trình nếu có khả năng chia sẻ checkpoint. Trước khi đổi logic import hoặc lookup, hãy tái hiện bằng fixture thực tế hoặc metadata đúng relationship. Chưa đủ bằng chứng để coi mỗi giả thuyết là một blocker độc lập.
- **Test** R5-09 ưu tiên assertion có thể bắt được lỗi đã tái hiện. Tránh thêm tổ hợp không thay đổi hành vi.

## 1. Phạm vi

- Nhánh `feat/solution-rea`, [diff ba0832ad8…5f6ce31ae](https://github.com/phuocle/Dynamics-Crm-DevKit/compare/ba0832ad8...5f6ce31ae). Tám commit thay đổi 10 file, thêm 2.597 và xóa 532 dòng.
- HEAD khi kiểm toán khớp `git ls-remote origin refs/heads/feat/solution-rea`. Các liên kết mã ghim vào `5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde`.
- [Audit R3](MCP-Solution-REA-Audit-R3.html) và [audit R4](MCP-Solution-REA-Audit-R4.md) có diff rỗng trong phạm vi trên. Đối chiếu [báo cáo remediation R4](MCP-Solution-REA-R4-Remediation.md) với source, test và DLL. Kiểm tra diff và mẫu chuỗi nhạy cảm không phát hiện credential hoặc thay đổi ngoài phạm vi REA.
- Các chương trình kiểm chứng chạy ngoài repository. Dùng DLL CLI và `FakeSdkClient` trong tiến trình, không kết nối Dataverse thật. Kết quả này chưa xác nhận MCP transport, metadata của tenant hoặc khả năng import trên sandbox.

## 2. Xác minh 10 bản vá vòng 4

**4 VERIFIED CLOSED (mock) · 5 PARTIALLY FIXED · 1 STILL OPEN**

| ID | Trạng thái | Bằng chứng và giới hạn |
|---|---|---|
| R4-01 | PARTIALLY FIXED | [GuidPreservationHelper.cs:55-101](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/GuidPreservationHelper.cs#L55-L101), [GuidPreservationHelper.cs:130-203](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/GuidPreservationHelper.cs#L130-L203), [GuidPreservationHelper.cs:226-350](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/GuidPreservationHelper.cs#L226-L350) và [SmartGuidScanner.cs:287-305](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/SmartGuidScanner.cs#L287-L305). Hai thứ tự ghi giữ đúng mapping, generic lookup không chọn nhầm. Còn R5-07. |
| R4-02 | VERIFIED CLOSED (mock) | [SolutionReaOperations.cs:975-996](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L975-L996) và [SolutionReaOperations.cs:1074-1086](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1074-L1086). [SolutionReaEndToEndMcpTests.cs:1643-1706](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L1643-L1706) thử thiếu handler, decline, cancel, accept với bypass bật và tắt. [SolutionReaEndToEndMcpTests.cs:2367-2389](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L2367-L2389) kiểm GUID sai và null. |
| R4-03 | PARTIALLY FIXED | [SolutionReaOperations.cs:491](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L491), [SolutionReaOperations.cs:602](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L602), [SolutionReaOperations.cs:920](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L920), [SolutionReaOperations.cs:1067](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1067) đều gọi guard. [SolutionReaOperations.cs:1191-1330](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1191-L1330) kiểm org, host, dry-run, managed, ID/version và target. [SolutionReaEndToEndMcpTests.cs:1598-1636](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L1598-L1636) thử tạo target sau preflight và reuse bị cấm. Còn R5-03. |
| R4-04 | STILL OPEN | [SolutionReaOperations.cs:1112-1179](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1112-L1179) lưu map trước progress. [SolutionReaEndToEndMcpTests.cs:1889-1919](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L1889-L1919) và [SolutionReaEndToEndMcpTests.cs:1969-2005](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L1969-L2005) chưa kết hợp lỗi kép với GUID sinh mới. Xem R5-01, R5-02, R5-04 đến R5-06. |
| R4-05 | PARTIALLY FIXED | [EnterpriseConfigReplayHelper.cs:73-98](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs#L73-L98) và [EnterpriseConfigReplayHelper.cs:329-365](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs#L329-L365) chặn ba loại parent thiếu mapping. [SolutionReaPhase8And9Tests.cs:641-781](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaPhase8And9Tests.cs#L641-L781) kiểm remap, collision và lookup ngoài. Xem R5-08. |
| R4-06 | VERIFIED CLOSED (mock) | [SmartGuidScanner.cs:56-194](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/SmartGuidScanner.cs#L56-L194) và [SmartGuidScanner.cs:234-278](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/SmartGuidScanner.cs#L234-L278) kiểm đường dẫn vật lý, fail khi resolve lỗi, kiểm lại trước ghi. [SolutionReaOperations.cs:757-829](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L757-L829) kiểm trước xác nhận. [SolutionReaEndToEndMcpTests.cs:2039-2105](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L2039-L2105) thử nhiều tầng qua facade, link hỏng và vòng lặp qua helper. Junction Windows cần thử riêng. |
| R4-07 | VERIFIED CLOSED (mock) | [SolutionReaOperations.cs:1003-1028](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1003-L1028) và [SolutionReaOperations.cs:1581-1645](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1581-L1645) kiểm mảng nghiêm ngặt. [SolutionReaEndToEndMcpTests.cs:2149-2168](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L2149-L2168) kiểm 10 payload lỗi, [SolutionReaEndToEndMcpTests.cs:1416-1434](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L1416-L1434) kiểm seed-only. [ManageAdminTool.cs:174-190](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageAdminTool.cs#L174-L190) chặn alias trùng. Không đổi `McpPayload.cs`. |
| R4-08 | VERIFIED CLOSED (mock) | [EnterpriseConfigReplayHelper.cs:258-287](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs#L258-L287), [EnterpriseConfigReplayHelper.cs:308-323](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs#L308-L323), [EnterpriseConfigReplayHelper.cs:708-716](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs#L708-L716) và [GuidPreservationHelper.cs:500-508](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/GuidPreservationHelper.cs#L500-L508) yêu cầu metadata, chỉ nhận mã NotFound đã xác định. [SolutionReaPhase8And9Tests.cs:786-910](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaPhase8And9Tests.cs#L786-L910) dùng metadata giả lập và kiểm lỗi SDK. |
| R4-09 | PARTIALLY FIXED | [SolutionReaOperations.cs:463-484](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L463-L484), [SolutionReaOperations.cs:738-757](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L738-L757) và [SolutionReaOperations.cs:1039-1064](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1039-L1064) parse file hiện hữu trước resolve. [SolutionReaEndToEndMcpTests.cs:2172-2203](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L2172-L2203) kiểm JSON hỏng, rỗng và sai version. Replay còn coi map bị mất như lần chạy mới. |
| R4-10 | PARTIALLY FIXED | [SolutionReaEndToEndMcpTests.cs:2212-2239](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L2212-L2239) có sáu counter, [SolutionReaEndToEndMcpTests.cs:2342-2389](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L2342-L2389) kiểm lý do và 0 mutation. [SolutionReaEndToEndMcpTests.cs:492-565](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L492-L565) và [SolutionReaEndToEndMcpTests.cs:1648-1706](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L1648-L1706) còn kiểm một phần hoặc gộp counter. |

## 3. Phát hiện và tiêu chí nghiệm thu

### R5-01 · P0 · Tạo trùng sau lỗi lưu kép

**Đã tái hiện qua facade.** [SolutionReaOperations.cs:1031-1060](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1031-L1060) chỉ chặn retry nếu đọc được `recovery_required`. [SolutionReaOperations.cs:1112-1149](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1112-L1149) cố ghi marker sau khi Create và lưu map thất bại. [SolutionReaOperations.cs:1395-1415](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1395-L1415) xem progress không tồn tại như chưa có trạng thái.

Dùng fixture tương đương [SolutionReaEndToEndMcpTests.cs:1715-1813](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L1715-L1813). Với checkpoint hợp lệ, gọi `manage_admin` resource `solution`, action `rea_replay_config`, một `connector` có GUID do mock target sinh, `record_ids` chỉ chứa ID nguồn đó. Cho cả hai đường dẫn `id-map.json` và `progress.json` trỏ tới thư mục cùng tên để mô phỏng không thể ghi file. Sau lần đầu, chuyển hai thư mục sang tên khác và gọi lại cùng payload. Số Create là lũy kế.

```text
double failure: error=True creates=1 callbacks=0 markerOnDisk=False recoveryResponse=True
retry after paths fixed: error= creates=2 callbacks=0 markerOnDisk=True recoveryResponse=False
retry with valid map: error= creates=2 callbacks=0 markerOnDisk=True recoveryResponse=False
```

Trong output, `error=` trống nghĩa là `IsError` nullable không mang giá trị true. Probe dùng bộ lọc ID rõ ràng nên không cần xác nhận toàn bảng.

**Nghiệm thu.** Ghi bền vững ý định thao tác trước mutation có thể sinh GUID. Không thể lưu ý định thì 0 Create. Nếu target đã ghi nhưng chưa xác minh kết quả, chặn retry đến khi đối soát. Thử cả lỗi trước Create, sau Create, mất cả hai file và khởi động lại tiến trình. Tổng Create cho một record không vượt quá một.

### R5-02 · P0 · SLA chưa kích hoạt nhưng retry báo hoàn tất

**Đã tái hiện qua facade.** [EnterpriseConfigReplayHelper.cs:439-442](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs#L439-L442) bỏ qua parent đã có mapping. [EnterpriseConfigReplayHelper.cs:455-468](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs#L455-L468) ghi mapping sau Create, còn [EnterpriseConfigReplayHelper.cs:540-568](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs#L540-L568) và [EnterpriseConfigReplayHelper.cs:603-611](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs#L603-L611) chỉ kích hoạt parent mới tạo trong lượt hiện tại. [EnterpriseConfigReplayHelper.cs:646-678](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs#L646-L678) ghi nhận lỗi activation. [SolutionReaOperations.cs:1152-1179](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1152-L1179) có thể kết thúc batch sau khi retry bỏ qua parent.

Cho Create SLA thành công, `SetStateRequest` lần đầu ném ngoại lệ, lần tiếp theo sẽ thành công nếu được gọi. Gọi lại cùng payload và cùng checkpoint.

| Lượt | Create lũy kế | SetState lũy kế | Progress |
|---|---:|---:|---|
| Đầu | 1 | 1 | `partial` |
| Retry | 1 | 1 | `done` |

**Nghiệm thu.** Lưu trạng thái activation theo parent có provenance, khôi phục sau restart, kiểm tra trạng thái thực trên target rồi chỉ chạy phần còn thiếu. Với mock trên, kỳ vọng 1 Create, 2 SetState, chỉ ghi done sau thành công. Không kích hoạt parent còn child lỗi hoặc collision.

### R5-03 · P0 · Manifest thiếu hoặc sai kiểu vẫn cho phép reuse

**Đã tái hiện qua facade.** [SolutionReaOperations.cs:1255-1266](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1255-L1266) dùng phép so sánh với `JsonValueKind.True`. Thiếu `targetExistedAtPreflight` hoặc giá trị là chuỗi đều cho kết quả false. Giữ nguyên identity và `allowReuseUnmanaged=false`. Giá trị boolean true chặn ghi, nhưng chuỗi `"true"` cho phép Create.

```text
reuse denied: error=True creates=0
reuse flag string: error= creates=1
```

**Nghiệm thu.** Bắt buộc hai cờ boolean thực, từ chối thiếu, null, sai kiểu và key trùng. Yêu cầu preflight lại hoặc migration an toàn cho checkpoint cũ. Kiểm cả bốn route với handler accept và 0 writes khi manifest sai. Giữ luồng target chưa tồn tại → preflight → tạo unmanaged target → deploy.

### R5-04 · P0 · Checkpoint sai cấu trúc hoặc mất mapping bị coi là mới

**Đã tái hiện bằng DLL và facade.** [SolutionReaOperations.cs:1395-1415](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1395-L1415) không bắt buộc schema của `batches` và `status`. [SolutionReaOperations.cs:1435-1458](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1435-L1458) có thể thay thế cấu trúc sai khi ghi. [SolutionReaOperations.cs:1039-1060](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1039-L1060) tạo store mới khi không thấy file. Kết quả trực tiếp của `TryInspectProgressBatch` như sau.

```text
{ inspect=False status=
{"batches":[]} inspect=True status=
{"batches":{"replay_config":{"status":123}}} inspect=True status=
{"batches":{"replay_config":{"status":"recovery_required"}}} inspect=True status=recovery_required
```

Trong probe nối tiếp R5-03, bỏ cờ reuse, di chuyển IdMap cũ và dùng `batches: []` dẫn tới Create thứ hai và progress `done`. Thay map bằng `{"schemaVersion":2,"entries":[]}` rồi replay cùng ID dẫn tới Create thứ ba. Đây là chuỗi thử kết hợp, không quy mọi tác động riêng cho lỗi kiểu dữ liệu.

**Nghiệm thu.** Kiểm tra schema, trạng thái hợp lệ, phạm vi batch và liên kết giữa manifest, progress, IdMap. Phân biệt checkpoint mới, batch thực sự không tạo mapping và map bị mất sau remap. Trạng thái mâu thuẫn phải dừng để đối soát. Mini-solution cũng phải kiểm progress trước ghi.

### R5-05 · P1 · Hai invocation có thể ghi đè checkpoint

**Phân tích tĩnh, chưa tái hiện đồng thời.** [SolutionReaOperations.cs:1031-1060](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1031-L1060), [SolutionReaOperations.cs:1090-1117](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1090-L1117), [SolutionReaOperations.cs:1424-1481](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1424-L1481) và [GuidPreservationHelper.cs:236-254](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/GuidPreservationHelper.cs#L236-L254) thay từng file bằng rename. Chưa thấy cơ chế bảo vệ toàn bộ chuỗi đọc, mutation và persist khi hai invocation dùng chung checkpoint.

**Nghiệm thu.** Kiểm soát quyền ghi theo checkpoint và revision, kể cả khác tiến trình. Dùng test đồng thời có điểm đồng bộ xác định. Không mất mapping, không Create trùng, không để tiến trình cũ ghi đè revision mới. Kiểm tra cancellation và crash.

### R5-06 · P1 · Mini-solution có thể import lại sau lỗi progress

**Phân tích tĩnh.** Canvas [SolutionReaOperations.cs:536-546](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L536-L546), PCF [SolutionReaOperations.cs:644-653](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L644-L653) và connector [SolutionReaOperations.cs:932-941](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L932-L941) deploy trước khi ghi progress. Khi persist thất bại, code trả `Partial` nhưng chưa thấy đối soát job và membership trước lần import tiếp theo.

**Nghiệm thu.** Lưu ý định deploy, identity artifact, job ID và target membership có thể kiểm chứng. Giả lập import thành công rồi mất progress. Retry sau restart phải xác minh kết quả cũ hoặc dừng chờ khôi phục. Assert không import hoặc cleanup trùng, không xóa temp khi membership chưa đủ.

### R5-07 · P1 · Duplicate JSON property làm mất mapping

**Đã tái hiện bằng DLL.** [GuidPreservationHelper.cs:285-325](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/GuidPreservationHelper.cs#L285-L325) và [GuidPreservationHelper.cs:353-360](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/GuidPreservationHelper.cs#L353-L360) dùng `TryGetProperty`. Hai entry mâu thuẫn trong cùng mảng bị reject, nhưng hai property `entries` trên cùng object, với property cuối là mảng rỗng, được chấp nhận. Kết quả probe với GUID hợp lệ như sau.

```text
queue True correct=True
sla True correct=True
ambiguous=True generic=False unchanged=True count=0 entries=2
sla True correct=True
queue True correct=True
ambiguous=True generic=False unchanged=True count=0 entries=2
legacy accepted queue=True
corrupt rejected JsonReaderException
empty rejected InvalidDataException
unknown rejected InvalidDataException
conflict rejected InvalidDataException
duplicate entries key accepted queue=False
```

**Nghiệm thu.** Reject property trùng trước khi đọc giá trị tại root và từng entry, kể cả legacy. Kiểm cả manifest và progress. Giữ round-trip hai thứ tự, đọc được v1, không thay GUID mơ hồ. Dùng JSON text gốc để test duplicate keys.

### R5-08 · P1 · Chưa phân loại đủ dependency nội bộ

**Probe tại helper, chưa xác minh metadata tenant.** [EnterpriseConfigReplayHelper.cs:73-98](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs#L73-L98) và [EnterpriseConfigReplayHelper.cs:329-365](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/EnterpriseConfigReplayHelper.cs#L329-L365) chặn `sla`, `routingrule`, `convertrule` thiếu mapping. Trong probe `PrepareTargetRecord` với lookup giả lập, `queue`, `businessunit`, `transactioncurrency` và `systemuser` giữ GUID nguồn. Không kết luận mọi queue đều phải remap.

**Nghiệm thu.** Xác định dependency theo relationship thực và phạm vi replay. Với queue hoặc template được quản lý trong batch, yêu cầu provenance hoặc xác minh identity target. Không chặn oan external reference đã xác minh. Test child-only, cross-batch, collision và remap.

### R5-09 · P2 · Assertion chưa bao phủ từng mutation

[SolutionReaEndToEndMcpTests.cs:2212-2239](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L2212-L2239) có `SdkMutationCounters`. [SolutionReaEndToEndMcpTests.cs:492-565](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L492-L565) và [SolutionReaEndToEndMcpTests.cs:1648-1706](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L1648-L1706) còn kiểm một phần hoặc tổng gộp. [SolutionReaEndToEndMcpTests.cs:2342-2348](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L2342-L2348) kiểm same host ở preflight, chưa chứng minh guard tương ứng trên từng route ghi.

**Nghiệm thu.** Mỗi ca âm kiểm riêng Create, Update, Delete, SetState, ImportSolution, AddSolutionComponent, số callback, lý do lỗi và tác động filesystem. Dùng handler accept khi kiểm guard khác confirmation. Bổ sung các tình huống đã tái hiện ở trên.

## 4. Prompt và hợp đồng MCP

[ManageAdminTool.cs:174-190](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageAdminTool.cs#L174-L190) và [SolutionReaOperations.cs:158-168](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L158-L168) định tuyến đủ 8 action. [DevKitPrompts.cs:167-179](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Prompts/DevKitPrompts.cs#L167-L179) và [solution_rea_guide.md:16-37](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Resources/Instructions/solution_rea_guide.md#L16-L37) mô tả checkpoint, seed-only và recovery. Full replay dùng `bypassWhenUnsupported: false` tại [SolutionReaOperations.cs:1076-1078](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/SolutionReaOperations.cs#L1076-L1078). Tuy nhiên [solution_rea_guide.md:22](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Resources/Instructions/solution_rea_guide.md#L22) nói mọi route ghi đều không bypass trong khi [MiniSolutionImporter.cs:239-241](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli/Mcp/Tools/SolutionPackaging/MiniSolutionImporter.cs#L239-L241) vẫn truyền policy chung và [SolutionReaEndToEndMcpTests.cs:562-565](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/SolutionPackaging/SolutionReaEndToEndMcpTests.cs#L562-L565) kiểm import thành công khi bypass.

Cần mô tả đúng từng policy và quy trình khôi phục. Chỉ hướng dẫn bỏ qua batch khi trạng thái đã được đối soát, bao gồm activation và membership.

## 5. Kết quả độc lập tại commit đã kiểm toán

| Lệnh | Passed | Failed | Skipped | Total | Thời gian | Warning |
|---|---:|---:|---:|---:|---|---:|
| CLI build | — | 0 lỗi | — | — | 48,99 s | 125 |
| Regression | 331 | 0 | 0 | 331 | 6 s | 125 |
| MCP E2E | 16 | 0 | 0 | 16 | 3,7331 s | 0 |
| Full CLI | 10.644 | 12 | 2 | 10.658 | 2 phút 16 s | 0 |

Warning `NU1801` do thiếu local source `v5/Published/4.44.44.44`. E2E đã nằm trong regression.

```bash
dotnet build v5/DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj --no-restore
dotnet test v5/DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj --no-restore --filter "FullyQualifiedName~SolutionRea|FullyQualifiedName~PluginReversePipeline|FullyQualifiedName~MiniSolution|FullyQualifiedName~CanvasAppEngine|FullyQualifiedName~PcfEngine|FullyQualifiedName~BpfAuthoring|FullyQualifiedName~ReadInstruction|FullyQualifiedName~TokenAudit|FullyQualifiedName~TokenOptimization|FullyQualifiedName~WU2_05|FullyQualifiedName~Main_McpSetupGuide|FullyQualifiedName~Main_RootAndMcpHelp|FullyQualifiedName~L387_|FullyQualifiedName~GetWorkflowsToolTests|FullyQualifiedName~UndoBpf"
dotnet test v5/DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj --no-build --filter "FullyQualifiedName~SolutionReaEndToEndMcpTests" --logger "console;verbosity=normal"
COLUMNS=120 LINES=40 dotnet test v5/DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj --no-build
```

**Đối chứng.** Trên bản sao `ba0832a`, nhóm 14 test chạy lại có 4 pass và 10 fail trong 25,3087 s. Tám lỗi scaffold cùng NU1102 do thiếu `DynamicsCrm.DevKit.Analyzers >= 4.44.44.44` và hai lỗi CodeSigner tại [CodeSignerProcessGapCoverageTests.cs:236](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/CodeSignerProcessGapCoverageTests.cs#L236) và [CodeSignerProcessGapCoverageTests.cs:268](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/CodeSignerProcessGapCoverageTests.cs#L268) tái hiện trên baseline.

Hai lỗi [ManageChartFakeXrmEasyFullCoverageTests.cs:486](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageChart/ManageChartFakeXrmEasyFullCoverageTests.cs#L486) và [NewItemArgsGateTests.cs:200](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/5f6ce31aef96b92a50cf6aeecba70eeebbd9fbde/v5/DynamicsCrm.DevKit.Cli.UnitTests/Cli/Commands/NewItemArgsGateTests.cs#L200) qua khi chạy riêng ở cả HEAD và baseline. Trên HEAD, 2/2 pass trong 4,8521 s. Chưa xác định nguyên nhân hai lỗi không ổn định này. Chưa có bằng chứng quy 12 lỗi full suite cho REA. Các lỗi runtime trong báo cáo vẫn chặn PR.

## 6. Điều kiện kiểm toán lại

1. Đóng các mục P0 trước, thử restart giữa các bước persist. Tiếp tục P1, P2 và đồng bộ prompt, guide.
2. Giữ nguyên audit này. Ghi kết quả sửa từng mục, test, commit và giới hạn còn lại trong `MCP-Solution-REA-R5-Remediation.md`.
3. Chạy lại bốn lệnh, báo cáo riêng lỗi baseline, lỗi chưa phân loại và regression mới. Không dùng kết quả chạy lọc thay thế full suite.
4. Khi được phê duyệt riêng, thử sandbox hai org với replay giới hạn, recovery, ba họ mini-solution và BPF. Chưa thực hiện bước live ở vòng 5.
