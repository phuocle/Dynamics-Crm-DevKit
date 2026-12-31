#nullable enable
using DynamicsCrm.DevKit.Shared.Services;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate
{
    internal sealed class DocumentTemplateWorker : McpToolBase
    {
        private readonly IOrganizationServiceAsync2 _orgServiceAsync;
        private readonly MetadataService? _metadataService;
        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;
        private readonly string _envFolderName;
        private readonly string? _environmentHost;
        private readonly Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? _askUser;
        private readonly Func<Task<string>> _resolveWorkspaceAsync;
        private readonly DocumentTemplateStore _store;

        internal DocumentTemplateWorker(
            IOrganizationServiceAsync2 orgServiceAsync,
            MetadataService? metadataService,
            McpDryRunOptions options,
            McpExecutionContext context,
            string envFolderName,
            string? environmentHost,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string>> resolveWorkspaceAsync)
        {
            _orgServiceAsync = orgServiceAsync ?? throw new ArgumentNullException(nameof(orgServiceAsync));
            _metadataService = metadataService;
            _options = options ?? new McpDryRunOptions();
            _context = context ?? new McpExecutionContext(false);
            _envFolderName = string.IsNullOrWhiteSpace(envFolderName) ? "default" : envFolderName;
            _environmentHost = McpUndoPipeline.NormalizeHost(environmentHost);
            _askUser = askUser;
            _resolveWorkspaceAsync = resolveWorkspaceAsync ?? throw new ArgumentNullException(nameof(resolveWorkspaceAsync));
            _store = new DocumentTemplateStore(_orgServiceAsync, _metadataService);
        }

        private bool IsDryRun => _options.DryRun || _context.MutationsBlocked;

        internal async Task<CallToolResult> ExecuteAsync(DocumentTemplateRequest req, CancellationToken cancellationToken)
        {
            try
            {
                return req.Action switch
                {
                    "list" => await HandleListAsync(req, cancellationToken).ConfigureAwait(false),
                    "detail" => await HandleDetailAsync(req, cancellationToken).ConfigureAwait(false),
                    "download" => await HandleDownloadAsync(req, cancellationToken).ConfigureAwait(false),
                    "inspect" => await HandleInspectAsync(req).ConfigureAwait(false),
                    "validate" => await HandleValidateAsync(req).ConfigureAwait(false),
                    "generate" => await HandleGenerateAsync(req, cancellationToken).ConfigureAwait(false),
                    "create" => await HandleCreateAsync(req, cancellationToken).ConfigureAwait(false),
                    "update" => await HandleUpdateAsync(req, cancellationToken).ConfigureAwait(false),
                    "delete" => await HandleDeleteAsync(req, cancellationToken).ConfigureAwait(false),
                    "undo" => await HandleUndoAsync(req, cancellationToken).ConfigureAwait(false),
                    "activate" => await HandleSetStatusAsync(req, cancellationToken).ConfigureAwait(false),
                    "deactivate" => await HandleSetStatusAsync(req, cancellationToken).ConfigureAwait(false),
                    "share" => await HandleShareAsync(req, cancellationToken).ConfigureAwait(false),
                    "unshare" => await HandleShareAsync(req, cancellationToken).ConfigureAwait(false),
                    _ => Error($"Unsupported action '{req.Action}'.", details: new { code = "invalid_action" })
                };
            }
            catch (OperationCanceledException)
            {
                return Error("Document template operation was cancelled.", "Retry if you still need the result.", new { code = "cancelled", action = req.Action, scope = req.Scope.ScopeName });
            }
            catch (TimeoutException)
            {
                return Error(
                    $"Document template '{req.Action}' timed out; server outcome may be unknown.",
                    "Run action='list' or action='detail' to verify state before retrying to avoid duplicates.",
                    new { code = "outcome_unknown", action = req.Action, scope = req.Scope.ScopeName });
            }
            catch (FaultException<OrganizationServiceFault> ex)
            {
                return Error(
                    $"Dataverse fault during document_template '{req.Action}' ({req.Scope.ScopeName}): {ex.Detail?.Message ?? ex.Message}",
                    "Check privileges, record existence in the selected scope, and input values.",
                    new { code = "dataverse_fault", action = req.Action, scope = req.Scope.ScopeName, errorCode = ex.Detail?.ErrorCode });
            }
            catch (FaultException ex)
            {
                return Error(
                    $"Dataverse service fault during document_template '{req.Action}': {ex.Message}",
                    "Check connection and privileges in the selected scope.",
                    new { code = "dataverse_fault", action = req.Action, scope = req.Scope.ScopeName });
            }
            catch (ArgumentException ex)
            {
                return Error(ex.Message, "Check arguments and retry.", new { code = "invalid_argument", action = req.Action, scope = req.Scope.ScopeName });
            }
            catch (IOException ex)
            {
                return Error($"File I/O error during document_template '{req.Action}': {ex.Message}", "Check file path permissions and workspace access.", new { code = "io_error", action = req.Action, scope = req.Scope.ScopeName });
            }
            catch (Exception ex)
            {
                return Error($"Unexpected error during document_template '{req.Action}': {ex.Message}", "Check inputs and retry.", new { code = "unexpected_error", action = req.Action, scope = req.Scope.ScopeName });
            }
        }

        private async Task<CallToolResult> HandleListAsync(DocumentTemplateRequest req, CancellationToken cancellationToken)
        {
            var (items, truncated) = await _store.ListAsync(
                req.Scope, req.Name, req.DocumentType, req.EntityName, req.LanguageCode, req.MaxRecords, cancellationToken).ConfigureAwait(false);

            var projected = items.Select(i => new
            {
                id = i.Id.ToString("D"),
                name = i.Name,
                documentType = i.DocumentType,
                entityName = i.EntityName,
                languageCode = i.LanguageCode,
                templateStatus = i.TemplateStatus,
                modifiedOn = i.ModifiedOn,
                warning = i.Warning
            }).ToArray();

            var hint = truncated ? "Results were truncated. Narrow the query using name, document_type, entity_name, or language_code." : null;
            return Success(
                $"Listed {projected.Length} {req.Scope.ScopeName} document template(s){(truncated ? " (truncated)" : "")}.",
                new
                {
                    action = "list",
                    scope = req.Scope.ScopeName,
                    returnedCount = projected.Length,
                    truncated,
                    items = projected
                },
                hint);
        }

        private async Task<CallToolResult> HandleDetailAsync(DocumentTemplateRequest req, CancellationToken cancellationToken)
        {
            var item = await _store.GetDetailAsync(req.Scope, req.Id!.Value, cancellationToken).ConfigureAwait(false);
            return Success(
                $"Retrieved {req.Scope.ScopeName} document template '{item.Name}' ({item.Id:D}).",
                new
                {
                    action = "detail",
                    scope = req.Scope.ScopeName,
                    item = ProjectDetailItem(item, req.Scope.IsPersonal)
                });
        }

        private async Task<CallToolResult> HandleDownloadAsync(DocumentTemplateRequest req, CancellationToken cancellationToken)
        {
            var workspace = await GetWorkspaceRootAsync().ConfigureAwait(false);
            var snapshot = await _store.GetDownloadSnapshotAsync(req.Scope, req.Id!.Value, cancellationToken).ConfigureAwait(false);
            var mappedType = DocumentTemplateRequest.FromOptionValue(snapshot.Item.RawDocumentType);
            if (!mappedType.HasValue)
            {
                return Error(
                    $"Template '{snapshot.Item.Id:D}' has unknown documenttype '{snapshot.Item.RawDocumentType?.ToString() ?? "null"}'; cannot determine file extension.",
                    "Inspect the template in Dataverse before downloading.",
                    new { code = "unknown_document_type", id = snapshot.Item.Id.ToString("D") });
            }

            var (bytes, decodeErrCode, decodeErrMsg) = OfficePackageValidator.DecodeBoundedBase64(snapshot.ContentBase64);
            if (decodeErrCode != null)
                return Error(decodeErrMsg!, "Verify the template content in Dataverse.", new { code = decodeErrCode, id = snapshot.Item.Id.ToString("D") });

            var validation = OfficePackageValidator.ValidatePackage(bytes!, mappedType.Value, expectedEntityName: snapshot.Item.EntityName, requireCrmBinding: false);
            if (!validation.Safe)
            {
                return Error(
                    $"Downloaded template '{snapshot.Item.Id:D}' failed Office package safety validation.",
                    "The stored package is corrupted or unsafe and was not written to disk.",
                    new { code = "unsafe_package", issues = validation.Issues });
            }

            if (IsDryRun)
            {
                var (previewFile, previewSource) = TemplateArtifactWriter.PreviewPaths(
                    workspace, _envFolderName, req.Scope, "downloads", snapshot.Item.Id, "download", mappedType.Value);
                return DryRun(
                    $"Would download {req.Scope.ScopeName} {DocumentTemplateRequest.GetTypeName(mappedType.Value)} template '{snapshot.Item.Name}' ({bytes!.Length:N0} bytes) to '{previewFile}'.",
                    new
                    {
                        action = "download",
                        scope = req.Scope.ScopeName,
                        dryRun = true,
                        id = snapshot.Item.Id.ToString("D"),
                        documentType = DocumentTemplateRequest.GetTypeName(mappedType.Value),
                        previewFilePath = previewFile,
                        previewSourcePath = previewSource,
                        sizeBytes = bytes.Length,
                        sha256 = validation.Sha256
                    });
            }

            var manifest = new TemplateSourceManifest
            {
                SchemaVersion = 1,
                EnvironmentHost = _environmentHost,
                Scope = req.Scope.ScopeName,
                Id = snapshot.Item.Id.ToString("D"),
                SourceKind = "downloaded",
                DocumentType = DocumentTemplateRequest.GetTypeName(mappedType.Value),
                EntityName = snapshot.Item.EntityName,
                LanguageCode = snapshot.Item.LanguageCode,
                Version = snapshot.Item.Version,
                Sha256 = validation.Sha256
            };

            var (filePath, sourcePath) = TemplateArtifactWriter.WriteTemplateWithManifest(
                workspace, _envFolderName, req.Scope, "downloads", snapshot.Item.Id, "download", mappedType.Value, bytes!, manifest);

            return Success(
                $"Downloaded {req.Scope.ScopeName} template '{snapshot.Item.Name}' ({bytes!.Length:N0} bytes) to '{filePath}'.",
                new
                {
                    action = "download",
                    scope = req.Scope.ScopeName,
                    id = snapshot.Item.Id.ToString("D"),
                    name = snapshot.Item.Name,
                    documentType = DocumentTemplateRequest.GetTypeName(mappedType.Value),
                    filePath,
                    sourcePath,
                    sizeBytes = bytes.Length,
                    sha256 = validation.Sha256,
                    originStatus = _environmentHost != null ? "manifest_recorded" : "unknown",
                    warnings = validation.Warnings
                });
        }

        private async Task<CallToolResult> HandleInspectAsync(DocumentTemplateRequest req)
        {
            var workspace = await GetWorkspaceRootAsync().ConfigureAwait(false);
            var (resolvedPath, pathErrCode, pathErrMsg) = OfficePackageValidator.ResolveSafeWorkspacePath(req.FilePath!, workspace, mustExist: true);
            if (pathErrCode != null)
                return Error(pathErrMsg!, "Provide a file path inside the workspace.", new { code = pathErrCode });

            var (bytes, readErrCode, readErrMsg) = OfficePackageValidator.ReadBoundedBytes(resolvedPath!);
            if (readErrCode != null)
                return Error(readErrMsg!, "Verify the file exists, is non-empty, and is under 10 MiB.", new { code = readErrCode });

            var inspect = OfficeLayoutInspector.Inspect(bytes!, req.DocumentType!.Value, Path.GetFileName(resolvedPath!));
            return Success(
                $"Inspected {DocumentTemplateRequest.GetTypeName(req.DocumentType.Value)} file ({inspect.FileKind}): {inspect.Anchors.Count} anchor(s), {inspect.Bindings.Count} binding(s).",
                new
                {
                    action = "inspect",
                    scope = req.Scope.ScopeName,
                    documentType = DocumentTemplateRequest.GetTypeName(req.DocumentType.Value),
                    fileKind = inspect.FileKind,
                    inputSha256 = inspect.InputSha256,
                    sizeBytes = inspect.SizeBytes,
                    anchorsTruncated = inspect.AnchorsTruncated,
                    anchors = inspect.Anchors,
                    bindings = inspect.Bindings,
                    warnings = inspect.Warnings,
                    issues = inspect.Issues
                });
        }

        private async Task<CallToolResult> HandleValidateAsync(DocumentTemplateRequest req)
        {
            var workspace = await GetWorkspaceRootAsync().ConfigureAwait(false);
            var (resolvedPath, pathErrCode, pathErrMsg) = OfficePackageValidator.ResolveSafeWorkspacePath(req.FilePath!, workspace, mustExist: true);
            if (pathErrCode != null)
                return Error(pathErrMsg!, "Provide a file path inside the workspace.", new { code = pathErrCode });

            var (bytes, readErrCode, readErrMsg) = OfficePackageValidator.ReadBoundedBytes(resolvedPath!);
            if (readErrCode != null)
                return Error(readErrMsg!, "Verify the file exists, is non-empty, and is under 10 MiB.", new { code = readErrCode });

            var validation = OfficePackageValidator.ValidatePackage(
                bytes!, req.DocumentType!.Value, Path.GetFileName(resolvedPath!), req.EntityName, requireCrmBinding: true);

            var origin = OfficePackageValidator.ResolveOrigin(
                resolvedPath!, workspace, req.SourcePath, req.SourceHost, _environmentHost,
                req.Scope, req.DocumentType, req.EntityName, validation.Sha256 ?? "");

            var allWarnings = validation.Warnings.Concat(origin.Warnings).ToList();
            var allIssues = validation.Issues.Concat(origin.Errors).ToList();
            var bindingStatus = validation.BindingStatus;
            var isMetadataX2 = req.DocumentType == DocumentTemplateType.Excel
                && (origin.Manifest?.SourceKind?.StartsWith("metadata_x2", StringComparison.OrdinalIgnoreCase) == true);
            if (isMetadataX2)
            {
                if (string.Equals(bindingStatus, "matched", StringComparison.OrdinalIgnoreCase))
                    bindingStatus = "unverified";
                if (!allWarnings.Any(w => w.Code == "non_native_excel_table"))
                    allWarnings.Add(new PackageIssue("non_native_excel_table",
                        "Excel template was generated via experimental metadata-only profile (X2) and is not accepted by Dataverse documenttemplate create (-2147087952)."));
            }
            var valid = allIssues.Count == 0;
            var readyForUpload = valid && !isMetadataX2 && validation.ReadyForUpload && origin.Status != "mismatch";

            return Success(
                $"Validated {DocumentTemplateRequest.GetTypeName(req.DocumentType.Value)} template: valid={valid}, bindingStatus={bindingStatus}, origin={origin.Status}, readyForUpload={readyForUpload}.",
                new
                {
                    action = "validate",
                    scope = req.Scope.ScopeName,
                    documentType = DocumentTemplateRequest.GetTypeName(req.DocumentType.Value),
                    valid,
                    bindingStatus,
                    readyForUpload,
                    origin = origin.Status,
                    contentChanged = origin.ContentChanged,
                    manifestPath = origin.ManifestPath,
                    sizeBytes = validation.SizeBytes,
                    sha256 = validation.Sha256,
                    checks = validation.Checks,
                    warnings = allWarnings,
                    issues = allIssues
                });
        }

        private async Task<CallToolResult> HandleGenerateAsync(DocumentTemplateRequest req, CancellationToken cancellationToken)
        {
            var workspace = await GetWorkspaceRootAsync().ConfigureAwait(false);
            var docType = req.DocumentType!.Value;

            // Validate provisioned language when available.
            var provisioned = await _store.TryGetProvisionedLanguagesAsync(cancellationToken).ConfigureAwait(false);
            if (provisioned != null && !provisioned.Contains(req.LanguageCode!.Value))
            {
                return Error(
                    $"Language code {req.LanguageCode.Value} is not provisioned in this Dataverse organization.",
                    $"Use one of the provisioned LCIDs: {string.Join(", ", provisioned)}.",
                    new { code = "language_not_provisioned", languageCode = req.LanguageCode.Value, provisionedLanguages = provisioned });
            }

            // Read optional layout file (for compose) and verify input_sha256 on same buffer.
            byte[]? layoutBytes = null;
            if (!string.IsNullOrWhiteSpace(req.FilePath))
            {
                var (resolvedLayout, pErr, pMsg) = OfficePackageValidator.ResolveSafeWorkspacePath(req.FilePath, workspace, mustExist: true);
                if (pErr != null)
                    return Error(pMsg!, "Check payload.file_path.", new { code = pErr });

                var (bytes, rErr, rMsg) = OfficePackageValidator.ReadBoundedBytes(resolvedLayout!);
                if (rErr != null)
                    return Error(rMsg!, "Verify payload.file_path is a readable Office file under 10 MiB.", new { code = rErr });

                var actualSha = OfficePackageValidator.ComputeSha256Hex(bytes!);
                if (!string.Equals(actualSha, req.InputSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return Error(
                        "Layout file has changed since inspect (input_sha256 mismatch).",
                        "Re-run action='inspect' on the current file and pass the fresh inputSha256 and anchors.",
                        new { code = "stale_layout", expectedSha256 = req.InputSha256, actualSha256 = actualSha });
                }

                var safetyCheck = OfficePackageValidator.ValidatePackage(bytes!, docType, Path.GetFileName(resolvedLayout!), requireCrmBinding: false);
                if (!safetyCheck.Safe)
                {
                    return Error(
                        "Input layout file failed Office package safety validation.",
                        "Fix package issues (corrupt ZIP, macros, DTD, or wrong extension) and retry.",
                        new { code = "unsafe_layout", issues = safetyCheck.Issues });
                }

                layoutBytes = bytes;
            }

            // Read optional seed file and verify origin is not cross-org mismatch.
            byte[]? seedBytes = null;
            string? seedHash = null;
            if (!string.IsNullOrWhiteSpace(req.SeedPath))
            {
                var (resolvedSeed, sErr, sMsg) = OfficePackageValidator.ResolveSafeWorkspacePath(req.SeedPath, workspace, mustExist: true);
                if (sErr != null)
                    return Error(sMsg!, "Check payload.seed_path.", new { code = sErr });

                var (bytes, rErr, rMsg) = OfficePackageValidator.ReadBoundedBytes(resolvedSeed!);
                if (rErr != null)
                    return Error(rMsg!, "Verify payload.seed_path is a readable Office file under 10 MiB.", new { code = rErr });

                var seedCheck = OfficePackageValidator.ValidatePackage(bytes!, docType, Path.GetFileName(resolvedSeed!), requireCrmBinding: false);
                if (!seedCheck.Safe)
                    return Error("Seed file failed Office package safety validation.", "Use a clean native seed from this org.", new { code = "unsafe_seed", issues = seedCheck.Issues });

                seedHash = seedCheck.Sha256;
                var seedOrigin = OfficePackageValidator.ResolveOrigin(
                    resolvedSeed!, workspace, null, req.SourceHost, _environmentHost,
                    req.Scope, docType, req.EntityName, seedHash ?? "");
                if (seedOrigin.Status == "mismatch")
                {
                    return Error(
                        "Seed file origin does not match the active Dataverse environment.",
                        "Use a native seed exported from the target environment.",
                        new { code = "cross_environment_seed", issues = seedOrigin.Errors });
                }

                seedBytes = bytes;
            }

            var entityMetadata = await _store.GetEntityMetadataAsync(req.EntityName!, cancellationToken).ConfigureAwait(false);
            if (entityMetadata == null)
                return Error($"Table '{req.EntityName}' metadata could not be loaded.", "Verify payload.entity_name.", new { code = "entity_not_found" });

            TemplateBuildResult buildResult;
            if (docType == DocumentTemplateType.Word)
            {
                buildResult = req.Mode == "blank"
                    ? WordTemplateBuilder.BuildBlank(entityMetadata, req.Relationships)
                    : (layoutBytes != null
                        ? WordTemplateBuilder.BuildComposeFromLayout(layoutBytes, entityMetadata, req.Mappings!, req.Relationships)
                        : WordTemplateBuilder.BuildComposeFromColumns(entityMetadata, req.Columns!, req.Relationships));
            }
            else
            {
                var view = await _store.GetViewInfoAsync(req.ViewId!.Value, req.IsPersonalView, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(view.EntityName) &&
                    !string.Equals(view.EntityName, req.EntityName, StringComparison.OrdinalIgnoreCase))
                {
                    return Error(
                        $"View '{req.ViewId.Value:D}' belongs to table '{view.EntityName}', not '{req.EntityName}'.",
                        "Select a view belonging to payload.entity_name.",
                        new { code = "view_entity_mismatch", viewEntity = view.EntityName, requestedEntity = req.EntityName });
                }

                string? exportWarning = null;
                string? seedSourceKind = null;
                if (seedBytes == null)
                {
                    var (exportedBytes, warn) = await _store
                        .TryExportExcelSeedAsync(entityMetadata, view, req.Columns, cancellationToken)
                        .ConfigureAwait(false);
                    if (exportedBytes != null)
                    {
                        seedBytes = exportedBytes;
                        seedHash = OfficePackageValidator.ComputeSha256Hex(exportedBytes);
                        seedSourceKind = req.Mode == "blank" ? "dataverse_export_blank" : "dataverse_export_compose";
                    }
                    else
                    {
                        exportWarning = warn;
                    }
                }

                buildResult = req.Mode == "blank"
                    ? ExcelTemplateBuilder.BuildBlank(entityMetadata, view, req.Columns!, seedBytes, seedSourceKind)
                    : ExcelTemplateBuilder.BuildCompose(entityMetadata, view, req.Columns!, seedBytes, layoutBytes, req.Mappings, seedSourceKind);

                if (!string.IsNullOrWhiteSpace(exportWarning))
                    buildResult.MappingReport.Warnings.Add(exportWarning);
            }

            var jobGuid = Guid.NewGuid();
            var jobId = jobGuid.ToString("N");
            var outputSha = OfficePackageValidator.ComputeSha256Hex(buildResult.PackageBytes);

            if (IsDryRun)
            {
                var (previewFile, previewSource) = TemplateArtifactWriter.PreviewPaths(
                    workspace, _envFolderName, req.Scope, "generated", jobGuid, $"generate-{req.Mode}", docType);
                return DryRun(
                    $"Would generate {DocumentTemplateRequest.GetTypeName(docType)} template ({req.Mode}) for '{req.EntityName}' at '{previewFile}'.",
                    new
                    {
                        action = "generate",
                        scope = req.Scope.ScopeName,
                        dryRun = true,
                        mode = req.Mode,
                        documentType = DocumentTemplateRequest.GetTypeName(docType),
                        entityName = req.EntityName,
                        jobId,
                        previewFilePath = previewFile,
                        previewSourcePath = previewSource,
                        bindingStatus = buildResult.BindingStatus,
                        readyForUpload = buildResult.ReadyForUpload,
                        mappingReport = buildResult.MappingReport
                    });
            }

            var manifest = new TemplateSourceManifest
            {
                SchemaVersion = 1,
                EnvironmentHost = _environmentHost,
                Scope = req.Scope.ScopeName,
                JobId = jobId,
                Mode = req.Mode,
                SourceKind = buildResult.SourceKind,
                DocumentType = DocumentTemplateRequest.GetTypeName(docType),
                EntityName = req.EntityName,
                LanguageCode = req.LanguageCode,
                Sha256 = outputSha,
                SeedHash = seedHash,
                ViewId = req.ViewId?.ToString("D"),
                Columns = req.Columns,
                Relationships = req.Relationships
            };

            var (filePath, sourcePath) = TemplateArtifactWriter.WriteTemplateWithManifest(
                workspace, _envFolderName, req.Scope, "generated", jobGuid, $"generate-{req.Mode}", docType, buildResult.PackageBytes, manifest);

            return Success(
                $"Generated {DocumentTemplateRequest.GetTypeName(docType)} template ({req.Mode}) for '{req.EntityName}' at '{filePath}' (readyForUpload={buildResult.ReadyForUpload}).",
                new
                {
                    action = "generate",
                    scope = req.Scope.ScopeName,
                    mode = req.Mode,
                    documentType = DocumentTemplateRequest.GetTypeName(docType),
                    entityName = req.EntityName,
                    jobId,
                    filePath,
                    sourcePath,
                    sizeBytes = buildResult.PackageBytes.Length,
                    sha256 = outputSha,
                    bindingStatus = buildResult.BindingStatus,
                    readyForUpload = buildResult.ReadyForUpload,
                    mappingReport = buildResult.MappingReport
                });
        }

        private async Task<CallToolResult> HandleCreateAsync(DocumentTemplateRequest req, CancellationToken cancellationToken)
        {
            var workspace = await GetWorkspaceRootAsync().ConfigureAwait(false);
            var docType = req.DocumentType!.Value;

            var (bytes, validation, origin, prepErr) = PrepareUploadFile(
                req.FilePath!, workspace, docType, req.EntityName, req.SourcePath, req.SourceHost, req.Scope);
            if (prepErr != null)
                return prepErr;

            // Validate provisioned language when available.
            var provisioned = await _store.TryGetProvisionedLanguagesAsync(cancellationToken).ConfigureAwait(false);
            if (provisioned != null && !provisioned.Contains(req.LanguageCode!.Value))
            {
                return Error(
                    $"Language code {req.LanguageCode.Value} is not provisioned in this Dataverse organization.",
                    $"Use one of the provisioned LCIDs: {string.Join(", ", provisioned)}.",
                    new { code = "language_not_provisioned", languageCode = req.LanguageCode.Value });
            }

            Guid? effectiveOwnerId = req.Scope.IsPersonal
                ? await _store.GetCurrentUserIdAsync(cancellationToken).ConfigureAwait(false)
                : null;

            var duplicateId = await _store.FindDuplicateAsync(
                req.Scope, req.Name!, docType, req.EntityName, req.LanguageCode, excludeId: null, effectiveOwnerId, cancellationToken).ConfigureAwait(false);
            if (duplicateId.HasValue)
            {
                return Error(
                    $"A {req.Scope.ScopeName} {DocumentTemplateRequest.GetTypeName(docType)} template named '{req.Name}' already exists for '{req.EntityName}' (LCID {req.LanguageCode}).",
                    $"Use action='update' with id='{duplicateId.Value:D}' or choose a different name.",
                    new { code = "duplicate_template", existingId = duplicateId.Value.ToString("D") });
            }

            if (IsDryRun)
            {
                return DryRun(
                    $"Would create {req.Scope.ScopeName} {DocumentTemplateRequest.GetTypeName(docType)} template '{req.Name}' for '{req.EntityName}' ({bytes!.Length:N0} bytes).",
                    new
                    {
                        action = "create",
                        scope = req.Scope.ScopeName,
                        dryRun = true,
                        name = req.Name,
                        documentType = DocumentTemplateRequest.GetTypeName(docType),
                        entityName = req.EntityName,
                        languageCode = req.LanguageCode,
                        sizeBytes = bytes!.Length,
                        sha256 = validation!.Sha256,
                        origin = origin!.Status,
                        warnings = validation.Warnings.Concat(origin.Warnings).ToList()
                    });
            }

            var blocked = await InteractiveConfirmation.ConfirmAsync(
                _askUser,
                _context.ElicitationPolicy,
                $"Create {req.Scope.ScopeName} {DocumentTemplateRequest.GetTypeName(docType)} template '{req.Name}' for '{req.EntityName}' on '{_environmentHost ?? _envFolderName}'?",
                "confirm_create",
                "Confirm template creation",
                $"Create {req.Scope.ScopeName} document template '{req.Name}'",
                new { action = "create", scope = req.Scope.ScopeName, name = req.Name },
                new { action = "create", scope = req.Scope.ScopeName, name = req.Name },
                cancellationToken,
                treatFalseAsDeclined: true).ConfigureAwait(false);
            if (blocked != null)
                return blocked;

            cancellationToken.ThrowIfCancellationRequested();

            var entity = new Entity(req.Scope.LogicalName)
            {
                ["name"] = req.Name!,
                ["documenttype"] = new OptionSetValue((int)docType),
                ["associatedentitytypecode"] = req.EntityName!,
                ["languagecode"] = req.LanguageCode!.Value,
                ["content"] = Convert.ToBase64String(bytes!)
            };
            if (req.HasDescription)
                entity["description"] = string.IsNullOrEmpty(req.Description) ? null : req.Description;

            var createdId = await DataverseMutationExecutor.CreateAsync(_context, _orgServiceAsync, entity, cancellationToken).ConfigureAwait(false);

            // For Excel templates, Dataverse parses hiddenSheet!A1 into clientdata on Create, then appends a fresh
            // A1 row on ExportToExcel. Clearing pre-existing rows in hiddenSheet immediately after Create prevents
            // duplicate A1 cells that trigger Excel's Repair dialog when users export the template.
            if (docType == DocumentTemplateType.Excel)
            {
                var cleanedBytes = ExcelTemplateBuilder.ClearHiddenSheetDataForExport(bytes!);
                if (cleanedBytes != null)
                {
                    var cleanupTarget = new Entity(req.Scope.LogicalName, createdId)
                    {
                        ["content"] = Convert.ToBase64String(cleanedBytes)
                    };
                    await DataverseMutationExecutor.ExecuteAsync(_context, _orgServiceAsync, new UpdateRequest { Target = cleanupTarget }, cancellationToken).ConfigureAwait(false);
                }
            }

            // Read back to verify.
            try
            {
                var verifiedItem = await _store.GetDetailAsync(req.Scope, createdId, cancellationToken).ConfigureAwait(false);
                var allWarnings = validation!.Warnings.Concat(origin!.Warnings).ToList();
                return Success(
                    $"Created {req.Scope.ScopeName} {DocumentTemplateRequest.GetTypeName(docType)} template '{verifiedItem.Name}' ({createdId:D}).",
                    new
                    {
                        action = "create",
                        scope = req.Scope.ScopeName,
                        id = createdId.ToString("D"),
                        name = verifiedItem.Name,
                        documentType = verifiedItem.DocumentType,
                        entityName = verifiedItem.EntityName,
                        languageCode = verifiedItem.LanguageCode,
                        version = verifiedItem.Version,
                        templateStatus = verifiedItem.TemplateStatus,
                        origin = origin.Status,
                        verified = true,
                        warnings = allWarnings
                    });
            }
            catch (Exception ex)
            {
                var summary = $"Created {req.Scope.ScopeName} template '{req.Name}' ({createdId:D}), but read-back verification failed: {ex.Message}";
                return Partial(summary, new
                {
                    summary,
                    action = "create",
                    scope = req.Scope.ScopeName,
                    id = createdId.ToString("D"),
                    verified = false,
                    hint = $"Run manage_assets(resource='document_template', action='detail', id='{createdId:D}', payload={{scope:'{req.Scope.ScopeName}'}}) to verify."
                });
            }
        }

        private async Task<CallToolResult> HandleUpdateAsync(DocumentTemplateRequest req, CancellationToken cancellationToken)
        {
            var workspace = await GetWorkspaceRootAsync().ConfigureAwait(false);
            var snapshot = await _store.GetFullSnapshotAsync(req.Scope, req.Id!.Value, cancellationToken).ConfigureAwait(false);
            var existingType = DocumentTemplateRequest.FromOptionValue(snapshot.Item.RawDocumentType);
            if (!existingType.HasValue)
            {
                return Error(
                    $"Existing template '{snapshot.Item.Id:D}' has unknown documenttype '{snapshot.Item.RawDocumentType?.ToString() ?? "null"}'.",
                    "Cannot safely update a template with an unknown document type.",
                    new { code = "unknown_document_type" });
            }

            byte[]? newBytes = null;
            PackageValidationResult? validation = null;
            OriginCheckResult? origin = null;

            if (!string.IsNullOrWhiteSpace(req.FilePath))
            {
                var (b, v, o, prepErr) = PrepareUploadFile(
                    req.FilePath, workspace, existingType.Value, snapshot.Item.EntityName, req.SourcePath, req.SourceHost, req.Scope);
                if (prepErr != null)
                    return prepErr;
                newBytes = b;
                validation = v;
                origin = o;
            }

            // Compute changed fields and detect no-op.
            var changedFields = new List<string>();
            var updateEntity = new Entity(req.Scope.LogicalName, snapshot.Item.Id);

            if (req.Name != null && !string.Equals(req.Name, snapshot.Item.Name, StringComparison.Ordinal))
            {
                var ownerGuid = Guid.TryParse(snapshot.Item.OwnerId, out var og) ? og : (Guid?)null;
                var duplicateId = await _store.FindDuplicateAsync(
                    req.Scope, req.Name, existingType.Value, snapshot.Item.EntityName, snapshot.Item.LanguageCode, snapshot.Item.Id, ownerGuid, cancellationToken).ConfigureAwait(false);
                if (duplicateId.HasValue)
                {
                    return Error(
                        $"Another {req.Scope.ScopeName} template named '{req.Name}' already exists ({duplicateId.Value:D}).",
                        "Choose a unique name.",
                        new { code = "duplicate_template", existingId = duplicateId.Value.ToString("D") });
                }
                updateEntity["name"] = req.Name;
                changedFields.Add("name");
            }

            if (req.HasDescription)
            {
                var newDesc = string.IsNullOrEmpty(req.Description) ? null : req.Description;
                var oldDesc = string.IsNullOrEmpty(snapshot.Item.Description) ? null : snapshot.Item.Description;
                if (!string.Equals(newDesc, oldDesc, StringComparison.Ordinal))
                {
                    updateEntity["description"] = newDesc;
                    changedFields.Add("description");
                }
            }

            var (oldBytes, oldDecodeErr, _) = OfficePackageValidator.DecodeBoundedBase64(snapshot.ContentBase64);
            var oldSha = oldDecodeErr == null && oldBytes != null ? OfficePackageValidator.ComputeSha256Hex(oldBytes) : null;

            if (newBytes != null)
            {
                var uploadBytes = newBytes;
                if (existingType.Value == DocumentTemplateType.Excel && !string.IsNullOrWhiteSpace(snapshot.ClientData))
                {
                    var cleaned = ExcelTemplateBuilder.ClearHiddenSheetDataForExport(newBytes);
                    if (cleaned != null)
                        uploadBytes = cleaned;
                }
                var uploadSha = OfficePackageValidator.ComputeSha256Hex(uploadBytes);
                if (!string.Equals(oldSha, uploadSha, StringComparison.OrdinalIgnoreCase))
                {
                    updateEntity["content"] = Convert.ToBase64String(uploadBytes);
                    changedFields.Add("content");
                }
            }

            if (changedFields.Count == 0)
            {
                return Success(
                    $"No changes detected for {req.Scope.ScopeName} template '{snapshot.Item.Name}' ({snapshot.Item.Id:D}).",
                    new
                    {
                        action = "update",
                        scope = req.Scope.ScopeName,
                        id = snapshot.Item.Id.ToString("D"),
                        version = snapshot.Item.Version,
                        changedFields = Array.Empty<string>(),
                        verified = true
                    });
            }

            if (IsDryRun)
            {
                return DryRun(
                    $"Would update {req.Scope.ScopeName} template '{snapshot.Item.Name}' ({snapshot.Item.Id:D}): fields [{string.Join(", ", changedFields)}].",
                    new
                    {
                        action = "update",
                        scope = req.Scope.ScopeName,
                        dryRun = true,
                        id = snapshot.Item.Id.ToString("D"),
                        changedFields,
                        origin = origin?.Status
                    });
            }

            var blocked = await InteractiveConfirmation.ConfirmAsync(
                _askUser,
                _context.ElicitationPolicy,
                $"Update {req.Scope.ScopeName} template '{snapshot.Item.Name}' ({snapshot.Item.Id:D}) on '{_environmentHost ?? _envFolderName}' — fields: {string.Join(", ", changedFields)}?",
                "confirm_update",
                "Confirm template update",
                $"Update {req.Scope.ScopeName} document template '{snapshot.Item.Name}'",
                new { action = "update", scope = req.Scope.ScopeName, id = snapshot.Item.Id.ToString("D"), changedFields },
                new { action = "update", scope = req.Scope.ScopeName, id = snapshot.Item.Id.ToString("D"), changedFields },
                cancellationToken,
                treatFalseAsDeclined: true).ConfigureAwait(false);
            if (blocked != null)
                return blocked;

            cancellationToken.ThrowIfCancellationRequested();

            // Save Envelope v2 backup before mutating.
            var backupBytes = oldBytes ?? Array.Empty<byte>();
            var backupMetaPath = SaveTemplateBackup(workspace, req.Scope, "update", snapshot, existingType.Value, backupBytes, oldSha, changedFields);

            await DataverseMutationExecutor.ExecuteAsync(_context, _orgServiceAsync, new UpdateRequest { Target = updateEntity }, cancellationToken).ConfigureAwait(false);

            try
            {
                var after = await _store.GetDetailAsync(req.Scope, snapshot.Item.Id, cancellationToken).ConfigureAwait(false);
                var allWarnings = (validation?.Warnings ?? []).Concat(origin?.Warnings ?? []).ToList();
                return Success(
                    $"Updated {req.Scope.ScopeName} template '{after.Name}' ({after.Id:D}): [{string.Join(", ", changedFields)}].",
                    new
                    {
                        action = "update",
                        scope = req.Scope.ScopeName,
                        id = after.Id.ToString("D"),
                        name = after.Name,
                        version = after.Version,
                        changedFields,
                        backupPath = backupMetaPath,
                        origin = origin?.Status,
                        verified = true,
                        warnings = allWarnings
                    });
            }
            catch (Exception ex)
            {
                var summary = $"Updated {req.Scope.ScopeName} template ({snapshot.Item.Id:D}), but read-back verification failed: {ex.Message}";
                return Partial(summary, new
                {
                    summary,
                    action = "update",
                    scope = req.Scope.ScopeName,
                    id = snapshot.Item.Id.ToString("D"),
                    changedFields,
                    backupPath = backupMetaPath,
                    verified = false,
                    hint = $"Run action='detail' with id='{snapshot.Item.Id:D}' to inspect the saved state."
                });
            }
        }

        private async Task<CallToolResult> HandleDeleteAsync(DocumentTemplateRequest req, CancellationToken cancellationToken)
        {
            var workspace = await GetWorkspaceRootAsync().ConfigureAwait(false);
            var snapshot = await _store.GetFullSnapshotAsync(req.Scope, req.Id!.Value, cancellationToken).ConfigureAwait(false);
            var existingType = DocumentTemplateRequest.FromOptionValue(snapshot.Item.RawDocumentType) ?? DocumentTemplateType.Word;

            if (IsDryRun)
            {
                return DryRun(
                    $"Would delete {req.Scope.ScopeName} template '{snapshot.Item.Name}' ({snapshot.Item.Id:D}).",
                    new
                    {
                        action = "delete",
                        scope = req.Scope.ScopeName,
                        dryRun = true,
                        id = snapshot.Item.Id.ToString("D"),
                        name = snapshot.Item.Name,
                        documentType = snapshot.Item.DocumentType
                    });
            }

            var blocked = await InteractiveConfirmation.ConfirmAsync(
                _askUser,
                _context.ElicitationPolicy,
                $"Delete {req.Scope.ScopeName} template '{snapshot.Item.Name}' ({snapshot.Item.Id:D}) from '{_environmentHost ?? _envFolderName}'? A local Envelope v2 backup will be saved first.",
                "confirm_delete",
                "Confirm template deletion",
                $"Delete {req.Scope.ScopeName} document template '{snapshot.Item.Name}'",
                new { action = "delete", scope = req.Scope.ScopeName, id = snapshot.Item.Id.ToString("D") },
                new { action = "delete", scope = req.Scope.ScopeName, id = snapshot.Item.Id.ToString("D") },
                cancellationToken,
                treatFalseAsDeclined: true).ConfigureAwait(false);
            if (blocked != null)
                return blocked;

            cancellationToken.ThrowIfCancellationRequested();

            var (oldBytes, oldDecodeErr, _) = OfficePackageValidator.DecodeBoundedBase64(snapshot.ContentBase64);
            var backupBytes = oldDecodeErr == null && oldBytes != null ? oldBytes : Array.Empty<byte>();
            var oldSha = backupBytes.Length > 0 ? OfficePackageValidator.ComputeSha256Hex(backupBytes) : null;

            var backupMetaPath = SaveTemplateBackup(workspace, req.Scope, "delete", snapshot, existingType, backupBytes, oldSha, ["name", "description", "content"]);

            var deleteReq = new DeleteRequest { Target = new EntityReference(req.Scope.LogicalName, snapshot.Item.Id) };
            await DataverseMutationExecutor.ExecuteAsync(_context, _orgServiceAsync, deleteReq, cancellationToken).ConfigureAwait(false);

            return Success(
                $"Deleted {req.Scope.ScopeName} template '{snapshot.Item.Name}' ({snapshot.Item.Id:D}). Backup saved to '{backupMetaPath}'.",
                new
                {
                    action = "delete",
                    scope = req.Scope.ScopeName,
                    id = snapshot.Item.Id.ToString("D"),
                    name = snapshot.Item.Name,
                    backupPath = backupMetaPath,
                    verified = true
                });
        }

        private async Task<CallToolResult> HandleUndoAsync(DocumentTemplateRequest req, CancellationToken cancellationToken)
        {
            var workspace = await GetWorkspaceRootAsync().ConfigureAwait(false);
            var (resolvedMetaPath, pErr, pMsg) = OfficePackageValidator.ResolveSafeWorkspacePath(req.BackupPath!, workspace, mustExist: true);
            if (pErr != null)
                return Error(pMsg!, "Pass the .meta.json backupPath returned by a previous update or delete.", new { code = pErr });

            if (!resolvedMetaPath!.EndsWith(".meta.json", StringComparison.OrdinalIgnoreCase))
            {
                return Error(
                    "document_template undo requires a .meta.json Envelope v2 backup path.",
                    "Pass the backupPath (.meta.json) returned by update or delete.",
                    new { code = "invalid_backup_extension" });
            }

            // Enforce backup file lives under this scope's backups directory.
            var expectedBackupDir = Path.GetFullPath(DevKitWorkspaceHelper.GetResourceDirectory(workspace, _envFolderName, "document_template", req.Scope.ScopeName, "backups"));
            var expectedDirWithSep = expectedBackupDir.EndsWith(Path.DirectorySeparatorChar) ? expectedBackupDir : expectedBackupDir + Path.DirectorySeparatorChar;
            if (!resolvedMetaPath.StartsWith(expectedDirWithSep, StringComparison.OrdinalIgnoreCase))
            {
                return Error(
                    $"Backup file must reside under the '{req.Scope.ScopeName}' backups directory.",
                    $"Expected directory: '{expectedBackupDir}'.",
                    new { code = "backup_scope_directory_mismatch" });
            }

            var (metaBytes, mErr, mMsg) = OfficePackageValidator.ReadBoundedBytes(resolvedMetaPath, OfficePackageValidator.MaxManifestBytes);
            if (mErr != null)
                return Error(mMsg!, "Check the backup .meta.json file.", new { code = mErr });

            // Load via McpUndoPipeline.LoadEnvelope.
            var (loaded, loadErr) = McpUndoPipeline.LoadEnvelope(
                resolvedMetaPath, workspace, "document_template", _environmentHost, allowedActions: ["update", "delete"], requiredExtension: ".meta.json");
            if (loadErr != null)
                return loadErr;

            var env = loaded!.Envelope;

            // Block null-null host pair (McpUndoPipeline.ValidateEnvironmentHost allows both null).
            if (string.IsNullOrWhiteSpace(env.EnvironmentHost) || string.IsNullOrWhiteSpace(_environmentHost))
            {
                return Error(
                    "Undo blocked: both backup environmentHost and active connection host must be verified non-empty.",
                    "Reconnect with a verified Dataverse host and use a backup created with environmentHost metadata.",
                    new { code = "unverified_host_blocked" });
            }

            if (!string.Equals(env.Tool, "manage_assets", StringComparison.OrdinalIgnoreCase))
                return Error($"Backup tool '{env.Tool}' does not match 'manage_assets'.", details: new { code = "backup_tool_mismatch" });

            if (!env.UndoSupported)
                return Error("This backup is marked undoSupported=false and cannot be restored automatically.", details: new { code = "undo_not_supported" });

            var data = env.Data;
            var backupScope = McpUndoPipeline.GetString(data, "scope");
            if (!string.Equals(backupScope, req.Scope.ScopeName, StringComparison.OrdinalIgnoreCase))
                return Error($"Backup scope '{backupScope}' does not match requested scope '{req.Scope.ScopeName}'.", details: new { code = "backup_scope_mismatch" });

            var backupLogical = McpUndoPipeline.GetString(data, "logicalName");
            if (!string.Equals(backupLogical, req.Scope.LogicalName, StringComparison.OrdinalIgnoreCase))
                return Error($"Backup table '{backupLogical}' does not match '{req.Scope.LogicalName}'.", details: new { code = "backup_table_mismatch" });

            var objectId = Guid.TryParse(env.ObjectId, out var parsedObjId) ? parsedObjId : Guid.Empty;
            if (objectId == Guid.Empty)
                return Error("Backup metadata is missing a valid objectId GUID.", details: new { code = "missing_backup_object_id" });

            var docTypeStr = McpUndoPipeline.GetString(data, "documentType");
            var docType = string.Equals(docTypeStr, "excel", StringComparison.OrdinalIgnoreCase)
                ? DocumentTemplateType.Excel
                : (string.Equals(docTypeStr, "word", StringComparison.OrdinalIgnoreCase) ? DocumentTemplateType.Word : (DocumentTemplateType?)null);
            if (!docType.HasValue)
                return Error($"Backup metadata has invalid documentType '{docTypeStr}'.", details: new { code = "invalid_backup_document_type" });

            // Locate exact companion binary file by stem + enum extension (no wildcard fallback).
            var stem = resolvedMetaPath[..^".meta.json".Length];
            var companionPath = stem + DocumentTemplateRequest.GetExtension(docType.Value);
            var (compSafe, compErr, compMsg) = OfficePackageValidator.ResolveSafeWorkspacePath(companionPath, workspace, mustExist: true);
            if (compErr != null)
                return Error($"Paired backup content file not found or unsafe: {compMsg}", "Ensure the companion .docx/.xlsx file exists beside the .meta.json file.", new { code = "missing_backup_companion" });

            var (contentBytes, readCompErr, readCompMsg) = OfficePackageValidator.ReadBoundedBytes(compSafe!);
            if (readCompErr != null)
                return Error(readCompMsg!, "Verify the companion backup file.", new { code = readCompErr });

            var expectedSha = McpUndoPipeline.GetString(data, "sha256");
            var actualSha = OfficePackageValidator.ComputeSha256Hex(contentBytes!);
            if (!string.IsNullOrWhiteSpace(expectedSha) && !string.Equals(expectedSha, actualSha, StringComparison.OrdinalIgnoreCase))
            {
                return Error(
                    "Backup content file SHA-256 does not match the .meta.json checksum.",
                    "Do not modify backup files before running undo.",
                    new { code = "backup_hash_mismatch", expectedSha256 = expectedSha, actualSha256 = actualSha });
            }

            var backupName = env.ObjectName ?? McpUndoPipeline.GetString(data, "name") ?? "";
            var backupDescription = McpUndoPipeline.GetString(data, "description");
            var backupEntityName = McpUndoPipeline.GetString(data, "entityName");
            var backupLangCode = McpUndoPipeline.GetInt(data, "languageCode");
            var backupClientData = McpUndoPipeline.GetString(data, "clientData");
            var restoredAction = env.Action.Trim().ToLowerInvariant();

            if (IsDryRun)
            {
                return DryRun(
                    $"Would undo '{restoredAction}' for {req.Scope.ScopeName} template '{backupName}' ({objectId:D}) from '{resolvedMetaPath}'.",
                    new
                    {
                        action = "undo",
                        scope = req.Scope.ScopeName,
                        dryRun = true,
                        id = objectId.ToString("D"),
                        restoredAction,
                        backupPath = resolvedMetaPath
                    });
            }

            var blocked = await InteractiveConfirmation.ConfirmAsync(
                _askUser,
                _context.ElicitationPolicy,
                $"Undo '{restoredAction}' for {req.Scope.ScopeName} template '{backupName}' ({objectId:D}) on '{_environmentHost}'?",
                "confirm_undo",
                "Confirm template undo",
                $"Undo {restoredAction} on {req.Scope.ScopeName} document template '{backupName}'",
                new { action = "undo", scope = req.Scope.ScopeName, id = objectId.ToString("D"), restoredAction },
                new { action = "undo", scope = req.Scope.ScopeName, id = objectId.ToString("D"), restoredAction },
                cancellationToken,
                treatFalseAsDeclined: true).ConfigureAwait(false);
            if (blocked != null)
                return blocked;

            cancellationToken.ThrowIfCancellationRequested();

            if (restoredAction == "update")
            {
                // Save safety backup of current state before overwriting.
                var currentSnapshot = await _store.GetFullSnapshotAsync(req.Scope, objectId, cancellationToken).ConfigureAwait(false);
                var (currBytes, currErr, _) = OfficePackageValidator.DecodeBoundedBase64(currentSnapshot.ContentBase64);
                var safeBytes = currErr == null && currBytes != null ? currBytes : Array.Empty<byte>();
                var safeSha = safeBytes.Length > 0 ? OfficePackageValidator.ComputeSha256Hex(safeBytes) : null;
                var safetyBackupPath = SaveTemplateBackup(workspace, req.Scope, "update", currentSnapshot, docType.Value, safeBytes, safeSha, ["name", "description", "content"]);

                var restoreEntity = new Entity(req.Scope.LogicalName, objectId)
                {
                    ["name"] = backupName,
                    ["description"] = backupDescription,
                    ["content"] = Convert.ToBase64String(contentBytes!)
                };
                await DataverseMutationExecutor.ExecuteAsync(_context, _orgServiceAsync, new UpdateRequest { Target = restoreEntity }, cancellationToken).ConfigureAwait(false);

                var after = await _store.GetDetailAsync(req.Scope, objectId, cancellationToken).ConfigureAwait(false);
                return Success(
                    $"Restored {req.Scope.ScopeName} template '{after.Name}' ({after.Id:D}) from update backup.",
                    new
                    {
                        action = "undo",
                        scope = req.Scope.ScopeName,
                        id = after.Id.ToString("D"),
                        restoredAction = "update",
                        version = after.Version,
                        backupPath = safetyBackupPath,
                        verified = true
                    });
            }
            else // undo delete
            {
                var recreate = new Entity(req.Scope.LogicalName)
                {
                    ["name"] = backupName,
                    ["documenttype"] = new OptionSetValue((int)docType.Value),
                    ["content"] = Convert.ToBase64String(contentBytes!)
                };
                if (!string.IsNullOrWhiteSpace(backupEntityName))
                    recreate["associatedentitytypecode"] = backupEntityName;
                if (backupLangCode.HasValue)
                    recreate["languagecode"] = backupLangCode.Value;
                if (backupDescription != null)
                    recreate["description"] = backupDescription;
                if (!string.IsNullOrWhiteSpace(backupClientData))
                    recreate["clientdata"] = backupClientData;

                var createdId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                    _context, _orgServiceAsync, recreate, objectId, out var reusedGuid, out var fallbackWarning);

                var warnings = new List<string>();
                if (!string.IsNullOrWhiteSpace(fallbackWarning))
                    warnings.Add(fallbackWarning);
                if (req.Scope.IsPersonal)
                    warnings.Add("Personal template sharing permissions and audit history are not restored by undo delete.");

                return Success(
                    $"Restored deleted {req.Scope.ScopeName} template '{backupName}' as '{createdId:D}'{(reusedGuid ? " (original GUID reused)" : "")}.",
                    new
                    {
                        action = "undo",
                        scope = req.Scope.ScopeName,
                        id = createdId.ToString("D"),
                        originalId = objectId.ToString("D"),
                        reusedOriginalGuid = reusedGuid,
                        restoredAction = "delete",
                        verified = true,
                        warnings
                    });
            }
        }

        private async Task<CallToolResult> HandleSetStatusAsync(DocumentTemplateRequest req, CancellationToken cancellationToken)
        {
            var beforeSnapshot = await _store.GetDownloadSnapshotAsync(req.Scope, req.Id!.Value, cancellationToken).ConfigureAwait(false);
            var item = beforeSnapshot.Item;

            bool? currentStatus = item.TemplateStatus switch
            {
                "draft" => true,
                "activated" => false,
                _ => null
            };

            // Dataverse documenttemplate / personaldocumenttemplate status Boolean:
            // false = Activated, true = Draft.
            var targetStatus = string.Equals(req.Action, "deactivate", StringComparison.OrdinalIgnoreCase);
            var previousLabel = FormatTemplateStatusLabel(currentStatus);
            var targetLabel = FormatTemplateStatusLabel(targetStatus);
            var targetStatusText = targetStatus ? "draft" : "activated";
            var docTypeLabel = FormatDocumentTypeLabel(item.RawDocumentType, item.DocumentType);
            var contentSha256Before = ComputeContentSha256(beforeSnapshot.ContentBase64);

            if (currentStatus.HasValue && currentStatus.Value == targetStatus)
            {
                var noOpData = new
                {
                    action = req.Action,
                    scope = req.Scope.ScopeName,
                    logicalName = req.Scope.LogicalName,
                    id = item.Id.ToString("D"),
                    name = item.Name,
                    documentType = item.DocumentType,
                    documentTypeCode = item.RawDocumentType,
                    documentTypeLabel = docTypeLabel,
                    previousStatusValue = currentStatus,
                    previousTemplateStatusLabel = previousLabel,
                    templateStatusValue = targetStatus,
                    templateStatus = targetStatusText,
                    templateStatusLabel = targetLabel,
                    contentSha256Before,
                    contentSha256After = contentSha256Before,
                    contentUnchanged = true,
                    status = "no_changes",
                    verified = true
                };
                var noOpMessage = $"{req.Scope.ScopeName} {docTypeLabel} template '{item.Name}' ({item.Id:D}) is already {targetLabel} (status={targetStatus.ToString().ToLowerInvariant()}).";
                return IsDryRun ? DryRun(noOpMessage, noOpData) : Success(noOpMessage, noOpData);
            }

            if (IsDryRun)
            {
                return DryRun(
                    $"Would {req.Action} {req.Scope.ScopeName} {docTypeLabel} template '{item.Name}' ({item.Id:D}): {previousLabel} -> {targetLabel} (status={targetStatus.ToString().ToLowerInvariant()}).",
                    new
                    {
                        action = req.Action,
                        scope = req.Scope.ScopeName,
                        logicalName = req.Scope.LogicalName,
                        dryRun = true,
                        id = item.Id.ToString("D"),
                        name = item.Name,
                        documentType = item.DocumentType,
                        documentTypeCode = item.RawDocumentType,
                        documentTypeLabel = docTypeLabel,
                        previousStatusValue = currentStatus,
                        previousTemplateStatusLabel = previousLabel,
                        templateStatusValue = targetStatus,
                        templateStatus = targetStatusText,
                        templateStatusLabel = targetLabel,
                        contentSha256Before,
                        contentSha256After = contentSha256Before,
                        contentUnchanged = true,
                        status = "not_executed"
                    });
            }

            var blocked = await InteractiveConfirmation.ConfirmAsync(
                _askUser,
                _context.ElicitationPolicy,
                $"{(targetStatus ? "Deactivate" : "Activate")} {req.Scope.ScopeName} {docTypeLabel} template '{item.Name}' ({item.Id:D}) on '{_environmentHost ?? _envFolderName}' ({previousLabel} -> {targetLabel})?",
                $"confirm_{req.Action}",
                $"Confirm template {req.Action}",
                $"{(targetStatus ? "Deactivate" : "Activate")} {req.Scope.ScopeName} document template '{item.Name}'",
                new { action = req.Action, scope = req.Scope.ScopeName, id = item.Id.ToString("D"), targetStatus },
                new { action = req.Action, scope = req.Scope.ScopeName, id = item.Id.ToString("D"), targetStatus },
                cancellationToken,
                treatFalseAsDeclined: true).ConfigureAwait(false);
            if (blocked != null)
                return blocked;

            cancellationToken.ThrowIfCancellationRequested();

            // Patch ONLY the Boolean 'status' attribute via UpdateRequest (never statecode, SetState, or content).
            var updateEntity = new Entity(req.Scope.LogicalName, item.Id)
            {
                ["status"] = targetStatus
            };
            await DataverseMutationExecutor.ExecuteAsync(
                _context,
                _orgServiceAsync,
                new UpdateRequest { Target = updateEntity },
                cancellationToken).ConfigureAwait(false);

            try
            {
                var afterSnapshot = await _store.GetDownloadSnapshotAsync(req.Scope, item.Id, cancellationToken).ConfigureAwait(false);
                bool? afterStatus = afterSnapshot.Item.TemplateStatus switch
                {
                    "draft" => true,
                    "activated" => false,
                    _ => null
                };
                var afterLabel = FormatTemplateStatusLabel(afterStatus);
                var contentSha256After = ComputeContentSha256(afterSnapshot.ContentBase64);
                var contentUnchanged = string.Equals(contentSha256Before, contentSha256After, StringComparison.OrdinalIgnoreCase);

                return Success(
                    $"{(targetStatus ? "Deactivated" : "Activated")} {req.Scope.ScopeName} {docTypeLabel} template '{afterSnapshot.Item.Name}' ({afterSnapshot.Item.Id:D}): {previousLabel} -> {afterLabel} (status={(afterStatus?.ToString().ToLowerInvariant() ?? "unknown")}).",
                    new
                    {
                        action = req.Action,
                        scope = req.Scope.ScopeName,
                        logicalName = req.Scope.LogicalName,
                        id = afterSnapshot.Item.Id.ToString("D"),
                        name = afterSnapshot.Item.Name,
                        documentType = afterSnapshot.Item.DocumentType,
                        documentTypeCode = afterSnapshot.Item.RawDocumentType,
                        documentTypeLabel = FormatDocumentTypeLabel(afterSnapshot.Item.RawDocumentType, afterSnapshot.Item.DocumentType),
                        previousStatusValue = currentStatus,
                        previousTemplateStatusLabel = previousLabel,
                        templateStatusValue = afterStatus,
                        templateStatus = afterSnapshot.Item.TemplateStatus,
                        templateStatusLabel = afterLabel,
                        contentSha256Before,
                        contentSha256After,
                        contentUnchanged,
                        version = afterSnapshot.Item.Version,
                        status = targetStatus ? "deactivated" : "activated",
                        verified = true
                    });
            }
            catch (Exception ex)
            {
                var summary = $"Updated status for {req.Scope.ScopeName} template ({item.Id:D}), but read-back verification failed: {ex.Message}";
                return Partial(summary, new
                {
                    summary,
                    action = req.Action,
                    scope = req.Scope.ScopeName,
                    logicalName = req.Scope.LogicalName,
                    id = item.Id.ToString("D"),
                    previousStatusValue = currentStatus,
                    templateStatusValue = targetStatus,
                    templateStatusLabel = targetLabel,
                    contentSha256Before,
                    verified = false,
                    hint = $"Run action='detail' with id='{item.Id:D}' to verify the updated status."
                });
            }
        }

        private async Task<CallToolResult> HandleShareAsync(DocumentTemplateRequest req, CancellationToken cancellationToken)
        {
            const string effectiveAccessNote =
                "Direct share changes only affect explicit principal sharing; effective access may still include rights inherited via security roles or team memberships.";

            if (!req.Scope.IsPersonal)
            {
                return Error(
                    $"document_template action '{req.Action}' is only supported for scope='personal' (personaldocumenttemplate). Organization templates (documenttemplate) do not support principal-level sharing.",
                    "Pass payload.scope='personal' with a personaldocumenttemplate GUID.",
                    new { code = "organization_template_share_not_supported", action = req.Action, scope = req.Scope.ScopeName });
            }

            var isShare = string.Equals(req.Action, "share", StringComparison.OrdinalIgnoreCase);
            var item = await _store.GetDetailAsync(req.Scope, req.Id!.Value, cancellationToken).ConfigureAwait(false);
            var target = new EntityReference(req.Scope.LogicalName, item.Id);

            var isUser = req.UserId.HasValue;
            var principalId = isUser ? req.UserId!.Value : req.TeamId!.Value;
            var principalType = isUser ? "systemuser" : "team";
            var principalLabelKind = isUser ? "User" : "Team";
            var principal = new EntityReference(principalType, principalId);

            var recipient = await _store.FindPrincipalAsync(principal, cancellationToken).ConfigureAwait(false);
            if (recipient == null)
            {
                return Error(
                    $"{principalLabelKind} '{principalId:D}' was not found.",
                    $"Verify payload.{(isUser ? "user_id" : "team_id")} and retry.",
                    new { code = "principal_not_found", principalId = principalId.ToString("D"), principalType });
            }

            if (Guid.TryParse(item.OwnerId, out var ownerGuid) &&
                ownerGuid == principalId &&
                string.Equals(item.OwnerType, principalType, StringComparison.OrdinalIgnoreCase))
            {
                return Error(
                    $"{principalLabelKind} '{principalId:D}' owns personal document template '{item.Name}' ({item.Id:D}). Specify a different recipient.",
                    "Sharing operations apply to non-owner users or teams.",
                    new { code = "recipient_is_owner", principalId = principalId.ToString("D"), principalType });
            }

            var principalName = recipient.GetAttributeValue<string>(isUser ? "fullname" : "name");
            var recipientDisplay = $"{principalLabelKind} '{principalName ?? principalId.ToString("D")}' ({principalId:D})";
            var mode = isShare ? (req.ReplaceAccessRights ? "replace" : "merge") : "revoke";

            var previous = await _store.ReadDirectAccessAsync(target, principal, cancellationToken).ConfigureAwait(false);
            var desired = isShare ? (req.RequestedAccessRights ?? AccessRights.ReadAccess) : AccessRights.None;
            var requested = isShare
                ? (req.ReplaceAccessRights ? desired : (previous | desired))
                : AccessRights.None;

            if (previous == requested)
            {
                var effectiveUnchanged = await _store.TryReadEffectiveAccessAsync(target, principal, cancellationToken).ConfigureAwait(false);
                var noOpData = new
                {
                    action = req.Action,
                    scope = req.Scope.ScopeName,
                    logicalName = req.Scope.LogicalName,
                    id = item.Id.ToString("D"),
                    name = item.Name,
                    operation = "none",
                    mode,
                    principalId = principalId.ToString("D"),
                    principalType,
                    principalName,
                    previousAccessRights = previous.ToString(),
                    requestedAccessRights = requested.ToString(),
                    directAccessRights = previous.ToString(),
                    effectiveAccessRights = effectiveUnchanged?.ToString(),
                    effectiveAccessNote,
                    status = "no_changes",
                    verified = true
                };
                var noOpMessage = isShare
                    ? $"{recipientDisplay} already has the requested direct access ({previous}) on personal template '{item.Name}' ({item.Id:D})."
                    : $"Personal template '{item.Name}' ({item.Id:D}) has no direct share for {recipientDisplay}.";
                return IsDryRun ? DryRun(noOpMessage, noOpData) : Success(noOpMessage, noOpData);
            }

            var operation = requested == AccessRights.None
                ? "revoke"
                : (previous == AccessRights.None ? "grant" : "modify");

            if (IsDryRun)
            {
                var effectivePreview = await _store.TryReadEffectiveAccessAsync(target, principal, cancellationToken).ConfigureAwait(false);
                var dryMessage = operation switch
                {
                    "revoke" => $"Would revoke direct shared access on personal template '{item.Name}' ({item.Id:D}) for {recipientDisplay} (RevokeAccessRequest).",
                    "grant" => $"Would grant direct shared access ({requested}) on personal template '{item.Name}' ({item.Id:D}) to {recipientDisplay} (GrantAccessRequest).",
                    _ => $"Would modify direct shared access on personal template '{item.Name}' ({item.Id:D}) for {recipientDisplay}: {previous} -> {requested} (ModifyAccessRequest)."
                };
                return DryRun(dryMessage, new
                {
                    action = req.Action,
                    scope = req.Scope.ScopeName,
                    logicalName = req.Scope.LogicalName,
                    dryRun = true,
                    id = item.Id.ToString("D"),
                    name = item.Name,
                    operation,
                    mode,
                    principalId = principalId.ToString("D"),
                    principalType,
                    principalName,
                    previousAccessRights = previous.ToString(),
                    requestedAccessRights = requested.ToString(),
                    directAccessRights = previous.ToString(),
                    effectiveAccessRights = effectivePreview?.ToString(),
                    effectiveAccessNote,
                    status = "not_executed"
                });
            }

            var blocked = await InteractiveConfirmation.ConfirmAsync(
                _askUser,
                _context.ElicitationPolicy,
                $"{(isShare ? "Share" : "Unshare")} personal document template '{item.Name}' ({item.Id:D}) with {recipientDisplay} ({previous} -> {requested}) on '{_environmentHost ?? _envFolderName}'?",
                $"confirm_{req.Action}",
                $"Confirm template {req.Action}",
                $"{(isShare ? "Share" : "Unshare")} personal document template '{item.Name}'",
                new { action = req.Action, scope = req.Scope.ScopeName, id = item.Id.ToString("D"), principalId = principalId.ToString("D"), operation },
                new { action = req.Action, scope = req.Scope.ScopeName, id = item.Id.ToString("D"), principalId = principalId.ToString("D"), operation },
                cancellationToken,
                treatFalseAsDeclined: true).ConfigureAwait(false);
            if (blocked != null)
                return blocked;

            cancellationToken.ThrowIfCancellationRequested();

            OrganizationRequest sdkRequest = operation switch
            {
                "revoke" => new RevokeAccessRequest { Target = target, Revokee = principal },
                "grant" => new GrantAccessRequest
                {
                    Target = target,
                    PrincipalAccess = new PrincipalAccess { Principal = principal, AccessMask = requested }
                },
                _ => new ModifyAccessRequest
                {
                    Target = target,
                    PrincipalAccess = new PrincipalAccess { Principal = principal, AccessMask = requested }
                }
            };

            await DataverseMutationExecutor.ExecuteAsync(_context, _orgServiceAsync, sdkRequest, cancellationToken).ConfigureAwait(false);

            var directAfter = await _store.ReadDirectAccessAsync(target, principal, cancellationToken).ConfigureAwait(false);
            var effectiveAfter = await _store.TryReadEffectiveAccessAsync(target, principal, cancellationToken).ConfigureAwait(false);
            var resultStatus = operation switch
            {
                "revoke" => "unshared",
                "grant" => "shared",
                _ => "updated"
            };

            var doneMessage = operation switch
            {
                "revoke" => $"Revoked direct shared access on personal template '{item.Name}' ({item.Id:D}) for {recipientDisplay}. Direct: {directAfter}; Effective: {effectiveAfter?.ToString() ?? "unknown"}.",
                "grant" => $"Granted direct shared access ({directAfter}) on personal template '{item.Name}' ({item.Id:D}) to {recipientDisplay}. Effective: {effectiveAfter?.ToString() ?? "unknown"}.",
                _ => $"Modified direct shared access on personal template '{item.Name}' ({item.Id:D}) for {recipientDisplay}: {previous} -> {directAfter}. Effective: {effectiveAfter?.ToString() ?? "unknown"}."
            };

            return Success(doneMessage, new
            {
                action = req.Action,
                scope = req.Scope.ScopeName,
                logicalName = req.Scope.LogicalName,
                id = item.Id.ToString("D"),
                name = item.Name,
                operation,
                mode,
                principalId = principalId.ToString("D"),
                principalType,
                principalName,
                previousAccessRights = previous.ToString(),
                requestedAccessRights = requested.ToString(),
                directAccessRights = directAfter.ToString(),
                effectiveAccessRights = effectiveAfter?.ToString(),
                effectiveAccessNote,
                status = resultStatus,
                verified = true
            });
        }

        private static string FormatTemplateStatusLabel(bool? status) => status switch
        {
            false => "Activated",
            true => "Draft",
            _ => "Unknown"
        };

        private static string FormatDocumentTypeLabel(int? rawDocumentType, string? documentType) => rawDocumentType switch
        {
            1 => "Excel",
            2 => "Word",
            _ => string.IsNullOrWhiteSpace(documentType) ? "Unknown" : documentType
        };

        private static string? ComputeContentSha256(string? contentBase64)
        {
            if (string.IsNullOrEmpty(contentBase64))
                return null;
            var (decoded, decodeErr, _) = OfficePackageValidator.DecodeBoundedBase64(contentBase64);
            if (decodeErr == null && decoded != null)
                return OfficePackageValidator.ComputeSha256Hex(decoded);
            return OfficePackageValidator.ComputeSha256Hex(Encoding.UTF8.GetBytes(contentBase64));
        }

        private (byte[]? Bytes, PackageValidationResult? Validation, OriginCheckResult? Origin, CallToolResult? Error) PrepareUploadFile(
            string filePath,
            string workspace,
            DocumentTemplateType docType,
            string? entityName,
            string? sourcePath,
            string? sourceHost,
            DocumentTemplateScopeDescriptor scope)
        {
            var (resolvedPath, pErr, pMsg) = OfficePackageValidator.ResolveSafeWorkspacePath(filePath, workspace, mustExist: true);
            if (pErr != null)
                return (null, null, null, Error(pMsg!, "Provide a file path inside the workspace.", new { code = pErr }));

            var (bytes, rErr, rMsg) = OfficePackageValidator.ReadBoundedBytes(resolvedPath!);
            if (rErr != null)
                return (null, null, null, Error(rMsg!, "Verify the file exists, is non-empty, and is under 10 MiB.", new { code = rErr }));

            var validation = OfficePackageValidator.ValidatePackage(
                bytes!, docType, Path.GetFileName(resolvedPath!), entityName, requireCrmBinding: true);
            if (!validation.Valid)
            {
                return (null, null, null, Error(
                    $"Template file failed validation ({validation.Issues.Count} issue(s)) and cannot be uploaded.",
                    "Run action='validate' to inspect issues and fix the template before uploading.",
                    new { code = "validation_failed", bindingStatus = validation.BindingStatus, issues = validation.Issues, warnings = validation.Warnings }));
            }

            var origin = OfficePackageValidator.ResolveOrigin(
                resolvedPath!, workspace, sourcePath, sourceHost, _environmentHost,
                scope, docType, entityName, validation.Sha256 ?? "");

            // Block on explicit cross-environment mismatch; allow 'unknown' with warning per design decision.
            if (origin.Status == "mismatch")
            {
                return (null, null, null, Error(
                    "Template upload blocked: file origin does not match the active Dataverse environment.",
                    "Use a template generated or downloaded from the active environment.",
                    new { code = "origin_mismatch", origin = origin.Status, issues = origin.Errors }));
            }

            return (bytes, validation, origin, null);
        }

        private string SaveTemplateBackup(
            string workspace,
            DocumentTemplateScopeDescriptor scope,
            string action,
            DocumentTemplateSnapshot snapshot,
            DocumentTemplateType docType,
            byte[] contentBytes,
            string? sha256,
            List<string> changedFields)
        {
            var metadata = new
            {
                scope = scope.ScopeName,
                logicalName = scope.LogicalName,
                name = snapshot.Item.Name,
                documentType = DocumentTemplateRequest.GetTypeName(docType),
                entityName = snapshot.Item.EntityName,
                languageCode = snapshot.Item.LanguageCode,
                description = snapshot.Item.Description,
                templateStatus = snapshot.Item.TemplateStatus,
                ownerId = snapshot.Item.OwnerId,
                ownerType = snapshot.Item.OwnerType,
                contentExtension = DocumentTemplateRequest.GetExtension(docType),
                sha256,
                beforeVersion = snapshot.Item.Version,
                changedFields,
                clientData = snapshot.ClientData
            };

            var (_, metaPath) = McpUndoPipeline.SaveEnvelopeBinaryBackup(
                workspace,
                _envFolderName,
                _environmentHost,
                tool: "manage_assets",
                resource: "document_template",
                action: action,
                objectId: snapshot.Item.Id,
                objectName: snapshot.Item.Name,
                undoSupported: true,
                contentExtension: DocumentTemplateRequest.GetExtension(docType),
                contentBytes: contentBytes,
                metadata: metadata,
                scope.ScopeName,
                "backups");

            return metaPath;
        }

        private async Task<string> GetWorkspaceRootAsync()
        {
            var folder = await _resolveWorkspaceAsync().ConfigureAwait(false);
            return DevKitWorkspaceHelper.ResolveWorkspace(folder);
        }

        private static object ProjectDetailItem(DocumentTemplateItem i, bool isPersonal)
        {
            if (isPersonal)
            {
                return new
                {
                    id = i.Id.ToString("D"),
                    name = i.Name,
                    documentType = i.DocumentType,
                    entityName = i.EntityName,
                    languageCode = i.LanguageCode,
                    templateStatus = i.TemplateStatus,
                    modifiedOn = i.ModifiedOn,
                    description = i.Description,
                    version = i.Version,
                    ownerId = i.OwnerId,
                    ownerType = i.OwnerType,
                    warning = i.Warning
                };
            }

            return new
            {
                id = i.Id.ToString("D"),
                name = i.Name,
                documentType = i.DocumentType,
                entityName = i.EntityName,
                languageCode = i.LanguageCode,
                templateStatus = i.TemplateStatus,
                modifiedOn = i.ModifiedOn,
                description = i.Description,
                version = i.Version,
                warning = i.Warning
            };
        }
    }
}
