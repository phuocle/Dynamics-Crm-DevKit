using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.Models;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
namespace DynamicsCrm.DevKit.Cli.Tasks
{
    public class TaskUploadReport(CommandLineArgs arg, JsonUploadReport json) : ITask
    {
        public CommandLineArgs Arg { get; set; } = arg;
        private JsonUploadReport Json { get; set; } = json;
        public bool IsOk { get; set; }
        public string ErrorMessage { get; private set; }
        public Guid? CreatedReportId { get; private set; }
        public Guid SolutionId { get; set; }
        public string SolutionPrefix { get; set; }
        public string CurrentDirectory { get; set; } = arg.CurrentDirectory;
        public IOrganizationServiceAsync2 OrgServiceAsync { get; set; } = arg.ServiceClient;
        public string TaskType => $"[{nameof(CliType.uploadreports).ToUpper()}]";

        private DeploymentService _deploymentService;
        private DeploymentService Deployment => _deploymentService ??= new DeploymentService(OrgServiceAsync);

        private void Fail(string message)
        {
            IsOk = false;
            ErrorMessage = message;
            SpectreLog.ActionError(message);
        }

        internal static (bool IsValid, string Error) ValidateRdlContent(string content, bool requireReportRoot)
        {
            if (string.IsNullOrWhiteSpace(content))
                return (false, "RDL content is empty");
            XDocument doc;
            try
            {
                doc = XDocument.Parse(content, LoadOptions.PreserveWhitespace);
            }
            catch (XmlException ex)
            {
                return (false, $"not well-formed XML: {ex.Message}");
            }
            if (requireReportRoot)
            {
                var root = doc.Root;
                if (root == null || !string.Equals(root.Name.LocalName, "Report", StringComparison.Ordinal))
                    return (false, $"root element must be <Report> (found <{root?.Name.LocalName ?? "none"}>)");
                if (string.IsNullOrWhiteSpace(root.GetDefaultNamespace()?.NamespaceName))
                    return (false, "missing RDL report-definition XML namespace on <Report>");
            }
            return (true, null);
        }

        public async Task<bool> IsValidAsync()
        {
            if (!string.IsNullOrEmpty(Arg.File) || Arg.ReportId.HasValue)
                return true; // Bypass profile validation for single file / reportid deploy
            if (Json == null)
            {
                Fail($"{TaskType} 'profile' not found: '{Arg.Profile}'. Please check DynamicsCrm.DevKit.Cli.json file.");
                return false;
            }
            if (Json.solution == "???" || (Json.solution != null && Json?.solution?.Trim().Length == 0))
            {
                Fail($"{TaskType} 'solution' 'empty' or '???'. Please check DynamicsCrm.DevKit.Cli.json file.");
                return false;
            }
            var solutionExists = await Deployment.IsExistSolutionAsync(Json.solution);
            if (!solutionExists.IsOk)
            {
                Fail($"{TaskType} solution '{Json.solution}' not exist");
                return false;
            }
            if (Json.languages == null || Json.languages.Count == 0 || Json.languages.Count(x => x != "???") == 0)
            {
                Fail($"{TaskType} 'languages' 'empty' or '???'. Please check DynamicsCrm.DevKit.Cli.json file.");
                return false;
            }
            foreach (var language in Json.languages)
            {
                var folder = Path.Combine(CurrentDirectory, Json.solution, language);
                if (!Directory.Exists(folder))
                {
                    Fail($"Folder does not exist: {folder}");
                    return false;
                }
            }
            return true;
        }

