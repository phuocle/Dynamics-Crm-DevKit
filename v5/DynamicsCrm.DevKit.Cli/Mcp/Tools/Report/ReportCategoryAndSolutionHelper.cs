#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Report
{
    internal sealed class CategorySyncResult
    {
        public List<int> AddedCodes { get; init; } = [];
        public List<int> RemovedCodes { get; init; } = [];
        public List<int> KeptCodes { get; init; } = [];
        public List<int> PendingAddCodes { get; init; } = [];
        public List<int> PendingRemoveCodes { get; init; } = [];
        public string? FailedOperation { get; init; }
        public int? FailedCode { get; init; }
        public string? Error { get; init; }

        public bool HasError => !string.IsNullOrEmpty(Error);
        public bool Changed => AddedCodes.Count > 0 || RemovedCodes.Count > 0;

        public ReportCategorySyncSummary ToSummary() => new()
        {
            AddedCodes = AddedCodes.Count > 0 ? AddedCodes : null,
            RemovedCodes = RemovedCodes.Count > 0 ? RemovedCodes : null,
            KeptCodes = KeptCodes.Count > 0 ? KeptCodes : null,
            PendingAddCodes = PendingAddCodes.Count > 0 ? PendingAddCodes : null,
            PendingRemoveCodes = PendingRemoveCodes.Count > 0 ? PendingRemoveCodes : null,
            FailedOperation = FailedOperation,
            FailedCode = FailedCode,
            Error = Error
        };
    }

    internal static class ReportCategoryAndSolutionHelper
    {
        internal const int ReportComponentType = 31;

        internal const int CategorySales = 1;
        internal const int CategoryService = 2;
        internal const int CategoryMarketing = 3;
        internal const int CategoryAdministrative = 4;

        internal const string ValidCategoriesHint =
            "1 (Sales Reports), 2 (Service Reports), 3 (Marketing Reports), 4 (Administrative Reports)";

        internal static (bool IsSuccess, List<int>? Codes, string? Error) ParseCategories(IEnumerable<string>? items)
        {
            if (items == null)
                return (true, null, null);

            var codes = new List<int>();
            var seen = new HashSet<int>();

            foreach (var rawItem in items)
            {
                if (string.IsNullOrWhiteSpace(rawItem))
                    return (false, null, $"Invalid report category '{rawItem ?? ""}'. Valid values: {ValidCategoriesHint}.");

                var trimmed = rawItem.Trim();
                var normalized = NormalizeToken(trimmed);
                int? code = normalized switch
                {
                    "1" or "sales" or "salesreports" or "salesreport" => CategorySales,
                    "2" or "service" or "servicereports" or "servicereport" => CategoryService,
                    "3" or "marketing" or "marketingreports" or "marketingreport" => CategoryMarketing,
                    "4" or "administrative" or "administrativereports" or "administrativereport" or "admin" or "adminreports" or "adminreport" => CategoryAdministrative,
                    _ => null
                };

                if (!code.HasValue)
                    return (false, null, $"Invalid report category '{trimmed}'. Valid values: {ValidCategoriesHint}.");

                if (!seen.Add(code.Value))
                    return (false, null, $"Duplicate report category '{trimmed}' (code {code.Value}: {FormatCategoryCode(code.Value)}). Provide each category at most once.");

                codes.Add(code.Value);
            }

            codes.Sort();
            return (true, codes, null);
        }

        internal static string FormatCategoryCode(int code) => code switch
        {
            CategorySales => "Sales Reports",
            CategoryService => "Service Reports",
            CategoryMarketing => "Marketing Reports",
            CategoryAdministrative => "Administrative Reports",
            _ => code.ToString(CultureInfo.InvariantCulture)
        };

        internal static List<string> FormatCategoryCodes(IEnumerable<int>? codes) =>
            (codes ?? [])
                .Distinct()
                .OrderBy(c => c)
                .Select(FormatCategoryCode)
                .ToList();

        internal static CategorySyncResult PlanCategorySync(
            IOrganizationService orgService,
            Guid reportId,
            IReadOnlyCollection<int> desiredCodes)
        {
            var (rowsToDelete, codesToAdd, keptCodes) = ComputeCategoryDiff(orgService, reportId, desiredCodes);
            return new CategorySyncResult
            {
                KeptCodes = keptCodes.OrderBy(c => c).ToList(),
                PendingRemoveCodes = rowsToDelete
                    .Where(r => r.Code.HasValue)
                    .Select(r => r.Code!.Value)
                    .OrderBy(c => c)
                    .ToList(),
                PendingAddCodes = codesToAdd
            };
        }

        internal static async Task<CategorySyncResult> SyncCategoriesAsync(
            IOrganizationService orgService,
            Guid reportId,
            IReadOnlyCollection<int> desiredCodes,
            Func<Entity, Task> createAsync,
            Func<string, Guid, Task> deleteAsync)
        {
            var (rowsToDelete, codesToAdd, keptCodes) = ComputeCategoryDiff(orgService, reportId, desiredCodes);

            var removedCodes = new List<int>();
            var addedCodes = new List<int>();
            var sortedKept = keptCodes.OrderBy(c => c).ToList();

            for (var i = 0; i < rowsToDelete.Count; i++)
            {
                var row = rowsToDelete[i];
                try
                {
                    await deleteAsync("reportcategory", row.RowId).ConfigureAwait(false);
                    if (row.Code.HasValue)
                        removedCodes.Add(row.Code.Value);
                }
                catch (Exception ex)
                {
                    var pendingRemoves = rowsToDelete
                        .Skip(i)
                        .Where(r => r.Code.HasValue)
                        .Select(r => r.Code!.Value)
                        .OrderBy(c => c)
                        .ToList();

                    return new CategorySyncResult
                    {
                        AddedCodes = addedCodes.OrderBy(c => c).ToList(),
                        RemovedCodes = removedCodes.OrderBy(c => c).ToList(),
                        KeptCodes = sortedKept,
                        PendingRemoveCodes = pendingRemoves,
                        PendingAddCodes = codesToAdd.OrderBy(c => c).ToList(),
                        FailedOperation = "delete",
                        FailedCode = row.Code,
                        Error = ex.Message
                    };
                }
            }

            var reportRef = new EntityReference("report", reportId);
            for (var i = 0; i < codesToAdd.Count; i++)
            {
                var code = codesToAdd[i];
                try
                {
                    await createAsync(new Entity("reportcategory")
                    {
                        ["reportid"] = reportRef,
                        ["categorycode"] = new OptionSetValue(code)
                    }).ConfigureAwait(false);
                    addedCodes.Add(code);
                }
                catch (Exception ex)
                {
                    var pendingAdds = codesToAdd.Skip(i).OrderBy(c => c).ToList();
                    return new CategorySyncResult
                    {
                        AddedCodes = addedCodes.OrderBy(c => c).ToList(),
                        RemovedCodes = removedCodes.OrderBy(c => c).ToList(),
                        KeptCodes = sortedKept,
                        PendingRemoveCodes = [],
                        PendingAddCodes = pendingAdds,
                        FailedOperation = "create",
                        FailedCode = code,
                        Error = ex.Message
                    };
                }
            }

            return new CategorySyncResult
            {
                AddedCodes = addedCodes.OrderBy(c => c).ToList(),
                RemovedCodes = removedCodes.OrderBy(c => c).ToList(),
                KeptCodes = sortedKept
            };
        }

        private static (List<(Guid RowId, int? Code)> RowsToDelete, List<int> CodesToAdd, HashSet<int> KeptCodes) ComputeCategoryDiff(
            IOrganizationService orgService,
            Guid reportId,
            IReadOnlyCollection<int> desiredCodes)
        {
            var query = new QueryExpression("reportcategory")
            {
                ColumnSet = new ColumnSet("reportcategoryid", "categorycode")
            };
            query.Criteria.AddCondition("reportid", ConditionOperator.Equal, reportId);
            var existingRows = ((IEnumerable<Entity>?)orgService.RetrieveMultiple(query)?.Entities ?? Array.Empty<Entity>()).ToList();

            var desiredSet = new HashSet<int>(desiredCodes);
            var keptCodes = new HashSet<int>();
            var rowsToDelete = new List<(Guid RowId, int? Code)>();

            foreach (var row in existingRows)
            {
                var code = row.GetAttributeValue<OptionSetValue>("categorycode")?.Value;
                if (code.HasValue && desiredSet.Contains(code.Value) && keptCodes.Add(code.Value))
                    continue;
                rowsToDelete.Add((row.Id, code));
            }

            var codesToAdd = desiredSet
                .Where(c => !keptCodes.Contains(c))
                .OrderBy(c => c)
                .ToList();

            return (rowsToDelete, codesToAdd, keptCodes);
        }

        private static string NormalizeToken(string value)
        {
            Span<char> buffer = stackalloc char[value.Length];
            var len = 0;
            foreach (var ch in value)
            {
                if (char.IsLetterOrDigit(ch))
                    buffer[len++] = char.ToLowerInvariant(ch);
            }
            return new string(buffer[..len]);
        }
    }
}
