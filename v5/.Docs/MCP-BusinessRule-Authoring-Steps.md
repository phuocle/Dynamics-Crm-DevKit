# Business Rule (BR) — các bước cho AI

> Lý do và phân tích nằm trong [MCP-BusinessRule-Authoring-Analysis.html](MCP-BusinessRule-Authoring-Analysis.html). File này chỉ là các bước. Làm đúng thứ tự, không phân tích lại.
> Mẫu XAML thật nằm trong [BusinessRule-Samples/](BusinessRule-Samples/).

## 0. Quy tắc cứng

1. Env: `default` = DEVKITV4 (`https://dynamics-crm-devkit-v4.crm.dynamics.com`). Trước khi ghi, gọi `get_context(action="whoami")` để chắc đang ở DEVKITV4.
2. Bảng test: `account` (OTC `1`). Ưu tiên cột `v4_*`, vì đều nằm trên form **Account DevKitV4** (`38c60f9f-e1db-f011-8406-0022480b95a5`). BR do AI tạo phải có tên bắt đầu bằng `DKBR-GEN-`.
3. **Không bao giờ** tạo record `type=2`. **Không bao giờ** gửi `clientdata` hay `triggeronupdateattributelist`.
4. **Không update** record `workflow` qua `manage_data`; tool sẽ chặn. Muốn sửa thì xoá rồi tạo lại (cho tới khi có writer riêng).
5. Không sửa BR managed. Không đụng BR có tên không bắt đầu bằng `DKBR-`.
6. Chỉ dùng template ở mục 5 có nhãn **VERIFIED**. Node nào còn **PENDING** thì dừng lại, báo aP và xin mẫu từ UI. Không tự đoán.
7. Field của bảng liên quan (dạng `lookup.field`, ví dụ `primarycontactid.emailaddress1`): **không sinh XAML**, làm theo mục 7.

## 1. Thu mẫu từ BR aP đã tạo trên UI

### 1.1 Liệt kê

```json
query_data {
  "mode": "sql", "detail_level": "compact", "max_records": 100,
  "query": "SELECT workflowid, name, type, statecode, statuscode, processtriggerscope, processtriggerformid, activeworkflowid, parentworkflowid, modifiedon FROM workflow WHERE category = 2 AND name LIKE 'DKBR-%' ORDER BY name"
}
```

Mỗi BR đang On phải có **2 dòng**: `type=1` (Definition) và `type=2` (Activation). Nếu thiếu `type=2` thì ghi chú “chưa activate” rồi bỏ qua BR đó.

### 1.2 Export XAML và clientdata (chỉ record Definition)

```json
query_data {
  "mode": "sql", "detail_level": "compact", "export_format": "json", "max_records": 100,
  "query": "SELECT workflowid, name, processtriggerscope, processtriggerformid, xaml, clientdata FROM workflow WHERE category = 2 AND type = 1 AND name LIKE 'DKBR-%'"
}
```

Output có `exportPath` (nằm dưới `.devkit/default/exports/`).

### 1.3 Pretty-print vào `.Docs/BusinessRule-Samples/`

```powershell
$json = '<exportPath>'
$out  = 'd:\github\Dynamics-Crm-DevKit\v5\.Docs\BusinessRule-Samples'
foreach ($r in @(Get-Content $json -Raw -Encoding UTF8 | ConvertFrom-Json)) {
  $safe = ($r.name -replace '[^A-Za-z0-9\-]+','_')
  $doc = New-Object System.Xml.XmlDocument
  $doc.LoadXml(($r.xaml -replace '^<\?xml[^>]+\?>',''))
  $sw = New-Object System.IO.StringWriter
  $xw = New-Object System.Xml.XmlTextWriter($sw); $xw.Formatting = 'Indented'; $xw.Indentation = 2
  $doc.WriteTo($xw); $xw.Flush()
  Set-Content (Join-Path $out "$safe.xml") $sw.ToString() -Encoding UTF8
  if ($r.clientdata) { Set-Content (Join-Path $out "$safe.clientdata.xml") $r.clientdata -Encoding UTF8 }
}
```

### 1.4 Đối chiếu với decompiler hiện tại

Gọi `inspect_automation {"resource":"business_rules","entity_name":"account","id":"<workflowid>"}` cho từng BR. Ghi lại `xamlParseStatus` và `parseIssues`. `partial` hoặc `UNRECOGNIZED_STEP` nghĩa là decompiler còn thiếu node đó.

### 1.5 Cập nhật tài liệu

Mỗi node mới thấy được:
1. Thêm template vào **mục 5** của file này, nhãn **VERIFIED (DKBR-xxx)**.
2. Đổi trạng thái tương ứng ở mục 05/06 của file HTML (`⏳ Pending` → `✅ Verified`) và ghi tên test làm nguồn.
3. Nếu kết quả khác giả thuyết trong HTML thì sửa lại giả thuyết, không giữ cả hai.

## 2. Chuyển DSL thành cây

Bắt đầu từ DSL (cùng cú pháp `ruleText` của `inspect_automation`), dựng cây:

