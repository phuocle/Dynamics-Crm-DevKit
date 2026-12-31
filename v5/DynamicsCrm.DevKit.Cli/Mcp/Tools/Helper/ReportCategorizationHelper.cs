#nullable enable
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal sealed record CategorizationSyncResult(int Added, int Removed)
    {
        internal bool Changed => Added > 0 || Removed > 0;
    }

    internal static class ReportCategorizationHelper
    {
        internal const int VisibilityReportsArea = 1;
        internal const int VisibilityForm = 2;
        internal const int VisibilityList = 3;

        internal const string ValidVisibilityHint = "reports_area (1), form (2), list (3)";
        private static readonly Regex LogicalNameRegex = new("^[a-z_][a-z0-9_]*$", RegexOptions.Compiled);

        internal static (bool IsSuccess, List<int>? Codes, string? Error) ParseVisibility(string? raw)
        {
            if (raw == null)
                return (true, null, null);
            var trimmed = raw.Trim();
            if (trimmed.Length == 0 || string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase))
                return (true, [], null);
            return ParseVisibility(trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries));
        }

        internal static (bool IsSuccess, List<int>? Codes, string? Error) ParseVisibility(IEnumerable<string>? items)
        {
            if (items == null)
                return (true, null, null);

            var codes = new HashSet<int>();
            foreach (var rawItem in items)
            {
                if (string.IsNullOrWhiteSpace(rawItem))
                    continue;
                foreach (var part in rawItem.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var token = part.Trim().ToLowerInvariant();
                    if (token.Length == 0 || token == "none")
                        continue;

                    int? code = token switch
                    {
                        "1" or "reports_area" or "reportsarea" or "reports" or "area" => VisibilityReportsArea,
                        "2" or "form" or "forms" or "forms_for_related_record_types" => VisibilityForm,
                        "3" or "list" or "lists" or "lists_for_related_record_types" => VisibilityList,
                        _ => null
                    };
                    if (!code.HasValue)
                        return (false, null, $"Invalid visibility value '{part.Trim()}'. Valid values: {ValidVisibilityHint}.");
                    codes.Add(code.Value);
                }
            }

            return (true, codes.OrderBy(c => c).ToList(), null);
        }

        internal static (bool IsSuccess, List<string>? Entities, string? Error) ParseRelatedEntities(string? raw)
        {
            if (raw == null)
                return (true, null, null);
            var trimmed = raw.Trim();
            if (trimmed.Length == 0 || string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase))
                return (true, [], null);
            return ParseRelatedEntities(trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries));
        }

        internal static (bool IsSuccess, List<string>? Entities, string? Error) ParseRelatedEntities(IEnumerable<string>? items)
        {
            if (items == null)
                return (true, null, null);

            var entities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawItem in items)
            {
                if (string.IsNullOrWhiteSpace(rawItem))
                    continue;
                foreach (var part in rawItem.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var token = part.Trim().ToLowerInvariant();
                    if (token.Length == 0 || token == "none")
                        continue;
                    if (!LogicalNameRegex.IsMatch(token))
                        return (false, null, $"Invalid related entity logical name '{part.Trim()}'. Use lowercase letters, digits, and underscores starting with a letter or underscore.");
                    entities.Add(token);
                }
            }

            return (true, entities.OrderBy(e => e, StringComparer.OrdinalIgnoreCase).ToList(), null);
        }

        internal static string FormatVisibilityCode(int code) => code switch
        {
            VisibilityReportsArea => "reports_area",
            VisibilityForm => "form",
            VisibilityList => "list",
            _ => code.ToString(CultureInfo.InvariantCulture)
        };

        internal static List<string> FormatVisibilityCodes(IEnumerable<int>? codes) =>
            (codes ?? [])
                .Distinct()
                .OrderBy(c => c)
                .Select(FormatVisibilityCode)
                .ToList();

        internal static List<string> FormatRelatedEntities(IEnumerable<string>? entities) =>
            (entities ?? [])
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .Select(e => e.Trim().ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(e => e, StringComparer.OrdinalIgnoreCase)
                .ToList();

        internal static async Task<CategorizationSyncResult> SyncVisibilityAsync(
            IOrganizationService orgService,
            Guid reportId,
            IReadOnlyCollection<int> desiredCodes,
            Func<Entity, Task> createAsync,
            Func<string, Guid, Task> deleteAsync)
        {
            var query = new QueryExpression("reportvisibility")
            {
                ColumnSet = new ColumnSet("reportvisibilityid", "visibilitycode")
            };
            query.Criteria.AddCondition("reportid", ConditionOperator.Equal, reportId);
            var existingRows = ((IEnumerable<Entity>?)orgService.RetrieveMultiple(query)?.Entities ?? Array.Empty<Entity>()).ToList();

            var desiredSet = new HashSet<int>(desiredCodes);
            var keptCodes = new HashSet<int>();
            var removed = 0;

            foreach (var row in existingRows)
            {
                var code = row.GetAttributeValue<OptionSetValue>("visibilitycode")?.Value;
                if (code.HasValue && desiredSet.Contains(code.Value) && keptCodes.Add(code.Value))
                    continue;
                await deleteAsync("reportvisibility", row.Id).ConfigureAwait(false);
                removed++;
            }

            var reportRef = new EntityReference("report", reportId);
            var added = 0;
            foreach (var code in desiredSet.OrderBy(c => c))
            {
                if (keptCodes.Contains(code))
                    continue;
                await createAsync(new Entity("reportvisibility")
                {
                    ["reportid"] = reportRef,
                    ["visibilitycode"] = new OptionSetValue(code)
                }).ConfigureAwait(false);
                added++;
            }

            return new CategorizationSyncResult(added, removed);
        }

        internal static async Task<CategorizationSyncResult> SyncRelatedEntitiesAsync(
            IOrganizationService orgService,
            Guid reportId,
            IReadOnlyCollection<string> desiredEntities,
            Func<Entity, Task> createAsync,
            Func<string, Guid, Task> deleteAsync)
        {
            var query = new QueryExpression("reportentity")
            {
                ColumnSet = new ColumnSet("reportentityid", "objecttypecode")
            };
            query.Criteria.AddCondition("reportid", ConditionOperator.Equal, reportId);
            var existingRows = ((IEnumerable<Entity>?)orgService.RetrieveMultiple(query)?.Entities ?? Array.Empty<Entity>()).ToList();

            var desiredSet = new HashSet<string>(desiredEntities.Select(e => e.Trim().ToLowerInvariant()), StringComparer.OrdinalIgnoreCase);
            var keptEntities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var removed = 0;

            foreach (var row in existingRows)
            {
                var code = row.GetAttributeValue<string>("objecttypecode")?.Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(code) && desiredSet.Contains(code) && keptEntities.Add(code))
                    continue;
                await deleteAsync("reportentity", row.Id).ConfigureAwait(false);
                removed++;
            }

            var reportRef = new EntityReference("report", reportId);
            var added = 0;
            foreach (var entityName in desiredSet.OrderBy(e => e, StringComparer.OrdinalIgnoreCase))
            {
                if (keptEntities.Contains(entityName))
                    continue;
                await createAsync(new Entity("reportentity")
                {
                    ["reportid"] = reportRef,
                    ["objecttypecode"] = entityName
                }).ConfigureAwait(false);
                added++;
            }

            return new CategorizationSyncResult(added, removed);
        }
    }
}
