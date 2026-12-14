#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    [McpServerToolType]
    public sealed class ManageAssetsTool(IMcpConnectionResolver connections) : McpToolBase
    {
        private static readonly string[] WebResourceKeys =
        [
            "display_name", "description", "file_path", "type", "type_filter", "max_records", "include_content", "backup_path", "publish"
        ];

        private static readonly string[] ReportKeys =
        [
            "file_path", "description", "language", "name_filter", "max_records",
            "dataset_name", "fetchxml", "entity_name", "output_folder", "prefilter", "backup_path"
        ];

        [McpServerTool(
            Name = "manage_assets",
            Title = "Manage Dataverse web resources and SSRS reports",
            ReadOnly = false,
            Idempotent = false,
            Destructive = true,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Manage file-backed Dataverse assets: Web Resources (JS, HTML, CSS, XML, PNG, JPG, GIF, XAP, XSL, ICO, SVG, RESX) and SSRS Reports (including local RDL dataset authoring).\n\n" +
            "RESOURCES & ACTIONS:\n" +
            "- 'webresource': list | detail | create | update | delete | undo\n" +
            "- 'report': list | detail | create (local .rdl file only) | download | update | delete | undo | add_dataset (local .rdl only) | update_dataset (local .rdl only)\n" +
            "Note: report create, add_dataset, and update_dataset operate on local .rdl files only; creating a live report in Dataverse requires CLI 'devkit report --type upload --create'.\n\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://instructions_for_manage_webresource | sections: list/detail=list_detail; create, update, delete\n" +
            "- docs://instructions_for_manage_report | sections: actions; local_files, update_language, local_datasets\n" +
            "- docs://instructions_for_views | sections: add_dataset=fetchxml_query")]
        public Task<CallToolResult> InvokeAsync(
            McpServer? server = null,
            [Description("Required: 'webresource' or 'report'.")] string? resource = null,
            [Description("Action for the selected resource (see tool description and schema enum).")] string? action = null,
            [Description("Target selector: web_resource_id (GUID/Display/unique name) or report_id (GUID, name, or .rdl filename).")] string? id = null,
            [Description("webresource: unique name (create) or contains filter (list); report: new report name (create) or name_filter (list).")] string? name = null,
            [Description("Unmanaged solution Display or unique name.")] string? solution_name = null,
            [Description("Resource-specific JSON object (see payload schema properties).")] JsonObject? payload = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Task.FromResult(Error("resource is required.", "Valid values: 'webresource', 'report'."));

            var normalizedResource = resource.Trim().ToLowerInvariant();
            if (normalizedResource is not ("webresource" or "report"))
                return Task.FromResult(Error($"Invalid resource '{resource.Trim()}'.", "Valid values: 'webresource', 'report'."));

            var p = McpPayload.From(payload);
            var (allowedKeys, docUri) = normalizedResource == "webresource"
                ? (WebResourceKeys, "docs://instructions_for_manage_webresource")
                : (ReportKeys, "docs://instructions_for_manage_report");
            var keyError = p.ValidateAllowedKeys(allowedKeys, $"manage_assets({normalizedResource})", docUri);
            if (keyError != null)
                return Task.FromResult(keyError);

            return McpToolInvocation.InvokeAsync(connections, env, async conn =>
            {
                try
                {
                    var publish = p.GetBool("publish", true);
                    using var publishScope = publish ? null : PublishHelper.SuppressPublish();

                    var effectiveId = !string.IsNullOrWhiteSpace(id)
                        ? id.Trim()
                        : (Guid.TryParse(name?.Trim(), out _) ? name!.Trim() : "");
                    var effectiveName = !string.IsNullOrWhiteSpace(name)
                        ? name.Trim()
                        : (!string.IsNullOrWhiteSpace(id) && !Guid.TryParse(id.Trim(), out _) ? id.Trim() : "");

                    if (normalizedResource == "webresource")
                    {
                        var includeContent = p.GetBool("include_content", false);
                        var worker = new ManageWebResourceTool(conn.OrgService, conn.Options, conn.Context)
                        {
                            _envId = conn.EnvFolderName,
                            EnvironmentHost = conn.EnvironmentHost,
                            AskUser = InteractiveConfirmation.FormHandler(server)
                        };
                        var normalizedWrAction = action?.Trim().ToLowerInvariant() ?? "";
                        if ((includeContent && normalizedWrAction == "detail") || normalizedWrAction is "delete" or "undo")
                            worker._workspaceFolder = await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false);

                        return await worker.manage_webresource_async(
                            action ?? "",
                            effectiveId,
                            effectiveName,
                            p.GetString("display_name"),
                            p.GetString("description"),
                            p.GetString("file_path"),
                            p.GetString("type"),
                            solution_name ?? "",
                            p.GetString("type_filter"),
                            p.GetInt("max_records", 50),
                            includeContent,
                            cancellationToken,
                            backup_path: p.GetString("backup_path")).ConfigureAwait(false);
                    }

                    var nameFilter = p.HasKey("name_filter") ? p.GetString("name_filter") : effectiveName;
                    return await new ManageReportTool(conn.OrgServiceAsync, conn.Options, conn.Context, conn.ConnectionInfo)
                    {
                        _envFolder = conn.EnvFolderName,
                        AskUser = InteractiveConfirmation.FormHandler(server)
                    }.manage_report(
                        server,
                        action ?? "",
                        effectiveId,
                        p.GetString("file_path"),
                        effectiveName,
                        p.GetString("description"),
                        p.GetString("language"),
                        solution_name ?? "",
                        nameFilter,
                        p.GetInt("max_records", 50),
                        p.GetString("dataset_name"),
                        p.GetString("fetchxml"),
                        p.GetString("entity_name"),
                        p.GetString("output_folder"),
                        p.GetBool("prefilter", true),
                        cancellationToken,
                        backup_path: p.GetString("backup_path")).ConfigureAwait(false);
                }
                catch (ArgumentException ex)
                {
                    return Error(ex.Message, "Check payload types and retry.");
                }
            }, cancellationToken);
        }
    }
}