- `IF … / ELSE IF … / ELSE` cùng cấp → **một** `ConditionSequence`, mỗi nhánh là một `ConditionBranch`, xếp theo thứ tự trong cùng `Activities` (VERIFIED: `DKBR-C01`).
- **Không có Nested IF hay Action-then-Condition** (VERIFIED: `DKBR-C02`, `DKBR-C03` — Designer chỉ cho nối Condition mới ở nhánh False). Nếu user viết nested IF, phải làm phẳng thành chuỗi `IF / ELSE IF / ELSE` trước khi sinh XAML.
- Mỗi rule `field op value` → một bộ `GetEntityProperty` + (nếu là toán tử 2 ngôi) `EvaluateExpression` + `EvaluateCondition`. Nhiều rule nối `AND` hoặc `OR` → `EvaluateLogicalCondition` (T4b, VERIFIED: `A10`, `B01–B05`, `B09`).
- Giới hạn tên BR: **`name.Length <= 100`** (VERIFIED: `DKBR-B09`).
- Kiểu cột không hỗ trợ: **Multi-select** (`B08`) và **File** (`B09`). Cột **Image** ĐƯỢC hỗ trợ trong Condition `Null`/`NotNull` (`B09`).
- Mỗi action → một `Sequence DisplayName="<Kind>Step<N>[: label]"`.

## 3. Đánh số và đặt tên biến

1. Bộ đếm điều kiện `c`: `ConditionStep{c}` cho sequence, `ConditionBranchStep{c}` cho từng nhánh. Bắt đầu từ 1, tăng sau mỗi lần dùng, dùng chung cho cả rule.
2. Bộ đếm action `a`: bắt đầu từ 1 cho toàn rule, tăng sau mỗi action (`SetVisibilityStep{a}`, `SetAttributeValueStep{a}`…).
3. Biến của nhánh `ConditionBranchStep{c}` khi chỉ có 1 rule:
   - `ConditionBranchStep{c}_condition` : `x:Boolean`, `Default="False"`
   - `ConditionBranchStep{c}_1` : `x:Object`, giá trị field đọc từ record
   - `ConditionBranchStep{c}_2` : `x:Object`, hằng số so sánh (chỉ có với toán tử 2 ngôi)
   
   Khi có nhiều rule AND (VERIFIED: A10, B01, B02): với N rule (`N >= 2`), `_1 … _(N-2)` là biến kết quả trung gian (`x:Boolean`, dùng **giảm dần** từ `_(N-2)` về `_1`). Sau đó mỗi rule cấp tuần tự: 1 biến kết quả (`x:Boolean`) + 1 biến field (`x:Object`) + 1 biến hằng (`x:Object`, **chỉ cấp cho toán tử 2 ngôi**; toán tử 1 ngôi `Null`/`NotNull` chỉ tốn 2 biến). Ví dụ:
   - 2 rule (`N=2`, A10): không có biến trung gian; r1 (2 ngôi) = `_1/_2/_3`, r2 (1 ngôi) = `_4/_5`; `And(_1,_4) → _condition`.
   - 9 rule (`N=9`, B01): trung gian `_1.._7`; r1 = `_8/_9/_10`, r2 = `_11/_12/_13`, ..., r8 (`NotNull`) = `_29/_30`, r9 (`Null`) = `_31/_32`; `And(_8,_11) → _7`, `And(_7,_14) → _6`, ..., `And(_2,_29) → _1`, `And(_1,_31) → _condition`.
4. Nhánh ELSE `ConditionBranchStep{c}`: biến `True` (`x:Boolean`, `Default="False"`) và `ConditionBranchStep{c}_1` (`x:Object`).
5. Mọi biến của mọi nhánh khai báo trong `Variables` của **ConditionSequence chứa nhánh đó**.
6. Biến của action ghi dữ liệu: `<Kind>Step{a}_1` khai báo trong `Sequence.Variables` của chính action.
7. `x:Class = XrmWorkflow{guid viết liền không gạch}`. Dùng một GUID mới, viết thường, không gạch.

## 4. Tạo, activate, kiểm tra

### 4.1 Create Definition

```json
manage_data {
  "resource": "record", "action": "create", "entity_name": "workflow",
  "payload": { "fields_json": {
    "name": "DKBR-GEN-<tên>", "description": "<mô tả>",
    "category": 2, "type": 1, "mode": 1, "scope": 4,
    "processtriggerscope": 2, "businessprocesstype": 0,
    "primaryentity": "account",
    "runas": 1, "istransacted": true, "ondemand": false, "subprocess": false,
    "triggeroncreate": false, "triggerondelete": false,
    "asyncautodelete": false, "syncworkflowlogonfailure": false,
    "xaml": "<XAML một dòng, bắt đầu bằng <?xml version=\"1.0\" encoding=\"utf-16\"?>>"
  } }
}
```

Ba chế độ scope (đều **VERIFIED**):
- **Entity**: `"processtriggerscope": 2` (bỏ `processtriggerformid`)
- **All Forms**: `"processtriggerscope": 1` (bỏ `processtriggerformid`)
- **1 Form cụ thể**: `"processtriggerscope": 1, "processtriggerformid": "<formid>"` (VERIFIED: `DKBR-D02`, không dùng `formid`)

### 4.2 Activate

```json
manage_logic { "resource": "business_rule", "action": "activate", "id": "<workflowid vừa tạo>" }
```

### 4.3 Kiểm tra (đủ cả 4 mục mới tính là PASS)

