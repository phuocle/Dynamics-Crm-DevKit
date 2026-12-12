using System;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.Identity.Client;
using Microsoft.PowerPlatform.Dataverse.Client;

namespace DynamicsCrm.DevKit.Shared.ConnectionBuilder
{
    /// <summary>
    /// Connection builder for X.509 Certificate (Service Principal) authentication.
    /// Supports both OS certificate store lookup by thumbprint and cross-platform
    /// certificate files (.pfx/.p12/.pem) with optional password.
    /// </summary>
    public class CertificateConnectionBuilder : IConnectionBuilder
    {
        public string Type => ConnectionType.Certificate;

        /// <summary>Connection-wait timeout; internal so tests can shorten the 30s default.</summary>
        internal static TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(30);

        public async Task<ServiceClient> CreateServiceClientAsync(CrmConnection connection)
        {
            var (isValid, error) = await ValidateAsync(connection).ConfigureAwait(false);
            if (!isValid)
                throw new InvalidOperationException(error);

            ServiceClient serviceClient;
            var hasPath = !string.IsNullOrWhiteSpace(connection.CertificatePath);

            if (hasPath)
            {
                var cert = LoadCertificateFromFile(connection.CertificatePath, connection.CertificatePassword);
                serviceClient = await CreateServiceClientWithCertificateAsync(connection, cert).ConfigureAwait(false);
            }
            else if (!string.IsNullOrWhiteSpace(connection.TenantId))
            {
                var storeName = ParseStoreName(connection.CertificateStoreName);
                var cert = LoadCertificateFromStore(connection.CertificateThumbprint, storeName);
                serviceClient = await CreateServiceClientWithCertificateAsync(connection, cert).ConfigureAwait(false);
            }
            else
            {
                // Verify certificate exists with a clear error message before invoking ServiceClient.
                var storeName = ParseStoreName(connection.CertificateStoreName);
                using var _ = LoadCertificateFromStore(connection.CertificateThumbprint, storeName);

                var connectionString = BuildConnectionString(connection);
                serviceClient = new ServiceClient(connectionString);
            }

            await WaitForReadyAsync(serviceClient).ConfigureAwait(false);
            return serviceClient;
        }

        private static async Task<ServiceClient> CreateServiceClientWithCertificateAsync(CrmConnection connection, X509Certificate2 cert)
        {
            if (!string.IsNullOrWhiteSpace(connection.TenantId))
            {
                var confidentialClient = ConfidentialClientApplicationBuilder
                    .Create(connection.ClientId)
                    .WithAuthority(CloudAuthorityHelper.GetAuthorityUrl(connection.Url, connection.TenantId))
                    .WithCertificate(cert)
                    .Build();

                var scope = new Uri(new Uri(connection.Url), "/.default").ToString();
                var scopes = new[] { scope };

                // Acquire initial token immediately so auth errors surface clearly.
                await confidentialClient.AcquireTokenForClient(scopes).ExecuteAsync().ConfigureAwait(false);

                return new ServiceClient(
                    instanceUrl: new Uri(connection.Url),
                    tokenProviderFunction: async instanceUrl =>
                    {
                        var targetScope = new Uri(new Uri(instanceUrl), "/.default").ToString();
                        var result = await confidentialClient.AcquireTokenForClient(new[] { targetScope }).ExecuteAsync().ConfigureAwait(false);
                        return result.AccessToken;
                    },
                    useUniqueInstance: true);
            }

            return new ServiceClient(
                cert,
                StoreName.My,
                string.Empty,
                new Uri(connection.Url),
                true,
                null,
                connection.ClientId,
                null,
                null);
        }

        private static async Task WaitForReadyAsync(ServiceClient serviceClient)
        {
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
        }

        internal static X509Certificate2 LoadCertificateFromFile(string path, string encryptedOrPlainPassword)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException("CertificatePath is required.");

            if (!File.Exists(path))
                throw new FileNotFoundException($"Certificate file not found: {path}", path);

            var password = string.IsNullOrEmpty(encryptedOrPlainPassword)
                ? null
                : Helper.DecryptString(encryptedOrPlainPassword);

            X509Certificate2 cert;
#if NET9_0_OR_GREATER
            var ext = Path.GetExtension(path);
            if (string.Equals(ext, ".pem", StringComparison.OrdinalIgnoreCase))
            {
                cert = string.IsNullOrEmpty(password)
                    ? X509Certificate2.CreateFromPemFile(path)
                    : X509Certificate2.CreateFromEncryptedPemFile(path, password);
            }
            else if (string.Equals(ext, ".cer", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(ext, ".crt", StringComparison.OrdinalIgnoreCase))
            {
                cert = X509CertificateLoader.LoadCertificateFromFile(path);
            }
            else
            {
                cert = X509CertificateLoader.LoadPkcs12FromFile(path, password, X509KeyStorageFlags.DefaultKeySet);
            }
#else
            cert = string.IsNullOrEmpty(password)
                ? new X509Certificate2(path)
                : new X509Certificate2(path, password);
#endif

            if (!cert.HasPrivateKey)
            {
                cert.Dispose();
                throw new InvalidOperationException($"Certificate file '{path}' does not contain a private key.");
            }

            return cert;
        }