        public async Task RunAsync()
        {
            IsOk = false;
            ErrorMessage = null;
            CreatedReportId = null;

            SpectreLog.ActionWithLevel0("START");
            SpectreLog.WriteLine();

            if (Arg.CreateReport)
            {
                await RunCreateReportAsync();
            }
            else if (!string.IsNullOrEmpty(Arg.File) || Arg.ReportId.HasValue)
            {
                await RunFastDeployAsync();
            }
            else if (await IsValidAsync())
            {
                if (!TryResolveCategorizationTargets(out var batchVisibility, out var batchEntities))
                    return;
                var hadErrors = false;
                foreach (var language in Json.languages)
                {
                    var folder = Path.Combine(CurrentDirectory, Json.solution, language);
                    var files = Directory.GetFiles(folder, "*.rdl", SearchOption.AllDirectories);
                    if (files.Length == 0)
                    {
                        SpectreLog.ActionWithLevel0("Not found any reports to deploy");
                        SpectreLog.WriteLine();
                    }
                    else
                    {
                        var totalUploadFiles = files.Length;
                        SpectreLog.WriteHighLight("Found: ", $"{totalUploadFiles}", " ", language, " .rdl files");
                        SpectreLog.WriteLine();
                        var reportFiles = await Deployment.GetReportsBySolutionAsync(Json.solution);
                        foreach (var file in files)
                        {
                            var fileName = Path.GetFileName(file);
                            var reports = reportFiles.Where(x => x?.Language.ToLower() == language.ToLower() && x.FileName?.ToLower() == fileName?.ToLower());
                            if (reports.Count() != 1)
                            {
                                var matchCount = reports.Count();
                                var matchText = matchCount == 0 ? " report file name " : " report(s) file name ";
                                Fail($"File {file} found {matchCount}{matchText}{fileName} with language: {language}");
                                hadErrors = true;
                            }
                            else
                            {
                                var report = reports.First();
                                if (Helper.IsTheSame(report.Content, await FileHelper.ReadAllTextAsync(file)))
                                {
                                    SpectreLog.ActionWithLevel0(CliAction.DO_NOTHING, $"{language} report", " .." + file.Substring(CurrentDirectory.Length), "to", fileName, " report file name");
                                }
                                else
                                {
                                    await Deployment.DeployReportAsync(report.ObjectId, file);
                                    SpectreLog.ActionWithLevel1(CliAction.DEPLOYED, $"{language} report", " .." + file.Substring(CurrentDirectory.Length), $"to {fileName} report file name");
                                }
                                if (batchVisibility != null || batchEntities != null)
                                    await SyncReportCategorizationAsync(report.ObjectId, fileName, batchVisibility, batchEntities);
                            }
                        }
                    }
                }
                IsOk = !hadErrors;
            }

            SpectreLog.WriteRequestCounts();
            SpectreLog.WriteLine();
            SpectreLog.ActionWithLevel0("END");
        }

        private async Task RunCreateReportAsync()
        {
            var file = Path.GetFullPath(Arg.File);
            if (!File.Exists(file))
            {
                Fail($"File does not exist: {file}");
                return;
            }
            if (!".rdl".Equals(Path.GetExtension(file), StringComparison.OrdinalIgnoreCase))
            {
                Fail($"File is not a .rdl report file: {file}");
                return;
            }
            var bodyText = await FileHelper.ReadAllTextAsync(file);
            var (isValidRdl, rdlError) = ValidateRdlContent(bodyText, requireReportRoot: true);
            if (!isValidRdl)
            {
                Fail($"Invalid RDL file '{file}': {rdlError}. Fix the RDL XML and retry.");
                return;
            }
            if (!TryResolveCategorizationTargets(out var targetVisibility, out var targetEntities))
                return;

            var languageCode = await Deployment.GetLanguageCodeAsync(Arg.Language);
            if (languageCode == null)
            {
                Fail($"Language not found: {Arg.Language}. Provide a provisioned language name (e.g. 'English') or LCID (e.g. 1033).");
                return;
            }

            string targetSolutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(Arg.Solution))
            {
                var sol = await Deployment.GetSolutionAsync(Arg.Solution.Trim());
                if (!sol.Exists)
                {
                    Fail($"Solution '{Arg.Solution}' was not found. Specify an existing unmanaged solution and retry.");
                    return;
                }
                if (sol.IsManaged)
                {
                    Fail($"Solution '{sol.UniqueName}' is managed. Specify an unmanaged solution and retry.");
                    return;
                }
                targetSolutionUniqueName = sol.UniqueName;
            }

            var fileName = Path.GetFileName(file);
            var reportName = !string.IsNullOrWhiteSpace(Arg.Report)
                ? Arg.Report.Trim()
                : Path.GetFileNameWithoutExtension(file);

