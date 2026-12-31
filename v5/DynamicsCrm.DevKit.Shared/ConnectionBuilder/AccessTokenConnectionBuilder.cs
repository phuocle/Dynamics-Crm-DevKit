using System;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.PowerPlatform.Dataverse.Client;

namespace DynamicsCrm.DevKit.Shared.ConnectionBuilder
{
    /// <summary>
    /// Connection builder for pre-acquired OAuth2 bearer access tokens (CLI/MCP only).
    /// Useful in CI/CD pipelines or when an external token broker already acquired the Dataverse token.
    /// </summary>
    public class AccessTokenConnectionBuilder : IConnectionBuilder
    {
        public string Type => ConnectionType.AccessToken;

        /// <summary>Connection-wait timeout; internal so tests can shorten the 30s default.</summary>
        internal static TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(30);

        public async Task<ServiceClient> CreateServiceClientAsync(CrmConnection connection)
        {
            var (isValid, error) = await ValidateAsync(connection).ConfigureAwait(false);
            if (!isValid)
                throw new InvalidOperationException(error);

            var token = NormalizeToken(connection.AccessToken);

            var serviceClient = new ServiceClient(
                instanceUrl: new Uri(connection.Url),
                tokenProviderFunction: _ => Task.FromResult(token),
                useUniqueInstance: true);

            await WaitForReadyAsync(serviceClient).ConfigureAwait(false);
            return serviceClient;
        }

        internal static string NormalizeToken(string rawOrEncryptedToken)
        {
            if (string.IsNullOrWhiteSpace(rawOrEncryptedToken))
                return string.Empty;

            var token = Helper.DecryptString(rawOrEncryptedToken);
            if (string.IsNullOrWhiteSpace(token))
                return string.Empty;

            token = token.Trim();
            if (token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                token = token.Substring(7).Trim();

            return token;
        }

        internal static bool TryGetJwtExpirationUtc(string token, out DateTimeOffset expiresAtUtc)
        {
            expiresAtUtc = default;
            if (string.IsNullOrWhiteSpace(token))
                return false;

            var parts = token.Split('.');
            if (parts.Length != 3 || string.IsNullOrWhiteSpace(parts[1]))
                return false;

            try
            {
                var payload = parts[1].Replace('-', '+').Replace('_', '/');
                switch (payload.Length % 4)
                {
                    case 2: payload += "=="; break;
                    case 3: payload += "="; break;
                    case 1: return false;
                }

                var bytes = Convert.FromBase64String(payload);
                using var doc = JsonDocument.Parse(bytes);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("exp", out var expElement) &&
                    expElement.TryGetInt64(out var expUnixSeconds))
                {
                    expiresAtUtc = DateTimeOffset.FromUnixTimeSeconds(expUnixSeconds);
                    return true;
                }
            }
            catch
            {
                // Opaque or malformed tokens are not rejected here; Dataverse validates them server-side.
            }

            return false;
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
            sb.Append($"AuthType=AccessToken;Url={connection?.Url};");

            if (!string.IsNullOrWhiteSpace(connection?.AccessToken))
            {
                var tokenValue = shouldMaskPassword ? "***" : NormalizeToken(connection.AccessToken);
                sb.Append($"AccessToken={tokenValue};");
            }

            return sb.ToString();
        }

        public Task<(bool isValid, string error)> ValidateAsync(CrmConnection connection)
        {
            if (connection == null || string.IsNullOrWhiteSpace(connection.Url))
                return Task.FromResult((false, "URL is required for AccessToken authentication"));

            if (!Uri.TryCreate(connection.Url, UriKind.Absolute, out var uri) ||
                !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult((false, $"Invalid HTTPS URL format: {connection.Url}"));

            var token = NormalizeToken(connection.AccessToken);
            if (string.IsNullOrEmpty(token))
                return Task.FromResult((false, "AccessToken (--accesstoken) is required for AccessToken authentication"));

            if (TryGetJwtExpirationUtc(token, out var expiresAtUtc) && expiresAtUtc <= DateTimeOffset.UtcNow)
            {
                return Task.FromResult((false,
                    $"Access token has expired at {expiresAtUtc:yyyy-MM-dd HH:mm:ss} UTC. Acquire a fresh Dataverse access token and try again."));
            }

            return Task.FromResult<(bool, string)>((true, null));
        }
    }
}
