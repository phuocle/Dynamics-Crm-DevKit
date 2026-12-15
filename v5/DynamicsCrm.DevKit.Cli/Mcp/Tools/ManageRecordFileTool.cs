using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.ServiceModel;
using System.Threading;
using System.Threading.Tasks;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class ManageRecordFileTool : McpToolBase
    {
        private readonly IOrganizationService _orgService;
        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;
        internal string _envFolder = "default";
        internal string EnvironmentHost { get; init; }
        internal bool BackupOnDelete { get; init; }
        private static readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromMinutes(5) };

        private const long MaxBase64UploadBytes = 1L * 1024 * 1024; // 1 MB
        private static readonly string[] ImageExtensions = [".gif", ".jpeg", ".jpg", ".tiff", ".tif", ".bmp", ".png"];

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;
        internal Func<ElicitRequestParams, System.Threading.CancellationToken, Task<ElicitResult>> AskUser { get; set; }

        public ManageRecordFileTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context) : this(orgService, options, context, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ManageRecordFileTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService ?? throw new ArgumentNullException(nameof(orgService));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        
        [Description(
            "Manage Dataverse File and Image column data. Actions: 'info' (read-only) | 'upload', 'download', 'delete' (upload/delete are mutations).\n" +
            "- Upload always uses the SDK block protocol (4 MB blocks) — works for any size up to the column limit\n" +
            "- Image columns: only gif/jpeg/tiff/bmp/png; download returns the thumbnail by default, use full_size=true for the full-sized image (requires CanStoreFullImage)\n" +
            "- execute_webapi BLOCKS file/image endpoints (/$value, block-protocol actions, chunked PATCH) — always use this tool instead\n\n" +
            "WHEN TO USE:\n" +
            "- Inspect a file/image column value (file id, name, size, column limits)\n" +
            "- Upload a file from a local path, an http(s) URL (auto-downloaded), or base64 (< 1 MB)\n" +
            "- Download a file or image to local disk (.devkit/{envId}/record/{entity}/{record}/)\n" +
            "- Clear a file/image column value without deleting the record\n\n" +
            "RELATED TOOLS:\n" +
            "- inspect_metadata(resource='tables') → find File/Image columns of a table\n" +
            "- manage_data(resource='record') / query_data(mode='search') → find record_id\n" +
            "- manage_schema(resource='column') → create file/image columns or raise MaxSizeInKB")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            McpServer server,
            [Description("'info', 'upload', 'download', 'delete'.")] string action = "",
            [Description("Table Display or logical name (Display Name resolved first). Required.")] string entity_name = "",
            [Description("File/Image column Display or logical name (Display Name resolved first). Required.")] string column_name = "",
            [Description("GUID of the record. Required.")] string record_id = "",
            [Description("upload: local file path or http(s) URL (auto-downloaded). Relative paths resolve against the workspace folder (auto-resolved from MCP roots or server cwd).")] string file_path = "",
            [Description("upload alternative: base64 content, files < 1 MB only. Requires file_name.")] string content_base64 = "",
            [Description("upload: override file name. Required with content_base64; default = name from path/URL.")] string file_name = "",
            [Description("download: image columns only. true = full-sized image (requires CanStoreFullImage); false = thumbnail. Default false.")] bool full_size = false,
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new ManageRecordFileTool(conn.OrgService, conn.Options, conn.Context) { _envFolder = conn.EnvFolderName };
                return worker.manage_record_file(server, action, entity_name, column_name, record_id, file_path, content_base64, file_name, full_size, cancellationToken);
            }, cancellationToken);
        }

        public async Task<CallToolResult> manage_record_file(
            McpServer server,
            [Description("'info', 'upload', 'download', 'delete'.")] string action = "",
            [Description("Table Display or logical name (Display Name resolved first). Required.")] string entity_name = "",
            [Description("File/Image column Display or logical name (Display Name resolved first). Required.")] string column_name = "",
            [Description("GUID of the record. Required.")] string record_id = "",
            [Description("upload: local file path or http(s) URL (auto-downloaded). Relative paths resolve against the workspace folder (auto-resolved from MCP roots or server cwd).")] string file_path = "",
            [Description("upload alternative: base64 content, files < 1 MB only. Requires file_name.")] string content_base64 = "",
            [Description("upload: override file name. Required with content_base64; default = name from path/URL.")] string file_name = "",
            [Description("download: image columns only. true = full-sized image (requires CanStoreFullImage); false = thumbnail. Default false.")] bool full_size = false,
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(action))
                    return Error("action is required. Valid values: 'info', 'upload', 'download', 'delete'.",
                        "Provide one of: 'info', 'upload', 'download', 'delete'.");
                if (string.IsNullOrWhiteSpace(entity_name))
                    return Error("entity_name is required.",
                        "Use inspect_metadata(resource='tables') to discover table names.");
                if (string.IsNullOrWhiteSpace(column_name))
                    return Error("column_name is required.",
                        "Use inspect_metadata(resource='tables', name=..., detail_level='full') to list File/Image columns.");
                if (!Guid.TryParse(record_id?.Trim(), out var recordId))
                    return Error("record_id must be a valid GUID.", "Use query_data(mode='search') or get_context(action='parse_url') to find the record id.");

                var entityResolved = DisplayNameFirstResolver.ResolveEntity(_orgService, entity_name.Trim(), "manage_data(resource='file')");
                if (!entityResolved.IsSuccess)
                    return entityResolved.Status == ResolveStatus.NotFound
                        ? Error(entityResolved.Error.Split("\r\n")[0],
                            "Use inspect_metadata(resource='tables') to list entities before calling manage_data(resource='file').")
                        : Error(entityResolved.Error);
                var entityLogical = entityResolved.Value.LogicalName;

                var attrResolved = DisplayNameFirstResolver.ResolveAttribute(_orgService, entityLogical, column_name.Trim(), "manage_data(resource='file')");
                if (!attrResolved.IsSuccess)
                    return attrResolved.Status == ResolveStatus.NotFound
                        ? Error(attrResolved.Error.Split("\r\n")[0],
                            $"Use inspect_metadata(resource='tables', name='{entityLogical}') to list fields before calling manage_data(resource='file').")
                        : Error(attrResolved.Error);
                var attribute = attrResolved.Value;
                var fileAttr = attribute as FileAttributeMetadata;
                var imageAttr = attribute as ImageAttributeMetadata;
                if (fileAttr == null && imageAttr == null)
                    return Error(
                        $"Column '{attribute.LogicalName}' on table '{entityLogical}' is of type '{attribute.AttributeType}' — not a file/image column.",
                        "Use inspect_metadata(resource='tables') to list columns; file columns have type 'File', image columns have type 'Image'.");

                var workspaceFolder = action.Trim() is "upload" or "download"
                    ? await WorkspaceFolderHelper.GetAsync(server)
                    : "";

                return action.Trim().ToLowerInvariant() switch
                {
                    "info" => HandleInfo(entityLogical, recordId, fileAttr, imageAttr),
                    "upload" => HandleUpload(entityLogical, recordId, fileAttr, imageAttr, file_path, content_base64, file_name, workspaceFolder),
                    "download" => HandleDownload(entityLogical, recordId, fileAttr, imageAttr, full_size, workspaceFolder),
                    "delete" => await HandleDeleteAsync(entityLogical, recordId, fileAttr, imageAttr, server, cancellationToken).ConfigureAwait(false),
                    _ => Error($"Invalid action '{action}'. Valid values: 'info', 'upload', 'download', 'delete'.",
                        "Provide one of: 'info', 'upload', 'download', 'delete'.")
                };
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        #region Actions

        private CallToolResult HandleInfo(string entityLogical, Guid recordId, FileAttributeMetadata fileAttr, ImageAttributeMetadata imageAttr)
        {
            var (record, columnLogical, primaryName, _) = RetrieveRecord(entityLogical, recordId, fileAttr, imageAttr);

            var result = BaseResult("info", entityLogical, recordId, primaryName, columnLogical, fileAttr, imageAttr);
            if (fileAttr != null)
            {
                var fileId = record.GetAttributeValue<Guid?>(columnLogical);
                result.HasValue = fileId.HasValue;
                result.FileId = fileId?.ToString();
                result.FileName = record.GetAttributeValue<string>(columnLogical + "_name");
                if (fileId.HasValue)
                {
                    var init = (InitializeFileBlocksDownloadResponse)DataverseMutationExecutor.ExecuteReadOnly(
                        _orgService,
                        new InitializeFileBlocksDownloadRequest
                        {
                            Target = new EntityReference(entityLogical, recordId),
                            FileAttributeName = columnLogical
                        });
                    result.FileSizeInBytes = init.FileSizeInBytes;
                    if (string.IsNullOrEmpty(result.FileName)) result.FileName = init.FileName;
                }
                return Success(
                    fileId.HasValue
                        ? $"File column '{columnLogical}' on {entityLogical}({recordId}): '{result.FileName}' ({result.FileSizeInBytes:N0} bytes), FileId {fileId}."
                        : $"File column '{columnLogical}' on {entityLogical}({recordId}) is empty.",
                    result);
            }
            else
            {
                var thumbnail = record.GetAttributeValue<byte[]>(columnLogical);
                var timestamp = record.GetAttributeValue<long?>(columnLogical + "_timestamp");
                result.HasValue = HasImageValue(record, columnLogical);
                result.FileSizeInBytes = thumbnail?.LongLength;
                result.ImageUrl = record.GetAttributeValue<string>(columnLogical + "_url");
                result.ImageTimestamp = timestamp;
                return Success(
                    result.HasValue == true
                        ? $"Image column '{columnLogical}' on {entityLogical}({recordId}) has an image (thumbnail {result.FileSizeInBytes:N0} bytes)."
                        : $"Image column '{columnLogical}' on {entityLogical}({recordId}) is empty.",
                    result);
            }
        }

        private CallToolResult HandleUpload(string entityLogical, Guid recordId, FileAttributeMetadata fileAttr, ImageAttributeMetadata imageAttr,
            string filePath, string contentBase64, string fileName, string workspaceFolder)
        {
            var columnLogical = (fileAttr ?? (AttributeMetadata)imageAttr).LogicalName;

            var hasPath = !string.IsNullOrWhiteSpace(filePath);
            var hasBase64 = !string.IsNullOrWhiteSpace(contentBase64);
            if (hasPath && hasBase64)
                return Error("Provide either file_path or content_base64, not both.",
                    "Pass exactly one: file_path or content_base64.");
            if (!hasPath && !hasBase64)
                return Error("upload requires file_path (local path or http(s) URL) or content_base64 (< 1 MB, with file_name).",
                    "Pass file_path (local path or http(s) URL), or content_base64 with file_name.");

            byte[] data;
            string resolvedFileName;
            string sourceDescription;
            if (hasBase64)
            {
                if (string.IsNullOrWhiteSpace(fileName))
                    return Error("file_name is required when uploading via content_base64.",
                        "Provide file_name, e.g. file_name='photo.png'.");
                data = new byte[contentBase64.Trim().Length * 3 / 4];
                if (!Convert.TryFromBase64String(contentBase64.Trim(), data, out var bytesWritten))
                    return Error("content_base64 is not valid base64.",
                        "Pass a valid base64 string (no data: URI prefix).");
                Array.Resize(ref data, bytesWritten);
                if (data.LongLength >= MaxBase64UploadBytes)
                    return Error($"content_base64 supports files < 1 MB only ({data.LongLength:N0} bytes given). Use file_path for larger files.",
                        "Use file_path instead — uploads stream via the block protocol and are only capped by the column limit.");
                resolvedFileName = fileName.Trim();
                sourceDescription = "content_base64";
            }
            else
            {
                var trimmedPath = filePath.Trim();
                if (trimmedPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    trimmedPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    var (urlData, urlFileName) = DownloadFromUrl(trimmedPath);
                    data = urlData;
                    resolvedFileName = !string.IsNullOrWhiteSpace(fileName) ? fileName.Trim() : urlFileName;
                    if (string.IsNullOrWhiteSpace(resolvedFileName))
                        return Error("Could not determine a file name from the URL. Provide file_name.",
                            "Provide file_name, e.g. file_name='logo.png'.");
                    sourceDescription = trimmedPath;
                }
                else
                {
                    var fullPath = Path.IsPathRooted(trimmedPath)
                        ? trimmedPath
                        : Path.Combine(workspaceFolder, trimmedPath);
                    if (!File.Exists(fullPath))
                        return Error($"File not found: '{fullPath}'.", "Check the path; relative paths resolve against the workspace folder (auto-resolved).");
                    data = File.ReadAllBytes(fullPath);
                    resolvedFileName = !string.IsNullOrWhiteSpace(fileName) ? fileName.Trim() : Path.GetFileName(fullPath);
                    sourceDescription = fullPath;
                }
            }

            return UploadContent(entityLogical, recordId, fileAttr, imageAttr, resolvedFileName, data, sourceDescription);
        }

        private CallToolResult UploadContent(string entityLogical, Guid recordId, FileAttributeMetadata fileAttr, ImageAttributeMetadata imageAttr,
            string fileName, byte[] data, string source, RecordFileBackup.RestoreContent backup = null)
        {
            var columnLogical = (fileAttr ?? (AttributeMetadata)imageAttr).LogicalName;
            if (imageAttr != null)
            {
                var ext = Path.GetExtension(fileName)?.ToLowerInvariant() ?? "";
                if (!ImageExtensions.Contains(ext))
                    return Error(
                        $"'{fileName}' is not a supported image type for image column '{columnLogical}'. Allowed: gif, jpeg, tiff, bmp, png.",
                        "Rename the file to a supported extension or convert it before uploading.");
            }
            var maxSizeKb = fileAttr?.MaxSizeInKB ?? imageAttr?.MaxSizeInKB;
            if (maxSizeKb.HasValue && data.LongLength > (long)maxSizeKb.Value * 1024)
            {
                if (imageAttr != null && imageAttr.CanStoreFullImage == true)
                {
                }
                else
                {
                    return Error(
                        $"File size {data.LongLength:N0} bytes exceeds the column limit MaxSizeInKB={maxSizeKb.Value} ({(long)maxSizeKb.Value * 1024:N0} bytes) on '{columnLogical}'.",
                        "Raise MaxSizeInKB via manage_schema(resource='column') (file columns max 131072 KB) or upload a smaller file. For image columns without CanStoreFullImage the platform rejects oversized uploads with ProcessImageFailure 0x80072553.");
                }
            }

            var (_, _, primaryName, _) = RetrieveRecord(entityLogical, recordId, fileAttr, imageAttr, idOnly: true);

            var blockCount = (int)((data.LongLength + FileColumnTransferHelper.BlockSize - 1) / FileColumnTransferHelper.BlockSize);
            var result = BaseResult(backup == null ? "upload" : "undo", entityLogical, recordId, primaryName, columnLogical, fileAttr, imageAttr);
            result.FileName = fileName;
            result.FileSizeInBytes = data.LongLength;
            result.BlockCount = blockCount;
            result.Sha256 = backup?.Sha256;
            if (_options.DryRun)
            {
                result.Status = "not_executed";
                return DryRun(
                    $"Would upload '{fileName}' ({data.LongLength:N0} bytes, {blockCount} block(s)) from {source} to {entityLogical}.{columnLogical} on record {recordId}.",
                    result);
            }

            var (fileId, blocks) = FileColumnTransferHelper.Upload(
                _context, _orgService, new EntityReference(entityLogical, recordId), columnLogical, fileName, data);
            result.Status = backup == null ? "uploaded" : "undone";
            result.FileId = fileId.ToString();
            result.BlockCount = blocks;
            result.RestoredFromBackup = backup?.MetaPath;
            return Success(
                $"{(backup == null ? "Uploaded" : "Restored")} '{fileName}' ({data.LongLength:N0} bytes, {blocks} block(s)) to {entityLogical}.{columnLogical} on record {recordId}. FileId: {fileId}.",
                result);
        }

        internal async Task<CallToolResult> UndoAsync(McpServer server, string backupPath, CancellationToken cancellationToken)
        {
            try
            {
                var workspace = await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false);
                var (backup, error) = RecordFileBackup.Load(backupPath, workspace, McpUndoPipeline.ResolveHost(_orgService, EnvironmentHost));
                if (error != null)
                    return error;

                var response = (RetrieveAttributeResponse)DataverseMutationExecutor.ExecuteReadOnly(_orgService, new RetrieveAttributeRequest
                {
                    EntityLogicalName = backup.EntityName,
                    LogicalName = backup.ColumnName
                });
                var fileAttr = response.AttributeMetadata as FileAttributeMetadata;
                var imageAttr = response.AttributeMetadata as ImageAttributeMetadata;
                if (backup.IsImage ? imageAttr?.CanStoreFullImage != true : fileAttr == null)
                    return Error("The original column no longer supports restoring this backup. An image backup requires a full-size image column.");

                cancellationToken.ThrowIfCancellationRequested();
                return UploadContent(backup.EntityName, backup.RecordId, fileAttr, imageAttr,
                    backup.FileName, backup.Bytes, backup.MetaPath, backup);
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private CallToolResult HandleDownload(string entityLogical, Guid recordId, FileAttributeMetadata fileAttr, ImageAttributeMetadata imageAttr,
            bool fullSize, string workspaceFolder)
        {
            var (record, columnLogical, primaryName, _) = RetrieveRecord(entityLogical, recordId, fileAttr, imageAttr);

            byte[] data;
            string downloadFileName;
            if (fileAttr != null)
            {
                var fileId = record.GetAttributeValue<Guid?>(columnLogical);
                if (!fileId.HasValue)
                    return Error($"File column '{columnLogical}' on {entityLogical}({recordId}) is empty — nothing to download.",
                        "Upload a value first with action='upload'.");
                (data, downloadFileName) = DownloadOriginal(entityLogical, recordId, record, columnLogical, isImage: false);
            }
            else if (fullSize)
            {
                if (imageAttr.CanStoreFullImage != true)
                    return Error(
                        $"Image column '{columnLogical}' does not store the full-sized image (CanStoreFullImage=false).",
                        "Call again with full_size=false to download the thumbnail, or enable full-size storage on the column via manage_schema(resource='column').");
                if (!HasImageValue(record, columnLogical))
                    return Error($"Image column '{columnLogical}' on {entityLogical}({recordId}) is empty — nothing to download.",
                        "Upload a value first with action='upload'.");
                (data, downloadFileName) = DownloadOriginal(entityLogical, recordId, record, columnLogical, isImage: true);
            }
            else
            {
                data = record.GetAttributeValue<byte[]>(columnLogical);
                if (data == null)
                    return Error($"Image column '{columnLogical}' on {entityLogical}({recordId}) is empty — nothing to download.",
                        "Upload a value first with action='upload'.");
                downloadFileName = columnLogical + DetectImageExtension(data);
            }

            var folder = DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, _envFolder, "record", entityLogical,
                FileColumnTransferHelper.SanitizeFolderName(primaryName ?? recordId.ToString()));

            Directory.CreateDirectory(folder);
            var savedPath = FileColumnTransferHelper.GetUniqueFilePath(folder, downloadFileName);
            File.WriteAllBytes(savedPath, data);
            var sha256 = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

            var result = BaseResult("download", entityLogical, recordId, primaryName, columnLogical, fileAttr, imageAttr);
            result.HasValue = true;
            result.FileName = Path.GetFileName(savedPath);
            result.FileSizeInBytes = data.LongLength;
            result.FullSize = imageAttr != null ? (bool?)fullSize : null;
            result.SavedPath = savedPath;
            result.Sha256 = sha256;
            result.Status = "downloaded";
            return Success(
                $"Downloaded {entityLogical}.{columnLogical} of record {recordId} ({data.LongLength:N0} bytes{(imageAttr != null ? (fullSize ? ", full-sized image" : ", thumbnail") : "")}) — saved to file (see savedPath).",
                result);
        }

        private async Task<CallToolResult> HandleDeleteAsync(string entityLogical, Guid recordId, FileAttributeMetadata fileAttr, ImageAttributeMetadata imageAttr, McpServer server = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (record, columnLogical, primaryName, checkVersion) = RetrieveRecord(entityLogical, recordId, fileAttr, imageAttr,
                includeVersion: BackupOnDelete && imageAttr != null && !_options.DryRun);

            var result = BaseResult("delete", entityLogical, recordId, primaryName, columnLogical, fileAttr, imageAttr);
            var askUser = AskUser ?? InteractiveConfirmation.FormHandler(server);
            var envName = string.IsNullOrWhiteSpace(_envFolder) ? "default" : _envFolder;
            var fileId = fileAttr != null ? record.GetAttributeValue<Guid?>(columnLogical) : null;
            if (fileAttr != null)
            {
                if (!fileId.HasValue)
                    return Error($"File column '{columnLogical}' on {entityLogical}({recordId}) is empty — nothing to delete.",
                        "The column is already empty — check the current value with action='info'.");
                result.FileId = fileId.Value.ToString();
                result.FileName = record.GetAttributeValue<string>(columnLogical + "_name");
                if (_options.DryRun)
                {
                    result.Status = "not_executed";
                    return DryRun($"Would delete file '{result.FileName}' (FileId {fileId.Value}) from {entityLogical}.{columnLogical} on record {recordId}. The record itself is kept.", result);
                }
                result.Status = "not_confirmed";
                var fileLabel = result.FileName ?? fileId.Value.ToString();
                var colLabel = fileAttr.DisplayName?.UserLocalizedLabel?.Label ?? columnLogical;
                var recLabel = !string.IsNullOrWhiteSpace(primaryName) ? $"\"{primaryName}\"" : recordId.ToString("D");
                var blocked = await InteractiveConfirmation.ConfirmAsync(
                    askUser, _context.BypassElicitation,
                    $"Delete file \"{fileLabel}\" from \"{colLabel}\" on {entityLogical} {recLabel} in {envName}?\nThe record itself will be kept.",
                    "confirmDeleteFile",
                    "Yes, delete file",
                    $"Deleting file from {entityLogical}.{columnLogical} on {recordId:D}",
                    cancelledResult: result,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (blocked != null) return blocked;
            }
            else
            {
                if (!HasImageValue(record, columnLogical))
                    return Error($"Image column '{columnLogical}' on {entityLogical}({recordId}) is empty — nothing to delete.",
                        "The column is already empty — check the current value with action='info'.");
                if (_options.DryRun)
                {
                    result.Status = "not_executed";
                    return DryRun($"Would clear image column {entityLogical}.{columnLogical} on record {recordId}. The record itself is kept.", result);
                }
                result.Status = "not_confirmed";
                var imgColLabel = imageAttr?.DisplayName?.UserLocalizedLabel?.Label ?? columnLogical;
                var imgRecLabel = !string.IsNullOrWhiteSpace(primaryName) ? $"\"{primaryName}\"" : recordId.ToString("D");
                var blocked = await InteractiveConfirmation.ConfirmAsync(
                    askUser, _context.BypassElicitation,
                    $"Clear image \"{imgColLabel}\" on {entityLogical} {imgRecLabel} in {envName}?\nThe record itself will be kept.",
                    "confirmDeleteImage",
                    "Yes, clear image",
                    $"Clearing image from {entityLogical}.{columnLogical} on {recordId:D}",
                    cancelledResult: result,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (blocked != null) return blocked;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var rowVersion = GetRowVersion(record);
            if (BackupOnDelete)
            {
                var host = McpUndoPipeline.ResolveHost(_orgService, EnvironmentHost);
                if (host == null)
                    return Error("Cannot back up this column before deletion because the active Dataverse environment host could not be verified.");
                if (imageAttr != null && imageAttr.CanStoreFullImage != true)
                    return Error($"Cannot back up image column '{columnLogical}' before deletion because it does not store the full-sized image (CanStoreFullImage=false).");
                if (checkVersion && string.IsNullOrWhiteSpace(rowVersion))
                    return Error("Cannot safely clear the image column because Dataverse did not return the record version.");

                try
                {
                    var workspace = await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false);
                    var (bytes, fileName) = DownloadOriginal(entityLogical, recordId, record, columnLogical, imageAttr != null);
                    if (imageAttr != null && bytes.Length == 0)
                        return Error($"Cannot back up image column '{columnLogical}' before deletion because Dataverse returned an empty full-sized image.");
                    var (current, _, _, _) = RetrieveRecord(entityLogical, recordId, fileAttr, imageAttr, includeVersion: checkVersion);
                    if (fileAttr != null ? current.GetAttributeValue<Guid?>(columnLogical) != fileId :
                        !MatchesImage(record, current, columnLogical) || (checkVersion && GetRowVersion(current) != rowVersion))
                        return Error($"Column '{columnLogical}' changed while preparing its backup. Retry deletion to read the current value.");

                    (result.BackupPath, result.MetaBackupPath) = RecordFileBackup.Save(workspace, envName, host,
                        entityLogical, recordId, columnLogical, fileName, imageAttr != null, bytes);
                    result.FileName = fileName;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return Error($"Could not back up {entityLogical}.{columnLogical} on record {recordId} before deletion. {ex.Message}",
                        "Check that the original content can be downloaded and that the workspace backup directory is writable, then retry.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (fileId.HasValue)
                DataverseMutationExecutor.Execute(_context, _orgService, new DeleteFileRequest { FileId = fileId.Value });
            else
            {
                var update = new Entity(entityLogical, recordId) { [columnLogical] = null };
                if (checkVersion)
                {
                    update.RowVersion = rowVersion;
                    DataverseMutationExecutor.Execute(_context, _orgService, new UpdateRequest
                    {
                        Target = update,
                        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                    });
                }
                else
                    DataverseMutationExecutor.Update(_context, _orgService, update);
            }
            result.Status = "deleted";
            return McpToolResults.Success(
                $"Deleted value of {(fileAttr != null ? "file" : "image")} column {entityLogical}.{columnLogical} on record {recordId}. The record itself was not deleted.",
                result, includeTextDetail: BackupOnDelete);
        }

        #endregion

        #region Helpers

        private (Entity Record, string Column, string PrimaryName, bool CheckVersion) RetrieveRecord(string entityLogical, Guid recordId,
            FileAttributeMetadata fileAttr, ImageAttributeMetadata imageAttr, bool idOnly = false, bool includeVersion = false)
        {
            var columnLogical = (fileAttr ?? (AttributeMetadata)imageAttr).LogicalName;
            var metadata = (RetrieveEntityResponse)DataverseMutationExecutor.ExecuteReadOnly(
                _orgService,
                new RetrieveEntityRequest
                {
                    LogicalName = entityLogical,
                    EntityFilters = EntityFilters.Entity | EntityFilters.Attributes
                });
            var primaryNameAttr = metadata.EntityMetadata.PrimaryNameAttribute;
            var checkVersion = includeVersion && metadata.EntityMetadata.IsOptimisticConcurrencyEnabled == true;

            ColumnSet columns;
            if (idOnly)
            {
                columns = new ColumnSet(false);
            }
            else
            {
                var colName = columnLogical;
                var columnPrefix = colName + "_";
                var names = metadata.EntityMetadata.Attributes
                    .Where(a => a.LogicalName == colName || a.LogicalName.StartsWith(columnPrefix, StringComparison.Ordinal))
                    .Select(a => a.LogicalName)
                    .ToList();
                if (!string.IsNullOrEmpty(primaryNameAttr) && !names.Contains(primaryNameAttr))
                    names.Add(primaryNameAttr);
                if (checkVersion)
                    names.Add("versionnumber");
                columns = new ColumnSet(names.ToArray());
            }

            var record = _orgService.Retrieve(entityLogical, recordId, columns);
            var primaryName = !idOnly && !string.IsNullOrEmpty(primaryNameAttr) ? record.GetAttributeValue<string>(primaryNameAttr) : null;
            return (record, columnLogical, primaryName, checkVersion);
        }

        private (byte[] Data, string FileName) DownloadOriginal(string entityLogical, Guid recordId, Entity record, string columnLogical, bool isImage)
        {
            var (bytes, serverName) = FileColumnTransferHelper.Download(_orgService, new EntityReference(entityLogical, recordId), columnLogical);
            var fileName = isImage
                ? FirstNonEmpty(serverName, columnLogical + DetectImageExtension(bytes))
                : FirstNonEmpty(serverName, record.GetAttributeValue<string>(columnLogical + "_name"), "file.bin");
            return (bytes, fileName);
        }

        private static bool HasImageValue(Entity record, string columnLogical) =>
            record.GetAttributeValue<byte[]>(columnLogical) != null || record.GetAttributeValue<long?>(columnLogical + "_timestamp").HasValue;

        private static bool MatchesImage(Entity original, Entity current, string columnLogical) =>
            original.GetAttributeValue<long?>(columnLogical + "_timestamp") == current.GetAttributeValue<long?>(columnLogical + "_timestamp") &&
            original.GetAttributeValue<byte[]>(columnLogical).AsSpan().SequenceEqual(current.GetAttributeValue<byte[]>(columnLogical));

        private static string GetRowVersion(Entity record) =>
            record.RowVersion ?? record.GetAttributeValue<long?>("versionnumber")?.ToString(CultureInfo.InvariantCulture);

        private static ManageRecordFileResult BaseResult(string action, string entityLogical, Guid recordId, string primaryName,
            string columnLogical, FileAttributeMetadata fileAttr, ImageAttributeMetadata imageAttr)
        {
            return new ManageRecordFileResult
            {
                Action = action,
                EntityName = entityLogical,
                RecordId = recordId.ToString(),
                RecordPrimaryName = primaryName,
                ColumnName = columnLogical,
                ColumnType = fileAttr != null ? "file" : "image",
                MaxSizeInKB = fileAttr?.MaxSizeInKB ?? imageAttr?.MaxSizeInKB,
                IsPrimaryImage = imageAttr?.IsPrimaryImage,
                CanStoreFullImage = imageAttr?.CanStoreFullImage
            };
        }

        private (byte[] data, string fileName) DownloadFromUrl(string url)
        {
            var response = _httpClient.GetAsync(url).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
            var data = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            var segment = new Uri(url).AbsolutePath.Split('/').LastOrDefault(s => !string.IsNullOrEmpty(s));
            var fileName = segment == null ? null : Uri.UnescapeDataString(segment);
            return (data, fileName);
        }

        private static string DetectImageExtension(byte[] data)
        {
            if (data.Length >= 4)
            {
                if (data[0] == 0x89 && data[1] == 0x50) return ".png";
                if (data[0] == 0xFF && data[1] == 0xD8) return ".jpg";
                if (data[0] == 0x47 && data[1] == 0x49) return ".gif";
                if (data[0] == 0x42 && data[1] == 0x4D) return ".bmp";
                if ((data[0] == 0x49 && data[1] == 0x49) || (data[0] == 0x4D && data[1] == 0x4D)) return ".tiff";
            }
            return ".png";
        }

        private static string FirstNonEmpty(params string[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        #endregion
    }
}
