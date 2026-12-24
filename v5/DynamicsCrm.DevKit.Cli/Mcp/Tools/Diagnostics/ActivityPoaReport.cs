#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics
{
    internal static class ActivityPoaReport
    {
        private const int ActivityPointerCode = 4200;
        private const int PageSize = 5000;
        private const int DefaultScanLimit = 5000;
        private const int MaxScanLimit = 50000;
        private const int DefaultTopN = 20;
        private const int MaxTopN = 100;
        private const int AggregateRecordLimitExceeded = unchecked((int)0x8004E023);
        private const int PrivilegeDeniedErrorCode = unchecked((int)0x80040220);
        private const int MissingPrivilegeErrorCode = unchecked((int)0x80048306);
        private const int AccessCheckFailedErrorCode = unchecked((int)0x8004021F);

        internal static CallToolResult Inspect(IOrganizationService orgService, string? entityName, string? recordId,
            CancellationToken cancellationToken) =>
            InspectLegacyActivity(orgService, entityName, recordId, cancellationToken);

        internal static CallToolResult Inspect(
            IOrganizationService orgService,
            string? entityName,
            string? recordId,
            McpPayload options,
            int? maxRecords = null,
            CancellationToken cancellationToken = default)
        {
            var rawScope = options.GetNullableString("scope")?.Trim();
            var normalizedScope = string.IsNullOrWhiteSpace(rawScope) ? null : rawScope.ToLowerInvariant();
            if (normalizedScope is not (null or "activity" or "table" or "organization"))
                return McpToolResults.Error(
                    $"Invalid options.scope '{rawScope}'.",
                    "Valid values: 'activity', 'table', 'organization'.");

            int? topN = null;
            if (options.HasKey("top_n"))
            {
                topN = options.GetInt("top_n", 0);
                if (topN is < 1 or > MaxTopN)
                    return McpToolResults.Error(
                        $"options.top_n must be between 1 and {MaxTopN}.",
                        $"Pass a positive integer between 1 and {MaxTopN} when scope='organization'.");
            }

            if (maxRecords.HasValue && maxRecords.Value is < 1 or > MaxScanLimit)
                return McpToolResults.Error(
                    $"max_records must be between 1 and {MaxScanLimit} for resource='poa_report'.",
                    $"Pass a bounded scan limit between 1 and {MaxScanLimit} (default {DefaultScanLimit}).");

            var cursor = options.GetNullableString("cursor")?.Trim();
            if (string.IsNullOrWhiteSpace(cursor))
                cursor = null;

            Guid? parsedRecordId = null;
            if (recordId != null)
            {
                if (!Guid.TryParse(recordId, out var id) || id == Guid.Empty)
                    return McpToolResults.Error("record_id must be a non-empty GUID for resource='poa_report'.");
                parsedRecordId = id;
            }

            if (normalizedScope == "activity")
            {
                if (topN.HasValue)
                    return McpToolResults.Error("options.top_n is only valid when options.scope='organization'.");
                if (cursor != null)
                    return McpToolResults.Error("options.cursor is only valid when options.scope='table' or 'organization'.");
                return InspectLegacyActivity(orgService, entityName, recordId, cancellationToken);
            }

            if (normalizedScope == "organization" || (normalizedScope == null && topN.HasValue))
            {
                if (!string.IsNullOrWhiteSpace(entityName))
                    return McpToolResults.Error(
                        "entity_name cannot be combined with options.scope='organization'.",
                        "Omit entity_name for organization-wide top POA ranking, or use options.scope='table'.");
                if (parsedRecordId.HasValue)
                    return McpToolResults.Error(
                        "record_id cannot be combined with options.scope='organization'.",
                        "Use options.scope='table' with entity_name and record_id to inspect a single record.");
                return InspectOrganization(orgService, topN ?? DefaultTopN, maxRecords ?? DefaultScanLimit, cursor, cancellationToken);
            }

            if (normalizedScope == "table")
            {
                if (topN.HasValue)
                    return McpToolResults.Error("options.top_n is only valid when options.scope='organization'.");
                if (string.IsNullOrWhiteSpace(entityName))
                    return McpToolResults.Error(
                        "entity_name is required when options.scope='table'.",
                        "Pass a table display or logical name (e.g. 'account' or 'email').");
                return InspectTableByName(orgService, entityName.Trim(), parsedRecordId, maxRecords ?? DefaultScanLimit, cursor, cancellationToken);
            }

            // Scope omitted and top_n omitted:
            if (string.IsNullOrWhiteSpace(entityName))
            {
                if (cursor != null || maxRecords.HasValue)
                    return InspectOrganization(orgService, DefaultTopN, maxRecords ?? DefaultScanLimit, cursor, cancellationToken);
                return InspectLegacyActivity(orgService, entityName, recordId, cancellationToken);
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), "inspect_diagnostics(resource='poa_report')");
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error, "Pass a valid table display or logical name, or use inspect_metadata(resource='tables').");

                if (IsConcreteActivity(resolved.Value) && cursor == null && !maxRecords.HasValue)
                    return InspectLegacyActivity(orgService, entityName, recordId, cancellationToken);

                return InspectResolvedTable(orgService, resolved.Value, parsedRecordId, maxRecords ?? DefaultScanLimit, cursor, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (IsPermissionDenied(ex))
            {
                return BuildPermissionDeniedError(ex, "table", entityName.Trim());
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult InspectLegacyActivity(IOrganizationService orgService, string? entityName, string? recordId,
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
            catch (Exception ex) when (IsPermissionDenied(ex))
            {
                return BuildPermissionDeniedError(ex, "activity", entityName?.Trim());
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult InspectTableByName(
            IOrganizationService orgService,
            string entityName,
            Guid? recordId,
            int scanLimit,
            string? cursorToken,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, entityName, "inspect_diagnostics(resource='poa_report')");
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error, "Pass a valid table display or logical name, or use inspect_metadata(resource='tables').");

                return InspectResolvedTable(orgService, resolved.Value, recordId, scanLimit, cursorToken, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (IsPermissionDenied(ex))
            {
                return BuildPermissionDeniedError(ex, "table", entityName);
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult InspectResolvedTable(
            IOrganizationService orgService,
            EntityMetadata table,
            Guid? recordId,
            int scanLimit,
            string? cursorToken,
            CancellationToken cancellationToken)
        {
            var unsupportedReason = GetUnsupportedTableReason(table);
            if (unsupportedReason != null)
                return McpToolResults.Error(
                    $"Table '{table.LogicalName}' is not supported for POA reporting: {unsupportedReason}",
                    "Use a User/Team-owned table that supports Dataverse record sharing (for example 'account', 'contact', or 'email').");

            var objectTypeCode = table.ObjectTypeCode!.Value;
            PoaCursor? cursor = null;
            if (cursorToken != null)
            {
                if (!TryDecodeCursor(cursorToken, "table", objectTypeCode, out cursor))
                    return McpToolResults.Error(
                        "Invalid or mismatched options.cursor for resource='poa_report' (scope='table').",
                        "Pass the exact nextCursor returned by a previous poa_report call for the same table.");
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var counts = new Counts();
                var scan = ScanBoundedPoa(
                    orgService,
                    objectTypeCode,
                    recordId,
                    scanLimit,
                    cursor,
                    row => counts.Add(HasRights(row, "direct_mask"), HasRights(row, "inherited_mask"), 1),
                    cancellationToken);

                var tableKind = IsConcreteActivity(table) ? "activity" : "table";
                var warnings = new List<string>();
                if (scan.IsTruncated)
                {
                    warnings.Add(scan.NextCursor != null
                        ? $"Result is partial: reached scan limit of {scanLimit:N0} POA rows with more records remaining. Pass options.cursor to inspect the next window."
                        : $"Result is partial: reached {scan.RowsScanned:N0} POA rows, but Dataverse did not return a continuation paging cookie.");
                }

                var completeness = scan.IsTruncated ? "partial" : "complete";
                var summary = $"Counted {counts.Total} POA rows for {tableKind} '{table.LogicalName}' (scope=table, limit={scanLimit}, completeness={completeness}).";

                return McpToolResults.Success(summary, new
                {
                    scope = "table",
                    entity = table.LogicalName,
                    tableKind,
                    objectTypeCode,
                    recordId,
                    scanLimit,
                    rowsScanned = scan.RowsScanned,
                    pagesScanned = scan.PagesScanned,
                    completeness,
                    isTruncated = scan.IsTruncated,
                    nextCursor = scan.NextCursor,
                    warnings = warnings.Count > 0 ? warnings.ToArray() : null,
                    totalPoaRows = counts.Total,
                    directOnlyRows = counts.DirectOnly,
                    inheritedOnlyRows = counts.InheritedOnly,
                    bothRows = counts.Both,
                    noRightsRows = counts.NoRights
                });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (IsPermissionDenied(ex))
            {
                return BuildPermissionDeniedError(ex, "table", table.LogicalName);
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult InspectOrganization(
            IOrganizationService orgService,
            int topN,
            int scanLimit,
            string? cursorToken,
            CancellationToken cancellationToken)
        {
            PoaCursor? cursor = null;
            if (cursorToken != null)
            {
                if (!TryDecodeCursor(cursorToken, "organization", null, out cursor))
                    return McpToolResults.Error(
                        "Invalid or mismatched options.cursor for resource='poa_report' (scope='organization').",
                        "Pass the exact nextCursor returned by a previous organization-scope poa_report call.");
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var catalogRequest = new RetrieveAllEntitiesRequest { EntityFilters = EntityFilters.Entity, RetrieveAsIfPublished = true };
                var catalog = ((RetrieveAllEntitiesResponse)orgService.Execute(catalogRequest)).EntityMetadata ?? Array.Empty<EntityMetadata>();

                var tablesByCode = new Dictionary<int, (string LogicalName, string TableKind)>();
                var codesByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var table in catalog)
                {
                    if (table.ObjectTypeCode is not > 0 || string.IsNullOrWhiteSpace(table.LogicalName))
                        continue;
                    var code = table.ObjectTypeCode.Value;
                    var kind = IsConcreteActivity(table) || code == ActivityPointerCode ? "activity" : "table";
                    tablesByCode[code] = (table.LogicalName, kind);
                    codesByName[table.LogicalName] = code;
                }

                var countsByCode = new Dictionary<int, Counts>();
                var scan = ScanBoundedPoa(
                    orgService,
                    objectTypeCode: null,
                    recordId: null,
                    scanLimit,
                    cursor,
                    row =>
                    {
                        var code = ResolveObjectTypeCode(row, codesByName);
                        if (!countsByCode.TryGetValue(code, out var bucket))
                        {
                            bucket = new Counts();
                            countsByCode[code] = bucket;
                        }
                        bucket.Add(HasRights(row, "direct_mask"), HasRights(row, "inherited_mask"), 1);
                    },
                    cancellationToken);

                var allObserved = countsByCode
                    .Where(pair => pair.Value.Total > 0)
                    .Select(pair =>
                    {
                        var (logicalName, tableKind) = tablesByCode.TryGetValue(pair.Key, out var info)
                            ? info
                            : ($"unknown_{pair.Key}", "unknown");
                        return new
                        {
                            Entity = logicalName,
                            TableKind = tableKind,
                            ObjectTypeCode = pair.Key,
                            Counts = pair.Value
                        };
                    })
                    .OrderByDescending(item => item.Counts.Total)
                    .ThenBy(item => item.Entity, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(item => item.ObjectTypeCode)
                    .ToList();

                var rankedRows = allObserved
                    .Take(topN)
                    .Select((item, index) => new
                    {
                        rank = index + 1,
                        entity = item.Entity,
                        tableKind = item.TableKind,
                        objectTypeCode = item.ObjectTypeCode,
                        poaRows = item.Counts.Total,
                        directOnlyRows = item.Counts.DirectOnly,
                        inheritedOnlyRows = item.Counts.InheritedOnly,
                        bothRows = item.Counts.Both,
                        noRightsRows = item.Counts.NoRights
                    })
                    .ToArray();

                var totalPoaRows = allObserved.Sum(item => item.Counts.Total);
                var regularTablesObserved = allObserved.Count(item => item.TableKind == "table");
                var activityTablesObserved = allObserved.Count(item => item.TableKind == "activity");

                var warnings = new List<string>();
                if (scan.IsTruncated)
                {
                    warnings.Add(scan.NextCursor != null
                        ? $"Result is partial: reached scan limit of {scanLimit:N0} POA rows with more records remaining. Rankings reflect only the scanned window; pass options.cursor to scan the next window."
                        : $"Result is partial: scanned {scan.RowsScanned:N0} POA rows, but Dataverse did not return a continuation paging cookie.");
                }
                if (allObserved.Count > topN)
                    warnings.Add($"Showing top {topN} of {allObserved.Count} observed tables (sorted by poaRows desc, entity asc).");

                var completeness = scan.IsTruncated ? "partial" : "complete";
                var summary = $"Ranked top {rankedRows.Length} of {allObserved.Count} table(s) across {totalPoaRows} POA rows (scope=organization, top_n={topN}, limit={scanLimit}, completeness={completeness}).";

                return McpToolResults.Success(summary, new
                {
                    scope = "organization",
                    topN,
                    scanLimit,
                    rowsScanned = scan.RowsScanned,
                    pagesScanned = scan.PagesScanned,
                    totalTablesObserved = allObserved.Count,
                    regularTablesObserved,
                    activityTablesObserved,
                    totalPoaRows,
                    completeness,
                    isTruncated = scan.IsTruncated,
                    nextCursor = scan.NextCursor,
                    warnings = warnings.Count > 0 ? warnings.ToArray() : null,
                    rows = rankedRows
                });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (IsPermissionDenied(ex))
            {
                return BuildPermissionDeniedError(ex, "organization", null);
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static BoundedScanResult ScanBoundedPoa(
            IOrganizationService orgService,
            int? objectTypeCode,
            Guid? recordId,
            int scanLimit,
            PoaCursor? startCursor,
            Action<Entity> onRow,
            CancellationToken cancellationToken)
        {
            var scope = objectTypeCode.HasValue ? "table" : "organization";
            var page = startCursor?.Page ?? 1;
            var cookie = startCursor?.Cookie;
            long rowsScanned = 0;
            var pagesScanned = 0;

            while (rowsScanned < scanLimit)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var remaining = (int)Math.Min(PageSize, scanLimit - rowsScanned);
                var fetch = BuildBoundedFetch(objectTypeCode, recordId, remaining, page, cookie);
                var response = Read(orgService, fetch);
                pagesScanned++;

                var skippedInPage = false;
                foreach (var row in response.Entities)
                {
                    if (rowsScanned >= scanLimit)
                    {
                        skippedInPage = true;
                        break;
                    }
                    onRow(row);
                    rowsScanned++;
                }

                if (!response.MoreRecords && !skippedInPage)
                    return new BoundedScanResult(rowsScanned, pagesScanned, IsTruncated: false, NextCursor: null);

                var hasUsableCookie = !string.IsNullOrWhiteSpace(response.PagingCookie) &&
                                      !string.Equals(response.PagingCookie, cookie, StringComparison.Ordinal) &&
                                      response.Entities.Count > 0;

                if (rowsScanned >= scanLimit)
                {
                    var nextCursor = hasUsableCookie
                        ? EncodeCursor(new PoaCursor(page + 1, response.PagingCookie, scope, objectTypeCode))
                        : null;
                    return new BoundedScanResult(rowsScanned, pagesScanned, IsTruncated: true, NextCursor: nextCursor);
                }

                if (!hasUsableCookie)
                    return new BoundedScanResult(rowsScanned, pagesScanned, IsTruncated: true, NextCursor: null);

                cookie = response.PagingCookie;
                page++;
            }

            return new BoundedScanResult(rowsScanned, pagesScanned, IsTruncated: false, NextCursor: null);
        }

        private static XElement BuildBoundedFetch(int? objectTypeCode, Guid? recordId, int count, int page, string? cookie)
        {
            var fetch = new XElement("fetch",
                new XAttribute("count", count),
                new XAttribute("page", page));
            if (!string.IsNullOrWhiteSpace(cookie))
                fetch.SetAttributeValue("paging-cookie", cookie);

            var entity = new XElement("entity", new XAttribute("name", "principalobjectaccess"),
                Project("objecttypecode", "object_type", false),
                Project("accessrightsmask", "direct_mask", false),
                Project("inheritedaccessrightsmask", "inherited_mask", false),
                new XElement("order", new XAttribute("attribute", "principalobjectaccessid")));

            if (objectTypeCode.HasValue || recordId.HasValue)
            {
                var filter = new XElement("filter");
                if (objectTypeCode.HasValue)
                    filter.Add(new XElement("condition",
                        new XAttribute("attribute", "objecttypecode"),
                        new XAttribute("operator", "eq"),
                        new XAttribute("value", objectTypeCode.Value)));
                if (recordId.HasValue)
                    filter.Add(new XElement("condition",
                        new XAttribute("attribute", "objectid"),
                        new XAttribute("operator", "eq"),
                        new XAttribute("value", recordId.Value)));
                entity.Add(filter);
            }

            fetch.Add(entity);
            return fetch;
        }

        private static string? GetUnsupportedTableReason(EntityMetadata table)
        {
            if (table.ObjectTypeCode is not > 0)
                return "table has no valid ObjectTypeCode.";
            if (string.Equals(table.LogicalName, "principalobjectaccess", StringComparison.OrdinalIgnoreCase))
                return "principalobjectaccess is the POA system table itself.";
            if (table.ObjectTypeCode == ActivityPointerCode ||
                string.Equals(table.LogicalName, "activitypointer", StringComparison.OrdinalIgnoreCase))
                return "activitypointer is an abstract base Activity table; query a concrete Activity table (such as 'email' or 'task') or use scope='organization'.";
            if (table.DataProviderId.HasValue && table.DataProviderId.Value != Guid.Empty)
                return "virtual tables do not store Dataverse PrincipalObjectAccess records.";
            if (table.IsIntersect == true)
                return "intersect (N:N) tables do not support record-level sharing in PrincipalObjectAccess.";
            if (table.OwnershipType is OwnershipTypes.OrganizationOwned or OwnershipTypes.None)
                return $"tables with ownership '{table.OwnershipType}' do not support record-level sharing in PrincipalObjectAccess.";
            return null;
        }

        private static int ResolveObjectTypeCode(Entity row, Dictionary<string, int> codesByName)
        {
            var raw = ReadValue(row, "object_type") ?? ReadValue(row, "objecttypecode") ?? ReadValue(row, "activity_type");
            return raw switch
            {
                OptionSetValue option => option.Value,
                int number => number,
                string text when int.TryParse(text, out var number) => number,
                string name when codesByName.TryGetValue(name, out var namedCode) => namedCode,
                _ => throw new InvalidOperationException("Dataverse returned an invalid objecttypecode for a POA row.")
            };
        }

        private static bool IsPermissionDenied(Exception ex)
        {
            if (ex is UnauthorizedAccessException)
                return true;

            if (ex is FaultException<OrganizationServiceFault> fault)
            {
                var code = fault.Detail?.ErrorCode ?? 0;
                if (code is PrivilegeDeniedErrorCode or MissingPrivilegeErrorCode or AccessCheckFailedErrorCode)
                    return true;
                var msg = (fault.Detail?.Message ?? fault.Message ?? "").ToLowerInvariant();
                if (msg.Contains("prvread") || msg.Contains("access is denied") || msg.Contains("missing privilege") ||
                    msg.Contains("seclib") || msg.Contains("principal user") || msg.Contains("insufficient permissions"))
                    return true;
            }

            return false;
        }

        private static CallToolResult BuildPermissionDeniedError(Exception ex, string scope, string? entityName)
        {
            string? errorCode = null;
            if (ex is FaultException<OrganizationServiceFault> fault && fault.Detail != null)
                errorCode = $"0x{fault.Detail.ErrorCode:X8}";

            var target = string.IsNullOrWhiteSpace(entityName) ? $"scope '{scope}'" : $"table '{entityName}' (scope '{scope}')";
            return McpToolResults.Error(
                $"Permission denied while reading PrincipalObjectAccess for {target}. This is an access error, not a zero-row count.",
                "Verify the signed-in user has read privilege on PrincipalObjectAccess and table metadata, then retry.",
                new
                {
                    errorKind = "permission_denied",
                    scope,
                    entity = entityName,
                    errorCode,
                    message = ex.Message
                });
        }

        private static string EncodeCursor(PoaCursor cursor)
        {
            var json = JsonSerializer.Serialize(cursor);
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        }

        private static bool TryDecodeCursor(string token, string expectedScope, int? expectedObjectTypeCode, out PoaCursor? cursor)
        {
            cursor = null;
            try
            {
                var bytes = Convert.FromBase64String(token);
                var parsed = JsonSerializer.Deserialize<PoaCursor>(Encoding.UTF8.GetString(bytes));
                if (parsed == null || parsed.Page < 2 || string.IsNullOrWhiteSpace(parsed.Cookie))
                    return false;
                if (!string.Equals(parsed.Scope, expectedScope, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (expectedObjectTypeCode.HasValue && parsed.ObjectTypeCode != expectedObjectTypeCode)
                    return false;
                cursor = parsed;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private sealed record PoaCursor(int Page, string Cookie, string Scope, int? ObjectTypeCode);

        private sealed record BoundedScanResult(long RowsScanned, int PagesScanned, bool IsTruncated, string? NextCursor);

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
