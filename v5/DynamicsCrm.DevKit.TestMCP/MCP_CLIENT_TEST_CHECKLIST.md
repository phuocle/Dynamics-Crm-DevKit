# DynamicsCrm.DevKit.TestMCP — Client Test Results & Checklist

Tài liệu lưu kết quả test thực tế của từng AI client đối với `DynamicsCrm.DevKit.TestMCP`.
- Có thể cập nhật thủ công hoặc để AI gọi tool `test_mcp_record_result` sau khi chạy test.
- Ký hiệu: `[ ]` chưa test | `[x]` work | `[-]` không hỗ trợ / fail
- **Cách test**: `Auto` (AI tự gọi tool/resource) | `Manual` (cần người dùng thao tác hoặc quan sát trực tiếp trên UI của app client)

---

## Tổng quan nhanh (Summary)

| STT | Tính năng | Prompt | Cách test | Antigravity | Claude Desktop | Claude CLI | Codex App | Copilot (VS Ext) | ZCode |
|---:|---|---|---|---|---:|---:|---:|---:|---:|
| 1 | Capabilities | `test mcp capabilities` | Auto | [x] | [ ] | [x] | [x] | [ ] | [x] |
| 2 | Progress (Process) | `test mcp process` | Auto | [x] | [ ] | [x] | [x] | [ ] | [x] |
| 3 | Elicitation | `test mcp elicitation` | Manual (Form UI) | [x] | [ ] | [x] | [-] | [ ] | [x] |
| 4 | MCP App (Dialog UI) | `test mcp app` | Manual (Iframe UI) | [x] | [ ] | [-] | [x] | [ ] | [x] |
| 5 | MCP App Callback | `gọi test_mcp_app_last_result` | Manual (Click OK/Cancel) | [x] | [ ] | [-] | [x] | [ ] | [x] |
| 6 | Logging | `test mcp logging` | Auto | [x] | [ ] | [x] | [x] | [ ] | [x] |
| 7 | Sampling | `test mcp sampling` | Auto | [-] | [ ] | [-] | [-] | [ ] | [-] |
| 8 | Roots | `test mcp roots` | Auto | [-] | [ ] | [x] | [-] | [ ] | [-] |
| 9 | Cancellation | `test mcp cancellation` | Manual (Click Stop) | [x] | [ ] | [x] | [-] | [ ] | [ ] |
| 10 | Annotations ReadOnly | `test mcp annotations readonly` | Auto | [x] | [ ] | [x] | [x] | [ ] | [x] |
| 11 | Annotations Destructive | `test mcp annotations destructive` | Auto | [x] | [ ] | [x] | [x] | [ ] | [x] |
| 12 | MCP Prompts | `test_mcp_prompt` | Manual (Slash cmd) | [x] | [ ] | [x] | [-] | [ ] | [ ] |
| 13 | Resource Static | `đọc resource test://info` | Auto | [x] | [ ] | [x] | [x] | [ ] | [-] |
| 14 | Resource Template | `đọc resource test://echo/hello-mcp` | Auto | [x] | [ ] | [x] | [x] | [ ] | [-] |
| 15 | Elicitation (URL Mode) | `test mcp elicitation url` | Manual (URL prompt) | [x] | [ ] | [x] | [-] | [ ] | [-] |
| 16 | Image Content Block | `test mcp image` | Auto | [x] | [ ] | [x] | [x] | [ ] | [x] |
| 17 | Output Schema | `test mcp output schema` | Auto | [-] | [ ] | [x] | [x] | [ ] | [x] |
| 18 | MCP App (Side Pane / Global) | `test mcp app pane` | Manual (Pane/Sidebar UI) | [x] | [ ] | [-] | [x] | [ ] | [ ] |
| 19 | Audio Content Block | `test mcp audio` | Auto | [-] | [ ] | [-] | [-] | [ ] | [-] |
| 20 | Resource Link & Embedded | `test mcp resource blocks` | Auto | [x] | [ ] | [x] | [x] | [ ] | [x] |
| 21 | Content Annotations | `test mcp content annotations` | Auto | [x] | [ ] | [x] | [x] | [ ] | [x] |
| 22 | Tool Error Handling | `test mcp error` | Auto | [x] | [ ] | [x] | [x] | [ ] | [x] |
| 23 | Dynamic List Changed | `test mcp list changed` | Auto | [x] | [ ] | [x] | [-] | [ ] | [-] |
| 24 | Completions | `test mcp completions` | Manual (Prompt UI) | [-] | [ ] | [-] | [-] | [ ] | [ ] |
| 25 | Resource Subscriptions | `test mcp subscribe` | Auto | [-] | [ ] | [-] | [-] | [ ] | [-] |
| 26 | Binary Blob Resource | `đọc resource test://logo.png` | Auto | [x] | [ ] | [x] | [x] | [ ] | [-] |
| 27 | Server Instructions | `test mcp instructions` | Auto | [x] | [ ] | [x] | [x] | [ ] | [-] |
| 28 | Tool & Resource Icons | `test mcp icons` | Manual (Visual UI) | [-] | [ ] | [-] | [x] | [ ] | [ ] |
| 29 | Elicitation (Advanced) | `test mcp elicitation advanced` | Manual (Form UI) | [x] | [ ] | [x] | [-] | [ ] | [x] |
| 30 | Elicitation (URL Error) | `test mcp elicitation url required` | Auto | [-] | [ ] | [x] | [-] | [ ] | [-] |
| 31 | Logging SetLevel | `test mcp logging setlevel` | Auto | [-] | [ ] | [-] | [-] | [ ] | [-] |
| 32 | Prompt (Multi-Message) | `test_mcp_prompt_multi` | Manual (Slash cmd) | [-] | [ ] | [x] | [-] | [ ] | [ ] |
| 33 | MCP App (Extended) | `test mcp app extended` | Manual (Click UI btns) | [x] | [ ] | [-] | [x] | [ ] | [ ] |
| 34 | MCP App (File Entrypoint) | `test mcp app file` | Manual (File UI) | [x] | [ ] | [-] | [x] | [ ] | [ ] |
| 35 | MCP Tasks (SEP-2663) | `test mcp task` | Auto | [-] | [ ] | [x] | [-] | [ ] | [-] |
| 36 | MCP Skills (SEP-2640) | `test mcp skills` | Auto | [-] | [ ] | [-] | [-] | [ ] | [-] |

---

## Antigravity

- [x] **Capabilities** (`test mcp capabilities`)
  ```text
  Kết quả gọi test_mcp_capabilities trên devkit_test-mcp:
  Server: DynamicsCrm.DevKit.TestMCP (4.44.44.44) | negotiatedProtocolVersion: 2026-07-28 | isMrtrSupported: true
  Client: antigravity-client (v1.0.0)
  Capabilities khai báo:
  - elicitation: true (elicitationForm: true, elicitationUrl: true)
  - sampling: false (samplingTools: false, samplingContext: false)
  - roots: false
  - extensions:
    - io.modelcontextprotocol/ui (mimeTypes: ["text/html;profile=mcp-app"]) — hỗ trợ MCP App
    - com.google.antigravity/ui (entrypoints: ["aux_pane", "global", "file"])
  ```