```json
query_data {
  "mode": "sql", "detail_level": "compact", "max_records": 5,
  "query": "SELECT workflowid, type, statecode, statuscode, processtriggerscope, activeworkflowid, parentworkflowid, triggeroncreate, triggeronupdateattributelist FROM workflow WHERE workflowid = '<id>' OR parentworkflowid = '<id>'"
}
```

1. Dòng `type=1`: `statecode=1`, `statuscode=2`, `processtriggerscope` và `processtriggerformid` đúng giá trị đã gửi.
2. Nếu `processtriggerscope = 2` (Entity): **phải có dòng `type=2`** với `parentworkflowid = <id>`. Nếu `processtriggerscope = 1` (All Forms hoặc 1 Form): **không có dòng `type=2`**, thay vào đó kiểm tra bảng `processtrigger` (`WHERE processid = '<id>'`) phải có dòng `event = 'load'` + `event = 'change'` cho từng field điều kiện (với `_formid_value = null` cho All Forms hoặc `_formid_value = <formid>` cho 1 Form — VERIFIED: `B07`, `D02`).
3. `manage_data read` cột `clientdata` của `<id>` có chứa `pbl_<id viết liền không gạch>`.
4. `inspect_automation` trả `xamlParseStatus = complete` và `ParseIssues = null`.

**Lưu ý cyclical reference ở Scope = Entity:** Dataverse kiểm tra chéo toàn bộ BR Entity đang Active trên cùng bảng. Nếu BR Entity mới đọc cột đang bị BR Entity Active khác ghi (`Set Field Value`), Activate sẽ lỗi `"contains a cyclical reference"`. Tránh bằng cách chọn cột không chồng lấn hoặc dùng `processtriggerscope = 1` (All Forms).

Cuối cùng nhờ aP mở **Tables → Account → Business rules → DKBR-GEN-…** trên Maker Portal để xác nhận designer hiển thị đúng, rồi mở form **Account DevKitV4** để kiểm tra hành vi.

Ghi nhớ: phía client, hàm `pbl_…` thoát luôn nếu field trong điều kiện không có trên form (`if (v1 == undefined …) return;`). Field không có trên form thì BR không chạy trên form đó.

### 4.4 Khi lỗi

- Create lỗi: báo nguyên văn lỗi Dataverse và dừng.
- Activate lỗi, hoặc kiểm tra thiếu một trong 4 mục: `manage_logic {"resource":"business_rule","action":"delete","id":"<id>"}` (có backup), báo lỗi và chỉ ra node nghi ngờ. **Không thử lại hàng loạt.**

## 5. Template XAML

Placeholder: `{E}` = logical name của bảng, `{F}` = logical name của field, `{c}`/`{a}` = số step, `{CLASS}` = `XrmWorkflow<guid N>`, `{LABEL}` = nhãn (tuỳ chọn).
Khi ghép thì viết **trên một dòng**, giữ nguyên `&quot;` trong thuộc tính. Escape text theo XML; chuỗi trong biểu thức VB phải nhân đôi `"` (cách escape: **PENDING** A04).

### T0 · Khung — VERIFIED (S01–S06, A01–A06)

> Namespace bổ sung trên `<Activity>` khi cần:
> - Có `mcwc:SetMessage` (Show Error hoặc Recommendation): thêm `xmlns:mcwo="clr-namespace:Microsoft.Crm.Workflow.ObjectModel;assembly=Microsoft.Crm, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35"`.
> - Có công thức cộng/trừ ngày (`mxsw:XrmTimeSpan`): thêm `xmlns:mxsw="clr-namespace:Microsoft.Xrm.Sdk.Workflow;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35"`.

```xml
<?xml version="1.0" encoding="utf-16"?><Activity x:Class="{CLASS}" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:mcwc="clr-namespace:Microsoft.Crm.Workflow.ClientActivities;assembly=Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mva="clr-namespace:Microsoft.VisualBasic.Activities;assembly=System.Activities, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxs="clr-namespace:Microsoft.Xrm.Sdk;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxsq="clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:mxswa="clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" xmlns:s="clr-namespace:System;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:scg="clr-namespace:System.Collections.Generic;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:sco="clr-namespace:System.Collections.ObjectModel;assembly=mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:srs="clr-namespace:System.Runtime.Serialization;assembly=System.Runtime.Serialization, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" xmlns:this="clr-namespace:" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <x:Members>
    <x:Property Name="InputEntities" Type="InArgument(scg:IDictionary(x:String, mxs:Entity))" />
    <x:Property Name="CreatedEntities" Type="InArgument(scg:IDictionary(x:String, mxs:Entity))" />
  </x:Members>
  <this:{CLASS}.InputEntities><InArgument x:TypeArguments="scg:IDictionary(x:String, mxs:Entity)" /></this:{CLASS}.InputEntities>
  <this:{CLASS}.CreatedEntities><InArgument x:TypeArguments="scg:IDictionary(x:String, mxs:Entity)" /></this:{CLASS}.CreatedEntities>
  <mva:VisualBasic.Settings>Assembly references and imported namespaces for internal implementation</mva:VisualBasic.Settings>
  <mxswa:Workflow>
    {T1 …}
  </mxswa:Workflow>
</Activity>
```

### T1 · ConditionSequence — VERIFIED

