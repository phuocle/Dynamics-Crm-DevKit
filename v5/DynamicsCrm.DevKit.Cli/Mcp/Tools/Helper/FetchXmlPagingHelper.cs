using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal sealed class FetchXmlContinuationPayload
    {
        [JsonPropertyName("v")]
        public int Version { get; set; } = 1;

        [JsonPropertyName("q")]
        public string QueryHash { get; set; }

        [JsonPropertyName("e")]
        public string EnvHash { get; set; }

        [JsonPropertyName("p")]
        public int Page { get; set; }

        [JsonPropertyName("c")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string PagingCookie { get; set; }

        [JsonPropertyName("exp")]
        public long ExpiresAtUnixSeconds { get; set; }
    }

    internal static class FetchXmlPagingHelper
    {
        private const string TokenPrefix = "fx1.";
        internal static readonly TimeSpan DefaultTokenTtl = TimeSpan.FromMinutes(30);
        private static readonly byte[] SessionSigningKey = RandomNumberGenerator.GetBytes(32);

        public static string ApplyPaging(string fetchXml, int page, int count, string pagingCookie = null)
        {
            var document = XDocument.Parse(fetchXml);
            var fetch = document.Root ?? throw new InvalidOperationException("Invalid FetchXML.");

            // Strip 'top' from the FetchXML because Dataverse does not allow
            // 'top' together with 'page'/'count'. The MCP tool uses the
            // max_records parameter for limiting results instead.
            fetch.SetAttributeValue("top", null);

            fetch.SetAttributeValue("page", page);
            fetch.SetAttributeValue("count", count);

            if (string.IsNullOrWhiteSpace(pagingCookie))
            {
                fetch.SetAttributeValue("paging-cookie", null);
            }
            else
            {
                fetch.SetAttributeValue("paging-cookie", pagingCookie);
            }

            return document.ToString(SaveOptions.DisableFormatting);
        }

        internal static bool HasOrderClause(string fetchXml)
        {
            var document = XDocument.Parse(fetchXml);
            var entity = document.Root?.Elements().FirstOrDefault(e =>
                string.Equals(e.Name.LocalName, "entity", StringComparison.OrdinalIgnoreCase));
            return entity?.Elements().Any(e =>
                string.Equals(e.Name.LocalName, "order", StringComparison.OrdinalIgnoreCase)) == true;
        }

        internal static string ComputeQueryHash(string fetchXml)
        {
            var normalized = XDocument.Parse(fetchXml).ToString(SaveOptions.DisableFormatting);
            return Sha256Hex(normalized);
        }

        internal static string ComputeEnvironmentHash(string envFolder, string envHost)
        {
            var scope = $"{(envFolder ?? "default").Trim().ToLowerInvariant()}|{(envHost ?? "").Trim().ToLowerInvariant()}";
            return Sha256Hex(scope);
        }

        internal static string CreateContinuationToken(
            string fetchXml,
            string envFolder,
            string envHost,
            int nextPage,
            string pagingCookie,
            DateTimeOffset? utcNow = null,
            TimeSpan? ttl = null)
        {
            if (nextPage < 2)
                throw new ArgumentOutOfRangeException(nameof(nextPage), "Next page must be >= 2.");

            var now = utcNow ?? DateTimeOffset.UtcNow;
            var payload = new FetchXmlContinuationPayload
            {
                Version = 1,
                QueryHash = ComputeQueryHash(fetchXml),
                EnvHash = ComputeEnvironmentHash(envFolder, envHost),
                Page = nextPage,
                PagingCookie = string.IsNullOrWhiteSpace(pagingCookie) ? null : pagingCookie,
                ExpiresAtUnixSeconds = now.Add(ttl ?? DefaultTokenTtl).ToUnixTimeSeconds()
            };

            var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payload);
            var encodedPayload = Base64UrlEncode(jsonBytes);
            var sigBytes = ComputeHmac(encodedPayload);
            var encodedSig = Base64UrlEncode(sigBytes);
            return $"{TokenPrefix}{encodedPayload}.{encodedSig}";
        }

        internal static bool TryParseContinuationToken(
            string token,
            string fetchXml,
            string envFolder,
            string envHost,
            out FetchXmlContinuationPayload payload,
            out string error,
            DateTimeOffset? utcNow = null)
        {
            payload = null;
            error = null;

            var trimmed = (token ?? "").Trim();
            if (!trimmed.StartsWith(TokenPrefix, StringComparison.Ordinal))
            {
                error = "Invalid continuation_token. Pass the opaque continuation_token returned by a previous query_data(mode='fetchxml') call; raw paging-cookie values are not accepted.";
                return false;
            }

            var remainder = trimmed.Substring(TokenPrefix.Length);
            var dotIdx = remainder.IndexOf('.');
            if (dotIdx <= 0 || dotIdx == remainder.Length - 1 || remainder.IndexOf('.', dotIdx + 1) >= 0)
            {
                error = "Invalid continuation_token: missing or malformed signature.";
                return false;
            }

            var encodedPayload = remainder.Substring(0, dotIdx);
            var encodedSig = remainder.Substring(dotIdx + 1);
            if (!TryBase64UrlDecode(encodedSig, out var providedSig))
            {
                error = "Invalid continuation_token: malformed signature encoding.";
                return false;
            }

            var expectedSig = ComputeHmac(encodedPayload);
            if (providedSig.Length != expectedSig.Length ||
                !CryptographicOperations.FixedTimeEquals(providedSig, expectedSig))
            {
                error = "Invalid continuation_token: signature verification failed (token was tampered with or created in another session).";
                return false;
            }

            FetchXmlContinuationPayload decoded;
            try
            {
                if (!TryBase64UrlDecode(encodedPayload, out var bytes))
                {
                    error = "Invalid continuation_token: malformed encoding.";
                    return false;
                }
                decoded = JsonSerializer.Deserialize<FetchXmlContinuationPayload>(bytes);
            }
            catch
            {
                error = "Invalid continuation_token: unable to decode token.";
                return false;
            }

            if (decoded == null || decoded.Version != 1 || decoded.Page < 2 ||
                string.IsNullOrWhiteSpace(decoded.QueryHash) || string.IsNullOrWhiteSpace(decoded.EnvHash))
            {
                error = "Invalid continuation_token: unsupported version or missing cursor fields.";
                return false;
            }

            var nowUnix = (utcNow ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
            if (decoded.ExpiresAtUnixSeconds <= nowUnix)
            {
                error = "continuation_token has expired. Re-run the FetchXML query from page 1.";
                return false;
            }

            var expectedEnvHash = ComputeEnvironmentHash(envFolder, envHost);
            if (!string.Equals(decoded.EnvHash, expectedEnvHash, StringComparison.Ordinal))
            {
                error = "continuation_token belongs to a different environment and cannot be used here.";
                return false;
            }

            var expectedQueryHash = ComputeQueryHash(fetchXml);
            if (!string.Equals(decoded.QueryHash, expectedQueryHash, StringComparison.Ordinal))
            {
                error = "continuation_token does not match the provided FetchXML query. Re-run from page 1 or pass the original query.";
                return false;
            }

            payload = decoded;
            return true;
        }

        private static string Sha256Hex(string input)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        private static byte[] ComputeHmac(string encodedPayload) =>
            HMACSHA256.HashData(SessionSigningKey, Encoding.UTF8.GetBytes(encodedPayload));

        private static string Base64UrlEncode(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static bool TryBase64UrlDecode(string encoded, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrWhiteSpace(encoded)) return false;
            var base64 = encoded.Replace('-', '+').Replace('_', '/');
            switch (base64.Length % 4)
            {
                case 2: base64 += "=="; break;
                case 3: base64 += "="; break;
                case 1: return false;
            }
            try
            {
                bytes = Convert.FromBase64String(base64);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
