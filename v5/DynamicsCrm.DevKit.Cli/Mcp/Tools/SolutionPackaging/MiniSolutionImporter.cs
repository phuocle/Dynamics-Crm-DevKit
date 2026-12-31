#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging
{
    internal sealed record MiniSolutionImportComponent(int ComponentType, Guid ObjectId);

    internal sealed record MiniSolutionImportResult(
        bool Success,
        Guid ImportJobId,
        string? TempSolutionUniqueName,
        bool TempSolutionDeleted,
        string? TargetSolutionUniqueName,
        int ComponentsAttachedToTarget,
        string? ErrorMessage,
        string? ImportJobData,
        string[] Warnings);

    /// <summary>
    /// Verified approval token required by <see cref="DataverseMutationExecutor.ExecuteApprovedMiniSolutionImport"/>.
    /// Guarantees all 3 root XMLs are well-formed, no duplicate/ZipSlip entries exist, &lt;Managed&gt;0&lt;/Managed&gt;,
    /// non-empty allowlisted RootComponents (300/66/372), bound target solution, SHA-256 payload digest,
    /// and interactive confirmation (or explicit bypass policy) (P1-02, P2-06).
    /// </summary>
    internal sealed class MiniSolutionImportApproval
    {
        private static readonly HashSet<int> AllowedMiniSolutionComponentTypes =
        [
            MiniSolutionZipBuilder.CanvasAppComponentType,       // 300
            MiniSolutionZipBuilder.CustomControlComponentType,   // 66
            MiniSolutionZipBuilder.ConnectorComponentType        // 372
        ];

        public string ZipSha256 { get; }
        public string SolutionUniqueName { get; }
        public string? TargetSolutionUniqueName { get; }
        public int RootComponentCount { get; }

        private MiniSolutionImportApproval(
            string zipSha256,
            string solutionUniqueName,
            string? targetSolutionUniqueName,
            int rootComponentCount)
        {
            ZipSha256 = zipSha256;
            SolutionUniqueName = solutionUniqueName;
            TargetSolutionUniqueName = targetSolutionUniqueName;
            RootComponentCount = rootComponentCount;
        }

        public static string ComputeSha256(byte[] bytes) =>
            Convert.ToHexString(SHA256.HashData(bytes));

        public void VerifyMatches(byte[] customizationFile, string? expectedTargetSolutionUniqueName = null)
        {
            if (customizationFile == null || customizationFile.Length == 0)
                throw new InvalidOperationException("ImportSolutionRequest.CustomizationFile is empty.");
            var actual = ComputeSha256(customizationFile);
            if (!string.Equals(actual, ZipSha256, StringComparison.Ordinal))
                throw new InvalidOperationException("ImportSolutionRequest.CustomizationFile does not match approved ZIP payload.");
            if (expectedTargetSolutionUniqueName != null &&
                !string.Equals(TargetSolutionUniqueName ?? "", expectedTargetSolutionUniqueName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Approved target solution '{TargetSolutionUniqueName ?? "(none)"}' does not match '{expectedTargetSolutionUniqueName}'.");
            }
        }

        public static bool TryValidateZipManifest(
            byte[] zipBytes,
            string? expectedSolutionUniqueName,
            out string? solutionUniqueName,
            out int rootComponentCount,
            out string? error)
        {
            solutionUniqueName = null;
            rootComponentCount = 0;
            error = null;

            if (zipBytes == null || zipBytes.Length == 0)
            {
                error = "Mini solution ZIP is empty.";
                return false;
            }

            try
            {
                using var ms = new MemoryStream(zipBytes, writable: false);
                using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);

                var entryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrWhiteSpace(entry.FullName))
                        continue;
                    var normalized = entry.FullName.Replace('\\', '/');
                    if (!entryNames.Add(normalized))
                    {
                        error = $"Mini solution ZIP contains duplicate entry '{entry.FullName}'.";
                        return false;
                    }

                    var isRootFile = string.Equals(normalized, "[Content_Types].xml", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(normalized, "solution.xml", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(normalized, "customizations.xml", StringComparison.OrdinalIgnoreCase);
                    if (!isRootFile)
                    {
                        try
                        {
                            MiniSolutionZipBuilder.NormalizeAndValidateEntryPath(normalized);
                        }
                        catch (Exception ex)
                        {
                            error = $"Invalid ZIP entry path '{entry.FullName}': {ex.Message}";
                            return false;
                        }
                    }
                }

                if (!entryNames.Contains("[Content_Types].xml") ||
                    !entryNames.Contains("solution.xml") ||
                    !entryNames.Contains("customizations.xml"))
                {
                    error = "Mini solution ZIP is missing required Dataverse files ([Content_Types].xml, solution.xml, customizations.xml).";
                    return false;
                }

                // P2-06: Parse all 3 required root XML documents to ensure well-formed XML
                using (var ctStream = archive.GetEntry("[Content_Types].xml")!.Open())
                {
                    var ctDoc = XDocument.Load(ctStream);
                    if (ctDoc.Root == null || !string.Equals(ctDoc.Root.Name.LocalName, "Types", StringComparison.Ordinal))
                    {
                        error = "[Content_Types].xml is missing root <Types> element.";
                        return false;
                    }
                }

                using (var custStream = archive.GetEntry("customizations.xml")!.Open())
                {
                    var custDoc = XDocument.Load(custStream);
                    if (custDoc.Root == null || !string.Equals(custDoc.Root.Name.LocalName, "ImportExportXml", StringComparison.Ordinal))
                    {
                        error = "customizations.xml is missing root <ImportExportXml> element.";
                        return false;
                    }
                }

                var solEntry = archive.GetEntry("solution.xml")!;
                using var solStream = solEntry.Open();
                var solDoc = XDocument.Load(solStream);
                var manifest = solDoc.Root?.Element("SolutionManifest");
                if (manifest == null)
                {
                    error = "solution.xml is missing <SolutionManifest>.";
                    return false;
                }

                var managedText = manifest.Element("Managed")?.Value?.Trim();
                if (!string.Equals(managedText, "0", StringComparison.Ordinal))
                {
                    error = $"Mini solution import only permits unmanaged packages (<Managed>0</Managed>), found '{managedText ?? "missing"}'.";
                    return false;
                }

                var uniqueName = manifest.Element("UniqueName")?.Value?.Trim();
                if (string.IsNullOrWhiteSpace(uniqueName))
                {
                    error = "solution.xml is missing <UniqueName>.";
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(expectedSolutionUniqueName) &&
                    !string.Equals(uniqueName, expectedSolutionUniqueName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    error = $"solution.xml UniqueName '{uniqueName}' does not match expected '{expectedSolutionUniqueName.Trim()}'.";
                    return false;
                }

                var rootComponents = manifest.Element("RootComponents")?.Elements("RootComponent").ToList() ?? [];
                if (rootComponents.Count == 0)
                {
                    error = "solution.xml <RootComponents> must declare at least one component.";
                    return false;
                }

                foreach (var rc in rootComponents)
                {
                    var typeStr = rc.Attribute("type")?.Value?.Trim();
                    if (!int.TryParse(typeStr, out var compType) || !AllowedMiniSolutionComponentTypes.Contains(compType))
                    {
                        error = $"solution.xml contains unsupported RootComponent type '{typeStr ?? "null"}'. Allowed mini-solution types: 300 (CanvasApp), 66 (CustomControl), 372 (Connector).";
                        return false;
                    }
                }

                solutionUniqueName = uniqueName;
                rootComponentCount = rootComponents.Count;
                return true;
            }
            catch (Exception ex)
            {
                error = $"Failed to parse mini solution ZIP manifest: {ex.Message}";
                return false;
            }
        }

        public static async Task<(MiniSolutionImportApproval? Approval, string? Error)> CreateAndVerifyAsync(
            McpExecutionContext context,
            byte[] zipBytes,
            string? expectedTempSolutionUniqueName,
            string? targetSolutionUniqueName,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryValidateZipManifest(zipBytes, expectedTempSolutionUniqueName, out var uniqueName, out var rootCount, out var manifestError))
                return (null, manifestError);

            var targetDesc = string.IsNullOrWhiteSpace(targetSolutionUniqueName)
                ? "(no target solution)"
                : targetSolutionUniqueName.Trim();
            var confirmMessage =
                $"Import temporary unmanaged mini-solution '{uniqueName}' ({rootCount} root component(s)) " +
                $"with OverwriteUnmanagedCustomizations=true, attach to '{targetDesc}', and auto-delete temporary container?";

            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                context.ElicitationPolicy,
                confirmMessage,
                "confirmMiniSolutionImport",
                "Yes, import mini unmanaged solution",
                $"Importing mini unmanaged solution '{uniqueName}' into '{targetDesc}'",
                cancelledResult: new { status = "not_confirmed", tempSolutionUniqueName = uniqueName, targetSolutionUniqueName = targetDesc },
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (blocked != null)
                return (null, $"Mini solution import was not approved ({blocked.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "blocked"}).");

            return (new MiniSolutionImportApproval(
                ComputeSha256(zipBytes),
                uniqueName!,
                string.IsNullOrWhiteSpace(targetSolutionUniqueName) ? null : targetSolutionUniqueName.Trim(),
                rootCount), null);
        }
    }

    /// <summary>
    /// Imports a minimal Unmanaged Solution ZIP via ImportSolutionRequest, attaches imported components
    /// to the real target Unmanaged Solution, proves target membership via solutioncomponent readback (R2-05),
    /// and automatically deletes the temporary unmanaged solution container ONLY when all checks pass.
    /// </summary>
    internal static class MiniSolutionImporter
    {
        public static async Task<MiniSolutionImportResult> ImportAsync(
            McpExecutionContext context,
            IOrganizationService orgService,
            byte[] zipBytes,
            string? tempSolutionUniqueName = null,
            string? targetSolutionUniqueName = null,
            IReadOnlyList<MiniSolutionImportComponent>? explicitComponents = null,
            bool publishWorkflows = false,
            CancellationToken cancellationToken = default,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser = null)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(orgService);
            if (zipBytes == null || zipBytes.Length == 0)
                throw new ArgumentException("zipBytes cannot be empty.", nameof(zipBytes));

            cancellationToken.ThrowIfCancellationRequested();

            var importJobId = Guid.NewGuid();
            var warnings = new List<string>();
            var normalizedTemp = string.IsNullOrWhiteSpace(tempSolutionUniqueName) ? null : tempSolutionUniqueName.Trim();
            var normalizedTarget = string.IsNullOrWhiteSpace(targetSolutionUniqueName) ? null : targetSolutionUniqueName.Trim();

            // P0-03: Never allow temporary container name to collide with target solution
            if (!string.IsNullOrWhiteSpace(normalizedTemp) &&
                !string.IsNullOrWhiteSpace(normalizedTarget) &&
                string.Equals(normalizedTemp, normalizedTarget, StringComparison.OrdinalIgnoreCase))
            {
                return FailedResult(importJobId, normalizedTemp, normalizedTarget,
                    $"Temporary solution unique name '{normalizedTemp}' must not match target solution '{normalizedTarget}'.",
                    warnings);
            }

            // P1-02 / P2-06: Validate ZIP manifest & acquire approval BEFORE any Dataverse writes
            var (approval, approvalError) = await MiniSolutionImportApproval.CreateAndVerifyAsync(
                context, zipBytes, normalizedTemp, normalizedTarget, askUser, cancellationToken).ConfigureAwait(false);
            if (approval == null)
            {
                return FailedResult(importJobId, normalizedTemp, normalizedTarget,
                    approvalError ?? "Mini solution import was not approved.", warnings);
            }

            var shouldCleanupTemp = !string.IsNullOrWhiteSpace(normalizedTemp);

            // P0-03: Verify temporary container does NOT pre-exist before import (prevents deleting an existing solution)
            if (shouldCleanupTemp)
            {
                var preExistingTemp = FindSolutionByUniqueName(orgService, normalizedTemp!);
                if (preExistingTemp != null)
                {
                    return FailedResult(importJobId, normalizedTemp, normalizedTarget,
                        $"Temporary solution '{normalizedTemp}' already exists before import (id={preExistingTemp.Id:D}). Refusing import to avoid deleting a pre-existing solution.",
                        warnings);
                }
            }

            // R2-05: If target solution is specified, verify it EXISTS and is Unmanaged before importing
            Entity? targetSolution = null;
            if (!string.IsNullOrWhiteSpace(normalizedTarget))
            {
                targetSolution = FindSolutionByUniqueName(orgService, normalizedTarget);
                if (targetSolution == null)
                {
                    return FailedResult(importJobId, normalizedTemp, normalizedTarget,
                        $"Target unmanaged solution '{normalizedTarget}' was not found. Create it before importing mini solutions.",
                        warnings);
                }
                if (targetSolution.GetAttributeValue<bool>("ismanaged"))
                {
                    return FailedResult(importJobId, normalizedTemp, normalizedTarget,
                        $"Target solution '{normalizedTarget}' is Managed (ismanaged=true). Cannot attach unmanaged components to a Managed solution.",
                        warnings);
                }
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var request = new ImportSolutionRequest
                {
                    CustomizationFile = zipBytes,
                    ImportJobId = importJobId,
                    OverwriteUnmanagedCustomizations = true,
                    PublishWorkflows = publishWorkflows,
                    HoldingSolution = false,
                    ConvertToManaged = false
                };

                DataverseMutationExecutor.ExecuteApprovedMiniSolutionImport(context, orgService, request, approval, normalizedTarget);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var jobData = TryReadImportJobData(orgService, importJobId);
                return new MiniSolutionImportResult(
                    Success: false,
                    ImportJobId: importJobId,
                    TempSolutionUniqueName: normalizedTemp,
                    TempSolutionDeleted: false,
                    TargetSolutionUniqueName: normalizedTarget,
                    ComponentsAttachedToTarget: 0,
                    ErrorMessage: ex.Message,
                    ImportJobData: jobData,
                    Warnings: warnings.ToArray());
            }

            var attachedCount = 0;
            var attachFailures = 0;
            var tempDeleted = false;
            string? postImportError = null;

            if (shouldCleanupTemp)
            {
                var tempSolution = FindSolutionByUniqueName(orgService, normalizedTemp!);
                if (tempSolution == null)
                {
                    // R2-05: Missing temp solution after import is a failure, not a silent warning
                    postImportError = $"Temporary solution '{normalizedTemp}' was not found after import (ImportJobId={importJobId:D}); cannot verify component membership.";
                    warnings.Add(postImportError);
                }
                else
                {
                    var isManaged = tempSolution.GetAttributeValue<bool>("ismanaged");

                    // 1. Determine components to attach to the real target unmanaged solution
                    var componentsToAttach = ResolveComponentsToAttach(orgService, tempSolution.Id, explicitComponents);
                    if (!string.IsNullOrWhiteSpace(normalizedTarget) && componentsToAttach.Count == 0)
                    {
                        // R2-05: Refuse cleanup when temp container reports zero components to attach
                        postImportError = $"Temporary solution '{normalizedTemp}' contained 0 attachable components (ImportJobId={importJobId:D}); preserving container for inspection.";
                        warnings.Add(postImportError);
                    }
                    else if (!string.IsNullOrWhiteSpace(normalizedTarget))
                    {
                        foreach (var comp in componentsToAttach)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var attachRes = SolutionComponentCreateHelper.AddExistingComponent(
                                context, orgService, comp.ObjectId, comp.ComponentType, normalizedTarget);
                            if (attachRes.IsAddToSolution)
                            {
                                attachedCount++;
                            }
                            else
                            {
                                attachFailures++;
                                warnings.Add(!string.IsNullOrWhiteSpace(attachRes.AddToSolutionWarning)
                                    ? attachRes.AddToSolutionWarning
                                    : $"Failed to attach component {comp.ComponentType}:{comp.ObjectId:D} to '{normalizedTarget}'.");
                            }
                        }

                        // R2-05: Prove EVERY attached component is present in target solution via readback BEFORE Delete
                        if (attachFailures == 0 && targetSolution != null)
                        {
                            var verifyError = VerifyTargetMembership(orgService, targetSolution.Id, normalizedTarget, componentsToAttach);
                            if (verifyError != null)
                            {
                                postImportError = $"Target membership readback failed (ImportJobId={importJobId:D}): {verifyError} Temporary container '{normalizedTemp}' was preserved for recovery.";
                                warnings.Add(postImportError);
                            }
                        }
                    }

                    // 2. P0-03 / R2-05: NEVER delete temp container if any attach or readback check failed
                    if (postImportError != null)
                    {
                        // Preserved for recovery
                    }
                    else if (attachFailures > 0)
                    {
                        postImportError =
                            $"Partial failure (ImportJobId={importJobId:D}): {attachFailures} component(s) failed to attach to target solution '{normalizedTarget}'. " +
                            $"Temporary unmanaged container '{normalizedTemp}' was preserved for recovery.";
                        warnings.Add(postImportError);
                    }
                    else if (isManaged)
                    {
                        postImportError = $"Refused to auto-delete '{normalizedTemp}' because ismanaged=true.";
                        warnings.Add(postImportError);
                    }
                    else
                    {
                        try
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            DataverseMutationExecutor.Delete(context, orgService, "solution", tempSolution.Id);

                            // Verify readback confirms temporary container is gone
                            var readback = FindSolutionByUniqueName(orgService, normalizedTemp!);
                            if (readback == null)
                            {
                                tempDeleted = true;
                            }
                            else
                            {
                                postImportError = $"Temporary unmanaged solution '{normalizedTemp}' still exists on readback after Delete (ImportJobId={importJobId:D}).";
                                warnings.Add(postImportError);
                            }
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            postImportError = $"Failed to auto-delete temporary unmanaged solution '{normalizedTemp}' (ImportJobId={importJobId:D}): {ex.Message}";
                            warnings.Add(postImportError);
                        }
                    }
                }
            }

            return new MiniSolutionImportResult(
                Success: postImportError == null,
                ImportJobId: importJobId,
                TempSolutionUniqueName: normalizedTemp,
                TempSolutionDeleted: tempDeleted,
                TargetSolutionUniqueName: normalizedTarget,
                ComponentsAttachedToTarget: attachedCount,
                ErrorMessage: postImportError,
                ImportJobData: null,
                Warnings: warnings.ToArray());
        }

        private static string? VerifyTargetMembership(
            IOrganizationService orgService,
            Guid targetSolutionId,
            string targetSolutionName,
            IReadOnlyList<MiniSolutionImportComponent> expectedComponents)
        {
            try
            {
                var rows = RetrieveAllSolutionComponents(orgService, targetSolutionId);
                var present = new HashSet<(int Type, Guid Id)>();
                foreach (var row in rows)
                {
                    var type = row.GetAttributeValue<OptionSetValue>("componenttype")?.Value ?? 0;
                    var objId = row.GetAttributeValue<Guid>("objectid");
                    if (type > 0 && objId != Guid.Empty)
                        present.Add((type, objId));
                }

                var missing = expectedComponents
                    .Where(c => !present.Contains((c.ComponentType, c.ObjectId)))
                    .ToList();
                if (missing.Count > 0)
                {
                    var desc = string.Join(", ", missing.Select(m => $"{m.ComponentType}:{m.ObjectId:D}"));
                    return $"Component(s) not found in target solution '{targetSolutionName}' ({targetSolutionId:D}) on readback: {desc}.";
                }
                return null;
            }
            catch (Exception ex)
            {
                return $"Readback query on target solution '{targetSolutionName}' failed: {ex.Message}";
            }
        }

        private static MiniSolutionImportResult FailedResult(
            Guid importJobId,
            string? tempSol,
            string? targetSol,
            string error,
            List<string> warnings) =>
            new(
                Success: false,
                ImportJobId: importJobId,
                TempSolutionUniqueName: tempSol,
                TempSolutionDeleted: false,
                TargetSolutionUniqueName: targetSol,
                ComponentsAttachedToTarget: 0,
                ErrorMessage: error,
                ImportJobData: null,
                Warnings: warnings.ToArray());

        private static List<MiniSolutionImportComponent> ResolveComponentsToAttach(
            IOrganizationService orgService,
            Guid tempSolutionId,
            IReadOnlyList<MiniSolutionImportComponent>? explicitComponents)
        {
            if (explicitComponents is { Count: > 0 })
                return explicitComponents.ToList();

            var rows = RetrieveAllSolutionComponents(orgService, tempSolutionId);
            if (rows.Count == 0)
                return [];

            return rows
                .Select(r => new MiniSolutionImportComponent(
                    r.GetAttributeValue<OptionSetValue>("componenttype")?.Value ?? 0,
                    r.GetAttributeValue<Guid>("objectid")))
                .Where(c => c.ComponentType > 0 && c.ObjectId != Guid.Empty)
                .Distinct()
                .ToList();
        }

        private static List<Entity> RetrieveAllSolutionComponents(IOrganizationService orgService, Guid solutionId)
        {
            var all = new List<Entity>();
            var query = new QueryExpression("solutioncomponent")
            {
                NoLock = true,
                ColumnSet = new ColumnSet("componenttype", "objectid"),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("solutionid", ConditionOperator.Equal, solutionId) }
                },
                PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
            };

            while (true)
            {
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities is { Count: > 0 })
                    all.AddRange(page.Entities);
                if (page == null || !page.MoreRecords)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }

            return all;
        }

        private static Entity? FindSolutionByUniqueName(IOrganizationService orgService, string uniqueName)
        {
            var query = new QueryExpression("solution")
            {
                NoLock = true,
                TopCount = 1,
                ColumnSet = new ColumnSet("solutionid", "uniquename", "ismanaged"),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("uniquename", ConditionOperator.Equal, uniqueName) }
                }
            };
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }

        private static string? TryReadImportJobData(IOrganizationService orgService, Guid importJobId)
        {
            try
            {
                var job = orgService.Retrieve("importjob", importJobId, new ColumnSet("data"));
                return job?.GetAttributeValue<string>("data");
            }
            catch
            {
                return null;
            }
        }
    }
}
