using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.Models;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
namespace DynamicsCrm.DevKit.Cli.Tasks
{
    public class TaskWebResource(CommandLineArgs arg, JsonWebResource json) : ITask
    {
        public string CurrentDirectory { get; set; } = arg.CurrentDirectory;
        public string TaskType => $"[{nameof(CliType.webresources).ToUpper()}]";
        public IOrganizationServiceAsync2 OrgServiceAsync { get; set; } = arg.ServiceClient;
        public CommandLineArgs Arg { get; set; } = arg;
        private JsonWebResource Json { get; set; } = json;
        public bool IsOk { get; set; }
        public Guid SolutionId { get; set; }
        public string SolutionPrefix { get; set; }
        private List<Guid> WebResourcesToPublish { get; } = [];
        private List<DeployWebResource> DeployedWebResourceMappings { get; } = [];
        private Dictionary<string, bool> WebResourceManagedState { get; } = [];

        private DeploymentService _deploymentService;
        private DeploymentService Deployment => _deploymentService ??= new DeploymentService(OrgServiceAsync);
        private MetadataService _metadataService;
        private MetadataService Metadata => _metadataService ??= new MetadataService(OrgServiceAsync);
        public async Task<bool> IsValidAsync()
        {
            // --webresourceid fast path: no profile/solution checks — the
            // target is explicit and the file is the only payload.
            if (!string.IsNullOrEmpty(Arg.File) && Arg.WebResourceId.HasValue)
            {
                return true;
            }
            if (!string.IsNullOrEmpty(Arg.File) && string.IsNullOrEmpty(Arg.WebResource))
            {
                var mapping = GetWebResourceMapping(Arg.File);
                if (mapping != null && !string.IsNullOrEmpty(mapping.WebResource))
                {
                    Arg.WebResource = mapping.WebResource;
                }
            }

            if (!string.IsNullOrEmpty(Arg.File) && !string.IsNullOrEmpty(Arg.WebResource))
            {
                return true; // Bypass profile validation for explicit single file update
            }

            if (Json == null)
            {
                SpectreLog.ActionError($"{TaskType} 'profile' not found: '{Arg.Profile}'. Please check DynamicsCrm.DevKit.Cli.json file.");
                return false;
            }
            if (Json.solution == "???" || (Json.solution != null && Json?.solution?.Trim().Length == 0))
            {
                SpectreLog.ActionError($"{TaskType} 'solution' 'empty' or '???'. Please check DynamicsCrm.DevKit.Cli.json file.");
                return false;
            }
            (IsOk, SolutionId, SolutionPrefix) = await Deployment.IsExistSolutionAsync(Json.solution);
            if (!IsOk)
            {
                SpectreLog.ActionError($"{TaskType} solution '{Json.solution}' not exist");
                return false;
            }
            if (await IsSupportWebResourceDependencyAsync())
            {
                var dependencies = await GetDependenciesAsync();
                foreach (var dependency in dependencies)
                {
                    var check = dependency.dependencies.Where(x => x.StartsWith("???_/")).Any();
                    if (check)
                    {
                        SpectreLog.ActionError($"{TaskType} Found ???_/ in webresource dependencies. Please check DynamicsCrm.DevKit.Cli.json file.");
                        return false;
                    }
                    var check2 = dependency.webresources.Where(x => x.StartsWith("???_/")).Any();
                    if (check2)
                    {
                        SpectreLog.ActionError($"{TaskType} Found ???_/ in webresource dependencies. Please check DynamicsCrm.DevKit.Cli.json file.");
                        return false;
                    }
                }
            }
            return true;
        }

        private async Task DeployWebResourceFilesAsync()
        {
            if (string.IsNullOrEmpty(Arg.File))
            {
                SpectreLog.ActionWithLevel0("DEPLOYING WEBRESOURCES WITH PATTERNS FILES");
                foreach (var pattern in Json.includefiles)
                {
                    SpectreLog.WriteHighLight(" - ", $"{pattern}", "");
                }
                SpectreLog.WriteLine();
            }
            SpectreLog.WriteHighLight("Found: ", $"{WebResourceFiles.Count}", " webresources");
            SpectreLog.WriteLine();
            var i = 1;
            foreach (var webResourceFile in WebResourceFiles)
            {
                await DeployWebResourceFileAsync(webResourceFile, i);
                i++;
            }

            var dependencies = await GetDependenciesAsync();
            if (await IsSupportWebResourceDependencyAsync() && dependencies.Count > 0)
            {
                SpectreLog.WriteLine();
                SpectreLog.ActionWithLevel0("DEPLOYING WEBRESOURCES DEPENDENCIES WITH PATTERNS FILES");
                foreach (var item in Json.dependencies)
                {
                    foreach (var webresource in item.webresources)
                    {
                        SpectreLog.WriteHighLight(" - ", $"{webresource}", "");
                    }
                    foreach (var dependency in item.dependencies)
                    {
                        SpectreLog.ActionWithLevel3($" {dependency}");
                    }
                }
                SpectreLog.WriteLine();
                SpectreLog.WriteHighLight("Found: ", $"{dependencies.Count}", " dependencies");
                SpectreLog.WriteLine();
                var j = 1;
                foreach (var dependency in dependencies)
                {
                    await UpdateDependencyAsync(dependency, j);
                    j++;
                }
            }

            if (WebResourcesToPublish.Count > 0)
                await PublishWebResourcesAsync();

            await SaveWebResourceMappingsAsync();
        }

