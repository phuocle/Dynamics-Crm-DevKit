# Rollup Column — các bước cho AI (Bước 2)

> Phân tích chi tiết và danh sách công thức cho aP nằm trong [MCP-RollupColumn-Authoring-Analysis.html](MCP-RollupColumn-Authoring-Analysis.html).
> Mẫu XAML thật lưu tại [RollupColumn-Samples/](RollupColumn-Samples/) (đã thu sẵn `R00`: `devkit_active_contact_count_rollup.xml`).

## 0. Quy tắc cứng

1. Env: `default` = DEVKITV4 (`https://dynamics-crm-devkit-v4.crm.dynamics.com`). Gọi `get_context(action="whoami")` trước khi ghi.
2. Bảng test: `account` (OTC `1`), solution: `devkitv4` (prefix `devkit_`).
3. **Quota Dataverse: tối đa 10 cột Rollup / bảng (100 / org)!** Trên `account` hiện đã có 1 cột (`devkit_active_contact_count_rollup`) → chỉ còn **9 slot trống**. Do đó chỉ tạo sẵn **8 cột P1** (`DKRU-A01..C02`, tổng 9/10 slot). Không tạo thêm cột Rollup thứ 11 trên `account`!
4. Tên cột lab: `devkit_ru_<nhóm>_<tên>` (Display Name bắt đầu bằng `DKRU-`). Cột AI tự sinh ở pha Proof of Generation bắt đầu bằng `devkit_ru_gen_` (`DKRU-GEN-`).
5. **Không tạo/sửa/xoá** cột trên DEVKITV4 nếu chưa có xác nhận của aP.
6. Chỉ dùng template XAML có nhãn **VERIFIED** ở mục 3. Node nào còn **PENDING** thì dừng và thu mẫu từ UI trước — không đoán!
7. Kiểu dữ liệu hợp lệ cho Rollup (`SourceType = 2`): **`integer`, `decimal`, `money`, `datetime`** (trong đó `datetime` chỉ cho `MIN` / `MAX`). Cấm `string`, `memo`, `boolean`, `float`, `picklist`, `lookup`, `customer`, `multipicklist`, `image`, `file`.
8. Không sửa/xoá cột managed hay cột ngoài nhóm `DKRU-`.

## 1. Tạo sẵn 8 vỏ cột Rollup P1 rỗng cho aP (chỉ chạy sau khi aP đồng ý)

Mỗi cột tạo bằng `manage_schema(resource="column", action="create", entity_name="account", solution_name="devkitv4")` với `payload.formula_source_type = "rollup"` và `payload.publish = false` (batch), cuối cùng gọi `manage_admin(resource="publish", target="account")` **1 lần duy nhất**:

| Mã | `schema_name` | `display_name` | `attribute_type` | Tuỳ chọn thêm |
|---|---|---|---|---|
| `DKRU-A01` | `devkit_ru_a01_sum_money` | `DKRU-A01 Sum Money No Filter` | `money` | `precision: 2` |
| `DKRU-A02` | `devkit_ru_a02_avg_dec` | `DKRU-A02 Avg Decimal` | `decimal` | `precision: 4` |
| `DKRU-A03` | `devkit_ru_a03_min_dt` | `DKRU-A03 Min DateTime UserLocal` | `datetime` | `format: "DateAndTime"`, `behavior: "UserLocal"` |
| `DKRU-A04` | `devkit_ru_a04_max_dtonly` | `DKRU-A04 Max DateOnly Self` | `datetime` | `format: "DateOnly"`, `behavior: "DateOnly"` |
| `DKRU-B01` | `devkit_ru_b01_hier_self` | `DKRU-B01 Hierarchy Self Sum` | `money` | `precision: 2` |
| `DKRU-B02` | `devkit_ru_b02_hier_rel` | `DKRU-B02 Hierarchy Related Sum` | `money` | `precision: 2` |
| `DKRU-C01` | `devkit_ru_c01_filters_or` | `DKRU-C01 Source OR Target AND` | `integer` | — |
| `DKRU-C02` | `devkit_ru_c02_rel_or_null` | `DKRU-C02 Target OR Null Status` | `integer` | — |

*(2 cột P2 `DKRU-D01`, `DKRU-D02` chỉ tạo sau khi đã thu xong 8 mẫu P1 và thống nhất giải phóng slot / tái sử dụng cột để không vượt giới hạn 10 Rollup trên `account`.)*

## 2. Thu mẫu XAML sau khi aP cấu hình & Save trên Rollup Editor

### 2.1 Đọc toàn bộ cột Rollup trên `account`

```json
inspect_metadata {
  "resource": "tables",
  "name": "account",
  "detail_level": "full",
  "filter": "devkit_ru_"
}
```

