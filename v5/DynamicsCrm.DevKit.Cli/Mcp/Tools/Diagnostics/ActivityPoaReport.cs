#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Threading;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics
{
    internal static class ActivityPoaReport
    {
        private const int ActivityPointerCode = 4200;
        private const int PageSize = 5000;
        private const int AggregateRecordLimitExceeded = unchecked((int)0x8004E023);

        internal static CallToolResult Inspect(IOrganizationService orgService, string? entityName, string? recordId,
            CancellationToken cancellationToken)
        {
            Guid? activityId = null;
            if (recordId != null)
            {
                if (!Guid.TryParse(recordId, out var id) || id == Guid.Empty)
                    return McpToolResults.Error("record_id must be a non-empty activity GUID for resource='poa_report'.");
                activityId = id;
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                EntityMetadata[] catalog;
                if (string.IsNullOrWhiteSpace(entityName))
                {
                    var request = new RetrieveAllEntitiesRequest { EntityFilters = EntityFilters.Entity, RetrieveAsIfPublished = true };
                    catalog = ((RetrieveAllEntitiesResponse)orgService.Execute(request)).EntityMetadata;
                }
                else
                {
                    var table = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), "inspect_diagnostics(resource='poa_report')");
                    if (!table.IsSuccess)
                        return McpToolResults.Error(table.Error, "Pass an Activity table name such as 'email' or 'task'.");
                    if (!IsConcreteActivity(table.Value))
                        return McpToolResults.Error($"'{table.Value.LogicalName}' is not a concrete Activity table.",
                            "Use a concrete Activity table such as 'email' or 'task', or omit entity_name for all types.");
                    catalog = [table.Value];
                }

                var activityTypes = catalog.Where(IsConcreteActivity).ToDictionary(
                    table => table.ObjectTypeCode!.Value, table => table.LogicalName);
                var typeCodes = activityTypes.Keys.OrderBy(code => code).ToArray();
                var counts = typeCodes.ToDictionary(code => code, _ => new Counts());
                if (typeCodes.Length > 0)
                {
                    var codesByName = activityTypes.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.OrdinalIgnoreCase);
                    CountRows(orgService, typeCodes, activityId, false, counts, codesByName, cancellationToken);
                    CountRows(orgService, typeCodes, activityId, true, counts, codesByName, cancellationToken);
                }

                var rows = counts.Where(pair => pair.Value.Total != 0 || !string.IsNullOrWhiteSpace(entityName))
                    .OrderByDescending(pair => pair.Value.Total)
                    .ThenBy(pair => activityTypes[pair.Key], StringComparer.Ordinal)
                    .Select(pair => new
                    {
                        activityType = activityTypes[pair.Key],
                        objectTypeCode = pair.Key,
                        poaRows = pair.Value.Total,
                        directOnlyRows = pair.Value.DirectOnly,
                        inheritedOnlyRows = pair.Value.InheritedOnly,
                        bothRows = pair.Value.Both,
                        noRightsRows = pair.Value.NoRights
                    })
                    .ToArray();
                var total = rows.Sum(row => row.poaRows);
                return McpToolResults.Success($"Counted {total} POA rows across {rows.Length} Activity types.",
                    new { recordId = activityId, totalPoaRows = total, rows });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static bool IsConcreteActivity(EntityMetadata table) =>
            table.IsActivity == true && table.ObjectTypeCode is > 0 and not ActivityPointerCode;

        private static void CountRows(IOrganizationService orgService, int[] codes, Guid? activityId, bool fromPointer,
            Dictionary<int, Counts> counts, Dictionary<string, int> codesByName, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EntityCollection? aggregate;
            try
            {
                aggregate = Read(orgService, BuildFetch(codes, activityId, fromPointer, true));
            }
            catch (FaultException<OrganizationServiceFault> ex) when (ex.Detail.ErrorCode == AggregateRecordLimitExceeded)
            {
                aggregate = null;
            }

            if (aggregate is { MoreRecords: false })
            {
                foreach (var row in aggregate.Entities)
                    Accumulate(row, ReadCount(row), counts, codesByName);
                return;
            }

            // Aggregate queries can exceed the platform limit. Restart this branch with row paging.
            var reporter = McpProgressContext.Current;
            var branchLabel = fromPointer ? "activitypointer" : "concrete activity";
            var fetch = BuildFetch(codes, activityId, fromPointer, false);
            string? cookie = null;
            long rowsLoaded = 0;
            for (var page = 1; ; page++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                reporter.Report(page, null, $"POA report ({branchLabel}): paging fallback page {page} ({rowsLoaded:N0} rows counted)...");
                fetch.SetAttributeValue("page", page);
                fetch.SetAttributeValue("paging-cookie", cookie);
                var response = Read(orgService, fetch);
                foreach (var row in response.Entities)
                    Accumulate(row, 1, counts, codesByName);
                rowsLoaded += response.Entities.Count;

                if (!response.MoreRecords)
                {
                    reporter.Report(page, null, $"POA report ({branchLabel}): counted {rowsLoaded:N0} rows across {page} page(s).", force: true);
                    return;
                }
                if (string.IsNullOrWhiteSpace(response.PagingCookie) ||
                    string.Equals(response.PagingCookie, cookie, StringComparison.Ordinal) || response.Entities.Count == 0)
                    throw new InvalidOperationException("Dataverse did not return a usable POA paging cookie. Narrow the report and retry.");
                cookie = response.PagingCookie;
            }
        }

        private static EntityCollection Read(IOrganizationService orgService, XElement fetch) =>
            orgService.RetrieveMultiple(new FetchExpression(fetch.ToString(SaveOptions.DisableFormatting)));

        private static XElement BuildFetch(int[] codes, Guid? activityId, bool fromPointer, bool aggregate)
        {
            var fetch = new XElement("fetch", aggregate ? new XAttribute("aggregate", "true") : new XAttribute("count", PageSize));
            var entity = new XElement("entity", new XAttribute("name", "principalobjectaccess"),
                Project("accessrightsmask", "direct_mask", aggregate),
                Project("inheritedaccessrightsmask", "inherited_mask", aggregate));
            fetch.Add(entity);
            if (aggregate)
                entity.Add(new XElement("attribute", new XAttribute("name", "principalobjectaccessid"),
                    new XAttribute("alias", "poa_count"), new XAttribute("aggregate", "count")));
            else
                entity.Add(new XElement("order", new XAttribute("attribute", "principalobjectaccessid")));

            var filter = new XElement("filter", CodeCondition("objecttypecode", fromPointer ? [ActivityPointerCode] : codes));
            if (activityId.HasValue)
                filter.Add(new XElement("condition", new XAttribute("attribute", "objectid"),
                    new XAttribute("operator", "eq"), new XAttribute("value", activityId.Value)));
            entity.Add(filter);

            if (fromPointer)
                entity.Add(new XElement("link-entity", new XAttribute("name", "activitypointer"), new XAttribute("alias", "activity"),
                    new XAttribute("from", "activityid"), new XAttribute("to", "objectid"), new XAttribute("link-type", "inner"),
                    Project("activitytypecode", "activity_type", aggregate),
                    new XElement("filter", CodeCondition("activitytypecode", codes))));
            else
                entity.Add(Project("objecttypecode", "activity_type", aggregate));
            return fetch;
        }

        private static XElement Project(string field, string alias, bool aggregate) =>
            new("attribute", new XAttribute("name", field), new XAttribute("alias", alias),
                aggregate ? new XAttribute("groupby", "true") : null);

        private static XElement CodeCondition(string attribute, int[] codes) =>
            codes.Length == 1
                ? new XElement("condition", new XAttribute("attribute", attribute), new XAttribute("operator", "eq"), new XAttribute("value", codes[0]))
                : new XElement("condition", new XAttribute("attribute", attribute), new XAttribute("operator", "in"),
                    codes.Select(code => new XElement("value", code)));

        private static void Accumulate(Entity row, long count, Dictionary<int, Counts> counts, Dictionary<string, int> codesByName)
        {
            if (count == 0)
                return;
            var activityType = ReadValue(row, "activity_type");
            var code = activityType switch
            {
                OptionSetValue option => option.Value,
                int number => number,
                string text when int.TryParse(text, out var number) => number,
                string name when codesByName.TryGetValue(name, out var namedCode) => namedCode,
                _ => throw new InvalidOperationException("Dataverse returned an invalid activity type for a POA row.")
            };
            if (!counts.TryGetValue(code, out var bucket))
                throw new InvalidOperationException($"Dataverse returned unexpected activity type code {code} in the POA report.");
            bucket.Add(HasRights(row, "direct_mask"), HasRights(row, "inherited_mask"), count);
        }

        private static long ReadCount(Entity row) => ReadValue(row, "poa_count") switch
        {
            int count when count >= 0 => count,
            long count when count >= 0 => count,
            _ => throw new InvalidOperationException("Dataverse returned an invalid POA row count.")
        };

        private static bool HasRights(Entity row, string alias) => ReadValue(row, alias) switch
        {
            null => false,
            int mask => mask != 0,
            _ => throw new InvalidOperationException($"Dataverse returned an invalid POA access mask for '{alias}'.")
        };

        private static object? ReadValue(Entity row, string alias) =>
            row.Attributes.TryGetValue(alias, out var field) ? field is AliasedValue aliased ? aliased.Value : field : null;

        private sealed class Counts
        {
            internal long DirectOnly { get; private set; }
            internal long InheritedOnly { get; private set; }
            internal long Both { get; private set; }
            internal long NoRights { get; private set; }
            internal long Total => DirectOnly + InheritedOnly + Both + NoRights;

            internal void Add(bool direct, bool inherited, long count)
            {
                switch (direct, inherited)
                {
                    case (true, false): DirectOnly += count; break;
                    case (false, true): InheritedOnly += count; break;
                    case (true, true): Both += count; break;
                    default: NoRights += count; break;
                }
            }
        }
    }
}
