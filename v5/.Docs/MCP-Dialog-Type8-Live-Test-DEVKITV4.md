# DevKit MCP · Kiểm thử live Dialog type 8 trên DEVKITV4

**Dành cho AI chạy kiểm thử P4 → P8.** Mục tiêu là thu bằng chứng để đề xuất mở từng khả năng của `manage_ui(resource="dialog")`. Chưa có kết quả live nào trong tài liệu này. Mỗi lần chạy phải có mã lần chạy riêng và báo cáo riêng. Giữ nguyên runbook làm mẫu.

[Điều kiện và giới hạn](#scope) · [Chuẩn bị](#setup) · [Đọc đối chứng](#observe) · [P4](#p4) · [P5](#p5) · [P6](#p6) · [P7](#p7) · [P8](#p8) · [Xử lý sự cố](#failure) · [Quyết định phát hành](#decision) · [Mẫu bàn giao](#report)

<a id="scope"></a>
## 1. Đọc trước khi gọi công cụ

Đọc [AGENTS.md](../AGENTS.md), [kế hoạch và kết quả offline](MCP-Dialog-Type8-Implementation.md), [hướng dẫn đóng gói](../DynamicsCrm.DevKit.Cli/Mcp/Resources/Instructions/instructions_for_dialogxml.md), [router](../DynamicsCrm.DevKit.Cli/Mcp/Tools/Dialog/DialogOperations.cs) và [test](../DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageDialog/). Phạm vi duy nhất là native `systemform.type = 8` trên org sau.

| Thuộc tính | Giá trị phải xác nhận lại bằng MCP |
|---|---|
| Org | DEVKITV4, tên hiển thị có thể có emoji |
| Host | `dynamics-crm-devkit-v4.crm.dynamics.com` |
| Org unique name | `unq82131d861aa7f011870600224806e` |
| Connection | Chọn đúng group bằng `get_context`. Ghim selector cho cả lần chạy. Không suy từ tên instance hoặc màu banner |
| Solution đích | Một solution unmanaged **riêng cho thử nghiệm**, đã được aP cho phép. Đọc đúng unique name, GUID, publisher prefix và LCID. Không dùng Default, Active, solution Dataverse Dialog Builder hay solution chứa ví dụ đang dùng |

### Bắt đầu nhanh

1. Hoàn tất mục 2, ghi build và phạm vi được duyệt. Nếu chỉ có bản khóa, chạy các ca validate của P4–P7, kiểm tra read-only của P8 khi có fixture phù hợp và xuất báo cáo mục 11. Không cần chờ quyền ghi để thu các bằng chứng này.
2. Khi có bản thử và đủ quyền, lấy baseline mục 3. Chạy từng phase theo thứ tự, đánh dấu từng ca trước khi sang ca phụ thuộc. Nếu có lỗi, áp dụng mục 9. Chỉ tiếp tục phần độc lập không làm thay đổi bằng chứng đang điều tra.
3. Tạo một bảng ánh xạ ký hiệu → giá trị thật cho mỗi run. Giữ nguyên đầu vào đã gửi và kết quả thô ở nơi lưu nội bộ. Trước mỗi write, kiểm tra lại host, solution, ID hoặc tên mới và phạm vi cho phép. Không chạy hàng loạt các khối JSON trong tài liệu.

### Hai mức thực thi

1. **Bản công khai đang khóa.** `CreateVerified=false` chặn cả `create` và `publish`. `EditVerified=false` chặn cả `update` và `undo` trước khi resolve kết nối. Chỉ chạy preflight, đọc, validate, các ca âm không ghi và phép thử khóa bên dưới. Ghi `BLOCKED_BUILD` cho ca cần ghi. Tiếp tục các ca đọc độc lập ở P5–P8.
2. **Bản thử nghiệm được duyệt.** Muốn chứng minh ghi thật, cần aP chỉ định phạm vi ghi và một instance thử nghiệm cô lập cho DEVKITV4 đi qua chính router, [DialogWriter](../DynamicsCrm.DevKit.Cli/Mcp/Tools/Dialog/DialogWriter.cs), [DialogEdit](../DynamicsCrm.DevKit.Cli/Mcp/Tools/Dialog/DialogEdit.cs) và policy hiện hành. Cần biết build/SHA, phạm vi được mở thử, cách quan sát SDK và đọc draft. Ghi lại khác biệt của bản thử với bản dự kiến phát hành. Nếu thiếu, bàn giao đúng phần thiếu. Tài liệu này không cấp quyền thay gate hoặc chạm org.
3. **Không tự sửa cờ, tái publish CLI, bỏ dry-run, thêm tham số mở khóa, gọi writer qua reflection, dùng `manage_data`, generic `form`, Web API ghi hoặc sửa trực tiếp solution để vượt router.** Một thử nghiệm SDK riêng chỉ chứng minh khả năng nền tảng. Cần gọi lại qua DevKit MCP để chứng minh sản phẩm. Không dùng `PublishAllXml`, không thay đổi form có sẵn, vai trò, dữ liệu nghiệp vụ hoặc launcher đang dùng.
4. Dùng quyền đã được aP cấp trong phiên. Kiểm tra riêng quyền tạo dialog, publish đúng ID, tạo/publish JS hoặc HTML, chạy client, thử concurrency và dọn artifact. Nếu thiếu một quyền, ghi `BLOCKED_SCOPE` cho phần đó. Không tự mở rộng quyền. Không yêu cầu lại quyền đã rõ.

**Điểm cần báo cho tác giả bản thử.** Hiện chỉ có hai cờ chung. P6 và P7 chưa có cờ theo loại control, adapter hoặc factor. Mở `CreateVerified` có thể cho phép toàn bộ spec compiler chấp nhận. Chỉ đề nghị phát hành một phần nếu server từ chối các phần chưa được chứng minh trên mọi đường ghi, kể cả publish, update và undo. `canApply` phải phản ánh cùng giới hạn. Không thể thu hẹp phạm vi chỉ bằng prompt.

<a id="setup"></a>
## 2. Preflight bắt buộc cho mỗi instance

### 2.1 Ghim danh tính và bản chạy

Các khối JSON dưới đây là **đối số tool**. Thay `{{...}}` bằng giá trị đã xác minh. Chuỗi đứng riêng như `"{{S4}}"` phải được thay bằng **object**, không stringify. Thay `"{{LCID}}"` bằng số nguyên, `expected_version` luôn là chuỗi. Dùng serializer khi điền path, XML, giá trị có dấu nháy. Tạo XML bằng API XML hoặc escape giá trị trước khi đưa vào FetchXML. Không gửi mẫu còn placeholder. Gọi từng bước, kiểm tra kết quả rồi mới chuyển bước.

`get_context`. Lệnh đầu liệt kê group, lệnh sau kiểm tra kết nối thực tế.

```json
{"action":"connections"}
```

```json
{"action":"whoami","env":"{{ENV}}"}
```

- Ghi UTC, host, org unique name, organization/environment ID có thể đọc được, Dataverse version, danh tính đã ẩn thông tin cá nhân, role trực tiếp, impersonation, policy dry-run, MCP process ID nếu có, DevKit version/build/assembly SHA-256. Kiểm tra maker có System Administrator theo policy của writer. Tách user cuối với quyền tối thiểu ở P5. Ghi riêng app, UCI build, trình duyệt, locale, múi giờ, thiết bị và factor.
- Đối chiếu với manifest đúng **bản đang thử**. Bản CLI công khai tham chiếu `4.44.44.44`, build `19.12.2026 12:38:15`, assembly SHA-256 `D876583AFCA53DA9865B327FC6593F6B2705CDE47555CC12CF75CD074E91F6CA`. Một bản thử có thể mang cùng version và SHA khác. Không dùng riêng `devkit --version` để nhận diện process MCP.
- Kiểm tra catalog thực tế của client. Cần `manage_ui.resource=dialog`, `action=validate`, `payload.spec`. Kiểm tra `scaffold_dialog` qua prompts/list nếu client hỗ trợ, `schema://dialogxml` qua resources/read và đọc guide bằng `read_instruction`. `scaffold_dialog` là prompt, không phải tool. Nếu schema tool vẫn cũ, đối chiếu SHA và báo `BLOCKED_BUILD`. Chỉ refresh/reconnect khi được phép, sau đó ghim lại identity. Không restart trong chuỗi update → undo.
- Khi đổi kết nối, build, tài khoản hay workspace, chạy lại preflight. Nếu sai org hoặc không xác minh được host và unique name, dừng mọi ca live. Không fallback sang group khác.

`read_instruction` không nhận `env`. Mỗi lần gọi tối đa bốn section.

```json
{"name":"docs://instructions_for_dialogxml","section":"spec,controls,events,parameters"}
```

Đọc tiếp `validate,create,publish,update_undo`, `lookup,wizard,pcf` và `diagnostics,limitations,client_example`. Kiểm tra schema khớp [DialogType8.xsd](DialogType8.xsd) theo bản chạy. Nếu chỉ có client không hỗ trợ prompts/resources, ghi phần thiếu riêng, tiếp tục qua tool khi schema tool cho phép.

### 2.2 Chọn solution và lập danh sách artifact

Dùng `query_data` với `mode="fetchxml"`. Mẫu đầu trả về đúng một solution và publisher. Mẫu sau trả về LCID base. Không dùng locale của maker để điền LCID.

```json
{"env":"{{ENV}}","mode":"fetchxml","query":"<fetch top='2'><entity name='solution'><attribute name='solutionid'/><attribute name='uniquename'/><attribute name='ismanaged'/><filter><condition attribute='uniquename' operator='eq' value='{{SOL}}'/></filter><link-entity name='publisher' from='publisherid' to='publisherid' alias='pub'><attribute name='customizationprefix'/></link-entity></entity></fetch>"}
```

```json
{"env":"{{ENV}}","mode":"fetchxml","query":"<fetch top='2'><entity name='organization'><attribute name='organizationid'/><attribute name='languagecode'/></entity></fetch>"}
```

- `SOL` là unique name, `SID` là solutionid, `PX` là publisher prefix, `LCID` là số nguyên dương. Nếu managed, publisher thiếu hoặc có kết quả mơ hồ, không ghi. Không tự tạo solution.
- Tạo `RUN` từ thời gian UTC và hậu tố ngẫu nhiên chữ thường/số. Đặt `STEM = <px>_d8_<run>`, ví dụ giả định `lab_d8_2612190930a7`. Chỉ dùng ký tự `[a-z0-9_]`, bắt đầu bằng chữ. Mỗi tên ≤ 200 ký tự, display name ≤ 100. Dùng `<stem>_p4`, `<stem>_hold`, `<stem>_p5`, `<stem>_p6_lookup`, `<stem>_p7_phone`, `<stem>_p8`… Ghi inventory trước khi tạo từng tên và đường dẫn JS. Không dùng lại ID, GUID view, tên JS hoặc solution trong tài liệu mẫu.
- Lưu bằng chứng tại thư mục riêng của run, ví dụ `%TEMP%/devkit-dialog-live/<run>/`, ngoài Git. Không ghi token, connection string, nội dung .env, URL đăng nhập, dữ liệu cá nhân hoặc XML của form ngoài phạm vi. Giữ bản sao lưu gốc của P8 ngay tại path server trả về. Nhật ký chia sẻ chỉ chứa alias, hash và đường dẫn đã che phần riêng tư.

### 2.3 Xác nhận khóa trên bản công khai

Sau khi xác nhận đúng bản public, gọi `manage_ui` với mẫu sau cho mỗi action `create`, `publish`, `update`, `undo`. Cố tình không có input ghi hợp lệ.

```json
{"resource":"dialog","action":"create","env":"{{ENV}}"}
```

Mong đợi lỗi chứa `D8_RELEASE_GATE` và không thay đổi dữ liệu. Nếu chỉ có lỗi client từ enum/schema hoặc lỗi tham số, chưa chứng minh router đã chặn. Lưu phản hồi và kiểm tra lại build. Với bản thử, chỉ kiểm tra các action được mở theo phạm vi duyệt. `publish:false` vẫn ghi draft. `dry-run` là policy khi khởi động, không có khóa JSON cho từng call.

<a id="observe"></a>
## 3. Đọc đối chứng và quy tắc kết luận

Cho mỗi ID và mỗi thao tác, lưu `before`, `request`, `result`, `after` và thời gian UTC. Lưu cả `isError`, `structuredContent`, status, summary, diagnostics và correlation ID nếu có. Kiểm tra cả lỗi nghiệp vụ khi transport thành công.

| Ký hiệu | Đọc gì | Cách dùng |
|---|---|---|
| L | `manage_ui` list theo solution và tên | Ghi `items`, `hasMore`. Lặp với `continuation_token` và giữ nguyên bộ lọc. List dùng contains nên cần so chính xác |
| P | Published theo ID | `manage_ui` detail với `include_formxml=true` và `query_data` đối chiếu bản đọc thường. Cả hai đều không phải phép đọc draft |
| D | Draft theo cùng ID hoặc unique name | Cần quan sát độc lập `RetrieveUnpublishedMultipleRequest` với filter `type=8` qua chức năng đọc/trace được duyệt của bản thử. Lưu số dòng, id, raw RowVersion, versionnumber, thuộc tính và XML/digest. Đọc cả trước và sau publish |
| M | Membership | Query `solutioncomponent` với `objectid=FID`, `componenttype=60`, `solutionid=SID`. Xác minh association thật dù receipt báo đã thêm |
| T | Lệnh SDK và tác dụng phụ | Trace đã lọc secrets, số lần Create, AddSolutionComponent, Update, PublishXml, nội dung target, lỗi và readback. Một success từ SDK chưa chứng minh UI hoạt động |
| C | Client thực | Mở theo unique name, lưu ảnh hoặc video đã ẩn dữ liệu, timeline sự kiện, input và output caller, lỗi console và danh sách request ghi ngoài dự kiến |

**Giới hạn hiện tại.** `detail` chỉ dùng đường đọc thường. `validate` đọc cả hai phía để phát hiện conflict nhưng không công khai hai snapshot. Không tự thêm `draft=true`. Khi không có observer được duyệt, ghi `BLOCKED_OBSERVATION` cho kết luận cần D/T. Tránh tạo draft không có đường kiểm chứng hoặc phục hồi. Không lấy `componentstate` đơn lẻ, cache UI, `isAddToSolution` hay hai lần đọc P làm bằng chứng D.

### Mẫu truy vấn

`manage_ui` cho L và P. Dùng `name` là unique name thay cho `id` trong detail nếu cần. Không gửi đồng thời hai selector. Không gửi `solution_name` cho detail.

```json
{"resource":"dialog","action":"list","env":"{{ENV}}","name":"{{STEM}}","solution_name":"{{SOL}}","payload":{"include_managed":true,"max_records":50}}
```

```json
{"resource":"dialog","action":"detail","env":"{{ENV}}","id":"{{FID}}","payload":{"include_formxml":true,"include_spec":true}}
```

`query_data` kiểm tra xung đột tên trên toàn org. Không lọc managed, type hoặc solution ở bước này. Chỉ được tạo khi không có kết quả và D cũng chưa có tên này. Lỗi đọc, nhiều dòng hoặc kết quả thiếu trang không có nghĩa là tên trống.

```json
{"env":"{{ENV}}","mode":"fetchxml","query":"<fetch top='2'><entity name='systemform'><attribute name='formid'/><attribute name='type'/><attribute name='uniquename'/><attribute name='ismanaged'/><filter><condition attribute='uniquename' operator='eq' value='{{UN}}'/></filter></entity></fetch>"}
```

`query_data` cho P và M. Nếu trường của môi trường khác schema, xác minh bằng `inspect_metadata` rồi ghi rõ trường nào không quan sát được.

```json
{"env":"{{ENV}}","mode":"fetchxml","detail_level":"full","query":"<fetch top='2'><entity name='systemform'><attribute name='formid'/><attribute name='type'/><attribute name='name'/><attribute name='uniquename'/><attribute name='description'/><attribute name='objecttypecode'/><attribute name='ismanaged'/><attribute name='iscustomizable'/><attribute name='formactivationstate'/><attribute name='versionnumber'/><attribute name='componentstate'/><filter><condition attribute='formid' operator='eq' value='{{FID}}'/></filter></entity></fetch>"}
```

```json
{"env":"{{ENV}}","mode":"fetchxml","query":"<fetch top='2'><entity name='solutioncomponent'><attribute name='solutioncomponentid'/><attribute name='objectid'/><attribute name='solutionid'/><attribute name='componenttype'/><filter><condition attribute='componenttype' operator='eq' value='60'/><condition attribute='objectid' operator='eq' value='{{FID}}'/><condition attribute='solutionid' operator='eq' value='{{SID}}'/></filter></entity></fetch>"}
```

### So sánh XML và kết quả

Trong [McpToolResults](../DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/McpToolResults.cs), `Blocked` có thể trả `isError=false`, `status=blocked`, `executed=false`. `Partial` có thể trả `isError=true` sau khi server đã ghi. Luôn kiểm tra `writeState`, `formId`, `backupPath`, `readback` và quan sát lại trước khi kết luận. Không retry tự động với mutation.

- Chỉ schema-validate inner `<form>`. Ghi hash XML gốc riêng. So preview và create theo cây XML sau khi ánh xạ nhất quán GUID cấu trúc sinh mới, kể cả `forControl`. Không bỏ qua classid, metadata GUID, handler, tham số, thứ tự, LCID, nội dung nhãn hoặc tham chiếu. Trong cùng một lần ghi so XML gửi SDK và đọc lại **giữ nguyên mọi GUID**. Ghi diff chuẩn hóa của server. Đối chiếu với `DialogCompiler.Normalize` và `DialogRecords.Digest`.
- `version` và `digest` lấy từ receipt hoặc đúng snapshot server. Digest không phải SHA của riêng chuỗi XML. `version` có thể fallback sang `versionnumber`. P8 phải chứng minh SDK `Entity.RowVersion` thật. Không tự chuyển đổi ETag, lấy version của P dùng cho D khi chưa so, hoặc tự tính một digest để ép publish.
- `validate` có thể trả `valid=true` dù thiếu JS hoặc có conflict. Ca dương phải có `status=preview`, `valid=true`, đúng layout, `unresolved=[]`, không lỗi, `truncated=false`. Bản public kỳ vọng `canApply=false` và `D8_RELEASE_GATE` mức info. Bản thử mở đúng nhánh cần `canApply=true` trước khi ghi. Ghi rõ mọi sai khác. `runtimeVerified=false` là giá trị cố định trong receipt, không được tự đổi.
- Với ca bị chặn, đối chiếu trước/sau P, D, M, T và số file backup khi liên quan. Lỗi từ client, role, thiếu thuộc tính hoặc gate không thay thế phép thử lỗi chuyên biệt. Mọi ca âm có rủi ro ghi nếu kiểm soát lỗi chỉ chạy trên ID tổng hợp nằm trong phạm vi đã duyệt.

<a id="p4"></a>
## 4. P4 · Tạo, phân biệt draft và publish đúng ID

**Mục tiêu** là xác định Dataverse lưu gì và có thực sự publish riêng dialog hay không. Tham chiếu [DialogRecords](../DynamicsCrm.DevKit.Cli/Mcp/Tools/Dialog/DialogRecords.cs), [DialogPlan](../DynamicsCrm.DevKit.Cli/Mcp/Tools/Dialog/DialogPlan.cs) và [DialogCreateTests](../DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageDialog/DialogCreateTests.cs).

### P4.1 · Mẫu tối thiểu không phụ thuộc JS

`S4` là object `payload.spec` sau khi điền giá trị. Dùng `UN=<stem>_p4`. Gọi `manage_ui`.

```json
{
  "env": "{{ENV}}",
  "resource": "dialog",
  "action": "validate",
  "solution_name": "{{SOL}}",
  "name": "D8 {{RUN}} P4",
  "payload": {
    "include_formxml": true,
    "spec": {
      "version": 1,
      "unique_name": "{{UN}}",
      "lcid": "{{LCID}}",
      "description": "DEVKITV4 D8 {{RUN}} P4",
      "header": [{"kind":"label","id":"{{PX}}_title","label":"Kiểm thử D8 {{RUN}}","title":true}],
      "tabs": [{"name":"tab_main","sections":[{"name":"section_main","controls":[
        {"kind":"text","id":"{{PX}}_note","label":"Ghi chú & kiểm tra","max_length":100}
      ]}]}]
    }
  }
}
```

Kỳ vọng 1 tab, 2 control, 0 event, 0 parameter. Kiểm tra riêng prefix sai, LCID khác base, solution không tồn tại, tên trùng và JS không tồn tại ở P5. Kỳ vọng lần lượt `D8_PREFIX`, `D8_LANGUAGE`, `D8_SOLUTION`, `D8_CONFLICT`, `D8_WEBRESOURCE_MISSING`. Nếu cần case trùng khi chưa có draft mới, dùng validate với tên type 8 đã quan sát và không gọi create.

### P4.2 · Ma trận thao tác

1. **Policy.** Trên instance thử có startup dry-run và cùng org, dùng spec hợp lệ. Validate báo `D8_DRY_RUN`, create bị suppress, status `not_executed`. Nếu gate chặn sớm thì chưa test được dry-run. Với tài khoản maker không đủ quyền đã được cấp để thử, validate báo `D8_ROLE`, write bị chặn, không có mutation. Không tự đổi quyền. Kiểm tra điều tương tự cho publish và P8 khi được mở thử.
2. **Đối chứng chưa publish.** Dùng cùng mẫu đổi tên và unique name thành `<stem>_hold`. Validate, tạo `publish=false` theo mẫu dưới. Chứng minh D tồn tại và P chưa có nội dung đó. Giữ nguyên đối chứng qua các lần publish. Nếu môi trường không phân biệt được hai đường đọc, cần một thay đổi chờ publish chuyên dùng do chủ sandbox chuẩn bị và observer có khả năng phân biệt. Không dùng pending work của người khác.
3. **Tạo A.** Chạy lại kiểm tra trùng và validate ngay trước khi tạo. Gọi đúng một lần với `S4`. Ghi ID thật trả về, không đưa ID vào create.

```json
{"resource":"dialog","action":"create","env":"{{ENV}}","solution_name":"{{SOL}}","name":"D8 {{RUN}} P4","payload":{"spec":"{{S4}}","publish":false}}
```

4. **Đọc ngay.** Mong đợi `created_unpublished`, `formType=8`, `formId` khác GUID rỗng, `publishRequested=false`, `published=false`, `readback=draft_match`. D có đúng ID, `ismanaged=false`, `iscustomizable.Value=true`, version và digest. Ghi objecttypecode thực tế kể cả null, activation, componentstate, description, introducedversion nếu đọc được. Đối chiếu M và T. Một Create, đúng một đường thêm vào solution với component 60, không PublishXml. Không gửi formid, objecttypecode, solutionid hay formjson trong entity tạo. Nếu P đã chứa nội dung giống D, ghi nhận thay vì kết luận draft-only.
5. **Âm trước publish.** Gọi lại create cùng tên trên bản thử đã được phép kiểm tra duplicate. Mong đợi blocked do conflict, không tạo dòng thứ hai. Với publish thử một lần sai version và một lần sai digest, giữ trường còn lại đúng. Kiểm tra cả hai bị chặn trước SDK publish và đối chứng còn nguyên. Không thử trên ID có sẵn ngoài lần chạy.
6. **Publish A.** Lấy `FID`, `D_VERSION`, `D_DIGEST` từ receipt draft đã xác minh. Không gửi `name`, `solution_name`, `spec` hoặc `publish` cho action này. Kiểm tra client gửi được `expected_digest` dù bản hiện tại chưa liệt kê key này trong input schema. Nếu client loại bỏ key, ghi lỗi hợp đồng.

```json
{"resource":"dialog","action":"publish","env":"{{ENV}}","id":"{{FID}}","payload":{"expected_version":"{{D_VERSION}}","expected_digest":"{{D_DIGEST}}"}}
```

7. **Xác minh publish.** T phải có duy nhất một `PublishXmlRequest` với XML sau, GUID định dạng D, không có dấu ngoặc. Mong đợi `status=published`, `published=true`, `readback=published_match`. Requery P, D, M của A và đối chứng. A đúng XML, ID và solution. Đối chứng vẫn chờ publish. Nếu SDK báo thành công nhưng P không đổi, hoặc đối chứng cũng được publish, P4 chưa đạt. Kiểm tra UCI trên mẫu có handler ở P5.

```xml
<importexportxml><dialogs><dialog>{{FID}}</dialog></dialogs></importexportxml>
```

8. **Publish tự động.** Lặp với tên mới và `publish=true`, có thể dùng ca P5.1 nếu cùng build và đủ quyền. Mong đợi `created`, `published=true`, `published_match`, M và T đúng thứ tự Create → association → đọc D → publish đích → đọc P. Nếu thử được suppression theo scope của server, đối chiếu thêm `publishRequested=true` nhưng `published=false` và không có PublishXml. Không bịa payload cho `PublishHelper.SuppressPublish()`. Ghi rõ phần nào chỉ có bằng chứng unit test.

**Điều kiện đạt P4.** ID do server cấp, D/P phân biệt được, component 60 đúng solution, publish độc lập và tự động đúng đích, đối chứng không đổi, role/dry-run/duplicate/drift bị chặn. Ghi riêng RowVersion và giới hạn atomicity giữa process. Khi chưa có bằng chứng `IfRowVersionMatches`, giữ P8 đóng. Nếu chưa thể chặn race trên đường định phát hành, ghi rủi ro và giữ đường đó đóng.

<a id="p5"></a>
## 5. P5 · Từ một prompt đến kết quả thật trong UCI

**Điều kiện** cần P4 cho phần ghi, thư viện và caller đã duyệt, người có thể thao tác UCI. Có thể kiểm tra prompt và validate ngay trên bản khóa. Nguồn chuẩn gồm [fixture tiếng Việt](../DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageDialog/Fixtures/request.json), [JS đã test](../DynamicsCrm.DevKit.Cli/Mcp/Resources/Instructions/instructions_for_dialogxml.md) và [ca kiểm thử client](../DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageDialog/DialogClientContractTests.cjs).

### P5.1 · Chuỗi hành động cần lưu

1. Dùng `prompts/get` cho `scaffold_dialog` với argument `request` bên dưới nếu client hỗ trợ. Lưu prompt, output và chuỗi tool calls. AI nhận prompt phải tự xây dựng spec trước khi đối chiếu fixture. Chạy thêm bản dịch tiếng Anh ở mức preview, so ngữ nghĩa và không ghi lần thứ hai.

> Trên DEVKITV4, trong solution {{SOL}}, thiết kế native Dialog “Lý do từ chối” với tên duy nhất {{UN5}}. Có tiêu đề, ô nhiều dòng bắt buộc tối đa 500 ký tự, nút Xác nhận và Hủy. Trả lý do đã trim qua một SafeString output, hủy thì không có kết quả. Không cập nhật bản ghi. Dùng thư viện {{JS5}}. Trước tiên chỉ validate và cho xem XML cùng phần phụ thuộc.

2. Tạo `S5` từ `payload.spec` của fixture sau khi đối chiếu. Đổi `unique_name` thành `<stem>_p5`, LCID, prefix của ID và parameter `all_*`, tất cả target và tên thư viện thành `<px>_/d8/<run>/reason.js`. Giữ tab/section, `direction=out` và handler `AllReject.confirm`, `AllReject.cancel`. Thay những tên tương ứng cả trong bản JS cục bộ, kể cả unique name mà `openDialog` nhận. Không trỏ tới `all_/dialogs/reject.js` của ví dụ. Kỳ vọng 1 tab, 4 control, 2 event, 1 parameter.
3. `manage_assets` list theo tên chính xác sau khi lọc kết quả. Xác nhận chưa có JS mới. Validate giống P4 với `S5`. XML có thể hợp lệ nhưng phải báo `D8_WEBRESOURCE_MISSING`, `canApply=false` và không phát sinh file server, JS hay dialog. Dùng resource thử sai loại có sẵn chỉ để validate, kỳ vọng `D8_WEBRESOURCE_TYPE`.
4. Chuẩn bị bản JS từ block `AllReject` ở `client_example`. Lưu hash và kiểm tra không có ghi nghiệp vụ. Nếu được phép tạo và publish resource mới thì dùng hai mẫu dưới. `manage_assets.create` có tác dụng publish riêng. Dùng `detail` với GUID thật để xác nhận type 3, tên, nội dung, hash và membership solution của JS (component 61). Không overwrite nếu trùng. Cấp quyền upload JS không ngầm cấp quyền sửa ribbon hoặc command bar.

```json
{"resource":"webresource","action":"list","env":"{{ENV}}","name":"{{JS5}}","payload":{"include_managed":true,"max_records":20}}
```

```json
{"resource":"webresource","action":"create","env":"{{ENV}}","name":"{{JS5}}","solution_name":"{{SOL}}","payload":{"type":"js","display_name":"D8 {{RUN}} reason","file_path":"{{LOCAL_JS_ABSOLUTE_PATH}}"}}
```

5. Validate lại cùng spec. Xác nhận chẩn đoán cũ biến mất, dependency khớp và không có ID giả. Với bản thử đủ quyền, thực hiện yêu cầu tạo thật đúng một lần. Gọi `manage_ui` rồi làm kiểm tra P/D/M/T và đối chứng như P4.

```json
{"resource":"dialog","action":"create","env":"{{ENV}}","solution_name":"{{SOL}}","name":"Lý do từ chối","payload":{"spec":"{{S5}}","publish":true}}
```

### P5.2 · Mở dialog thật

Dùng caller thử đã duyệt trong app model-driven. Thư viện phải được nạp ở phía gọi và handler phải được nạp trong dialog. Gọi `AllReject.open()` từ caller hoặc kiểm tra trực tiếp lời gọi tương đương `Xrm.Navigation.openDialog(uniqueName, {position:1,width:560,height:340}, {})`. Thu riêng response thô đã che dữ liệu, `response.parameters[outputName]` và kết quả trả về từ wrapper. Chạy trên maker và ít nhất một user cuối đại diện có quyền tối thiểu. Không cấp thêm quyền để làm cho test pass.

| Ca | Thao tác | Bằng chứng đạt |
|---|---|---|
| C1 | Mở theo unique name, mở lại sau đóng | Đúng tiêu đề, Unicode, textarea, required, hai nút và đúng bản JS. Không có lỗi thiếu handler |
| C2 | Rỗng, toàn khoảng trắng, 501 ký tự ASCII | Không có kết quả sai. Ghi rõ client chặn nhập, cắt ở 500 hay báo lỗi. Nếu không thể gửi 501 thì đánh dấu phần bảo vệ handler chỉ có test stub |
| C3 | Đúng 500 ký tự ASCII, sau đó `  Lý do & 🧑  ` | Trả 500 ký tự và chuỗi Unicode đã trim tương ứng. Output đúng parameter và kiểu. Một click chỉ đóng một lần |
| C4 | Nhập sẵn rồi Hủy, sau đó đóng bằng X | Caller không nhận giá trị cũ hay lệnh nghiệp vụ. Ghi rõ null, missing hoặc rejected promise thực tế, cách wrapper xử lý |
| C5 | Nhấn đúp, mở lại sau hủy, hai lần gọi liền nhau nếu client cho phép | Không trùng handler, không rò output hoặc nhận kết quả cũ. Ca không tái hiện được ghi riêng |
| C6 | Kiểm tra promise bị từ chối, thư viện thiếu và API không có | Dùng stub cho lỗi cưỡng bức. Nếu gặp thật ghi lỗi, client/version và `UNSUPPORTED`, không đổi sang custom page |
| C7 | So request trước/sau trên cả hai role | Không có ghi bản ghi, assign, gửi email, upload hoặc thay đổi command ngoài phạm vi |

**Điều kiện đạt P5.** Bằng chứng từ prompt → validate thiếu JS → JS đã duyệt → validate lại → tạo một lần → P/D/M/T → hai phiên UCI. Thành công của maker không suy ra thành công của end user. Nếu chỉ có MCP, bàn giao nguyên ID, unique name, build, caller và checklist cho người thao tác client. Giữ `BLOCKED_CLIENT` cho kết luận runtime.

<a id="p6"></a>
## 6. P6 · Loại dữ liệu, metadata và wizard

Tham chiếu [DialogValues](../DynamicsCrm.DevKit.Cli/Mcp/Tools/Dialog/DialogValues.cs), [DialogSpec](../DynamicsCrm.DevKit.Cli/Mcp/Tools/Dialog/DialogSpec.cs), [DialogAdvancedTests](../DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageDialog/DialogAdvancedTests.cs) và [DialogChoiceTests](../DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageDialog/DialogChoiceTests.cs).

**Quy trình chung P6/P7.** Clone `S4`, đổi tên mới cho từng ca dương. Thay toàn bộ `tabs[0].sections[0].controls[0]` bằng control đang thử. Không mang `max_length` sang loại không nhận nó. Thêm input/output, footer, event và script thử đã duyệt khi cần quan sát. Xác nhận thuộc tính/kiểu đi từ caller đến control và quay về caller. Ca âm chạy validate trên bản sao. Mỗi ca dương đủ quyền chạy validate → create với `publish=true` → P/D/M/T → C. Với control không hỗ trợ projection lossless, không giả định standalone publish hoặc update sẽ chạy được. Không dùng một form phức tạp để suy ra mọi control đều đạt.

### P6.1 · Lookup

`query_data` cho từng entity. Dùng GUID thực trả về, không copy GUID từ Builder. Kiểm tra thêm `systemform` nếu được phép để đối chiếu profile Open.

```json
{"mode":"fetchxml","env":"{{ENV}}","query":"<fetch top='30'><entity name='savedquery'><attribute name='savedqueryid'/><attribute name='name'/><attribute name='returnedtypecode'/><attribute name='querytype'/><attribute name='statecode'/><filter><condition attribute='returnedtypecode' operator='eq' value='systemuser'/><condition attribute='statecode' operator='eq' value='0'/><condition attribute='querytype' operator='in'><value>0</value><value>64</value></condition></filter></entity></fetch>"}
```

Mẫu control. Nếu không có view thứ hai, dùng một view và ghi phần nhiều view còn thiếu.

```json
{
  "kind":"lookup","id":"{{PX}}_owner","label":"Người hoặc nhóm",
  "targets":[
    {"entity":"systemuser","default_view":"{{USERS}}","available_views":["{{USERS}}","{{USERS2}}"]},
    {"entity":"team","default_view":"{{TEAMS}}"}
  ],
  "disable_view_picker":false,"disable_quick_find":false,"disable_mru":true,
  "auto_resolve":false,"use_main_form_dialog_for_create":false,"use_main_form_dialog_for_edit":false
}
```

- So `TargetEntities/TargetEntity/DefaultViewId` và `EntityLogicalName` từng target. `AvailableViewIds` dùng target đầu tiên, mặc định đứng đầu, GUID có ngoặc nhọn, phân tách dấu phẩy. Kiểm tra các flag trong XML và trên UI. Thử riêng tên view không mơ hồ và ID, querytype 64 và 0. Không thực hiện tạo/sửa bản ghi từ lookup.
- Chọn, đổi user ↔ team, xóa, hủy, mở lại. Lưu dạng trả về thực, GUID và logical name đã che danh tính. Không gọi Assign. Dùng user/nhóm dành cho thử nghiệm.
- Thử view không tồn tại, sai entity, không active hoặc trùng tên nếu có sẵn → `D8_VIEW`, không trả GUID giả. Thử thiếu default trong danh sách, trùng GUID, trùng target → lỗi spec. Không vô hiệu hóa view thật để tạo ca âm.

### P6.2 · Choice và giá trị

Mẫu control động, cần bổ sung event riêng vào `spec.events` và handler đã triển khai. Dữ liệu options trong spec không tự sinh JS.

```json
{"kind":"choice","id":"{{PX}}_mode","label":"Chế độ","source":{"mode":"dynamic","initializer":"Lab.load","options":[{"value":0,"label":"Tôi"},{"value":1,"label":"Khác"}]},"default_value":0}
```

```json
{"name":"onload","function":"Lab.load","library":"{{JS6}}"}
```

| Nhóm cần chấm riêng | Ca dương và điều phải thấy | Ca âm hoặc giới hạn |
|---|---|---|
| Local và global | Dùng `inspect_metadata` đối chiếu column và option set. `source` local có `entity,column`, global có `name`. XML dùng đúng `OptionSetName` từ metadata, giá trị và nhãn khớp org | Nhầm local/global, sai column/type, option lạ phải bị chặn hoặc ghi thiếu metadata. Không ghép tên đoán |
| Dynamic | Empty GUID trong `OptionSetId`, không đồng thời có `OptionSetName`. Trace addOption → setValue → bind onchange. Giá trị 0 còn nguyên, mở lại không thêm trùng | Bỏ onload, sai initializer, trùng value, default ngoài tập |
| `checkbox`, `boolean_select` | Thử cả false và true, nguồn đúng hai giá trị 0/1. Ghi kiểu output thực, phân biệt false, 0, null | Từ chối tập không phải nhị phân |
| `multi_choice` | Kiểm tra mảng rỗng, một và nhiều lựa chọn. Xác minh kiểu và phần tử cả khi trả về | `default_value` chưa được hỗ trợ. Không serialize mảng thành chuỗi để coi là đạt |
| `text, textarea, email, url, ticker` | classid đúng [bảng hằng số](../DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageDialog/Fixtures/classes.txt), max_length, rowspan, ký tự XML và Unicode | max_length=0, required bị ẩn hoặc disabled. Không truy cập URL bên ngoài |
| `integer, decimal, float, currency` | min, 0, max, dấu âm và precision. Kiểm tra dấu thập phân ở hai locale nếu có. Precision tối đa của compiler lần lượt không dùng, 10, 5, 4 | min > max, số lẻ cho integer, vượt precision và vượt biên trên UI |
| `datetime` | Thử `Date` và `DateAndTime` ở gần nửa đêm, ghi timezone của caller, ô nhập và output. Ngày lịch không trôi một ngày | Format không hỗ trợ. Nếu chỉ có một múi giờ thì chưa kết luận đa vùng |
| `language, timezone, duration` | Lưu lần lượt mã LCID, mã time zone, số phút và kiểu JS. Thử rỗng và 0 khi hợp lệ | Không suy giá trị số từ nhãn |
| Parameters | Chấm riêng `SafeString, Integer, Boolean, UniqueId, PositiveInteger, EntityType, DateTime, Long, Object` theo direction thực. Kiểm tra null, false, 0, độ chính xác Long và JSON là dữ liệu | Không thực thi Object. Type XML hợp lệ chưa đủ nếu caller không round-trip được |

### P6.3 · Wizard và hành vi tham chiếu

1. Tạo `tab_main` và `tab_owner` với section riêng, header và footer riêng. Bỏ footer toàn cục. Ban đầu chỉ tab đầu hiện. Next và Back dùng `onclick`, `target` là ID nút, `args` chỉ chứa một tên tab đích. Dùng handler điều hướng cuối cùng. Mỗi tab có Cancel và đường tới kết thúc. Handler đóng không truyền args. So thứ tự handler, định danh và JS/TS generated wrapper nếu kiểm thử generator.
2. **Another Assign.** Chọn “tôi” → trả intent. Chọn user/team → Next → chọn → Back → Next → xác nhận. Thử Cancel tại từng tab, đổi lựa chọn và mở lại. Nếu hợp đồng yêu cầu owner thì chứng minh cả ID/type riêng. Tuyệt đối không assign bản ghi.
3. **Find User Id.** Dùng dữ liệu thử được phép đọc, input điền sẵn, dấu nháy đơn, 0/1/nhiều kết quả và phản hồi đến trễ. Một kết quả mới được trả ID. Kiểm tra không ghi dữ liệu, không rò kết quả cũ và luôn tắt progress khi lỗi. Dùng stub nếu không thể tạo lỗi mạng an toàn.
4. **Open.** Chọn dialog thử bằng lookup `systemform` với view active đúng entity. Nếu mở tiếp, chỉ mở một tên trong inventory có caller đã duyệt. Không chạy dialog bất kỳ trong org.
5. **Ca âm.** Tab đích thiếu, vòng lặp không có lối ra, tab unreachable, nút không handler, navigation không đứng cuối, ID trùng. Phải lỗi trước write. Nếu `ui.moveTo` không khả dụng, ghi `UNSUPPORTED` cho profile wizard trên client này.

**Điều kiện đạt P6.** Một hàng bằng chứng cho từng kind, nguồn, biến thể và client. Phân biệt hỗ trợ preview, tạo/publish, hiển thị, tương tác, trả value và sửa lại. Không dùng kết quả của lookup một target để thay thế nhiều target, hoặc kết quả stub thay bằng chứng UCI.

<a id="p7"></a>
## 7. P7 · PCF, grid, chart và control chuyên biệt

Nguồn đối chiếu [DialogAdapters](../DynamicsCrm.DevKit.Cli/Mcp/Tools/Dialog/DialogAdapters.cs), [DialogPcfTests](../DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageDialog/DialogPcfTests.cs) và [schema](DialogType8.xsd).

### P7.1 · Xác minh manifest và binding

Gọi `inspect_metadata` thay tên đầy đủ cho từng adapter. Chỉ chấp nhận đúng một định nghĩa khớp case. Lưu component ID, version, hash manifest nếu có, danh sách property, type group, usage, required và dataset. Nếu MCP không trả manifest, dùng `query_data` đọc `customcontrol` theo tên exact, chỉ các trường `customcontrolid,name,version,manifest` được phép. Không chạy mã lấy từ manifest.

```json
{"resource":"custom_controls","env":"{{ENV}}","name":"MscrmControls.FieldControls.PhoneNumberControl","detail_level":"full","options":{"name_match":"exact"}}
```

Ví dụ một control cho mẫu P6. `factors:[0]` chỉ là ví dụ, phải đo factor thật mà client dùng. Thu bằng chứng render là PCF tương ứng, tránh nhầm với native fallback.

```json
{
  "kind":"text","id":"{{PX}}_phone","label":"Điện thoại thử","max_length":50,
  "pcf":{"name":"MscrmControls.FieldControls.PhoneNumberControl","factors":[0],
         "bindings":[{"property":"value","target":"{{PX}}_phone"}]}
}
```

Mỗi tên bên dưới có tiền tố `MscrmControls.`. Các target là tên `spec.parameters` có direction cụ thể, trừ `self` là ID control. Binding mặc định `SingleLine.Text` trỏ tới `SafeString`. Đối chiếu từng property với manifest thực và XML đã lưu. Không tự đổi chính tả để vượt kiểm tra.

| Adapter | Base và binding cần chứng minh | Ca UCI tối thiểu |
|---|---|---|
| FieldControls.PhoneNumberControl | text, value=self, SingleLine.Phone | Nhập và nhận lại chuỗi số tổng hợp, không thực hiện cuộc gọi |
| FieldControls.TimeControl | datetime DateAndTime, value=self, DateAndTime.DateAndTime | Đổi giờ, đọc lại cả ngày và timezone |
| FieldControls.ToggleControl | checkbox có source hợp lệ, value=self, TwoOptions | false → true → false, kiểm tra output |
| FieldControls.EntityOptionSetControl | placeholder, value → parameter | Đổi entity và nhận lại logical name |
| RichTextEditor.RichTextEditorControl | placeholder, bindings rỗng. Tùy chọn configUrl static SingleLine.URL qua `pcf.config_resource` | Nhập định dạng đơn giản, kiểm tra HTML và kiểu output. Không thực thi HTML. Kiểm tra config riêng nếu có resource JSON đúng loại đã duyệt |
| FieldControls.FileUploaderControl | placeholder, value=self, filename, size Whole.None → Integer | Chọn tệp giả nhỏ đã duyệt, kiểm tra tên, số byte và kiểu value, hủy. Không gửi tệp thật hay lưu attachment |
| AppCommon.PartyListWrapper | placeholder, targetEntities, selectedEntities, isDisabled, disableMru | Hai đối tượng thử, thêm/bỏ một, xác nhận danh sách và trạng thái disabled |
| ConditionBuilder.ConditionBuilderControl | placeholder, entitylogicalname, fetchxml, isvalid Boolean → Boolean, validationerrormessage | Điều kiện hợp lệ và lỗi, kiểm tra cờ, thông báo và FetchXML trả về |
| RollupQuery.RollupQueryEditorControl | placeholder, entitylogicalname, fetchxml | Đổi điều kiện, đối chiếu query xuất ra, không lưu rollup |
| Grid.FetchXmlResultsViewer | placeholder, entitylogicalname, fetchxml, layoutxml, selectedrecords Multiple → SafeString theo adapter hiện tại | Tập thử nhỏ, chọn 0/1/nhiều, ghi dạng trả thực tế và so mapping |

- Chỉ truyền tên parameter trong bindings. FetchXML/LayoutXML dùng ở caller phải được kiểm tra schema, entity, cột và giới hạn bản ghi. Nếu chưa có đường validate an toàn, dừng ở preview. Không nạp URL, script hay dataset tùy ý.
- XML phải có `control.uniqueid` riêng và `controlDescription@forControl` trỏ chính xác GUID đó. Với hai control dùng cùng PCF, đổi một bên không ảnh hưởng bên kia. Chấm riêng từng cặp (adapter, factor) trong 0/1/2/3 đã thử được. Ghi factor nào chỉ có XML. Các block tách riêng cùng forControl nhưng khác factor hợp lệ khi đọc, cặp trùng phải bị phát hiện.
- Ca âm gồm tên ngoài allowlist, sai base, factor trùng hoặc ngoài 0–3, thiếu binding, target lạ, sai type, sai case, manifest không tồn tại, sai usage hay có dataset. Kỳ vọng `D8_PCF` hoặc lỗi spec đúng path. Dùng fixture offline cho manifest hỏng nếu không có sẵn. Không sửa manifest hệ thống để gây lỗi.
- Kiểm tra `config_resource` riêng. Compiler hiện đòi tên .json và webresourcetype 4. Nếu catalog `manage_assets` không hỗ trợ tạo đúng dạng này, không đổi đuôi hoặc ép kiểu. Ghi `UNSUPPORTED` cho biến thể config. Không đánh dấu đạt mọi biến thể chỉ vì rich text mặc định chạy.

### P7.2 · Native control chuyên biệt

`query_data` đọc `savedquery` active querytype 0 và `savedqueryvisualization` theo `primaryentitytypecode`. Dùng tên không mơ hồ hoặc GUID thật. Chỉ đọc dữ liệu tổng hợp trong view đã duyệt. Ví dụ control chart, bỏ `visualization` và đổi kind thành `grid` để thử grid.

```json
{"kind":"chart","id":"{{PX}}_chart","label":"Biểu đồ thử","view":{"entity":"{{TABLE}}","default_view":"{{VIEW}}","available_views":["{{VIEW}}"]},"visualization":"{{CHART}}"}
```

| Ca | Bằng chứng đạt |
|---|---|
| Grid và chart | Cùng classid SUBGRID_CHART, `ChartGridMode` lần lượt Grid/Chart. Kiểm tra `ViewId`, `ViewIds`, `TargetEntityType`, `VisualizationId` chỉ cho chart, dữ liệu và đồ thị đúng entity. Thử view querytype 64 hoặc sai bảng, chart khác entity → `D8_VIEW` hoặc `D8_CHART` |
| Regarding | `kind=regarding` không thêm cấu hình lookup. Chọn và xóa đối tượng thử, lưu dạng reference trả về, không thay đổi record |
| Iframe | `kind=iframe` và `resource=<px>_/d8/<run>/test.html` là HTML type 1 đã duyệt. Nội dung tĩnh marker của run, không script. Xác minh `/WebResources/...`, `Security=true`, `PassParameters=false`, không truyền ngữ cảnh nhạy cảm. Chuỗi URL ngoài, scheme không an toàn, đường dẫn chứa `..`, sai loại phải bị chặn ở validate |

**Điều kiện đạt P7.** Manifest thật + XML gửi và đọc lại + PCF thật trên thiết bị/factor + output đúng hợp đồng + ca âm. Runtime fallback, manifest thiếu hoặc dataset chưa hỗ trợ phải giữ đóng đúng biến thể. Bằng chứng grid không thay thế chart hoặc PCF grid.

<a id="p8"></a>
## 8. P8 · Replacement, concurrency, backup và undo

Đọc [merge](../DynamicsCrm.DevKit.Cli/Mcp/Tools/Dialog/DialogMerge.cs), [write path](../DynamicsCrm.DevKit.Cli/Mcp/Tools/Dialog/DialogEdit.cs), [backup](../DynamicsCrm.DevKit.Cli/Mcp/Tools/Dialog/DialogBackups.cs) và [test](../DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageDialog/DialogUpdateTests.cs). Dùng dialog cơ bản **riêng** `<stem>_p8` tạo theo P4 đã publish, không dùng artifact của dự án. Không cần mở toàn bộ P6/P7 để thử sửa một profile cơ bản đã chứng minh, nếu bản thử giới hạn đúng profile đó.

### P8.1 · Điều kiện và baseline

- Giữ cùng MCP process, workspace tuyệt đối, env folder, host, org unique name, environment ID, identity và solution cho update → undo. Xác nhận quyền ghi backup cục bộ, không có symlink/junction trên đường dẫn. Không đưa bản sao lưu vào Git.
- Chụp P0, D0, M0 (snapshot ở đầu tình huống P8). Cần cùng ID, unmanaged, customizable, unique name bất biến, cùng XML và digest, cùng version, RowVersion SDK thực khác rỗng, đúng SID. Nếu có draft xung đột hoặc `roundTripSafe=false` thì dừng sửa. Chứng minh không có metadata ngoài mô hình bị mất.
- Gọi detail bật `include_spec` và `include_formxml`. Lưu nguyên XML, name, description, các ID của header, tab, section, cell, control, footer, handler và forControl nếu có. Lưu `V0` và `H0`. Dùng lại spec đã tạo `A`. Khi dùng projected spec phải điền lại `direction` của parameter từ hợp đồng gốc vì XML không lưu trường đó. Không suy đoán.
- `B` là bản sao đầy đủ của `A`, chỉ đổi nhãn field đầu tiên thành `Ghi chú B <run>`. Giữ nguyên display name `NAME8`. Tạo `C` với nhãn khác để thử tranh chấp trên ID dùng riêng. `FID8` luôn lấy từ receipt đã đối chiếu.

### P8.2 · Preview và update

Gọi `manage_ui`. Mẫu đầu là preview. Kiểm tra `changes.operation=update`, `rename=false`, `valid` và `canApply`. Tự so cây XML vì `changes` không liệt kê mọi field. Phải chỉ có nhãn thay đổi. Thử update với `A` trước, kỳ vọng `unchanged`, không backup, Update hay publish. Kiểm tra V0 vẫn đúng rồi mới gửi `B`.

```json
{"resource":"dialog","action":"validate","env":"{{ENV}}","id":"{{FID8}}","name":"{{NAME8}}","solution_name":"{{SOL}}","payload":{"spec":"{{B}}","expected_version":"{{V0}}","include_formxml":true}}
```

```json
{"resource":"dialog","action":"update","env":"{{ENV}}","id":"{{FID8}}","name":"{{NAME8}}","solution_name":"{{SOL}}","payload":{"spec":"{{B}}","expected_version":"{{V0}}","publish":true}}
```

1. T chứng minh lưu `pre_update` trước SDK. Đúng một `UpdateRequest` cho FID8, `Target.RowVersion=V0`, `ConcurrencyBehavior=IfRowVersionMatches`, chỉ `formxml` thay đổi. Không ghi lại thuộc tính bảo vệ, không đổi membership, không tạo form mới. Kiểm tra publish đúng ID và đối chứng hold.
2. Mong đợi `updated`, `published_match`, `published=true`, version mới `V1 ≠ V0` và digest `H1 ≠ H0`. P1/D1 có cùng version, digest và business content B, M1 không đổi. So GUID theo stable key, các nhãn khác, events, tham số, JS, mô tả và metadata. Mở lại UI kiểm tra B nếu profile có caller.
3. Xác minh backup sau readback. Với mỗi update thành công cần phân biệt hai file. Chỉ dùng **đúng đường dẫn tuyệt đối** `backupPath` trả về từ receipt đã xác minh. Bản `pre_update` dùng để điều tra nếu lỗi. Bản `update` sau readback mới được server nhận cho undo.
4. Kiểm tra envelope `schemaVersion=2`, `tool=manage_ui`, `resource=dialog`, `action=update`, `undoSupported=true`, `objectId`, `objectName`, `environment`, `environmentHost` và UTC trong khoảng thao tác. Trong `data` đối chiếu tổ chức, environment ID, solution ID/unique name, FormType 8, tên, unique name, description, XML gốc chính xác, Version/Digest trước ghi, PlannedDigest, PostVersion, PostDigest, Published. Lưu hash SHA-256 file. Không reformat file. Receipt được giữ trong bộ nhớ process, tối đa 256 path đã xác minh.
5. Gửi lại một lần với `V0` cũ và spec khác, mong đợi blocked trước write. Đối chiếu P1/D1/M1 còn nguyên. `updated_unverified` hoặc chỉ có `pre_update` không đủ điều kiện undo.

### P8.3 · Undo xác minh được

Thử các ca âm không làm mất receipt trước. Sau đó dùng `V1` và path do update trả, không gửi `solution_name`, `name`, `spec` hay digest.

```json
{"resource":"dialog","action":"undo","env":"{{ENV}}","id":"{{FID8}}","payload":{"backup_path":"{{VERIFIED_BACKUP_PATH}}","expected_version":"{{V1}}","publish":true}}
```

- Mong đợi `restored`. T chứng minh có `pre_undo` riêng chứa B, rồi UpdateRequest đúng ID với version V1, rồi publish đúng đích. `backupPath` mới khác path update. `pre_undo` không phải token redo.
- P2/D2 có nội dung A, `digest=H0`, version tiến tiếp, GUID và membership không đổi. Nếu server chuẩn hóa XML, lưu cả diff raw và diff semantic. Mở lại UI khi có caller. Không khôi phục web resource/ribbon, không recreate hoặc xóa record.
- Dùng lại receipt cũ sau undo phải bị chặn. Xác nhận T không có write mới và nội dung không đổi. Path có thể bị tiêu thụ cả sau một lần restore không rõ kết quả. Không thử lại mù.

### P8.4 · Các ca bắt buộc tách biệt

| Ca | Hành động | Kết luận cần chứng minh |
|---|---|---|
| Draft-only | Trên ID mới đang ở A, update B với `publish=false` | `updated_unpublished`, `draft_match`. P vẫn A, D thành B, M không đổi, `Published=false` trong backup. Không suy V1 từ detail |
| Hoàn tác draft | Giữ cùng process, dùng version draft mới và verified path, undo với `publish=false` | `restored_unpublished`, D thành A, P vẫn A, không PublishXml. Không assume không còn layer pending nếu chưa kiểm tra |
| Drift | Sau update đầu tạo thay đổi hợp lệ thứ hai trên ID riêng. Thử undo receipt đầu | Chặn dù gửi version cũ hay mới. Không ghi đè thay đổi sau. Dọn bằng quy trình duyệt riêng |
| Hai writer | Hai instance thử độc lập, cùng V0, B và C khác nhau, tài nguyên riêng có quyền thử race. Cần trace cả hai | Đúng một kết quả tồn tại, không last-writer-wins. Phân biệt chặn sớm với hai request cùng tới SDK. Muốn chứng minh server concurrency phải thấy server từ chối stale RowVersion hoặc phép thử chuyên biệt được duyệt tương đương. Hai call trong một process có lock nên chưa đủ |
| Bảo vệ | Sai unique name, bỏ parameter/handler, đổi ID hoặc kind, mất dependency, sai solution, draft xung đột | Chặn đúng lý do, không mutation. Với managed hoặc XML lạ ngoài phạm vi chỉ dùng read/validate và fixture offline |
| Backup không hợp lệ | Path trống, file sao chép khác path, traversal, path `pre_update`, sai FID thử, version, thiếu file | Chặn trước write. Không tự chỉnh, xóa hoặc di chuyển bản gốc. File đổi path bị chặn chưa chứng minh từng check nội dung |
| Integrity và session | Dùng fixture biệt lập cho sai schema/tool/resource/org/host, sửa nội dung, link ra ngoài root, backup lỗi. Nếu được duyệt, dùng process thứ hai trên cùng org và cùng path | Từ chối. Giữ process gốc để có thể khôi phục. Không chuyển sang org khác, không phá workspace để dựng lỗi |
| Lỗi sau ghi | Timeout, hủy, publish failure, mismatch, không lưu được proof | Chỉ dùng fault injection đã duyệt trên test build hoặc unit test. Không cắt mạng của org. Ghi đúng mức evidence, không cấp undo khi chưa xác minh |

**Điều kiện đạt P8.** Chứng minh optimistic concurrency phía server, lossless round-trip, backup trước mutation, postimage được xác minh, undo cả published và draft, không replay, không sửa nhầm ID và không mất dữ liệu ngoài diff. Nếu hệ thống không hỗ trợ concurrency hoặc thiếu cách xác nhận D, giữ `EditVerified=false`. Không hạ xuống update vô điều kiện.

<a id="failure"></a>
## 9. Khi kết quả không chắc chắn

| Receipt hoặc hiện tượng | Phải làm ngay |
|---|---|
| `D8_RELEASE_GATE`, thiếu tool/resource, payload bị client bỏ key | Ghi build, schema và phản hồi. Không diễn giải thành lỗi Dataverse. Dừng nhánh ghi bị chặn |
| `D8_UNAVAILABLE`, không đọc được role, draft hoặc metadata | Ghi operation lỗi. Chỉ retry thao tác đọc có giới hạn. Không coi thiếu dữ liệu là bằng chứng tên trống |
| `write_unknown`, timeout, mất kết nối sau tạo | Khóa tên đã dùng trong inventory. Tra P/D theo unique name, đối chiếu `candidates` và M. Không nhận vơ record, không gọi lại create |
| `created_solution_failed` | Lưu ID, membership và lỗi association. Không thêm component hoặc publish bù trong cùng phép thử |
| `*_publish_failed`, `*_readback_mismatch`, `*_readback_failed` | Ghi state ban đầu, kiểm tra lại P/D/M và hold ngay, sau 5, 15 và 30 giây nếu cần. Dữ liệu hội tụ muộn ghi riêng, không đổi receipt ban đầu thành pass |
| `update_unknown`, `undo_unknown`, `updated_unverified` | Giữ mọi backup và trace, đối chiếu version và digest hai phía. Không reapply, không undo bằng file chưa được xác minh |
| Sai org, publish lan, GUID đổi ngoài dự kiến, ghi dữ liệu nghiệp vụ, mất nội dung | Dừng toàn bộ mutation, báo aP ngay với ID thử, thời điểm, tác động và kế hoạch kiểm tra chỉ đọc. Không tự rollback diện rộng |

**Kết thúc an toàn.** So inventory với L/P/D/M, liệt kê tên, ID, solution, tình trạng published/draft, đối chứng còn pending, JS/HTML, backup và người chịu trách nhiệm. Không dùng `manage_ui(resource="form",action="delete")`, không xóa solution, không publish đối chứng để “dọn”. Nếu có yêu cầu dọn cụ thể, chỉ xử lý artifact đúng run, theo phương thức được duyệt và có kiểm tra dependency, rồi đọc lại để chứng minh kết quả. Nếu chưa có đường dọn an toàn, giữ nguyên và bàn giao danh sách.

<a id="decision"></a>
## 10. Ma trận đề nghị mở gate

Áp dụng trên **cùng candidate** và phạm vi đã thử. Đánh giá riêng `preview`, `create + publish=true`, `create + publish=false`, `standalone publish`, `client`, `update` và `undo`. Không cộng số test để thay điều kiện bắt buộc.

| Phạm vi | Bằng chứng để đề nghị mở | Điều kiện giữ đóng |
|---|---|---|
| P4, P5 cơ bản → `CreateVerified` | P0–P3 và regression P9 còn xanh trên bản định phát hành. P4 xác minh draft/target/membership/policy, P5 có prompt → UCI trên hai role, cả publish và suppression theo phạm vi công bố | Không phân biệt D/P, không bảo vệ được phạm vi publish, không có bằng chứng client, hoặc mở cờ sẽ làm lộ profile chưa chứng minh |
| P6 từng loại | P4/P5 đã đạt cho đường dùng chung, P6 có metadata, input/output, wizard và ca âm tương ứng | Chỉ có XSD/preview hoặc thiếu kiểm tra client. Tách đường bị chặn bằng code trước khi đề nghị phát hành phần khác |
| P7 từng adapter × factor và từng control chuyên biệt | P6 cho base kind liên quan, manifest thật, đúng binding, UCI và output, kiểm tra fallback và ca âm | Một factor chưa chạy không được gắn PASS theo factor khác. Nếu không tách được profile, cờ chung vẫn đóng |
| P8 → `EditVerified` | P4/P5 cơ bản, đủ P8.1–P8.4 trên subset có thể dựng lại, có regression cho receipt, concurrency và restore | Thiếu proof server concurrency, backup không xác minh được, undo không phục hồi, mất ID, pending draft khác hoặc chưa cô lập các profile không hỗ trợ |

- Không ngầm cho rằng control tạo được thì publish rời hoặc sửa được. `DialogWriter.Publish` dựng lại spec và so XML trước publish. P8 còn yêu cầu `DialogCompiler.Lossless` cho cả trước và sau. Ca advanced có thể preview được nhưng không đủ thông tin để dựng lại. Ghi rõ đường nào bị từ chối an toàn.
- Kiểm tra riêng sự nhất quán giữa router và schema client nhận được. Khi đề nghị mở, cần cập nhật mô tả action, input schema kể cả `expected_digest`, `scaffold_dialog`, guide và regression cho gate. Kiểm tra lại caller thật sau thay đổi có ảnh hưởng. Giữ 14 tool nếu không có thay đổi catalog khác được duyệt.
- Quyết định của AI live test là `RECOMMEND_OPEN` theo phạm vi, `KEEP_CLOSED` hoặc `NEEDS_FIX`. Không sửa release gate trong lượt kiểm thử. Nếu thiếu rule server giới hạn profile, ghi rõ yêu cầu bổ sung và test âm cho spec trộn cơ bản với control chưa hỗ trợ.

<a id="report"></a>
## 11. Mẫu bàn giao cho aP và AI implement

Lưu `report.md` cùng evidence riêng của run. Mỗi ca phải có một hàng, tách riêng adapter/factor, biến thể publish và role. `PASS_LIVE` cần bằng chứng đã quan sát. `PASS_OFFLINE`, `BLOCKED_BUILD`, `BLOCKED_SCOPE`, `BLOCKED_OBSERVATION`, `BLOCKED_CLIENT`, `UNSUPPORTED`, `FAIL` và `NOT_RUN` không được quy đổi thành PASS_LIVE.

```text
Run / UTC / operator alias / phạm vi được duyệt
Org / host / org unique name / env alias / organization ID / LCID
Solution unique name / SID / prefix
MCP candidate / SHA / build / process / workspace alias / dry-run / impersonation
App / UCI version / browser / role / locale / timezone / device / factor
Baseline source + khác biệt candidate / unit test report / schema hash
```

| Case | Đường gọi, input alias | Kỳ vọng | Quan sát, status và số mutation | P/D/M/T/C trước và sau | Verdict | File bằng chứng hoặc blocker |
|---|---|---|---|---|---|---|
| P4.2-A | create draft | ID thật, M=60, hold không đổi | Chưa chạy | — | NOT_RUN | — |
| P5-C3 | caller, end user | Unicode và 500 | Chưa chạy | — | NOT_RUN | — |
| P6-lookup | user và team | Đúng entity và ID | Chưa chạy | — | NOT_RUN | — |
| P7-phone | factor thực | PCF thật, đúng value | Chưa chạy | — | NOT_RUN | — |
| P8-restore | A → B → A | H0 phục hồi, V mới | Chưa chạy | — | NOT_RUN | — |

Với mỗi ca ghi, đính kèm request JSON đã khử thông tin nhạy cảm, receipt nguyên trạng lưu riêng, ID trong inventory, UTC, version/digest trước và sau, diff XML, trace publish/Update, bằng chứng UI khi cần và kết quả đối chứng. Đặt tên file theo `<case>/<step>-<before|request|response|after|diff>`. Với lỗi, kèm bước tái hiện tối thiểu, lỗi đầu tiên, ảnh hưởng, phần chưa biết và cách test lại sau sửa.

Kết báo cáo bằng ba bảng ngắn. Bảng một ghi quyết định từng gate, phạm vi được đề nghị và lý do. Bảng hai ghi phần còn thiếu và ai cần cung cấp bản thử, trace hoặc phiên UCI. Bảng ba ghi artifact còn lại, trạng thái dọn và đường phục hồi hợp lệ. Nếu chưa có candidate, vẫn bàn giao toàn bộ kết quả read-only và nêu chính xác những gì cần có cho lượt kế tiếp.
