#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging
{
    internal sealed record WebResourceManifestEntry(
        Guid WebResourceId,
        string Name,
        string? DisplayName,
        string? Description,
        int Type,
        string TypeName,
        string RelativePath,
        string Sha256,
        string Category,
        int SizeBytes,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Dependencies = null);

    internal sealed record WebResourceReverseResult(
        string SolutionName,
        string PublisherPrefix,
        string Mode,
        bool HasTypeScriptOrSourceMaps,
        string RecommendedProjectType,
        string ManifestPath,
        string PlanMarkdownPath,
        string? ExtractedDirectory,
        int TotalCount,
        int CustomScriptsCount,
        int DevKitGeneratedCount,
        int StaticAssetsCount,
        IReadOnlyList<WebResourceManifestEntry> Items);

    /// <summary>
    /// Extracts Dataverse Web Resources (solutioncomponent type=61) for Solution REA,
    /// validates paths against traversal, classifies into custom_scripts / devkit_generated / static_assets,
    /// and emits webresource-manifest.json + REA-WEBRESOURCE-PLAN.md.
    /// </summary>
    internal static class WebResourceReversePipeline
    {
        public const int WebResourceComponentType = 61;

        public const string CategoryCustomScripts = "custom_scripts";
        public const string CategoryDevKitGenerated = "devkit_generated";
        public const string CategoryStaticAssets = "static_assets";

        public static WebResourceReverseResult Run(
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

            var wrIds = LoadSolutionComponentIds(orgService, solutionId, WebResourceComponentType);
            var wrEntities = RetrieveWebResourcesByIds(orgService, wrIds);

            var effectivePrefix = NormalizePrefix(publisherPrefix, wrEntities);
            var stageDir = Path.Combine(Path.GetFullPath(checkpointDir), "06-webresources");
            Directory.CreateDirectory(stageDir);

            string? extractRoot = null;
            if (normalizedMode == "extract")
            {
                extractRoot = !string.IsNullOrWhiteSpace(projectDir)
                    ? Path.GetFullPath(projectDir)
                    : Path.Combine(stageDir, "files");
                Directory.CreateDirectory(extractRoot);
            }

            var items = new List<WebResourceManifestEntry>(wrEntities.Count);
            var hasTsOrSourceMaps = false;

            foreach (var row in wrEntities.OrderBy(e => e.GetAttributeValue<string>("name") ?? "", StringComparer.OrdinalIgnoreCase))
            {
                var rawName = row.GetAttributeValue<string>("name")?.Trim() ?? "";
                var relativePath = ValidateAndBuildRelativePath(rawName, effectivePrefix);
                var displayName = row.GetAttributeValue<string>("displayname");
                var description = row.GetAttributeValue<string>("description");
                var wrType = row.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value ?? 0;
                var contentBase64 = row.GetAttributeValue<string>("content") ?? "";
                var bytes = string.IsNullOrWhiteSpace(contentBase64) ? [] : Convert.FromBase64String(contentBase64);
                var sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                var category = ClassifyWebResource(relativePath, wrType);
                var parsedDependencies = WebResourceDependencyXmlHelper.ParseDependencies(row.GetAttributeValue<string>("dependencyxml"));

                if (DetectTypeScriptOrSourceMap(relativePath, bytes))
                    hasTsOrSourceMaps = true;

                if (extractRoot != null)
                {
                    var destPath = ResolveSafeChildPath(extractRoot, relativePath);
                    var parentDir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrWhiteSpace(parentDir))
                        Directory.CreateDirectory(parentDir);
                    File.WriteAllBytes(destPath, bytes);
                }

                items.Add(new WebResourceManifestEntry(
                    WebResourceId: row.Id,
                    Name: rawName,
                    DisplayName: displayName,
                    Description: description,
                    Type: wrType,
                    TypeName: MapWebResourceTypeName(wrType),
                    RelativePath: relativePath,
                    Sha256: sha256,
                    Category: category,
                    SizeBytes: bytes.Length,
                    Dependencies: parsedDependencies.Count > 0 ? parsedDependencies : null));
            }

            var recommendedProjectType = hasTsOrSourceMaps ? "WebResourceTs" : "WebResource";
            var customCount = items.Count(i => i.Category == CategoryCustomScripts);
            var devkitCount = items.Count(i => i.Category == CategoryDevKitGenerated);
            var staticCount = items.Count(i => i.Category == CategoryStaticAssets);

            var manifestPath = Path.Combine(stageDir, "webresource-manifest.json");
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
                recommendedProjectType,
                totalCount = items.Count,
                countsByCategory = new
                {
                    custom_scripts = customCount,
                    devkit_generated = devkitCount,
                    static_assets = staticCount
                },
                items
            }, jsonOptions), new UTF8Encoding(false));

            var planPath = Path.Combine(stageDir, "REA-WEBRESOURCE-PLAN.md");
            var md = BuildPlanMarkdown(
                solutionName,
                effectivePrefix,
                recommendedProjectType,
                workspaceRoot,
                checkpointDir,
                projectDir,
                targetEnv,
                targetSolutionName,
                items);
            File.WriteAllText(planPath, md, new UTF8Encoding(false));

            return new WebResourceReverseResult(
                SolutionName: solutionName,
                PublisherPrefix: effectivePrefix,
                Mode: normalizedMode,
                HasTypeScriptOrSourceMaps: hasTsOrSourceMaps,
                RecommendedProjectType: recommendedProjectType,
                ManifestPath: manifestPath,
                PlanMarkdownPath: planPath,
                ExtractedDirectory: extractRoot,
                TotalCount: items.Count,
                CustomScriptsCount: customCount,
                DevKitGeneratedCount: devkitCount,
                StaticAssetsCount: staticCount,
                Items: items);
        }

        internal static string ValidateAndBuildRelativePath(string rawName, string? publisherPrefix)
        {
            if (string.IsNullOrWhiteSpace(rawName))
                throw new InvalidOperationException("WebResource name cannot be empty.");

            var trimmed = rawName.Trim();
            if (trimmed.Contains('\\'))
                throw new InvalidOperationException($"Unsafe WebResource path '{rawName}': backslashes are not allowed.");
            if (Path.IsPathRooted(trimmed) || trimmed.StartsWith('/'))
                throw new InvalidOperationException($"Unsafe WebResource path '{rawName}': rooted paths are not allowed.");

            var rawSegments = trimmed.Split('/', StringSplitOptions.None);
            foreach (var seg in rawSegments)
            {
                if (string.IsNullOrWhiteSpace(seg) || seg == "." || seg == ".." || seg.Contains("..", StringComparison.Ordinal))
                    throw new InvalidOperationException($"Unsafe WebResource path '{rawName}': path traversal or empty segments are not allowed.");
            }

            var stripped = trimmed;
            if (!string.IsNullOrWhiteSpace(publisherPrefix))
            {
                var prefixWithUnderscoreSlash = $"{publisherPrefix}_/";
                var prefixWithUnderscore = $"{publisherPrefix}_";
                if (stripped.StartsWith(prefixWithUnderscoreSlash, StringComparison.OrdinalIgnoreCase))
                    stripped = stripped[prefixWithUnderscoreSlash.Length..];
                else if (stripped.StartsWith(prefixWithUnderscore, StringComparison.OrdinalIgnoreCase) && stripped.Length > prefixWithUnderscore.Length)
                    stripped = stripped[prefixWithUnderscore.Length..];
            }

            if (string.IsNullOrWhiteSpace(stripped) || Path.IsPathRooted(stripped) || stripped.StartsWith('/'))
                throw new InvalidOperationException($"Unsafe stripped WebResource path '{stripped}' derived from '{rawName}'.");

            foreach (var seg in stripped.Split('/', StringSplitOptions.None))
            {
                if (string.IsNullOrWhiteSpace(seg) || seg == "." || seg == ".." || seg.Contains("..", StringComparison.Ordinal))
                    throw new InvalidOperationException($"Unsafe stripped WebResource path '{stripped}' derived from '{rawName}'.");
            }

            return stripped;
        }

        internal static string ClassifyWebResource(string relativePath, int webResourceType)
        {
            var fileName = Path.GetFileName(relativePath).ToLowerInvariant();
            if (fileName is "devkit.js" or "devkit.min.js" or "devkit.d.ts" ||
                fileName.EndsWith(".form.js", StringComparison.Ordinal) ||
                fileName.EndsWith(".form.min.js", StringComparison.Ordinal) ||
                fileName.EndsWith(".form.d.ts", StringComparison.Ordinal) ||
                fileName.EndsWith(".webapi.js", StringComparison.Ordinal) ||
                fileName.EndsWith(".webapi.min.js", StringComparison.Ordinal) ||
                fileName.EndsWith(".webapi.d.ts", StringComparison.Ordinal) ||
                fileName.EndsWith(".d.ts", StringComparison.Ordinal))
            {
                return CategoryDevKitGenerated;
            }

            var ext = Path.GetExtension(fileName);
            if (webResourceType == 3 || ext is ".js" or ".ts" or ".jsx" or ".tsx" or ".map")
                return CategoryCustomScripts;

            return CategoryStaticAssets;
        }

        private static bool DetectTypeScriptOrSourceMap(string relativePath, byte[] bytes)
        {
            var lower = relativePath.ToLowerInvariant();
            if (lower.EndsWith(".map", StringComparison.Ordinal) ||
                (lower.EndsWith(".ts", StringComparison.Ordinal) && !lower.EndsWith(".d.ts", StringComparison.Ordinal)))
                return true;

            if (lower.EndsWith(".js", StringComparison.Ordinal) && bytes.Length > 0 && bytes.Length <= 5 * 1024 * 1024)
            {
                var text = Encoding.UTF8.GetString(bytes);
                if (text.Contains("sourceMappingURL=", StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static string ResolveSafeChildPath(string canonicalRoot, string relativePath)
        {
            var root = Path.GetFullPath(canonicalRoot);
            var combined = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            if (!combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"WebResource target path '{combined}' escapes root '{root}'.");
            return combined;
        }

        private static string BuildPlanMarkdown(
            string solutionName,
            string publisherPrefix,
            string recommendedProjectType,
            string workspaceRoot,
            string checkpointDir,
            string? projectDir,
            string? targetEnv,
            string? targetSolutionName,
            IReadOnlyList<WebResourceManifestEntry> items)
        {
            var effectiveTargetEnv = string.IsNullOrWhiteSpace(targetEnv) ? "<target_env>" : targetEnv.Trim();
            var effectiveTargetSol = string.IsNullOrWhiteSpace(targetSolutionName) ? "<target_solution_name>" : targetSolutionName.Trim();
            var prefixTitle = ToProjectPrefix(publisherPrefix, solutionName);
            var projectName = $"{prefixTitle}.WebResource";
            var devkitWorkspace = Path.Combine(workspaceRoot, solutionName).Replace('\\', '/');
            var effectiveProjectDir = string.IsNullOrWhiteSpace(projectDir)
                ? $"{devkitWorkspace}/{projectName}"
                : Path.GetFullPath(projectDir).Replace('\\', '/');
            var checkpointNormalized = Path.GetFullPath(checkpointDir).Replace('\\', '/');

            var customScripts = items.Where(i => i.Category == CategoryCustomScripts).ToList();
            var devkitGenerated = items.Where(i => i.Category == CategoryDevKitGenerated).ToList();
            var staticAssets = items.Where(i => i.Category == CategoryStaticAssets).ToList();

            var sb = new StringBuilder();
            sb.AppendLine($"# WebResource Reverse Plan — `{solutionName}`");
            sb.AppendLine();
            sb.AppendLine($"- **Publisher Prefix:** `{publisherPrefix}`");
            sb.AppendLine($"- **Total Web Resources:** {items.Count} (`custom_scripts={customScripts.Count}`, `devkit_generated={devkitGenerated.Count}`, `static_assets={staticAssets.Count}`)");
            sb.AppendLine($"- **Recommended DevKit Project Type:** `{recommendedProjectType}`");
            sb.AppendLine($"- **DevKit Source Workspace:** `{devkitWorkspace}`");
            sb.AppendLine();
            sb.AppendLine("## Classification Table");
            sb.AppendLine("| Category | Count | Notes |");
            sb.AppendLine("|---|---:|---|");
            sb.AppendLine($"| `custom_scripts` | {customScripts.Count} | Custom JS/TS form, ribbon, dialog, and shared library scripts — preserve and port into DevKit project. |");
            sb.AppendLine($"| `devkit_generated` | {devkitGenerated.Count} | `devkit.js`, `*.form.min.js`, `*.webapi.min.js`, `*.d.ts` — can be regenerated with DevKit CLI (`devkit generator`). |");
            sb.AppendLine($"| `static_assets` | {staticAssets.Count} | HTML, CSS, SVG, PNG, XML, RESX assets — copy verbatim into project `rootfolder`. |");
            sb.AppendLine();

            if (items.Count > 0)
            {
                sb.AppendLine("### Inventory");
                sb.AppendLine("| Name | Relative Path | Type | Category | Dependencies | SHA-256 |");
                sb.AppendLine("|---|---|---|---|---|---|");
                foreach (var item in items)
                {
                    var depsCell = item.Dependencies is { Count: > 0 }
                        ? string.Join(", ", item.Dependencies.Select(d => $"`{d}`"))
                        : "-";
                    sb.AppendLine($"| `{item.Name}` | `{item.RelativePath}` | {item.TypeName} | `{item.Category}` | {depsCell} | `{item.Sha256[..Math.Min(12, item.Sha256.Length)]}` |");
                }
                sb.AppendLine();

                var itemsWithDeps = items.Where(i => i.Dependencies is { Count: > 0 }).ToList();
                if (itemsWithDeps.Count > 0)
                {
                    sb.AppendLine("### Web Resource Dependencies (`dependencyxml`)");
                    sb.AppendLine("Create/deploy referenced base web resources before consumers, then apply `payload.dependencies` via `manage_assets(resource='webresource', action='create'|'update')`:");
                    foreach (var item in itemsWithDeps)
                        sb.AppendLine($"- `{item.Name}` -> {string.Join(", ", item.Dependencies!.Select(d => $"`{d}`"))}");
                    sb.AppendLine();
                }
            }

            sb.AppendLine("## Workflow");
            sb.AppendLine($"1. Create or reuse `{solutionName}.slnx` in `{devkitWorkspace}/`.");
            sb.AppendLine($"2. Scaffold the DevKit WebResource project:");
            sb.AppendLine($"   - `devkit new-project --type {recommendedProjectType} --name \"{projectName}\" --solution \"{devkitWorkspace}/{solutionName}.slnx\" --out \"{devkitWorkspace}\"`");
            sb.AppendLine($"3. Place extracted files into `{effectiveProjectDir}` (matching `rootfolder`, `prefix` (`{publisherPrefix}`), and `solution` (`{effectiveTargetSol}`) in `DynamicsCrm.DevKit.Cli.json`).");
            sb.AppendLine($"4. Scan and remap any hardcoded GUIDs:");
            sb.AppendLine($"   - `manage_admin(resource='solution', action='rea_scan_guids', payload={{\"directory\":\"{effectiveProjectDir}\",\"id_map_path\":\"{checkpointNormalized}/id-map.json\",\"rewrite\":false|true}})`");
            sb.AppendLine($"5. Deploy into `{effectiveTargetSol}` on `{effectiveTargetEnv}`:");
            sb.AppendLine($"   - `devkit webresource --json \"DynamicsCrm.DevKit.Cli.json\" --profile \"DEBUG\" --env \"{effectiveTargetEnv}\"` (uses project `.env` group `{effectiveTargetEnv}`; omit `--env` for default `DEVKIT_*`), OR `manage_assets(resource='webresource', action='create', env='{effectiveTargetEnv}', solution_name='{effectiveTargetSol}', ...)` pointing to the files inside `{effectiveProjectDir}`.");
            return sb.ToString();
        }

        private static string NormalizePrefix(string? publisherPrefix, IReadOnlyList<Entity> webResources)
        {
            if (!string.IsNullOrWhiteSpace(publisherPrefix))
                return publisherPrefix.Trim().TrimEnd('_');

            foreach (var wr in webResources)
            {
                var name = wr.GetAttributeValue<string>("name")?.Trim() ?? "";
                var idx = name.IndexOf('_');
                if (idx > 0 && idx <= 12)
                    return name[..idx];
            }
            return "new";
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

        private static List<Entity> RetrieveWebResourcesByIds(IOrganizationService orgService, List<Guid> ids)
        {
            var results = new List<Entity>();
            if (ids.Count == 0)
                return results;

            var seen = new HashSet<Guid>();
            const int batchSize = 500;
            for (var i = 0; i < ids.Count; i += batchSize)
            {
                var batch = ids.Skip(i).Take(batchSize).Cast<object>().ToArray();
                var query = new QueryExpression("webresource")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("webresourceid", "name", "displayname", "description", "webresourcetype", "content", "dependencyxml"),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 },
                    Criteria = new FilterExpression
                    {
                        Conditions = { new ConditionExpression("webresourceid", ConditionOperator.In, batch) }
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

        private static string MapWebResourceTypeName(int typeCode) => typeCode switch
        {
            1 => "HTML",
            2 => "CSS",
            3 => "JScript",
            4 => "XML",
            5 => "PNG",
            6 => "JPG",
            7 => "GIF",
            8 => "XAP",
            9 => "XSL",
            10 => "ICO",
            11 => "SVG",
            12 => "RESX",
            _ => $"Type_{typeCode}"
        };
    }
}