- [x] **Progress (Process)** (`test mcp process`)
  ```text
  Kết quả gọi test_mcp_process trên devkit_test-mcp:
  Client: antigravity-client (v1.0.0)
  progressTokenPresent: true (881bef99-cc8b-4eec-8797-8cd255beccc5:160)
  notificationsSent: 21
  steps: 10 (mode: determinate)
  stepDelaysMs: [3994, 8409, 6762, 3603, 3155, 3702, 4299, 4945, 3748, 6658]
  elapsedMs: 49370 (~49.4s)
  Note: Client supplied a progressToken and notifications/progress were sent.
  ```
- [x] **Elicitation** (`test mcp elicitation`)
  ```text
  Kết quả gọi test_mcp_elicitation trên devkit_test-mcp:
  Client: antigravity-client (v1.0.0)
  clientDeclaredCapability: true | supported: true
  action: accept (isAccepted: true)
  content: { "userName": "PhuocLe ??", "confirmFlag": true, "sampleCount": 10, "environment": "UAT" }
  ```
- [x] **MCP App (Dialog UI)** (`test mcp app`)
  ```text
  Kết quả gọi test_mcp_app trên devkit_test-mcp:
  Render thành công iframe dialog (ui://test-mcp/dialog.html, mimeType: text/html;profile=mcp-app) với Textbox, Single Checkbox, Multiple Checkboxes, OK và Cancel.
  ```
- [x] **MCP App Callback** (`gọi test_mcp_app_last_result`)
  ```text
  Kết quả bấm OK trên dialog + gọi test_mcp_app_last_result:
  - updateModelContext & sendMessage: OK ([test_mcp_app] User clicked OK | textbox="Hello MCP App ?????" | checkbox=true | multi=[Option A - Progress, Option D - Sampling])
  - callServerTool (test_mcp_app_submit): hasSubmission=true, Action="ok", TextValue="Hello MCP App ?????", SingleCheckbox=true, MultiCheckboxes=["Option A - Progress", "Option D - Sampling"]
  ```
- [x] **Logging** (`test mcp logging`)
  ```text
  Kết quả gọi test_mcp_logging trên devkit_test-mcp:
  Client: antigravity-client (v1.0.0)
  sentCount: 4 | levels: ["Debug", "Info", "Warning", "Error"] (notifications/message gửi thành công)
  ```
- [-] **Sampling** (`test mcp sampling`)
  ```text
  Kết quả gọi test_mcp_sampling trên devkit_test-mcp:
  Client: antigravity-client (v1.0.0)
  clientDeclaredCapability: false | supported: false
  errorType: InvalidOperationException | error: "Client does not support sampling."
  ```
- [-] **Roots** (`test mcp roots`)
  ```text
  Kết quả gọi test_mcp_roots trên devkit_test-mcp:
  Client: antigravity-client (v1.0.0)
  clientDeclaredCapability: false | supported: false
  errorType: InvalidOperationException | error: "Client does not support roots."
  ```
- [x] **Cancellation** (`test mcp cancellation`)
  ```text
  Kết quả test_mcp_cancellation trên Antigravity:
  - Thanh progress của tool không có nút Stop riêng, nhưng nút Stop ở khung chat hoạt động: khi bấm Stop, host hủy tool call và trả về "Tool execution was canceled".
  - Khi để chạy hết 15s không bấm Stop: cancelled=false, elapsedMs=15118.
  ```
- [x] **Annotations ReadOnly** (`test mcp annotations readonly`)
  ```text
  Kết quả gọi test_mcp_annotations_readonly trên Antigravity:
  Auto-run không hỏi xác nhận (mode: "readOnly", executedAtUtc: "2026-12-06T02:27:39.5921538Z").
  ```
- [x] **Annotations Destructive** (`test mcp annotations destructive`)
  ```text
  Kết quả gọi test_mcp_annotations_destructive trên Antigravity:
  Chạy trực tiếp không bật hộp thoại xác nhận với policy hiện tại (mode: "destructive (no-op)", executedAtUtc: "2026-12-06T02:28:24.8779089Z").
  ```
- [x] **MCP Prompts** (`test_mcp_prompt`)
  ```text
  Kết quả gọi /mcp:devkit_test-mcp:test_mcp_prompt trên Antigravity:
  Hỗ trợ qua slash command `/mcp:devkit_test-mcp:test_mcp_prompt`, client lấy được prompt message từ server và chèn đúng nội dung vào context.
  ```
- [x] **Resource Static** (`đọc resource test://info`)
  ```text
  Kết quả list_resources & read_resource("test://info") trên devkit_test-mcp:
  Trả về đúng JSON (mimeType: application/json, name: "DynamicsCrm.DevKit.TestMCP", version: "4.44.44.44", dataverseRequired: false).
  ```
- [x] **Resource Template** (`đọc resource test://echo/hello-mcp`)
  ```text
  Kết quả read_resource("test://echo/hello-mcp") trên devkit_test-mcp:
  Trả về đúng "TestMCP Echo: hello-mcp" (mimeType: text/plain).
  ```
- [x] **Elicitation (URL Mode)** (`test mcp elicitation url`)
  ```text
  Kết quả gọi test_mcp_elicitation_url trên devkit_test-mcp:
  Client: antigravity-client (v1.0.0)
  clientDeclaredUrlCapability: true | supported: true
  action: accept (isAccepted: true) | url: https://example.com
  ```
- [x] **Image Content Block** (`test mcp image`)
  ```text
  Kết quả gọi test_mcp_image trên devkit_test-mcp:
  Client: antigravity-client (v1.0.0)
  Nhận và hiển thị thành công TextContentBlock ("Returned a 64x64 PNG ImageContentBlock (mimeType: image/png).") và ImageContentBlock (64x64 PNG màu teal, mimeType: image/png).
  ```
- [-] **Output Schema** (`test mcp output schema`)
  ```text
  Kết quả kiểm chứng lại với test_mcp_output_schema, test_mcp_structured_content và test_mcp_structured_content_schema trên devkit_test-mcp:
  - test_mcp_output_schema (trả POCO): model nhận JSON {"status":"ok","itemCount":3,"tags":["mcp","outputSchema","structuredContent"],...} CHỈ vì ModelContextProtocol SDK tự duplicate JSON vào content[0].text (false positive).
  - test_mcp_structured_content (mode="split"): model chỉ nhận "[Summary] Text content has NO secret token...", mất hoàn toàn structuredContent (không thấy SC-SPLIT-TOKEN-9001).
  - test_mcp_structured_content (mode="structured_only", content=[]): model nhận chuỗi rỗng "", mất hoàn toàn structuredContent (không thấy SC-ONLY-TOKEN-9002).
  - test_mcp_structured_content_schema (có outputSchema, mode="split" & "structured_only"): cùng kết quả — Antigravity bỏ qua hoàn toàn CallToolResult.structuredContent kể cả khi có outputSchema và/hoặc content=[].
  ```
- [x] **MCP App (Side Pane / Global)** (`test mcp app pane`)
  ```text
  Kết quả gọi test_mcp_app_pane & test_mcp_app_last_result trên devkit_test-mcp:
  Render thành công dialog (ui://test-mcp/dialog.html) với aux_pane / global entrypoint; bấm OK gửi context ([test_mcp_app] User clicked OK | textbox="Opened via aux_pane / global entrypoint" | checkbox=true | multi=[Option B - Elicitation, Option D - Sampling]) và callServerTool ghi nhận hasSubmission=true, Action="ok", SubmittedAtUtc="2026-12-06T03:07:38.9521757Z".
  ```
