# MCP DevKit — Hoãn publish và đọc bản nháp trong Dataverse

## Kết quả triển khai P0–P3

| Mức | Hành vi sau khi sửa | Kiểm thử hồi quy |
| --- | --- | --- |
| P0 | `ribbon.rebuild_cache` từ chối `publish=false` trước khi import marker. Chỉ `theme.apply_modern` và `theme.reset_modern` nhận cờ trong nhóm theme. Khi hoãn, tool kiểm tra đúng phạm vi và không ghi bù nếu chưa xác minh được override. | Kiểm tra số lần import, ghi và publish, cả khi bị từ chối quyền đọc override hoặc giá trị đọc lại khác yêu cầu. |
| P1 | Dùng bản nháp để đọc, sao lưu và sửa SiteMap, system view, Quick Find, dashboard, system chart, web resource và app setting. Đọc metadata có thay đổi chưa publish khi chỉnh relationship và choice. Giữ điều kiện yêu cầu dữ liệu đã publish cho các bước kiểm tra trạng thái hoạt động. | Sửa navigation hai lần với XML đã publish giữ nguyên. Kiểm tra bản sao lần hai và XML cuối. Kiểm tra tương tự cho Quick Find, control, web resource và các lỗi đọc bản nháp. |
| P2 | Khi chỉ hoãn, giữ trạng thái ghi thành công và trả `published=false` nếu có trường này. Phân biệt lỗi SDK, lỗi kiểm tra sau ghi và khôi phục thiếu liên kết. | Kiểm tra các router khi bỏ cờ, truyền `true`, truyền `false` và khi SDK báo lỗi publish. Kiểm tra cả bản xem trước và undo. |
| P3 | Schema, hướng dẫn server, app và ribbon chỉ rõ phạm vi hoãn và cách kết thúc batch. | Kiểm tra schema của năm tool nhận cờ và giá trị mặc định `true`. |

**Cách dùng.** Gom các thao tác navigation vào một mảng `operations`. Chỉ hoãn nếu lần đọc tiếp theo lấy được bản nháp và đã xác định mục tiêu publish cuối cùng. Khi tổ chức không hỗ trợ đọc bản nháp cần thiết, chẳng hạn `appsetting`, kiểm tra trạng thái trong Power Apps trước khi thử lại. Thay đổi setting cấp môi trường có thể có hiệu lực ngay. Với `app.delete` và `choice.delete`, `published` phản ánh chế độ publish của thao tác xóa do nền tảng xử lý. Không có request `PublishXml` riêng cho hai thao tác này.

**Phạm vi xác minh.** Đã chạy toàn bộ `DynamicsCrm.DevKit.Cli.UnitTests` trên .NET 10. Có 11.067 ca đạt, 0 ca lỗi và 2 ca bỏ qua do thiếu quyền tạo symlink trên Windows. Các ca kiểm tra publish dùng SDK giả lập, chưa chạy live trên Dataverse.

**Bản rà soát gốc.** Các mục 1–5 bên dưới ghi lại kết quả rà soát trước khi sửa ở `4ec960076` trên nhánh `v5.5`. Các số dòng, hành vi cũ và số liệu 858 ca kiểm thử thuộc lần rà soát đó. Đường dẫn mã nguồn tính từ [DynamicsCrm.DevKit.Cli/Mcp/](../../DynamicsCrm.DevKit.Cli/Mcp/), tên file của handler tính từ [Tools/](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/).

## 1. Trường hợp `app.update_navigation`

Ví dụ dưới đây giữ các tùy chọn của yêu cầu gốc và thêm `publish` vào **`payload`** để minh họa cách hoãn. Chỉ dùng cách này khi đã xác định cách publish sau đó.

```json
{
  "resource": "app",
  "action": "update_navigation",
  "env": "sol-unmanaged",
  "id": "0ff8f53b-5304-f211-b015-6045bd65ddf3",
  "payload": {
    "publish": false,
    "operations": [
      {
        "action": "set_navigation_options",
        "enable_collapsible_groups": false,
        "show_home": true,
        "show_pinned": false,
        "show_recents": false
      }
    ]
  }
}
```

