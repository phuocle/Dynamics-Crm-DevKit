# Solution Diff App MVP

Kế hoạch triển khai cho thành phần **CLI MCP (.NET 10)**. MVP cung cấp panel chỉ đọc để review solution giữa hai môi trường Dataverse. Chạy kiểm thử UI trên **VS Code Copilot**, sau đó **Codex desktop**. Các bước build, install và kiểm thử dưới đây dành cho lượt triển khai.

## Quyết định thiết kế

| Hạng mục | Quyết định |
| --- | --- |
| Entry point | Thêm một tool đọc `show_solution_diff`. Host liên kết panel với descriptor của tool, nên khai báo UI trên riêng tool mới. Catalog dự kiến từ 14 lên 15 tool. |
| Engine | Dùng lại `CrossEnvDiffTool.InspectAsync` với `scope="solution"`. Giữ route `inspect_metadata(resource="env_diff")` và toàn bộ hợp đồng hiện có. |
| Input tool mới | `name` và `compare_env` bắt buộc. `env` tùy chọn và dùng startup group nếu bỏ trống. `include_active_layers` tùy chọn và mặc định `false`. |
| Output | Trả nguyên `CallToolResult` của engine, gồm text, `structuredContent`, lỗi, hint và đường dẫn offload hiện có. |
| UI resource | Một HTML nhúng trong CLI tại `ui://devkit/solution-diff.html`, MIME `text/html;profile=mcp-app`. Host đưa kết quả tool vào panel. Search và filter chạy trên dữ liệu đã nhận. |
| Phạm vi diff | Membership theo component type và object ID, version, managed status và Active Layer phát hiện được nếu yêu cầu. Diff nội dung component, snapshot, refresh và paging từ server thuộc các lượt sau. |

Khi có **hơn 200 component khác biệt**, engine đưa tối đa **50 dòng mỗi bên** vào JSON inline, giữ tổng thật và lưu kết quả đầy đủ vào file local. Active Layer là kiểm tra tùy chọn trên tối đa 100 component đích và có thể dừng sớm nếu gặp lỗi. Giữ các giới hạn và cảnh báo này khi trình bày.

## 1. Chốt baseline trước khi sửa

- [ ] Đọc `AGENTS.md`, [InspectMetadataTool](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/InspectMetadataTool.cs), [CrossEnvDiffTool](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/Metadata/CrossEnvDiffTool.cs) và [test hiện có](../../DynamicsCrm.DevKit.Cli.UnitTests.Slow/Cli/Boost/B/CrossEnvDiffToolBoostTests.cs). Kiểm tra working tree và giữ mọi thay đổi ngoài phạm vi.
- [ ] Dùng fake resolver và dữ liệu tổng hợp từ test để lấy baseline text, `structuredContent` và `isError` cho một kết quả thành công, một lỗi và một kết quả bị rút gọn. Tìm các test khẳng định 14 tool và 4 XML schema resource.

Baseline cho lời gọi `inspect_metadata`:

~~~json
{
  "resource": "env_diff",
  "name": "ContosoCore",
  "env": "dev",
  "options": {
    "scope": "solution",
    "compare_env": "uat",
    "include_active_layers": false
  }
}
~~~

## 2. Thêm tool đọc và tái sử dụng engine

- [ ] Thêm `SolutionDiffAppTool.cs` dưới `DynamicsCrm.DevKit.Cli/Mcp/Tools/` với namespace tool hiện có. Đánh dấu lớp bằng `McpServerToolType`. Khai báo `ReadOnly=true`, `Idempotent=true`, `Destructive=false` và bật structured content theo cách `InspectMetadataTool` đang dùng. Giữ `CancellationToken` ngoài input schema.
- [ ] Inject `IMcpConnectionResolver`. Chuyển `compare_env`, `include_active_layers` và `scope="solution"` thành `McpPayload` rồi trả trực tiếp kết quả `CrossEnvDiffTool.InspectAsync(connections, env, name, options, cancellationToken)`. Để engine sở hữu việc resolve hai môi trường, kiểm tra cùng kết nối, progress, thông điệp lỗi và offload.
- [ ] Mô tả tool mới là cách mở panel review solution. Giữ nguyên tên, input, output và routing của `inspect_metadata` và các tool hiện có.

Ví dụ input cho `show_solution_diff`:

~~~json
{
  "name": "ContosoCore",
  "env": "dev",
  "compare_env": "uat",
  "include_active_layers": false
}
~~~

## 3. Đăng ký panel theo MCP Apps

