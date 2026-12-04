#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class SolutionImportOperations
    {
        internal sealed record SolutionZipInfo(
            [property: JsonPropertyName("uniqueName")] string UniqueName,
            [property: JsonPropertyName("displayName")] string DisplayName,
            [property: JsonPropertyName("version")] string Version,
            [property: JsonPropertyName("isManaged")] bool IsManaged,
            [property: JsonPropertyName("publisherUniqueName")] string PublisherUniqueName,
            [property: JsonPropertyName("sizeBytes")] long SizeBytes);

        internal static async Task<CallToolResult> HandleImportAsync(
            ConnectionBundle connection,
            McpPayload payload,
            Func<Task<string?>> getWorkspaceFolder,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var rawPath = payload.GetNullableString("file_path");
            if (string.IsNullOrWhiteSpace(rawPath))
                return McpToolResults.Error("payload.file_path (.zip solution package path) is required for solution import.");

            var filePath = rawPath.Trim();
            if (!Path.IsPathRooted(filePath))
            {
                var ws = await getWorkspaceFolder().ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(ws))
                    filePath = Path.GetFullPath(Path.Combine(ws, filePath));
            }

            if (!File.Exists(filePath))
                return McpToolResults.Error($"Solution package file not found: '{filePath}'.");

            var zipBytes = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
            var (zipInfo, zipError) = InspectSolutionZip(zipBytes);
            if (zipError != null || zipInfo == null)
                return McpToolResults.Error(zipError ?? "Invalid solution .zip archive.");

            var overwriteUnmanaged = payload.GetBool("overwrite_unmanaged_customizations", true);
            var publishWorkflows = payload.GetBool("publish_workflows", true);
            var holdingSolution = payload.GetBool("holding_solution", false);
            var runAsync = payload.GetBool("async", false);
            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;

            var existing = FindExistingSolution(connection.OrgService, zipInfo.UniqueName);
            var existingInfo = existing == null ? null : new
            {
                solutionId = existing.Id,
                uniqueName = existing.GetAttributeValue<string>("uniquename"),
                version = existing.GetAttributeValue<string>("version"),
                isManaged = existing.GetAttributeValue<bool?>("ismanaged") ?? false
            };

            if (dryRun)
            {
                var summary = $"Would import {(zipInfo.IsManaged ? "managed" : "unmanaged")} solution '{zipInfo.UniqueName}' v{zipInfo.Version} ({zipInfo.SizeBytes:N0} bytes) into '{connection.EnvFolderName}'" +
                              (existingInfo != null ? $" (existing v{existingInfo.version})." : " (new solution).");
                return McpToolResults.DryRun(summary, new
                {
                    action = "import",
                    status = "not_executed",
                    filePath,
                    package = zipInfo,
                    existingSolution = existingInfo,
                    options = new { overwriteUnmanaged, publishWorkflows, holdingSolution, async = runAsync }
                });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(connection.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Confirm importing {(zipInfo.IsManaged ? "MANAGED" : "UNMANAGED")} solution '{zipInfo.UniqueName}' v{zipInfo.Version} into '{connection.EnvFolderName}'?",
                "confirm_solution_import",
                $"Import solution {zipInfo.UniqueName}",
                cancellationToken,
                connection.Context.BypassElicitation).ConfigureAwait(false);
            if (confirm.Decision is ConfirmationDecision.Unsupported or ConfirmationDecision.Unavailable)
                return McpToolResults.Error(
                    $"Solution import requires interactive MCP Elicitation confirmation (decision: {confirm.Decision}). No changes were applied.",
                    InteractiveConfirmation.AntiWorkaroundHint,
                    new { action = "import", status = "confirmation_unavailable", elicitation = confirm.Diagnostic });
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return McpToolResults.Success(
                    $"Solution import was not confirmed (decision: {confirm.Decision}). {InteractiveConfirmation.UserCancelledNote}",
                    new { action = "import", status = "not_confirmed", elicitation = confirm.Diagnostic });

            var reporter = McpProgressContext.Current;
            var importJobId = Guid.NewGuid();
            if (runAsync)
            {
                await reporter.ReportAsync(
                    1, 2,
                    $"Submitting async import for solution '{zipInfo.UniqueName}' v{zipInfo.Version} ({zipInfo.SizeBytes:N0} bytes)...",
                    force: true,
                    cancellationToken).ConfigureAwait(false);

                var asyncReq = new OrganizationRequest("ImportSolutionAsync")
                {
                    ["CustomizationFile"] = zipBytes,
                    ["OverwriteUnmanagedCustomizations"] = overwriteUnmanaged,
                    ["PublishWorkflows"] = publishWorkflows,
                    ["HoldingSolution"] = holdingSolution
                };
                OrganizationResponse resp;
                using (reporter.StartHeartbeat($"Submitting async import for '{zipInfo.UniqueName}'", 1, 2))
                {
                    resp = DataverseMutationExecutor.Execute(connection.Context, connection.OrgService, asyncReq);
                }
                var asyncOpId = resp.Results.TryGetValue("AsyncOperationId", out var opObj) && opObj is Guid g ? g : Guid.Empty;
                var jobKey = resp.Results.TryGetValue("ImportJobKey", out var jkObj) && jkObj is Guid jg ? jg : importJobId;

                await reporter.ReportAsync(
                    2, 2,
                    $"Submitted async import for solution '{zipInfo.UniqueName}' v{zipInfo.Version}.",
                    force: true,
                    cancellationToken).ConfigureAwait(false);

                return McpToolResults.Success(
                    $"Submitted async import for solution '{zipInfo.UniqueName}' v{zipInfo.Version} (asyncOperationId={asyncOpId:D}).",
                    new
                    {
                        action = "import",
                        status = "submitted_async",
                        asyncOperationId = asyncOpId,
                        importJobId = jobKey,
                        package = zipInfo,
                        existingSolution = existingInfo,
                        nextStep = "Monitor progress with inspect_diagnostics(resource='system_jobs', options={status:'all'})."
                    });
            }

            await reporter.ReportAsync(
                1, 3,
                $"Uploading & importing {(zipInfo.IsManaged ? "managed" : "unmanaged")} solution '{zipInfo.UniqueName}' v{zipInfo.Version} ({zipInfo.SizeBytes:N0} bytes)...",
                force: true,
                cancellationToken).ConfigureAwait(false);

            var syncReq = new ImportSolutionRequest
            {
                CustomizationFile = zipBytes,
                OverwriteUnmanagedCustomizations = overwriteUnmanaged,
                PublishWorkflows = publishWorkflows,
                HoldingSolution = holdingSolution,
                ImportJobId = importJobId
            };
            using (reporter.StartHeartbeat($"Importing solution '{zipInfo.UniqueName}' v{zipInfo.Version}", 2, 3))
            {
                DataverseMutationExecutor.Execute(connection.Context, connection.OrgService, syncReq);
            }

            await reporter.ReportAsync(
                3, 3,
                $"Imported solution '{zipInfo.UniqueName}' v{zipInfo.Version}.",
                force: true,
                cancellationToken).ConfigureAwait(false);

            return McpToolResults.Success(
                $"Imported {(zipInfo.IsManaged ? "managed" : "unmanaged")} solution '{zipInfo.UniqueName}' v{zipInfo.Version} into '{connection.EnvFolderName}' (importJobId={importJobId:D}).",
                new
                {
                    action = "import",
                    status = "imported",
                    importJobId,
                    package = zipInfo,
                    existingSolution = existingInfo,
                    options = new { overwriteUnmanaged, publishWorkflows, holdingSolution }
                });
        }

        internal static (SolutionZipInfo? Info, string? Error) InspectSolutionZip(byte[] zipBytes)
        {
            if (zipBytes == null || zipBytes.Length == 0)
                return (null, "Solution .zip file is empty.");

            try
            {
                using var ms = new MemoryStream(zipBytes);
                using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);
                var solEntry = archive.Entries.FirstOrDefault(e =>
                    string.Equals(e.FullName, "solution.xml", StringComparison.OrdinalIgnoreCase) ||
                    e.FullName.EndsWith("/solution.xml", StringComparison.OrdinalIgnoreCase));

                if (solEntry == null)
                    return (null, "Archive is not a valid Dataverse solution package (missing solution.xml).");

                using var stream = solEntry.Open();
                var doc = XDocument.Load(stream);
                var manifest = doc.Root?.Element("SolutionManifest");
                if (manifest == null)
                    return (null, "solution.xml is missing <SolutionManifest>.");

                var uniqueName = manifest.Element("UniqueName")?.Value?.Trim() ?? "";
                var version = manifest.Element("Version")?.Value?.Trim() ?? "0.0.0.0";
                var managedRaw = manifest.Element("Managed")?.Value?.Trim() ?? "0";
                var isManaged = managedRaw == "1" || managedRaw.Equals("true", StringComparison.OrdinalIgnoreCase);
                var displayName = manifest.Element("LocalizedNames")?.Elements("LocalizedName")
                    .FirstOrDefault()?.Attribute("description")?.Value?.Trim() ?? uniqueName;
                var publisher = manifest.Element("Publisher")?.Element("UniqueName")?.Value?.Trim() ?? "";

                if (string.IsNullOrWhiteSpace(uniqueName))
                    return (null, "solution.xml <UniqueName> is empty.");

                return (new SolutionZipInfo(uniqueName, displayName, version, isManaged, publisher, zipBytes.LongLength), null);
            }
            catch (InvalidDataException ex)
            {
                return (null, $"Invalid .zip archive: {ex.Message}");
            }
            catch (Exception ex)
            {
                return (null, $"Failed to read solution.xml from package: {ex.Message}");
            }
        }

        private static Entity? FindExistingSolution(IOrganizationService orgService, string uniqueName)
        {
            var query = new QueryExpression("solution")
            {
                ColumnSet = new ColumnSet("solutionid", "uniquename", "version", "ismanaged"),
                TopCount = 1
            };
            query.Criteria.AddCondition("uniquename", ConditionOperator.Equal, uniqueName);
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }
    }
}
