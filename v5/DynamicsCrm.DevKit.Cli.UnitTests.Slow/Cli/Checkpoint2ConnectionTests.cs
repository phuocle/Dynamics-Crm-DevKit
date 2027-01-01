using Azure.Identity;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.ConnectionBuilder;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli;

[TestClass]
public sealed class Checkpoint2ConnectionTests
{
    // ── CloudAuthorityHelper ───────────────────────────────────────────

    [TestMethod]
    [DataRow("https://org.crm.dynamics.com", "https://login.microsoftonline.com")]
    [DataRow("https://org.crm5.dynamics.com", "https://login.microsoftonline.com")]
    [DataRow("https://org.crm9.dynamics.com", "https://login.microsoftonline.com")]
    [DataRow("https://org.crm.microsoftdynamics.us", "https://login.microsoftonline.us")]
    [DataRow("https://ORG.CRM.MICROSOFTDYNAMICS.US/", "https://login.microsoftonline.us")]
    [DataRow("https://org.crm.appsplatform.us", "https://login.microsoftonline.us")]
    [DataRow("https://org.crm.dynamics.cn", "https://login.chinacloudapi.cn")]
    [DataRow("", "https://login.microsoftonline.com")]
    [DataRow("not-a-url", "https://login.microsoftonline.com")]
    public void CloudAuthorityHelper_GetAuthorityHostUrl_MapsSovereignClouds(string url, string expectedHost)
    {
        Assert.AreEqual(expectedHost, CloudAuthorityHelper.GetAuthorityHostUrl(url));
    }

    [TestMethod]
    public void CloudAuthorityHelper_GetAuthorityHost_ReturnsAzureAuthorityHosts()
    {
        Assert.AreEqual(AzureAuthorityHosts.AzurePublicCloud, CloudAuthorityHelper.GetAuthorityHost("https://org.crm.dynamics.com"));
        Assert.AreEqual(AzureAuthorityHosts.AzurePublicCloud, CloudAuthorityHelper.GetAuthorityHost("https://org.crm9.dynamics.com"));
        Assert.AreEqual(AzureAuthorityHosts.AzureGovernment, CloudAuthorityHelper.GetAuthorityHost("https://org.crm.microsoftdynamics.us"));
        Assert.AreEqual(AzureAuthorityHosts.AzureGovernment, CloudAuthorityHelper.GetAuthorityHost("https://org.crm.appsplatform.us"));
        Assert.AreEqual(AzureAuthorityHosts.AzureChina, CloudAuthorityHelper.GetAuthorityHost("https://org.crm.dynamics.cn"));
    }

    [TestMethod]
    public void CloudAuthorityHelper_GetAuthorityUrl_IncludesTenantOrCommon()
    {
        Assert.AreEqual("https://login.microsoftonline.com/common", CloudAuthorityHelper.GetAuthorityUrl("https://org.crm.dynamics.com"));
        Assert.AreEqual("https://login.microsoftonline.us/common", CloudAuthorityHelper.GetAuthorityUrl("https://org.crm.microsoftdynamics.us"));
        Assert.AreEqual("https://login.chinacloudapi.cn/common", CloudAuthorityHelper.GetAuthorityUrl("https://org.crm.dynamics.cn"));

        const string tenantId = "11111111-1111-1111-1111-111111111111";
        Assert.AreEqual($"https://login.microsoftonline.us/{tenantId}", CloudAuthorityHelper.GetAuthorityUrl("https://org.crm.appsplatform.us", $" {tenantId} "));
        Assert.AreEqual($"https://login.chinacloudapi.cn/{tenantId}", CloudAuthorityHelper.GetAuthorityUrl("https://org.crm.dynamics.cn", tenantId));
    }

    [TestMethod]
    public void CloudAuthorityHelper_GetDataverseScope_AppendsDefaultScope()
    {
        Assert.AreEqual("https://org.crm.dynamics.com/.default", CloudAuthorityHelper.GetDataverseScope("https://org.crm.dynamics.com"));
        Assert.AreEqual("https://org.crm.microsoftdynamics.us/.default", CloudAuthorityHelper.GetDataverseScope("https://org.crm.microsoftdynamics.us/"));
        Assert.ThrowsExactly<ArgumentException>(() => CloudAuthorityHelper.GetDataverseScope(""));
        Assert.ThrowsExactly<ArgumentException>(() => CloudAuthorityHelper.GetDataverseScope("not-a-url"));
    }

