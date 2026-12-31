#nullable enable
using DynamicsCrm.DevKit.Shared.ConnectionBuilder;
using DynamicsCrm.DevKit.Shared.ConnectionBuilder.Metadata;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Services;

[TestClass]
public sealed class ConnectionBuildersCoverageTests
{
    [TestMethod]
    public void CertificateTypeMetadata_ExposesAllFieldsAndProperties()
    {
        var meta = new CertificateTypeMetadata();
        Assert.AreEqual("Certificate", meta.Type);
        Assert.IsFalse(string.IsNullOrWhiteSpace(meta.DisplayName));
        Assert.IsFalse(string.IsNullOrWhiteSpace(meta.Description));
        Assert.IsTrue(meta.SupportedInVsix);
        Assert.AreEqual(5, meta.Fields.Count);
        foreach (var f in meta.Fields)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(f.FieldName));
            Assert.IsFalse(string.IsNullOrWhiteSpace(f.Label));
            Assert.IsFalse(string.IsNullOrWhiteSpace(f.Placeholder));
            Assert.IsTrue(f.DisplayOrder > 0);
        }
        Assert.IsTrue(meta.Fields[4].IsPassword);
    }

    [TestMethod]
    public async Task DeviceCodeConnectionBuilder_ValidateAndBuildConnectionString()
    {
        var b = new DeviceCodeConnectionBuilder();
        Assert.AreEqual("DeviceCode", b.Type);

        Assert.IsFalse((await b.ValidateAsync(new CrmConnection { Url = "" })).isValid);
        Assert.IsFalse((await b.ValidateAsync(new CrmConnection { Url = "not-a-url" })).isValid);
        Assert.IsFalse((await b.ValidateAsync(new CrmConnection { Url = "http://org.crm.dynamics.com" })).isValid);
        Assert.IsFalse((await b.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = "bad" })).isValid);
        Assert.IsTrue((await b.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = Guid.NewGuid().ToString("D") })).isValid);
        Assert.IsTrue((await b.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com" })).isValid);

        StringAssert.Contains(b.BuildConnectionString(new CrmConnection { Url = "https://org.crm.dynamics.com" }), "AuthType=DeviceCode;");
        var cid = Guid.NewGuid().ToString("D");
        StringAssert.Contains(b.BuildConnectionString(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = cid }), cid);
    }

    [TestMethod]
    public async Task InteractiveConnectionBuilder_ValidateAndBuildConnectionString()
    {
        var b = new InteractiveConnectionBuilder();
        Assert.AreEqual("Interactive", b.Type);

        Assert.IsFalse((await b.ValidateAsync(new CrmConnection { Url = "" })).isValid);
        Assert.IsFalse((await b.ValidateAsync(new CrmConnection { Url = "not-a-url" })).isValid);
        Assert.IsFalse((await b.ValidateAsync(new CrmConnection { Url = "http://org.crm.dynamics.com" })).isValid);
        Assert.IsFalse((await b.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = "bad" })).isValid);
        Assert.IsTrue((await b.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = Guid.NewGuid().ToString("D") })).isValid);
        Assert.IsTrue((await b.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com" })).isValid);

        StringAssert.Contains(b.BuildConnectionString(new CrmConnection { Url = "https://org.crm.dynamics.com" }), "AuthType=Interactive;");
        var cid = Guid.NewGuid().ToString("D");
        StringAssert.Contains(b.BuildConnectionString(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = cid }), cid);
    }

    [TestMethod]
    public async Task ManagedIdentityConnectionBuilder_ValidateOptionsCredentialAndBuildConnectionString()
    {
        var b = new ManagedIdentityConnectionBuilder();
        Assert.AreEqual("ManagedIdentity", b.Type);

        Assert.IsFalse((await b.ValidateAsync(null!)).isValid);
        Assert.IsFalse((await b.ValidateAsync(new CrmConnection { Url = "" })).isValid);
        Assert.IsFalse((await b.ValidateAsync(new CrmConnection { Url = "http://org.crm.dynamics.com" })).isValid);
        Assert.IsFalse((await b.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = "not-a-guid" })).isValid);
        var cid = Guid.NewGuid().ToString("D");
        Assert.IsTrue((await b.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = cid })).isValid);
        Assert.IsTrue((await b.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com" })).isValid);

        var optSys = ManagedIdentityConnectionBuilder.CreateOptions(new CrmConnection { Url = "https://org.crm.dynamics.com" });
        Assert.IsNotNull(optSys);
        var optUser = ManagedIdentityConnectionBuilder.CreateOptions(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = cid });
        Assert.IsNotNull(optUser);
        Assert.IsNotNull(ManagedIdentityConnectionBuilder.CreateCredential(new CrmConnection { Url = "https://org.crm.dynamics.com" }));

        StringAssert.Contains(b.BuildConnectionString(new CrmConnection { Url = "https://org.crm.dynamics.com" }), "AuthType=ManagedIdentity;");
        StringAssert.Contains(b.BuildConnectionString(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = cid }), cid);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => b.CreateServiceClientAsync(new CrmConnection { Url = "" }));
    }
}