        internal static X509Certificate2 LoadCertificateFromStore(string thumbprint, StoreName storeName)
        {
            var normalized = NormalizeThumbprint(thumbprint);
            if (string.IsNullOrEmpty(normalized))
                throw new InvalidOperationException("CertificateThumbprint is required.");

            foreach (var location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
            {
                try
                {
                    using var store = new X509Store(storeName, location);
                    store.Open(OpenFlags.ReadOnly);
                    var found = store.Certificates.Find(X509FindType.FindByThumbprint, normalized, validOnly: false);
                    if (found.Count > 0)
                    {
                        var cert = found[0];
                        if (!cert.HasPrivateKey)
                        {
                            throw new InvalidOperationException(
                                $"Certificate with thumbprint '{normalized}' in {location}\\{storeName} does not contain a private key.");
                        }
                        return cert;
                    }
                }
                catch (InvalidOperationException)
                {
                    throw;
                }
                catch
                {
                    // Store location may be inaccessible (e.g., LocalMachine on restricted Linux/macOS); try next.
                }
            }

            throw new InvalidOperationException(
                $"Certificate with thumbprint '{normalized}' not found in store '{storeName}' (checked CurrentUser and LocalMachine).");
        }

        internal static string NormalizeThumbprint(string thumbprint)
        {
            if (string.IsNullOrWhiteSpace(thumbprint)) return string.Empty;

            var sb = new StringBuilder(thumbprint.Length);
            foreach (var ch in thumbprint)
            {
                if (char.IsLetterOrDigit(ch))
                    sb.Append(char.ToUpperInvariant(ch));
            }
            return sb.ToString();
        }

        internal static StoreName ParseStoreName(string storeName)
        {
            if (string.IsNullOrWhiteSpace(storeName)) return StoreName.My;
            return Enum.TryParse<StoreName>(storeName.Trim(), ignoreCase: true, out var parsed)
                ? parsed
                : StoreName.My;
        }

        public string BuildConnectionString(CrmConnection connection, bool shouldMaskPassword = false)
        {
            var sb = new StringBuilder();
            sb.Append($"AuthType=Certificate;Url={connection.Url};ClientId={connection.ClientId};");

            if (!string.IsNullOrWhiteSpace(connection.CertificateThumbprint))
            {
                var thumbprint = NormalizeThumbprint(connection.CertificateThumbprint);
                var storeName = ParseStoreName(connection.CertificateStoreName);
                sb.Append($"Thumbprint={thumbprint};StoreName={storeName};");
            }
            else if (!string.IsNullOrWhiteSpace(connection.CertificatePath))
            {
                sb.Append($"CertificatePath={connection.CertificatePath};");
                if (!string.IsNullOrEmpty(connection.CertificatePassword))
                {
                    var pwd = shouldMaskPassword ? "***" : Helper.DecryptString(connection.CertificatePassword);
                    sb.Append($"CertificatePassword={pwd};");
                }
            }

            if (!string.IsNullOrWhiteSpace(connection.TenantId))
                sb.Append($"TenantId={connection.TenantId.Trim()};");

            return sb.ToString();
        }

        public Task<(bool isValid, string error)> ValidateAsync(CrmConnection connection)
        {
            if (string.IsNullOrWhiteSpace(connection.Url))
                return Task.FromResult((false, "URL is required for Certificate authentication"));

            if (!Uri.TryCreate(connection.Url, UriKind.Absolute, out var uri) ||
                !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult((false, $"Invalid HTTPS URL format: {connection.Url}"));

            if (string.IsNullOrWhiteSpace(connection.ClientId))
                return Task.FromResult((false, "ClientId is required for Certificate authentication"));

            if (!Guid.TryParse(connection.ClientId, out _))
                return Task.FromResult((false, "ClientId must be a valid GUID for Certificate authentication"));

            var hasThumbprint = !string.IsNullOrWhiteSpace(connection.CertificateThumbprint);
            var hasPath = !string.IsNullOrWhiteSpace(connection.CertificatePath);
            if (!hasThumbprint && !hasPath)
                return Task.FromResult((false, "Either CertificateThumbprint (--certthumbprint) or CertificatePath (--certpath) is required for Certificate authentication"));

            if (hasPath && !File.Exists(connection.CertificatePath))
                return Task.FromResult((false, $"Certificate file not found: {connection.CertificatePath}"));

            if (!string.IsNullOrWhiteSpace(connection.CertificateStoreName) &&
                !Enum.TryParse<StoreName>(connection.CertificateStoreName.Trim(), ignoreCase: true, out _))
                return Task.FromResult((false, $"Invalid certificate store name: {connection.CertificateStoreName}"));

            return Task.FromResult<(bool, string)>((true, null));
        }
    }
}