```xml
<mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionSequence, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionStep{c}">
  <mxswa:ActivityReference.Arguments>
    <InArgument x:TypeArguments="x:Boolean" x:Key="Wait">False</InArgument>
  </mxswa:ActivityReference.Arguments>
  <mxswa:ActivityReference.Properties>
    <sco:Collection x:TypeArguments="Variable" x:Key="Variables">{biến của mọi nhánh, mục 3}</sco:Collection>
    <sco:Collection x:TypeArguments="Activity" x:Key="Activities">{T2/T3/T4/T5 cho nhánh IF} {T6 cho ELSE}</sco:Collection>
    <x:Boolean x:Key="ContainsElseBranch">False</x:Boolean>
  </mxswa:ActivityReference.Properties>
</mxswa:ActivityReference>
```

`ContainsElseBranch` vẫn là `False` dù có ELSE (S01, S02).

### T2 · Đọc field — VERIFIED

```xml
<mxswa:GetEntityProperty Attribute="{F}" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="{E}" Value="[ConditionBranchStep{c}_1]">
  <mxswa:GetEntityProperty.TargetType>
    <InArgument x:TypeArguments="s:Type"><mxswa:ReferenceLiteral x:TypeArguments="s:Type"><x:Null /></mxswa:ReferenceLiteral></InArgument>
  </mxswa:GetEntityProperty.TargetType>
</mxswa:GetEntityProperty>
```

### T3 · Hằng số (CreateCrmType)

```xml
<mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
  <mxswa:ActivityReference.Arguments>
    <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
    <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { {PARAMS} }]</InArgument>
    <InArgument x:TypeArguments="s:Type" x:Key="TargetType"><mxswa:ReferenceLiteral x:TypeArguments="s:Type" Value="{TYPE}" /></InArgument>
    <OutArgument x:TypeArguments="x:Object" x:Key="Result">[{TARGET_VAR}]</OutArgument>
  </mxswa:ActivityReference.Arguments>
</mxswa:ActivityReference>
```

| Kiểu | `{PARAMS}` | `{TYPE}` | Trạng thái |
|---|---|---|---|
| Choice | `Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.OptionSetValue, "2", "Picklist"` | `mxs:OptionSetValue` | VERIFIED (S02, S03, A05) |
| Yes/No (field) | `Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Boolean, "1"` (hoặc `"0"`) | `x:Boolean` | VERIFIED (A02, A05) |
| Yes/No (ELSE) | `Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Boolean, "true"` | `x:Boolean` | VERIFIED (S01, A01) |
| Whole number | `Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Integer, "60"` | `x:Int32` | VERIFIED (S04, A04, A05) |
| Text / Memo | `Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.String, "URGENT", "String"` | `x:String` | VERIFIED (A05) |
| Decimal | `Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Decimal, "12.5"` | `x:Decimal` | VERIFIED (A05) |
| Float | `Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Float, "3.14"` | `x:Double` | VERIFIED (A05) |
| Money | `Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Money, "1000"` | `mxs:Money` | VERIFIED (A05, S07) |
| Date only | `Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.DateTime, "2026-12-25T00:00:00"` (không `Z`) | `s:DateTime` | VERIFIED (A05) |
| Date & time | `Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.DateTime, "2026-12-25T02:30:00Z"` (UTC `Z`) | `s:DateTime` | VERIFIED (A05) |
| Lookup / Owner / Customer (**trong Action**) | 2 bước T3: (1) `Guid, "<guid>", "UniqueIdentifier"` → `_2`; (2) `EntityReference, "<entity>", "<name>", _2, "Lookup"` → `_1`. Tên record encode: dấu cách = `&amp;#160;`, dấu phẩy = `&amp;#44;` | cả 2 bước là `mxs:EntityReference` | VERIFIED (A05, B09) |
| Lookup / Owner / Customer (**trong Condition**) | Giống trên (Owner dùng `"systemuser"`/`"team"`, Customer dùng `"account"`/`"contact"`), nhưng **`TargetType` khác**! | bước 1 là `s:Guid`, bước 2 là `<x:Null />` | VERIFIED (B04, B09) |

### T4 · EvaluateCondition — VERIFIED đủ 14 toán tử & 3 loại vế phải (Value / Field / Formula)

- 1 ngôi (`<x:Null x:Key="Parameters" />`): `Null`, `NotNull` (dùng được cả trên cột Image, `B09`).
- 2 ngôi (`[New Object() { ConditionBranchStep{c}_{k} }]`): `Equal`, `NotEqual`, `Contains`, `DoesNotContain`, `BeginsWith`, `DoesNotBeginWith`, `EndsWith`, `DoesNotEndWith` (B01), `GreaterThan`, `GreaterEqual`, `LessThan`, `LessEqual` (B02, B03).
- **Vế phải là Field** (VERIFIED: `DKBR-B06`): thay `T3` bằng `GetEntityProperty` thứ 2 (`TargetType = <x:Null />`) → truyền thẳng biến đó vào `Parameters`.
- **Vế phải là Formula** (VERIFIED: `DKBR-B07`): giống `T10c` (`GetEntityProperty` → `SelectFirstNonNull`, `CreateCrmType` → `SelectFirstNonNull`, rồi `Add`/`Subtract`/`Multiply`/`Divide`), nhưng **khác `T10c` ở chỗ `TargetType` của `GetEntityProperty`, `SelectFirstNonNull` và `Add` đều là `<x:Null />`** (chỉ `CreateCrmType` dùng kiểu thật như `mxs:Money`). Kết quả phép toán truyền vào `Parameters` của `EvaluateCondition`.

