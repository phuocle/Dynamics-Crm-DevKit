#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Pcf
{
    internal sealed record PcfBundleAnalysis(
        bool HasBundleJs,
        int BundleBytes,
        bool HasSourceMap,
        bool HasInlineSourceMap,
        bool IsWebpackBundle,
        bool IsHeavilyObfuscated,
        string RecommendedStrategy,
        string[] ObfuscationSignals,
        string[] Notes);

    internal sealed record PcfReverseWorkspaceResult(
        string WorkspaceDirectory,
        string ManifestInputPath,
        string IndexTsSkeletonPath,
        string PlanMarkdownPath,
        PcfBundleAnalysis Analysis);

    /// <summary>
    /// Mode 2 (Optional --decompile-pcf): Analyzes PCF bundle.js for source maps, webpack structure,
    /// and heavy obfuscation, and scaffolds a clean AI-ready TypeScript PCF reverse-engineering workspace.
    /// </summary>
    internal static class PcfReverseHelper
    {
        private static readonly Regex HexIdentifierRegex = new(@"\b_0x[0-9a-fA-F]{4,}\b", RegexOptions.Compiled);
        private static readonly Regex HexEscapeRegex = new(@"\\x[0-9a-fA-F]{2}", RegexOptions.Compiled);
        private static readonly Regex SourceMapUrlRegex = new(@"//#\s*sourceMappingURL\s*=\s*(\S+)", RegexOptions.Compiled);

        public static PcfBundleAnalysis AnalyzeBundle(PcfExtractResult extracted)
        {
            ArgumentNullException.ThrowIfNull(extracted);

            var notes = new List<string>();
            var signals = new List<string>();

            var hasMapAsset = extracted.Assets.Any(a =>
                a.RelativePath.EndsWith(".js.map", StringComparison.OrdinalIgnoreCase));

            if (extracted.BundleJs == null || extracted.BundleJs.Content.Length == 0)
            {
                notes.Add("No bundle.js asset was found under /cc_<controlName>/; check customcontrol.manifest resources.");
                return new PcfBundleAnalysis(
                    HasBundleJs: false,
                    BundleBytes: 0,
                    HasSourceMap: hasMapAsset,
                    HasInlineSourceMap: false,
                    IsWebpackBundle: false,
                    IsHeavilyObfuscated: false,
                    RecommendedStrategy: "mode1_repackage",
                    ObfuscationSignals: [],
                    Notes: notes.ToArray());
            }

            var code = Encoding.UTF8.GetString(extracted.BundleJs.Content);
            var mapMatch = SourceMapUrlRegex.Match(code);
            var hasInlineSourceMap = mapMatch.Success &&
                mapMatch.Groups[1].Value.StartsWith("data:application/json", StringComparison.OrdinalIgnoreCase);
            var hasSourceMap = hasMapAsset || mapMatch.Success;

            var isWebpack =
                code.Contains("__webpack_require__", StringComparison.Ordinal) ||
                code.Contains("webpackChunk", StringComparison.Ordinal) ||
                code.Contains("webpackJsonp", StringComparison.Ordinal);

            var hexIdCount = HexIdentifierRegex.Matches(code).Count;
            if (hexIdCount >= 10)
                signals.Add($"hex_identifiers({hexIdCount})");

            var hexEscapeCount = HexEscapeRegex.Matches(code).Count;
            if (hexEscapeCount >= 30)
                signals.Add($"hex_string_escapes({hexEscapeCount})");

            if (code.Contains("while(!![])", StringComparison.Ordinal) || code.Contains("while (!![])", StringComparison.Ordinal))
                signals.Add("control_flow_flattening");

            var isHeavilyObfuscated = signals.Count >= 2 || hexIdCount >= 25;

            string strategy;
            if (hasSourceMap)
            {
                strategy = "sourcemap_recovery";
                notes.Add("Source map detected — original TypeScript/React sources can likely be recovered with high fidelity.");
            }
            else if (isHeavilyObfuscated)
            {
                strategy = "mode1_repackage";
                notes.Add("Heavy JavaScript obfuscation detected; Mode 1 (Unmanaged Repackage) is strongly recommended unless manual review is planned.");
            }
            else
            {
                strategy = "mode2_unbundle_and_reconstruct";
                notes.Add(isWebpack
                    ? "Standard webpack bundle detected; run 'npx webcrack bundle.js -o unbundled' to separate PCF logic from node_modules before reconstructing TypeScript."
                    : "Standard JS bundle detected; beautify with prettier and reconstruct against ControlManifest.Input.xml.");
            }

            return new PcfBundleAnalysis(
                HasBundleJs: true,
                BundleBytes: extracted.BundleJs.Content.Length,
                HasSourceMap: hasSourceMap,
                HasInlineSourceMap: hasInlineSourceMap,
                IsWebpackBundle: isWebpack,
                IsHeavilyObfuscated: isHeavilyObfuscated,
                RecommendedStrategy: strategy,
                ObfuscationSignals: signals.ToArray(),
                Notes: notes.ToArray());
        }

        public static PcfReverseWorkspaceResult PrepareReverseWorkspace(
            PcfExtractResult extracted,
            string workspaceDirectory,
            string? devkitWorkspaceDirectory = null)
        {
            ArgumentNullException.ThrowIfNull(extracted);
            if (string.IsNullOrWhiteSpace(workspaceDirectory))
                throw new ArgumentException("workspaceDirectory is required.", nameof(workspaceDirectory));

            var analysis = AnalyzeBundle(extracted);
            var controlName = string.IsNullOrWhiteSpace(extracted.Constructor) ? extracted.Name : extracted.Constructor!;

            Directory.CreateDirectory(workspaceDirectory);
            var extractedDir = Path.Combine(workspaceDirectory, "extracted");
            PcfExtractor.SaveToDirectory(extracted, extractedDir);

            var srcDir = Path.Combine(workspaceDirectory, "src", controlName);
            Directory.CreateDirectory(srcDir);

            var manifestInputPath = Path.Combine(srcDir, "ControlManifest.Input.xml");
            File.WriteAllText(manifestInputPath, extracted.ManifestXml, new UTF8Encoding(false));

            var indexTsPath = Path.Combine(srcDir, "index.ts");
            File.WriteAllText(indexTsPath, BuildTypeScriptSkeleton(controlName), new UTF8Encoding(false));

            var planPath = Path.Combine(workspaceDirectory, "REA-PCF-PLAN.md");
            File.WriteAllText(planPath, BuildReversePlanMarkdown(extracted, analysis, controlName, devkitWorkspaceDirectory), new UTF8Encoding(false));

            return new PcfReverseWorkspaceResult(
                WorkspaceDirectory: workspaceDirectory,
                ManifestInputPath: manifestInputPath,
                IndexTsSkeletonPath: indexTsPath,
                PlanMarkdownPath: planPath,
                Analysis: analysis);
        }

        private static string BuildTypeScriptSkeleton(string className)
        {
            var safeClass = new string(className.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            if (string.IsNullOrWhiteSpace(safeClass) || char.IsDigit(safeClass[0]))
                safeClass = "ReconstructedControl";

            return $$"""
                import { IInputs, IOutputs } from "./generated/ManifestTypes";

                export class {{safeClass}} implements ComponentFramework.StandardControl<IInputs, IOutputs> {
                    private _container!: HTMLDivElement;
                    private _notifyOutputChanged!: () => void;

                    public init(
                        context: ComponentFramework.Context<IInputs>,
                        notifyOutputChanged: () => void,
                        state: ComponentFramework.Dictionary,
                        container: HTMLDivElement
                    ): void {
                        this._container = container;
                        this._notifyOutputChanged = notifyOutputChanged;
                        // TODO: Reconstruct initialization logic from extracted/bundle.js
                    }

                    public updateView(context: ComponentFramework.Context<IInputs>): void {
                        // TODO: Reconstruct render/update logic from extracted/bundle.js
                    }

                    public getOutputs(): IOutputs {
                        return {};
                    }

                    public destroy(): void {
                        // TODO: Clean up event listeners / React root
                    }
                }
                """;
        }

        private static string BuildReversePlanMarkdown(
            PcfExtractResult extracted,
            PcfBundleAnalysis analysis,
            string controlName,
            string? devkitWorkspaceDirectory)
        {
            var targetWorkspace = string.IsNullOrWhiteSpace(devkitWorkspaceDirectory)
                ? "<workspace_root>/<SolutionName>/"
                : devkitWorkspaceDirectory.Replace('\\', '/');

            var sb = new StringBuilder();
            sb.AppendLine($"# PCF Reverse-Engineering Plan — `{extracted.Name}`");
            sb.AppendLine();
            sb.AppendLine($"- **Namespace:** `{extracted.Namespace ?? "(unknown)"}`");
            sb.AppendLine($"- **Constructor:** `{controlName}`");
            sb.AppendLine($"- **Version:** `{extracted.Version ?? "1.0.0"}`");
            sb.AppendLine($"- **Recommended Strategy:** `{analysis.RecommendedStrategy}`");
            sb.AppendLine($"- **DevKit Source Workspace:** `{targetWorkspace}`");
            sb.AppendLine($"- **Bundle Size:** {analysis.BundleBytes} bytes (`webpack={analysis.IsWebpackBundle}`, `sourceMap={analysis.HasSourceMap}`, `obfuscated={analysis.IsHeavilyObfuscated}`)");
            sb.AppendLine();
            sb.AppendLine("## Steps");
            sb.AppendLine($"1. Initialize or place the PCF TypeScript/React project under `{targetWorkspace}/pcf/{controlName}/` and inspect `src/{controlName}/ControlManifest.Input.xml` for the 100% exact property/dataset contract.");
            if (analysis.IsWebpackBundle && !analysis.IsHeavilyObfuscated)
                sb.AppendLine("2. Unbundle webpack modules: `npx webcrack extracted/bundle.js -o unbundled` (separates PCF code from `node_modules`).");
            else if (analysis.HasSourceMap)
                sb.AppendLine("2. Extract original TypeScript/React sources from the embedded/attached `.js.map` file (or run `npx webcrack extracted/bundle.js -o unbundled`).");
            else
                sb.AppendLine("2. Beautify `extracted/bundle.js` (or keep Mode 1 Repackage if heavily obfuscated).");
            sb.AppendLine($"3. Reconstruct `src/{controlName}/index.ts` (`init`, `updateView`, `getOutputs`, `destroy`) and copy CSS/RESX assets from `extracted/`.");
            sb.AppendLine("4. Run `npm run build` and deploy via `pac pcf push` or `devkit pcf` into `<target_solution_name>` on `<target_env>`.");
            return sb.ToString();
        }
    }
}
