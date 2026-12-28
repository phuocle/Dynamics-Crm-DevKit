#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Admin;

[TestClass]
public sealed class ServiceEndpointOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task Register_CoversWebhookAndServiceBusValidationBranches()
    {
        var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        var bundle = MakeBundle(fake);

        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "bogus", null, P("""{}"""), null, CancellationToken.None)).IsError == true);

        // Missing/invalid auth_type for webhook
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"EP1","contract":"webhook","url":"https://hooks.example.com/a"}"""), null, CancellationToken.None)).IsError == true);

        // Webhook with namespace_address (forbidden)
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"EP1","contract":"webhook","namespace_address":"sb://ns.servicebus.windows.net/","auth_type":"webhook_key","auth_value":"k"}"""), null, CancellationToken.None)).IsError == true);

        // Webhook missing url
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"EP1","contract":"webhook","auth_type":"webhook_key","auth_value":"k"}"""), null, CancellationToken.None)).IsError == true);

        // Webhook non-https url
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"EP1","contract":"webhook","url":"http://hooks.example.com/a","auth_type":"webhook_key","auth_value":"k"}"""), null, CancellationToken.None)).IsError == true);

        // Webhook url with userinfo
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"EP1","contract":"webhook","url":"https://user:pass@hooks.example.com/a","auth_type":"webhook_key","auth_value":"k"}"""), null, CancellationToken.None)).IsError == true);

        // Webhook invalid auth type (sas_key)
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"EP1","contract":"webhook","url":"https://hooks.example.com/a","auth_type":"sas_key","auth_value":"k"}"""), null, CancellationToken.None)).IsError == true);

        // Webhook missing auth_value
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"EP1","contract":"webhook","url":"https://hooks.example.com/a","auth_type":"webhook_key"}"""), null, CancellationToken.None)).IsError == true);

        // Service Bus with url (forbidden)
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"SB1","contract":"queue","url":"https://example.com","auth_type":"sas_key"}"""), null, CancellationToken.None)).IsError == true);

        // Service Bus missing namespace_address
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"SB1","contract":"queue","path":"q1","auth_type":"sas_key","sas_key_name":"p","sas_key":"k"}"""), null, CancellationToken.None)).IsError == true);

        // Service Bus invalid namespace_address scheme
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"SB1","contract":"queue","namespace_address":"http://ns.example.com","path":"q1","auth_type":"sas_key","sas_key_name":"p","sas_key":"k"}"""), null, CancellationToken.None)).IsError == true);

        // Service Bus namespace_address with userinfo
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"SB1","contract":"queue","namespace_address":"sb://u:p@ns.servicebus.windows.net/","path":"q1","auth_type":"sas_key","sas_key_name":"p","sas_key":"k"}"""), null, CancellationToken.None)).IsError == true);

        // Service Bus missing path
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"SB1","contract":"queue","namespace_address":"sb://ns.servicebus.windows.net/","auth_type":"sas_key","sas_key_name":"p","sas_key":"k"}"""), null, CancellationToken.None)).IsError == true);

        // Service Bus invalid auth type (webhook_key)
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"SB1","contract":"queue","namespace_address":"sb://ns.servicebus.windows.net/","path":"q1","auth_type":"webhook_key"}"""), null, CancellationToken.None)).IsError == true);

        // Service Bus sas_key missing credentials
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"SB1","contract":"queue","namespace_address":"sb://ns.servicebus.windows.net/","path":"q1","auth_type":"sas_key","sas_key_name":"policy"}"""), null, CancellationToken.None)).IsError == true);

        // Service Bus sas_token missing auth_value
        Assert.IsTrue((await ServiceEndpointOperations.RunAsync(bundle, "register", null,
            P("""{"name":"SB1","contract":"event_hub","namespace_address":"sb://ns.servicebus.windows.net/","path":"hub1","auth_type":"sas_token"}"""), null, CancellationToken.None)).IsError == true);
    }
}
