#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate
{
    internal sealed class TemplateSourceManifest
    {
        [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; set; } = 1;
        [JsonPropertyName("environmentHost")] public string? EnvironmentHost { get; set; }
        [JsonPropertyName("scope")] public string? Scope { get; set; }
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("jobId")] public string? JobId { get; set; }
        [JsonPropertyName("mode")] public string? Mode { get; set; }
        [JsonPropertyName("sourceKind")] public string? SourceKind { get; set; }
        [JsonPropertyName("documentType")] public string? DocumentType { get; set; }
        [JsonPropertyName("entityName")] public string? EntityName { get; set; }
        [JsonPropertyName("languageCode")] public int? LanguageCode { get; set; }
        [JsonPropertyName("version")] public string? Version { get; set; }
        [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
        [JsonPropertyName("seedHash")] public string? SeedHash { get; set; }
        [JsonPropertyName("viewId")] public string? ViewId { get; set; }
        [JsonPropertyName("columns")] public string[]? Columns { get; set; }
        [JsonPropertyName("relationships")] public string[]? Relationships { get; set; }
    }

    internal sealed record PackageIssue(
        [property: JsonPropertyName("code")] string Code,
        [property: JsonPropertyName("message")] string Message,
        [property: JsonPropertyName("part")] string? Part = null);

    internal sealed record OriginCheckResult(
        string Status, // manifest_match | declared_match | unknown | mismatch
        string? ManifestPath,
        TemplateSourceManifest? Manifest,
        bool ContentChanged,
        List<PackageIssue> Warnings,
        List<PackageIssue> Errors);

    internal sealed class PackageValidationResult
    {
        public bool Safe { get; set; }
        public bool Valid { get; set; }
        public string BindingStatus { get; set; } = "unverified"; // blank | matched | unverified | broken
        public bool ReadyForUpload { get; set; }
        public long SizeBytes { get; set; }
        public string? Sha256 { get; set; }
        public string? MainPartPath { get; set; }
        public string? CrmNamespace { get; set; }
        public string? DetectedEntityName { get; set; }
        public int ContentControlCount { get; set; }
        public int DataBindingCount { get; set; }
        public int RepeatingSectionCount { get; set; }
        public int ExcelTableCount { get; set; }
        public int ExcelHiddenSheetCount { get; set; }
        public bool HasExcelHiddenMapping { get; set; }
        public bool HasExcelNativeTrackingColumns { get; set; }
        public bool HasExternalLinks { get; set; }
        public bool HasPivotCache { get; set; }
        public bool HasOleObjects { get; set; }
        public bool HasDataConnections { get; set; }
        public Dictionary<string, object> Checks { get; } = new(StringComparer.Ordinal);
        public List<PackageIssue> Warnings { get; } = [];
        public List<PackageIssue> Issues { get; } = [];
    }

    internal static class OfficePackageValidator
    {
        internal const long MaxCompressedBytes = 10L * 1024 * 1024;      // 10 MiB
        internal const long MaxUncompressedBytes = 100L * 1024 * 1024;   // 100 MiB
        internal const int MaxZipEntries = 2000;
        internal const long MaxXmlPartBytes = 16L * 1024 * 1024;         // 16 MiB
        internal const long MaxManifestBytes = 1L * 1024 * 1024;         // 1 MiB

        internal const string WordMainMime = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
        internal const string ExcelMainMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
        internal const string OfficeDocumentRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";
        internal const string CrmNamespacePrefix = "urn:microsoft-crm/document-template/";

        internal static readonly XmlReaderSettings SafeXmlSettings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = MaxXmlPartBytes
        };

        internal static (string? ResolvedPath, string? ErrorCode, string? ErrorMessage) ResolveSafeWorkspacePath(
            string inputPath,
            string workspaceRoot,
            bool mustExist = true)
        {
            if (string.IsNullOrWhiteSpace(inputPath))
                return (null, "invalid_path", "File path cannot be empty.");

            var trimmed = inputPath.Trim();
            if (trimmed.StartsWith("\\\\", StringComparison.Ordinal) ||
                trimmed.StartsWith("//", StringComparison.Ordinal) ||
                trimmed.Contains("://", StringComparison.Ordinal))
            {
                return (null, "unsafe_path", "UNC paths and URLs are not allowed.");
            }

            // Reject NTFS alternate data streams (e.g. file.docx:stream). Ignore drive letter colon at index 1.
            var colonIndex = trimmed.IndexOf(':', trimmed.Length >= 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':' ? 2 : 0);
            if (colonIndex >= 0)
                return (null, "unsafe_path", "Alternate data stream paths are not allowed.");

            var rootFull = Path.GetFullPath(workspaceRoot);
            var rootWithSep = rootFull.EndsWith(Path.DirectorySeparatorChar) || rootFull.EndsWith(Path.AltDirectorySeparatorChar)
                ? rootFull
                : rootFull + Path.DirectorySeparatorChar;

            string candidate;
            try
            {
                var normalized = trimmed.Replace('\\', Path.DirectorySeparatorChar);
                candidate = Path.IsPathRooted(normalized)
                    ? Path.GetFullPath(normalized)
                    : Path.GetFullPath(Path.Combine(rootFull, normalized));
            }
            catch (Exception)
            {
                return (null, "invalid_path", "Path contains invalid characters.");
            }

            if (!IsWithinRoot(candidate, rootFull, rootWithSep))
                return (null, "path_outside_workspace", "Path escapes the workspace root.");

            // Check reparse points/symlinks along existing path segments.
            var dirCheck = Directory.Exists(candidate) ? candidate : Path.GetDirectoryName(candidate);
            while (!string.IsNullOrEmpty(dirCheck) && IsWithinRoot(dirCheck, rootFull, rootWithSep))
            {
                if (Directory.Exists(dirCheck))
                {
                    var di = new DirectoryInfo(dirCheck);
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        var target = di.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                        if (target == null || !IsWithinRoot(Path.GetFullPath(target), rootFull, rootWithSep))
                            return (null, "unsafe_reparse_point", "Path traverses a symlink or junction pointing outside the workspace.");
                    }
                }
                if (string.Equals(dirCheck, rootFull, StringComparison.OrdinalIgnoreCase))
                    break;
                dirCheck = Path.GetDirectoryName(dirCheck);
            }

            if (File.Exists(candidate))
            {
                var fi = new FileInfo(candidate);
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    var target = fi.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                    if (target == null || !IsWithinRoot(Path.GetFullPath(target), rootFull, rootWithSep))
                        return (null, "unsafe_reparse_point", "File symlink points outside the workspace.");
                }
            }
            else if (mustExist)
            {
                return (null, "file_not_found", $"File not found: '{candidate}'.");
            }

            return (candidate, null, null);
        }

        private static bool IsWithinRoot(string fullPath, string rootFull, string rootWithSep) =>
            string.Equals(fullPath, rootFull, StringComparison.OrdinalIgnoreCase) ||
            fullPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);

        internal static (byte[]? Bytes, string? ErrorCode, string? ErrorMessage) ReadBoundedBytes(string resolvedPath, long maxBytes = MaxCompressedBytes)
        {
            try
            {
                using var fs = new FileStream(resolvedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (fs.Length == 0)
                    return (null, "empty_file", "File is empty (0 bytes).");
                if (fs.Length > maxBytes)
                    return (null, "file_too_large", $"File size ({fs.Length:N0} bytes) exceeds the {maxBytes:N0}-byte limit.");

                using var ms = new MemoryStream((int)fs.Length);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > maxBytes)
                        return (null, "file_too_large", $"File exceeds the {maxBytes:N0}-byte limit.");
                    ms.Write(buffer, 0, read);
                }
                return (ms.ToArray(), null, null);
            }
            catch (IOException ex)
            {
                return (null, "io_error", $"Unable to read file: {ex.Message}");
            }
        }

        internal static (byte[]? Bytes, string? ErrorCode, string? ErrorMessage) DecodeBoundedBase64(string? base64, long maxBytes = MaxCompressedBytes)
        {
            if (string.IsNullOrWhiteSpace(base64))
                return (null, "empty_content", "Template content is empty.");

            var trimmed = base64.Trim();
            var maxBase64Chars = 4L * ((maxBytes + 2) / 3);
            if (trimmed.Length > maxBase64Chars + 4)
                return (null, "content_too_large", $"Base64 content length exceeds the {maxBytes:N0}-byte decoded limit.");

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(trimmed);
            }
            catch (FormatException)
            {
                return (null, "invalid_base64", "Template content is not valid Base64.");
            }

            if (bytes.Length == 0)
                return (null, "empty_content", "Decoded template content is empty (0 bytes).");
            if (bytes.Length > maxBytes)
                return (null, "content_too_large", $"Decoded template size ({bytes.Length:N0} bytes) exceeds the {maxBytes:N0}-byte limit.");

            return (bytes, null, null);
        }

        internal static string ComputeSha256Hex(byte[] bytes)
        {
            var hash = SHA256.HashData(bytes);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        internal static PackageValidationResult ValidatePackage(
            byte[] bytes,
            DocumentTemplateType expectedType,
            string? fileNameForExtCheck = null,
            string? expectedEntityName = null,
            bool requireCrmBinding = true)
        {
            var result = new PackageValidationResult
            {
                SizeBytes = bytes.Length,
                Sha256 = ComputeSha256Hex(bytes)
            };

            if (bytes.Length == 0)
            {
                result.Issues.Add(new PackageIssue("empty_file", "Package is empty (0 bytes)."));
                return result;
            }
            if (bytes.Length > MaxCompressedBytes)
            {
                result.Issues.Add(new PackageIssue("file_too_large", $"Package exceeds {MaxCompressedBytes:N0} bytes."));
                return result;
            }

            if (!string.IsNullOrWhiteSpace(fileNameForExtCheck))
            {
                var expectedExt = DocumentTemplateRequest.GetExtension(expectedType);
                var actualExt = Path.GetExtension(fileNameForExtCheck);
                if (!string.Equals(actualExt, expectedExt, StringComparison.OrdinalIgnoreCase))
                {
                    result.Issues.Add(new PackageIssue("extension_mismatch", $"File extension '{actualExt}' does not match expected '{expectedExt}'."));
                    return result;
                }
            }

            // Reject OLE2 compound file (encrypted Office or legacy .doc/.xls).
            if (bytes.Length >= 8 && bytes[0] == 0xD0 && bytes[1] == 0xCF && bytes[2] == 0x11 && bytes[3] == 0xE0)
            {
                result.Issues.Add(new PackageIssue("encrypted_or_legacy_office", "File appears to be an encrypted or legacy binary Office document (OLE2), not Open XML."));
                return result;
            }

            // Require ZIP magic header PK\x03\x04.
            if (bytes.Length < 4 || bytes[0] != 0x50 || bytes[1] != 0x4B || bytes[2] != 0x03 || bytes[3] != 0x04)
            {
                result.Issues.Add(new PackageIssue("invalid_zip", "File is not a valid Open XML ZIP archive."));
                return result;
            }

            ZipArchive archive;
            try
            {
                archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read, leaveOpen: false);
            }
            catch (InvalidDataException)
            {
                result.Issues.Add(new PackageIssue("corrupt_zip", "ZIP archive is corrupted or unreadable."));
                return result;
            }

            using (archive)
            {
                if (archive.Entries.Count == 0)
                {
                    result.Issues.Add(new PackageIssue("empty_zip", "ZIP archive contains no entries."));
                    return result;
                }
                if (archive.Entries.Count > MaxZipEntries)
                {
                    result.Issues.Add(new PackageIssue("too_many_entries", $"ZIP archive contains {archive.Entries.Count} entries (limit {MaxZipEntries})."));
                    return result;
                }

                var entryMap = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                long totalUncompressed = 0;

                foreach (var entry in archive.Entries)
                {
                    var normName = entry.FullName.Replace('\\', '/');
                    if (normName.StartsWith('/') || normName.Contains("../", StringComparison.Ordinal) || normName == ".." || normName.Contains("/..", StringComparison.Ordinal))
                    {
                        result.Issues.Add(new PackageIssue("zip_path_traversal", "ZIP archive contains a path traversal entry.", normName));
                        return result;
                    }
                    if (string.IsNullOrEmpty(entry.Name) && normName.EndsWith('/'))
                        continue;

                    if (!entryMap.TryAdd(normName, entry))
                    {
                        result.Issues.Add(new PackageIssue("duplicate_zip_entry", $"Duplicate ZIP entry detected.", normName));
                        return result;
                    }

                    // Stream-verify uncompressed size without trusting header alone.
                    if (entry.Length > MaxUncompressedBytes)
                    {
                        result.Issues.Add(new PackageIssue("zip_bomb", "ZIP entry exceeds uncompressed size limit.", normName));
                        return result;
                    }

                    // Detect macros / VBA / executable parts.
                    var lower = normName.ToLowerInvariant();
                    if (lower.EndsWith(".bin", StringComparison.Ordinal) && lower.Contains("vbaproject", StringComparison.Ordinal) ||
                        lower.Contains("/vba", StringComparison.Ordinal) ||
                        lower.EndsWith(".vba", StringComparison.Ordinal))
                    {
                        result.Issues.Add(new PackageIssue("macro_not_allowed", "Macro/VBA content is not allowed in document templates.", normName));
                        return result;
                    }
                    if (lower.Contains("/embeddings/", StringComparison.Ordinal))
                        result.HasOleObjects = true;
                    if (lower.Contains("/externallinks/", StringComparison.Ordinal))
                        result.HasExternalLinks = true;
                    if (lower.Contains("/pivotcache/", StringComparison.Ordinal))
                        result.HasPivotCache = true;
                    if (lower.EndsWith("/connections.xml", StringComparison.Ordinal) || lower == "xl/connections.xml")
                        result.HasDataConnections = true;

                    var entryBudget = MaxUncompressedBytes - totalUncompressed;
                    var measured = MeasureEntrySize(entry, entryBudget);
                    if (measured < 0)
                    {
                        result.Issues.Add(new PackageIssue("zip_bomb", $"Total uncompressed size exceeds {MaxUncompressedBytes:N0} bytes.", normName));
                        return result;
                    }
                    totalUncompressed += measured;
                }

                result.Checks["entryCount"] = entryMap.Count;
                result.Checks["uncompressedBytes"] = totalUncompressed;

                // Parse [Content_Types].xml and _rels/.rels safely.
                if (!entryMap.TryGetValue("[Content_Types].xml", out var contentTypesEntry))
                {
                    result.Issues.Add(new PackageIssue("missing_content_types", "Missing [Content_Types].xml."));
                    return result;
                }
                if (!entryMap.TryGetValue("_rels/.rels", out var rootRelsEntry))
                {
                    result.Issues.Add(new PackageIssue("missing_root_rels", "Missing _rels/.rels."));
                    return result;
                }

                var (ctDoc, ctErr) = ReadXmlEntry(contentTypesEntry, "[Content_Types].xml");
                if (ctErr != null) { result.Issues.Add(ctErr); return result; }

                var (relsDoc, relsErr) = ReadXmlEntry(rootRelsEntry, "_rels/.rels");
                if (relsErr != null) { result.Issues.Add(relsErr); return result; }

                // Check for macro-enabled MIME types in [Content_Types].xml.
                foreach (var el in ctDoc!.Descendants())
                {
                    var ct = el.Attribute("ContentType")?.Value ?? "";
                    if (ct.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase) ||
                        ct.Contains("vbaProject", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Issues.Add(new PackageIssue("macro_mime_not_allowed", "Macro-enabled Open XML content types are not allowed.", "[Content_Types].xml"));
                        return result;
                    }
                }

                // Locate officeDocument main part from _rels/.rels.
                var mainRel = relsDoc!.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "Relationship" &&
                        string.Equals(e.Attribute("Type")?.Value, OfficeDocumentRelType, StringComparison.OrdinalIgnoreCase));
                if (mainRel == null)
                {
                    result.Issues.Add(new PackageIssue("missing_main_relationship", "Missing officeDocument relationship in _rels/.rels.", "_rels/.rels"));
                    return result;
                }
                if (string.Equals(mainRel.Attribute("TargetMode")?.Value, "External", StringComparison.OrdinalIgnoreCase))
                {
                    result.Issues.Add(new PackageIssue("external_main_part", "Main officeDocument relationship cannot be External.", "_rels/.rels"));
                    return result;
                }

                var mainTarget = NormalizeOpcTarget(mainRel.Attribute("Target")?.Value);
                if (string.IsNullOrEmpty(mainTarget) || !entryMap.TryGetValue(mainTarget, out var mainEntry))
                {
                    result.Issues.Add(new PackageIssue("missing_main_part", $"Main part '{mainTarget}' not found in archive.", mainTarget));
                    return result;
                }
                result.MainPartPath = mainTarget;

                var expectedMime = expectedType == DocumentTemplateType.Word ? WordMainMime : ExcelMainMime;
                var mainMime = ResolvePartContentType(ctDoc, mainTarget);
                if (!string.Equals(mainMime, expectedMime, StringComparison.OrdinalIgnoreCase))
                {
                    result.Issues.Add(new PackageIssue("wrong_main_content_type",
                        $"Main part content type '{mainMime ?? "(missing)"}' does not match expected '{expectedMime}'.", mainTarget));
                    return result;
                }

                // Parse main XML part to ensure well-formed XML without DTD/XXE.
                var (mainDoc, mainErr) = ReadXmlEntry(mainEntry, mainTarget);
                if (mainErr != null) { result.Issues.Add(mainErr); return result; }

                // Package is structurally safe.
                result.Safe = true;

                if (result.HasOleObjects)
                    result.Issues.Add(new PackageIssue("embedded_ole_blocked", "Embedded OLE objects are not allowed in templates."));
                if (result.HasDataConnections)
                    result.Warnings.Add(new PackageIssue("data_connections_present", "Workbook contains external data connections."));
                if (result.HasExternalLinks)
                    result.Warnings.Add(new PackageIssue("external_links_present", "Package contains external links."));
                if (result.HasPivotCache)
                    result.Warnings.Add(new PackageIssue("pivot_cache_present", "Workbook contains pivot cache data that may retain cached records."));

                if (expectedType == DocumentTemplateType.Word)
                    ValidateWordSpecific(entryMap, mainDoc!, mainTarget, expectedEntityName, requireCrmBinding, result);
                else
                    ValidateExcelSpecific(entryMap, mainDoc!, mainTarget, result);

                result.Valid = result.Issues.Count == 0;
                result.ReadyForUpload = result.Valid && result.BindingStatus == "matched";
                return result;
            }
        }

        private static void ValidateWordSpecific(
            Dictionary<string, ZipArchiveEntry> entryMap,
            XDocument mainDoc,
            string mainTarget,
            string? expectedEntityName,
            bool requireCrmBinding,
            PackageValidationResult result)
        {
            // Count content controls, dataBindings, repeatingSections across body + headers + footers.
            var docsToScan = new List<(string Part, XDocument Doc)> { (mainTarget, mainDoc) };
            foreach (var kvp in entryMap)
            {
                var lower = kvp.Key.ToLowerInvariant();
                if (lower.StartsWith("word/header", StringComparison.Ordinal) ||
                    lower.StartsWith("word/footer", StringComparison.Ordinal))
                {
                    if (lower.EndsWith(".xml", StringComparison.Ordinal))
                    {
                        var (hdoc, herr) = ReadXmlEntry(kvp.Value, kvp.Key);
                        if (herr != null) { result.Issues.Add(herr); return; }
                        docsToScan.Add((kvp.Key, hdoc!));
                    }
                }
            }

            var storeItemIdsUsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (_, doc) in docsToScan)
            {
                foreach (var el in doc.Descendants())
                {
                    if (el.Name.LocalName == "sdt")
                        result.ContentControlCount++;
                    else if (el.Name.LocalName == "dataBinding")
                    {
                        result.DataBindingCount++;
                        var sid = el.Attributes().FirstOrDefault(a => a.Name.LocalName == "storeItemID")?.Value;
                        if (!string.IsNullOrWhiteSpace(sid)) storeItemIdsUsed.Add(sid.Trim());
                    }
                    else if (el.Name.LocalName == "repeatingSection")
                        result.RepeatingSectionCount++;
                }
            }

            // Inspect customXml parts for urn:microsoft-crm/document-template/.
            var crmNamespaces = new List<(string Part, string Uri)>();
            var itemPropIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var kvp in entryMap)
            {
                var lower = kvp.Key.ToLowerInvariant();
                if (!lower.StartsWith("customxml/", StringComparison.Ordinal) || !lower.EndsWith(".xml", StringComparison.Ordinal))
                    continue;
                if (lower.Contains("/_rels/", StringComparison.Ordinal))
                    continue;

                var (xdoc, xerr) = ReadXmlEntry(kvp.Value, kvp.Key);
                if (xerr != null) { result.Issues.Add(xerr); return; }

                var root = xdoc!.Root;
                if (root == null) continue;

                var ns = root.Name.NamespaceName;
                if (ns.StartsWith(CrmNamespacePrefix, StringComparison.OrdinalIgnoreCase))
                    crmNamespaces.Add((kvp.Key, ns));

                if (root.Name.LocalName == "datastoreItem")
                {
                    var itemId = root.Attributes().FirstOrDefault(a => a.Name.LocalName == "itemID")?.Value;
                    if (!string.IsNullOrWhiteSpace(itemId))
                        itemPropIds.Add(itemId.Trim());
                    foreach (var sr in root.Descendants().Where(e => e.Name.LocalName == "schemaRef"))
                    {
                        var uri = sr.Attributes().FirstOrDefault(a => a.Name.LocalName == "uri")?.Value;
                        if (!string.IsNullOrWhiteSpace(uri) && uri.StartsWith(CrmNamespacePrefix, StringComparison.OrdinalIgnoreCase))
                            crmNamespaces.Add((kvp.Key, uri));
                    }
                }
            }

            var distinctUris = crmNamespaces.Select(x => x.Uri).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (distinctUris.Count > 0)
            {
                result.CrmNamespace = distinctUris[0];
                // Parse entity logical name segment from urn:microsoft-crm/document-template/{entity}/{otc}/
                var suffix = distinctUris[0][CrmNamespacePrefix.Length..].Trim('/');
                var parts = suffix.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 1)
                    result.DetectedEntityName = parts[0].ToLowerInvariant();
            }

            result.Checks["crmCustomXmlFound"] = distinctUris.Count > 0;
            result.Checks["contentControls"] = result.ContentControlCount;
            result.Checks["dataBindings"] = result.DataBindingCount;
            result.Checks["repeatingSections"] = result.RepeatingSectionCount;

            if (distinctUris.Count == 0)
            {
                result.BindingStatus = "broken";
                if (requireCrmBinding)
                    result.Issues.Add(new PackageIssue("missing_crm_mapping", "Word package has no Dataverse Custom XML part (urn:microsoft-crm/document-template/)."));
                else
                    result.Warnings.Add(new PackageIssue("missing_crm_mapping", "Plain Word document without Dataverse Custom XML mapping."));
                return;
            }

            if (!string.IsNullOrWhiteSpace(expectedEntityName) &&
                !string.IsNullOrWhiteSpace(result.DetectedEntityName) &&
                !string.Equals(expectedEntityName, result.DetectedEntityName, StringComparison.OrdinalIgnoreCase))
            {
                result.Warnings.Add(new PackageIssue("entity_unverified",
                    $"Custom XML namespace targets '{result.DetectedEntityName}', which differs from expected '{expectedEntityName}'."));
            }

            if (itemPropIds.Count > 0 && storeItemIdsUsed.Any(id => !itemPropIds.Contains(id)))
            {
                result.Warnings.Add(new PackageIssue("store_item_id_mismatch", "One or more dataBinding storeItemID values do not match any customXml itemProps ID."));
            }

            result.BindingStatus = result.DataBindingCount > 0 ? "matched" : "blank";
        }

        private static void ValidateExcelSpecific(
            Dictionary<string, ZipArchiveEntry> entryMap,
            XDocument workbookDoc,
            string mainTarget,
            PackageValidationResult result)
        {
            var sheets = workbookDoc.Descendants().Where(e => e.Name.LocalName == "sheet").ToList();
            if (sheets.Count == 0)
            {
                result.Issues.Add(new PackageIssue("missing_worksheets", "Excel workbook defines no worksheets.", mainTarget));
                result.BindingStatus = "broken";
                return;
            }

            foreach (var sheet in sheets)
            {
                var state = sheet.Attribute("state")?.Value;
                if (string.Equals(state, "hidden", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(state, "veryHidden", StringComparison.OrdinalIgnoreCase))
                {
                    result.ExcelHiddenSheetCount++;
                }
            }

            foreach (var kvp in entryMap)
            {
                var lower = kvp.Key.ToLowerInvariant();
                if (lower.StartsWith("xl/tables/", StringComparison.Ordinal) && lower.EndsWith(".xml", StringComparison.Ordinal))
                {
                    var (tdoc, terr) = ReadXmlEntry(kvp.Value, kvp.Key);
                    if (terr != null) { result.Issues.Add(terr); return; }
                    result.ExcelTableCount++;
                    if (tdoc != null && tdoc.Descendants()
                        .Where(e => e.Name.LocalName == "tableColumn")
                        .Any(tc => (tc.Attribute("name")?.Value ?? "").StartsWith("(Do Not Modify)", StringComparison.OrdinalIgnoreCase)))
                    {
                        result.HasExcelNativeTrackingColumns = true;
                    }
                }
            }

            // Check hidden sheets for Dataverse mapping signature (&logicalname=Display%20Name).
            result.HasExcelHiddenMapping = DetectExcelHiddenMapping(entryMap, workbookDoc);

            result.Checks["sheetCount"] = sheets.Count;
            result.Checks["tableCount"] = result.ExcelTableCount;
            result.Checks["hiddenSheetCount"] = result.ExcelHiddenSheetCount;
            result.Checks["hiddenMappingDetected"] = result.HasExcelHiddenMapping;
            result.Checks["hasNativeDoNotModifyColumns"] = result.HasExcelNativeTrackingColumns;

            if (result.ExcelTableCount > 0 && result.HasExcelHiddenMapping && result.HasExcelNativeTrackingColumns)
                result.BindingStatus = "matched";
            else if (result.ExcelTableCount > 0 && result.HasExcelHiddenMapping)
            {
                result.BindingStatus = "unverified";
                result.Warnings.Add(new PackageIssue("non_native_excel_table",
                    "Excel table lacks Dataverse native '(Do Not Modify)' tracking columns (likely an X2 metadata-only workbook); Dataverse documenttemplate create will reject it with error -2147087952 ('The original data table has been deleted or renamed')."));
            }
            else if (result.ExcelTableCount > 0)
            {
                result.BindingStatus = "unverified";
                result.Warnings.Add(new PackageIssue("binding_unverified", "Workbook has an Excel Table but no verified Dataverse hidden mapping signature."));
            }
            else
            {
                result.BindingStatus = "unverified";
                result.Warnings.Add(new PackageIssue("binding_unverified", "Workbook has no Excel Table or Dataverse mapping signature."));
            }
        }

        internal static bool DetectExcelHiddenMapping(Dictionary<string, ZipArchiveEntry> entryMap, XDocument workbookDoc)
        {
            var relsPath = "xl/_rels/workbook.xml.rels";
            if (!entryMap.TryGetValue(relsPath, out var relsEntry)) return false;
            var (relsDoc, err) = ReadXmlEntry(relsEntry, relsPath);
            if (err != null || relsDoc == null) return false;

            var relMap = relsDoc.Descendants()
                .Where(e => e.Name.LocalName == "Relationship")
                .ToDictionary(
                    e => e.Attribute("Id")?.Value ?? "",
                    e => NormalizeOpcTarget(e.Attribute("Target")?.Value, "xl/"),
                    StringComparer.Ordinal);

            var sharedStrings = LoadSharedStrings(entryMap);

            foreach (var sheet in workbookDoc.Descendants().Where(e => e.Name.LocalName == "sheet"))
            {
                var state = sheet.Attribute("state")?.Value;
                if (!string.Equals(state, "veryHidden", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(state, "hidden", StringComparison.OrdinalIgnoreCase))
                    continue;

                var rid = sheet.Attributes().FirstOrDefault(a => a.Name.LocalName == "id")?.Value;
                if (rid == null || !relMap.TryGetValue(rid, out var target) || !entryMap.TryGetValue(target, out var sheetEntry))
                    continue;

                var (sdoc, serr) = ReadXmlEntry(sheetEntry, target);
                if (serr != null || sdoc == null) continue;

                var a1 = ReadCellText(sdoc, "A1", sharedStrings);
                if (!string.IsNullOrEmpty(a1) && a1.Contains('=') && (a1.StartsWith('&') || a1.Contains('&')))
                    return true;
            }
            return false;
        }

        internal static List<string> LoadSharedStrings(Dictionary<string, ZipArchiveEntry> entryMap)
        {
            var list = new List<string>();
            if (!entryMap.TryGetValue("xl/sharedStrings.xml", out var ssEntry)) return list;
            var (doc, err) = ReadXmlEntry(ssEntry, "xl/sharedStrings.xml");
            if (err != null || doc == null) return list;

            foreach (var si in doc.Descendants().Where(e => e.Name.LocalName == "si"))
            {
                var sb = new StringBuilder();
                foreach (var t in si.Descendants().Where(e => e.Name.LocalName == "t"))
                    sb.Append(t.Value);
                list.Add(sb.ToString());
            }
            return list;
        }

        internal static string? ReadCellText(XDocument sheetDoc, string cellRef, List<string> sharedStrings)
        {
            var cell = sheetDoc.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "c" && string.Equals(e.Attribute("r")?.Value, cellRef, StringComparison.OrdinalIgnoreCase));
            if (cell == null) return null;

            var type = cell.Attribute("t")?.Value;
            if (string.Equals(type, "s", StringComparison.OrdinalIgnoreCase))
            {
                var idxStr = cell.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
                if (int.TryParse(idxStr, out var idx) && idx >= 0 && idx < sharedStrings.Count)
                    return sharedStrings[idx];
                return null;
            }
            if (string.Equals(type, "inlineStr", StringComparison.OrdinalIgnoreCase))
            {
                var sb = new StringBuilder();
                foreach (var t in cell.Descendants().Where(e => e.Name.LocalName == "t"))
                    sb.Append(t.Value);
                return sb.ToString();
            }
            return cell.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
        }

        internal static OriginCheckResult ResolveOrigin(
            string resolvedFilePath,
            string workspaceRoot,
            string? explicitSourcePath,
            string? declaredSourceHost,
            string? currentEnvironmentHost,
            DocumentTemplateScopeDescriptor scope,
            DocumentTemplateType? expectedType,
            string? expectedEntityName,
            string currentFileSha256)
        {
            var warnings = new List<PackageIssue>();
            var errors = new List<PackageIssue>();
            var normalizedCurrentHost = McpUndoPipeline.NormalizeHost(currentEnvironmentHost);
            var normalizedDeclaredHost = McpUndoPipeline.NormalizeHost(declaredSourceHost);

            // Check companion manifest alongside file.
            var dir = Path.GetDirectoryName(resolvedFilePath) ?? "";
            var stem = Path.GetFileNameWithoutExtension(resolvedFilePath);
            var companionPath = Path.Combine(dir, stem + ".source.json");
            string? resolvedExplicitPath = null;

            if (!string.IsNullOrWhiteSpace(explicitSourcePath))
            {
                var (p, code, msg) = ResolveSafeWorkspacePath(explicitSourcePath, workspaceRoot, mustExist: true);
                if (code != null)
                {
                    errors.Add(new PackageIssue(code, msg!));
                    return new OriginCheckResult("mismatch", null, null, false, warnings, errors);
                }
                resolvedExplicitPath = p;
            }

            TemplateSourceManifest? companionManifest = null;
            if (File.Exists(companionPath))
            {
                var (m, merr) = TryLoadManifest(companionPath);
                if (merr != null) warnings.Add(merr);
                else companionManifest = m;
            }

            TemplateSourceManifest? explicitManifest = null;
            if (resolvedExplicitPath != null)
            {
                var (m, merr) = TryLoadManifest(resolvedExplicitPath);
                if (merr != null)
                {
                    errors.Add(merr);
                    return new OriginCheckResult("mismatch", resolvedExplicitPath, null, false, warnings, errors);
                }
                explicitManifest = m;
            }

            // If both exist and point to different files, they must agree on host/scope/type.
            if (companionManifest != null && explicitManifest != null &&
                !string.Equals(companionPath, resolvedExplicitPath, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(McpUndoPipeline.NormalizeHost(companionManifest.EnvironmentHost),
                        McpUndoPipeline.NormalizeHost(explicitManifest.EnvironmentHost), StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(companionManifest.Scope, explicitManifest.Scope, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new PackageIssue("manifest_conflict", "Companion .source.json and explicit source_path disagree on host or scope."));
                    return new OriginCheckResult("mismatch", resolvedExplicitPath, explicitManifest, false, warnings, errors);
                }
            }

            var manifest = explicitManifest ?? companionManifest;
            var manifestPath = explicitManifest != null ? resolvedExplicitPath : (companionManifest != null ? companionPath : null);
            var contentChanged = manifest != null && !string.IsNullOrWhiteSpace(manifest.Sha256) &&
                !string.Equals(manifest.Sha256, currentFileSha256, StringComparison.OrdinalIgnoreCase);

            if (manifest != null)
            {
                var manifestHost = McpUndoPipeline.NormalizeHost(manifest.EnvironmentHost);
                if (normalizedDeclaredHost != null && manifestHost != null &&
                    !string.Equals(normalizedDeclaredHost, manifestHost, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new PackageIssue("source_host_conflict",
                        $"Declared source_host '{normalizedDeclaredHost}' does not match manifest host '{manifestHost}'."));
                    return new OriginCheckResult("mismatch", manifestPath, manifest, contentChanged, warnings, errors);
                }

                if (!string.IsNullOrWhiteSpace(manifest.Scope) &&
                    !string.Equals(manifest.Scope, scope.ScopeName, StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add(new PackageIssue("manifest_scope_differs",
                        $"Manifest scope is '{manifest.Scope}', target scope is '{scope.ScopeName}'."));
                }

                if (expectedType.HasValue && !string.IsNullOrWhiteSpace(manifest.DocumentType) &&
                    !string.Equals(manifest.DocumentType, DocumentTemplateRequest.GetTypeName(expectedType.Value), StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new PackageIssue("manifest_type_mismatch",
                        $"Manifest documentType '{manifest.DocumentType}' does not match '{DocumentTemplateRequest.GetTypeName(expectedType.Value)}'."));
                    return new OriginCheckResult("mismatch", manifestPath, manifest, contentChanged, warnings, errors);
                }

                if (!string.IsNullOrWhiteSpace(expectedEntityName) && !string.IsNullOrWhiteSpace(manifest.EntityName) &&
                    !string.Equals(manifest.EntityName, expectedEntityName, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new PackageIssue("manifest_entity_mismatch",
                        $"Manifest entityName '{manifest.EntityName}' does not match '{expectedEntityName}'."));
                    return new OriginCheckResult("mismatch", manifestPath, manifest, contentChanged, warnings, errors);
                }

                if (manifestHost != null && normalizedCurrentHost != null)
                {
                    if (!string.Equals(manifestHost, normalizedCurrentHost, StringComparison.OrdinalIgnoreCase))
                    {
                        errors.Add(new PackageIssue("cross_environment_origin",
                            $"Template origin host '{manifestHost}' does not match active environment '{normalizedCurrentHost}'."));
                        return new OriginCheckResult("mismatch", manifestPath, manifest, contentChanged, warnings, errors);
                    }
                    return new OriginCheckResult("manifest_match", manifestPath, manifest, contentChanged, warnings, errors);
                }
            }

            if (normalizedDeclaredHost != null)
            {
                if (normalizedCurrentHost != null &&
                    !string.Equals(normalizedDeclaredHost, normalizedCurrentHost, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new PackageIssue("cross_environment_origin",
                        $"Declared source_host '{normalizedDeclaredHost}' does not match active environment '{normalizedCurrentHost}'."));
                    return new OriginCheckResult("mismatch", manifestPath, manifest, contentChanged, warnings, errors);
                }
                return new OriginCheckResult("declared_match", manifestPath, manifest, contentChanged, warnings, errors);
            }

            warnings.Add(new PackageIssue("origin_unknown",
                "No .source.json manifest or source_host was supplied; origin could not be verified against the active environment."));
            return new OriginCheckResult("unknown", manifestPath, manifest, contentChanged, warnings, errors);
        }

        private static (TemplateSourceManifest? Manifest, PackageIssue? Error) TryLoadManifest(string path)
        {
            var (bytes, code, msg) = ReadBoundedBytes(path, MaxManifestBytes);
            if (code != null) return (null, new PackageIssue(code, msg!, path));
            try
            {
                var manifest = JsonSerializer.Deserialize<TemplateSourceManifest>(bytes!, McpUndoPipeline.EnvelopeJsonOptions);
                if (manifest == null || manifest.SchemaVersion != 1)
                    return (null, new PackageIssue("invalid_manifest", "Source manifest must have schemaVersion=1.", path));
                return (manifest, null);
            }
            catch (JsonException ex)
            {
                return (null, new PackageIssue("invalid_manifest_json", $"Invalid source manifest JSON: {ex.Message}", path));
            }
        }

        internal static (XDocument? Doc, PackageIssue? Error) ReadXmlEntry(ZipArchiveEntry entry, string partName)
        {
            try
            {
                using var stream = entry.Open();
                using var limited = new LimitedReadStream(stream, MaxXmlPartBytes);
                using var reader = XmlReader.Create(limited, SafeXmlSettings);
                var doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
                return (doc, null);
            }
            catch (XmlException ex)
            {
                var code = ex.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase) ? "xml_dtd_prohibited" : "invalid_xml";
                return (null, new PackageIssue(code, $"XML error in '{partName}': {ex.Message}", partName));
            }
            catch (InvalidOperationException ex)
            {
                return (null, new PackageIssue("xml_part_too_large", ex.Message, partName));
            }
        }

        private static long MeasureEntrySize(ZipArchiveEntry entry, long maxRemaining)
        {
            using var stream = entry.Open();
            var buf = new byte[16384];
            long total = 0;
            int n;
            while ((n = stream.Read(buf, 0, buf.Length)) > 0)
            {
                total += n;
                if (total > maxRemaining)
                    return -1;
            }
            return total;
        }

        internal static string NormalizeOpcTarget(string? target, string baseFolder = "")
        {
            if (string.IsNullOrWhiteSpace(target)) return "";
            var cleaned = target.Trim().Replace('\\', '/');
            if (cleaned.StartsWith('/'))
                return cleaned.TrimStart('/');
            if (string.IsNullOrEmpty(baseFolder))
                return cleaned;
            var combined = baseFolder.TrimEnd('/') + "/" + cleaned;
            // Collapse any simple relative segments.
            var stack = new Stack<string>();
            foreach (var seg in combined.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (seg == ".") continue;
                if (seg == ".." && stack.Count > 0) stack.Pop();
                else stack.Push(seg);
            }
            return string.Join("/", stack.Reverse());
        }

        private static string? ResolvePartContentType(XDocument contentTypesDoc, string partPath)
        {
            var normalizedPart = "/" + partPath.TrimStart('/');
            foreach (var ov in contentTypesDoc.Descendants().Where(e => e.Name.LocalName == "Override"))
            {
                if (string.Equals(ov.Attribute("PartName")?.Value, normalizedPart, StringComparison.OrdinalIgnoreCase))
                    return ov.Attribute("ContentType")?.Value;
            }

            var ext = Path.GetExtension(partPath).TrimStart('.');
            foreach (var def in contentTypesDoc.Descendants().Where(e => e.Name.LocalName == "Default"))
            {
                if (string.Equals(def.Attribute("Extension")?.Value, ext, StringComparison.OrdinalIgnoreCase))
                    return def.Attribute("ContentType")?.Value;
            }
            return null;
        }

        private sealed class LimitedReadStream(Stream inner, long maxBytes) : Stream
        {
            private long _read;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => _read; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count)
            {
                var n = inner.Read(buffer, offset, count);
                _read += n;
                if (_read > maxBytes)
                    throw new InvalidOperationException($"XML part exceeds maximum allowed size of {maxBytes:N0} bytes.");
                return n;
            }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
