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
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

[TestClass]
public sealed class CurrencyOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static Entity MakeCurrency(Guid id, string iso = "EUR", decimal rate = 0.92m, int precision = 2)
    {
        var e = new Entity("transactioncurrency", id);
        e["isocurrencycode"] = iso;
        e["currencyname"] = iso == "USD" ? "US Dollar" : "Euro";
        e["currencysymbol"] = iso == "USD" ? "$" : "€";
        e["currencyprecision"] = precision;
        e["exchangerate"] = rate;
        e["statecode"] = new OptionSetValue(0);
        e["statuscode"] = new OptionSetValue(1);
        return e;
    }

    [TestMethod]
    public async Task RunAsync_CoversListDetailCreateUpdateSetRateAndBaseProtection()
    {
        var fake = new FakeSdkClient();
        var baseId = Guid.NewGuid();
        var eurId = Guid.NewGuid();
        fake.OnRetrieve = (en, id, _) => id == baseId ? MakeCurrency(baseId, "USD", 1.0m) : MakeCurrency(eurId, "EUR", 0.92m);
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "organization")
                return new EntityCollection(new List<Entity> { new("organization") { ["basecurrencyid"] = new EntityReference("transactioncurrency", baseId) } });
            return new EntityCollection(new List<Entity> { MakeCurrency(baseId, "USD", 1.0m), MakeCurrency(eurId, "EUR", 0.92m) });
        };

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        Assert.IsTrue((await CurrencyOperations.RunAsync(bundle, "bogus", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await CurrencyOperations.RunAsync(bundle, "list", null, P("""{"filter":"EU","include_inactive":true}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await CurrencyOperations.RunAsync(bundle, "detail", "", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await CurrencyOperations.RunAsync(bundle, "detail", eurId.ToString("D"), P("""{}"""), null, CancellationToken.None)).IsError == true);

        // Create validation errors
        Assert.IsTrue((await CurrencyOperations.RunAsync(bundle, "create", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await CurrencyOperations.RunAsync(bundle, "create", null, P("""{"iso_code":"INVALID","name":"X","symbol":"X","precision":2,"exchange_rate":1}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await CurrencyOperations.RunAsync(bundle, "create", null, P("""{"iso_code":"GBP","name":"Pound","symbol":"£","precision":9,"exchange_rate":0.8}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await CurrencyOperations.RunAsync(bundle, "create", null, P("""{"iso_code":"GBP","name":"Pound","symbol":"£","precision":2,"exchange_rate":-1}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await CurrencyOperations.RunAsync(dry, "create", null, P("""{"iso_code":"GBP","name":"Pound","symbol":"£","precision":2,"exchange_rate":0.8}"""), null, CancellationToken.None));

        // Base currency set_rate blocked
        Assert.IsTrue((await CurrencyOperations.RunAsync(bundle, "set_rate", baseId.ToString("D"), P("""{"exchange_rate":2.0}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await CurrencyOperations.RunAsync(dry, "set_rate", eurId.ToString("D"), P("""{"exchange_rate":0.95}"""), null, CancellationToken.None)).IsError == true);

        // Update dry-run
        Assert.IsTrue((await CurrencyOperations.RunAsync(bundle, "update", eurId.ToString("D"), P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await CurrencyOperations.RunAsync(dry, "update", eurId.ToString("D"), P("""{"name":"Euro Updated","symbol":"EUR","precision":3}"""), null, CancellationToken.None)).IsError == true);
    }
}
