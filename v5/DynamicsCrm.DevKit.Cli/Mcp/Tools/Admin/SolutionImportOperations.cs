#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using System.Security.Cryptography;
using System.Xml;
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

            string scope;
            try { scope = DescribeImport(zipBytes); }
            catch (Exception ex) when (ex is XmlException or InvalidDataException or ArgumentException)
            {
                return McpToolResults.Error("Cannot verify customizations.xml in the solution package. Import was not submitted.");
            }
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
                    irreversibleScope = scope,
                    existingSolution = existingInfo,
                    options = new { overwriteUnmanaged, publishWorkflows, holdingSolution, async = runAsync }
                });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(connection.OrgService) is { } gate)
                return gate;

            // Import exactly the bytes inspected here, never re-open the path after confirmation.
            // Package contents can affect table metadata even when no known flag is present in XML.
            var host = TableCapabilitiesOperation.Host(connection);
            var target = $"Import {(zipInfo.IsManaged ? "managed" : "unmanaged")} solution \"{zipInfo.UniqueName}\" v{zipInfo.Version} into {connection.EnvFolderName} ({host})";
            var confirm = string.IsNullOrWhiteSpace(host)
                ? new ConfirmationOutcome(ConfirmationDecision.Unavailable, InteractiveConfirmation.UnsupportedDiagnostic("environment_host_missing"))
                : await InteractiveConfirmation.RequestAsync(
                    askUser, $"{target}?\n{scope}\n{(zipInfo.IsManaged ? "Managed changes may be published immediately." : "Unmanaged changes may require publishing.")}" +
                        $"\nSHA-256: {Convert.ToHexString(SHA256.HashData(zipBytes))}",
                    "confirm_solution_import", "Yes, import this package including irreversible settings",
                    cancellationToken, bypassWhenUnsupported: false, treatFalseAsDeclined: true, actionDescription: target).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(confirm, $"Importing solution '{zipInfo.UniqueName}'",
                    new { action = "import" }, InteractiveConfirmation.MandatoryFormHint);

            var reporter = McpProgressContext.Current;
            OrganizationResponse SubmitApprovedPackage(OrganizationRequest request)
            {
                cancellationToken.ThrowIfCancellationRequested();
                connection.Context.AssertMutationAllowed(request.RequestName);
                if (!ReferenceEquals(request["CustomizationFile"], zipBytes))
                    throw new InvalidOperationException("Solution package differs from the approved package.");
                return connection.OrgService.Execute(request);
            }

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
                    resp = SubmitApprovedPackage(asyncReq);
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
                SubmitApprovedPackage(syncReq);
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

        private static string DescribeImport(byte[] bytes)
        {
            // The list is informational only. Even a manifest-only package needs explicit consent.
            var warning = "This entire package may permanently enable table settings: " +
                string.Join(", ", TableCapabilitiesOperation.Keys) + ". These settings cannot be undone.";
            using var stream = new MemoryStream(bytes, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var entries = archive.Entries.Where(e => e.Name.Equals("customizations.xml", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (entries.Length > 1)
                throw new ArgumentException("Multiple customizations.xml entries make the import scope ambiguous.");
            if (entries.Length == 0)
                return warning + "\nNo customization inventory. Review the entire package before approving.";

            using var input = entries[0].Open();
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 64 * 1024 * 1024 });
            var inventory = new System.Collections.Generic.List<string>();
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || !reader.LocalName.Equals("entity", StringComparison.OrdinalIgnoreCase) || reader.GetAttribute("Name") is not string name)
                    continue;
                using var subtree = reader.ReadSubtree();
                var enabled = XElement.Load(subtree).Elements()
                    .Where(e => e.Value.Trim() == "1" || bool.TryParse(e.Value, out var on) && on)
                    .Select(e => e.Name.LocalName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var flags = TableCapabilitiesOperation.ImportKeys(enabled);
                if (flags.Length > 0)
                    inventory.Add($"{name}: {string.Join(", ", flags)}");
            }
            return warning + (inventory.Count == 0
                ? "\nNo recognized flags in table definitions. Review the entire package before approving."
                : "\nDetected in table definitions (may include existing settings):\n" + string.Join("\n", inventory));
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
