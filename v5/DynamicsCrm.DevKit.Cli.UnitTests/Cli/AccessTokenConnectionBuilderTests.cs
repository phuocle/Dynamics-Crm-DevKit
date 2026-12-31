using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.ConnectionBuilder;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli;

[TestClass]
public sealed class AccessTokenConnectionBuilderTests
{
    private static string CreateJwt(long expUnixSeconds)
    {
        static string Base64Url(string text)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(text))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }

        var header = Base64Url("{\"alg\":\"RS256\",\"typ\":\"JWT\"}");
        var payload = Base64Url($"{{\"sub\":\"user\",\"exp\":{expUnixSeconds}}}");
        return $"{header}.{payload}.signature";
    }

    [TestMethod]
    public void Type_AndMetadata_AreConfiguredForCliAndMcp()
    {
        var builder = new AccessTokenConnectionBuilder();
        Assert.AreEqual(ConnectionType.AccessToken, builder.Type);

        var metadata = ConnectionTypeRegistry.GetMetadata("AccessToken");
        Assert.IsNotNull(metadata);
        Assert.AreEqual("AccessToken", metadata.Type);
        Assert.IsFalse(metadata.SupportedInVsix);
        Assert.HasCount(2, metadata.Fields);
        Assert.AreEqual("Url", metadata.Fields[0].FieldName);
        Assert.IsTrue(metadata.Fields[0].IsRequired);
        Assert.AreEqual("AccessToken", metadata.Fields[1].FieldName);
        Assert.IsTrue(metadata.Fields[1].IsRequired);
        Assert.IsTrue(metadata.Fields[1].IsPassword);
    }

    [TestMethod]
    public void NormalizeToken_HandlesWhitespaceBearerPrefixAndEncryption()
    {
        Assert.AreEqual(string.Empty, AccessTokenConnectionBuilder.NormalizeToken(null!));
        Assert.AreEqual(string.Empty, AccessTokenConnectionBuilder.NormalizeToken("   "));
        Assert.AreEqual("abc.def.ghi", AccessTokenConnectionBuilder.NormalizeToken("  Bearer   abc.def.ghi  "));
        Assert.AreEqual("abc.def.ghi", AccessTokenConnectionBuilder.NormalizeToken("bearer abc.def.ghi"));

        var encrypted = Helper.EncryptString("Bearer my-secret-token");
        Assert.AreEqual("my-secret-token", AccessTokenConnectionBuilder.NormalizeToken(encrypted));
    }

    [TestMethod]
    public async Task ValidateAsync_ChecksUrlTokenAndJwtExpiration()
    {
        var builder = new AccessTokenConnectionBuilder();

        var missingUrl = await builder.ValidateAsync(new CrmConnection { AccessToken = "tok" });
        Assert.IsFalse(missingUrl.isValid);
        StringAssert.Contains(missingUrl.error, "URL is required");

        var httpUrl = await builder.ValidateAsync(new CrmConnection { Url = "http://org.crm.dynamics.com", AccessToken = "tok" });
        Assert.IsFalse(httpUrl.isValid);
        StringAssert.Contains(httpUrl.error, "HTTPS");

        var missingToken = await builder.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", AccessToken = "   " });
        Assert.IsFalse(missingToken.isValid);
        StringAssert.Contains(missingToken.error, "AccessToken");

        var opaqueValid = await builder.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", AccessToken = "opaque-token" });
        Assert.IsTrue(opaqueValid.isValid);
        Assert.IsNull(opaqueValid.error);

        var futureJwt = CreateJwt(DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds());
        var futureValid = await builder.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", AccessToken = $"Bearer {futureJwt}" });
        Assert.IsTrue(futureValid.isValid);

        var expiredJwt = CreateJwt(DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds());
        var expiredResult = await builder.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", AccessToken = expiredJwt });
        Assert.IsFalse(expiredResult.isValid);
        StringAssert.Contains(expiredResult.error, "expired");
    }

    [TestMethod]
    public void BuildConnectionString_MasksOrNormalizesToken()
    {
        var builder = new AccessTokenConnectionBuilder();
        var conn = new CrmConnection
        {
            Url = "https://org.crm.dynamics.com",
            AccessToken = "Bearer raw-token-123"
        };

        Assert.AreEqual("AuthType=AccessToken;Url=https://org.crm.dynamics.com;AccessToken=***;",
            builder.BuildConnectionString(conn, shouldMaskPassword: true));
        Assert.AreEqual("AuthType=AccessToken;Url=https://org.crm.dynamics.com;AccessToken=raw-token-123;",
            builder.BuildConnectionString(conn, shouldMaskPassword: false));
    }

    [TestMethod]
    public void LegacyConnectionBuilder_RoutesMasksAndParsesAccessToken()
    {
        var legacy = new LegacyConnectionBuilder();
        const string connStr = "AuthType=AccessToken;Url=https://org.crm.dynamics.com;AccessToken=raw-token-123;";

        Assert.IsTrue(legacy.ShouldUseCustomBuilder(connStr, out var parsedAuth));
        Assert.AreEqual("AccessToken", parsedAuth);

        var masked = legacy.PrepareConnectionString(connStr, maskSecrets: true);
        StringAssert.Contains(masked, "AccessToken=***");

        var crmConn = legacy.ParseConnectionString(connStr);
        Assert.AreEqual("AccessToken", crmConn.Type);
        Assert.AreEqual("https://org.crm.dynamics.com", crmConn.Url);
        Assert.AreEqual("raw-token-123", Helper.DecryptString(crmConn.AccessToken));
    }

    [TestMethod]
    public void CliArgsBuilder_BuildsAccessTokenArgs()
    {
        var conn = new CrmConnection
        {
            Type = "AccessToken",
            Url = "https://org.crm.dynamics.com",
            AccessToken = "tok-123"
        };

        var plain = CliArgsBuilder.Build(conn, encryptSecrets: false);
        Assert.AreEqual("--auth AccessToken --url \"https://org.crm.dynamics.com\" --accesstoken \"tok-123\"", plain);

        var encrypted = CliArgsBuilder.Build(conn, encryptSecrets: true);
        StringAssert.StartsWith(encrypted, "--auth AccessToken --url \"https://org.crm.dynamics.com\" --accesstoken \"");
        Assert.IsFalse(encrypted.Contains("tok-123", StringComparison.Ordinal));
    }

    [TestMethod]
    public void DevKitCommandArgs_AndMcpGroupValidation_HandleAccessToken()
    {
        var args = new DevKitCommandArgs
        {
            AuthType = "AccessToken",
            Url = "https://org.crm.dynamics.com"
        };
        Assert.IsTrue(args.HasExplicitConnectionArgs());
        Assert.IsFalse(args.HasCompleteExplicitConnectionArgs());

        args.AccessToken = "tok-123";
        Assert.IsTrue(args.HasCompleteExplicitConnectionArgs());

        var envArgs = new DevKitCommandArgs();
        var env = new Dictionary<string, string>
        {
            [ProjectEnvironment.AuthType] = "AccessToken",
            [ProjectEnvironment.Url] = "https://org.crm.dynamics.com",
            [ProjectEnvironment.AccessToken] = "env-tok",
            ["DEVKIT_1_AUTH_TYPE"] = "AccessToken",
            ["DEVKIT_1_URL"] = "https://org1.crm.dynamics.com",
            ["DEVKIT_1_ACCESS_TOKEN"] = "group1-tok"
        };
        envArgs.ResolveProjectEnvironmentDefaults(env);
        Assert.AreEqual("AccessToken", envArgs.AuthType);
        Assert.AreEqual("env-tok", envArgs.AccessToken);
        Assert.IsTrue(envArgs.ConnectionFromProjectEnvironment);

        var groupArgs = new DevKitCommandArgs();
        groupArgs.ResolveProjectEnvironmentDefaults(env, "1");
        Assert.AreEqual("https://org1.crm.dynamics.com", groupArgs.Url);
        Assert.AreEqual("group1-tok", groupArgs.AccessToken);

        var ex = Assert.ThrowsExactly<Exception>(() =>
            McpConnectionFactory.ValidateGroupRequiredFields("AccessToken", new CrmConnection { Url = "https://org1.crm.dynamics.com" }, "1"));
        StringAssert.Contains(ex.Message, "DEVKIT_1_ACCESS_TOKEN");

        McpConnectionFactory.ValidateGroupRequiredFields("AccessToken", new CrmConnection { Url = "https://org1.crm.dynamics.com", AccessToken = "group1-tok" }, "1");
    }
}