- [-] **Audio Content Block** (`test mcp audio`)
  ```text
  Kết quả gọi test_mcp_audio trên devkit_test-mcp:
  Client: antigravity-client (v1.0.0)
  Tool chạy không lỗi, nhưng client chỉ chuyển TextContentBlock ("Returned a 0.25s 440Hz WAV AudioContentBlock (2044 bytes, mimeType: audio/wav).") về cho model; phần nhị phân AudioContentBlock (audio/wav) không được đính kèm/render làm media input cho model (khác với ImageContentBlock).
  ```
- [x] **Resource Link & Embedded** (`test mcp resource blocks`)
  ```text
  Kết quả gọi test_mcp_resource_blocks trên devkit_test-mcp:
  Nhận được TextContentBlock và nội dung inline từ EmbeddedResourceBlock ("Embedded resource content delivered inline inside CallToolResult."). Lưu ý: ResourceLinkBlock (test://info) không tự động bung nội dung hay hiển thị link text trong output trả về cho model.
  ```
- [x] **Content Annotations** (`test mcp content annotations`)
  ```text
  Kết quả gọi test_mcp_content_annotations trên devkit_test-mcp:
  Serialize/deserialize thành công trên ModelContextProtocol 2.4.1 (không lỗi); nhận đủ cả 3 TextContentBlock ([AUDIENCE=USER_ONLY, PRIORITY=1.0], [AUDIENCE=ASSISTANT_ONLY, PRIORITY=0.9], [AUDIENCE=BOTH, PRIORITY=0.5]). Lưu ý: Antigravity chuyển cả block có audience=["user"] vào context model (chưa lọc theo audience).
  ```
- [x] **Tool Error Handling** (`test mcp error`)
  ```text
  Kết quả gọi test_mcp_error trên devkit_test-mcp:
  - mode="tool_error" (IsError=true): Trả lỗi sạch về cho model ("Simulated tool execution error (isError: true). The client should pass this error back to the model.").
  - mode="protocol_error" (McpProtocolException InvalidParams): Trả lỗi JSON-RPC về cho model ("calling \"tools/call\": Simulated JSON-RPC protocol error (InvalidParams) from test_mcp_error.").
  ```
- [x] **Dynamic List Changed** (`test mcp list changed`)
  ```text
  Kết quả test test_mcp_dynamic_tool trên devkit_test-mcp:
  - action="enable": added=true, totalToolCount=30, phát notifications/tools/list_changed.
  - Gọi ngay test_mcp_dynamic_ping không cần restart server: thành công ({"dynamicTool": "test_mcp_dynamic_ping", "ok": true}).
  - action="disable": removed=true, totalToolCount=29.
  ```
- [-] **Completions** (`test mcp completions`)
  ```text
  Kết quả test trên UI Antigravity & xác minh lại qua stdio:
  Antigravity không hiển thị ô nhập tham số hay dropdown gợi ý (completion/complete) khi gõ `/mcp:devkit_test-mcp:test_mcp_prompt` hoặc `/mcp:devkit_test-mcp:test_mcp_prompt_multi`, mà gọi thẳng prompts/get không có arguments (dù server khai báo serverCapabilities.completions=true và trả về đúng suggestions qua stdio).
  ```
- [-] **Resource Subscriptions** (`test mcp subscribe`)
  ```text
  Kết quả kiểm tra test_mcp_counter_bump & read_resource("test://counter"):
  Server bật resourcesSubscribe=true và tăng counter=1 kèm notificationSent=true, nhưng wasSubscribed=false / isSubscribed=false; Antigravity không cung cấp API/tool resources/subscribe.
  ```
- [x] **Binary Blob Resource** (`đọc resource test://logo.png`)
  ```text
  Kết quả read_resource("test://logo.png") trên devkit_test-mcp:
  Đọc thành công BlobResourceContents (mimeType: "image/png", inlineData base64 PNG 64x64 màu teal) và hiển thị ảnh hợp lệ cho model.
  ```
- [x] **Server Instructions** (`test mcp instructions`)
  ```text
  Kết quả kiểm tra ServerInstructions trên devkit_test-mcp:
  Antigravity lưu đầy đủ InitializeResult.instructions (bao gồm [TESTMCP_INSTRUCTIONS_TOKEN=DEVKIT-MCP-4444]) vào file cache `C:\Users\dev\.gemini\antigravity\mcp\devkit_test-mcp\instructions.md` và hướng dẫn agent trong system prompt đọc file này khi dùng MCP server. Đã đọc trực tiếp file và xác nhận đúng token DEVKIT-MCP-4444.
  ```
- [-] **Tool & Resource Icons** (`test mcp icons`)
  ```text
  Kết quả test_mcp_icons & kiểm tra trực quan trên UI Antigravity:
  Server gắn icon PNG 64x64 màu teal trên ServerInfo, tools, prompts và resources (serverHasIcon=true), nhưng người dùng xác nhận không thấy icon nào hiển thị trên giao diện Antigravity (bảng MCP, tool call, hoặc slash command).
  ```
- [x] **Elicitation (Advanced)** (`test mcp elicitation advanced`)
  ```text
  Kết quả gọi test_mcp_elicitation_advanced trên devkit_test-mcp:
  Client: antigravity-client (v1.0.0) | supported: true | action: accept (isAccepted: true)
  Render và nhận đủ cả 5 schema nâng cao: contactEmail (format=email: "test@example.com"), targetDate (format=date: "2026-12-17"), titledSingle (oneOf: "fast"), untitledMulti (["Tools", "Resources", "Apps"]), titledMulti (anyOf: ["stdio", "tasks"]).
  ```
- [-] **Elicitation (URL Error)** (`test mcp elicitation url required`)
  ```text
  Kết quả gọi test_mcp_elicitation_url_required trên devkit_test-mcp:
  Antigravity không tự động chặn mã lỗi JSON-RPC -32042 (UrlElicitationRequired) để mở hộp thoại URL; lỗi được trả nguyên văn về model ("calling \"tools/call\": URL-mode elicitation is required before this operation can proceed.").
  ```
- [-] **Logging SetLevel** (`test mcp logging setlevel`)
  ```text
  Kết quả gọi test_mcp_logging_level trên devkit_test-mcp:
  serverCapabilitiesLogging=true, nhưng configuredLoggingLevel="unset" (Antigravity không gửi logging/setLevel để thay đổi mức log tối thiểu; server phát cả 4 mức Debug, Info, Warning, Error).
  ```
- [-] **Prompt (Multi-Message)** (`test_mcp_prompt_multi`)
  ```text
  Kết quả gõ `/mcp:devkit_test-mcp:test_mcp_prompt_multi` trên Antigravity:
  Client báo lỗi `calling "prompts/get": An error occurred.` do Antigravity không có UI nhập tham số required (`target`) cho prompt nên gửi `arguments: {}` (đã xác minh qua stdio: khi truyền `arguments: {"target":"Antigravity"}`, server trả về đủ 3 message User/Assistant/User hợp lệ).
  ```
- [x] **MCP App (Extended)** (`test mcp app extended`)
  ```text
  Kết quả test trực tiếp 8 nút mở rộng trên dialog ui://test-mcp/dialog.html (Antigravity):
  - Open Link (app.openLink): [x] Hoạt động — mở được URL https://modelcontextprotocol.io.
  - Toggle Aux Pane (com.google.antigravity/toggle-aux-pane): [x] Hoạt động — mở được pane bên phải.
  - Msg (New Conv) (app.sendMessage với _meta.target="new"): [x] Hoạt động — tạo được conversation mới.
  - Send Log (app.sendLog): [x] Gửi không lỗi (badge đổi OK, host nhận nội bộ không in ra chat).
  - Display Mode (app.requestDisplayMode): [-] Chỉ hỗ trợ inline, UI không đổi sang fullscreen.
  - Download JSON (app.downloadFile): [-] Không thấy tải file / capability không được host cung cấp trên UI.
  - Read Resource (app.readServerResource): [-] Không trả nội dung / capability serverResources không bật trên host.
  - Teardown (app.requestTeardown): [-] Gửi notification thành công ({"sent": true}) nhưng host không thực hiện ui/resource-teardown để đóng dialog.
  ```
