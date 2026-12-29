#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate;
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
            "display_name", "description", "file_path", "type", "type_filter", "max_records", "include_content", "include_managed", "backup_path", "publish", "dependencies"
        ];

        private static readonly string[] ReportKeys =
        [
            "file_path", "description", "language", "name_filter", "max_records",
            "dataset_name", "fetchxml", "entity_name", "output_folder", "prefilter", "backup_path", "force",
            "visibility", "related_entities", "parent_report", "categories", "category_codes"
        ];

        [McpServerTool(
            Name = "manage_assets",
            Title = "Manage Dataverse web resources, SSRS reports, and Word/Excel document templates",
            ReadOnly = false,
            Idempotent = false,
            Destructive = true,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Manage Dataverse web resources, SSRS reports (including local RDL datasets), and Word/Excel document templates.\n" +
            "- 'webresource': list | detail | create | update | delete | undo\n" +
            "- 'report': list | detail | create (local .rdl file only) | download | update | delete | undo | list_datasets | validate_dataset | add_dataset | update_dataset | delete_dataset (dataset actions are local .rdl only)\n" +
            "- 'document_template': list | detail | download | inspect | generate | validate | create (live) | update | delete | undo | activate | deactivate | share | unshare (requires payload.scope='organization'|'personal'; share/unshare are personal-only; solution_name is blocked)\n" +
            "Note: report create and dataset actions operate on local .rdl files only; creating a live report in Dataverse requires CLI 'devkit report --type upload --create'.\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://instructions_for_manage_webresource | sections: list_detail; create, update, delete\n" +
            "- docs://instructions_for_manage_report | sections: actions; local_files, update_language, local_datasets\n" +
            "- docs://instructions_for_manage_document_template | sections: actions, local_files, word, excel\n" +
            "- docs://instructions_for_views | sections: add_dataset=fetchxml_query")]
        public Task<CallToolResult> InvokeAsync(
            McpServer? server = null,
            string? resource = null,
            string? action = null,
            [Description("Web resource GUID/display/unique name, report GUID/name/.rdl filename, or document_template GUID")] string? id = null,
            [Description("Create/update name (webresource: unique) or list substring")] string? name = null,
            [Description("Unmanaged solution Display or unique name (not used for document_template).")] string? solution_name = null,
            JsonObject? payload = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Task.FromResult(Error("resource is required.", "Valid values: 'webresource', 'report', 'document_template'."));

            var normalizedResource = resource.Trim().ToLowerInvariant();
            if (normalizedResource is not ("webresource" or "report" or "document_template"))
                return Task.FromResult(Error($"Invalid resource '{resource.Trim()}'.", "Valid values: 'webresource', 'report', 'document_template'."));

            if (normalizedResource == "document_template")
            {
                var (templateRequest, parseError) = DocumentTemplateRequest.Parse(action, id, name, solution_name, payload);
                if (parseError != null)
                    return Task.FromResult(parseError);

                return McpToolInvocation.InvokeAsync(connections, env, async conn =>
                {
                    var worker = new DocumentTemplateWorker(
                        conn.OrgServiceAsync,
                        conn.Metadata,
                        conn.Options,
                        conn.Context,
                        conn.EnvFolderName,
                        conn.EnvironmentHost,
                        InteractiveConfirmation.FormHandler(server),
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken));
                    return await worker.ExecuteAsync(templateRequest!, cancellationToken).ConfigureAwait(false);
                }, cancellationToken);
            }

            var p = McpPayload.From(payload);
            var (allowedKeys, docUri) = normalizedResource == "webresource"
                ? (WebResourceKeys, "docs://instructions_for_manage_webresource")
                : (ReportKeys, "docs://instructions_for_manage_report");
            var keyError = p.ValidateAllowedKeys(allowedKeys, $"manage_assets({normalizedResource})", docUri,
                ["resource", "action", "id", "name", "solution_name", "env"]);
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
                            backup_path: p.GetString("backup_path"),
                            include_managed: p.GetBool("include_managed", false),
                            dependencies: GetOptionalStringList(p, "dependencies")).ConfigureAwait(false);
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
                        backup_path: p.GetString("backup_path"),
                        force: p.GetBool("force", false),
                        visibility: GetOptionalStringList(p, "visibility"),
                        related_entities: GetOptionalStringList(p, "related_entities"),
                        parent_report: GetOptionalClearableString(p, "parent_report"),
                        categories: GetOptionalCategoryList(p, "categories"),
                        category_codes: GetOptionalCategoryList(p, "category_codes")).ConfigureAwait(false);
                }
                catch (ArgumentException ex)
                {
                    return Error(ex.Message, "Check payload types and retry.");
                }
            }, cancellationToken);
        }

        private static string? GetOptionalClearableString(McpPayload payload, string key)
        {
            if (!payload.HasKey(key))
                return null;
            var el = payload.GetJsonElement(key);
            if (el is { ValueKind: System.Text.Json.JsonValueKind.Null })
                return "";
            if (el is { ValueKind: System.Text.Json.JsonValueKind.String })
                return el.Value.GetString() ?? "";
            throw new ArgumentException($"payload.{key} must be a string.");
        }

        private static string[]? GetOptionalStringList(McpPayload payload, string key)
        {
            if (!payload.HasKey(key))
                return null;
            var el = payload.GetJsonElement(key);
            if (el is { ValueKind: System.Text.Json.JsonValueKind.Null })
                return null;
            if (el is { ValueKind: System.Text.Json.JsonValueKind.String } && string.IsNullOrWhiteSpace(el.Value.GetString()))
                return [];
            return payload.GetStringArray(key);
        }

        private static string[]? GetOptionalCategoryList(McpPayload payload, string key)
        {
            if (!payload.HasKey(key))
                return null;
            var el = payload.GetJsonElement(key);
            if (el is not { } value || value.ValueKind == System.Text.Json.JsonValueKind.Null)
                return null;
            if (value.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                var list = new System.Collections.Generic.List<string>();
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind == System.Text.Json.JsonValueKind.Number)
                        list.Add(item.GetRawText());
                    else if (item.ValueKind == System.Text.Json.JsonValueKind.String)
                        list.Add(item.GetString() ?? "");
                    else
                        throw new ArgumentException($"payload.{key} items must be integer category codes (1-4) or category names.");
                }
                return list.ToArray();
            }
            if (value.ValueKind == System.Text.Json.JsonValueKind.Number)
                return [value.GetRawText()];
            if (value.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var s = value.GetString() ?? "";
                return string.IsNullOrWhiteSpace(s) ? [] : [s];
            }
            throw new ArgumentException($"payload.{key} must be an array of category codes (1-4) or category names.");
        }
    }
}