        private async Task PublishWebResourcesAsync()
        {
            var guids = WebResourcesToPublish.Select(g => g.ToString());
            var webresources = string.Join("</webresource><webresource>", guids);
            var publish = new PublishXmlRequest
            {
                ParameterXml =
                    "<importexportxml><webresources>" +
                    "<webresource>" + webresources + "</webresource>" +
                    "</webresources></importexportxml>"
            };
            SpectreLog.WriteLine();
            SpectreLog.ActionWithLevel0("PUBLISHING WEBRESOURCES");
            XrmHelper.COUNT_ExecuteAsync++;
            await OrgServiceAsync.ExecuteAsync(publish);
            SpectreLog.WriteLine();
            SpectreLog.ActionWithLevel0("PUBLISHED WEBRESOURCES");
        }

        private async Task UpdateDependencyAsync(Dependency dependency, int current)
        {
            var dependencies = await GetDependenciesAsync();
            List<string> dependencyList = dependency.dependencies;
            dependencyList = [.. dependencyList.Distinct()];
            dependency.dependencies = dependencyList;
            var result = await GetDependencyXmlAsync(dependency.dependencies);
            var dependencyXml = result.dependencyXml;
            var foundDependencies = result.foundDependencies;
            foreach (var webResourceName in dependency.webresources)
            {
                var fetchXml = $@"
<fetch>
  <entity name='webresource'>
    <attribute name='dependencyxml' />
    <filter type='and'>
      <condition attribute='name' operator='eq' value='{webResourceName}'/>
    </filter>
  </entity>
</fetch>";
                XrmHelper.COUNT_RetrieveMultipleAsync++;
                var rows = await OrgServiceAsync.RetrieveMultipleAsync(new FetchExpression(fetchXml));
                string existingDependencyXml;
                if (rows.Entities.Count > 0)
                    existingDependencyXml = rows.Entities[0].GetAttributeValue<string>("dependencyxml");
                else
                {
                    SpectreLog.ActionError($"Not found: {webResourceName}");
                    return;
                }
                if (!await IsTheSameDependencyXmlAsync(dependency.dependencies, existingDependencyXml))
                {
                    var webResourceId = rows.Entities[0].Id;
                    var entity = new Entity("webresource", webResourceId)
                    {
                        ["dependencyxml"] = dependencyXml
                    };
                    SpectreLog.ActionWithLevel1(CliAction.UPDATED, webResourceName, "dependencies");
                    foreach (var d in foundDependencies)
                        SpectreLog.ActionWithLevel2($"{d}");
                    XrmHelper.COUNT_UpdateAsync++;
                    await OrgServiceAsync.UpdateAsync(entity);
                    if (!WebResourcesToPublish.Contains(webResourceId))
                        WebResourcesToPublish.Add(webResourceId);
                }
                else
                {
                    SpectreLog.ActionWithLevel1($"{webResourceName}", "dependencies");
                    foreach (var d in foundDependencies)
                        SpectreLog.ActionWithLevel2($"{d}");
                }
            }
        }

        private async Task<bool> IsTheSameDependencyXmlAsync(List<string> dependencies, string existingDependencyXml)
        {
            if (existingDependencyXml == null) return false;
            var i = 0;
            var j = 0;
            foreach (var dependency in dependencies)
            {
                if (existingDependencyXml.Contains(dependency))
                {
                    i++;
                }
                else
                {
                    if (!await IsExistWebResourceAsync(dependency))
                    {
                        j++;
                    }
                }
            }
            var xdoc = XDocument.Parse(existingDependencyXml);
            var nodes = from x in xdoc.Descendants("Dependencies").Descendants("Dependency").Descendants("Library")
                        select x;
            if (i == nodes.Count() && i == dependencies.Count - j) return true;
            return false;
        }

        private async Task<bool> IsExistWebResourceAsync(string webResourceName)
        {
            var fetchXml = $@"
<fetch>
  <entity name='webresource'>
    <attribute name='name' />
    <filter type='and'>
      <condition attribute='name' operator='eq' value='{webResourceName}'/>
    </filter>
  </entity>
</fetch>";
            XrmHelper.COUNT_RetrieveMultipleAsync++;
            var rows = await OrgServiceAsync.RetrieveMultipleAsync(new FetchExpression(fetchXml));
            return rows.Entities.Count > 0;
        }

        private async Task<(string dependencyXml, List<string> foundDependencies)> GetDependencyXmlAsync(List<string> dependencies)
        {
            var library = string.Empty;
            var foundDependencies = new List<string>();
            foreach (var dependency in dependencies)
            {
                var fetchData = new
                {
                    name = dependency
                };
                var fetchXml = $@"
<fetch>
  <entity name='webresource'>
    <attribute name='webresourceid' />
    <attribute name='languagecode' />
    <attribute name='name' />
    <attribute name='displayname' />
    <attribute name='description' />
    <attribute name='webresourceidunique' />
    <filter type='and'>
      <condition attribute='name' operator='eq' value='{fetchData.name}'/>
    </filter>
  </entity>
</fetch>";
                XrmHelper.COUNT_RetrieveMultipleAsync++;
                var rows = await OrgServiceAsync.RetrieveMultipleAsync(new FetchExpression(fetchXml));
                if (rows.Entities.Count > 0)
                {
                    var entity = rows.Entities[0];
                    var name = entity.GetAttributeValue<string>("name");
                    var displayname = entity.GetAttributeValue<string>("displayname");
                    var description = entity.GetAttributeValue<string>("description");
                    var webresourceidunique = entity.GetAttributeValue<Guid>("webresourceidunique");
                    var languagecode = entity.GetAttributeValue<int?>("languagecode");
                    library += $"<Library name='{name}' displayName='{displayname}' languagecode='{languagecode}' description='{description}' libraryUniqueId='{{{webresourceidunique}}}'/>";
                    foundDependencies.Add(dependency);
                }
            }
            if (library.Length == 0) return (library, foundDependencies);
            var dependencyXml = $"<Dependencies><Dependency componentType='WebResource'>{library}</Dependency></Dependencies>";
            dependencyXml = dependencyXml.Replace("'", "\"");
            return (dependencyXml, foundDependencies);
        }