```xml
<mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateCondition">
  <mxswa:ActivityReference.Arguments>
    <InArgument x:TypeArguments="mxsq:ConditionOperator" x:Key="ConditionOperator">{OP}</InArgument>
    {PARAMS_NODE}
    <InArgument x:TypeArguments="x:Object" x:Key="Operand">[ConditionBranchStep{c}_1]</InArgument>
    <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep{c}_condition]</OutArgument>
  </mxswa:ActivityReference.Arguments>
</mxswa:ActivityReference>
```

- Toán tử 1 ngôi (`Null`, `NotNull`): `{PARAMS_NODE}` = `<x:Null x:Key="Parameters" />`
- Toán tử 2 ngôi: `{PARAMS_NODE}` = `<InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { ConditionBranchStep{c}_{k} }]</InArgument>`. Đặt T3 (1 bước hoặc 2 bước với Lookup/Owner/Customer) **trước** T4.
- Thứ tự trong `Activities`: T2 → T3 (nếu có) → T4 → T5.
- Có nhiều rule thì `Result` của mỗi T4 trỏ vào biến kết quả của rule đó (mục 3), không trỏ vào `_condition`.

### T4b · EvaluateLogicalCondition (`And` / `Or`) — VERIFIED (A10, B01–B05, B09, S07)

```xml
<mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateLogicalCondition, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateLogicalCondition">
  <mxswa:ActivityReference.Arguments>
    <InArgument x:TypeArguments="mxsq:LogicalOperator" x:Key="LogicalOperator">And|Or</InArgument>
    <InArgument x:TypeArguments="x:Boolean" x:Key="LeftOperand">[ConditionBranchStep{c}_{left}]</InArgument>
    <InArgument x:TypeArguments="x:Boolean" x:Key="RightOperand">[ConditionBranchStep{c}_{right}]</InArgument>
    <OutArgument x:TypeArguments="x:Boolean" x:Key="Result">[ConditionBranchStep{c}_{out|condition}]</OutArgument>
  </mxswa:ActivityReference.Arguments>
</mxswa:ActivityReference>
```

Thứ tự: r1 (T2→T3→T4), r2 (T2→T3→T4), T4b, r3 (T2→T3→T4), T4b…, cuối cùng T5. Cả `And` và `Or` dùng đúng 1 cấu trúc, chỉ đổi `LogicalOperator`.

### T5 · ConditionBranch (IF) — VERIFIED

```xml
<mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ConditionBranch, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep{c}">
  <mxswa:ActivityReference.Arguments>
    <InArgument x:TypeArguments="x:Boolean" x:Key="Condition">[ConditionBranchStep{c}_condition]</InArgument>
  </mxswa:ActivityReference.Arguments>
  <mxswa:ActivityReference.Properties>
    <mxswa:ActivityReference x:Key="Then" AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.Composite, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ConditionBranchStep{c}">
      <mxswa:ActivityReference.Properties>
        <sco:Collection x:TypeArguments="Variable" x:Key="Variables" />
        <sco:Collection x:TypeArguments="Activity" x:Key="Activities">{các action T7–T11}</sco:Collection>
      </mxswa:ActivityReference.Properties>
    </mxswa:ActivityReference>
    <x:Null x:Key="Else" />
    <x:String x:Key="Description">{tên điều kiện, ví dụ C1}</x:String>
  </mxswa:ActivityReference.Properties>
</mxswa:ActivityReference>
```

### T6 · ELSE — VERIFIED

Đặt ngay sau T5 của nhánh IF, trong cùng `Activities`:

```xml
<mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="EvaluateExpression">
  <mxswa:ActivityReference.Arguments>
    <InArgument x:TypeArguments="x:String" x:Key="ExpressionOperator">CreateCrmType</InArgument>
    <InArgument x:TypeArguments="s:Object[]" x:Key="Parameters">[New Object() { Microsoft.Xrm.Sdk.Workflow.WorkflowPropertyType.Boolean, "True" }]</InArgument>
    <InArgument x:TypeArguments="s:Type" x:Key="TargetType"><mxswa:ReferenceLiteral x:TypeArguments="s:Type" Value="x:Boolean" /></InArgument>
    <OutArgument x:TypeArguments="x:Object" x:Key="Result">[ConditionBranchStep{c}_1]</OutArgument>
  </mxswa:ActivityReference.Arguments>
</mxswa:ActivityReference>
{T5 với Condition = [True] thay cho [ConditionBranchStep{c}_condition]}
```

Thêm vào `Variables` của T1: `<Variable x:TypeArguments="x:Boolean" Default="False" Name="True" />` và `<Variable x:TypeArguments="x:Object" Name="ConditionBranchStep{c}_1" />`.

### T7 · Lock / Unlock — VERIFIED (S01, A01)

```xml
<Sequence DisplayName="SetDisplayModeStep{a}: {LABEL}">
  <mcwc:SetDisplayMode ControlId="{F}" ControlType="standard" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="{E}" IsReadOnly="True|False" />
</Sequence>
```

### T8 · Show / Hide — VERIFIED (S02, S03)