            var existingByName = await Deployment.GetReportsAsync(reportName, languageCode.Value);
            var duplicates = new Dictionary<Guid, DeployReport>();
            foreach (var r in existingByName) duplicates[r.ReportId] = r;
            if (!string.Equals(fileName, reportName, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(fileName, reportName + ".rdl", StringComparison.OrdinalIgnoreCase))
            {
                var existingByFile = await Deployment.GetReportsAsync(fileName, languageCode.Value);
                foreach (var r in existingByFile) duplicates[r.ReportId] = r;
            }
            if (duplicates.Count > 0)
            {
                var list = duplicates.Values.ToList();
                foreach (var item in list)
                {
                    SpectreLog.ActionWithLevel3($" {item.DisplayReportName} = {item.ReportId:D}");
                }
                var first = list[0];
                Fail($"Report '{reportName}' (file '{fileName}') already exists for language code {languageCode.Value} (existing id: {first.ReportId:D}). To update the existing report instead, re-run without --create or pass --reportid {first.ReportId:D}.");
                return;
            }

            var parent = await TryResolveParentReportAsync(languageCode.Value, selfReportId: null);
            if (!parent.Ok)
                return;

            var createdId = await Deployment.CreateReportAsync(reportName, fileName, bodyText, languageCode.Value, targetSolutionUniqueName, parent.ParentId);
            CreatedReportId = createdId;
            SpectreLog.ActionWithLevel1(CliAction.CREATED, $"report '{reportName}'", $" ({createdId:D})", $"from {GetDisplayFile(file)}", $"language {languageCode.Value}");
            if (parent.ParentId.HasValue)
                SpectreLog.ActionWithLevel1(CliAction.UPDATED, $"report '{reportName}'", $" ({createdId:D})", $"parentReport='{parent.ParentName}' ({parent.ParentId.Value:D})");

            if (!string.IsNullOrEmpty(targetSolutionUniqueName))
            {
                if (!await EnsureReportInSolutionAsync(createdId, reportName, targetSolutionUniqueName))
                    return;
            }
            if (targetVisibility != null || targetEntities != null)
                await SyncReportCategorizationAsync(createdId, reportName, targetVisibility, targetEntities);

            var createdReport = new DeployReport
            {
                ReportId = createdId,
                ReportName = reportName,
                ReportFileName = fileName,
                LanguageCode = languageCode.Value,
                Language = string.IsNullOrWhiteSpace(Arg.Language) || languageCode.Value == 1033 ? "English" : Arg.Language.Trim(),
                IsManaged = false
            };
            await SaveReportMappingAsync(file, createdReport);
            IsOk = true;
        }

        private async Task<bool> EnsureReportInSolutionAsync(Guid reportId, string reportName, string targetSolutionUniqueName)
        {
            var inSolution = await Deployment.IsReportInSolutionAsync(reportId, targetSolutionUniqueName);
            if (!inSolution)
            {
                try
                {
                    await Deployment.AddReportToSolutionAsync(reportId, targetSolutionUniqueName);
                }
                catch (Exception ex)
                {
                    Fail($"Report '{reportName}' ({reportId:D}) exists, but adding to solution '{targetSolutionUniqueName}' failed: {ex.Message}. To complete registration without creating a duplicate, run: devkit report --type upload --reportid {reportId:D} --solution \"{targetSolutionUniqueName}\".");
                    return false;
                }
                inSolution = await Deployment.IsReportInSolutionAsync(reportId, targetSolutionUniqueName);
            }
            if (!inSolution)
            {
                Fail($"Report '{reportName}' ({reportId:D}) exists, but membership in solution '{targetSolutionUniqueName}' could not be verified. To complete registration without creating a duplicate, run: devkit report --type upload --reportid {reportId:D} --solution \"{targetSolutionUniqueName}\".");
                return false;
            }
            SpectreLog.ActionWithLevel1(CliAction.UPDATED, $"solution '{targetSolutionUniqueName}'", $"verified report {reportId:D} membership");
            return true;
        }