        private async Task DeployWebResourceFileAsync(WebResourceFile webResourceFile, int current)
        {
            // --webresourceid: deploy straight to the id — no Config.json
            // mapping lookup, no name-based fetch (aP 2026-11-08).
            if (Arg.WebResourceId.HasValue)
            {
                await DeployWebResourceFileByIdAsync(webResourceFile);
                return;
            }
            if (webResourceFile.uniquename.StartsWith("/")) webResourceFile.uniquename = webResourceFile.uniquename.Substring(1);
            var fetchData = new
            {
                name = webResourceFile.uniquename,
                name2 = webResourceFile.uniquename.Substring(0, webResourceFile.uniquename.LastIndexOf('.'))
            };
            var fetchXml = $@"
<fetch>
  <entity name='webresource'>
    <attribute name='content' />
    <attribute name='webresourceid' />
    <attribute name='name' />
    <attribute name='iscustomizable' />
    <attribute name='ismanaged' />
    <filter type='or'>
      <condition attribute='name' operator='eq' value='{fetchData.name}'/>
      <condition attribute='name' operator='eq' value='{fetchData.name2}'/>";
            if (!string.IsNullOrEmpty(Arg.WebResource))
            {
                fetchXml += $@"
      <condition attribute='name' operator='like' value='%{fetchData.name}'/>";
            }
            fetchXml += $@"
    </filter>
  </entity>
</fetch>";
            XrmHelper.COUNT_RetrieveMultipleAsync++;
            var rows = await OrgServiceAsync.RetrieveMultipleAsync(new FetchExpression(fetchXml));
            var content = string.Empty;
            var webResourceId = Guid.Empty;
            if (rows.Entities.Count > 0)
            {
                if (!string.IsNullOrEmpty(Arg.WebResource) && rows.Entities.Count > 1)
                {
                    var names = rows.Entities.Select(x => x.GetAttributeValue<string>("name")).ToList();
                    SpectreLog.ActionError($"Found multiple web resources matching '{Arg.WebResource}': {string.Join(", ", names)}. Please specify the exact name using --webresource");
                    return;
                }

                if (rows.Entities.Count == 1 || !string.IsNullOrEmpty(Arg.WebResource))
                {
                    var entity = rows.Entities[0];
                    var ismanaged = entity.GetAttributeValue<bool?>("ismanaged");
                    var iscustomizable = entity.GetAttributeValue<BooleanManagedProperty>("iscustomizable");
                    if (ismanaged.HasValue && ismanaged.Value == true)
                    {
                        if (iscustomizable?.Value == false)
                        {
                            SpectreLog.ActionError($"Update webresource failed because the setting webresource.iscustomizable = false - {webResourceFile.uniquename}");
                            return;
                        }
                    }
                    webResourceId = entity.Id;
                    content = entity?["content"]?.ToString();
                    webResourceFile.uniquename = entity.GetAttributeValue<string>("name"); // ensure exact name from server
                    SetWebResourceManagedState(webResourceFile, ismanaged ?? false);
                }
                else
                {
                    foreach (var entity in rows.Entities)
                    {
                        if (entity.GetAttributeValue<string>("name") != fetchData.name) continue;
                        var ismanaged = entity.GetAttributeValue<bool?>("ismanaged");
                        var iscustomizable = entity.GetAttributeValue<BooleanManagedProperty>("iscustomizable");
                        if (ismanaged.HasValue && ismanaged.Value == true)
                        {
                            if (iscustomizable?.Value == false)
                            {
                                SpectreLog.ActionError($"Update webresource failed because the setting webresource.iscustomizable = false - {webResourceFile.uniquename}");
                                return;
                            }
                        }
                        webResourceId = entity.Id;
                        content = entity?["content"]?.ToString();
                        webResourceFile.uniquename = entity.GetAttributeValue<string>("name");
                        SetWebResourceManagedState(webResourceFile, ismanaged ?? false);
                        break;
                    }
                }
            }
            await DeployResolvedWebResourceAsync(
                webResourceFile, webResourceId, content,
                addToSolution: !(!string.IsNullOrEmpty(Arg.File) && !string.IsNullOrEmpty(Arg.WebResource)));
        }

