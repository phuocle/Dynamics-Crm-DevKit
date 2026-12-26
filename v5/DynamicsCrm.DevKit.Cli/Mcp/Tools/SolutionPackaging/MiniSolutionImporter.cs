#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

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
    /// Imports a minimal Unmanaged Solution ZIP via ImportSolutionRequest, attaches imported components
    /// to the real target Unmanaged Solution, and automatically deletes the temporary unmanaged solution container.
    /// </summary>
    internal static class MiniSolutionImporter
    {
        public static Task<MiniSolutionImportResult> ImportAsync(
            McpExecutionContext context,
            IOrganizationService orgService,
            byte[] zipBytes,
            string? tempSolutionUniqueName = null,
            string? targetSolutionUniqueName = null,
            IReadOnlyList<MiniSolutionImportComponent>? explicitComponents = null,
            bool publishWorkflows = false,
            CancellationToken cancellationToken = default)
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
            var shouldCleanupTemp = !string.IsNullOrWhiteSpace(normalizedTemp) &&
                !string.Equals(normalizedTemp, normalizedTarget, StringComparison.OrdinalIgnoreCase);

            try
            {
                var request = new ImportSolutionRequest
                {
                    CustomizationFile = zipBytes,
                    ImportJobId = importJobId,
                    OverwriteUnmanagedCustomizations = true,
                    PublishWorkflows = publishWorkflows,
                    HoldingSolution = false,
                    ConvertToManaged = false
                };

                DataverseMutationExecutor.ExecuteApprovedMiniSolutionImport(context, orgService, request);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var jobData = TryReadImportJobData(orgService, importJobId);
                return Task.FromResult(new MiniSolutionImportResult(
                    Success: false,
                    ImportJobId: importJobId,
                    TempSolutionUniqueName: normalizedTemp,
                    TempSolutionDeleted: false,
                    TargetSolutionUniqueName: normalizedTarget,
                    ComponentsAttachedToTarget: 0,
                    ErrorMessage: ex.Message,
                    ImportJobData: jobData,
                    Warnings: warnings.ToArray()));
            }

            var attachedCount = 0;
            var tempDeleted = false;

            if (shouldCleanupTemp)
            {
                var tempSolution = FindSolutionByUniqueName(orgService, normalizedTemp!);
                if (tempSolution == null)
                {
                    warnings.Add($"Temporary solution '{normalizedTemp}' was not found after import; skipping cleanup.");
                }
                else
                {
                    var isManaged = tempSolution.GetAttributeValue<bool>("ismanaged");

                    // 1. Determine components to attach to the real target unmanaged solution
                    var componentsToAttach = ResolveComponentsToAttach(orgService, tempSolution.Id, explicitComponents);
                    if (!string.IsNullOrWhiteSpace(normalizedTarget))
                    {
                        foreach (var comp in componentsToAttach)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var attachRes = SolutionComponentCreateHelper.AddExistingComponent(
                                context, orgService, comp.ObjectId, comp.ComponentType, normalizedTarget);
                            if (attachRes.IsAddToSolution)
                                attachedCount++;
                            else if (!string.IsNullOrWhiteSpace(attachRes.AddToSolutionWarning))
                                warnings.Add(attachRes.AddToSolutionWarning);
                        }
                    }

                    // 2. Mandatory auto-delete of temporary unmanaged solution container (never delete managed!)
                    if (isManaged)
                    {
                        warnings.Add($"Refused to auto-delete '{normalizedTemp}' because ismanaged=true.");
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
                                warnings.Add($"Temporary unmanaged solution '{normalizedTemp}' still exists on readback after Delete.");
                            }
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            warnings.Add($"Failed to auto-delete temporary unmanaged solution '{normalizedTemp}': {ex.Message}");
                        }
                    }
                }
            }

            return Task.FromResult(new MiniSolutionImportResult(
                Success: true,
                ImportJobId: importJobId,
                TempSolutionUniqueName: normalizedTemp,
                TempSolutionDeleted: tempDeleted,
                TargetSolutionUniqueName: normalizedTarget,
                ComponentsAttachedToTarget: attachedCount,
                ErrorMessage: null,
                ImportJobData: null,
                Warnings: warnings.ToArray()));
        }

        private static List<MiniSolutionImportComponent> ResolveComponentsToAttach(
            IOrganizationService orgService,
            Guid tempSolutionId,
            IReadOnlyList<MiniSolutionImportComponent>? explicitComponents)
        {
            if (explicitComponents is { Count: > 0 })
                return explicitComponents.ToList();

            var query = new QueryExpression("solutioncomponent")
            {
                NoLock = true,
                ColumnSet = new ColumnSet("componenttype", "objectid"),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("solutionid", ConditionOperator.Equal, tempSolutionId) }
                }
            };

            var rows = orgService.RetrieveMultiple(query)?.Entities;
            if (rows == null || rows.Count == 0)
                return [];

            return rows
                .Select(r => new MiniSolutionImportComponent(
                    r.GetAttributeValue<OptionSetValue>("componenttype")?.Value ?? 0,
                    r.GetAttributeValue<Guid>("objectid")))
                .Where(c => c.ComponentType > 0 && c.ObjectId != Guid.Empty)
                .ToList();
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
                var job = orgService.Retrieve("importjob", importJobId, new ColumnSet("data", "progress", "solutionname"));
                return job?.GetAttributeValue<string>("data");
            }
            catch
            {
                return null;
            }
        }
    }
}