```xml
<Sequence DisplayName="SetVisibilityStep{a}: {LABEL}">
  <mcwc:SetVisibility ControlId="{F}" ControlType="standard" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="{E}" IsVisible="True|False" />
</Sequence>
```

### T9 · Business Required — VERIFIED `Required` / `None` (S03)

```xml
<Sequence DisplayName="SetFieldRequiredLevelStep{a}">
  <Assign x:TypeArguments="mxs:Entity" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" Value="[New Entity(&quot;{E}&quot;)]" />
  <Assign x:TypeArguments="s:Guid" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;).Id]" Value="[InputEntities(&quot;primaryEntity&quot;).Id]" />
  <mcwc:SetFieldRequiredLevel ControlId="{F}" ControlType="standard" DisplayName="SetFieldRequiredLevelStep{a}" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="{E}" RequiredLevel="Required|None" />
</Sequence>
```

### T10 · Set Field Value = hằng số — VERIFIED cho Choice (S03)

```xml
<Sequence DisplayName="SetAttributeValueStep{a}: {LABEL}">
  <Sequence.Variables><Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep{a}_1" /></Sequence.Variables>
  <Assign x:TypeArguments="mxs:Entity" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" Value="[New Entity(&quot;{E}&quot;)]" />
  <Assign x:TypeArguments="s:Guid" To="[CreatedEntities(&quot;primaryEntity#Temp&quot;).Id]" Value="[InputEntities(&quot;primaryEntity&quot;).Id]" />
  {T3 với TARGET_VAR=SetAttributeValueStep{a}_1}
  <mxswa:SetEntityProperty Attribute="{F}" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="{E}" Value="[SetAttributeValueStep{a}_1]">
    <mxswa:SetEntityProperty.TargetType>
      <InArgument x:TypeArguments="s:Type"><mxswa:ReferenceLiteral x:TypeArguments="s:Type" Value="{TYPE}" /></InArgument>
    </mxswa:SetEntityProperty.TargetType>
  </mxswa:SetEntityProperty>
  <mcwc:SetAttributeValue DisplayName="SetAttributeValueStep{a}" Entity="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" EntityName="{E}" />
  <Assign x:TypeArguments="mxs:Entity" To="[InputEntities(&quot;primaryEntity&quot;)]" Value="[CreatedEntities(&quot;primaryEntity#Temp&quot;)]" />
</Sequence>
```

### T10b · Set Field Value = Field — VERIFIED (DKBR-A06)

Giống T10, nhưng thay `{T3}` bằng `GetEntityProperty` có `TargetType` cụ thể của kiểu field (`x:String`, `s:DateTime`, `x:Int32`, `mxs:Money`, `mxs:EntityReference`…):

```xml
<mxswa:GetEntityProperty Attribute="{SRC_F}" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="{E}" Value="[SetAttributeValueStep{a}_1]">
  <mxswa:GetEntityProperty.TargetType>
    <InArgument x:TypeArguments="s:Type"><mxswa:ReferenceLiteral x:TypeArguments="s:Type" Value="{TYPE}" /></InArgument>
  </mxswa:GetEntityProperty.TargetType>
</mxswa:GetEntityProperty>
```

### T10c · Set Field Value = Formula — VERIFIED (DKBR-A07)

> Nếu cộng/trừ ngày, nhớ thêm `xmlns:mxsw` ở T0.

Cả 2 toán hạng (trái & phải) đều bọc qua `EvaluateExpression(SelectFirstNonNull)` trước khi vào phép toán (`Add` / `Multiply` / `Divide`; `Subtract` tương tự):

- **Phép toán số** (5 biến `SetAttributeValueStep{a}_1.._5` đều `x:Object`):
  1. `GetEntityProperty` field nguồn → `_3`
  2. `EvaluateExpression(SelectFirstNonNull, { _3 })` → `_2`
  3. `EvaluateExpression(CreateCrmType, ...)` hằng số → `_5` *(hoặc `GetEntityProperty` nếu vế phải là field)*
  4. `EvaluateExpression(SelectFirstNonNull, { _5 })` → `_4`
  5. `EvaluateExpression(Add|Multiply|Divide, { _2, _4 })` → `_1`
  6. `SetEntityProperty` nhận `[_1]` → `mcwc:SetAttributeValue` → `Assign` ngược lại.
- **Cộng ngày vào Date**: thay bước 3 bằng khai báo biến:
  ```xml
  <Variable x:TypeArguments="mxsw:XrmTimeSpan" Name="SetAttributeValueStep{a}_5">
    <Variable.Default><Literal x:TypeArguments="mxsw:XrmTimeSpan"><mxsw:XrmTimeSpan Days="7" Hours="0" Minutes="0" Months="0" Years="0" /></Literal></Variable.Default>
  </Variable>
  ```
  rồi bọc `_5` bằng `SelectFirstNonNull` (`TargetType="s:DateTime"`) → `Add({ _2, _4 })` → `_1`.

### T10d · Clear Field Value — VERIFIED (DKBR-A08)

Giống T10 nhưng **bỏ hẳn `EvaluateExpression`**. Khai báo `<Variable x:TypeArguments="x:Object" Name="SetAttributeValueStep{a}_1" />` (không gán gì = `null`) rồi truyền thẳng `Value="[SetAttributeValueStep{a}_1]"` vào `mxswa:SetEntityProperty` (với `TargetType` của cột đích: `x:String`, `mxs:EntityReference`, `s:DateTime`…).

