# Calculated Column — các bước cho AI (Bước 1)

> Phân tích chi tiết và danh sách công thức cho aP nằm trong [MCP-CalculatedColumn-Authoring-Analysis.html](MCP-CalculatedColumn-Authoring-Analysis.html).
> Mẫu XAML thật lưu tại [CalculatedColumn-Samples/](CalculatedColumn-Samples/) (cùng 2 mẫu nền `S07`, `S08` trong [BusinessRule-Samples/](BusinessRule-Samples/)).

## 0. Quy tắc cứng

1. Env: `default` = DEVKITV4 (`https://dynamics-crm-devkit-v4.crm.dynamics.com`). Gọi `get_context(action="whoami")` trước khi ghi.
2. Bảng test: `account` (OTC `1`), solution: `devkitv4` (prefix `devkit_`).
3. Tên cột lab: `devkit_calc_<nhóm>_<tên>` (Display Name bắt đầu bằng `DKCC-`). Cột AI tự sinh ở pha Proof of Generation bắt đầu bằng `devkit_calc_gen_` (`DKCC-GEN-`).
4. **Không tạo/sửa/xoá** cột trên DEVKITV4 nếu chưa có xác nhận của aP.
5. Chỉ dùng template XAML có nhãn **VERIFIED** ở mục 3. Hàm/node nào còn **PENDING** thì dừng và thu mẫu từ UI trước — không đoán!
6. Kiểu dữ liệu hợp lệ cho Calculated (`SourceType = 1`): `string`, `integer`, `decimal`, `money`, `boolean`, `datetime`, `picklist`. Cấm `memo`, `float`, `lookup`, `customer`, `multipicklist`, `image`, `file`.
7. **3 ràng buộc Validator đã VERIFIED từ UI DEVKITV4:**
   - **Cấm `Memo`** (`DKCC-D01`): cột `Multiple lines of text` không được xuất hiện ở cả Condition lẫn Action (khác Business Rule!).
   - **Cấm polymorphic `Customer`** (`DKCC-E03`): cột kiểu `Customer` (`devkit_brcustomer`) không load được trong Calculated Editor.
   - **Khớp `DateTimeBehavior` (không chỉ `Format`)** (`DKCC-D03`): cột đích `DateOnly` chỉ chấp nhận cột nguồn có `Behavior = DateOnly` trong Action/Date functions (cột `Format = DateOnly` nhưng `Behavior = TimeZoneIndependent` như `v4_dateonly` bị chặn `"You can only use a Date Only type of field."`). So sánh Field-vs-Field khác behavior trong Condition (`v4_dateonly < lastusedincampaign`) vẫn hợp lệ (`DKCC-E03`).
8. Không sửa/xoá cột managed hay cột ngoài nhóm `DKCC-`.

## 1. Tạo sẵn vỏ cột Calculated rỗng cho aP (chỉ chạy sau khi aP đồng ý)

Mỗi cột P1 tạo bằng `manage_schema(resource="column", action="create", entity_name="account", solution_name="devkitv4")` với `payload.formula_source_type = "calculated"` và `payload.publish = false` (batch), cuối cùng gọi `manage_admin(resource="publish", target="account")` **1 lần duy nhất**:

| Mã | `schema_name` | `display_name` | `attribute_type` | Tuỳ chọn thêm |
|---|---|---|---|---|
| `DKCC-A01` | `devkit_calc_a01_strfuncs` | `DKCC-A01 String Functions` | `string` | `max_length: 500` |
| `DKCC-B01` | `devkit_calc_b01_decmath` | `DKCC-B01 Decimal Nested Math` | `decimal` | `precision: 4` |
| `DKCC-B02` | `devkit_calc_b02_money` | `DKCC-B02 Money Math & OR` | `money` | `precision: 2` |
| `DKCC-C01` | `devkit_calc_c01_dt_add` | `DKCC-C01 DateTime Add & NOW` | `datetime` | `format: "DateAndTime"`, `behavior: "UserLocal"` |
| `DKCC-C02` | `devkit_calc_c02_dt_sub` | `DKCC-C02 DateTime Subtract` | `datetime` | `format: "DateAndTime"`, `behavior: "UserLocal"` |
| `DKCC-C03` | `devkit_calc_c03_dt_diff` | `DKCC-C03 DateTime Diff` | `integer` | — |
| `DKCC-D01` | `devkit_calc_d01_bool` | `DKCC-D01 Boolean & Text Ops` | `boolean` | `true_label: "Yes"`, `false_label: "No"` |
| `DKCC-D02` | `devkit_calc_d02_choice` | `DKCC-D02 Choice Output` | `picklist` | `options: [{"label":"Low","value":100000000},{"label":"Medium","value":100000001},{"label":"High","value":100000002}]` |
| `DKCC-D03` | `devkit_calc_d03_dateonly` | `DKCC-D03 DateOnly Behavior` | `datetime` | `format: "DateOnly"`, `behavior: "DateOnly"` |
| `DKCC-E01` | `devkit_calc_e01_related` | `DKCC-E01 Related N:1 Condition` | `string` | `max_length: 300` |

