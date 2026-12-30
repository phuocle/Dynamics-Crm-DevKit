using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.PowerPlatform.Dataverse.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp
{
    public class McpServerHost
    {
        private readonly ServiceClient _serviceClient;
        private readonly IMcpConnectionResolver _connections;

        public McpServerHost(ServiceClient serviceClient)
        {
            _serviceClient = serviceClient;
        }

        internal McpServerHost(IMcpConnectionResolver connections)
        {
            _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        }

        internal McpServerHost(ServiceClient serviceClient, IMcpConnectionResolver connections) : this(serviceClient)
        {
            _connections = connections;
        }

        private const string DefaultServerName = "DynamicsCrm.DevKit";
        private const string EmbeddedIconResourceName = "DynamicsCrm.DevKit.Cli.icon.png";
        private static readonly Lazy<string> IconDataUri = new(LoadIconDataUri);

        // Tools permanently disabled (set = type names using nameof() for compile-time safety)
        internal static readonly HashSet<string> DisabledToolSet = new()
        {
        };

        // Maps disabled tool type name → associated resource names (Name from [McpServerResource(Name=...)])
        internal static readonly Dictionary<string, string[]> ToolResourceMap = new()
        {
            [nameof(Tools.QueryDataTool)] = new[] { "fetchxml_schema" },
            [nameof(Tools.ManageUiTool)] = new[] { "formxml_schema", "layoutxml_schema", "dialogxml_schema" },
        };

        public async Task RunAsync(bool dryRun = false, string instanceName = null,
            Guid? impersonatedUserId = null, string impersonatedUserDisplay = null,
            string envGroup = null, string connectionSource = null, bool usedFallback = false)
        {
            var tools = GetToolCatalog();
            var prompts = GetPromptCatalog();

            var builder = Host.CreateEmptyApplicationBuilder(settings: null);

            builder.Logging.AddConsole(options =>
            {
                options.LogToStandardErrorThreshold = Microsoft.Extensions.Logging.LogLevel.Trace;
            });

            if (_connections == null)
                RegisterSharedServices(builder.Services, _serviceClient, dryRun, impersonatedUserDisplay);
            else if (_serviceClient == null)
            {
                // Lazy startup mode: do NOT connect to Dataverse before serving initialize/tools/prompts/resources.
                // Every Dataverse tool resolves its connection on demand through IMcpConnectionResolver.
                builder.Services.AddSingleton(_connections);
            }
            else
            {
                var startup = await _connections.ResolveAsync(null, System.Threading.CancellationToken.None);
                // Externally owned instances: only the registry disposes connected clients.
                builder.Services.AddSingleton(_connections);
                builder.Services.AddSingleton(startup.Client);
                builder.Services.AddSingleton(startup.OrgService);
                builder.Services.AddSingleton(startup.OrgServiceAsync);
                builder.Services.AddSingleton(startup.Metadata);
                builder.Services.AddSingleton(startup.ConnectionInfo);
                builder.Services.AddSingleton(startup.WebApi);
                builder.Services.AddSingleton(startup.Options);
                builder.Services.AddSingleton(startup.Context);
            }

            var serverName = string.IsNullOrWhiteSpace(instanceName)
                ? DefaultServerName
                : instanceName;

            var startupGroup = _serviceClient == null
                ? _connections?.ListGroups().FirstOrDefault(g => g.IsStartupDefault)
                : null;
            var instructionUri = _serviceClient != null
                ? _serviceClient.ConnectedOrgUriActual
                : (Uri.TryCreate(startupGroup?.Url, UriKind.Absolute, out var parsedStartupUri) ? parsedStartupUri : null);

            builder.Services
                .AddMcpServer(options =>
                {
                    options.ServerInfo = new()
                    {
                        Name = serverName,
                        Version = DynamicsCrm.DevKit.Shared.Const.Version,
                        Icons = CreateServerIcons()
                    };
                    options.ServerInstructions = BuildServerInstructions(
                        serverName,
                        tools.Count,
                        instructionUri,
                        _serviceClient?.ConnectedOrgFriendlyName,
                        _serviceClient?.ConnectedOrgUniqueName,
                        _serviceClient?.ConnectedOrgVersion,
                        impersonatedUserDisplay,
                        envGroup,
                        connectionSource,
                        usedFallback,
                        prompts.Select(p => p.Name)) + BuildConnectionInstructions(_connections);
                })
                .WithStdioServerTransport()
                .WithToolsFromAssembly()
                .WithResourcesFromAssembly()
                .WithPromptsFromAssembly()
                .WithRequestFilters(filters =>
                {
                    filters.AddCallToolFilter(next => async (context, cancellationToken) =>
                    {
                        Tools.Helper.McpToolResults.ClientName = context.Server?.ClientInfo?.Name;
                        using var confirmationScope = Tools.Helper.InteractiveConfirmationContext.Begin();
                        using var progressScope = Tools.Helper.McpProgressContext.Begin(
                            context.Server, context.Params?.ProgressToken, cancellationToken);
                        return await next(context, cancellationToken).ConfigureAwait(false);
                    });
                });

            builder.Services.PostConfigure<McpServerOptions>(options => ConfigureToolCatalog(options, tools));

            using var host = builder.Build();
            await host.RunAsync();
        }

        internal static void ConfigureToolCatalog(McpServerOptions options, List<McpToolInfo> tools)
        {
            var allowedToolNames = DisabledToolSet.Count > 0
                ? tools.Select(t => t.Name).ToHashSet()
                : null;
            var disabledResourceNames = DisabledToolSet.Count > 0
                ? GetDisabledResourceNames()
                : null;

            if (options.ToolCollection != null)
            {
                if (allowedToolNames != null)
                {
                    var toRemove = options.ToolCollection
                        .Where(t => !allowedToolNames.Contains(t.ProtocolTool.Name))
                        .ToList();
                    foreach (var tool in toRemove)
                        options.ToolCollection.Remove(tool);
                }

                foreach (var tool in options.ToolCollection)
                    McpInputSchemaEnricher.Enrich(tool.ProtocolTool);
            }

            if (options.ResourceCollection != null && disabledResourceNames is { Count: > 0 })
            {
                var toRemove = options.ResourceCollection
                    .Where(r => r.ProtocolResource != null && disabledResourceNames.Contains(r.ProtocolResource.Name))
                    .ToList();
                foreach (var resource in toRemove)
                    options.ResourceCollection.Remove(resource);
            }
        }

        private static string LoadIconDataUri()
        {
            using var stream = typeof(McpServerHost).Assembly.GetManifestResourceStream(EmbeddedIconResourceName);
            if (stream == null) return null;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
        }

        internal static IList<Icon> CreateServerIcons()
        {
            var source = IconDataUri.Value;
            if (string.IsNullOrEmpty(source)) return null;
            return new List<Icon>
            {
                new Icon
                {
                    Source = source,
                    MimeType = "image/png",
                    Sizes = new[] { "128x128" }
                }
            };
        }

        internal static string BuildConnectionInstructions(IMcpConnectionResolver connections)
        {
            if (connections == null) return "";
            var groups = connections.ListGroups();
            if (groups.Count == 1 && groups[0].Alias == null)
                return groups[0].DryRun ? " | Dry-run mode: mutations blocked." : "";
            var labels = groups.Select(g => g.Env +
                (g.Alias == null ? "" : $" ({g.Alias})") +
                (g.IsStartupDefault ? " (startup)" : "") +
                (g.DryRun ? " (dry-run: mutations blocked)" : ""));
            return $" | Startup connection: {connections.StartupEnvId}. Connection groups: {string.Join(", ", labels)}. " +
                "Omit env to use the startup connection; pass an ID, alias, or default for the unnumbered group. " +
                "Call get_context(action='connections') for details. Dataverse tools accept env; read_instruction, get_context(action='connections') and get_context(action='prompts') do not.";
        }

        /// <summary>
        /// Registers the shared tool dependencies used by both the MCP stdio host
        /// (RunAsync) and the CLI invocation scope (ToolServices.CreateInvocationServices):
        /// the connected ServiceClient, its interface projections, connection info,
        /// Web API executor, and the startup execution policy with its projections.
        /// </summary>
        internal static void RegisterSharedServices(IServiceCollection services, ServiceClient serviceClient, bool dryRun, string impersonatedUserDisplay)
        {
            services.AddSingleton(serviceClient);
            services.AddSingleton(new MetadataService(serviceClient));
            // Test seams: tools depend on interfaces, not concrete ServiceClient.
            // ServiceClient implements IOrganizationService/IOrganizationServiceAsync2,
            // so production behavior is unchanged — same live instance behind each interface.
            services.AddSingleton<Microsoft.Xrm.Sdk.IOrganizationService>(sp => sp.GetRequiredService<ServiceClient>());
            services.AddSingleton<IOrganizationServiceAsync2>(sp => sp.GetRequiredService<ServiceClient>());
            services.AddSingleton<IMcpConnectionInfo>(sp => new ServiceClientConnectionInfo(sp.GetRequiredService<ServiceClient>()));
            services.AddSingleton<IWebApiExecutor>(sp => new ServiceClientWebApiExecutor(sp.GetRequiredService<ServiceClient>()));
            var executionPolicy = new McpExecutionPolicy(mutationsBlocked: dryRun, impersonatedUserDisplay: impersonatedUserDisplay);
            services.AddSingleton(executionPolicy);
            services.AddSingleton(executionPolicy.Options);
            services.AddSingleton(executionPolicy.Context);
        }

        internal static List<McpToolInfo> GetToolCatalog()
        {
            var assembly = Assembly.GetExecutingAssembly();
            var toolTypes = assembly.GetTypes()
                .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() != null
                         && !DisabledToolSet.Contains(t.Name));

            var tools = new List<McpToolInfo>();
            foreach (var type in toolTypes)
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
                {
                    var attr = method.GetCustomAttribute<McpServerToolAttribute>();
                    if (attr == null) continue;
                    var name = attr.Name ?? method.Name;
                    tools.Add(new McpToolInfo(name, attr.Title ?? name));
                }
            }

            return tools.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        }

        internal record McpToolInfo(string Name, string Title);

        internal record McpPromptInfo(string Name, string Title, string Description);

        internal static List<McpPromptInfo> GetPromptCatalog() =>
            Prompts.DevKitPromptCatalog.GetCatalog()
                .Select(p => new McpPromptInfo(p.Name, p.Title, p.Description))
                .ToList();

        internal static int GetResourceCount()
        {
            var disabledResourceNames = GetDisabledResourceNames();
            return Assembly.GetExecutingAssembly().GetTypes()
                .Where(type => type.GetCustomAttribute<McpServerResourceTypeAttribute>() != null)
                .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
                .Count(method => method.GetCustomAttribute<McpServerResourceAttribute>() is { } resource &&
                                 !disabledResourceNames.Contains(resource.Name ?? method.Name));
        }

        private static HashSet<string> GetDisabledResourceNames() => DisabledToolSet
            .Where(ToolResourceMap.ContainsKey)
            .SelectMany(typeName => ToolResourceMap[typeName])
            .ToHashSet();

        internal static string BuildPromptInstructions(IEnumerable<string> promptNames)
        {
            if (promptNames == null) return "";
            var names = promptNames
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (names.Count == 0) return "";
            return $" | Built-in MCP prompts ({names.Count}, invoke via / in chat): {string.Join(", ", names)}. " +
                "Mention relevant prompts when onboarding or when the user's request matches a built-in workflow.";
        }

        internal static string BuildServerInstructions(
            string serverName,
            int toolCount,
            Uri connectedOrgUriActual,
            string connectedOrgFriendlyName,
            string connectedOrgUniqueName,
            Version connectedOrgVersion,
            string impersonatedUserDisplay = null,
            string envGroup = null,
            string connectionSource = null,
            bool usedFallback = false,
            IEnumerable<string> promptNames = null)
        {
            var resolvedName = string.IsNullOrWhiteSpace(serverName)
                ? DefaultServerName
                : serverName;
            var fallbackGroupText = string.IsNullOrEmpty(envGroup)
                ? (usedFallback ? "default (DEVKIT_*)" : "default (DEVKIT_*; fallback not used)")
                : (usedFallback ? $"{envGroup} (DEVKIT_{envGroup}_*)" : $"{envGroup} (DEVKIT_{envGroup}_*; fallback not used)");
            var sourceText = string.IsNullOrWhiteSpace(connectionSource)
                ? (usedFallback ? "project .env" : "command-line arguments (fallback not used)")
                : connectionSource;

            var envBaseUrl = connectedOrgUriActual != null && connectedOrgUriActual.IsAbsoluteUri
                ? connectedOrgUriActual.GetLeftPart(UriPartial.Authority)
                : connectedOrgUriActual?.ToString() ?? "";

            var resolvedPrompts = promptNames ?? GetPromptCatalog().Select(p => p.Name);

            var hasLiveOrg = !string.IsNullOrEmpty(connectedOrgFriendlyName)
                || !string.IsNullOrEmpty(connectedOrgUniqueName)
                || connectedOrgVersion != null;
            var environmentSection = hasLiveOrg
                ? $"Connected to Dataverse environment: {envBaseUrl} | " +
                  $"Org: {connectedOrgFriendlyName} ({connectedOrgUniqueName}) | " +
                  $"Version: {connectedOrgVersion} | "
                : string.IsNullOrEmpty(envBaseUrl)
                    ? "Dataverse environment: connects lazily on first live Dataverse tool call | "
                    : $"Dataverse environment: {envBaseUrl} (connects lazily on first live Dataverse tool call) | ";

            return
                $"Instance: {resolvedName} | " +
                $"Fallback group: {fallbackGroupText} | " +
                $"Connection source: {sourceText} | " +
                environmentSection +
                $"Available tools: {toolCount}. " +
                "Use tools directly when inputs are clear. Never guess fields. " +
                "Only if needed, call read_instruction(name, section) with exact keys from one guide. " +
                "Choose only needed keys from one semicolon-separated group and omit any 'label=' prefix. " +
                "Batch app navigation in one operations array. Use payload.publish=false only for supported edits with draft-aware reads and known final publish targets. Never defer ribbon rebuild_cache. " +
                "Use resources/read for schema:// XML schemas." +
                BuildPromptInstructions(resolvedPrompts) +
                (string.IsNullOrEmpty(impersonatedUserDisplay)
                    ? ""
                    : $" | Impersonating: {impersonatedUserDisplay} (CallerId set server-side)");
        }
    }
}