        private async Task RunFastDeployAsync()
        {
            var hasFile = !string.IsNullOrWhiteSpace(Arg.File);
            if (!TryResolveCategorizationTargets(out var targetVisibility, out var targetEntities))
                return;
            string file = null;
            string bodyText = null;
            if (hasFile)
            {
                file = Path.GetFullPath(Arg.File);
                if (!File.Exists(file))
                {
                    Fail($"File does not exist: {file}");
                    return;
                }
                if (!".rdl".Equals(Path.GetExtension(file), StringComparison.OrdinalIgnoreCase))
                {
                    Fail($"File is not a .rdl report file: {file}");
                    return;
                }
                bodyText = await FileHelper.ReadAllTextAsync(file);
                var (isValidRdl, rdlError) = ValidateRdlContent(bodyText, requireReportRoot: false);
                if (!isValidRdl)
                {
                    Fail($"Invalid RDL file '{file}': {rdlError}. Fix the RDL XML and retry.");
                    return;
                }
            }

            string targetSolutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(Arg.Solution))
            {
                var sol = await Deployment.GetSolutionAsync(Arg.Solution.Trim());
                if (!sol.Exists)
                {
                    Fail($"Solution '{Arg.Solution}' was not found. Specify an existing unmanaged solution and retry.");
                    return;
                }
                if (sol.IsManaged)
                {
                    Fail($"Solution '{sol.UniqueName}' is managed. Specify an unmanaged solution and retry.");
                    return;
                }
                targetSolutionUniqueName = sol.UniqueName;
            }

            DeployReport report;
            if (Arg.ReportId.HasValue)
            {
                // --reportid fast path: no Config.json mapping, no name search,
                // no language filter (aP 2026-11-08, mirror --webresourceid).
                report = await ResolveReportByIdAsync(Arg.ReportId.Value);
            }
            else
            {
                var languageCode = await Deployment.GetLanguageCodeAsync(Arg.Language);
                if (languageCode == null)
                {
                    Fail($"Language not found: {Arg.Language}");
                    return;
                }
                report = await ResolveReportAsync(file, languageCode.Value);
            }
            if (report == null) return;
            if (report.IsManaged)
            {
                Fail($"Report is managed, cannot deploy: {report.DisplayReportName}");
                return;
            }
            XrmHelper.COUNT_RetrieveAsync++;
            var existing = await OrgServiceAsync.RetrieveAsync("report", report.ReportId, new ColumnSet("bodytext", "iscustomizable", "ispersonal", "parentreportid"));
            if (existing == null)
            {
                Fail($"Report not found: {report.DisplayReportName}");
                return;
            }
            var isCustomizable = existing.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value ?? true;
            if (!isCustomizable)
            {
                Fail($"Report is not customizable, cannot deploy: {report.DisplayReportName}");
                return;
            }
            var parent = await TryResolveParentReportAsync(report.LanguageCode > 0 ? report.LanguageCode : (int?)null, selfReportId: report.ReportId);
            if (!parent.Ok)
                return;
            if (hasFile)
            {
                if (Helper.IsTheSame(existing.GetAttributeValue<string>("bodytext"), bodyText))
                {
                    SpectreLog.ActionWithLevel0(CliAction.DO_NOTHING, $"{report.Language} report", $" {GetDisplayFile(file)}", "to", report.ReportFileName, " report file name");
                }
                else
                {
                    await Deployment.DeployReportAsync(report.ReportId, file);
                    SpectreLog.ActionWithLevel1(CliAction.DEPLOYED, $"{report.Language} report", $" {GetDisplayFile(file)}", $"to {report.ReportFileName} report file name");
                }
            }
            if (!string.IsNullOrEmpty(targetSolutionUniqueName))
            {
                if (existing.GetAttributeValue<bool?>("ispersonal") == true)
                {
                    await Deployment.SetReportOrganizationOwnedAsync(report.ReportId);
                    SpectreLog.ActionWithLevel1(CliAction.UPDATED, $"report '{report.ReportName}'", $" ({report.ReportId:D})", "set ispersonal=false (organization-owned)");
                }
                if (!await EnsureReportInSolutionAsync(report.ReportId, report.ReportName, targetSolutionUniqueName))
                    return;
            }
            if (targetVisibility != null || targetEntities != null)
                await SyncReportCategorizationAsync(report.ReportId, report.ReportName, targetVisibility, targetEntities);
            if (parent.Specified)
            {
                var currentParentRef = existing.GetAttributeValue<EntityReference>("parentreportid");
                var currentParentId = currentParentRef != null && currentParentRef.Id != Guid.Empty ? currentParentRef.Id : (Guid?)null;
                if (currentParentId != parent.ParentId)
                {
                    await Deployment.UpdateReportParentAsync(report.ReportId, parent.ParentId);
                    var parentSummary = parent.Clear
                        ? "parentReport=cleared"
                        : $"parentReport='{parent.ParentName}' ({parent.ParentId.Value:D})";
                    SpectreLog.ActionWithLevel1(CliAction.UPDATED, $"report '{report.ReportName}'", $" ({report.ReportId:D})", parentSummary);
                }
                else
                {
                    SpectreLog.ActionWithLevel0(CliAction.DO_NOTHING, $"report '{report.ReportName}'", $" ({report.ReportId:D})", "parentReport unchanged");
                }
            }
            if (hasFile)
            {
                await SaveReportMappingAsync(file, report);
            }
            IsOk = true;
        }