        /// <summary>
        /// --webresourceid fast path: one Retrieve by id, no name lookup.
        /// The id must exist — deploying by id never creates a new record.
        /// </summary>
        private async Task DeployWebResourceFileByIdAsync(WebResourceFile webResourceFile)
        {
            XrmHelper.COUNT_RetrieveAsync++;
            var entity = await OrgServiceAsync.RetrieveAsync(
                "webresource", Arg.WebResourceId.Value,
                new ColumnSet("content", "name", "iscustomizable", "ismanaged"));
            if (entity == null)
            {
                SpectreLog.ActionError($"Web resource not found: {Arg.WebResourceId.Value}");
                return;
            }
            var ismanaged = entity.GetAttributeValue<bool?>("ismanaged");
            var iscustomizable = entity.GetAttributeValue<BooleanManagedProperty>("iscustomizable");
            if (ismanaged.HasValue && ismanaged.Value == true && iscustomizable?.Value == false)
            {
                SpectreLog.ActionError($"Update webresource failed because the setting webresource.iscustomizable = false - {webResourceFile.uniquename}");
                return;
            }
            var serverName = entity.GetAttributeValue<string>("name");
            if (!string.IsNullOrEmpty(serverName)) webResourceFile.uniquename = serverName;
            SetWebResourceManagedState(webResourceFile, ismanaged ?? false);
            await DeployResolvedWebResourceAsync(
                webResourceFile, entity.Id, entity.GetAttributeValue<string>("content"),
                addToSolution: false);
        }

        private async Task DeployResolvedWebResourceAsync(WebResourceFile webResourceFile, Guid webResourceId, string content, bool addToSolution)
        {
            var fileContent = Convert.ToBase64String(await FileHelper.ReadAllBytesAsync(webResourceFile.file));
            if (fileContent == content)
            {
                SpectreLog.ActionWithLevel0(CliAction.DO_NOTHING, webResourceFile.file.Substring(CurrentDirectory.Length + 1));
                if (addToSolution)
                {
                    await AddWebResourceToSolutionAsync(new Entity("webresource")
                    {
                        ["name"] = webResourceFile.uniquename,
                        ["webresourceid"] = webResourceId
                    });
                }
                AddWebResourceMapping(webResourceFile, webResourceId);
            }
            else
            {
                var webResource = new Entity("webresource")
                {
                    ["name"] = webResourceFile.uniquename,
                    ["displayname"] = webResourceFile.displayname,
                    ["description"] = webResourceFile.version,
                    ["content"] = fileContent
                };
                var webResourceFileInfo = new FileInfo(webResourceFile.file);
                var fileType = WebResourceWebResourceType.ScriptJScript;
                switch (webResourceFileInfo.Extension.ToLower().TrimStart('.'))
                {
                    case "html":
                    case "htm":
                        fileType = WebResourceWebResourceType.WebpageHtml;
                        break;
                    case "js":
                        fileType = WebResourceWebResourceType.ScriptJScript;
                        break;
                    case "png":
                        fileType = WebResourceWebResourceType.PngFormat;
                        break;
                    case "gif":
                        fileType = WebResourceWebResourceType.GifFormat;
                        break;
                    case "jpg":
                    case "jpeg":
                        fileType = WebResourceWebResourceType.JpgFormat;
                        break;
                    case "css":
                        fileType = WebResourceWebResourceType.StyleSheetCss;
                        break;
                    case "ico":
                        fileType = WebResourceWebResourceType.IcoFormat;
                        break;
                    case "xml":
                        fileType = WebResourceWebResourceType.DataXml;
                        break;
                    case "xsl":
                    case "xslt":
                        fileType = WebResourceWebResourceType.StyleSheetXsl;
                        break;
                    case "xap":
                        fileType = WebResourceWebResourceType.SilverlightXap;
                        break;
                    case "resx":
                        fileType = WebResourceWebResourceType.StringResx;
                        break;
                    case "svg":
                        fileType = WebResourceWebResourceType.SvgFormat;
                        break;
                }
                webResource["webresourcetype"] = new OptionSetValue((int)fileType);
                if (fileType == WebResourceWebResourceType.StringResx)
                {
                    var fileName = webResourceFileInfo.Name.Substring(0, webResourceFileInfo.Name.Length - webResourceFileInfo.Extension.Length);
                    var arr = fileName.Split(".".ToCharArray());
                    if (int.TryParse(arr[arr.Length - 1], out var languagecode))
                    {
                        var req = new RetrieveProvisionedLanguagesRequest();
                        XrmHelper.COUNT_ExecuteAsync++;
                        var res = (RetrieveProvisionedLanguagesResponse)await OrgServiceAsync.ExecuteAsync(req);
                        if (res.RetrieveProvisionedLanguages.Contains(languagecode))
                            webResource["languagecode"] = languagecode;
                        else
                        {
                            throw new Exception($"Language code not found: {languagecode}");
                        }
                    }
                }
                if (webResourceId == Guid.Empty)
                {
                    SpectreLog.ActionWithLevel0(CliAction.CREATED, $"{webResourceFile.uniquename} = {webResourceFile.file.Substring(CurrentDirectory.Length + 1)}");
                    XrmHelper.COUNT_CreateAsync++;
                    webResourceId = await OrgServiceAsync.CreateAsync(webResource);
                    webResource["webresourceid"] = webResourceId;
                }
                else
                {
                    webResource["webresourceid"] = webResourceId;
                    SpectreLog.ActionWithLevel0(CliAction.UPDATED, $"{webResourceFile.uniquename} = {webResourceFile.file.Substring(CurrentDirectory.Length + 1)}");
                    XrmHelper.COUNT_UpdateAsync++;
                    await OrgServiceAsync.UpdateAsync(webResource);
                }
                WebResourcesToPublish.Add(webResourceId);
                if (addToSolution)
                {
                    await AddWebResourceToSolutionAsync(webResource);
                }
                AddWebResourceMapping(webResourceFile, webResourceId);
            }
        }

