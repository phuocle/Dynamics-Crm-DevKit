using System;
using Azure.Identity;

namespace DynamicsCrm.DevKit.Shared.ConnectionBuilder
{
    /// <summary>
    /// Resolves Microsoft Entra ID authority hosts and endpoints from a Dataverse environment URL,
    /// automatically supporting Public Cloud, GCC, GCC High, DoD, and China (21Vianet).
    /// </summary>
    public static class CloudAuthorityHelper
    {
        public const string PublicAuthorityHost = "https://login.microsoftonline.com";
        public const string UsGovernmentAuthorityHost = "https://login.microsoftonline.us";
        public const string ChinaAuthorityHost = "https://login.chinacloudapi.cn";

        /// <summary>
        /// Returns the <see cref="AzureAuthorityHosts"/> URI for the given Dataverse environment URL.
        /// </summary>
        /// <remarks>
        /// Mapping rules:
        /// - <c>*.crm.microsoftdynamics.us</c> (GCC High) and <c>*.crm.appsplatform.us</c> (DoD)
        ///   → <see cref="AzureAuthorityHosts.AzureGovernment"/> (<c>https://login.microsoftonline.us</c>)
        /// - <c>*.crm.dynamics.cn</c> (China 21Vianet)
        ///   → <see cref="AzureAuthorityHosts.AzureChina"/> (<c>https://login.chinacloudapi.cn</c>)
        /// - All other hosts (Public Cloud and GCC <c>*.crm9.dynamics.com</c>)
        ///   → <see cref="AzureAuthorityHosts.AzurePublicCloud"/> (<c>https://login.microsoftonline.com</c>)
        /// </remarks>
        public static Uri GetAuthorityHost(string dataverseUrl)
        {
            if (string.IsNullOrWhiteSpace(dataverseUrl) ||
                !Uri.TryCreate(dataverseUrl.Trim(), UriKind.Absolute, out var uri) ||
                string.IsNullOrWhiteSpace(uri.Host))
            {
                return AzureAuthorityHosts.AzurePublicCloud;
            }

            var host = uri.Host.TrimEnd('.');

            if (host.EndsWith(".crm.microsoftdynamics.us", StringComparison.OrdinalIgnoreCase) ||
                host.Equals("crm.microsoftdynamics.us", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".crm.appsplatform.us", StringComparison.OrdinalIgnoreCase) ||
                host.Equals("crm.appsplatform.us", StringComparison.OrdinalIgnoreCase))
            {
                return AzureAuthorityHosts.AzureGovernment;
            }

            if (host.EndsWith(".crm.dynamics.cn", StringComparison.OrdinalIgnoreCase) ||
                host.Equals("crm.dynamics.cn", StringComparison.OrdinalIgnoreCase))
            {
                return AzureAuthorityHosts.AzureChina;
            }

            return AzureAuthorityHosts.AzurePublicCloud;
        }

        /// <summary>
        /// Returns the normalized authority host URL without a trailing slash
        /// (e.g., <c>https://login.microsoftonline.com</c>).
        /// </summary>
        public static string GetAuthorityHostUrl(string dataverseUrl)
        {
            var hostUri = GetAuthorityHost(dataverseUrl);
            return hostUri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
        }

        /// <summary>
        /// Builds the full Entra ID authority URL for MSAL (e.g., <c>https://login.microsoftonline.us/organizations</c>
        /// or <c>https://login.microsoftonline.us/{tenantId}</c>).
        /// </summary>
        public static string GetAuthorityUrl(string dataverseUrl, string tenantId = null)
        {
            var hostUrl = GetAuthorityHostUrl(dataverseUrl);
            var tenantSegment = string.IsNullOrWhiteSpace(tenantId) ? "common" : tenantId.Trim();
            return $"{hostUrl}/{tenantSegment}";
        }

        /// <summary>
        /// Builds the default Dataverse OAuth scope (<c>https://org.crm.dynamics.com/.default</c>).
        /// </summary>
        public static string GetDataverseScope(string dataverseUrl)
        {
            if (string.IsNullOrWhiteSpace(dataverseUrl) ||
                !Uri.TryCreate(dataverseUrl.Trim(), UriKind.Absolute, out var uri))
            {
                throw new ArgumentException("A valid absolute Dataverse URL is required.", nameof(dataverseUrl));
            }

            return new Uri(uri, "/.default").ToString();
        }
    }
}
