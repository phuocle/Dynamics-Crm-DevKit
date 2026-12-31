#nullable enable
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal static class QueryExportHelper
    {
        internal const int AutoExportRowThreshold = 500;
        internal const int AutoExportByteThreshold = 24 * 1024;
        internal const int HardInlineRowLimit = 500;
        internal const int HardInlineByteLimit = 64 * 1024;
        internal const int InlinePreviewLimit = 20;
        internal const int InlinePreviewByteBudget = 8 * 1024;

        private static readonly JsonSerializerOptions IndentedJson = new()
        {
            WriteIndented = true
        };

        private static readonly HashSet<string> ReadOnlySystemFields = new(StringComparer.OrdinalIgnoreCase)
        {
            "_entity",
            "_id",
            "createdon",
            "modifiedon",
            "createdby",
            "modifiedby",
            "createdonbehalfby",
            "modifiedonbehalfby",
            "versionnumber",
            "importsequencenumber",
            "timezoneruleversionnumber",
            "utcconversiontimezonecode",
            "owningbusinessunit",
            "owninguser",
            "owningteam",
            "transactioncurrencyid_base"
        };

        internal static bool TryNormalizeExportFormat(string? exportFormat, out string normalized, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(exportFormat))
            {
                normalized = "auto";
                return true;
            }

            normalized = exportFormat.Trim().ToLowerInvariant();
            if (normalized is "auto" or "none" or "csv" or "json" or "import_json")
                return true;

            error = $"Invalid export_format '{exportFormat.Trim()}'.";
            return false;
        }

        internal static int EstimateUtf8Bytes(object? value) =>
            value == null ? 0 : Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(value));

        internal static List<T> TakeByteCappedPreview<T>(List<T> rows, int maxRows = InlinePreviewLimit, int maxBytes = InlinePreviewByteBudget)
        {
            if (rows == null || rows.Count == 0)
                return new List<T>();

            var limit = Math.Min(rows.Count, maxRows);
            var preview = new List<T>(limit);
            var usedBytes = 2;
            for (var i = 0; i < limit; i++)
            {
                var rowBytes = EstimateUtf8Bytes(rows[i]) + 1;
                if (preview.Count > 0 && usedBytes + rowBytes > maxBytes)
                    break;
                preview.Add(rows[i]);
                usedBytes += rowBytes;
            }
            return preview;
        }

        internal static bool ShouldExport(string normalizedFormat, int rowCount, out string effectiveFormat, out bool autoExported) =>
            ShouldExport(normalizedFormat, rowCount, 0, out effectiveFormat, out autoExported, out _);

        internal static bool ShouldExport(
            string normalizedFormat,
            int rowCount,
            int estimatedBytes,
            out string effectiveFormat,
            out bool autoExported,
            out string exportReason)
        {
            autoExported = false;
            exportReason = "";
            switch (normalizedFormat)
            {
                case "csv":
                case "json":
                case "import_json":
                    effectiveFormat = normalizedFormat;
                    return true;
                case "none":
                    effectiveFormat = "";
                    return false;
                default: // "auto"
                    if (rowCount > AutoExportRowThreshold)
                    {
                        effectiveFormat = "json";
                        autoExported = true;
                        exportReason = $"exceeded {AutoExportRowThreshold}-row threshold";
                        return true;
                    }
                    if (estimatedBytes > AutoExportByteThreshold)
                    {
                        effectiveFormat = "json";
                        autoExported = true;
                        exportReason = $"exceeded {AutoExportByteThreshold / 1024} KB inline threshold";
                        return true;
                    }
                    effectiveFormat = "";
                    return false;
            }
        }

        internal static string FormatUtcIso8601(DateTime dt) =>
            (dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt)
                .ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        internal static string? TryNormalizeUtcIso8601(object? value)
        {
            if (value == null) return null;
            if (value is DateTime dt)
                return FormatUtcIso8601(dt);
            if (value is DateTimeOffset dto)
                return dto.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var text = value.ToString()?.Trim();
            if (string.IsNullOrEmpty(text)) return null;
            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                return parsed.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            return text;
        }

        internal static async Task<bool> SupportsOverriddenCreatedOnAsync(
            MetadataService? metadataService,
            IOrganizationService? orgService,
            string? entityLogicalName)
        {
            if (string.IsNullOrWhiteSpace(entityLogicalName))
                return true;

            if (metadataService != null)
            {
                try
                {
                    var meta = await metadataService.FetchEntityMetadataAsync(entityLogicalName).ConfigureAwait(false);
                    if (meta?.Attributes != null && meta.Attributes.Length > 0)
                    {
                        var attr = meta.Attributes.FirstOrDefault(a =>
                            string.Equals(a.LogicalName, "overriddencreatedon", StringComparison.OrdinalIgnoreCase));
                        return attr != null && attr.IsValidForCreate != false;
                    }
                }
                catch (FaultException<OrganizationServiceFault>)
                {
                    return false;
                }
                catch
                {
                    // Non-fault metadata lookup failure (e.g. test stub) — fall through.
                }
            }

            if (orgService != null)
            {
                try
                {
                    var response = (RetrieveAttributeResponse)orgService.Execute(new RetrieveAttributeRequest
                    {
                        EntityLogicalName = entityLogicalName,
                        LogicalName = "overriddencreatedon",
                        RetrieveAsIfPublished = true
                    });
                    return response.AttributeMetadata != null && response.AttributeMetadata.IsValidForCreate != false;
                }
                catch (FaultException<OrganizationServiceFault>)
                {
                    return false;
                }
                catch
                {
                    // Unit-test fakes that only mock RetrieveMultiple fall back to true.
                }
            }

            return true;
        }

        internal static List<Dictionary<string, object?>> BuildImportReadyRecords(
            IEnumerable<Entity> entities,
            bool includeId,
            bool preserveCreatedOn = false)
        {
            var result = new List<Dictionary<string, object?>>();
            foreach (var entity in entities)
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                var primaryKey = string.IsNullOrWhiteSpace(entity.LogicalName) ? null : $"{entity.LogicalName}id";

                if (includeId && !string.IsNullOrEmpty(primaryKey) && entity.Id != Guid.Empty)
                    row[primaryKey] = entity.Id.ToString("D");

                foreach (var kvp in entity.Attributes.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var key = kvp.Key;
                    var val = kvp.Value;
                    if (val == null || val is AliasedValue)
                        continue;
                    if (ReadOnlySystemFields.Contains(key) || key.EndsWith("_base", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!string.IsNullOrEmpty(primaryKey) && key.Equals(primaryKey, StringComparison.OrdinalIgnoreCase))
                    {
                        if (includeId && val is Guid g && g != Guid.Empty)
                            row[primaryKey] = g.ToString("D");
                        continue;
                    }

                    switch (val)
                    {
                        case EntityReference er when er.Id != Guid.Empty:
                            var lookupKey = !string.IsNullOrWhiteSpace(er.LogicalName)
                                ? $"{key}@{er.LogicalName}"
                                : key;
                            row[lookupKey] = er.Id.ToString("D");
                            break;

                        case OptionSetValue osv:
                            row[key] = osv.Value;
                            break;

                        case OptionSetValueCollection osvc:
                            row[key] = osvc.Select(o => o.Value).ToArray();
                            break;

                        case Money money:
                            row[key] = money.Value;
                            break;

                        case DateTime dt:
                            row[key] = FormatUtcIso8601(dt);
                            break;

                        case EntityCollection ec when ec.Entities.Count > 0 &&
                            ec.Entities.All(p => string.Equals(p.LogicalName, "activityparty", StringComparison.OrdinalIgnoreCase)):
                            var parties = new List<Dictionary<string, object?>>();
                            foreach (var party in ec.Entities)
                            {
                                var pDict = new Dictionary<string, object?>();
                                if (party.TryGetAttributeValue<EntityReference>("partyid", out var pRef) && pRef != null && pRef.Id != Guid.Empty)
                                {
                                    pDict["id"] = pRef.Id.ToString("D");
                                    if (!string.IsNullOrWhiteSpace(pRef.LogicalName))
                                        pDict["type"] = pRef.LogicalName;
                                }
                                if (party.TryGetAttributeValue<string>("addressused", out var addr) && !string.IsNullOrWhiteSpace(addr))
                                    pDict["addressused"] = addr;
                                if (pDict.Count > 0)
                                    parties.Add(pDict);
                            }
                            if (parties.Count > 0)
                                row[key] = parties;
                            break;

                        case Guid g:
                            row[key] = g.ToString("D");
                            break;

                        case bool or int or long or decimal or double or float or string:
                            row[key] = val;
                            break;

                        default:
                            row[key] = Convert.ToString(val, CultureInfo.InvariantCulture);
                            break;
                    }
                }

                if (preserveCreatedOn && !row.ContainsKey("overriddencreatedon") &&
                    entity.Attributes.TryGetValue("createdon", out var createdOnVal))
                {
                    var normalizedCreatedOn = TryNormalizeUtcIso8601(createdOnVal);
                    if (!string.IsNullOrEmpty(normalizedCreatedOn))
                        row["overriddencreatedon"] = normalizedCreatedOn;
                }

                result.Add(row);
            }
            return result;
        }

        internal static List<Dictionary<string, object?>> BuildImportReadyRowsFromSql(
            IEnumerable<Dictionary<string, object>> rows,
            string? primaryEntity,
            bool includeId,
            bool preserveCreatedOn = false)
        {
            var result = new List<Dictionary<string, object?>>();
            var primaryKey = string.IsNullOrWhiteSpace(primaryEntity) ? null : $"{primaryEntity}id";

            foreach (var raw in rows)
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                object? sourceCreatedOn = null;

                foreach (var kvp in raw.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var key = kvp.Key;
                    var val = kvp.Value;
                    if (val == null || key.Contains('@', StringComparison.Ordinal))
                        continue;

                    if (key.Equals("createdon", StringComparison.OrdinalIgnoreCase))
                        sourceCreatedOn = val;

                    // Convert Web API OData lookup key _<field>_value -> <field> or <field>@<logicalname>
                    if (key.StartsWith("_", StringComparison.Ordinal) && key.EndsWith("_value", StringComparison.OrdinalIgnoreCase) && key.Length > 7)
                    {
                        var fieldName = key.Substring(1, key.Length - 7);
                        if (ReadOnlySystemFields.Contains(fieldName))
                            continue;
                        var targetKey = $"{key}@Microsoft.Dynamics.CRM.lookuplogicalname";
                        var targetEntity = raw.TryGetValue(targetKey, out var tObj) ? tObj?.ToString() : null;
                        var finalKey = !string.IsNullOrWhiteSpace(targetEntity) ? $"{fieldName}@{targetEntity}" : fieldName;
                        row[finalKey] = val;
                        continue;
                    }

                    if (ReadOnlySystemFields.Contains(key) || key.EndsWith("_base", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!includeId && !string.IsNullOrEmpty(primaryKey) && key.Equals(primaryKey, StringComparison.OrdinalIgnoreCase))
                        continue;

                    row[key] = val;
                }

                if (preserveCreatedOn && !row.ContainsKey("overriddencreatedon") && sourceCreatedOn != null)
                {
                    var normalizedCreatedOn = TryNormalizeUtcIso8601(sourceCreatedOn);
                    if (!string.IsNullOrEmpty(normalizedCreatedOn))
                        row["overriddencreatedon"] = normalizedCreatedOn;
                }

                result.Add(row);
            }
            return result;
        }

        internal static List<Dictionary<string, string>> ApplyPreserveCreatedOnToDisplayRows(List<Dictionary<string, string>> rows)
        {
            return rows.Select(r =>
            {
                var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string? createdOn = null;
                foreach (var kvp in r)
                {
                    if (kvp.Key.Equals("createdon", StringComparison.OrdinalIgnoreCase))
                    {
                        createdOn = kvp.Value;
                        continue;
                    }
                    copy[kvp.Key] = kvp.Value;
                }
                if (!copy.ContainsKey("overriddencreatedon") && !string.IsNullOrWhiteSpace(createdOn))
                    copy["overriddencreatedon"] = createdOn;
                return copy;
            }).ToList();
        }

        internal static List<Dictionary<string, object?>> ApplyPreserveCreatedOnToObjectRows(List<Dictionary<string, object?>> rows)
        {
            return rows.Select(r =>
            {
                var copy = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                object? createdOn = null;
                foreach (var kvp in r)
                {
                    if (kvp.Key.Equals("createdon", StringComparison.OrdinalIgnoreCase))
                    {
                        createdOn = kvp.Value;
                        continue;
                    }
                    if (kvp.Key.StartsWith("createdon@", StringComparison.OrdinalIgnoreCase))
                        continue;
                    copy[kvp.Key] = kvp.Value;
                }
                if (!copy.ContainsKey("overriddencreatedon") && createdOn != null)
                {
                    var normalized = TryNormalizeUtcIso8601(createdOn);
                    if (!string.IsNullOrEmpty(normalized))
                        copy["overriddencreatedon"] = normalized;
                }
                return copy;
            }).ToList();
        }

        internal static string WriteExportFile(
            string workspaceFolder,
            string envFolder,
            string entityOrPrefix,
            string effectiveFormat,
            List<Dictionary<string, string>>? displayRows,
            List<Dictionary<string, object?>>? objectRows,
            bool includeId)
        {
            var safePrefix = SanitizeFileStem(string.IsNullOrWhiteSpace(entityOrPrefix) ? "query" : entityOrPrefix);
            var exportDir = DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, envFolder, "exports");
            Directory.CreateDirectory(exportDir);

            var timestamp = DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
            var unique = Guid.NewGuid().ToString("N").Substring(0, 6);
            var ext = effectiveFormat == "csv" ? "csv" : "json";
            var suffix = effectiveFormat == "import_json" ? "_import" : "";
            var filePath = Path.Combine(exportDir, $"{safePrefix}_{timestamp}_{unique}{suffix}.{ext}");

            if (effectiveFormat == "csv")
            {
                var csv = BuildCsv(displayRows, objectRows, includeId, entityOrPrefix);
                File.WriteAllText(filePath, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            }
            else if (effectiveFormat == "import_json")
            {
                var json = JsonSerializer.Serialize(objectRows ?? [], IndentedJson);
                File.WriteAllText(filePath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            else
            {
                if (displayRows != null)
                {
                    var rowsToWrite = includeId ? displayRows : StripIdFromStringRows(displayRows, entityOrPrefix);
                    var json = JsonSerializer.Serialize(rowsToWrite, IndentedJson);
                    File.WriteAllText(filePath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                }
                else
                {
                    var rowsToWrite = includeId ? (objectRows ?? []) : StripIdFromObjectRows(objectRows ?? [], entityOrPrefix);
                    var json = JsonSerializer.Serialize(rowsToWrite, IndentedJson);
                    File.WriteAllText(filePath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                }
            }

            return filePath;
        }

        internal static string BuildImportHint(string? entityName, string exportPath)
        {
            var entity = string.IsNullOrWhiteSpace(entityName) ? "<entity_logical_name>" : entityName;
            return $"To import into a target environment, call manage_data(resource='bulk', action='upsert', entity_name='{entity}', payload={{records_file_path:'{exportPath}'}}).";
        }

        private static List<Dictionary<string, string>> StripIdFromStringRows(List<Dictionary<string, string>> rows, string? entity)
        {
            var pk = string.IsNullOrWhiteSpace(entity) ? null : $"{entity}id";
            return rows.Select(r =>
            {
                var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kvp in r)
                {
                    if (kvp.Key.Equals("_id", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!string.IsNullOrEmpty(pk) && kvp.Key.Equals(pk, StringComparison.OrdinalIgnoreCase))
                        continue;
                    copy[kvp.Key] = kvp.Value;
                }
                return copy;
            }).ToList();
        }

        private static List<Dictionary<string, object?>> StripIdFromObjectRows(List<Dictionary<string, object?>> rows, string? entity)
        {
            var pk = string.IsNullOrWhiteSpace(entity) ? null : $"{entity}id";
            return rows.Select(r =>
            {
                var copy = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var kvp in r)
                {
                    if (kvp.Key.Equals("_id", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!string.IsNullOrEmpty(pk) && kvp.Key.Equals(pk, StringComparison.OrdinalIgnoreCase))
                        continue;
                    copy[kvp.Key] = kvp.Value;
                }
                return copy;
            }).ToList();
        }

        private static string BuildCsv(
            List<Dictionary<string, string>>? displayRows,
            List<Dictionary<string, object?>>? objectRows,
            bool includeId,
            string? entity)
        {
            var pk = string.IsNullOrWhiteSpace(entity) ? null : $"{entity}id";
            var columns = new List<string>();
            var colSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddCol(string key)
            {
                if (!includeId && (key.Equals("_id", StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(pk) && key.Equals(pk, StringComparison.OrdinalIgnoreCase))))
                    return;
                if (colSet.Add(key))
                    columns.Add(key);
            }

            if (displayRows != null)
            {
                foreach (var r in displayRows)
                    foreach (var k in r.Keys)
                        AddCol(k);
            }
            else if (objectRows != null)
            {
                foreach (var r in objectRows)
                    foreach (var k in r.Keys)
                        AddCol(k);
            }

            var sb = new StringBuilder();
            sb.AppendLine(string.Join(",", columns.Select(EscapeCsv)));

            if (displayRows != null)
            {
                foreach (var r in displayRows)
                {
                    sb.AppendLine(string.Join(",", columns.Select(c =>
                        EscapeCsv(r.TryGetValue(c, out var v) ? v : ""))));
                }
            }
            else if (objectRows != null)
            {
                foreach (var r in objectRows)
                {
                    sb.AppendLine(string.Join(",", columns.Select(c =>
                        EscapeCsv(r.TryGetValue(c, out var v) ? FormatCsvObject(v) : ""))));
                }
            }

            return sb.ToString();
        }

        private static string FormatCsvObject(object? value) => value switch
        {
            null => "",
            string s => s,
            bool b => b ? "true" : "false",
            DateTime dt => dt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => JsonSerializer.Serialize(value)
        };

        private static string EscapeCsv(string? value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (value.IndexOfAny([',', '"', '\r', '\n']) >= 0)
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            return value;
        }

        private static string SanitizeFileStem(string name)
        {
            var chars = name.Trim().ToLowerInvariant()
                .Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_')
                .ToArray();
            var stem = new string(chars).Trim('_');
            return string.IsNullOrEmpty(stem) ? "query" : stem;
        }
    }
}