*(4 cột P2 `DKCC-E02..E05` chỉ tạo nếu aP muốn test mở rộng.)*

## 2. Thu mẫu XAML sau khi aP cấu hình & Save trên Formula Editor

### 2.1 Đọc toàn bộ cột Calculated trên `account`

```json
inspect_metadata {
  "resource": "tables",
  "name": "account",
  "detail_level": "full"
}
```

Lọc các cột có `sourceType == "Calculated"` và `logicalName` bắt đầu bằng `devkit_calc_` (kèm `devkit_account_tier_calculated`, `devkit_primarycontactemailcalc`), kiểm tra `rawFormulaDefinition` khác rỗng.

### 2.2 Pretty-print vào `.Docs/CalculatedColumn-Samples/`

Lưu từng cột thành file `<DKCC-ID>_<LogicalName>.xml` (pretty-print XML indent 2 space, bỏ XML declaration nếu muốn dễ diff).

### 2.3 Cập nhật tài liệu

Mỗi hàm/node mới thấy được:
1. Thêm template vào **mục 3** của file này với nhãn **VERIFIED (DKCC-xxx)**.
2. Đổi trạng thái ở mục 05 của file HTML (`⏳ Pending` → `✅ Verified`) và điền phần `Đã học được từ mẫu thật:` trên từng thẻ `CASES` ở mục 08.

## 3. Kho template XAML Calculated Column

### C0 · Vỏ Activity & 2 quy tắc vàng — VERIFIED (15/15 mẫu)

- `x:Class="XrmWorkflow00000000000000000000000000000000"` (GUID rỗng).
- Namespaces chuẩn (ZERO namespace thêm cho mọi hàm): `xmlns`, `mcwc`, `mva`, `mxs`, `mxsq` (chỉ cần khi có `EvaluateCondition`/`EvaluateLogicalCondition`), `mxswa`, `s`, `scg`, `sco`, `srs`, `this`, `x`.
- `ConditionStep1` (`ConditionSequence`, `Wait="False"`, `ContainsElseBranch="False"`).
- **Quy tắc `TargetType` trong Action (`SetAttributeValueStep`):** MỌI `GetEntityProperty`, `CreateCrmType`, `SelectFirstNonNull`, và `EvaluateExpression` (hàm/toán tử) bên trong `SetAttributeValueStep` đều dùng **`TargetType = <OutputColumnClrType>`** — ngay cả khi tham số mang kiểu khác (VD: `Integer "3"` trong `AddHours` có `TargetType="s:DateTime"`; `v4_datetime` & `Now()` trong `DiffInMinutes` có `TargetType="x:Int32"`; `Decimal "0.9"` trong `Money * 0.9` có `TargetType="mxs:Money"`). Riêng trong Condition: `GetEntityProperty` dùng `<x:Null />`, `CreateCrmType` dùng kiểu CLR của cột đang so sánh.
- **Quy tắc `SelectFirstNonNull`:** MỌI đối số đưa vào hàm hoặc toán tử đều phải bọc `EvaluateExpression("SelectFirstNonNull", [New Object() { rawVar }])` (kể cả kết quả trung gian của hàm/toán tử lồng nhau). Gán lá trực tiếp (1 hằng / 1 field không qua hàm/toán tử) KHÔNG bọc.

### C1 · Unconditional (Không có IF) — VERIFIED (`S08`, `DKCC-A01`)