- [ ] Gắn `_meta.ui.resourceUri` vào descriptor của `show_solution_diff` bằng API metadata của MCP C# SDK đang dùng, chẳng hạn `McpMetaAttribute.JsonValue`. Xác minh trên wire rằng `ui` là object và `resourceUri` khớp URI resource sau bước `ConfigureToolCatalog`.
- [ ] Thêm resource provider trong `Mcp/Resources/` và nhúng HTML dưới `Mcp/Resources/Apps/` qua `EmbeddedResource` trong CLI project. Thêm ánh xạ tool/resource vào `ToolResourceMap` bằng `nameof(SolutionDiffAppTool)`. Kiểm tra `resources/read` trả đúng MIME và HTML từ binary. Host có thể đọc HTML tĩnh trước khi tool chạy và trước khi kết nối Dataverse.
- [ ] Giữ `tools/call` là text/JSON của engine. Dùng HTML, CSS và JavaScript tự chứa để host render trong sandbox. Dùng [MCP Apps specification](https://github.com/modelcontextprotocol/ext-apps/blob/main/specification/2026-01-26/apps.mdx) làm chuẩn cho handshake và payload.

## 4. Dựng panel từ structured content

- [ ] Đăng ký listener trước khi gửi `ui/initialize`. Sau response, gửi `ui/notifications/initialized` và nhận `ui/notifications/tool-result`. Đối chiếu request ID, kiểm tra nguồn thông báo và hình dạng dữ liệu, rồi xử lý teardown theo spec. Dùng `structuredContent` để render và thông điệp lỗi của tool khi `isError=true`.
- [ ] Hiện tên solution, chiều source → compare, version, trạng thái managed và số component mỗi bên. Tách danh sách chỉ có ở nguồn và chỉ có ở đích. Hỗ trợ tìm theo ID hoặc lọc theo component type bằng dữ liệu đã tải. Giữ các nút và bộ lọc dùng được bằng bàn phím.
- [ ] Phân biệt thiếu solution ở một bên, engine trả lỗi và hai danh sách rỗng. Trạng thái rỗng chỉ xác nhận membership trong phạm vi so sánh. Hiện Active Layer đã phát hiện và cảnh báo của engine. Danh sách layer rỗng có thể đi cùng một lần kiểm tra chưa thực hiện hoặc chưa đầy đủ.
- [ ] Khi `truncated=true`, hiện số dòng đang xem và tổng mỗi bên, ví dụ “50 / 230 component ở nguồn”. Hiện `filePath` như text để người dùng mở báo cáo đầy đủ qua workspace. Dùng `textContent` hoặc binding tương đương cho mọi giá trị từ Dataverse.
- [ ] Giữ mọi tương tác MVP ở client. Tìm và lọc không phát `tools/call`, đọc file, gọi mạng hoặc ghi Dataverse. Việc engine tạo file báo cáo local tiếp tục theo ngưỡng hiện có.

## 5. Kiểm tra wire, hồi quy và binary cài đặt

- [ ] Dùng fake resolver gọi tool mới và route cũ trên cùng fixture. Đối chiếu text, JSON, lỗi và offload. So sánh thư mục và hậu tố của đường dẫn offload vì tên file có GUID riêng. Bao phủ alias hoặc startup env, hai alias cùng kết nối, thiếu tên solution và lỗi quyền đọc.
- [ ] Mở rộng test catalog và resource. Dùng test in-process cho metadata và tài nguyên, suite Slow cho subprocess/stdio. Xác minh `initialize → tools/list → resources/read → tools/call`. Kết quả cần có 15 tool với đủ 14 tên cũ, UI metadata chỉ trên tool mới, bốn XML schema resource cũ vẫn đọc được và HTML nhúng đọc được trước khi kết nối Dataverse. Xác nhận text/JSON dùng được với MCP client không render UI.
- [ ] Chạy build CLI và test tập trung. Bổ sung class vào filter nếu sửa test catalog hoặc resource ngoài các lớp dưới đây.

~~~powershell
dotnet build DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj
dotnet test DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj --filter 'FullyQualifiedName~SolutionDiff|FullyQualifiedName~McpServerHostCoverageTests|FullyQualifiedName~SchemaResourcesTests'
dotnet test DynamicsCrm.DevKit.Cli.UnitTests.Slow/DynamicsCrm.DevKit.Cli.UnitTests.Slow.csproj --filter 'FullyQualifiedName~SolutionDiff|FullyQualifiedName~CrossEnvDiffToolBoostTests|FullyQualifiedName~McpInputSchemaEnricherTests|FullyQualifiedName~McpLazyStartupAndPromptDiscoveryTests|FullyQualifiedName~McpMultiConnectionTests'
~~~

- [ ] Vì phần triển khai nằm dưới `Cli/Mcp/**`, đọc và làm theo [devkit-skill-build-release-cli](../../.agents/skills/devkit-skill-build-release-cli/SKILL.md) để build và cài CLI Release. Bỏ qua live MCP theo `AGENTS.md`. Chạy `devkit mcp --tools` trên binary cài đặt. Kiểm tra version nguồn `4.56.78.90` và placeholder `xxxx.yy.zz HH.mm.ss` trong `Const.cs` sau build.
- [ ] Cập nhật mô tả catalog và cách gọi trong [CLI MCP wiki](../../DynamicsCrm.DevKit.Wiki/cli/cli-mcp.md) và [MCP Tools](../../DynamicsCrm.DevKit.Wiki/MCP-Tools.md). Rà diff thực tế trước khi thử client.

## 6. Test VS Code Copilot rồi Codex desktop

Dùng cùng artifact CLI Release và cùng fixture trên hai host. Để test UI offline, tạo stdio fixture trong thư mục tạm. Lấy descriptor và HTML thật của artifact qua `tools/list` và `resources/read`, rồi trả về các kết quả tổng hợp cùng contract. Test engine qua fake resolver ở bước 5. Ghi rõ chế độ kiểm thử trong báo cáo. Việc gọi Dataverse thật cần yêu cầu live MCP theo `AGENTS.md`.

1. **VS Code Copilot** — Mở workspace test với MCP stdio local. Bật hiển thị MCP Apps nếu cấu hình phiên bản yêu cầu. Trong chat mới của editor, yêu cầu gọi `show_solution_diff` cho `ContosoCore` từ `dev` sang `uat`. Xác nhận panel hiện inline và lọc được dữ liệu.
2. **Codex desktop** — Dùng cùng fixture, cấu hình stdio cho workspace test và mở phiên desktop mới. Lặp lại chính xác các case bên dưới. Kiểm tra ảnh panel thực tế, bên cạnh log host đọc resource và nhận tool result.
3. **Fallback** — Từ một MCP client chỉ dùng text/JSON, gọi tool mới và route `inspect_metadata(resource="env_diff")`. Xác nhận cả hai kết quả dùng được. Gọi thêm một route metadata thường và kiểm tra tool chuyên biệt là điểm mở panel duy nhất.

| Case trên cả hai host | Kết quả cần thấy |
| --- | --- |
| Có chênh lệch ở cả hai bên | Tên môi trường đúng chiều, version, counts và hai danh sách khớp JSON. |
| Lọc theo type hoặc ID | Bảng cập nhật ngay. Log fixture giữ nguyên số lần `tools/call` sau khi mở panel. |
| Thiếu solution ở đích | Hiện trạng thái thiếu solution riêng cho đích, đồng thời giữ các dòng chỉ có ở nguồn. |
| Kết quả rỗng và lỗi | Có trạng thái và nội dung phù hợp thay cho iframe trắng. |
| Kết quả lớn và cảnh báo Active Layer | Số dòng đang thấy khác tổng khi bị rút gọn. Cảnh báo và `filePath` còn đầy đủ. |
| Theme sáng/tối và panel hẹp | Văn bản đọc được, tên và ID dài có thể đọc hoặc cuộn trong vùng danh sách. |

**Điều kiện nghiệm thu** là cả hai host render đúng và filter tại chỗ, wire test qua, text/JSON giữ đúng contract và trace không có lần gọi Dataverse ghi dữ liệu. Lưu phiên bản CLI và hai host, input fixture, ảnh panel đã render và log đã lược dữ liệu nhạy cảm. Nếu một host chỉ trả text, ghi host, phiên bản, bước lỗi và fallback quan sát được. Giữ trạng thái thử nghiệm cho panel cho đến khi cả hai host đạt.

## Tài liệu tham chiếu

- [MCP Apps overview](https://modelcontextprotocol.io/extensions/apps/overview)
- [Renderer MCP Apps trong VS Code](https://code.visualstudio.com/api/extension-guides/ai/mcp#_mcp-apps)
- [MCP App UI trong Codex App Server](https://github.com/openai/codex/blob/main/codex-rs/app-server/README.md#mcp-app-ui)
- [CLI MCP và cấu hình client của DevKit](../../DynamicsCrm.DevKit.Wiki/cli/cli-mcp.md)
