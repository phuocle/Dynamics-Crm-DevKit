using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Azure.Identity;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.PowerPlatform.Dataverse.Client;

namespace DynamicsCrm.DevKit.Shared.ConnectionBuilder
{
    /// <summary>
    /// Connection builder using <see cref="DefaultAzureCredential"/> from Azure.Identity.
    /// Automatically tries environment variables, Workload Identity, Managed Identity,
    /// Visual Studio, Azure CLI, Azure PowerShell, and Azure Developer CLI credentials.
    /// </summary>
    public class DefaultAzureConnectionBuilder : IConnectionBuilder
    {
        public string Type => ConnectionType.DefaultAzure;

        /// <summary>Connection-wait timeout; internal so tests can shorten the 30s default.</summary>
        internal static TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(30);

        public async Task<ServiceClient> CreateServiceClientAsync(CrmConnection connection)
        {
            var (isValid, error) = await ValidateAsync(connection).ConfigureAwait(false);
            if (!isValid)
                throw new InvalidOperationException(error);

            var credential = CreateCredential(connection);
            var initialScope = CloudAuthorityHelper.GetDataverseScope(connection.Url);

            // Acquire initial token immediately so credential chain errors surface clearly.
            await credential.GetTokenAsync(new TokenRequestContext(new[] { initialScope }), CancellationToken.None)
                .ConfigureAwait(false);

            var serviceClient = new ServiceClient(
                instanceUrl: new Uri(connection.Url),
                tokenProviderFunction: async instanceUrl =>
                {
                    var scope = CloudAuthorityHelper.GetDataverseScope(instanceUrl);
                    var token = await credential.GetTokenAsync(new TokenRequestContext(new[] { scope }), CancellationToken.None)
                        .ConfigureAwait(false);
                    return token.Token;
                },
                useUniqueInstance: true);

            await WaitForReadyAsync(serviceClient).ConfigureAwait(false);
            return serviceClient;
        }

        internal static DefaultAzureCredentialOptions CreateOptions(CrmConnection connection)
        {
            var options = new DefaultAzureCredentialOptions
            {
                AuthorityHost = CloudAuthorityHelper.GetAuthorityHost(connection?.Url),
                ExcludeInteractiveBrowserCredential = true
            };

            if (!string.IsNullOrWhiteSpace(connection?.TenantId))
            {
                options.TenantId = connection.TenantId.Trim();
            }

            if (!string.IsNullOrWhiteSpace(connection?.ClientId))
            {
                options.ManagedIdentityClientId = connection.ClientId.Trim();
            }

            return options;
        }

        internal static TokenCredential CreateCredential(CrmConnection connection)
        {
            return new DefaultAzureCredential(CreateOptions(connection));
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

        public string BuildConnectionString(CrmConnection connection, bool shouldMaskPassword = false)
        {
            var sb = new StringBuilder();
            sb.Append($"AuthType=DefaultAzure;Url={connection?.Url};");

            if (!string.IsNullOrWhiteSpace(connection?.TenantId))
                sb.Append($"TenantId={connection.TenantId.Trim()};");

            if (!string.IsNullOrWhiteSpace(connection?.ClientId))
                sb.Append($"ClientId={connection.ClientId.Trim()};");

            return sb.ToString();
        }

        public Task<(bool isValid, string error)> ValidateAsync(CrmConnection connection)
        {
            if (connection == null || string.IsNullOrWhiteSpace(connection.Url))
                return Task.FromResult((false, "URL is required for DefaultAzure authentication"));

            if (!Uri.TryCreate(connection.Url, UriKind.Absolute, out var uri) ||
                !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult((false, $"Invalid HTTPS URL format: {connection.Url}"));

            if (!string.IsNullOrWhiteSpace(connection.ClientId) &&
                !Guid.TryParse(connection.ClientId.Trim(), out _))
                return Task.FromResult((false, "ClientId must be a valid GUID for DefaultAzure authentication"));

            return Task.FromResult<(bool, string)>((true, null));
        }
    }
}