- [x] **MCP App (File Entrypoint)** (`test mcp app file`)
  ```text
  Kết quả gọi test_mcp_app_file & test_mcp_app_last_result trên devkit_test-mcp:
  Render thành công dialog (ui://test-mcp/dialog.html) qua entrypoint "file"; bấm OK gửi context ([test_mcp_app] User clicked OK | textbox="Opened via file entrypoint" | checkbox=true | multi=[Option A - Progress, Option D - Sampling]) và callServerTool ghi nhận Action="ok", TextValue="Opened via file entrypoint".
  ```
- [-] **MCP Tasks (SEP-2663)** (`test mcp task`)
  ```text
  Kết quả gọi test_mcp_task (steps=2, delayMs=300) trên devkit_test-mcp:
  clientDeclaredTasksExtension=false (server khai báo io.modelcontextprotocol/tasks, nhưng Antigravity không khai báo extension này nên tool chạy đồng bộ 616ms theo fallback McpTaskExecutionMode.Optional).
  ```
- [-] **MCP Skills (SEP-2640)** (`test mcp skills`)
  ```text
  Kết quả kiểm tra test_mcp_capabilities + list_resources + read_resource("skill://test-mcp-diagnostic/SKILL.md"):
  Antigravity chưa khai báo extension io.modelcontextprotocol/skills trong clientCapabilities; tuy nhiên resource skill://test-mcp-diagnostic/SKILL.md vẫn xuất hiện trong resources/list và đọc được nội dung Markdown qua read_resource.
  ```

---

## Claude Desktop

- [ ] **Capabilities** (`test mcp capabilities`)
- [ ] **Progress (Process)** (`test mcp process`)
- [ ] **Elicitation** (`test mcp elicitation`)
- [ ] **MCP App (Dialog UI)** (`test mcp app`)
- [ ] **MCP App Callback** (`gọi test_mcp_app_last_result`)
- [ ] **Logging** (`test mcp logging`)
- [ ] **Sampling** (`test mcp sampling`)
- [ ] **Roots** (`test mcp roots`)
- [ ] **Cancellation** (`test mcp cancellation`)
- [ ] **Annotations ReadOnly** (`test mcp annotations readonly`)
- [ ] **Annotations Destructive** (`test mcp annotations destructive`)
- [ ] **MCP Prompts** (`test_mcp_prompt`)
- [ ] **Resource Static** (`đọc resource test://info`)
- [ ] **Resource Template** (`đọc resource test://echo/hello-mcp`)
- [ ] **Elicitation (URL Mode)** (`test mcp elicitation url`)
- [ ] **Image Content Block** (`test mcp image`)
- [ ] **Output Schema** (`test mcp output schema`)
- [ ] **MCP App (Side Pane / Global)** (`test mcp app pane`)
- [ ] **Audio Content Block** (`test mcp audio`)
- [ ] **Resource Link & Embedded** (`test mcp resource blocks`)
- [ ] **Content Annotations** (`test mcp content annotations`)
- [ ] **Tool Error Handling** (`test mcp error`)
- [ ] **Dynamic List Changed** (`test mcp list changed`)
- [ ] **Completions** (`test mcp completions`)
- [ ] **Resource Subscriptions** (`test mcp subscribe`)
- [ ] **Binary Blob Resource** (`đọc resource test://logo.png`)
- [ ] **Server Instructions** (`test mcp instructions`)
- [ ] **Tool & Resource Icons** (`test mcp icons`)
- [ ] **Elicitation (Advanced)** (`test mcp elicitation advanced`)
- [ ] **Elicitation (URL Error)** (`test mcp elicitation url required`)
- [ ] **Logging SetLevel** (`test mcp logging setlevel`)
- [ ] **Prompt (Multi-Message)** (`test_mcp_prompt_multi`)
- [ ] **MCP App (Extended)** (`test mcp app extended`)
- [ ] **MCP App (File Entrypoint)** (`test mcp app file`)
- [ ] **MCP Tasks (SEP-2663)** (`test mcp task`)
- [ ] **MCP Skills (SEP-2640)** (`test mcp skills`)

---

## Claude CLI

- [x] **Capabilities** (`test mcp capabilities`)
  ```text
  Client: claude-code (v2.1.337). Negotiated protocol 2026-07-28; declares elicitation (form + url), roots (listChanged=true), and extension io.modelcontextprotocol/tasks. Sampling=false; no io.modelcontextprotocol/ui or io.modelcontextprotocol/skills.
  ```
- [x] **Progress (Process)** (`test mcp process`)
  ```text
  Client: claude-code (v2.1.337). progressTokenPresent=true (token="26"), notificationsSent=5 over 2 determinate steps (~14.1s).
  ```
- [x] **Elicitation** (`test mcp elicitation`)
  ```text
  Client: claude-code (v2.1.337). clientDeclaredCapability=true, supported=true, action=accept, isAccepted=true, content={"userName":"PhuocLe","confirmFlag":false,"environment":"UAT","sampleCount":4}.
  ```
- [-] **MCP App (Dialog UI)** (`test mcp app`)
  ```text
  Client: claude-code (v2.1.337). Client does not declare io.modelcontextprotocol/ui; test_mcp_app returned JSON metadata only and no dialog/iframe UI opened.
  ```
- [-] **MCP App Callback** (`gọi test_mcp_app_last_result`)
  ```text
  Client: claude-code (v2.1.337). Not supported because MCP App UI is unavailable; test_mcp_app_last_result returned hasSubmission=false, lastSubmission=null.
  ```
- [x] **Logging** (`test mcp logging`)
  ```text
  Client: claude-code (v2.1.337). sentCount=4 across Debug, Info, Warning, Error; currentLoggingLevel=null.
  ```
- [-] **Sampling** (`test mcp sampling`)
  ```text
  Client: claude-code (v2.1.337). clientDeclaredCapability=false, supported=false; InvalidOperationException: "Client does not support sampling."
  ```
- [x] **Roots** (`test mcp roots`)
  ```text
  Client: claude-code (v2.1.337). clientDeclaredCapability=true, supported=true; returned root URI file:///D:/github/Dynamics-Crm-DevKit/v5.
  ```
- [x] **Cancellation** (`test mcp cancellation`)
  ```text
  Client: claude-code (v2.1.337). User pressed Esc while test_mcp_cancellation (15s) was running; Claude CLI immediately cancelled tool execution and surfaced '[Request interrupted by user for tool use]'.
  ```
- [x] **Annotations ReadOnly** (`test mcp annotations readonly`)
  ```text
  Client: claude-code (v2.1.337). ReadOnly no-op ran directly without confirmation prompt (mode="readOnly", executedAtUtc="2026-12-06T04:59:36.5082095Z").
  ```
- [x] **Annotations Destructive** (`test mcp annotations destructive`)
  ```text
  Client: claude-code (v2.1.337). Destructive-marked safe no-op executed directly under current session permission mode without confirmation dialog (mode="destructive (no-op)").
  ```