Kiểm tra mọi cột có `sourceType == "Rollup"` và `rawFormulaDefinition` khác rỗng.

### 2.2 Pretty-print vào `.Docs/RollupColumn-Samples/`

Lưu từng cột thành `<logicalName>.xml` (XML indent 2 space, UTF-8 no BOM).

### 2.3 Cập nhật tài liệu

Mỗi cú pháp mới thu được:
1. Chuyển mục tương ứng ở **mục 3** sang **VERIFIED (DKRU-xxx)** kèm snippet XML thật.
2. Đổi trạng thái ở mục 05 của file HTML (`⏳ Pending` → `✅ Verified`) và điền `Đã học được từ mẫu thật:` trên từng thẻ `CASES` ở mục 08.

## 3. Kho template XAML Rollup Column

### R0 · Vỏ Activity & 3 Sequence (`Source` / `Target` / `Aggregate`) — VERIFIED (`R00`: `devkit_active_contact_count_rollup`)

- Root `x:Class="XrmWorkflow00000000000000000000000000000000"`.
- Namespaces chuẩn: `xmlns`, `mcwc`, `mva`, `mxs`, `mxsq`, `mxswa`, `s`, `scg`, `srs`, `this`, `x` (không cần `sco`).
- `<mxswa:Workflow>` chứa đúng 1 `<Sequence DisplayName="RollupRuleStep1">` gồm 3 `<Sequence>` con theo thứ tự:
  1. `<Sequence DisplayName="Source">` — chứa `<Variable x:TypeArguments="x:String" Default="[Nothing]" Name="HierarchicalRelationshipName" />` khi `Use Hierarchy = No`.
  2. `<Sequence DisplayName="Target">` — khai báo quan hệ 1:N bằng:
     ```xml
     <mcwc:SetAttributeValue
       DisplayName="{childEntity}.{lookupAttr}.{relSchemaName}"
       Entity="[CreatedEntities(&quot;relatedlinked_{relSchemaName}#{lookupAttr}#{childEntity}#Temp&quot;)]"
       EntityName="{childEntity}" />
     ```
     Kèm các điều kiện lọc trên bảng con (`Entity="[InputEntities(&quot;primaryEntity&quot;)]"`, `EntityName="{childEntity}"`, `GetEntityProperty.TargetType=<x:Null />`).
  3. `<Sequence DisplayName="Aggregate">` — đọc cột cần tổng hợp (`Entity="[InputEntities(&quot;primaryEntity&quot;)]"`, `EntityName="{childEntity}"`, `TargetType=<x:Null />`) rồi gọi `EvaluateExpression` với `ExpressionOperator="Count"`, `Parameters="[New Object() { var }]"`, `TargetType=<x:Null />`.

### R1a · 5 hàm tổng hợp & Target không filter — VERIFIED (`R00`, `DKRU-A01..A04`, `C01`, `C02`)

- Tên `ExpressionOperator` chính xác (phân biệt chữ hoa/thường!):
  - **`Count`** (`R00`, `C02`)
  - **`Sum`** (`A01`, `B01`, `B02`, `C01`)
  - **`Average`** (`A02` — KHÔNG dùng `Avg`!)
  - **`Minimum`** (`A03` — KHÔNG dùng `Min`!)
  - **`Maximum`** (`A04` — KHÔNG dùng `Max`!)
- Trong `<Sequence DisplayName="Aggregate">`, CẢ `GetEntityProperty.TargetType` LẪN `EvaluateExpression.TargetType` đều là **`<x:Null />`**.
- Khi không có bất kỳ Filter nào (cả Source lẫn Target): bỏ `xmlns:mxsq`, và `<Sequence DisplayName="Target">` chỉ chứa đúng `<mcwc:SetAttributeValue ... />` (không có `<Sequence.Variables>`).

### R1b · `Use Hierarchy = Yes` & Self-Hierarchy không có Related Entity — VERIFIED (`DKRU-A04`, `B01`, `B02`, `C01`)

- `Use Hierarchy = No`: `<Variable x:TypeArguments="x:String" Default="[Nothing]" Name="HierarchicalRelationshipName" />`
- `Use Hierarchy = Yes`: `<Variable x:TypeArguments="x:String" Default="{hierarchicalRelSchemaName}" Name="HierarchicalRelationshipName" />` (VD: `Default="account_parent_account"`).
- **Self-Hierarchy (không có Related Entity):** `<Sequence DisplayName="Target" />` rỗng (bỏ luôn `xmlns:mcwc`!), và `Aggregate` đọc `EntityName="{sourceEntity}"` (VD: `account`).
- **Hierarchy + Related 1:N:** `Source` đặt `Default="{hierarchicalRelSchemaName}"`, `Target` chứa `mcwc:SetAttributeValue` của quan hệ 1:N (VD: `contact_customer_accounts`), `Aggregate` đọc `EntityName="{childEntity}"`.