    // ── Factory & Registry (including VSIX parity) ─────────────────────

    [TestMethod]
    public void FactoryAndRegistry_SupportAzureIdentityTypesAndVsixParity()
    {
        Assert.IsTrue(ConnectionBuilderFactory.IsSupported(ConnectionType.DefaultAzure));
        Assert.IsTrue(ConnectionBuilderFactory.IsSupported(ConnectionType.ManagedIdentity));
        Assert.IsTrue(ConnectionBuilderFactory.IsSupported(ConnectionType.WorkloadIdentity));

        Assert.IsInstanceOfType<DefaultAzureConnectionBuilder>(ConnectionBuilderFactory.GetBuilder("DefaultAzure"));
        Assert.IsInstanceOfType<ManagedIdentityConnectionBuilder>(ConnectionBuilderFactory.GetBuilder("ManagedIdentity"));
        Assert.IsInstanceOfType<WorkloadIdentityConnectionBuilder>(ConnectionBuilderFactory.GetBuilder("WorkloadIdentity"));

        var defaultMeta = ConnectionTypeRegistry.GetMetadata("DefaultAzure");
        var miMeta = ConnectionTypeRegistry.GetMetadata("ManagedIdentity");
        var wiMeta = ConnectionTypeRegistry.GetMetadata("WorkloadIdentity");

        Assert.IsNotNull(defaultMeta);
        Assert.IsNotNull(miMeta);
        Assert.IsNotNull(wiMeta);

        Assert.IsTrue(defaultMeta.SupportedInVsix, "DefaultAzure must be available in VSIX.");
        Assert.IsFalse(miMeta.SupportedInVsix, "ManagedIdentity is CLI/MCP only.");
        Assert.IsFalse(wiMeta.SupportedInVsix, "WorkloadIdentity is CLI/MCP only.");

        var vsixTypes = ConnectionTypeRegistry.GetSupportedTypes(vsixOnly: true).Select(t => t.Type).ToList();
        Assert.AreEqual(8, vsixTypes.Count, "VSIX should expose exactly 8 connection types.");
        CollectionAssert.Contains(vsixTypes, "DefaultAzure");
        CollectionAssert.DoesNotContain(vsixTypes, "ManagedIdentity");
        CollectionAssert.DoesNotContain(vsixTypes, "WorkloadIdentity");
    }

    // ── DefaultAzureConnectionBuilder ──────────────────────────────────