- [x] **MCP Prompts** (`test_mcp_prompt`)
  ```text
  Client: claude-code (v2.1.337). Slash command /mcp__test-mcp__test_mcp_prompt ran and expanded the server prompt message ('Run a diagnostic check for all MCP features using the DynamicsCrm.DevKit.TestMCP tools (start with test_mcp_capabilities).') directly into the conversation.
  ```
- [x] **Resource Static** (`đọc resource test://info`)
  ```text
  Client: claude-code (v2.1.337). ReadMcpResourceTool("test://info") returned valid JSON with name, version 4.44.44.44, features list, and instructionsToken DEVKIT-MCP-4444.
  ```
- [x] **Resource Template** (`đọc resource test://echo/hello-mcp`)
  ```text
  Client: claude-code (v2.1.337). ReadMcpResourceTool("test://echo/hello-mcp") returned "TestMCP Echo: hello-mcp" (mimeType: text/plain).
  ```
- [x] **Elicitation (URL Mode)** (`test mcp elicitation url`)
  ```text
  Client: claude-code (v2.1.337). clientDeclaredUrlCapability=true, supported=true, action=accept, isAccepted=true, url="https://example.com".
  ```
- [x] **Image Content Block** (`test mcp image`)
  ```text
  Client: claude-code (v2.1.337). Returned TextContentBlock and 64x64 teal PNG ImageContentBlock (mimeType: image/png); saved blob and displayed image to model.
  ```
- [x] **Output Schema** (`test mcp output schema`)
  ```text
  Client: claude-code (v2.1.337). Returned valid structured JSON: status='ok', itemCount=3, tags=['mcp','outputSchema','structuredContent'].
  ```
- [-] **MCP App (Side Pane / Global)** (`test mcp app pane`)
  ```text
  Client: claude-code (v2.1.337). Client does not declare io.modelcontextprotocol/ui; test_mcp_app_pane returned JSON metadata only and no side pane/global UI opened.
  ```
- [-] **Audio Content Block** (`test mcp audio`)
  ```text
  Client: claude-code (v2.1.337). Client saved the 0.25s 440Hz WAV AudioContentBlock (2044 bytes, audio/wav) to tool-results/ on disk, but did not attach audio media to the model or show/play any audio in the CLI UI.
  ```
- [x] **Resource Link & Embedded** (`test mcp resource blocks`)
  ```text
  Client: claude-code (v2.1.337). Surfacing both ResourceLinkBlock ([Resource link: test_mcp_info] test://info) and inline EmbeddedResourceBlock (test://embedded/sample.txt: 'Embedded resource content delivered inline inside CallToolResult.').
  ```
- [x] **Content Annotations** (`test mcp content annotations`)
  ```text
  Client: claude-code (v2.1.337). Received all three TextContentBlocks ([AUDIENCE=USER_ONLY, PRIORITY=1.0], [AUDIENCE=ASSISTANT_ONLY, PRIORITY=0.9], [AUDIENCE=BOTH, PRIORITY=0.5]); client passes USER_ONLY block to model as well.
  ```
- [x] **Tool Error Handling** (`test mcp error`)
  ```text
  Client: claude-code (v2.1.337). Both tool_error (isError=true) and protocol_error (InvalidParams) surfaced cleanly to the model.
  ```
- [x] **Dynamic List Changed** (`test mcp list changed`)
  ```text
  Client: claude-code (v2.1.337). Enable added test_mcp_dynamic_ping (totalToolCount=30) with notifications/tools/list_changed; Claude CLI dynamically exposed mcp__test-mcp__test_mcp_dynamic_ping via ToolSearch and executed it (ok=true) without restart; disable removed it (totalToolCount=29).
  ```
- [-] **Completions** (`test mcp completions`)
  ```text
  Client: claude-code (v2.1.337). Slash command displays parameter placeholder (e.g., topic) from prompts/list, but typing '/mcp__test-mcp__test_mcp_prompt pro' did not show any completion/complete dropdown suggestions from the server.
  ```
- [-] **Resource Subscriptions** (`test mcp subscribe`)
  ```text
  Client: claude-code (v2.1.337). test_mcp_counter_bump incremented counter=1 and sent notification, but wasSubscribed=false and isSubscribed=false; Claude CLI has no resources/subscribe client tool/API.
  ```
- [x] **Binary Blob Resource** (`đọc resource test://logo.png`)
  ```text
  Client: claude-code (v2.1.337). ReadMcpResourceTool('test://logo.png') saved 245-byte image/png BlobResourceContents to tool-results file, and Read rendered the 64x64 teal PNG image cleanly.
  ```
- [x] **Server Instructions** (`test mcp instructions`)
  ```text
  Client: claude-code (v2.1.337). Client injected full test-mcp InitializeResult.instructions including [TESTMCP_INSTRUCTIONS_TOKEN=DEVKIT-MCP-4444] directly into the model's # MCP Server Instructions system prompt.
  ```
- [-] **Tool & Resource Icons** (`test mcp icons`)
  ```text
  Client: claude-code (v2.1.337). Server provides 64x64 PNG icons on ServerInfo, tools, prompts, and resources (serverHasIcon=true), but user confirmed no icons are displayed in the Claude CLI terminal UI.
  ```
- [x] **Elicitation (Advanced)** (`test mcp elicitation advanced`)
  ```text
  Client: claude-code (v2.1.337). clientDeclaredCapability=true, supported=true, action=accept; rendered and returned all 5 advanced form fields (contactEmail='test@example.com', targetDate='2026-12-06', titledSingle='thorough', untitledMulti=['Tools','Resources','Prompts'], titledMulti=['stdio','tasks']).
  ```
- [x] **Elicitation (URL Error)** (`test mcp elicitation url required`)
  ```text
  Client: claude-code (v2.1.337). Client intercepted JSON-RPC -32042 (UrlElicitationRequiredException), displayed the URL elicitation prompt, and user confirmed opening https://example.com in the browser worked (tool then surfaced 'URL elicitation was canceled by the user' because the test tool always throws -32042).
  ```
- [-] **Logging SetLevel** (`test mcp logging setlevel`)
  ```text
  Client: claude-code (v2.1.337). serverCapabilitiesLogging=true, but configuredLoggingLevel='unset'; client did not send logging/setLevel.
  ```
- [x] **Prompt (Multi-Message)** (`test_mcp_prompt_multi`)
  ```text
  Client: claude-code (v2.1.337). Slash command /mcp__test-mcp__test_mcp_prompt_multi supports required arguments (shows usage error when omitted) and expanded all 3 User/Assistant/User messages into the prompt context (note: space-separated unquoted/quoted args split on space, so '"Claude CLI"' passed target='"Claude').
  ```
- [-] **MCP App (Extended)** (`test mcp app extended`)
  ```text
  Client: claude-code (v2.1.337). Not supported because MCP App UI (io.modelcontextprotocol/ui) is not supported in Claude CLI.
  ```
- [-] **MCP App (File Entrypoint)** (`test mcp app file`)
  ```text
  Client: claude-code (v2.1.337). Client does not declare io.modelcontextprotocol/ui; test_mcp_app_file returned JSON metadata only and no file-entrypoint UI opened.
  ```
- [x] **MCP Tasks (SEP-2663)** (`test mcp task`)
  ```text
  Client: claude-code (v2.1.337). Declared io.modelcontextprotocol/tasks extension; test_mcp_task (steps=2, delayMs=200) started background server-side task and delivered <task-notification> on completion (elapsedMs=416, clientDeclaredTasksExtension=true).
  ```