        private void AddWebResourceMapping(WebResourceFile webResourceFile, Guid webResourceId)
        {
            if (webResourceId == Guid.Empty) return;

            var mapping = new DeployWebResource
            {
                File = GetConfigFileValue(webResourceFile.file),
                WebResource = webResourceFile.uniquename,
                WebResourceId = webResourceId,
                IsManaged = GetWebResourceManagedState(webResourceFile),
                SolutionUniqueName = string.IsNullOrWhiteSpace(Json?.solution) ? null : Json.solution
            };

            var found = DeployedWebResourceMappings.FirstOrDefault(x =>
                string.Equals(x.File, mapping.File, StringComparison.OrdinalIgnoreCase));
            if (found == null)
            {
                DeployedWebResourceMappings.Add(mapping);
                return;
            }

            found.WebResource = mapping.WebResource;
            found.WebResourceId = mapping.WebResourceId;
            found.IsManaged = mapping.IsManaged;
            found.SolutionUniqueName = mapping.SolutionUniqueName;
        }

        private async Task SaveWebResourceMappingsAsync()
        {
            if (DeployedWebResourceMappings.Count == 0) return;

            var configFile = Path.Combine(GetConfigDirectory(), Const.DynamicsCrmDevKitConfigJson);
            var configJson = new ConfigJson();
            if (File.Exists(configFile))
            {
                configJson = JsonHelper.Deserialize<ConfigJson>(await FileHelper.ReadAllTextAsync(configFile)) ?? new ConfigJson();
            }

            configJson.WebResources ??= [];
            configJson.CustomTemplates ??= [];

            foreach (var mapping in DeployedWebResourceMappings)
            {
                var found = configJson.WebResources.FirstOrDefault(x =>
                    string.Equals(x?.File, mapping.File, StringComparison.OrdinalIgnoreCase));
                if (found == null)
                {
                    configJson.WebResources.Add(mapping);
                    continue;
                }

                found.WebResource = mapping.WebResource;
                found.WebResourceId = mapping.WebResourceId;
                found.IsManaged = mapping.IsManaged;
                found.SolutionUniqueName = mapping.SolutionUniqueName;
            }

            configJson.WebResources = [.. configJson.WebResources.OrderBy(x => x.File)];
            var json = JsonHelper.FormatJson(JsonHelper.Serialize(configJson));
            await FileHelper.ForceWriteAllTextAsync(configFile, json);
            SpectreLog.ActionWithLevel0(CliAction.UPDATED, Const.DynamicsCrmDevKitConfigJson);
        }

        private void SetWebResourceManagedState(WebResourceFile webResourceFile, bool isManaged)
        {
            WebResourceManagedState[webResourceFile.file] = isManaged;
        }

        private bool GetWebResourceManagedState(WebResourceFile webResourceFile)
        {
            return WebResourceManagedState.TryGetValue(webResourceFile.file, out var isManaged) && isManaged;
        }

        private string GetConfigDirectory()
        {
            return GetConfigDirectory(Arg.JsonResolvedDirectory, CurrentDirectory, Arg.File);
        }

