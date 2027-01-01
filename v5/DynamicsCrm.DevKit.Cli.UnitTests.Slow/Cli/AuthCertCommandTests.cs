using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Shared.ConnectionBuilder;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Security.Cryptography.X509Certificates;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli;

[TestClass]
public sealed class AuthCertCommandTests
{
    [TestMethod]
    public void Validate_RejectsInvalidArguments()
    {
        Assert.IsNotNull(AuthCertCommand.Validate(new AuthCertCommandArgs { Name = "" }));
        Assert.IsNotNull(AuthCertCommand.Validate(new AuthCertCommandArgs { Name = "bad|name" }));
        Assert.IsNotNull(AuthCertCommand.Validate(new AuthCertCommandArgs { Name = "Ok", Years = 0 }));
        Assert.IsNotNull(AuthCertCommand.Validate(new AuthCertCommandArgs { Name = "Ok", Years = 11 }));
        Assert.IsNotNull(AuthCertCommand.Validate(new AuthCertCommandArgs { Name = "Ok", KeySize = 1024 }));
        Assert.IsNull(AuthCertCommand.Validate(new AuthCertCommandArgs { Name = "DevKit-SPN", Years = 2, KeySize = 2048 }));
        Assert.IsNull(AuthCertCommand.Validate(new AuthCertCommandArgs { Name = "DevKit-SPN", Years = 1, KeySize = 4096 }));
    }

    [TestMethod]
    public void GenerateCertificate_CreatesValidCerAndPfx_LoadableByCertificateConnectionBuilder()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"devkit-auth-cert-{Guid.NewGuid():N}");
        try
        {
            const string password = "UnitTestPfxPassword!2026";
            var settings = new AuthCertCommandArgs
            {
                Name = "DevKit-Test-App",
                OutputDirectory = tempDir,
                Years = 2,
                KeySize = 2048,
                Password = password,
                Install = false,
                Force = false
            };

            var result = AuthCertCommand.GenerateCertificate(settings);

            Assert.IsTrue(File.Exists(result.CerPath));
            Assert.IsTrue(File.Exists(result.PfxPath));
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Thumbprint));
            Assert.IsTrue(result.HasPassword);
            Assert.IsFalse(result.InstalledToStore);

            // .cer must be public-only (no private key)
            using var cer = X509CertificateLoader.LoadCertificateFromFile(result.CerPath);
            Assert.IsFalse(cer.HasPrivateKey);
            Assert.AreEqual(result.Thumbprint, cer.Thumbprint);

            // .pfx must load cleanly with CertificateConnectionBuilder and match thumbprint
            using var pfx = CertificateConnectionBuilder.LoadCertificateFromFile(result.PfxPath, password);
            Assert.IsTrue(pfx.HasPrivateKey);
            Assert.AreEqual(result.Thumbprint, pfx.Thumbprint);

            // Re-running without --force must fail
            Assert.Throws<IOException>(() => AuthCertCommand.GenerateCertificate(settings));

            // Re-running with --force must succeed and overwrite
            settings.Force = true;
            var overwritten = AuthCertCommand.GenerateCertificate(settings);
            Assert.IsTrue(File.Exists(overwritten.CerPath));
            Assert.IsTrue(File.Exists(overwritten.PfxPath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