### T11 · Set Default Value — VERIFIED (S04, DKBR-A09)

Giống hệt T10, chỉ đổi `SetAttributeValue` → `SetDefaultValue` ở 4 chỗ: DisplayName của Sequence, tên biến, `Value` của SetEntityProperty, và element `mcwc:SetDefaultValue`. Đã kiểm chứng trên Integer, Choice, String, Boolean (`"1"`).

### T12 · Show Error — VERIFIED (DKBR-A04)

> Nhớ thêm `xmlns:mcwo` ở T0. `LabelId` là GUID mới (viết thường có gạch).

```xml
<Sequence DisplayName="SetMessageStep{a}: {LABEL}">
  <mcwc:SetMessage ControlId="{F}" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="{E}" Level="[Nothing]">
    <mcwc:SetMessage.StepLabels>
      <mcwo:StepLabel Description="{XML_ESCAPED_MSG}" LabelId="{NEW_GUID}" LanguageCode="1033" />
    </mcwc:SetMessage.StepLabels>
  </mcwc:SetMessage>
</Sequence>
```

### T12b · Recommendation — VERIFIED (DKBR-A10)

> Dùng chung `mcwc:SetMessage` với Show Error, khác ở `Level="RECOMMENDATION"` và có thêm `<mcwc:SetMessage.Activities>` chứa `ActionComposite`. Nhớ thêm `xmlns:mcwo` ở T0.

```xml
<Sequence DisplayName="SetMessageStep{a}: {LABEL}">
  <mcwc:SetMessage ControlId="{F}" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="{E}" Level="RECOMMENDATION">
    <mcwc:SetMessage.Activities>
      <mxswa:ActivityReference AssemblyQualifiedName="Microsoft.Crm.Workflow.Activities.ActionComposite, Microsoft.Crm.Workflow, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35" DisplayName="ActionStep{k}: Action step">
        <mxswa:ActivityReference.Properties>
          <sco:Collection x:TypeArguments="Variable" x:Key="Variables" />
          <sco:Collection x:TypeArguments="Activity" x:Key="Activities">{các action con khi Apply, ví dụ T10}</sco:Collection>
          <sco:Collection x:TypeArguments="mcwo:StepLabel" x:Key="StepLabels">
            <mcwo:StepLabel Description="{DETAILS_XML_ESCAPED}" LabelId="{GUID_DETAILS}" LanguageCode="1033" />
          </sco:Collection>
          <x:Null x:Key="ActionId" />
          <x:Int32 x:Key="ActionType">4</x:Int32>
          <s:Guid x:Key="ProcessId">{GUID_PROCESS}</s:Guid>
          <x:String x:Key="UniqueName">id_{GUID_UNIQUE_N}ActionStep</x:String>
          <x:Null x:Key="TriggerEvents" />
          <x:Null x:Key="ActionControl" />
        </mxswa:ActivityReference.Properties>
      </mxswa:ActivityReference>
    </mcwc:SetMessage.Activities>
    <mcwc:SetMessage.StepLabels>
      <mcwo:StepLabel Description="{TITLE_XML_ESCAPED}" LabelId="{GUID_TITLE}" LanguageCode="1033" />
    </mcwc:SetMessage.StepLabels>
  </mcwc:SetMessage>
</Sequence>
```

### T13 · Độ phủ XAML: 100% VERIFIED + Proof of Generation PASS

Toàn bộ các khối XAML cần thiết để sinh Business Rule từ đơn giản đến phức tạp đều đã có mẫu thật từ DEVKITV4 (`S01–S08` + 27 BR aP tạo + 3 BR AI tự sinh `DKBR-GEN-01..03` = **38 file XAML**). Proof of Generation (compile từ DSL → XAML → Create → Activate → Backend + Maker Portal UI Designer) đã **PASS 100% trên cả 3 scope** (`All Forms`, `1 Form`, `Entity`), sẵn sàng triển khai MCP compiler/writer.

## 6. Bảng theo dõi

