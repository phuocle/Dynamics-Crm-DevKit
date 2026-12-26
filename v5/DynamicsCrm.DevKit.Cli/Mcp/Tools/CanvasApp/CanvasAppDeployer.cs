#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.CanvasApp
{
    internal sealed record CanvasAppDeployResult(
        bool Success,
        string PreservedCanvasAppName,
        string DisplayName,
        int CanvasAppType,
        string Kind,
        int RewriteReplacements,
        MiniSolutionImportResult ImportResult,
        string[] PostDeployChecklist);

    /// <summary>
    /// Deploys a Custom Page (2), Canvas App (0), or Component Library (1) as Unmanaged on env_target
    /// via MiniSolutionZipBuilder + MiniSolutionImporter (never raw service.Create("canvasapp")),
    /// preserving canvasapp.name and auto-deleting the temporary unmanaged solution container.
    /// </summary>
    internal static class CanvasAppDeployer
    {
        public static async Task<CanvasAppDeployResult> DeployAsync(
            McpExecutionContext context,
            IOrganizationService targetOrgService,
            CanvasAppExtractResult extracted,
            MiniSolutionPublisher targetPublisher,
            string targetSolutionUniqueName,
            MsappRewriteOptions? rewriteOptions = null,
            CancellationToken cancellationToken = default,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser = null)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(targetOrgService);
            ArgumentNullException.ThrowIfNull(extracted);
            ArgumentNullException.ThrowIfNull(targetPublisher);
            if (string.IsNullOrWhiteSpace(targetSolutionUniqueName))
                throw new ArgumentException("targetSolutionUniqueName is required.", nameof(targetSolutionUniqueName));

            var inspection = MsappInspector.Inspect(extracted.MsappBytes);
            var rewritten = MsappRewriter.Rewrite(
                extracted.MsappBytes,
                extracted.DatabaseReferencesJson,
                extracted.ConnectionReferencesJson,
                rewriteOptions);

            var tempSolutionName = MiniSolutionZipBuilder.GenerateTempSolutionUniqueName();
            var metadata = new MiniSolutionMetadata(
                UniqueName: tempSolutionName,
                DisplayName: $"DevKit REA Temp ({extracted.Name})",
                Version: "1.0.0.0",
                Publisher: targetPublisher);

            var zipBytes = MiniSolutionZipBuilder.BuildCanvasAppZip(
                metadata: metadata,
                canvasAppName: extracted.Name,
                displayName: extracted.DisplayName,
                canvasAppType: extracted.CanvasAppType,
                msappBytes: rewritten.RewrittenMsappBytes,
                databaseReferencesJson: rewritten.RewrittenDatabaseReferencesJson,
                connectionReferencesJson: rewritten.RewrittenConnectionReferencesJson,
                description: extracted.Description);

            var importResult = await MiniSolutionImporter.ImportAsync(
                context: context,
                orgService: targetOrgService,
                zipBytes: zipBytes,
                tempSolutionUniqueName: tempSolutionName,
                targetSolutionUniqueName: targetSolutionUniqueName,
                cancellationToken: cancellationToken,
                askUser: askUser).ConfigureAwait(false);

            var checklist = BuildPostDeployChecklist(extracted, inspection);

            return new CanvasAppDeployResult(
                Success: importResult.Success,
                PreservedCanvasAppName: extracted.Name,
                DisplayName: extracted.DisplayName,
                CanvasAppType: extracted.CanvasAppType,
                Kind: extracted.Kind,
                RewriteReplacements: rewritten.TotalReplacements,
                ImportResult: importResult,
                PostDeployChecklist: checklist);
        }

        internal static string[] BuildPostDeployChecklist(
            CanvasAppExtractResult extracted,
            MsappInspectionResult inspection)
        {
            var items = new List<string>();

            if (extracted.CanvasAppType == 2)
            {
                items.Add($"Preserved canvasapp.name '{extracted.Name}' for SiteMap <SubArea Page=\"...\"> and Xrm.Navigation.navigateTo calls.");
            }
            else if (extracted.CanvasAppType == 0)
            {
                items.Add("Re-share this standalone Canvas App with target Users / Entra ID Security Groups (app sharing is outside Dataverse Solutions).");
                items.Add("Update external deep links or embeds (Teams, SharePoint, Power BI, or Embedded Canvas App on Model-Driven Forms) with the new canvasappid on env_target.");
            }
            else if (extracted.CanvasAppType == 1)
            {
                items.Add("Ensure dependent Canvas Apps / Custom Pages are imported AFTER this Component Library.");
            }

            if (inspection.NonDataverseConnectors.Count > 0)
            {
                items.Add($"Authorize non-Dataverse connector(s) on env_target and verify SharePoint/SQL URLs if changed: {string.Join(", ", inspection.NonDataverseConnectors)}.");
            }

            if (inspection.ReferencedFlowIds.Count > 0)
            {
                items.Add($"Verify and activate {inspection.ReferencedFlowIds.Count} referenced Cloud Flow(s) on env_target.");
            }

            if (inspection.CodeComponents.Count > 0)
            {
                items.Add($"Confirm embedded PCF code component(s) are deployed on env_target: {string.Join(", ", inspection.CodeComponents)}.");
            }

            return items.ToArray();
        }
    }
}