[ManageUiTool.cs](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageUiTool.cs#L208) kiểm tra các khóa trước khi đọc cờ, mặc định là `true`. [ManageAppTool.cs](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageAppTool.cs#L999) quyết định có cần ghi và publish hay không.

| Trường hợp | Hành vi |
| --- | --- |
| Có thay đổi, bỏ qua cờ hoặc truyền `true` | Sau khi ghi, thử gửi **một** `PublishXmlRequest` gồm ID app và ID SiteMap. Nếu publish thất bại, trả `Partial` với `updated_publish_failed`. |
| Có thay đổi, truyền `false` | Vẫn ghi và gọi `ValidateApp`. Khi kiểm tra hợp lệ, trả `updated`, `published=false` và thông báo bỏ qua publish. Nếu có lỗi kiểm tra, trạng thái có thể là `updated_validation_failed`. |
| Không có thay đổi cần ghi | `no_changes`, `published=false`, không publish dù cờ là `true`. Lặp lại cùng payload không phải cách publish một bản nháp đã lưu. |
| Server chạy dry-run | `not_executed`, không ghi, không publish. |

**Vì sao có thể mất thay đổi trước đó?** `RetrieveAppModules` hợp nhất kết quả thường và chưa publish theo ID, nhưng [RetrieveSiteMap](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/ManageAppTool.cs#L2093) chỉ gọi `RetrieveMultiple`. Handler dùng kết quả đó để tính thay đổi, lưu bản sao và ghi lại `sitemapxml` **kể cả khi chỉ chỉnh tùy chọn** (dòng 824, 1025–1042, 2601–2608). Nếu XML đầu vào đã cũ, cả bản sao và lần ghi kế tiếp đều có thể thiếu thay đổi trước.

**Thử nghiệm offline có đối chứng.** Dùng `ManageAppFakeXrmEasyTests`, bật `SuppressPublish()`, đổi tên Area thành A rồi đổi tên Group thành B trong hai lần gọi `HandleUpdateNavigation`. Giữ nguyên thao tác, chỉ thay cách giả lập trả dữ liệu cho lần đọc thứ hai.

| Lần đọc thứ hai | XML gửi ở lần ghi thứ hai | Kết quả cả hai lần |
| --- | --- | --- |
| Thấy XML đã sửa lần một | Có A và B | `updated`, `published=false` |
| Vẫn thấy XML ban đầu, lưu riêng lần ghi thứ nhất | Chỉ có B, tên Area trở về giá trị cũ | `updated`, `published=false` |

Thử nghiệm chứng minh tác động của **đầu vào cũ**. Chưa đo lần đọc nào Dataverse thực sự trả về trong môi trường cụ thể. Hai lần sửa các thuộc tính độc lập cũng không nhất thiết xóa lẫn nhau.

### Chọn phạm vi publish cuối cùng

- Nếu chỉ chỉnh navigation, gom các thao tác vào một lần gọi và bỏ `publish`. Với nhiều app setting, ưu tiên `set_settings` (1–50 khóa) để lưu và publish app một lần khi có thay đổi.
- Nếu đã hoãn navigation, `manage_admin` yêu cầu vai trò `System Administrator` để publish. Ví dụ dưới yêu cầu publish app và SiteMap trên **cùng môi trường**. Kiểm tra phạm vi trước khi dùng. `include_sitemap=true` sinh `<sitemap />` **không kèm ID**, khác với `update_navigation` chỉ định ID SiteMap. Chỉ truyền `appmodules` không thêm SiteMap vào XML.
- Không gọi `manage_admin(resource='publish')` trống để kết thúc batch theo mục tiêu. Khi không có mục tiêu, [PublishCustomizationsTool.cs](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/PublishCustomizationsTool.cs#L175) chọn `PublishAllXmlAsync` cho cả tổ chức. Với công việc bất đồng bộ, kiểm tra job trước khi kết luận đã hoàn tất.

```json
{
  "resource": "publish",
  "action": "publish",
  "env": "sol-unmanaged",
  "payload": {
    "appmodules": "0ff8f53b-5304-f211-b015-6045bd65ddf3",
    "include_sitemap": true
  }
}
```

Đối chiếu `ManageAdminTool.cs:40–44,648–658` và [PublishHelper.BuildTargetedXml](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/PublishHelper.cs#L425). Luôn kiểm tra lại kết quả và nội dung đã publish. Lệnh cuối có thể chỉ publish một phần các thành phần đã sửa trước đó.

## 2. Cờ được xử lý ở đâu?

`publish=false` yêu cầu bỏ qua bước publish do tool thực hiện. Các thao tác ghi, xóa, import, xác nhận và sao lưu vẫn có thể diễn ra. Dataverse có thể tự publish khi tạo hoặc xóa thành phần. Xem [Publish customizations](https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/publish-customizations).

| Tool | Phạm vi thực tế |
| --- | --- |
| `manage_ui` | `ManageUiTool.cs:158–230` kiểm tra khóa theo resource/action rồi đặt phạm vi hoãn. `dialog` đi nhánh riêng trước đó, tự kiểm tra cờ. `theme` và `offline_profile` không cho truyền khóa này. |
| `manage_schema` | `ManageSchemaTool.cs:128–198` kiểm tra danh sách khóa riêng rồi đặt phạm vi hoãn. Ví dụ `relationship` nhận cờ, `table.delete` không nhận. |
| `manage_commanding` | `ManageCommandingTool.cs:17–29,73–98` nhận cờ cho `command` và `ribbon`. Cần xét riêng `rebuild_cache`. |
| `manage_assets` | `ManageAssetsTool.cs:18–23,92–102` cho phép cờ ở `webresource`. Không suy rộng sang report hoặc document template. |
| `manage_admin` | Các handler `audit`, `masking_rule`, `search_index` tự đọc cờ ở các action liên quan. Resource `publish` nhận danh sách mục tiêu, không có khóa `payload.publish`. |

[PublishHelper.cs](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/PublishHelper.cs#L16) dùng `AsyncLocal<bool>` và khôi phục giá trị cũ khi thoát phạm vi. Khi hoãn, các hàm publish kiểu `bool` trả `false`, `PublishAllAsync` trả `Guid.Empty`. Nhiều hàm cũng trả `false` nếu gặp lỗi thật. Vì vậy phải xét cả yêu cầu của bên gọi, phạm vi hoãn và kết quả gọi SDK.

### Các ngoại lệ cần ưu tiên

| Resource và action | Kết quả xác minh | Hệ quả |
| --- | --- | --- |
| `ribbon.rebuild_cache` | **Đã tái hiện offline** qua `ManageCommandingTool.InvokeAsync` với `RibbonRebuildCacheTests.RebuildTestEnv`, bảng `account`, ribbon rỗng và `publish=false`. Chuỗi ghi là `ImportSolution` → `PublishXml` → `ImportSolution`. Kết quả `rebuilt`, `published=false`, `needsWait=false`. | Đã publish marker tạm. Chỉ bước `PublishAllXmlAsync` sau khi khôi phục XML bị bỏ qua. Xem [RibbonMutateActions.cs](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/Ribbon/RibbonMutateActions.cs#L476), dòng 476–505 và 549–558. |
| `theme.apply_modern` | **Đã tái hiện offline** lỗi `Unknown option/payload key(s)` tại `ManageUiTool.InvokeAsync` với `payload.publish=false` trước khi ghi. Khi bỏ cờ, handler gọi trực tiếp `PublishXmlRequest` cho web resource, có thể publish app rồi thử lại sau khi ghi bổ sung. | Thêm khóa vào `ThemeKeys` chưa đủ. Phải xử lý cả cách đọc lại và nhánh ghi bổ sung ở [ManageThemeTool.cs](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/Theme/ManageThemeTool.cs#L301), dòng 301–347, 842–895. |
| `theme.reset_modern` | **Đã tái hiện offline** cùng lỗi khóa. Khi có override cần xóa và người dùng xác nhận, handler gọi `PublishAppModule` rồi đọc lại trạng thái. | Chưa có đường hoãn công khai. Nếu thêm cờ, cần tách hoãn khỏi `reset_publish_failed` và kiểm tra nội dung sau khi xóa. Xem `Theme/ThemeExtendedOperations.cs:455–480`. |

Các lệnh publish tường minh của admin, dialog, classic theme, offline profile và duplicate rule có mục đích riêng. `dialog.publish` yêu cầu `expected_version` và `expected_digest`. Không thay thế bước này bằng publish toàn tổ chức. `ribbon.update` và `ribbon.undo` có kiểm tra hoãn trước khi tạo job. Việc dashboard hoặc dialog dùng trực tiếp `PublishXmlRequest` cũng chưa đủ để kết luận bỏ qua cờ vì có kiểm tra trước khi gửi.

## 3. Trạng thái và thông báo dễ gây hiểu nhầm

### 3.1. Khi bên gọi đã yêu cầu hoãn

Bảng áp dụng cho nhánh thực sự có thay đổi và đã ghi thành công. `Partial` đặt `isError=true` trong [McpToolResults.cs](../../DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/McpToolResults.cs#L216). Một số nhánh khác trả `Success` với status chứa `publish_failed`. Không tự động lặp lại thao tác ghi, xóa hoặc khôi phục chỉ dựa vào chuỗi này.

| Resource và action | Kết quả hiện tại khi hoãn | Nguồn trong `Tools/` |
| --- | --- | --- |
| `app.set_setting`, `set_settings`, `reset_setting`, `undo` của setting | `updated_publish_failed`, `reset_publish_failed` hoặc `undone_publish_failed`. **Đã tái hiện `set_setting`** qua `AppSettingsTests.Probe` với `SuppressPublish()`, một lần lưu, không publish, trả `Success` kèm `updated_publish_failed`. | `App/AppSettings.cs:115–121,205–218,299–307,447–457,543–551` |
| `dashboard.update`, `rename`, `set_default`, `undo` | Gắn hậu tố `_publish_failed`. `create` và `set_roles` đã phân biệt hoãn. | `Dashboard/ManageDashboardTool.cs:211–215,298–353,506–554,664–678` và `Dashboard/DashboardSecurityRoles.cs:183–198` |
| `view.rename`, `set_default` | `rename` ghi cứng `Published=true` và báo đã publish. `set_default` trả cờ đúng nhưng thông báo vẫn nói đã publish. | `ManageViewTool.cs:924–933,1000–1008` |
| `view.set_state`, `copy` của system view | `set_state` trả `Partial` với `state_changed_publish_failed`. `copy` trả `created_publish_failed`. | `ManageViewTool.cs:1073–1078` và `View/ViewPersonalAndCopyOperations.cs:296–309` |
| `view.bind_control`, `update_control`, `unbind_control` | Khi `publish=false`, nhánh `!publish` khiến `published=true` dù không gọi `PublishEntity`. `table_grid` đã tách kết quả thao tác khỏi cờ đã publish. | `View/ViewCustomControlOperations.cs:204–227` và `Ui/TableGridControlOperations.cs:225–238,348–357` |
| `sitemap.delete` | `deleted_publish_failed`, thông báo thất bại và hướng dẫn publish lại. | `SiteMap/SiteMapDelete.cs:230–245` |
| `command.revert` có bảng ngữ cảnh | `Partial` với `reverted_publish_failed`. Không có tên bảng thì nhánh này không gọi helper. | `Command/CommandRevert.cs:95–110` |
| `command.delete`, `undo`, `remove_flyout_item`, `delete_group` có bảng cần publish | Nối thông báo publish bảng thất bại. Một số nhánh còn báo tiến độ đang publish dù helper sẽ bỏ qua. | `Command/CommandDelete.cs:163–168,293–297`, `Command/CommandFlyout.cs:1019–1022` và `Command/CommandGroupOperations.cs:443–449` |
| `webresource.undo` | `undone_publish_failed` và thông báo thất bại. | `ManageWebResourceTool.cs:838–849` |
| `choice.undo`, `column.undo` | `undone_publish_failed` khi khôi phục option, tạo lại choice hoặc hoàn tác công thức. | `ManageChoiceTool.cs:889–891,936–950` và `ManageColumnTool.cs:5338–5347,5457–5466` |
| `relationship.remove_target` | `Partial` với `target_removed_publish_failed`. Kết quả kiểm tra tham chiếu còn lại cần được giữ riêng. | `ManageRelationshipTool.cs:1356–1410` |
| `relationship.undo` | `!published` tự nó đủ gây cảnh báo và `Partial` với `status="partial"`, kể cả khi khôi phục đủ liên kết. | `Schema/RelationshipUndoOperation.cs:945,1044–1047,1071–1083` |

### 3.2. Khi publish thật sự thất bại hoặc không có bước publish

- **Báo nhầm là bên gọi đã tắt publish.** `webresource.create/update` dùng thông báo `publish skipped (publish=false)` cho mọi kết quả `false` (`ManageWebResourceTool.cs:486–493,612–615`). System chart cũng dùng `Not published (publish=false)` cho `create/update/rename/set_default` (`ManageChartTool.cs:647,903,981,1038`). Cần kiểm thử cả trường hợp `publish=true` và SDK ném lỗi.
- **Báo đã publish dù helper trả lỗi.** `Command/CommandHelpers.cs:557–575` bỏ qua giá trị trả về của helper khi không hoãn. `admin.audit.set_column` trả `published = publish` thay vì dùng kết quả `PublishEntities` (`Admin/AuditConfigurationOperations.cs:736–745`). `view.rename` và `set_default` ở bảng trên cũng có thể báo sai khi publish thật thất bại.
- **Cần thống nhất nghĩa của `published`.** `app.delete` gán `true` sau khi xóa (`ManageAppTool.cs:405–420`), `choice.delete` dùng `!suppressPublish` sau `DeleteOptionSetRequest` (`ManageChoiceTool.cs:780–804`), `view.copy` của personal view khởi tạo `true`. Các giá trị này không chứng minh tool đã gửi `PublishXml`. Tương tự, `publish_in_progress` của ribbon chỉ xác nhận đã khởi động job.
- **Kiểm tra cả bản xem trước.** Ví dụ `app.update` ghi cố định `Published: yes` trong dry-run (`ManageAppTool.cs:720–728`), còn `dashboard.delete` thông báo sẽ publish và báo tiến độ publish trước khi kiểm tra hoãn (`Dashboard/ManageDashboardTool.cs:400,419–424`).

## 4. Đọc bản nháp trước khi sửa tiếp

### 4.1. Metadata

Với bảng, cột, quan hệ và choice, `RetrieveAsIfPublished=true` yêu cầu đọc cả thay đổi chưa publish trên các request hỗ trợ. Cần kiểm tra cả những request **bỏ trống** thuộc tính vì mặc định lấy metadata đã publish. Giữ chế độ đọc đã publish cho các bước cần xác nhận trạng thái đang hoạt động. Xem [hướng dẫn đọc metadata của Microsoft](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/best-practices/work-with-metadata/retrieve-published-metadata).

| Đường đọc | Điều cần kiểm chứng |
| --- | --- |
| `relationship.update` | `ManageRelationshipTool.cs:538` chỉ truyền `Name`, sau đó gửi lại đối tượng metadata qua `UpdateRelationshipRequest` ở dòng 691–697. Hai lần sửa các thuộc tính khác nhau có thể dùng dữ liệu nền cũ. `delete` và nhánh tìm quan hệ dự phòng của `remove_target` cũng bỏ trống cờ ở dòng 807, 1241. |
| `choice.update` | `RetrieveOptionSetMetadata` chỉ truyền `Name`. Nó được gọi trước sửa và khi xác minh **trước** bước publish (`ManageChoiceTool.cs:252,593–606,1199–1203`). Nếu chỉ đọc được bản đã publish, kiểm tra có thể báo lỗi sau khi đã ghi. `list` và phần tìm choice theo tên cũng bỏ trống cờ (`ManageChoiceTool.cs:171`, `Helper/DisplayNameFirstResolver.cs:327`). |
| Tạo hoặc sửa UI sau thay đổi schema | `Form/FormFieldMetadata.cs:26–31` và `ManageViewTool.cs:2585–2607` không yêu cầu bản nháp ở các truy vấn này. Kiểm tra việc tìm cột và dựng layout khi schema còn chờ publish. Không suy từ một request có `true` sang toàn bộ handler. |
| `field_security.set_permissions` | `Admin/FieldSecurityMutation.cs:151` đọc `false`. Kiểm tra thứ tự khi vừa bật bảo mật cột và chưa publish. |
| `search_index.set_table` và bảo vệ publish bảng | `Admin/SearchIndexOperations.cs:244–252` đòi Change Tracking **đã publish** trước khi bật tìm kiếm. `Schema/TablePublishGuard.cs:53–80` so sánh trạng thái và kiểm tra định danh. Không đổi hàng loạt sang `true` hoặc bỏ qua xác nhận. |

Các truy vấn dữ liệu chạy thực tế như `ManageRecordTool.cs:714` hay `Data/BulkRecordDelete.cs:108` cũng dùng `false`. Chỉ xem xét đổi cách đọc khi có yêu cầu rõ ràng về bản nháp.

### 4.2. Bản ghi tùy chỉnh

`RetrieveUnpublishedRequest` và `RetrieveUnpublishedMultipleRequest` chỉ áp dụng cho bảng hỗ trợ message tương ứng. [Danh sách Web API](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/webapi/reference/retrieveunpublishedmultiple?view=dataverse-latest) có `sitemap`, `systemform`, `savedquery`, `savedqueryvisualization`, `appmodule`, `webresource` và `customcontroldefaultconfig`. Không suy ra mọi bảng thuộc solution đều hỗ trợ hoặc mọi `RetrieveMultiple` luôn trả `componentstate=0`. Kiểm tra khả năng của từng message trong org theo [hướng dẫn SDK .NET](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/org-service/use-messages).

| Đường đọc thường | Rủi ro khi dữ liệu trả về cũ |
| --- | --- |
| `app.update_navigation` | XML, tùy chọn và snapshot SiteMap có thể lỗi thời. Xem thử nghiệm ở mục 1. `app.detail` và một số nhánh `undo` cũng gọi `RetrieveSiteMap`. |
| `view.update` và các action chỉnh control | `ManageViewTool.cs:663–664,782–784,1908–1961` và `View/ViewCustomControlOperations.cs:191,275–314` đọc `savedquery`, xử lý rồi ghi XML. Cần ưu tiên sửa khi ghép `cell_updates_json` hoặc chỉnh `layoutxml`. `rename` không tự ghi lại toàn bộ XML. |
| `manage_admin(search_index, set_find_columns)` | `FindQuickFindView` đọc `savedquery` bằng `RetrieveMultiple`, sau đó tính lại và ghi `fetchxml`. Hai lần thêm hoặc bỏ cột có thể mất thay đổi trước. Xem `Admin/SearchIndexOperations.cs:313–318,355–385,412–424`. |
| `dashboard` và system chart | `Dashboard/ManageDashboardTool.cs:225–292,560–581` đọc `systemform` để lấy XML và sao lưu. `ManageChartTool.cs:881–886,2137–2219` chỉ ghi phần dữ liệu hoặc trình bày cần thay đổi. Kiểm tra bản sao, dữ liệu nền và phần XML thực sự được ghi. |
| `webresource` | `ManageWebResourceTool.cs:535–575,610,649,885–899` đọc thường để tìm và sao lưu. `update` chỉ gửi trường được chỉ định. Đổi mô tả không tự ghi đè nội dung file. |
| `app.get_settings` và các thao tác ghi setting | `App/AppSettings.cs:749–754,791–814` đọc `appsetting` qua `RetrieveMultiple`. Cần kiểm tra override trước khi so sánh, sao lưu, reset hoặc undo. `Theme/ManageThemeTool.cs:842–857` có thử đọc bản chưa publish nhưng bắt lỗi. Chưa có căn cứ dùng chung cơ chế này cho `appsetting`, `organizationsetting` hoặc `appaction`. |

**Đã có đường đọc bản nháp vẫn cần xem từng action.** `SiteMap/SiteMapOperations.cs:506–518` và `ManageAppTool.cs:1995–2016` hợp nhất kết quả, còn `ManageFormTool.cs:1256–1280` và `Ui/TableGridControlOperations.cs:455–466` có đường đọc dự phòng. `FormSecurityRoles`, `FormOrder` và `FormState` có thể trả `blocked_unpublished` để bảo vệ thay đổi đang chờ. Dialog có kiểm tra phiên bản và digest khi publish. Không coi tất cả các trường hợp này là cho phép sửa liên tiếp.

## 5. Thứ tự đề xuất và tiêu chí kiểm thử

- [x] **P0 — Chặn publish ngoài ý muốn.** Với `rebuild_cache`, đề xuất từ chối `publish=false` trước khi import marker. Kiểm tra không có import, ghi hoặc publish. Giữ kiểm thử mặc định theo chuỗi import → publish marker → khôi phục → publish toàn bộ bất đồng bộ. Ghi rõ giới hạn của theme. Nếu hỗ trợ hoãn, chỉ cho phép ở `apply_modern/reset_modern`, xử lý cả web resource và app, xác minh override theo đúng phạm vi, tránh ghi trùng khi chưa đọc được bản nháp.
- [x] **P1 — Bảo toàn thay đổi liên tiếp.** Ưu tiên SiteMap của app, system view, Quick Find, relationship và choice. Dùng bản mới nhất nhất quán cho so sánh, sao lưu và ghi. Khi không xác minh được bản nháp cần thiết, dừng trước khi ghi đè. Không âm thầm chuyển sang bản đã publish khi bị từ chối quyền, lỗi dịch vụ hoặc hủy yêu cầu. Kiểm tra thêm dashboard, chart, web resource và setting theo mục 4.
- [x] **P2 — Tách hoãn, lỗi và thành công.** Với từng nhánh ở mục 3, chạy qua router với cờ bị bỏ trống, `true`, `false` và lỗi SDK khi `true`. Đếm request, kiểm tra `isError`, `status`, `published` nếu có, nội dung, tiến độ và `nextStep`. Khi chỉ hoãn, giữ trạng thái lưu thành công và không báo lỗi publish. Giữ lỗi độc lập như xác minh thất bại, thiếu liên kết hoặc thêm vào solution thất bại. Không tự đổi khóa JSON hay hợp đồng riêng như `created_unpublished` của dialog.
- [x] **P3 — Đồng bộ hướng dẫn.** `McpInputSchemaEnricher.cs:625,680,878,1068` đã nhắc batch, dòng 1435 chưa mô tả phạm vi admin. Bổ sung điều kiện theo action trong schema, `McpServerHost.cs` và `Resources/Instructions/instructions_for_manage_app.md:41,74–83`. Nêu ngoại lệ trong `instructions_for_manage_ribbon.md:38–40`. Chỉ khuyến nghị hoãn khi biết đường đọc tiếp theo và mục tiêu publish cuối.

### Bằng chứng và giới hạn

- Đã quét các file văn bản do Git quản lý trong `v5` ở `4ec960076`, gồm **2.101 file C#** với **485 file C#** trong `DynamicsCrm.DevKit.Cli/Mcp/`. Đối chiếu 14 điểm vào `[McpServerTool]` với `devkit mcp --tools`, lần theo các nhánh liên quan từ router đến SDK và kết quả trả về. Các lệnh publish riêng của CLI trong `TaskDataSource`, `TaskWebResource` và của Shared trong `DeploymentService` nằm ngoài phạm vi cờ MCP.
- **858/858 kiểm thử CLI .NET 10 đạt**, không bỏ qua ca nào trong bộ lọc tập trung. Các ca đối chiếu chính nằm ở [DeferredPublishOptionTests](../../DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/CrossTool/DeferredPublishOptionTests.cs), [ManageAppFakeXrmEasyTests](../../DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageApp/ManageAppFakeXrmEasyTests.cs#L522), [AppSettingsTests](../../DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageApp/AppSettingsTests.cs), [RibbonRebuildCacheTests](../../DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageRibbon/RibbonRebuildCacheTests.cs#L96) và [ManageSchemaDeletePublishSuppressionTests](../../DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageSchema/ManageSchemaDeletePublishSuppressionTests.cs). Ca navigation hiện có gọi một lần `update_navigation` rồi `add_components`, chưa kiểm tra hai lần sửa cùng XML.
- Các thử nghiệm bổ sung ở mục 1–3 chạy riêng trên assembly Debug với fake hoặc router offline, không tính vào 858 ca trên. Ở thời điểm rà soát, các ca này chưa được đưa vào repo và chưa chạy live trên Dataverse. Khi kiểm chứng live, cần tách bản đã publish và bản nháp, so sánh XML, bản sao và dữ liệu sau publish theo đúng ID. Không dùng kết quả offline để kết luận mọi org trả cùng một lớp dữ liệu.
