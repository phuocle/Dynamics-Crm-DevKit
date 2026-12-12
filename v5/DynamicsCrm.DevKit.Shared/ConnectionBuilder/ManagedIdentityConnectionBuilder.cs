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
    /// Connection builder using <see cref="ManagedIdentityCredential"/> from Azure.Identity.
    /// Supports both System-Assigned Managed Identity (omit <c>--clientid</c>) and
    /// User-Assigned Managed Identity (specify <c>--clientid</c>).
    /// Intended for Azure-hosted workloads (Azure VM, Dev Box, App Service, ACI, AKS, Azure Functions).
    /// </summary>
    public class ManagedIdentityConnectionBuilder : IConnectionBuilder
    {
        public string Type => ConnectionType.ManagedIdentity;

        /// <summary>Connection-wait timeout; internal so tests can shorten the 30s default.</summary>
        internal static TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(30);

        /// <summary>Initial token acquisition timeout so non-Azure hosts fail fast when IMDS is unreachable.</summary>
        internal static TimeSpan InitialTokenTimeout = TimeSpan.FromSeconds(12);

        public async Task<ServiceClient> CreateServiceClientAsync(CrmConnection connection)
        {
            var (isValid, error) = await ValidateAsync(connection).ConfigureAwait(false);
            if (!isValid)
                throw new InvalidOperationException(error);

            var credential = CreateCredential(connection);
            var initialScope = CloudAuthorityHelper.GetDataverseScope(connection.Url);

            // Acquire initial token immediately with a bounded timeout so non-Azure hosts fail fast
            // instead of waiting on multiple IMDS TCP retries.
            using (var cts = new CancellationTokenSource(InitialTokenTimeout))
            {
                try
                {
                    await credential.GetTokenAsync(new TokenRequestContext(new[] { initialScope }), cts.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    throw new InvalidOperationException(
                        "ManagedIdentity authentication timed out waiting for the Azure IMDS endpoint. " +
                        "Ensure this command is running on an Azure host with Managed Identity enabled.");
                }
            }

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

        internal static ManagedIdentityCredentialOptions CreateOptions(CrmConnection connection)
        {
            var managedIdentityId = string.IsNullOrWhiteSpace(connection?.ClientId)
                ? ManagedIdentityId.SystemAssigned
                : ManagedIdentityId.FromUserAssignedClientId(connection.ClientId.Trim());

            var options = new ManagedIdentityCredentialOptions(managedIdentityId)
            {
                AuthorityHost = CloudAuthorityHelper.GetAuthorityHost(connection?.Url)
            };
            options.Retry.MaxRetries = 1;
            options.Retry.NetworkTimeout = TimeSpan.FromSeconds(5);
            return options;
        }

        internal static TokenCredential CreateCredential(CrmConnection connection)
        {
            return new ManagedIdentityCredential(CreateOptions(connection));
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
            sb.Append($"AuthType=ManagedIdentity;Url={connection?.Url};");

            if (!string.IsNullOrWhiteSpace(connection?.ClientId))
                sb.Append($"ClientId={connection.ClientId.Trim()};");

            return sb.ToString();
        }

        public Task<(bool isValid, string error)> ValidateAsync(CrmConnection connection)
        {
            if (connection == null || string.IsNullOrWhiteSpace(connection.Url))
                return Task.FromResult((false, "URL is required for ManagedIdentity authentication"));

            if (!Uri.TryCreate(connection.Url, UriKind.Absolute, out var uri) ||
                !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult((false, $"Invalid HTTPS URL format: {connection.Url}"));

            if (!string.IsNullOrWhiteSpace(connection.ClientId) &&
                !Guid.TryParse(connection.ClientId.Trim(), out _))
                return Task.FromResult((false, "ClientId must be a valid GUID for User-Assigned ManagedIdentity authentication"));

            return Task.FromResult<(bool, string)>((true, null));
        }
    }
}
