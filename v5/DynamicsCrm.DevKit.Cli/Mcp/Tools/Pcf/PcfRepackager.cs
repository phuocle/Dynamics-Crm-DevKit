#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Pcf
{
    internal sealed record PcfRepackageResult(
        bool Success,
        string ControlName,
        int AssetCount,
        bool HasBundleJs,
        MiniSolutionImportResult ImportResult);

    /// <summary>
    /// Mode 1 (Default, ~95–100% fidelity): Repackages an extracted PCF control (ControlManifest.xml +
    /// original bundle.js + CSS/RESX/icon assets) into a minimal Unmanaged Solution ZIP, imports it
    /// on env_target, attaches it to the target Unmanaged Solution, and auto-deletes the temp container.
    /// </summary>
    internal static class PcfRepackager
    {
        public static async Task<PcfRepackageResult> DeployUnmanagedAsync(
            McpExecutionContext context,
            IOrganizationService targetOrgService,
            PcfExtractResult extracted,
            MiniSolutionPublisher targetPublisher,
            string targetSolutionUniqueName,
            CancellationToken cancellationToken = default,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser = null)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(targetOrgService);
            ArgumentNullException.ThrowIfNull(extracted);
            ArgumentNullException.ThrowIfNull(targetPublisher);
            if (string.IsNullOrWhiteSpace(targetSolutionUniqueName))
                throw new ArgumentException("targetSolutionUniqueName is required.", nameof(targetSolutionUniqueName));

            // P2-05: Refuse packaging if ControlManifest.xml declares code/css/resx assets missing from extracted files
            var missingAssets = PcfExtractor.ValidateManifestAssets(extracted.ManifestXml, extracted.Assets);
            if (missingAssets.Count > 0)
            {
                var err = $"PCF '{extracted.Name}' cannot be packaged because ControlManifest.xml references missing asset(s): {string.Join(", ", missingAssets)}.";
                return new PcfRepackageResult(
                    Success: false,
                    ControlName: extracted.Name,
                    AssetCount: extracted.Assets.Count,
                    HasBundleJs: extracted.BundleJs != null,
                    ImportResult: new MiniSolutionImportResult(
                        Success: false,
                        ImportJobId: Guid.Empty,
                        TempSolutionUniqueName: null,
                        TempSolutionDeleted: false,
                        TargetSolutionUniqueName: targetSolutionUniqueName,
                        ComponentsAttachedToTarget: 0,
                        ErrorMessage: err,
                        ImportJobData: null,
                        Warnings: [err]));
            }

            var tempSolutionName = MiniSolutionZipBuilder.GenerateTempSolutionUniqueName();
            var metadata = new MiniSolutionMetadata(
                UniqueName: tempSolutionName,
                DisplayName: $"DevKit REA Temp PCF ({extracted.Name})",
                Version: string.IsNullOrWhiteSpace(extracted.Version) ? "1.0.0.0" : NormalizeSolutionVersion(extracted.Version!),
                Publisher: targetPublisher);

            var payloadAssets = extracted.Assets
                .Select(a => new MiniSolutionPayloadFile(a.RelativePath, a.Content))
                .ToArray();

            var zipBytes = MiniSolutionZipBuilder.BuildPcfControlZip(
                metadata: metadata,
                controlUniqueName: extracted.Name,
                manifestXml: extracted.ManifestXml,
                controlAssets: payloadAssets);

            var importResult = await MiniSolutionImporter.ImportAsync(
                context: context,
                orgService: targetOrgService,
                zipBytes: zipBytes,
                tempSolutionUniqueName: tempSolutionName,
                targetSolutionUniqueName: targetSolutionUniqueName,
                cancellationToken: cancellationToken,
                askUser: askUser).ConfigureAwait(false);

            return new PcfRepackageResult(
                Success: importResult.Success,
                ControlName: extracted.Name,
                AssetCount: payloadAssets.Length,
                HasBundleJs: extracted.BundleJs != null,
                ImportResult: importResult);
        }

        private static string NormalizeSolutionVersion(string rawVersion)
        {
            var parts = rawVersion.Trim().Split('.', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length switch
            {
                >= 4 => string.Join(".", parts.Take(4)),
                3 => $"{parts[0]}.{parts[1]}.{parts[2]}.0",
                2 => $"{parts[0]}.{parts[1]}.0.0",
                1 => $"{parts[0]}.0.0.0",
                _ => "1.0.0.0"
            };
        }
    }
}