1 nhánh `ConditionBranchStep2` duy nhất với `Variable x:Boolean Default="False" Name="True"` + `CreateCrmType(Boolean, "true")` → `Condition="[True]"`.

### C2 · Chuỗi IF / ELSE IF / ELSE, AND / OR, Omitted ELSE — VERIFIED (`S07`, `DKCC-B02`, `DKCC-E04`)

- Tất cả nhánh phẳng trong cùng 1 `ConditionSequence`, mỗi nhánh đúng **1** `Sequence DisplayName="SetAttributeValueStep{n}"` gán vào `Attribute="{selfColumn}"`.
- `AND` / `OR`: `EvaluateLogicalCondition` với `LogicalOperator="And"` hoặc `"Or"`.
- Bỏ `ELSE` (`DKCC-E04`): không thêm nhánh `Condition="[True]"` ở cuối; `ContainsElseBranch` vẫn là `False`.

### C3 · Đọc cột bảng cha N:1 (Condition & Action) — VERIFIED (`S08`, `DKCC-A01`, `DKCC-E01`, `DKCC-E05`)

```xml
<mxswa:GetEntityProperty Attribute="{targetField}" Entity="[InputEntities(&quot;related_{lookupLogicalName}#{targetEntity}&quot;)]" EntityName="{targetEntity}" Value="[{var}]">
  <mxswa:GetEntityProperty.TargetType>
    <InArgument x:TypeArguments="s:Type">
      <!-- Trong Condition: <mxswa:ReferenceLiteral x:TypeArguments="s:Type"><x:Null /></mxswa:ReferenceLiteral> -->
      <!-- Trong Action:    <mxswa:ReferenceLiteral x:TypeArguments="s:Type" Value="{OutputColumnClrType}" /> -->
      <mxswa:ReferenceLiteral x:TypeArguments="s:Type" Value="{OutputColumnClrType}" />
    </InArgument>
  </mxswa:GetEntityProperty.TargetType>
</mxswa:GetEntityProperty>
```

### C4a · String functions (`Concat`, `TrimLeft`, `TrimRight`) — VERIFIED (`DKCC-A01`, `E01`, `E02`)

- `Concat`: N-ary — nhận toàn bộ đối số (đã bọc `SelectFirstNonNull`) trong **1 mảng** `[New Object() { a1, a2, ..., aN }]`.
- `TrimLeft` / `TrimRight`: `[New Object() { strNonNullVar, countIntNonNullVar }]` (hằng số nguyên `CreateCrmType(Integer, "2")` mang `TargetType="x:String"`).

### C4b · Nested Arithmetic, Số âm & Money — VERIFIED (`DKCC-B01`, `B02`, `E05`)

- Toán tử 2 ngôi: `Add`, `Subtract`, `Multiply`, `Divide` với `[New Object() { leftNonNullVar, rightNonNullVar }]`.
- **Số âm (VD `-1.25`):** mã hoá thành `Subtract(SelectFirstNonNull(CreateCrmType(Integer, "0")), SelectFirstNonNull(CreateCrmType(Decimal, "1.25")))`!
- **Money * Decimal:** `CreateCrmType(Decimal, "0.9")` (hoặc `"1.1"`) mang `TargetType="mxs:Money"`.

### C4c · `Now` & 5 hàm `Add*` — VERIFIED (`DKCC-C01`)

- `Now`: `ExpressionOperator="Now"`, `<InArgument x:TypeArguments="s:Object[]" x:Key="Parameters" xml:space="preserve">[New Object() {  }]</InArgument>`, `TargetType="{OutputColumnClrType}"`.
- `AddHours`, `AddDays`, `AddWeeks`, `AddMonths`, `AddYears`: **`[New Object() { countIntNonNullVar, dateNonNullVar }]`** (**số trước, ngày sau!**), `TargetType="s:DateTime"`.

### C4d · 5 hàm `Subtract*` — VERIFIED (`DKCC-C02`)

- `SubtractHours`, `SubtractDays`, `SubtractWeeks`, `SubtractMonths`, `SubtractYears`: **`[New Object() { countIntNonNullVar, dateNonNullVar }]`** (**số trước, ngày sau!**), `TargetType="s:DateTime"`.

### C4e · 5 hàm `DiffIn*` — VERIFIED (`DKCC-C03`)