    [TestMethod]
    public async Task DefaultAzureBuilder_ValidateAndOptionsAndConnectionString()
    {
        var builder = new DefaultAzureConnectionBuilder();
        Assert.AreEqual(ConnectionType.DefaultAzure, builder.Type);

        var (ok1, err1) = await builder.ValidateAsync(new CrmConnection());
        Assert.IsFalse(ok1);
        StringAssert.Contains(err1, "URL");

        var (ok2, err2) = await builder.ValidateAsync(new CrmConnection { Url = "http://org.crm.dynamics.com" });
        Assert.IsFalse(ok2);
        StringAssert.Contains(err2, "HTTPS");

        var (ok3, err3) = await builder.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = "bad-guid" });
        Assert.IsFalse(ok3);
        StringAssert.Contains(err3, "GUID");

        var clientId = Guid.NewGuid().ToString();
        var tenantId = Guid.NewGuid().ToString();
        var conn = new CrmConnection
        {
            Url = "https://org.crm.microsoftdynamics.us",
            TenantId = tenantId,
            ClientId = clientId
        };

        var (ok4, err4) = await builder.ValidateAsync(conn);
        Assert.IsTrue(ok4);
        Assert.IsNull(err4);

        var options = DefaultAzureConnectionBuilder.CreateOptions(conn);
        Assert.AreEqual(AzureAuthorityHosts.AzureGovernment, options.AuthorityHost);
        Assert.AreEqual(tenantId, options.TenantId);
        Assert.AreEqual(clientId, options.ManagedIdentityClientId);
        Assert.IsTrue(options.ExcludeInteractiveBrowserCredential);

        Assert.IsInstanceOfType<DefaultAzureCredential>(DefaultAzureConnectionBuilder.CreateCredential(conn));

        var connStr = builder.BuildConnectionString(conn);
        StringAssert.Contains(connStr, "AuthType=DefaultAzure;");
        StringAssert.Contains(connStr, "Url=https://org.crm.microsoftdynamics.us;");
        StringAssert.Contains(connStr, $"TenantId={tenantId};");
        StringAssert.Contains(connStr, $"ClientId={clientId};");
    }

    // ── ManagedIdentityConnectionBuilder ───────────────────────────────

    [TestMethod]
    public async Task ManagedIdentityBuilder_ValidateAndOptionsAndConnectionString()
    {
        var builder = new ManagedIdentityConnectionBuilder();
        Assert.AreEqual(ConnectionType.ManagedIdentity, builder.Type);

        var (ok1, err1) = await builder.ValidateAsync(new CrmConnection());
        Assert.IsFalse(ok1);
        StringAssert.Contains(err1, "URL");

        var (ok2, err2) = await builder.ValidateAsync(new CrmConnection { Url = "http://org.crm.dynamics.com" });
        Assert.IsFalse(ok2);
        StringAssert.Contains(err2, "HTTPS");

        var (ok3, err3) = await builder.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = "not-a-guid" });
        Assert.IsFalse(ok3);
        StringAssert.Contains(err3, "GUID");

        // System-Assigned MI
        var sysConn = new CrmConnection { Url = "https://org.crm.dynamics.cn" };
        var (ok4, err4) = await builder.ValidateAsync(sysConn);
        Assert.IsTrue(ok4);
        Assert.IsNull(err4);

        var sysOptions = ManagedIdentityConnectionBuilder.CreateOptions(sysConn);
        Assert.AreEqual(AzureAuthorityHosts.AzureChina, sysOptions.AuthorityHost);
        Assert.IsInstanceOfType<ManagedIdentityCredential>(ManagedIdentityConnectionBuilder.CreateCredential(sysConn));
        Assert.AreEqual("AuthType=ManagedIdentity;Url=https://org.crm.dynamics.cn;", builder.BuildConnectionString(sysConn));

        // User-Assigned MI
        var uamiClientId = Guid.NewGuid().ToString();
        var userConn = new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = uamiClientId };
        var (ok5, err5) = await builder.ValidateAsync(userConn);
        Assert.IsTrue(ok5);
        Assert.IsNull(err5);

        var userOptions = ManagedIdentityConnectionBuilder.CreateOptions(userConn);
        Assert.AreEqual(AzureAuthorityHosts.AzurePublicCloud, userOptions.AuthorityHost);
        Assert.IsInstanceOfType<ManagedIdentityCredential>(ManagedIdentityConnectionBuilder.CreateCredential(userConn));
        Assert.AreEqual($"AuthType=ManagedIdentity;Url=https://org.crm.dynamics.com;ClientId={uamiClientId};", builder.BuildConnectionString(userConn));
    }

    // ── WorkloadIdentityConnectionBuilder ──────────────────────────────

    [TestMethod]
    public async Task WorkloadIdentityBuilder_ValidateAndOptionsAndConnectionString()
    {
        var builder = new WorkloadIdentityConnectionBuilder();
        Assert.AreEqual(ConnectionType.WorkloadIdentity, builder.Type);

        var (ok1, err1) = await builder.ValidateAsync(new CrmConnection());
        Assert.IsFalse(ok1);
        StringAssert.Contains(err1, "URL");

        var (ok2, err2) = await builder.ValidateAsync(new CrmConnection { Url = "http://org.crm.dynamics.com" });
        Assert.IsFalse(ok2);
        StringAssert.Contains(err2, "HTTPS");

        var (ok3, err3) = await builder.ValidateAsync(new CrmConnection { Url = "https://org.crm.dynamics.com", ClientId = "invalid" });
        Assert.IsFalse(ok3);
        StringAssert.Contains(err3, "GUID");

        var tenantId = Guid.NewGuid().ToString();
        var clientId = Guid.NewGuid().ToString();
        var conn = new CrmConnection
        {
            Url = "https://org.crm.appsplatform.us",
            TenantId = tenantId,
            ClientId = clientId
        };

        var (ok4, err4) = await builder.ValidateAsync(conn);
        Assert.IsTrue(ok4);
        Assert.IsNull(err4);

        var wiOptions = WorkloadIdentityConnectionBuilder.CreateWorkloadIdentityOptions(conn);
        Assert.AreEqual(AzureAuthorityHosts.AzureGovernment, wiOptions.AuthorityHost);
        Assert.AreEqual(tenantId, wiOptions.TenantId);
        Assert.AreEqual(clientId, wiOptions.ClientId);

        var cliOptions = WorkloadIdentityConnectionBuilder.CreateAzureCliOptions(conn);
        Assert.AreEqual(tenantId, cliOptions.TenantId);

        var psOptions = WorkloadIdentityConnectionBuilder.CreateAzurePowerShellOptions(conn);
        Assert.AreEqual(tenantId, psOptions.TenantId);

        Assert.IsInstanceOfType<ChainedTokenCredential>(WorkloadIdentityConnectionBuilder.CreateCredential(conn));

        var connStr = builder.BuildConnectionString(conn);
        StringAssert.Contains(connStr, "AuthType=WorkloadIdentity;");
        StringAssert.Contains(connStr, "Url=https://org.crm.appsplatform.us;");
        StringAssert.Contains(connStr, $"TenantId={tenantId};");
        StringAssert.Contains(connStr, $"ClientId={clientId};");
    }

    // ── CLI Args, CliArgsBuilder & MCP integration ─────────────────────

    [TestMethod]
    public void DevKitCommandArgs_HasCompleteExplicitConnectionArgs_SupportsAzureIdentityTypes()
    {
        foreach (var auth in new[] { "DefaultAzure", "ManagedIdentity", "WorkloadIdentity" })
        {
            var incomplete = new DevKitCommandArgs { AuthType = auth };
            Assert.IsFalse(incomplete.HasCompleteExplicitConnectionArgs(), $"{auth} without URL should be incomplete.");

            var complete = new DevKitCommandArgs { AuthType = auth, Url = "https://org.crm.dynamics.com" };
            Assert.IsTrue(complete.HasCompleteExplicitConnectionArgs(), $"{auth} with URL should be complete.");
        }
    }

    [TestMethod]
    public void CliArgsBuilder_BuildsArgsForAzureIdentityTypes()
    {
        var tenantId = "11111111-1111-1111-1111-111111111111";
        var clientId = "22222222-2222-2222-2222-222222222222";

        var defaultArgs = CliArgsBuilder.Build(new CrmConnection
        {
            Type = ConnectionType.DefaultAzure,
            Url = "https://org.crm.dynamics.com",
            TenantId = tenantId
        });
        Assert.AreEqual($"--auth DefaultAzure --url \"https://org.crm.dynamics.com\" --tenantid \"{tenantId}\"", defaultArgs);

        var miSysArgs = CliArgsBuilder.Build(new CrmConnection
        {
            Type = ConnectionType.ManagedIdentity,
            Url = "https://org.crm.dynamics.com"
        });
        Assert.AreEqual("--auth ManagedIdentity --url \"https://org.crm.dynamics.com\"", miSysArgs);

        var miUserArgs = CliArgsBuilder.Build(new CrmConnection
        {
            Type = ConnectionType.ManagedIdentity,
            Url = "https://org.crm.dynamics.com",
            ClientId = clientId
        });
        Assert.AreEqual($"--auth ManagedIdentity --url \"https://org.crm.dynamics.com\" --clientid \"{clientId}\"", miUserArgs);

        var wiArgs = CliArgsBuilder.Build(new CrmConnection
        {
            Type = ConnectionType.WorkloadIdentity,
            Url = "https://org.crm.dynamics.com",
            TenantId = tenantId,
            ClientId = clientId
        });
        Assert.AreEqual($"--auth WorkloadIdentity --url \"https://org.crm.dynamics.com\" --tenantid \"{tenantId}\" --clientid \"{clientId}\"", wiArgs);
    }

    [TestMethod]
    public async Task McpConnectionFactory_ConnectModernAsync_RejectsMissingUrlForAzureIdentityTypes()
    {
        foreach (var auth in new[] { "DefaultAzure", "ManagedIdentity", "WorkloadIdentity" })
        {
            var args = new McpCommandArgs { AuthType = auth };
            var ex = await Assert.ThrowsExactlyAsync<Exception>(() => McpConnectionFactory.ConnectModernAsync(args));
            StringAssert.Contains(ex.Message, "--url is required");
        }
    }
}