        internal static string GetConfigDirectory(string jsonResolvedDirectory, string currentDirectory, string filePath = null)
        {
            var dir = string.IsNullOrEmpty(jsonResolvedDirectory) ? currentDirectory : jsonResolvedDirectory;
            if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, Const.DynamicsCrmDevKitConfigJson)))
            {
                return dir;
            }

            if (!string.IsNullOrEmpty(dir))
            {
                for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
                {
                    if (File.Exists(Path.Combine(d.FullName, Const.DynamicsCrmDevKitConfigJson)))
                    {
                        return d.FullName;
                    }
                }
            }

            if (!string.IsNullOrEmpty(filePath))
            {
                var fileDir = Path.GetDirectoryName(Path.GetFullPath(filePath));
                for (var d = new DirectoryInfo(fileDir); d != null; d = d.Parent)
                {
                    if (File.Exists(Path.Combine(d.FullName, Const.DynamicsCrmDevKitConfigJson)))
                    {
                        return d.FullName;
                    }
                }
            }

            return dir;
        }

        private string GetConfigFileValue(string file)
        {
            return GetConfigFileValue(file, GetConfigDirectory());
        }

        internal static string GetConfigFileValue(string file, string configDirectory)
        {
            var fullFile = Path.GetFullPath(file);
            var relative = Path.GetRelativePath(configDirectory, fullFile);
            if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
            {
                return "\\" + relative.Replace("/", "\\");
            }

            return fullFile;
        }

        private DeployWebResource GetWebResourceMapping(string file)
        {
            return GetWebResourceMapping(file, GetConfigDirectory(), Arg.File);
        }

        internal static DeployWebResource GetWebResourceMapping(string file, string configDirectory, string sourceFile = null)
        {
            if (string.IsNullOrEmpty(configDirectory)) return null;
            var configFile = Path.Combine(configDirectory, Const.DynamicsCrmDevKitConfigJson);
            if (!File.Exists(configFile)) return null;

            try
            {
                var configJson = JsonHelper.Deserialize<ConfigJson>(File.ReadAllText(configFile));
                if (configJson?.WebResources == null || configJson.WebResources.Count == 0) return null;

                var fullFile = Path.GetFullPath(file);
                var fileValue = GetConfigFileValue(fullFile, configDirectory);

                // 1. Exact match by relative file value (e.g. "\Abiz.WebResourceTs\build\ab_SalesLine.js") or full path
                var found = configJson.WebResources.FirstOrDefault(x =>
                    string.Equals(x?.File, fileValue, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(x?.File, fullFile, StringComparison.OrdinalIgnoreCase));
                if (found != null) return found;

                // 2. If sourceFile or file is TypeScript, check built JavaScript candidates
                var tsFile = !string.IsNullOrEmpty(sourceFile) ? sourceFile : file;
                if (TypeScriptBuildPathHelper.IsDeployableTypeScript(tsFile))
                {
                    var projectRoot = TypeScriptBuildPathHelper.FindProjectRoot(tsFile);
                    if (!string.IsNullOrEmpty(projectRoot))
                    {
                        var candidates = TypeScriptBuildPathHelper.GetBuiltJavaScriptCandidates(tsFile, projectRoot);
                        foreach (var candidate in candidates)
                        {
                            var candidateValue = GetConfigFileValue(candidate, configDirectory);
                            found = configJson.WebResources.FirstOrDefault(x =>
                                string.Equals(x?.File, candidateValue, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(x?.File, candidate, StringComparison.OrdinalIgnoreCase));
                            if (found != null) return found;
                        }
                    }
                }

                // 3. Fallback: match by filename without extension
                var fileNameWithoutExt = Path.GetFileNameWithoutExtension(file.Replace('\\', '/'));
                found = configJson.WebResources.FirstOrDefault(x =>
                    !string.IsNullOrEmpty(x?.File) &&
                    Path.GetFileNameWithoutExtension(x.File.Replace('\\', '/')).Equals(fileNameWithoutExt, StringComparison.OrdinalIgnoreCase));
                if (found != null) return found;

                // 4. Fallback: match if WebResource name contains fileNameWithoutExt
                return configJson.WebResources.FirstOrDefault(x =>
                    !string.IsNullOrEmpty(x?.WebResource) &&
                    (x.WebResource.EndsWith("/" + fileNameWithoutExt + ".js", StringComparison.OrdinalIgnoreCase) ||
                     x.WebResource.EndsWith("/" + fileNameWithoutExt + ".ts", StringComparison.OrdinalIgnoreCase)));
            }
            catch
            {
                return null;
            }
        }

        private async Task AddWebResourceToSolutionAsync(Entity webResource)
        {
            var fetchData = new
            {
                objectid = Guid.Parse(webResource["webresourceid"].ToString()),
                componenttype = 61,
                uniquename = Json.solution
            };
            var fetchXml = $@"
<fetch>
  <entity name='solutioncomponent'>
    <attribute name='solutioncomponentid' />
    <filter type='and'>
      <condition attribute='objectid' operator='eq' value='{fetchData.objectid}'/>
      <condition attribute='componenttype' operator='eq' value='{fetchData.componenttype}'/>
    </filter>
    <link-entity name='solution' from='solutionid' to='solutionid'>
      <filter type='and'>
        <condition attribute='uniquename' operator='eq' value='{fetchData.uniquename}'/>
      </filter>
    </link-entity>
  </entity>
</fetch>";
            XrmHelper.COUNT_RetrieveMultipleAsync++;
            var rows = await OrgServiceAsync.RetrieveMultipleAsync(new FetchExpression(fetchXml));
            if (rows.Entities.Count != 0) return;
            var request = new AddSolutionComponentRequest
            {
                AddRequiredComponents = true,
                ComponentType = 61,
                ComponentId = Guid.Parse(webResource["webresourceid"].ToString()),
                SolutionUniqueName = Json.solution
            };
            SpectreLog.ActionWithLevel3(CliAction.ADDED, $"{webResource["name"]}", "to solution:", Json.solution);
            XrmHelper.COUNT_ExecuteAsync++;
            await OrgServiceAsync.ExecuteAsync(request);
        }

        private bool? _isSupportWebResourceDependency = (bool?)null;
        private async Task<bool> IsSupportWebResourceDependencyAsync()
        {
            if (_isSupportWebResourceDependency != null) return _isSupportWebResourceDependency.Value;
            var request = new RetrieveVersionRequest();
            XrmHelper.COUNT_ExecuteAsync++;
            var response = (RetrieveVersionResponse)await OrgServiceAsync.ExecuteAsync(request);
            var version = new Version(response.Version);
            _isSupportWebResourceDependency = version >= new Version("9.0");
            return _isSupportWebResourceDependency.Value;
        }

        private List<Dependency> _dependencies = null;
        private async Task<List<Dependency>> GetDependenciesAsync()
        {
            if (!string.IsNullOrEmpty(Arg.File)) return []; // Bypass for single file deploy

            if (_dependencies != null) return _dependencies;
            _dependencies = [];
            var dependencies = await TransformPatternAsync(Json.dependencies, WebResourceFiles);
            foreach (var dependency in dependencies)
            {
                foreach (var webResource in dependency.webresources)
                {
                    var found = _dependencies.FirstOrDefault(d => d.webresources.Contains(webResource));
                    if (found == null)
                    {
                        _dependencies.Add(new Dependency
                        {
                            webresources = [webResource],
                            dependencies = dependency.dependencies
                        });
                    }
                    else
                    {
                        var temp = new List<string>(found.dependencies);
                        temp.AddRange(dependency.dependencies);
                        found.dependencies = temp;
                    }
                }
            }
            return _dependencies;
        }

        private List<WebResourceFile> _webResourceFiles = null;
        internal Func<string, string, string, int> TypeScriptBuildRunner { get; set; }

        private static int RunTypeScriptBuild(string projectRoot, string buildMode, string fileNameWithoutExtension)
        {
            var isWindows = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows);
            var process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = isWindows ? "cmd.exe" : "/bin/sh",
                    Arguments = isWindows
                        ? $"/c chcp 65001 >nul && npm run {buildMode} {fileNameWithoutExtension}"
                        : $"-c \"npm run {buildMode} {fileNameWithoutExtension}\"",
                    WorkingDirectory = projectRoot,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8,
                    StandardErrorEncoding = System.Text.Encoding.UTF8
                }
            };
            process.OutputDataReceived += (s, ev) => { if (!string.IsNullOrEmpty(ev.Data)) SpectreLog.ActionWithLevel3(ev.Data); };
            process.ErrorDataReceived += (s, ev) => { if (!string.IsNullOrEmpty(ev.Data)) SpectreLog.ActionWithLevel3($"[STDERR] {ev.Data}"); };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();
            return process.ExitCode;
        }

        private List<WebResourceFile> WebResourceFiles
        {
            get
            {
                if (_webResourceFiles != null) return _webResourceFiles;
                _webResourceFiles = [];

                if (!string.IsNullOrEmpty(Arg.File))
                {
                    var file = Path.GetFullPath(Arg.File);
                    if (file.EndsWith(".ts", StringComparison.OrdinalIgnoreCase))
                    {
                        var buildMode = string.Equals(Arg.Build?.Trim(), "release", StringComparison.OrdinalIgnoreCase) ? "release" : "debug";
                        SpectreLog.ActionWithLevel0($"Auto-redirecting input from .ts to compiled .js file ({buildMode})...");

                        var projectRoot = TypeScriptBuildPathHelper.FindProjectRoot(file);
                        if (!string.IsNullOrEmpty(projectRoot))
                        {
                            var exitCode = (TypeScriptBuildRunner ?? RunTypeScriptBuild)(projectRoot, buildMode, Path.GetFileNameWithoutExtension(file));
                            if (exitCode != 0)
                            {
                                SpectreLog.ActionError($"TypeScript build failed. Please check your TypeScript code.");
                                return _webResourceFiles; // return empty
                            }

                            file = TypeScriptBuildPathHelper.ResolveBuiltJavaScriptFile(file, projectRoot)
                                ?? Path.Combine(projectRoot, "build", Path.GetFileNameWithoutExtension(file) + ".js");
                        }
                        else
                        {
                            file = file.Substring(0, file.Length - 3) + ".js"; // Legacy fallback
                        }

                        if (!System.IO.File.Exists(file))
                        {
                            SpectreLog.ActionError($"Compiled JS file not found: {file}. Please ensure your TypeScript compiles successfully before deploying.");
                            return _webResourceFiles; // return empty
                        }
                    }

                    var uniquename = Arg.WebResource;
                    if (string.IsNullOrEmpty(uniquename) && !Arg.WebResourceId.HasValue)
                    {
                        var mapping = GetWebResourceMapping(file);
                        if (mapping != null && !string.IsNullOrEmpty(mapping.WebResource))
                        {
                            uniquename = mapping.WebResource;
                        }
                    }

                    var sep = Path.DirectorySeparatorChar;
                    var normalizedRootFolder = (Json?.rootfolder ?? string.Empty).TrimStart('\\', '/').Replace('\\', sep).Replace('/', sep);
                    var rootPath = Path.Combine(CurrentDirectory, normalizedRootFolder).TrimEnd(sep) + sep;
                    if (string.IsNullOrEmpty(uniquename) && !Arg.WebResourceId.HasValue)
                    {
                        var normalizedFile = file.Replace('\\', sep).Replace('/', sep);
                        if (!string.IsNullOrEmpty(Json?.rootfolder) && normalizedFile.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase))
                        {
                            var name = normalizedFile.Substring(rootPath.Length).Replace('\\', '/').Replace(sep, '/');
                            if (!string.IsNullOrEmpty(SolutionPrefix) && !name.StartsWith(SolutionPrefix))
                                name = SolutionPrefix + "/" + name;
                            uniquename = name;
                        }
                        else
                        {
                            SpectreLog.ActionError($"File '{file}' is not under rootfolder. Please provide --webresource explicitly.");
                            return _webResourceFiles;
                        }
                    }
                    if (string.IsNullOrEmpty(uniquename) && Arg.WebResourceId.HasValue)
                    {
                        // Placeholder only — DeployWebResourceFileByIdAsync replaces
                        // it with the exact server name from the id.
                        uniquename = Path.GetFileName(file);
                    }
                    var webResourceFile = new WebResourceFile
                    {
                        file = file,
                        version = Arg.Version,
                        uniquename = uniquename,
                        displayname = uniquename
                    };
                    if (IsSupportedExtensions(file))
                    {
                        _webResourceFiles.Add(webResourceFile);
                    }
                    return _webResourceFiles;
                }

                var dirSep = Path.DirectorySeparatorChar;
                var rootBase = Path.Combine(CurrentDirectory, (Json.rootfolder ?? string.Empty).TrimStart('\\', '/').Replace('\\', dirSep).Replace('/', dirSep)).TrimEnd(dirSep) + dirSep;
                var includeFiles = new List<string>();
                foreach (var pattern in Json.includefiles)
                {
                    var normPattern = (pattern ?? string.Empty).TrimStart('\\', '/').Replace('\\', dirSep).Replace('/', dirSep);
                    var filePattern = Path.Combine(rootBase, normPattern);
                    includeFiles.AddRange(GetFiles(filePattern));
                }
                includeFiles = [.. includeFiles.Distinct()];
                var excludeFiles = new List<string>();
                foreach (var pattern in Json.excludefiles)
                {
                    var normPattern = (pattern ?? string.Empty).TrimStart('\\', '/').Replace('\\', dirSep).Replace('/', dirSep);
                    var filePattern = Path.Combine(rootBase, normPattern);
                    excludeFiles.AddRange(GetFiles(filePattern));
                }
                var files = includeFiles.Where(file => !excludeFiles.Contains(file)).ToList();
                foreach (var file in files)
                {
                    var name = file
                        .Substring(rootBase.Length)
                        .Replace('\\', '/')
                        .Replace(dirSep, '/');
                    if (!name.StartsWith(SolutionPrefix))
                        name = SolutionPrefix + "/" + name;
                    var webResourceFile = new WebResourceFile
                    {
                        file = file,
                        version = Arg.Version,
                        uniquename = name,
                        displayname = name
                    };
                    _webResourceFiles.Add(webResourceFile);
                }
                _webResourceFiles = [.. _webResourceFiles.Where(i => IsSupportedExtensions(i.file)).OrderBy(x => x.uniquename)];
                return _webResourceFiles;
            }
        }

        private bool IsSupportedExtensions(string fileName)
        {
            var list = new List<string> { ".html", ".htm", ".js", ".png", ".gif", ".jpg", ".jpeg", ".css", ".ico", ".xml", ".xsl", ".xslt", ".xap", ".resx", ".svg" };
            foreach (var item in list)
                if (fileName.EndsWith(item)) return true;
            return false;
        }

        private IEnumerable<string> GetFiles(string filePattern)
        {
            var sep = Path.DirectorySeparatorChar;
            var normalized = filePattern.Replace('\\', sep).Replace('/', sep);
            var lastSep = normalized.LastIndexOf(sep);
            if (lastSep < 0) return [];
            var folder = normalized.Substring(0, lastSep);
            var pattern = normalized.Substring(lastSep + 1);
            if (!pattern.Contains("**")) return Directory.Exists(folder) ? [.. Directory.GetFiles(folder, pattern, SearchOption.TopDirectoryOnly)] : [];
            pattern = pattern.Replace("**", "*");
            if (!Directory.Exists(folder)) return [];
            return [.. Directory.GetFiles(folder, pattern, SearchOption.AllDirectories)];
        }

        private async Task<List<Dependency>> TransformPatternAsync(IEnumerable<Dependency> dependencies, IEnumerable<WebResourceFile> webResourceFiles)
        {
            var list = new List<Dependency>();
            var forms = webResourceFiles
                .Where(w => w.file.EndsWith(".form.js"))
                .Select(s => Path.GetFileName(s.file))
                .Select(s => s.Substring(0, s.Length - ".form.js".Length))
                .ToList();
            var webApis = webResourceFiles
                .Where(w => w.file.EndsWith(".webapi.js"))
                .Select(s => Path.GetFileName(s.file))
                .Select(s => s.Substring(0, s.Length - ".webapi.js".Length))
                .ToList();
            var entities = forms.Concat(webApis).Distinct().ToList();
            if (entities.Count == 0)
            {
                using (var cancellationTokenSource = new CancellationTokenSource())
                {
                    var waitingTask = Task.Run(() => SpectreLog.WaitingWithCancellation("Reading entities Metadata ", cancellationTokenSource.Token), cancellationTokenSource.Token);
                    try
                    {
                        var allEntities = await Metadata.GetAllEntitiesSchemaAsync(Microsoft.Xrm.Sdk.Metadata.EntityFilters.Entity);
                        foreach (var webResourceFile in webResourceFiles)
                        {
                            var fInfo = new FileInfo(webResourceFile.file);
                            var entity = allEntities.FirstOrDefault(x => x == fInfo.Name.Substring(0, fInfo.Name.Length - fInfo.Extension.Length));
                            if (entity != null)
                            {
                                entities.Add(entity);
                            }
                        }
                    }
                    finally
                    {
                        cancellationTokenSource.Cancel();
                        try
                        {
                            await waitingTask;
                        }
                        catch (OperationCanceledException)
                        {
                        }
                    }
                }
                SpectreLog.WriteLine();
            }
            foreach (var dependency in dependencies)
            {
                if (!dependency.webresources.Any(w => w.Contains("[entity]")) &&
                   !dependency.dependencies.Any(w => w.Contains("[entity]")))
                {
                    list.Add(dependency);
                }
                else
                {
                    foreach (var entity in entities)
                    {
                        list.Add(new Dependency
                        {
                            dependencies = [.. dependency.dependencies.Select(s => s.Replace("[entity]", entity))],
                            webresources = [.. dependency.webresources.Select(s => s.Replace("[entity]", entity))],
                        });
                    }
                }
            }
            return list;
        }

        public async Task RunAsync()
        {
            SpectreLog.ActionWithLevel0("START");
            SpectreLog.WriteLine();
            if (await IsValidAsync())
            {
                if (WebResourceFiles.Count == 0)
                {
                    SpectreLog.ActionError("Not found any webresource files to deploy");
                }
                else
                {
                    await DeployWebResourceFilesAsync();
                }
            }
            SpectreLog.WriteRequestCounts();
            SpectreLog.WriteLine();
            SpectreLog.ActionWithLevel0("END");
        }
    }
}