- [-] **MCP Skills (SEP-2640)** (`test mcp skills`)
  ```text
  Client: claude-code (v2.1.337). Client did not declare io.modelcontextprotocol/skills in clientCapabilities; skill://test-mcp-diagnostic/SKILL.md is still listed in ListMcpResourcesTool and readable via ReadMcpResourceTool.
  ```

---

## Codex App

- [x] **Capabilities** (`test mcp capabilities`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). negotiated protocol 2026-07-28; declares elicitation form and URL plus io.modelcontextprotocol/ui. Sampling=false, roots=false.
  ```
- [x] **Progress (Process)** (`test mcp process`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Progress token present; notificationsSent=5 over 2 determinate steps (~18.9s).
  ```
- [-] **Elicitation** (`test mcp elicitation`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Declared form elicitation, but no form appeared in the user's Codex UI; request returned action=decline, isAccepted=false, content=null.
  ```
- [x] **MCP App (Dialog UI)** (`test mcp app`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). test_mcp_app opened ui://test-mcp/dialog.html; user confirmed the dialog was visible and clicked OK.
  ```
- [x] **MCP App Callback** (`gọi test_mcp_app_last_result`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Initial dialog callback query was empty, but the subsequent Side Pane / Global dialog returned hasSubmission=true with Action=ok and submitted values via test_mcp_app_last_result.
  ```
- [x] **Logging** (`test mcp logging`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Received notifications at Debug, Info, Warning, Error; currentLoggingLevel unset.
  ```
- [-] **Sampling** (`test mcp sampling`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). clientDeclaredCapability=false; server returned 'Client does not support sampling.'
  ```
- [-] **Roots** (`test mcp roots`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). clientDeclaredCapability=false; server returned 'Client does not support roots.'
  ```
- [-] **Cancellation** (`test mcp cancellation`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). test_mcp_cancellation ran for 15.1s and completed with cancelled=false; host cancellation was not triggered during the manual test.
  ```
- [x] **Annotations ReadOnly** (`test mcp annotations readonly`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). ReadOnly no-op executed directly; no confirmation dialog was required.
  ```
- [x] **Annotations Destructive** (`test mcp annotations destructive`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Destructive-marked safe no-op executed directly; no confirmation dialog was required.
  ```
- [-] **MCP Prompts** (`test_mcp_prompt`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). User checked Codex prompt picker and confirmed /mcp:test-mcp:test_mcp_prompt is not available.
  ```
- [x] **Resource Static** (`đọc resource test://info`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Read test://info returned server/version/features and instructionsToken DEVKIT-MCP-4444.
  ```
- [x] **Resource Template** (`đọc resource test://echo/hello-mcp`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Read test://echo/hello-mcp returned 'TestMCP Echo: hello-mcp'.
  ```
- [-] **Elicitation (URL Mode)** (`test mcp elicitation url`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Declared URL elicitation, but no URL prompt appeared in the user's Codex UI; request returned action=decline.
  ```
- [x] **Image Content Block** (`test mcp image`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Returned and attached a 64x64 image/png block.
  ```
- [x] **Output Schema** (`test mcp output schema`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Structured content returned status=ok, itemCount=3, and tags.
  ```
- [x] **MCP App (Side Pane / Global)** (`test mcp app pane`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Side Pane / Global dialog appeared; user clicked OK. test_mcp_app_last_result returned hasSubmission=true with Action=ok, text, checkbox, and submittedAt.
  ```
- [-] **Audio Content Block** (`test mcp audio`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Returned text, but audio media was omitted because this client does not support audio input.
  ```
- [x] **Resource Link & Embedded** (`test mcp resource blocks`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Received ResourceLinkBlock for test://info and inline EmbeddedResourceBlock content.
  ```
- [x] **Content Annotations** (`test mcp content annotations`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Received all three blocks with user, assistant, and shared audience annotations.
  ```
- [x] **Tool Error Handling** (`test mcp error`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Tool error (isError=true) and protocol InvalidParams error both surfaced to the client.
  ```
- [-] **Dynamic List Changed** (`test mcp list changed`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Enable/disable notifications changed server tool count (29→30→29), but newly added test_mcp_dynamic_ping was not exposed in this client's callable tool surface.
  ```
- [-] **Completions** (`test mcp completions`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). User checked the Codex prompt input and could not find the MCP prompt, so no argument completion suggestions were available.
  ```
- [-] **Resource Subscriptions** (`test mcp subscribe`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Bump incremented counter and sent notification, but wasSubscribed=false and isSubscribed=false.
  ```
- [x] **Binary Blob Resource** (`đọc resource test://logo.png`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Read test://logo.png returned image/png BlobResourceContents (64x64 PNG data).
  ```
- [x] **Server Instructions** (`test mcp instructions`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Read skill://test-mcp-diagnostic/SKILL.md first as instructed; then read test://info and confirmed token DEVKIT-MCP-4444.
  ```
- [x] **Tool & Resource Icons** (`test mcp icons`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). User confirmed icons are visible in the Codex interface; server reports a 64x64 PNG icon on ServerInfo, tools, prompts, and resources.
  ```
- [-] **Elicitation (Advanced)** (`test mcp elicitation advanced`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Declared form elicitation, but no advanced form appeared in the user's Codex UI; request returned action=decline and content=null.
  ```
- [-] **Elicitation (URL Error)** (`test mcp elicitation url required`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Tool returned error -32042 with URL details; Codex did not launch a URL elicitation prompt.
  ```
- [-] **Logging SetLevel** (`test mcp logging setlevel`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Server supports logging, but configuredLoggingLevel remained unset; client did not send logging/setLevel.
  ```
- [-] **Prompt (Multi-Message)** (`test_mcp_prompt_multi`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). User searched for /mcp:test-mcp:test_mcp_prompt_multi and confirmed the slash command is unavailable.
  ```
- [x] **MCP App (Extended)** (`test mcp app extended`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). User verified: Open Link opened successfully; Download JSON showed a download; Display Mode showed a right-side dialog; Read Resource displayed JSON; Teardown closed the dialog. Send Log had no visible action; Toggle Aux Pane failed with MCP error -31601 Method not found. Msg (New Conv) initially returned an empty object, then the app delivered '[test_mcp_app] Background conversation test from MCP App.' into the chat, confirming message delivery.
  ```
- [x] **MCP App (File Entrypoint)** (`test mcp app file`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). User saw the File Entrypoint dialog and clicked OK; test_mcp_app_last_result returned hasSubmission=true, Action=ok, TextValue='Opened via file entrypoint'.
  ```
- [-] **MCP Tasks (SEP-2663)** (`test mcp task`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Task call completed synchronously (~219ms); clientDeclaredTasksExtension=false.
  ```
- [-] **MCP Skills (SEP-2640)** (`test mcp skills`)
  ```text
  Client: codex-mcp-client (v0.174.0-alpha.17). Client did not declare io.modelcontextprotocol/skills; the diagnostic SKILL.md resource itself was still readable.
  ```

---

## Copilot (VS Ext)

- [ ] **Capabilities** (`test mcp capabilities`)
- [ ] **Progress (Process)** (`test mcp process`)
- [ ] **Elicitation** (`test mcp elicitation`)
- [ ] **MCP App (Dialog UI)** (`test mcp app`)
- [ ] **MCP App Callback** (`gọi test_mcp_app_last_result`)
- [ ] **Logging** (`test mcp logging`)
- [ ] **Sampling** (`test mcp sampling`)
- [ ] **Roots** (`test mcp roots`)
- [ ] **Cancellation** (`test mcp cancellation`)
- [ ] **Annotations ReadOnly** (`test mcp annotations readonly`)
- [ ] **Annotations Destructive** (`test mcp annotations destructive`)
- [ ] **MCP Prompts** (`test_mcp_prompt`)
- [ ] **Resource Static** (`đọc resource test://info`)
- [ ] **Resource Template** (`đọc resource test://echo/hello-mcp`)
- [ ] **Elicitation (URL Mode)** (`test mcp elicitation url`)
- [ ] **Image Content Block** (`test mcp image`)
- [ ] **Output Schema** (`test mcp output schema`)
- [ ] **MCP App (Side Pane / Global)** (`test mcp app pane`)
- [ ] **Audio Content Block** (`test mcp audio`)
- [ ] **Resource Link & Embedded** (`test mcp resource blocks`)
- [ ] **Content Annotations** (`test mcp content annotations`)
- [ ] **Tool Error Handling** (`test mcp error`)
- [ ] **Dynamic List Changed** (`test mcp list changed`)
- [ ] **Completions** (`test mcp completions`)
- [ ] **Resource Subscriptions** (`test mcp subscribe`)
- [ ] **Binary Blob Resource** (`đọc resource test://logo.png`)
- [ ] **Server Instructions** (`test mcp instructions`)
- [ ] **Tool & Resource Icons** (`test mcp icons`)
- [ ] **Elicitation (Advanced)** (`test mcp elicitation advanced`)
- [ ] **Elicitation (URL Error)** (`test mcp elicitation url required`)
- [ ] **Logging SetLevel** (`test mcp logging setlevel`)
- [ ] **Prompt (Multi-Message)** (`test_mcp_prompt_multi`)
- [ ] **MCP App (Extended)** (`test mcp app extended`)
- [ ] **MCP App (File Entrypoint)** (`test mcp app file`)
- [ ] **MCP Tasks (SEP-2663)** (`test mcp task`)
- [ ] **MCP Skills (SEP-2640)** (`test mcp skills`)

---

## ZCode

- [x] **Capabilities** (`test mcp capabilities`)
  ```text
  Client: zcode (v0.18.4). Negotiated protocol 2026-07-28; declares elicitation FORM only (elicitationForm=true, elicitationUrl=false) and extension io.modelcontextprotocol/ui (mimeTypes: ["text/html;profile=mcp-app"]) — MCP App capability declared. Sampling=false, roots=false, no io.modelcontextprotocol/tasks or /skills extension declared. Server MRTR supported (isMrtrSupported=true). Re-run 2026-12-19: identical to the 2026-12-12 result.
  ```
- [x] **Progress (Process)** (`test mcp process`)
  ```text
  Client: zcode (v0.18.4). progressTokenPresent=true (token="21"), notificationsSent=7 over 3 determinate steps (delays 3621/7722/6709ms, elapsedMs=18084). ZCode supplied a progressToken and server notifications/progress were sent. Re-run 2026-12-19.
  ```
- [x] **Elicitation** (`test mcp elicitation`)
  ```text
  Client: zcode (v0.18.4). clientDeclaredCapability=true (form), supported=true. Re-run 2026-12-19 with aP at the screen: action=accept, isAccepted=true, content={"userName":"PhuocLe","confirmFlag":true,"sampleCount":3,"environment":"Dev"}. Form dialog rendered and completed end-to-end on the current build. (2026-12-12 note still valid: an unanswered form blocks the call until the 600s connector deadline; the connection stays alive afterwards.)
  ```
- [x] **MCP App (Dialog UI)** (`test mcp app`)
  ```text
  Client: zcode (v0.18.4). Re-run 2026-12-19: test_mcp_app (title "ZCode dialog 1") opened ui://test-mcp/dialog.html (mimeType text/html;profile=mcp-app) and aP submitted it through the dialog's OK button; the submission carried the textbox, single checkbox and multi-checkbox values, so the iframe dialog rendered and was interactive. ZCode declares io.modelcontextprotocol/ui and renders MCP App dialogs.
  ```
- [x] **MCP App Callback** (`gọi test_mcp_app_last_result`)
  ```text
  Client: zcode (v0.18.4). Re-run 2026-12-19: after aP clicked OK, test_mcp_app_last_result returned hasSubmission=true, Action="ok", TextValue="Hello from ZCode 1", SingleCheckbox=true, MultiCheckboxes=["Option B - Elicitation","Option C - Logging"], SubmittedAtUtc="2026-12-19T01:09:36.7658956Z" (the first poll right after opening the dialog returned hasSubmission=false; the submission arrived via test_mcp_app_submit after the click).
  ```
- [x] **Logging** (`test mcp logging`)
  ```text
  Client: zcode (v0.18.4). sentCount=4 across Debug, Info, Warning, Error (notifications/message sent successfully). currentLoggingLevel=null. Log notifications are host-side; no log lines surfaced into the model context, but the call completed without error. Re-run 2026-12-19.
  ```
- [-] **Sampling** (`test mcp sampling`)
  ```text
  Client: zcode (v0.18.4). clientDeclaredCapability=false, supported=false; InvalidOperationException: "Client does not support sampling." Consistent with initialize result (no sampling capability declared). Re-run 2026-12-19.
  ```
- [-] **Roots** (`test mcp roots`)
  ```text
  Client: zcode (v0.18.4). clientDeclaredCapability=false, supported=false; InvalidOperationException: "Client does not support roots." ZCode does not declare roots/list in client capabilities. Re-run 2026-12-19.
  ```
- [ ] **Cancellation** (`test mcp cancellation`)
- [x] **Annotations ReadOnly** (`test mcp annotations readonly`)
  ```text
  Client: zcode (v0.18.4). test_mcp_annotations_readonly (ReadOnly=true) executed and returned mode="readOnly" (executedAtUtc 2026-12-19T00:54:35Z) with no confirmation step (same ~50ms window as 20 parallel calls). The session ran in ZCode's full-access permission mode (confirmed by aP), so this only shows the tool is not blocked; whether the readOnly hint changes anything in a stricter mode was not tested.
  ```
- [x] **Annotations Destructive** (`test mcp annotations destructive`)
  ```text
  Client: zcode (v0.18.4). test_mcp_annotations_destructive (Destructive=true, OpenWorld=true, safe no-op) executed and returned mode="destructive (no-op)" (executedAtUtc 2026-12-19T00:54:35Z) without any confirmation dialog (same ~50ms window as the parallel batch). The session ran in ZCode's full-access permission mode (confirmed by aP), which approves tool calls automatically, so it is unknown whether the destructiveHint would trigger a prompt in a stricter mode.
  ```
- [ ] **MCP Prompts** (`test_mcp_prompt`)
- [-] **Resource Static** (`đọc resource test://info`)
  ```text
  Client: zcode (v0.18.4). The model has no MCP resource-read path: ZCode exposes no list/read-resource tool in the session toolset, so test://info could not be read by the model. A ResourceLinkBlock for test://info arrives only as inert JSON metadata (see Resource Link & Embedded). The desktop bundle's resource handlers (readMcpResourceForUi / listMcpResourcesForUi) serve the MCP App / plugin UI host bridge, not a user-facing resource browser. Tested 2026-12-19.
  ```
- [-] **Resource Template** (`đọc resource test://echo/hello-mcp`)
  ```text
  Client: zcode (v0.18.4). The model has no MCP resource-read path: ZCode exposes no list/read-resource tool in the session toolset, so the template resource test://echo/hello-mcp could not be read by the model. Tested 2026-12-19.
  ```
- [-] **Elicitation (URL Mode)** (`test mcp elicitation url`)
  ```text
  Client: zcode (v0.18.4). clientDeclaredUrlCapability=false, supported=false; InvalidOperationException: "Client does not support URL mode elicitation requests." ZCode declares FORM elicitation only; failed fast with no hang. Re-run 2026-12-19.
  ```
- [x] **Image Content Block** (`test mcp image`)
  ```text
  Client: zcode (v0.18.4). Returned TextContentBlock + 64x64 teal PNG ImageContentBlock (mimeType: image/png); the image was attached to the model context and rendered (model saw the teal square). Re-run 2026-12-19.
  ```
- [x] **Output Schema** (`test mcp output schema`)
  ```text
  Client: zcode (v0.18.4). Returned valid structuredContent matching outputSchema: {"status":"ok","itemCount":3,"tags":["mcp","outputSchema","structuredContent"],"generatedAtUtc":"2026-12-19T00:54:35.6037498Z"}. Re-run 2026-12-19.
  ```
- [ ] **MCP App (Side Pane / Global)** (`test mcp app pane`)
- [-] **Audio Content Block** (`test mcp audio`)
  ```text
  Client: zcode (v0.18.4). Tool ran without error; TextContentBlock ("Returned a 0.25s 440Hz WAV AudioContentBlock (2044 bytes, mimeType: audio/wav).") reached the model, but the binary AudioContentBlock was omitted — model context shows placeholder "[MCP audio content omitted: audio/wav]" instead of audio media input. Re-run 2026-12-19.
  ```
- [x] **Resource Link & Embedded** (`test mcp resource blocks`)
  ```text
  Client: zcode (v0.18.4). Received ResourceLinkBlock (test://info) serialized as JSON metadata (name/title/icons/uri/description/mimeType, type: resource_link) and inline EmbeddedResourceBlock (test://embedded/sample.txt: "Embedded resource content delivered inline inside CallToolResult."). Note: ResourceLinkBlock is delivered as metadata to the model, not auto-expanded or rendered as clickable link text. Re-run 2026-12-19.
  ```
- [x] **Content Annotations** (`test mcp content annotations`)
  ```text
  Client: zcode (v0.18.4). Received all three TextContentBlocks ([AUDIENCE=USER_ONLY, PRIORITY=1.0], [AUDIENCE=ASSISTANT_ONLY, PRIORITY=0.9], [AUDIENCE=BOTH, PRIORITY=0.5]). ZCode passes all blocks, including AUDIENCE=ASSISTANT_ONLY and USER_ONLY, into the model context without audience filtering. Re-run 2026-12-19.
  ```
- [x] **Tool Error Handling** (`test mcp error`)
  ```text
  Client: zcode (v0.18.4). mode="tool_error" (isError=true) surfaced cleanly to the model as "MCP tool returned an error: Simulated tool execution error (isError: true)..."; mode="protocol_error" (McpProtocolException InvalidParams) surfaced as "Simulated JSON-RPC protocol error (InvalidParams) from test_mcp_error." Both error paths delivered without crashing the connection. Re-run 2026-12-19.
  ```
- [-] **Dynamic List Changed** (`test mcp list changed`)
  ```text
  Client: zcode (v0.18.4). Server-side enable/disable worked (totalToolCount 29→30→29, dynamicToolPresent toggled, notifications/tools/list_changed emitted and confirmed via status action). However, while enabled, test_mcp_dynamic_ping never appeared in the model's callable tool surface — ZCode fixes the MCP tool list at session start and does not refresh it mid-session on list_changed notifications, so the dynamic tool could not be executed without restart. Re-run 2026-12-19.
  ```
- [ ] **Completions** (`test mcp completions`)
- [-] **Resource Subscriptions** (`test mcp subscribe`)
  ```text
  Client: zcode (v0.18.4). test_mcp_counter_bump incremented counter=1 with notificationSent=true, but wasSubscribed=false; ZCode exposes no resources/subscribe path to the model (server has resourcesSubscribe=true). Note: the ZCode bundle contains UI-side subscribe handlers (subscribeMcpResourceForUi) for the MCP App host bridge that were not exercised from the model. Re-run 2026-12-19.
  ```
- [-] **Binary Blob Resource** (`đọc resource test://logo.png`)
  ```text
  Client: zcode (v0.18.4). The model has no MCP resource-read path: ZCode exposes no list/read-resource tool in the session toolset, so the binary blob test://logo.png could not be read by the model. Tested 2026-12-19.
  ```
- [-] **Server Instructions** (`test mcp instructions`)
  ```text
  Client: zcode (v0.18.4). InitializeResult.instructions were not injected into the model context: at session start the system prompt had no MCP Server Instructions section and no [TESTMCP_INSTRUCTIONS_TOKEN=...] text (the token value was only learned afterwards by reading the server source). There is also no resource path for the model to read test://info. Tested 2026-12-19.
  ```
- [ ] **Tool & Resource Icons** (`test mcp icons`)
- [x] **Elicitation (Advanced)** (`test mcp elicitation advanced`)
  ```text
  Client: zcode (v0.18.4). clientDeclaredCapability=true, supported=true, action=accept (isAccepted=true). Re-run 2026-12-19: all 5 advanced form fields returned — contactEmail (format=email) "test@example.com", targetDate (format=date) "2026-12-06", titledSingle (oneOf) "balanced", untitledMulti ["Tools","Resources"], titledMulti (anyOf) ["stdio"].
  ```
- [-] **Elicitation (URL Error)** (`test mcp elicitation url required`)
  ```text
  Client: zcode (v0.18.4). Tool's UrlElicitationRequiredException (-32042) passed through to the model as plain error text "URL-mode elicitation is required before this operation can proceed."; ZCode did not intercept the error code to offer a URL-opening prompt. Re-run 2026-12-19.
  ```
- [-] **Logging SetLevel** (`test mcp logging setlevel`)
  ```text
  Client: zcode (v0.18.4). serverCapabilitiesLogging=true, but configuredLoggingLevel='unset'; ZCode did not send logging/setLevel, server emitted all 4 levels (Debug, Info, Warning, Error). Re-run 2026-12-19.
  ```
- [ ] **Prompt (Multi-Message)** (`test_mcp_prompt_multi`)
- [ ] **MCP App (Extended)** (`test mcp app extended`)
- [ ] **MCP App (File Entrypoint)** (`test mcp app file`)
- [-] **MCP Tasks (SEP-2663)** (`test mcp task`)
  ```text
  Client: zcode (v0.18.4). clientDeclaredTasksExtension=false (server declares io.modelcontextprotocol/tasks but ZCode does not); test_mcp_task (steps=2, delayMs=300) ran synchronously in 618ms via McpTaskExecutionMode.Optional fallback. No background task or task-notification surfaced. Re-run 2026-12-19.
  ```
- [-] **MCP Skills (SEP-2640)** (`test mcp skills`)
  ```text
  Client: zcode (v0.18.4). Server declares io.modelcontextprotocol/skills and exposes the skill package test-mcp-diagnostic, but ZCode declares no skills extension, the skill was not listed in the model's available skills, and there is no skill:// read path to the model — the skill could not be loaded. Tested 2026-12-19.
  ```