### R1c · Source Entity Filters (`AND` / `OR`) — VERIFIED (`DKRU-B01`, `C01`)

- Nằm trực tiếp bên trong `<Sequence DisplayName="Source">` ngay sau `HierarchicalRelationshipName`.
- Đọc cột bằng `GetEntityProperty(Entity="[InputEntities(&quot;primaryEntity&quot;)]", EntityName="{sourceEntity}", TargetType=<x:Null />)` → `CreateCrmType` → `EvaluateCondition` → `EvaluateLogicalCondition(And|Or)`.
- Biến đánh số liên tục `RollupRuleStep1_{n}` xuyên suốt cả 3 `Sequence` (`Source` → `Target` → `Aggregate`).

### R1d · Related Entity Filters nhiều điều kiện (`AND` / `OR`, `State`, `Status`, `Boolean`, Text, `NotNull`) — VERIFIED (`R00`, `DKRU-C01`, `C02`)

- Nằm trực tiếp trong `<Sequence DisplayName="Target">` ngay sau `<mcwc:SetAttributeValue ... />`.
- Nhiều điều kiện được nối chuỗi trái-sang-phải (`EvaluateLogicalCondition` với `LogicalOperator="And"` hoặc `"Or"`).
- `CreateCrmType` subtype: `statecode` → `"State"`, `statuscode` → `"Status"`, `Picklist` → `"Picklist"`, `String` → `"String"`, `Boolean` → `"0"`/`"1"`, `Null`/`NotNull` → `<x:Null x:Key="Parameters" />`.

### R1e · P2 mở rộng (`DKRU-D01`, `D02`)

- Không phát sinh cú pháp XAML mới bắt buộc (dùng lại đúng `relatedlinked_` + `GetEntityProperty` ở trên). Có thể kiểm chứng thêm nếu cần sau khi hoàn tất Bước 2.

## 4. Pha Proof of Generation (sau khi mở khoá 100% template)

1. AI tự compile JSON → XAML cho 2–3 cột Rollup (`DKRU-GEN-*` hoặc update trực tiếp vào slot trống) phủ `SUM` + `Hierarchy` + `Source/Target Filter` + `AVG`/`MIN`/`MAX`.
2. Ghi lên DEVKITV4 qua `manage_schema(resource="column", action="create|update", payload={"formula_source_type":"rollup","raw_formula_definition":"<XAML>",...})` và publish `account`.
3. Verify 3 lớp backend:
   - `inspect_metadata(resource="tables", name="account", detail_level="full")` kiểm tra `rawFormulaDefinition` & `formulaDependencies`.
   - Gọi Web API function **`CalculateRollupField`** (qua `execute_webapi`) trên các bản ghi `account` thật để ép Dataverse tính toán đồng bộ ngay lập tức, sau đó đối chiếu kết quả bằng `query_data(mode="sql")` (so với `SUM/COUNT/MIN/MAX/AVG` trực tiếp trên `contact` / `account`)!
4. Nhờ aP mở trong **Rollup Editor UI** xác nhận load đúng mọi phần (Hierarchy, Source Filter, Related Entity, Target Filter, Aggregate) và 0 lỗi.

## 5. Pha triển khai code MCP (chỉ chạy sau khi Proof of Generation PASS)

1. Implement dưới `DynamicsCrm.DevKit.Cli/Mcp/Tools/Schema/Formula/`:
   - `RollupColumnDefinition.cs` (JSON AST + parser)
   - `RollupColumnValidator.cs` (4 kiểu đầu ra, quan hệ 1:N / Hierarchy `IsHierarchical`, DateTimeBehavior, cấm Rollup-over-Rollup & Calculated phức tạp, cấm Memo/Customer, giới hạn 10 Rollup/bảng cảnh báo)
   - `RollupColumnXamlCompiler.cs` (pure deterministic compiler)
   - `RollupColumnXamlDecompiler.cs` (`formulaText` cho `SourceType == 2` trên `inspect_metadata` + round-trip verify)
2. Tích hợp `payload.rollup_definition` vào `ManageSchemaTool` / `ManageColumnTool` / `McpInputSchemaEnricher` / `schema_tools_guide.md`, và `formulaText` vào `GetTablesTool` (và kiểm tra `FormulaReferenceHelper` cho Rollup dependencies).
3. Copy 100% mẫu XAML Rollup thật trong `.Docs/RollupColumn-Samples/` vào `DynamicsCrm.DevKit.Cli.UnitTests` làm `EmbeddedResource` (`RollupColumnFixtures.*`) + viết unit tests đầy đủ + build Release CLI + live MCP proof!
