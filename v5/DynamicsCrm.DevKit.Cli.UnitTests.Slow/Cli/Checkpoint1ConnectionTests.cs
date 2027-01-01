using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.ConnectionBuilder;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli;

[TestClass]
public sealed class Checkpoint1ConnectionTests
{
    [TestMethod]
    public void FactoryAndRegistry_SupportCertificateAndAlias()
    {
        Assert.IsTrue(ConnectionBuilderFactory.IsSupported("Certificate"));
        Assert.IsTrue(ConnectionBuilderFactory.IsSupported("ClientCertificate"));
        Assert.IsInstanceOfType<CertificateConnectionBuilder>(ConnectionBuilderFactory.GetBuilder("Certificate"));
        Assert.IsInstanceOfType<CertificateConnectionBuilder>(ConnectionBuilderFactory.GetBuilder("ClientCertificate"));

        var meta = ConnectionTypeRegistry.GetMetadata("Certificate");
        var aliasMeta = ConnectionTypeRegistry.GetMetadata("ClientCertificate");
        Assert.IsNotNull(meta);
        Assert.AreSame(meta, aliasMeta);
        Assert.AreEqual("Certificate", meta.Type);
        Assert.IsTrue(meta.SupportedInVsix);
    }

    [TestMethod]
    public async Task CertificateBuilder_ValidateAsync_ChecksRequiredFields()
    {
        var builder = new CertificateConnectionBuilder();
        var validClientId = Guid.NewGuid().ToString();

        var (ok1, err1) = await builder.ValidateAsync(new CrmConnection { ClientId = validClientId, CertificateThumbprint = "AABB" });
        Assert.IsFalse(ok1);
        StringAssert.Contains(err1, "URL");

        var (ok2, err2) = await builder.ValidateAsync(new CrmConnection { Url = "http://org.crm.dynamics.com", ClientId = validClientId, CertificateThumbprint = "AABB" });
        Assert.IsFalse(ok2);
        StringAssert.Contains(err2, "HTTPS");

        var (ok3, err3) = await builder.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = "not-a-guid", CertificateThumbprint = "AABB" });
        Assert.IsFalse(ok3);
        StringAssert.Contains(err3, "GUID");

        var (ok4, err4) = await builder.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = validClientId });
        Assert.IsFalse(ok4);
        StringAssert.Contains(err4, "CertificateThumbprint");

        var (ok5, err5) = await builder.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = validClientId, CertificatePath = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.pfx") });
        Assert.IsFalse(ok5);
        StringAssert.Contains(err5, "not found");

        var (ok6, err6) = await builder.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = validClientId, CertificateThumbprint = "AABB", CertificateStoreName = "InvalidStore" });
        Assert.IsFalse(ok6);
        StringAssert.Contains(err6, "Invalid certificate store");

        var (ok7, err7) = await builder.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = validClientId, CertificateThumbprint = "aa:bb cc", CertificateStoreName = "My" });
        Assert.IsTrue(ok7);
        Assert.IsNull(err7);
    }

    [TestMethod]
    public void CertificateBuilder_LoadCertificateFromFile_LoadsSelfSignedPfxWithPlainAndEncryptedPassword()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devkit-cert-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var pfxPath = Path.Combine(tempDir, "test.pfx");
            var cerPath = Path.Combine(tempDir, "test.cer");
            const string rawPassword = "TestCertPassword!2026";

            using (var rsa = RSA.Create(2048))
            {
                var req = new CertificateRequest("CN=DevKitUnitTest", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using var selfSigned = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
                File.WriteAllBytes(pfxPath, selfSigned.Export(X509ContentType.Pfx, rawPassword));
                File.WriteAllBytes(cerPath, selfSigned.Export(X509ContentType.Cert));
            }

            using var loadedPlain = CertificateConnectionBuilder.LoadCertificateFromFile(pfxPath, rawPassword);
            Assert.IsTrue(loadedPlain.HasPrivateKey);

            var encrypted = Helper.EncryptString(rawPassword);
            using var loadedEncrypted = CertificateConnectionBuilder.LoadCertificateFromFile(pfxPath, encrypted);
            Assert.IsTrue(loadedEncrypted.HasPrivateKey);
            Assert.AreEqual(loadedPlain.Thumbprint, loadedEncrypted.Thumbprint);

            Assert.Throws<InvalidOperationException>(() =>
                CertificateConnectionBuilder.LoadCertificateFromFile(cerPath, null));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void CertificateBuilder_NormalizeThumbprint_StripsSpacesColonsAndBidiMarks()
    {
        var dirty = "\u200Eab:cd ef 01:23\u200F";
        Assert.AreEqual("ABCDEF0123", CertificateConnectionBuilder.NormalizeThumbprint(dirty));
    }

    [TestMethod]
    public void CertificateBuilder_BuildConnectionString_MasksPasswordAndIncludesTenantId()
    {
        var builder = new CertificateConnectionBuilder();
        var connThumb = new CrmConnection
        {
            Url = "https://org.crm.dynamics.com",
            ClientId = "11111111-1111-1111-1111-111111111111",
            TenantId = "22222222-2222-2222-2222-222222222222",
            CertificateThumbprint = "aa:bb cc",
            CertificateStoreName = "My"
        };
        var strThumb = builder.BuildConnectionString(connThumb);
        StringAssert.Contains(strThumb, "AuthType=Certificate;");
        StringAssert.Contains(strThumb, "Thumbprint=AABBCC;");
        StringAssert.Contains(strThumb, "StoreName=My;");
        StringAssert.Contains(strThumb, "TenantId=22222222-2222-2222-2222-222222222222;");

        var connPath = new CrmConnection
        {
            Url = "https://org.crm.dynamics.com",
            ClientId = "11111111-1111-1111-1111-111111111111",
            CertificatePath = "C:\\certs\\app.pfx",
            CertificatePassword = "super-secret-password"
        };
        var masked = builder.BuildConnectionString(connPath, shouldMaskPassword: true);
        StringAssert.Contains(masked, "CertificatePassword=***;");
        Assert.IsFalse(masked.Contains("super-secret-password", StringComparison.Ordinal));
    }

    [TestMethod]
    public void LegacyConnectionBuilder_RawPassthrough_PreservesSdkKeysDecryptsAndMasksSecrets()
    {
        var legacy = new LegacyConnectionBuilder();
        var encryptedSecret = Helper.EncryptString("MyPlainSecret!123");
        var rawConn = $"AuthType=Certificate;Url=https://org.crm.dynamics.com;ClientId=11111111-1111-1111-1111-111111111111;Thumbprint=AABBCCDD;StoreName=My;TenantId=22222222-2222-2222-2222-222222222222;RequireNewInstance=true;ClientSecret={encryptedSecret};";

        Assert.IsFalse(legacy.ShouldUseCustomBuilder(rawConn, out var authType));
        Assert.AreEqual("Certificate", authType);

        var prepared = legacy.PrepareConnectionString(rawConn, maskSecrets: false);
        StringAssert.Contains(prepared, "Thumbprint=AABBCCDD;");
        StringAssert.Contains(prepared, "StoreName=My;");
        StringAssert.Contains(prepared, "TenantId=22222222-2222-2222-2222-222222222222;");
        StringAssert.Contains(prepared, "RequireNewInstance=true;");
        StringAssert.Contains(prepared, "ClientSecret=MyPlainSecret!123;");

        var masked = legacy.PrepareConnectionString(rawConn, maskSecrets: true);
        StringAssert.Contains(masked, "ClientSecret=***;");
        Assert.IsFalse(masked.Contains("MyPlainSecret!123", StringComparison.Ordinal));

        Assert.IsTrue(legacy.ShouldUseCustomBuilder("AuthType=FromPac;Profile=DEV;", out _));
        Assert.IsTrue(legacy.ShouldUseCustomBuilder("AuthType=Interactive;Url=https://org.crm.dynamics.com;", out _));
        Assert.IsTrue(legacy.ShouldUseCustomBuilder("AuthType=DeviceCode;Url=https://org.crm.dynamics.com;", out _));
    }

    [TestMethod]
    public void DevKitCommandArgs_ResolvesTenantIdAndCertificateKeysFromProjectEnv()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["DEVKIT_1_AUTH_TYPE"] = "Certificate",
            ["DEVKIT_1_URL"] = "https://org.crm.dynamics.com",
            ["DEVKIT_1_CLIENT_ID"] = "11111111-1111-1111-1111-111111111111",
            ["DEVKIT_1_TENANT_ID"] = "22222222-2222-2222-2222-222222222222",
            ["DEVKIT_1_CERT_THUMBPRINT"] = "AABBCCDD",
            ["DEVKIT_1_CERT_STORE"] = "My",
            ["DEVKIT_1_ALIAS"] = "cert-env"
        };

        var snapshot = new McpConnectionSnapshot(env, "cert-env");
        Assert.AreEqual("1", snapshot.StartupEnvId);
        var args = snapshot.CreateGroupArgs("1", dryRunFlag: false);

        Assert.AreEqual("Certificate", args.AuthType);
        Assert.AreEqual("22222222-2222-2222-2222-222222222222", args.TenantId);
        Assert.AreEqual("AABBCCDD", args.CertThumbprint);
        Assert.AreEqual("My", args.CertStore);
        Assert.IsTrue(args.HasCompleteExplicitConnectionArgs());
    }

    [TestMethod]
    public void CliArgsBuilder_CertificateAndTenantId_BuildsExpectedArguments()
    {
        var certThumbArgs = CliArgsBuilder.Build(new CrmConnection
        {
            Type = "Certificate",
            Url = "https://org.crm.dynamics.com",
            ClientId = "11111111-1111-1111-1111-111111111111",
            TenantId = "22222222-2222-2222-2222-222222222222",
            CertificateThumbprint = "AABBCCDD",
            CertificateStoreName = "My"
        });
        StringAssert.Contains(certThumbArgs, "--auth Certificate");
        StringAssert.Contains(certThumbArgs, "--tenantid \"22222222-2222-2222-2222-222222222222\"");
        StringAssert.Contains(certThumbArgs, "--certthumbprint \"AABBCCDD\"");
        StringAssert.Contains(certThumbArgs, "--certstore \"My\"");
    }

    [TestMethod]
    public void DevKitCommandArgs_SdkLoginProperty_IsRemoved()
    {
        Assert.IsNull(typeof(DevKitCommandArgs).GetProperty("SdkLogin"));
    }
}