        private async Task<(bool Ok, bool Specified, bool Clear, Guid? ParentId, string ParentName)> TryResolveParentReportAsync(int? languageCode, Guid? selfReportId)
        {
            if (Arg.ParentReport == null)
                return (true, false, false, null, null);

            var trimmed = Arg.ParentReport.Trim();
            if (string.IsNullOrEmpty(trimmed) || string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase))
                return (true, true, true, null, null);

            List<DeployReport> matches;
            if (Guid.TryParse(trimmed, out var parsedGuid))
            {
                if (parsedGuid == Guid.Empty)
                {
                    Fail("--parent: GUID cannot be empty.");
                    return (false, true, false, null, null);
                }
                if (selfReportId.HasValue && parsedGuid == selfReportId.Value)
                {
                    Fail($"--parent: Report ({selfReportId.Value:D}) cannot be its own parent.");
                    return (false, true, false, null, null);
                }
                matches = await Deployment.GetReportsAsync(parsedGuid.ToString(), null);
            }
            else
            {
                matches = await Deployment.GetReportsAsync(trimmed, languageCode);
                if (matches.Count == 0 && languageCode.HasValue)
                    matches = await Deployment.GetReportsAsync(trimmed, null);
            }

            if (matches.Count == 0)
            {
                Fail($"--parent: Parent report '{trimmed}' not found.");
                return (false, true, false, null, null);
            }
            if (matches.Count > 1)
            {
                Fail($"--parent: Multiple parent reports match '{trimmed}'. Pass the parent report GUID.");
                return (false, true, false, null, null);
            }

            var resolved = matches[0];
            if (selfReportId.HasValue && resolved.ReportId == selfReportId.Value)
            {
                Fail($"--parent: Report '{resolved.ReportName}' ({selfReportId.Value:D}) cannot be its own parent.");
                return (false, true, false, null, null);
            }

            if (selfReportId.HasValue && await HasParentReportCycleAsync(selfReportId.Value, resolved.ReportId))
            {
                Fail($"--parent: Setting parent report '{resolved.ReportName}' ({resolved.ReportId:D}) would create a circular parentreportid cycle.");
                return (false, true, false, null, null);
            }