| Test | Đã thu | Node học được | Template |
|---|---|---|---|
| S01–S06 (BR hệ thống) | ✅ | ConditionSequence, ELSE, SetDisplayMode, SetVisibility, SetFieldRequiredLevel, SetAttributeValue (Choice), SetDefaultValue (Integer), Equal/NotEqual/Null/NotNull | T0–T11 |
| S07 (cột calculated `devkit_account_tier_calculated`) | ✅ | ELSE IF cùng sequence, EvaluateLogicalCondition And, GreaterEqual/LessThan, String, Money | T3, T4, T4b |
| S08 (cột calculated `devkit_primarycontactemailcalc`) | ✅ | Đọc bảng liên quan: `InputEntities("related_primarycontactid#contact")` → tự nạp qua `manage_schema raw_formula_definition` | Mục 7 |
| DKBR-A01 … A06 | ✅ (đều Active) | Unlock (`IsReadOnly="False"`), `mcwc:SetMessage` Error + `mcwo:StepLabel`, `GreaterThan`, đủ 11 kiểu `CreateCrmType` (kể cả Lookup 2 bước), Set Value = Field (`GetEntityProperty` → `SetEntityProperty`), lỗi cyclical reference chéo ở Scope Entity | T0, T3, T4, T7, T10b, T12 |
| DKBR-A07 … A10 | ✅ (đều Active, All Forms) | Formula (`SelectFirstNonNull` + `Add`/`Multiply`/`Divide` + `mxsw:XrmTimeSpan`), Clear (biến `x:Object` chưa gán), SetDefault (Choice/String/Boolean), Recommendation (`SetMessage Level="RECOMMENDATION"` + `ActionComposite ActionType=4`) | T0, T10c, T10d, T11, T12b |
| DKBR-B01 … B05, B08, B09 | ✅ (đều Active, Entity) | Đủ 14 toán tử Text/Number/Date, `LogicalOperator=Or`, Lookup/Owner/Customer (khác `TargetType` trong Condition `s:Guid`/`x:Null` vs Action `mxs:EntityReference`), Image chọn được trong Condition, Multi-select & File không hỗ trợ, `name` max 100 ký tự | T3, T4, T4b |
| DKBR-C01 … C04 | ✅ (C02/C03 xác nhận không hỗ trợ) | `ELSE IF` cùng `ConditionSequence`, xác nhận Designer KHÔNG hỗ trợ Nested IF / Action-then-Condition, C04 xác nhận 6 action đánh số chung Step1→Step6 | T1, T5, T6 |
| DKBR-F01 … F03 | ✅ (F02/F03 Active Entity) | Workaround bảng liên quan 100% thành công ở Scope Entity bằng cả Power Fx (F02) và Calculated (F03 + S08) | Mục 7 |
| DKBR-B06, B07, D02, D03 | ✅ (đều Active) | Compare Field (2 `GetEntityProperty`), Compare Formula (`SelectFirstNonNull` + `Add` với `TargetType=x:Null`), Scope 1 form (`processtriggerscope=1` + `processtriggerformid` + `processtrigger._formid_value`), Unicode/special chars trong `name` | T4, Mục 4.1, 4.3 |
| **DKBR-GEN-01..03** (AI tự sinh — Proof of Generation) | ✅ (3/3 Active + **UI Designer PASS**) | Kiểm chứng end-to-end compile DSL → XAML trên cả 3 scope: `GEN-01` (`714e4ca6…`, All Forms, phủ `C06` 4 nhánh + 14 steps + Recommendation Apply), `GEN-02` (`e8f6b597…`, 1 Form `Account DevKitV4`, Condition Formula + Customer Lookup + Date `XrmTimeSpan`), `GEN-03` (`9e278ae7…`, Entity + auto-gen `type=2`, disjoint fields, XML escape & tiếng Việt). 4/4 check backend + 3/3 check Maker Portal UI Designer sạch đẹp 0 lỗi | Toàn bộ T0–T12b |

## 7. Khi DSL dùng field của bảng liên quan

Ví dụ: `IF account.primarycontactid.emailaddress1 DOES NOT CONTAIN DATA …`

1. **Dừng, không sinh XAML.** BR chỉ đọc được `InputEntities("primaryEntity")`; JavaScript sinh ra cũng chỉ đọc `formContext.data.entity`. Không tự chế `related_<lookup>#<entity>` (cú pháp này là của classic workflow).
2. Báo aP lỗi `RELATED_FIELD_NOT_SUPPORTED` và đề xuất kế hoạch 2 bước:
   - Bước 1: tạo cột trung gian trên bảng chính qua `manage_schema` (`solution_name` bắt buộc, ví dụ `devkitv4`). **Phải hỏi aP trước khi tạo cột.**
     - Cột nguồn là Text thường → Power Fx: `payload.formula_expression = "'Primary Contact'.'Job Title'"` (VERIFIED: `devkit_primarycontactjobtitlefx`).
     - Cột nguồn có format **Email** → Power Fx bị từ chối (*"Columns of type String with format Email are not supported in formula columns."*). Dùng **Calculated**: tạo với `formula_source_type="calculated"` **kèm `raw_formula_definition` theo template `S08`** (`Entity="[InputEntities(&quot;related_{lookup}#{targetEntity}&quot;)]"`, `EntityName="{targetEntity}"`, `Attribute="{targetField}"`) — **VERIFIED từ `devkit_primarycontactemailcalc` + `DKBR-F03`** (không cần aP mở formula editor!).
     - Nếu muốn BR chạy trên form thì thêm cột vào form (có thể để ẩn).
   - Bước 2: thay `primarycontactid.emailaddress1` bằng cột mới trong DSL rồi làm tiếp từ mục 2.
3. Giới hạn phải nói rõ với aP: giá trị Formula/Calculated trên form chỉ cập nhật sau khi Save + load lại. Đổi lookup thì BR chưa thấy giá trị mới ngay. Cần phản hồi tức thì → JavaScript; cần validate chắc chắn ở server → plugin/real-time workflow (xem mục 09 của HTML).
4. **VERIFIED (F02, F03):** cả cột Power Fx và Calculated đều được Designer liệt kê, XAML đọc y như cột thường, và Activate thành công ở Scope = Entity (có cặp `type=1` + `type=2`).
5. Tạo cột Image trên bảng chưa có cột image custom: Dataverse tự đặt cột mới làm **Primary Image**, dù đã gửi `is_primary_image=false`. Sau đó phải `manage_schema update entityimage {"is_primary_image": true}` để trả lại (đã làm cho `devkit_brimage` trên Account).
