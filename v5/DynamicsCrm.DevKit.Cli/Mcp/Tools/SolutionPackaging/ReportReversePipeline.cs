#nullable enable
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging
{
    internal sealed record ReportManifestEntry(
        Guid ReportId,
        string Name,
        string FileName,
        string? Description,
        int LanguageCode,
        Guid? ParentReportId,
        string? ParentReportName,
        IReadOnlyList<int> Categories,
        IReadOnlyList<string> RelatedEntities,
        IReadOnlyList<int> Visibility,
        string Sha256,
        int BodyLength);

    internal sealed record ReportReverseResult(
        string SolutionName,
        string PublisherPrefix,
        string Mode,
        string ManifestPath,
        string PlanMarkdownPath,
        string? ExtractedDirectory,
        int TotalCount,
        IReadOnlyList<ReportManifestEntry> Items);

    /// <summary>
    /// Extracts Dataverse SSRS Reports (solutioncomponent type=31) for Solution REA,
    /// including reportcategory, reportentity, reportvisibility, and parentreportid metadata,
    /// and emits report-manifest.json + REA-REPORT-PLAN.md.
    /// </summary>
    internal static class ReportReversePipeline
    {
        public const int ReportComponentType = 31;

        public static ReportReverseResult Run(
            IOrganizationService orgService,
            Guid solutionId,
            string solutionName,
            string? publisherPrefix,
            string checkpointDir,
            string workspaceRoot,
            string? projectDir,
            string mode,
            string? targetEnv = null,
            string? targetSolutionName = null)
        {
            ArgumentNullException.ThrowIfNull(orgService);
            if (solutionId == Guid.Empty)
                throw new ArgumentException("solutionId cannot be empty.", nameof(solutionId));
            if (string.IsNullOrWhiteSpace(checkpointDir))
                throw new ArgumentException("checkpointDir is required.", nameof(checkpointDir));

            var normalizedMode = (mode ?? "extract").Trim().ToLowerInvariant();
            if (normalizedMode is not ("plan" or "extract"))
                throw new ArgumentException($"Invalid mode '{mode}'. Use 'plan' or 'extract'.", nameof(mode));

            var reportIds = LoadSolutionComponentIds(orgService, solutionId, ReportComponentType);
            var reportEntities = RetrieveReportsByIds(orgService, reportIds);
            var categoriesByReport = LoadCategoriesByReport(orgService, reportIds);
            var entitiesByReport = LoadRelatedEntitiesByReport(orgService, reportIds);
            var visibilityByReport = LoadVisibilityByReport(orgService, reportIds);

            var effectivePrefix = string.IsNullOrWhiteSpace(publisherPrefix) ? "new" : publisherPrefix.Trim().TrimEnd('_');
            var stageDir = Path.Combine(Path.GetFullPath(checkpointDir), "10-reports");
            Directory.CreateDirectory(stageDir);

            string? extractRoot = null;
            if (normalizedMode == "extract")
            {
                extractRoot = !string.IsNullOrWhiteSpace(projectDir)
                    ? Path.GetFullPath(projectDir)
                    : Path.Combine(stageDir, "files");
                Directory.CreateDirectory(extractRoot);
            }

            var items = new List<ReportManifestEntry>(reportEntities.Count);
            var usedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var row in reportEntities.OrderBy(r => r.GetAttributeValue<string>("name") ?? "", StringComparer.OrdinalIgnoreCase))
            {
                var name = row.GetAttributeValue<string>("name")?.Trim() ?? row.Id.ToString("D");
                var rawFileName = row.GetAttributeValue<string>("filename")?.Trim();
                var safeFileName = EnsureUniqueRdlFileName(SanitizeRdlFileName(rawFileName, name), usedFileNames);
                var description = row.GetAttributeValue<string>("description");
                var languageCode = row.GetAttributeValue<int?>("languagecode") ?? 1033;
                var bodyText = row.GetAttributeValue<string>("bodytext") ?? "";
                var parentRef = row.GetAttributeValue<EntityReference>("parentreportid");

                var bodyBytes = Encoding.UTF8.GetBytes(bodyText);
                var sha256 = Convert.ToHexString(SHA256.HashData(bodyBytes)).ToLowerInvariant();

                if (extractRoot != null)
                {
                    var destPath = ResolveSafeChildPath(extractRoot, safeFileName);
                    File.WriteAllText(destPath, bodyText, new UTF8Encoding(false));
                }

                var cats = categoriesByReport.TryGetValue(row.Id, out var cList) ? cList : [];
                var rels = entitiesByReport.TryGetValue(row.Id, out var eList) ? eList : [];
                var vis = visibilityByReport.TryGetValue(row.Id, out var vList) ? vList : [];

                items.Add(new ReportManifestEntry(
                    ReportId: row.Id,
                    Name: name,
                    FileName: safeFileName,
                    Description: description,
                    LanguageCode: languageCode,
                    ParentReportId: parentRef?.Id,
                    ParentReportName: parentRef?.Name,
                    Categories: cats,
                    RelatedEntities: rels,
                    Visibility: vis,
                    Sha256: sha256,
                    BodyLength: bodyText.Length));
            }

            var manifestPath = Path.Combine(stageDir, "report-manifest.json");
            var jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            };
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(new
            {
                solutionName,
                publisherPrefix = effectivePrefix,
                mode = normalizedMode,
                totalCount = items.Count,
                items
            }, jsonOptions), new UTF8Encoding(false));

            var planPath = Path.Combine(stageDir, "REA-REPORT-PLAN.md");
            var md = BuildPlanMarkdown(
                solutionName,
                effectivePrefix,
                workspaceRoot,
                checkpointDir,
                projectDir,
                targetEnv,
                targetSolutionName,
                items);
            File.WriteAllText(planPath, md, new UTF8Encoding(false));

            return new ReportReverseResult(
                SolutionName: solutionName,
                PublisherPrefix: effectivePrefix,
                Mode: normalizedMode,
                ManifestPath: manifestPath,
                PlanMarkdownPath: planPath,
                ExtractedDirectory: extractRoot,
                TotalCount: items.Count,
                Items: items);
        }

        internal static string SanitizeRdlFileName(string? rawFileName, string fallbackName)
        {
            var candidate = string.IsNullOrWhiteSpace(rawFileName) ? fallbackName : rawFileName.Trim();
            if (candidate.Contains('/') || candidate.Contains('\\') || candidate.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(candidate))
                throw new InvalidOperationException($"Unsafe report filename '{candidate}'.");

            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(candidate.Length);
            foreach (var ch in candidate)
                sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
            var cleaned = sb.ToString().Trim();
            if (string.IsNullOrWhiteSpace(cleaned))
                cleaned = "Report";
            if (!cleaned.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase))
                cleaned += ".rdl";
            return cleaned;
        }

        private static string EnsureUniqueRdlFileName(string fileName, HashSet<string> used)
        {
            if (used.Add(fileName))
                return fileName;
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var ext = Path.GetExtension(fileName);
            var n = 2;
            while (true)
            {
                var candidate = $"{stem}_{n}{ext}";
                if (used.Add(candidate))
                    return candidate;
                n++;
            }
        }

        private static string ResolveSafeChildPath(string canonicalRoot, string fileName)
        {
            var root = Path.GetFullPath(canonicalRoot);
            var combined = Path.GetFullPath(Path.Combine(root, fileName));
            var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            if (!combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Report target path '{combined}' escapes root '{root}'.");
            return combined;
        }

        private static string BuildPlanMarkdown(
            string solutionName,
            string publisherPrefix,
            string workspaceRoot,
            string checkpointDir,
            string? projectDir,
            string? targetEnv,
            string? targetSolutionName,
            IReadOnlyList<ReportManifestEntry> items)
        {
            var effectiveTargetEnv = string.IsNullOrWhiteSpace(targetEnv) ? "<target_env>" : targetEnv.Trim();
            var effectiveTargetSol = string.IsNullOrWhiteSpace(targetSolutionName) ? "<target_solution_name>" : targetSolutionName.Trim();
            var prefixTitle = ToProjectPrefix(publisherPrefix, solutionName);
            var projectName = $"{prefixTitle}.Report";
            var devkitWorkspace = Path.Combine(workspaceRoot, solutionName).Replace('\\', '/');
            var effectiveProjectDir = string.IsNullOrWhiteSpace(projectDir)
                ? $"{devkitWorkspace}/{projectName}"
                : Path.GetFullPath(projectDir).Replace('\\', '/');
            var checkpointNormalized = Path.GetFullPath(checkpointDir).Replace('\\', '/');

            var sb = new StringBuilder();
            sb.AppendLine($"# SSRS Report Reverse Plan — `{solutionName}`");
            sb.AppendLine();
            sb.AppendLine($"- **Publisher Prefix:** `{publisherPrefix}`");
            sb.AppendLine($"- **Total Reports:** {items.Count}");
            sb.AppendLine($"- **DevKit Source Workspace:** `{devkitWorkspace}`");
            sb.AppendLine();

            if (items.Count > 0)
            {
                sb.AppendLine("## Report Inventory");
                sb.AppendLine("| Name | File | LCID | Categories | Related Entities | Visibility | Parent Report |");
                sb.AppendLine("|---|---|---:|---|---|---|---|");
                foreach (var r in items)
                {
                    var cats = r.Categories.Count > 0 ? string.Join(", ", r.Categories) : "—";
                    var rels = r.RelatedEntities.Count > 0 ? string.Join(", ", r.RelatedEntities) : "—";
                    var vis = r.Visibility.Count > 0 ? string.Join(", ", r.Visibility) : "—";
                    var parent = !string.IsNullOrWhiteSpace(r.ParentReportName)
                        ? r.ParentReportName
                        : (r.ParentReportId.HasValue ? r.ParentReportId.Value.ToString("D") : "—");
                    sb.AppendLine($"| `{r.Name}` | `{r.FileName}` | {r.LanguageCode} | {cats} | {rels} | {vis} | {parent} |");
                }
                sb.AppendLine();
            }

            sb.AppendLine("## Workflow");
            sb.AppendLine($"1. Scaffold the DevKit Report project in `{devkitWorkspace}/`:");
            sb.AppendLine($"   - `devkit new-project --type Report --name \"{projectName}\" --solution \"{devkitWorkspace}/{solutionName}.slnx\" --out \"{devkitWorkspace}\"`");
            sb.AppendLine($"2. Copy extracted `.rdl` files into `{effectiveProjectDir}` and scan/remap any hardcoded GUIDs:");
            sb.AppendLine($"   - `manage_admin(resource='solution', action='rea_scan_guids', payload={{\"directory\":\"{effectiveProjectDir}\",\"id_map_path\":\"{checkpointNormalized}/id-map.json\",\"rewrite\":false|true}})`");
            sb.AppendLine($"3. Upload each report into `{effectiveTargetSol}` on `{effectiveTargetEnv}`:");
            if (items.Count == 0)
            {
                sb.AppendLine("   - (No SSRS reports found in source solution.)");
            }
            else
            {
                foreach (var r in items)
                {
                    sb.AppendLine($"   - `devkit report --type upload --create --file \"{r.FileName}\" --report \"{r.Name}\" --language {r.LanguageCode} --solution \"{effectiveTargetSol}\"`");
                }
            }
            sb.AppendLine($"4. Restore metadata (`description`, `categories`, `related_entities`, `visibility`, `parent_report`) on `{effectiveTargetEnv}`:");
            if (items.Count == 0)
            {
                sb.AppendLine("   - (No metadata updates required.)");
            }
            else
            {
                foreach (var r in items)
                {
                    var payloadParts = new List<string>();
                    if (!string.IsNullOrWhiteSpace(r.Description))
                        payloadParts.Add($"\"description\":{JsonSerializer.Serialize(r.Description)}");
                    if (r.Categories.Count > 0)
                        payloadParts.Add($"\"category_codes\":{JsonSerializer.Serialize(r.Categories.Select(c => c.ToString()).ToArray())}");
                    if (r.RelatedEntities.Count > 0)
                        payloadParts.Add($"\"related_entities\":{JsonSerializer.Serialize(r.RelatedEntities)}");
                    if (r.Visibility.Count > 0)
                        payloadParts.Add($"\"visibility\":{JsonSerializer.Serialize(r.Visibility.Select(v => v.ToString()).ToArray())}");
                    if (!string.IsNullOrWhiteSpace(r.ParentReportName))
                        payloadParts.Add($"\"parent_report\":{JsonSerializer.Serialize(r.ParentReportName)}");
                    else if (r.ParentReportId.HasValue)
                        payloadParts.Add($"\"parent_report\":{JsonSerializer.Serialize(r.ParentReportId.Value.ToString("D"))}");

                    var payloadJson = "{" + string.Join(",", payloadParts) + "}";
                    sb.AppendLine($"   - `manage_assets(resource='report', action='update', env='{effectiveTargetEnv}', solution_name='{effectiveTargetSol}', target='{r.Name}', payload={payloadJson})`");
                }
            }

            return sb.ToString();
        }

        private static string ToProjectPrefix(string publisherPrefix, string fallback)
        {
            var raw = string.IsNullOrWhiteSpace(publisherPrefix) ? fallback : publisherPrefix;
            var cleaned = new string(raw.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray()).Trim('_');
            if (string.IsNullOrWhiteSpace(cleaned))
                return "DevKit";
            return char.ToUpperInvariant(cleaned[0]) + cleaned[1..];
        }

        private static List<Guid> LoadSolutionComponentIds(IOrganizationService orgService, Guid solutionId, int componentType)
        {
            var query = new QueryExpression("solutioncomponent")
            {
                NoLock = true,
                ColumnSet = new ColumnSet("objectid"),
                PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 },
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("solutionid", ConditionOperator.Equal, solutionId),
                        new ConditionExpression("componenttype", ConditionOperator.Equal, componentType)
                    }
                }
            };

            var ids = new List<Guid>();
            var seen = new HashSet<Guid>();
            while (true)
            {
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities != null)
                {
                    foreach (var row in page.Entities)
                    {
                        var id = row.GetAttributeValue<Guid>("objectid");
                        if (id != Guid.Empty && seen.Add(id))
                            ids.Add(id);
                    }
                }
                if (page == null || !page.MoreRecords)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
            return ids;
        }

        private static List<Entity> RetrieveReportsByIds(IOrganizationService orgService, List<Guid> ids)
        {
            var results = new List<Entity>();
            if (ids.Count == 0)
                return results;

            var seen = new HashSet<Guid>();
            const int batchSize = 500;
            for (var i = 0; i < ids.Count; i += batchSize)
            {
                var batch = ids.Skip(i).Take(batchSize).Cast<object>().ToArray();
                var query = new QueryExpression("report")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("reportid", "name", "filename", "description", "languagecode", "bodytext", "parentreportid", "reporttypecode"),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 },
                    Criteria = new FilterExpression
                    {
                        Conditions = { new ConditionExpression("reportid", ConditionOperator.In, batch) }
                    }
                };
                while (true)
                {
                    var page = orgService.RetrieveMultiple(query);
                    if (page?.Entities != null)
                    {
                        foreach (var row in page.Entities)
                        {
                            if (row.Id == Guid.Empty || seen.Add(row.Id))
                                results.Add(row);
                        }
                    }
                    if (page == null || !page.MoreRecords)
                        break;
                    query.PageInfo.PageNumber++;
                    query.PageInfo.PagingCookie = page.PagingCookie;
                }
            }
            return results;
        }

        private static Dictionary<Guid, List<int>> LoadCategoriesByReport(IOrganizationService orgService, List<Guid> reportIds)
        {
            var map = new Dictionary<Guid, List<int>>();
            if (reportIds.Count == 0) return map;
            try
            {
                var query = new QueryExpression("reportcategory")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("reportid", "categorycode"),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 },
                    Criteria = new FilterExpression
                    {
                        Conditions = { new ConditionExpression("reportid", ConditionOperator.In, reportIds.Cast<object>().ToArray()) }
                    }
                };
                while (true)
                {
                    var page = orgService.RetrieveMultiple(query);
                    if (page?.Entities != null)
                    {
                        foreach (var row in page.Entities)
                        {
                            var rid = row.GetAttributeValue<EntityReference>("reportid")?.Id ?? Guid.Empty;
                            var code = row.GetAttributeValue<OptionSetValue>("categorycode")?.Value;
                            if (rid == Guid.Empty || !code.HasValue) continue;
                            if (!map.TryGetValue(rid, out var list))
                            {
                                list = [];
                                map[rid] = list;
                            }
                            if (!list.Contains(code.Value))
                                list.Add(code.Value);
                        }
                    }
                    if (page == null || !page.MoreRecords) break;
                    query.PageInfo.PageNumber++;
                    query.PageInfo.PagingCookie = page.PagingCookie;
                }
            }
            catch
            {
                // Degrade gracefully when reportcategory is unavailable.
            }
            return map;
        }

        private static Dictionary<Guid, List<string>> LoadRelatedEntitiesByReport(IOrganizationService orgService, List<Guid> reportIds)
        {
            var map = new Dictionary<Guid, List<string>>();
            if (reportIds.Count == 0) return map;
            try
            {
                var query = new QueryExpression("reportentity")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("reportid", "objecttypecode"),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 },
                    Criteria = new FilterExpression
                    {
                        Conditions = { new ConditionExpression("reportid", ConditionOperator.In, reportIds.Cast<object>().ToArray()) }
                    }
                };
                while (true)
                {
                    var page = orgService.RetrieveMultiple(query);
                    if (page?.Entities != null)
                    {
                        foreach (var row in page.Entities)
                        {
                            var rid = row.GetAttributeValue<EntityReference>("reportid")?.Id ?? Guid.Empty;
                            var entity = row.GetAttributeValue<string>("objecttypecode")?.Trim();
                            if (rid == Guid.Empty || string.IsNullOrWhiteSpace(entity)) continue;
                            if (!map.TryGetValue(rid, out var list))
                            {
                                list = [];
                                map[rid] = list;
                            }
                            if (!list.Contains(entity, StringComparer.OrdinalIgnoreCase))
                                list.Add(entity);
                        }
                    }
                    if (page == null || !page.MoreRecords) break;
                    query.PageInfo.PageNumber++;
                    query.PageInfo.PagingCookie = page.PagingCookie;
                }
            }
            catch
            {
                // Degrade gracefully when reportentity is unavailable.
            }
            return map;
        }

        private static Dictionary<Guid, List<int>> LoadVisibilityByReport(IOrganizationService orgService, List<Guid> reportIds)
        {
            var map = new Dictionary<Guid, List<int>>();
            if (reportIds.Count == 0) return map;
            try
            {
                var query = new QueryExpression("reportvisibility")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("reportid", "visibilitycode"),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 },
                    Criteria = new FilterExpression
                    {
                        Conditions = { new ConditionExpression("reportid", ConditionOperator.In, reportIds.Cast<object>().ToArray()) }
                    }
                };
                while (true)
                {
                    var page = orgService.RetrieveMultiple(query);
                    if (page?.Entities != null)
                    {
                        foreach (var row in page.Entities)
                        {
                            var rid = row.GetAttributeValue<EntityReference>("reportid")?.Id ?? Guid.Empty;
                            var code = row.GetAttributeValue<OptionSetValue>("visibilitycode")?.Value;
                            if (rid == Guid.Empty || !code.HasValue) continue;
                            if (!map.TryGetValue(rid, out var list))
                            {
                                list = [];
                                map[rid] = list;
                            }
                            if (!list.Contains(code.Value))
                                list.Add(code.Value);
                        }
                    }
                    if (page == null || !page.MoreRecords) break;
                    query.PageInfo.PageNumber++;
                    query.PageInfo.PagingCookie = page.PagingCookie;
                }
            }
            catch
            {
                // Degrade gracefully when reportvisibility is unavailable.
            }
            return map;
        }
    }
}