- `DiffInMinutes`, `DiffInHours`, `DiffInDays`, `DiffInMonths`, `DiffInYears`: **`[New Object() { startDateNonNullVar, endDateNonNullVar }]`** (**ngày đầu trước, ngày cuối sau!**), mọi node con kể cả `GetEntityProperty(DateTime)` và `Now` đều mang `TargetType="x:Int32"`.

### C4f · 7 kiểu đầu ra & Condition Text/Null/Field-vs-Field — VERIFIED (`DKCC-D01`, `D02`, `E03`)

- `String`: `CreateCrmType(String, "val", "String")`, `TargetType="x:String"` (Dataverse ép `maxLength=4000`).
- `Integer`: `CreateCrmType(Integer, "100")`, `TargetType="x:Int32"`.
- `Decimal`: `CreateCrmType(Decimal, "10.5")`, `TargetType="x:Decimal"`.
- `Money`: `CreateCrmType(Money, "1000")`, `TargetType="mxs:Money"`.
- `Boolean`: `CreateCrmType(Boolean, "1")` (Yes) / `"0"` (No), `TargetType="x:Boolean"` (nhánh unconditional/ELSE dùng `"true"`).
- `Picklist`: `CreateCrmType(OptionSetValue, "100000002", "Picklist")`, `TargetType="mxs:OptionSetValue"`.
- `DateTime`: `TargetType="s:DateTime"` (hằng `DateOnly` literal sẽ xác nhận ở pha Proof of Generation).
- Condition operators đã verify: `Equal`, `NotEqual`, `GreaterThan`, `GreaterEqual`, `LessThan`, `Contains`, `DoesNotContain`, `BeginsWith`, `DoesNotBeginWith`, `EndsWith`, `DoesNotEndWith`, `Null`, `NotNull` (`Parameters` = `<x:Null />`), Field-vs-Field (`Parameters` = `[New Object() { otherFieldVar }]`).

### C4g · Calculated Chaining — VERIFIED (`DKCC-E02`)

- Đọc cột Calculated khác bằng `GetEntityProperty` giống hệt cột thường. Validator kiểm tra vòng lặp (cycle) và độ sâu tối đa 5 cấp.

## 4. Pha Proof of Generation (sau khi mở khoá 100% template)

1. AI tự compile JSON → XAML cho 3 cột `DKCC-GEN-01..03` (phủ String + Nested Math + Date/Time + Related N:1 + Choice/Boolean).
2. Gọi `manage_schema(resource="column", action="create", entity_name="account", solution_name="devkitv4", payload={"formula_source_type":"calculated","raw_formula_definition":"<XAML>",...})`.
3. Verify 3 lớp backend:
   - `inspect_metadata(resource="tables", name="account", detail_level="full")` đọc lại `rawFormulaDefinition` & `formulaDependencies`.
   - `query_data(mode="sql")` đọc giá trị tính toán thật của 3 cột trên các bản ghi `account` có sẵn để xác nhận SQL runtime trả đúng số/chuỗi/ngày!
4. Nhờ aP mở 3 cột `DKCC-GEN-*` trong **Formula Editor UI** xác nhận hiển thị đúng mọi nhánh/hàm và 0 lỗi. Lưu làm sample data.

## 5. Pha triển khai code MCP (chỉ chạy sau khi Proof of Generation PASS)

1. Implement dưới `DynamicsCrm.DevKit.Cli/Mcp/Tools/Schema/` (hoặc subnamespace `Tools.Formula`):
   - `CalculatedColumnDefinition.cs` (JSON AST + IR)
   - `CalculatedColumnValidator.cs` (metadata + date behavior + related N:1 + max depth + read-only checks)
   - `CalculatedColumnXamlCompiler.cs` (pure deterministic compiler)
   - `CalculatedColumnXamlDecompiler.cs` + `CalculatedColumnTextRenderer.cs` (round-trip + `formulaText` cho `inspect_metadata`)
2. Tích hợp `payload.calculated_definition` vào `ManageColumnTool` / `ManageSchemaTool` / `McpInputSchemaEnricher` / `schema_tools_guide.md`.
3. Copy 100% mẫu XAML thật trong `.Docs/CalculatedColumn-Samples/` vào `DynamicsCrm.DevKit.Cli.UnitTests` làm `EmbeddedResource` và viết test round-trip + validator + authoring end-to-end.
