using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.PowerPlatform.Dataverse.Client;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Shared.ConnectionBuilder
{
    /// <summary>
    /// Handles parsing, secret decryption/masking, and raw SDK passthrough for
    /// connection strings (--conn / DEVKIT_CONNECTION).
    /// </summary>
    public class LegacyConnectionBuilder
    {
        /// <summary>Connection-wait timeout for raw ServiceClient passthrough; internal so tests can shorten it.</summary>
        internal static TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(30);

        private static readonly HashSet<string> SecretKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Password",
            "ClientSecret",
            "CertificatePassword",
            "AccessToken"
        };

        /// <summary>
        /// Returns true if the connection string specifies a DevKit-custom AuthType
        /// that ServiceClient(string) does not natively support (Interactive, DeviceCode, FromPac).
        /// Native SDK connection strings (Certificate, ClientSecret, OAuth, AD, etc.) return false
        /// and are passed through directly to ServiceClient.
        /// </summary>
        public bool ShouldUseCustomBuilder(string connectionString, out string authType)
        {
            authType = null;
            if (string.IsNullOrWhiteSpace(connectionString)) return false;

            var parts = connectionString.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts)
            {
                var kv = part.Split(new[] { '=' }, 2, StringSplitOptions.None);
                if (kv.Length != 2) continue;
                var key = kv[0].Trim();
                if (key.Equals("AuthType", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("AuthenticationType", StringComparison.OrdinalIgnoreCase))
                {
                    authType = kv[1].Trim();
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(authType)) return false;

            return authType.Equals("Interactive", StringComparison.OrdinalIgnoreCase) ||
                   authType.Equals("DeviceCode", StringComparison.OrdinalIgnoreCase) ||
                   authType.Equals("FromPac", StringComparison.OrdinalIgnoreCase) ||
                   authType.Equals("AccessToken", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Prepares a raw Dataverse SDK connection string by preserving all original key-value pairs
        /// while decrypting DevKit-encrypted secrets (or masking them as "***" for logging).
        /// </summary>
        public string PrepareConnectionString(string connectionString, bool maskSecrets = false)
        {
            if (string.IsNullOrWhiteSpace(connectionString)) return string.Empty;

            var parts = connectionString.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            var prepared = new List<string>(parts.Length);

            foreach (var part in parts)
            {
                var kv = part.Split(new[] { '=' }, 2, StringSplitOptions.None);
                if (kv.Length != 2)
                {
                    prepared.Add(part);
                    continue;
                }

                var key = kv[0].Trim();
                var value = kv[1];

                if (SecretKeys.Contains(key))
                {
                    var processed = maskSecrets ? "***" : Helper.DecryptString(value);
                    prepared.Add($"{key}={processed}");
                }
                else
                {
                    prepared.Add($"{key}={value}");
                }
            }

            return string.Join(";", prepared) + ";";
        }

        /// <summary>
        /// Creates a ServiceClient from a --conn connection string.
        /// DevKit-custom auth types (Interactive, DeviceCode, FromPac) route to their builder;
        /// all native Dataverse SDK connection strings pass through directly to ServiceClient
        /// with all parameters preserved (Thumbprint, StoreName, TenantId, SkipDiscovery, etc.).
        /// </summary>
        public async Task<ServiceClient> CreateServiceClientAsync(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new ArgumentException("Invalid connection string", nameof(connectionString));

            if (ShouldUseCustomBuilder(connectionString, out _))
            {
                var crmConn = ParseConnectionString(connectionString);
                if (crmConn == null)
                    throw new ArgumentException("Invalid connection string", nameof(connectionString));

                var builder = ConnectionBuilderFactory.GetBuilder(crmConn.Type);
                return await builder.CreateServiceClientAsync(crmConn).ConfigureAwait(false);
            }

            var prepared = PrepareConnectionString(connectionString, maskSecrets: false);
            var serviceClient = new ServiceClient(prepared);

            var timeout = ConnectionTimeout;
            var start = DateTime.UtcNow;
            while (!serviceClient.IsReady && DateTime.UtcNow - start < timeout)
            {
                await Task.Delay(500).ConfigureAwait(false);
            }

            if (!serviceClient.IsReady)
            {
                var error = !string.IsNullOrEmpty(serviceClient.LastError)
                    ? serviceClient.LastError
                    : "Connection timeout";
                serviceClient.Dispose();
                throw new Exception($"Failed to connect: {error}");
            }

            return serviceClient;
        }

        public CrmConnection ParseConnectionString(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString)) return null;
            string authType = null;
            string url = null;
            string username = null; // user or clientid
            string domain = null;
            string secretOrPassword = null;
            string tenantId = null;
            string thumbprint = null;
            string storeName = null;
            string certPath = null;
            string certPassword = null;
            string pacProfile = null;
            string accessToken = null;

            var parts = connectionString.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts)
            {
                var kv = part.Split(new[] { '=' }, 2, StringSplitOptions.None);
                if (kv.Length != 2) continue;
                var key = kv[0].Trim();
                var value = kv[1];
                if (key.Equals("AuthType", StringComparison.OrdinalIgnoreCase) || key.Equals("AuthenticationType", StringComparison.OrdinalIgnoreCase)) authType = value;
                else if (key.Equals("Url", StringComparison.OrdinalIgnoreCase) || key.Equals("ServiceUri", StringComparison.OrdinalIgnoreCase)) url = value;
                else if (key.Equals("ClientId", StringComparison.OrdinalIgnoreCase) || key.Equals("AppId", StringComparison.OrdinalIgnoreCase)) username = value;
                else if (key.Equals("Username", StringComparison.OrdinalIgnoreCase)) username = value;
                else if (key.Equals("Domain", StringComparison.OrdinalIgnoreCase)) domain = value;
                else if (key.Equals("Password", StringComparison.OrdinalIgnoreCase)) secretOrPassword = value;
                else if (key.Equals("ClientSecret", StringComparison.OrdinalIgnoreCase)) secretOrPassword = value;
                else if (key.Equals("TenantId", StringComparison.OrdinalIgnoreCase)) tenantId = value;
                else if (key.Equals("Thumbprint", StringComparison.OrdinalIgnoreCase) || key.Equals("CertificateThumbprint", StringComparison.OrdinalIgnoreCase)) thumbprint = value;
                else if (key.Equals("StoreName", StringComparison.OrdinalIgnoreCase)) storeName = value;
                else if (key.Equals("CertificatePath", StringComparison.OrdinalIgnoreCase)) certPath = value;
                else if (key.Equals("CertificatePassword", StringComparison.OrdinalIgnoreCase)) certPassword = value;
                else if (key.Equals("Profile", StringComparison.OrdinalIgnoreCase) || key.Equals("PacProfile", StringComparison.OrdinalIgnoreCase)) pacProfile = value;
                else if (key.Equals("AccessToken", StringComparison.OrdinalIgnoreCase)) accessToken = value;
            }
            if (string.IsNullOrWhiteSpace(authType)) authType = "OAuth";
            if (!string.IsNullOrEmpty(domain) && !string.IsNullOrEmpty(username) && authType.Equals("AD", StringComparison.OrdinalIgnoreCase))
                username = domain + "\\" + username;

            // Ensure we store encrypted
            string storedPassword;
            var decryptedAttempt = Helper.DecryptString(secretOrPassword);
            if (decryptedAttempt != secretOrPassword)
                storedPassword = secretOrPassword; // already encrypted
            else
                storedPassword = string.IsNullOrEmpty(secretOrPassword) ? string.Empty : Helper.EncryptString(secretOrPassword);

            string storedCertPassword = null;
            if (!string.IsNullOrEmpty(certPassword))
            {
                var decryptedCertAttempt = Helper.DecryptString(certPassword);
                storedCertPassword = decryptedCertAttempt != certPassword ? certPassword : Helper.EncryptString(certPassword);
            }

            string storedAccessToken = null;
            if (!string.IsNullOrEmpty(accessToken))
            {
                var decryptedTokenAttempt = Helper.DecryptString(accessToken);
                storedAccessToken = decryptedTokenAttempt != accessToken ? accessToken : Helper.EncryptString(accessToken);
            }

            // Handle ClientId/ClientSecret specific mapping if AuthType is ClientSecret or Certificate
            string clientId = null;
            string clientSecret = null;
            string userReal = username;
            string passReal = storedPassword;

            if (authType.Equals("ClientSecret", StringComparison.OrdinalIgnoreCase))
            {
                clientId = username;
                clientSecret = storedPassword;
                userReal = null;
                passReal = null;
            }
            else if (authType.Equals("Certificate", StringComparison.OrdinalIgnoreCase) ||
                     authType.Equals("ClientCertificate", StringComparison.OrdinalIgnoreCase))
            {
                clientId = username;
                userReal = null;
                passReal = null;
            }

            return new CrmConnection
            {
                Name = string.Empty,
                Type = authType,
                Url = url,
                UserName = userReal,
                Password = passReal,
                ClientId = clientId,
                ClientSecret = clientSecret,
                TenantId = tenantId,
                CertificateThumbprint = thumbprint,
                CertificateStoreName = storeName,
                CertificatePath = certPath,
                CertificatePassword = storedCertPassword,
                PacProfile = pacProfile,
                AccessToken = storedAccessToken
            };
        }
    }
}
