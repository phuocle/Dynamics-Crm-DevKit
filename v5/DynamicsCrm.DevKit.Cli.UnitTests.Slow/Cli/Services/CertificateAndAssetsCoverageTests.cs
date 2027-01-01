#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Shared.ConnectionBuilder;
using DynamicsCrm.DevKit.Shared.Models;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Services;

[TestClass]
public sealed class CertificateAndAssetsCoverageTests
{
    private string _dir = "";

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "devkit-cert-cov-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    [TestMethod]
    public void LoadCertificateFromFile_CoversMissingNoPrivateKeyAndValidPfxAndPem()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => CertificateConnectionBuilder.LoadCertificateFromFile("", null));
        Assert.ThrowsExactly<FileNotFoundException>(() => CertificateConnectionBuilder.LoadCertificateFromFile(Path.Combine(_dir, "nope.pfx"), null));

        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=DevKitTest", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        // .cer without private key -> throws
        var cerPath = Path.Combine(_dir, "pub.cer");
        File.WriteAllBytes(cerPath, cert.Export(X509ContentType.Cert));
        Assert.ThrowsExactly<InvalidOperationException>(() => CertificateConnectionBuilder.LoadCertificateFromFile(cerPath, null));

        // .pfx with private key (no password) -> succeeds
        var pfxPath = Path.Combine(_dir, "self.pfx");
        File.WriteAllBytes(pfxPath, cert.Export(X509ContentType.Pfx));
        using var loadedPfx = CertificateConnectionBuilder.LoadCertificateFromFile(pfxPath, null);
        Assert.IsTrue(loadedPfx.HasPrivateKey);

        // .pem without password -> succeeds when key included
        var pemPath = Path.Combine(_dir, "self.pem");
        File.WriteAllText(pemPath, cert.ExportCertificatePem() + "\n" + rsa.ExportPkcs8PrivateKeyPem());
        using var loadedPem = CertificateConnectionBuilder.LoadCertificateFromFile(pemPath, null);
        Assert.IsTrue(loadedPem.HasPrivateKey);

        // Store errors
        Assert.ThrowsExactly<InvalidOperationException>(() => CertificateConnectionBuilder.LoadCertificateFromStore("", StoreName.My));
    }

    [TestMethod]
    public async Task CertificateConnectionBuilder_ValidateAndCreate_InvalidThrows()
    {
        var b = new CertificateConnectionBuilder();
        Assert.AreEqual("Certificate", b.Type);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => b.CreateServiceClientAsync(new CrmConnection { Url = "" }));
    }

    [TestMethod]
    public async Task ManageAssetsTool_ValidatesResourceAndPayloadKeys()
    {
        var tool = new ManageAssetsTool(A.Fake<IMcpConnectionResolver>());
        Assert.IsTrue((await tool.InvokeAsync(resource: "")).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "bogus")).IsError == true);

        var badKey = JsonNode.Parse("""{"unknown_key":1}""") as JsonObject;
        Assert.IsTrue((await tool.InvokeAsync(resource: "webresource", action: "list", payload: badKey)).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "report", action: "list", payload: badKey)).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "document_template", action: "list", payload: badKey)).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "document_template", action: "list", solution_name: "MySol")).IsError == true);
    }
}
