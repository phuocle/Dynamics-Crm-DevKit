using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class WhoAmITool : McpToolBase
    {
        internal string RoutingEnvId { get; set; } = "default";
        internal string EnvFolderName { get; set; } = "default";
        internal string _workspaceFolder { get; set; } = "";
        private readonly IOrganizationService _orgService;
        private readonly IMcpConnectionInfo _connectionInfo;
        private readonly McpExecutionContext _context;

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;

        public WhoAmITool(IOrganizationService orgService, McpExecutionContext context, IMcpConnectionInfo connectionInfo) : this(orgService, context, connectionInfo, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public WhoAmITool(IOrganizationService orgService, McpExecutionContext context, IMcpConnectionInfo connectionInfo, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
            _connectionInfo = connectionInfo;
            _context = context;
        }

        [McpServerTool(Name = "whoami", Title = "Get current user and environment info",
            Idempotent = true, Destructive = false, ReadOnly = true,
            UseStructuredContent = true, OutputSchemaType = typeof(WhoAmIResult)),
        Description(
            "Return the connected Dataverse identity, organization, direct roles, and DevKit runtime evidence.\n\n" +
            "WHEN TO USE:\n" +
            "- Verify the active environment and user before reading or changing data\n" +
            "- Verify MCP process version, build timestamp, assembly path, and SHA after reinstall\n\n" +
            "RELATED TOOLS:\n" +
            "- query_data(mode='fetchxml') → query records with the returned userId\n" +
            "- manage_admin(resource='role') → inspect role definitions and assignments")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default,
            McpServer server = null)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, async conn =>
            {
                var workspaceFolder = await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false);
                var worker = new WhoAmITool(conn.OrgService, conn.Context, conn.ConnectionInfo)
                {
                    RoutingEnvId = conn.EnvId,
                    EnvFolderName = conn.EnvFolderName,
                    _workspaceFolder = workspaceFolder
                };
                return worker.whoami();
            }, cancellationToken);
        }

        public CallToolResult whoami()
        {
            try
            {
                var response = (WhoAmIResponse)_orgService.Execute(new WhoAmIRequest());
                // ConnectedOrgVersion can still contain the SDK's 9.0.0.0 placeholder
                // on a freshly opened lazy connection. Ask the selected organization
                // directly so even the first response contains its actual version.
                var version = (RetrieveVersionResponse)_orgService.Execute(new RetrieveVersionRequest());

                var structured = new WhoAmIResult
                {
                    Env = RoutingEnvId,
                    DryRun = _context?.MutationsBlocked ?? false,
                    UserId = response.UserId.ToString(),
                    BusinessUnitId = response.BusinessUnitId.ToString(),
                    OrganizationId = response.OrganizationId.ToString(),
                    EnvironmentUrl = GetBaseUrl(_connectionInfo.ConnectedOrgUri),
                    Version = version.Version,
                    OrgFriendlyName = _connectionInfo.ConnectedOrgFriendlyName,
                    OrgUniqueName = _connectionInfo.ConnectedOrgUniqueName,
                    TenantId = _connectionInfo.TenantId.ToString(),
                    EnvironmentId = _connectionInfo.EnvironmentId.ToString(),
                    DevKit = BuildDevKitRuntimeInfo()
                };

                // User details
                PopulateUserDetails(structured, response.UserId);

                // Organization details
                PopulateOrgDetails(structured);

                // Security roles
                PopulateRoles(structured, response.UserId);

                // Impersonation info (from session policy, not from AI)
                if (_context?.ImpersonatedUser != null)
                    structured.ImpersonatedUser = _context.ImpersonatedUser;

                // Empty lists carry no meaning here; serialize as absent, not [].
                if (structured.Roles?.Count == 0) structured.Roles = null;
                if (structured.Warnings?.Count == 0) structured.Warnings = null;

                var envFolder = !string.IsNullOrWhiteSpace(EnvFolderName) ? EnvFolderName : RoutingEnvId;
                DevKitWorkspaceHelper.EnsureEnvironmentReadme(
                    _workspaceFolder,
                    envFolder,
                    structured.EnvironmentUrl,
                    structured.OrgFriendlyName,
                    structured.OrgUniqueName,
                    structured.Version,
                    structured.FullName ?? structured.DomainName ?? structured.Email,
                    structured.UserId,
                    structured.EnvironmentId,
                    structured.TenantId);

                // Build compact text
                var text = BuildCompactText(structured);

                return Success(text, structured);
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private void PopulateUserDetails(WhoAmIResult result, Guid userId)
        {
            var user = _orgService.Retrieve("systemuser", userId,
                new ColumnSet("fullname", "domainname", "internalemailaddress"));
            result.FullName = NullIfEmpty(user.GetAttributeValue<string>("fullname"));
            result.DomainName = NullIfEmpty(user.GetAttributeValue<string>("domainname"));
            result.Email = NullIfEmpty(user.GetAttributeValue<string>("internalemailaddress"));
        }

        private void PopulateOrgDetails(WhoAmIResult result)
        {
            var query = new QueryExpression("organization")
            {
                ColumnSet = new ColumnSet(
                    "name", "languagecode", "basecurrencyid",
                    "fiscalcalendarstart", "isauditenabled"),
                TopCount = 1
            };

            var qResult = _orgService.RetrieveMultiple(query);
            if (qResult.Entities.Count == 0) return;

            var org = qResult.Entities[0];

            var languageCode = org.GetAttributeValue<int?>("languagecode");
            if (languageCode.HasValue)
                result.Language = $"{languageCode} ({GetLanguageName(languageCode.Value)})";

            var currency = org.GetAttributeValue<EntityReference>("basecurrencyid");
            if (currency != null)
                result.Currency = currency.Name ?? currency.Id.ToString();

            var fiscalStart = org.GetAttributeValue<DateTime?>("fiscalcalendarstart");
            if (fiscalStart.HasValue)
                result.FiscalStart = fiscalStart.Value.ToString("yyyy-MM-dd");

            result.AuditEnabled = org.GetAttributeValue<bool?>("isauditenabled");
        }

        private void PopulateRoles(WhoAmIResult result, Guid userId)
        {
            var fetchXml = $@"
                <fetch>
                    <entity name='role'>
                        <attribute name='name'/>
                        <attribute name='roleid'/>
                        <link-entity name='systemuserroles' from='roleid' to='roleid'>
                            <filter>
                                <condition attribute='systemuserid' operator='eq' value='{userId}'/>
                            </filter>
                        </link-entity>
                        <order attribute='name'/>
                    </entity>
                </fetch>";

            var qResult = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            if (qResult.Entities.Count == 0) return;

            var roles = new List<Models.RoleInfo>(qResult.Entities.Count);
            foreach (var role in qResult.Entities)
            {
                var name = role.GetAttributeValue<string>("name") ?? "";
                var roleId = role.GetAttributeValue<Guid>("roleid");
                if (!string.IsNullOrEmpty(name))
                    roles.Add(new Models.RoleInfo { Name = name, RoleId = roleId.ToString() });
            }
            result.Roles = roles;
        }

        private static string BuildCompactText(WhoAmIResult r)
        {
            var identity = !string.IsNullOrEmpty(r.FullName)
                ? r.FullName
                : (!string.IsNullOrEmpty(r.DomainName) ? r.DomainName : r.UserId);

            var org = !string.IsNullOrEmpty(r.OrgFriendlyName)
                ? r.OrgFriendlyName
                : (!string.IsNullOrEmpty(r.OrgUniqueName) ? r.OrgUniqueName : "Dataverse");

            var sb = new StringBuilder(256);
            sb.Append("Connected to ");
            sb.Append(org);
            if (!string.IsNullOrEmpty(r.EnvironmentUrl))
                sb.Append(" (").Append(r.EnvironmentUrl).Append(')');
            sb.Append(" as ").Append(identity);
            if (!string.IsNullOrEmpty(r.Version))
                sb.Append(". Dataverse ").Append(r.Version);
            if (r.Roles is { Count: > 0 })
                sb.Append(". ").Append(r.Roles.Count).Append(" security role(s)");
            if (r.Warnings is { Count: > 0 })
                sb.Append(". ").Append(r.Warnings.Count).Append(" warning(s)");
            if (!string.IsNullOrEmpty(r.ImpersonatedUser))
                sb.Append(". Impersonating: ").Append(r.ImpersonatedUser);
            sb.Append('.');
            return sb.ToString();
        }

        private static DevKitRuntimeInfo BuildDevKitRuntimeInfo()
        {
            var assembly = Assembly.GetExecutingAssembly();
            var assemblyPath = assembly.Location;
            FileVersionInfo fileVersionInfo = null;
            if (!string.IsNullOrEmpty(assemblyPath) && File.Exists(assemblyPath))
                fileVersionInfo = FileVersionInfo.GetVersionInfo(assemblyPath);

            using var process = Process.GetCurrentProcess();

            return new DevKitRuntimeInfo
            {
                Version = DynamicsCrm.DevKit.Shared.Const.Version,
                Build = DynamicsCrm.DevKit.Shared.Const.Build,
                AssemblyVersion = assembly.GetName().Version?.ToString(),
                FileVersion = fileVersionInfo?.FileVersion,
                InformationalVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                ProcessId = process.Id,
                ProcessStartTime = new DateTimeOffset(process.StartTime).ToString("o"),
                AssemblyPath = assemblyPath,
                AssemblySha256 = ComputeSha256(assemblyPath)
            };
        }

        private static string ComputeSha256(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;

            using var stream = File.OpenRead(path);
            using var sha256 = SHA256.Create();
            return Convert.ToHexString(sha256.ComputeHash(stream));
        }

        private static string GetBaseUrl(Uri uri)
        {
            if (uri == null) return null;
            return $"{uri.Scheme}://{uri.Host}";
        }

        private static string NullIfEmpty(string value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static string GetLanguageName(int lcid) => lcid switch
        {
            1078 => "Afrikaans-South Africa",
            1052 => "Albanian-Albania",
            5121 => "Arabic-Algeria",
            15361 => "Arabic-Bahrain",
            3073 => "Arabic-Egypt",
            2049 => "Arabic-Iraq",
            11265 => "Arabic-Jordan",
            13313 => "Arabic-Kuwait",
            12289 => "Arabic-Lebanon",
            4097 => "Arabic-Libya",
            6145 => "Arabic-Morocco",
            8193 => "Arabic-Oman",
            16385 => "Arabic-Qatar",
            1025 => "Arabic",
            10241 => "Arabic-Syria",
            7169 => "Arabic-Tunisia",
            14337 => "Arabic-U.A.E.",
            9217 => "Arabic-Yemen",
            1067 => "Armenian-Armenia",
            2092 => "Azeri (Cyrillic)-Azerbaijan",
            1068 => "Azeri (Latin)-Azerbaijan",
            1069 => "Basque-Spain",
            1059 => "Belarusian-Belarus",
            1026 => "Bulgarian-Bulgaria",
            1027 => "Catalan-Spain",
            3076 => "Chinese-Hong Kong S.A.R.",
            5124 => "Chinese-Macau S.A.R.",
            2052 => "Chinese (Simplified)",
            4100 => "Chinese-Singapore",
            1028 => "Chinese (Traditional)",
            1050 => "Croatian-Croatia",
            1029 => "Czech-Czech Republic",
            1030 => "Danish-Denmark",
            1125 => "Divehi-Maldives",
            2067 => "Dutch-Belgium",
            1043 => "Dutch-Netherlands",
            3081 => "English-Australia",
            10249 => "English-Belize",
            4105 => "English-Canada",
            9225 => "English-Caribbean",
            6153 => "English-Ireland",
            8201 => "English-Jamaica",
            5129 => "English-New Zealand",
            13321 => "English-Republic of the Philippines",
            7177 => "English-South Africa",
            11273 => "English-Trinidad and Tobago",
            2057 => "English-United Kingdom",
            1033 => "English",
            12297 => "English-Zimbabwe",
            1061 => "Estonian-Estonia",
            1080 => "Faroese-Faeroe Islands",
            1065 => "Farsi-Iran",
            1035 => "Finnish-Finland",
            2060 => "French-Belgium",
            3084 => "French-Canada",
            1036 => "French",
            5132 => "French-Luxembourg",
            6156 => "French-Principality of Monaco",
            4108 => "French-Switzerland",
            1071 => "FYRO Macedonian-Former Yugoslav Republic of Macedonia",
            1110 => "Galician-Spain",
            1079 => "Georgian-Georgia",
            3079 => "German-Austria",
            1031 => "German",
            5127 => "German-Liechtenstein",
            4103 => "German-Luxembourg",
            2055 => "German-Switzerland",
            1032 => "Greek-Greece",
            1095 => "Gujarati-India",
            1037 => "Hebrew-Israel",
            1081 => "Hindi-India",
            1038 => "Hungarian-Hungary",
            1039 => "Icelandic-Iceland",
            1057 => "Indonesian-Indonesia",
            1040 => "Italian-Italy",
            2064 => "Italian-Switzerland",
            1041 => "Japanese",
            1099 => "Kannada-India",
            1087 => "Kazakh-Kazakhstan",
            1111 => "Konkani-India",
            1042 => "Korean",
            1088 => "Kyrgyz-Kyrgyzstan",
            1062 => "Latvian-Latvia",
            1063 => "Lithuanian-Lithuania",
            2110 => "Malay-Brunei Darussalam",
            1086 => "Malay-Malaysia",
            1102 => "Marathi-India",
            1104 => "Mongolian-Mongolia",
            1044 => "Norwegian (Bokmål)-Norway",
            2068 => "Norwegian (Nynorsk)-Norway",
            1045 => "Polish-Poland",
            1046 => "Portuguese (Brazil)",
            2070 => "Portuguese-Portugal",
            1094 => "Punjabi-India",
            1048 => "Romanian-Romania",
            1049 => "Russian",
            1103 => "Sanskrit-India",
            3098 => "Serbian (Cyrillic)-Serbia and Montenegro",
            2074 => "Serbian (Latin)-Serbia and Montenegro",
            1051 => "Slovak-Slovakia",
            1060 => "Slovenian-Slovenia",
            11274 => "Spanish-Argentina",
            16394 => "Spanish-Bolivia",
            13322 => "Spanish-Chile",
            9226 => "Spanish-Colombia",
            5130 => "Spanish-Costa Rica",
            7178 => "Spanish-Dominican Republic",
            12298 => "Spanish-Ecuador",
            17418 => "Spanish-El Salvador",
            4106 => "Spanish-Guatemala",
            18442 => "Spanish-Honduras",
            2058 => "Spanish-Mexico",
            19466 => "Spanish-Nicaragua",
            6154 => "Spanish-Panama",
            15370 => "Spanish-Paraguay",
            10250 => "Spanish-Peru",
            20490 => "Spanish-Puerto Rico",
            1034 => "Spanish",
            14346 => "Spanish-Uruguay",
            8202 => "Spanish-Venezuela",
            3082 => "Spanish - Modern Sort-Spain",
            1089 => "Swahili-Kenya",
            2077 => "Swedish-Finland",
            1053 => "Swedish-Sweden",
            1114 => "Syriac-Syria",
            1097 => "Tamil-India",
            1092 => "Tatar-Tatarstan",
            1098 => "Telugu-India",
            1054 => "Thai-Thailand",
            1055 => "Turkish-Turkey",
            1058 => "Ukrainian-Ukraine",
            1056 => "Urdu-Islamic Republic of Pakistan",
            2115 => "Uzbek (Cyrillic)-Uzbekistan",
            1091 => "Uzbek (Latin)-Uzbekistan",
            1066 => "Vietnamese",
            1106 => "Welsh-United Kingdom",
            _ => $"LCID {lcid}"
        };
    }
}
