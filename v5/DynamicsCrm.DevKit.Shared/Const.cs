using System;
using System.Collections.Generic;

namespace DynamicsCrm.DevKit.Shared
{
    public class Const
    {
        public const string Version = "4.44.44.44";
        public const string Build = "xxxx.yy.zz HH.mm.ss";
        public const string CrmString = "Dataverse/CDS";
        public const string DynamicsCrmDevKit = "DynamicsCrm.DevKit";
        public const string SystemAdministratorRoleName = "System Administrator";
        public const string DynamicsCrmDevKitJson = $"{Const.DynamicsCrmDevKit}.json";
        public const string DynamicsCrmDevKitCliJson = $"{Const.DynamicsCrmDevKit}.Cli.json";
        public const string DynamicsCrmDevKitConfigJson = $"{Const.DynamicsCrmDevKit}.Config.json";
        public static readonly string VersionBuild = $"v.{Version} - Build: {Build}";
        public static readonly string WindowTitle = $"{Const.DynamicsCrmDevKit} { Const.VersionBuild }";
        public static readonly string[] WEB_RESOURCE_EXTENSIONS = { ".htm", ".html", ".css", ".js", ".xml", ".png", ".jpg", ".gif", ".xap", ".xsl", "xslt.", ".ico", ".svg", ".resx", ".ts" };
        public const string SchemaName = "SchemaName";
        public const string LogicalName = "LogicalName";
        public static readonly HashSet<string> DEFAULTS = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            $"Default",
            $"Default - {ItemType.Plugin}",
            $"Default - {ItemType.Workflow}",
            $"Default - {ItemType.CustomAction}",
            $"Default - {ItemType.CustomApi}",
            $"Default - {ItemType.DataProvider} - Create",
            $"Default - {ItemType.DataProvider} - Update",
            $"Default - {ItemType.DataProvider} - Delete",
            $"Default - {ItemType.DataProvider} - Retrieve",
            $"Default - {ItemType.DataProvider} - RetrieveMultiple",
        };
    }

    /// <summary>
    /// Connection type constants for Dataverse authentication.
    /// </summary>
    public static class ConnectionType
    {
        // ═══════════════════════════════════════════════════════════════════
        // EXISTING CONNECTION TYPES (Backward Compatible)
        // ═══════════════════════════════════════════════════════════════════
        /// <summary>OAuth with Username/Password (Legacy)</summary>
        public const string OAuth = "OAuth";
        
        /// <summary>Service Principal with Client Secret</summary>
        public const string ClientSecret = "ClientSecret";
        
        /// <summary>Active Directory (On-premises only)</summary>
        public const string AD = "AD";

        // ═══════════════════════════════════════════════════════════════════
        // NEW CONNECTION TYPES (Phase 2-4)
        // ═══════════════════════════════════════════════════════════════════
        /// <summary>Browser-based OAuth (Phase 2)</summary>
        public const string Interactive = "Interactive";
        
        /// <summary>Device Code Flow for headless environments (Phase 2)</summary>
        public const string DeviceCode = "DeviceCode";
        
        /// <summary>PAC CLI profile integration (Phase 4)</summary>
        public const string FromPac = "FromPac";

        /// <summary>Service Principal with X.509 Certificate (Thumbprint or file path)</summary>
        public const string Certificate = "Certificate";

        /// <summary>Azure.Identity DefaultAzureCredential (az login, Visual Studio, Managed Identity, etc.)</summary>
        public const string DefaultAzure = "DefaultAzure";

        /// <summary>Azure Managed Identity (System-Assigned or User-Assigned, CLI/MCP only)</summary>
        public const string ManagedIdentity = "ManagedIdentity";

        /// <summary>Workload Identity Federation / OIDC for CI/CD pipelines (GitHub Actions, Azure DevOps, AKS)</summary>
        public const string WorkloadIdentity = "WorkloadIdentity";

        /// <summary>Pre-acquired OAuth2 bearer access token (CLI/MCP only)</summary>
        public const string AccessToken = "AccessToken";
    }
}