            return (true, true, false, resolved.ReportId, resolved.ReportName ?? trimmed);
        }

        private async Task<bool> HasParentReportCycleAsync(Guid targetReportId, Guid candidateParentId)
        {
            var visited = new HashSet<Guid> { targetReportId };
            var currentId = candidateParentId;
            for (var depth = 0; depth < 20 && currentId != Guid.Empty; depth++)
            {
                if (!visited.Add(currentId))
                    break;
                try
                {
                    XrmHelper.COUNT_RetrieveAsync++;
                    var ancestor = await OrgServiceAsync.RetrieveAsync("report", currentId, new ColumnSet("parentreportid"));
                    var nextParent = ancestor?.GetAttributeValue<EntityReference>("parentreportid");
                    if (nextParent == null || nextParent.Id == Guid.Empty)
                        return false;
                    if (nextParent.Id == targetReportId)
                        return true;
                    currentId = nextParent.Id;
                }
                catch
                {
                    return false;
                }
            }
            return false;
        }

        private bool TryResolveCategorizationTargets(out List<int> visibility, out List<string> entities)
        {
            visibility = null;
            entities = null;
            if (Arg.Visibility != null)
            {
                var (ok, codes, err) = ReportCategorizationHelper.ParseVisibility(Arg.Visibility);
                if (!ok) { Fail(err); return false; }
                visibility = codes;
            }
            else if (Json?.visibility != null)
            {
                var (ok, codes, err) = ReportCategorizationHelper.ParseVisibility(Json.visibility);
                if (!ok) { Fail(err); return false; }
                visibility = codes;
            }

            if (Arg.Entities != null)
            {
                var (ok, list, err) = ReportCategorizationHelper.ParseRelatedEntities(Arg.Entities);
                if (!ok) { Fail(err); return false; }
                entities = list;
            }
            else if (Json?.entities != null)
            {
                var (ok, list, err) = ReportCategorizationHelper.ParseRelatedEntities(Json.entities);
                if (!ok) { Fail(err); return false; }
                entities = list;
            }
            return true;
        }

        private async Task SyncReportCategorizationAsync(Guid reportId, string reportName, List<int> visibility, List<string> entities)
        {
            if (visibility != null)
            {
                var visRes = await ReportCategorizationHelper.SyncVisibilityAsync(
                    OrgServiceAsync,
                    reportId,
                    visibility,
                    async e => { XrmHelper.COUNT_CreateAsync++; await OrgServiceAsync.CreateAsync(e); },
                    async (name, id) => { XrmHelper.COUNT_DeleteAsync++; await OrgServiceAsync.DeleteAsync(name, id); });
                if (visRes.Changed)
                {
                    var labels = ReportCategorizationHelper.FormatVisibilityCodes(visibility);
                    SpectreLog.ActionWithLevel1(CliAction.UPDATED, $"report '{reportName}'", $" ({reportId:D})",
                        $"visibility=[{string.Join(", ", labels)}] (+{visRes.Added}/-{visRes.Removed})");
                }
            }
            if (entities != null)
            {
                var entRes = await ReportCategorizationHelper.SyncRelatedEntitiesAsync(
                    OrgServiceAsync,
                    reportId,
                    entities,
                    async e => { XrmHelper.COUNT_CreateAsync++; await OrgServiceAsync.CreateAsync(e); },
                    async (name, id) => { XrmHelper.COUNT_DeleteAsync++; await OrgServiceAsync.DeleteAsync(name, id); });
                if (entRes.Changed)
                {
                    SpectreLog.ActionWithLevel1(CliAction.UPDATED, $"report '{reportName}'", $" ({reportId:D})",
                        $"relatedEntities=[{string.Join(", ", entities)}] (+{entRes.Added}/-{entRes.Removed})");
                }
            }
        }

        /// <summary>
        /// --reportid fast path: one filtered query by reportid with no
        /// language condition (same shape the Config.json mapping path uses).
        /// </summary>
        private async Task<DeployReport> ResolveReportByIdAsync(Guid reportId)
        {
            var reports = await Deployment.GetReportsAsync(reportId.ToString(), null);
            if (reports.Count == 0)
            {
                Fail($"Report not found: {reportId}. Verify the report GUID or pass --create --file \"{Arg.File}\" to create a new unmanaged report.");
                return null;
            }
            return reports[0];
        }

        private async Task<DeployReport> ResolveReportAsync(string file, int languageCode)
        {
            var mapping = await GetReportMappingAsync(file);
            if (mapping != null)
            {
                var mapped = await Deployment.GetReportsAsync(mapping.ReportId.ToString(), null);
                if (mapped.Count == 1) return mapped[0];
                Fail($"Mapping found in {Const.DynamicsCrmDevKitConfigJson} but report not exist in Dataverse: {mapping.DisplayReportName}");
                return null;
            }
            var identifier = !string.IsNullOrEmpty(Arg.Report) ? Arg.Report : Path.GetFileName(file);
            var reports = await Deployment.GetReportsAsync(identifier, languageCode);
            if (reports.Count == 0)
            {
                Fail($"File {file} found 0 report {identifier} with language code: {languageCode}. To create a new unmanaged report, re-run with --create [--solution <solution>]. To update an existing report by GUID, pass --reportid <guid>.");
                return null;
            }
            if (reports.Count > 1)
            {
                foreach (var item in reports)
                {
                    SpectreLog.ActionWithLevel3($" {item.DisplayReportName} = {item.ReportId}");
                }
                Fail($"File {file} found {reports.Count} report(s) {identifier} with language code: {languageCode}. Pass --reportid <guid> to target one report.");
                return null;
            }
            return reports[0];
        }

        private async Task<DeployReport> GetReportMappingAsync(string file)
        {
            var configFile = Path.Combine(GetConfigDirectory(), Const.DynamicsCrmDevKitConfigJson);
            if (!File.Exists(configFile)) return null;
            var configJson = JsonHelper.Deserialize<ConfigJson>(await FileHelper.ReadAllTextAsync(configFile));
            var fileValue = GetConfigFileValue(file);
            return configJson?.Reports?.FirstOrDefault(x =>
                string.Equals(x?.File, fileValue, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x?.File, file, StringComparison.OrdinalIgnoreCase));
        }

        private async Task SaveReportMappingAsync(string file, DeployReport report)
        {
            if (report.ReportId == Guid.Empty) return;
            var mapping = new DeployReport
            {
                File = GetConfigFileValue(file),
                ReportId = report.ReportId,
                ReportName = report.ReportName,
                ReportFileName = report.ReportFileName,
                LanguageCode = report.LanguageCode,
                Language = report.Language,
                IsManaged = report.IsManaged
            };
            var configFile = Path.Combine(GetConfigDirectory(), Const.DynamicsCrmDevKitConfigJson);
            var configJson = new ConfigJson();
            if (File.Exists(configFile))
            {
                configJson = JsonHelper.Deserialize<ConfigJson>(await FileHelper.ReadAllTextAsync(configFile)) ?? new ConfigJson();
            }
            configJson.WebResources ??= [];
            configJson.Reports ??= [];
            configJson.CustomTemplates ??= [];
            var found = configJson.Reports.FirstOrDefault(x =>
                string.Equals(x?.File, mapping.File, StringComparison.OrdinalIgnoreCase));
            if (found == null)
            {
                configJson.Reports.Add(mapping);
            }
            else
            {
                found.ReportId = mapping.ReportId;
                found.ReportName = mapping.ReportName;
                found.ReportFileName = mapping.ReportFileName;
                found.LanguageCode = mapping.LanguageCode;
                found.Language = mapping.Language;
                found.IsManaged = mapping.IsManaged;
            }
            configJson.Reports = [.. configJson.Reports.OrderBy(x => x.File)];
            var json = JsonHelper.FormatJson(JsonHelper.Serialize(configJson));
            await FileHelper.ForceWriteAllTextAsync(configFile, json);
            SpectreLog.ActionWithLevel0(CliAction.UPDATED, Const.DynamicsCrmDevKitConfigJson);
        }

        private string GetConfigDirectory()
        {
            return string.IsNullOrEmpty(Arg.JsonResolvedDirectory) ? CurrentDirectory : Arg.JsonResolvedDirectory;
        }

        private string GetConfigFileValue(string file)
        {
            var fullFile = Path.GetFullPath(file);
            var root = GetConfigDirectory();
            var relative = Path.GetRelativePath(root, fullFile);
            if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
            {
                return "\\" + relative.Replace("/", "\\");
            }
            return fullFile;
        }

        private string GetDisplayFile(string file)
        {
            var fullFile = Path.GetFullPath(file);
            if (fullFile.StartsWith(CurrentDirectory, StringComparison.OrdinalIgnoreCase))
            {
                return ".." + fullFile.Substring(CurrentDirectory.Length);
            }
            return fullFile;
        }
    }
}
