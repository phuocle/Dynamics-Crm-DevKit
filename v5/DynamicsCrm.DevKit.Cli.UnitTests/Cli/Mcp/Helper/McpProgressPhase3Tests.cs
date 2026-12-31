#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Helper;

[TestClass]
public class McpProgressPhase3Tests
{
    [TestMethod]
    public void ExecuteFetchXmlTool_GetAllMultiPage_EmitsIndeterminateProgress()
    {
        using var fake = new FakeSdkClient();
        var call = 0;
        fake.OnRetrieveMultiple = _ =>
        {
            call++;
            return call == 1
                ? new EntityCollection([new Entity("account", Guid.NewGuid()) { ["name"] = "A1" }]) { MoreRecords = true, PagingCookie = "cookie-1" }
                : new EntityCollection([new Entity("account", Guid.NewGuid()) { ["name"] = "A2" }]) { MoreRecords = false };
        };

        var sent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(sent, "fx-1")))
        {
            var tool = new ExecuteFetchXmlTool(fake.Client);
            var res = tool.execute_fetchxml("<fetch><entity name='account'><attribute name='name'/></entity></fetch>", max_records: 5000, get_all: true);
            Assert.IsFalse(res.IsError == true);
        }

        Assert.AreEqual(2, sent.Count);
        Assert.IsTrue(sent.All(p => p.Progress.Total == null));
        StringAssert.Contains(sent[0].Progress.Message, "page 2");
        StringAssert.Contains(sent[1].Progress.Message, "2 page(s)");
    }

    [TestMethod]
    public void ActivityPoaReport_FallbackPaging_EmitsIndeterminateProgress()
    {
        using var fake = new FakeSdkClient();
        var emailMeta = new EntityMetadata { LogicalName = "email", SchemaName = "Email", MetadataId = Guid.NewGuid() };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsActivity))!.SetValue(emailMeta, true);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ObjectTypeCode))!.SetValue(emailMeta, 4202);

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { emailMeta } } },
            _ => new OrganizationResponse()
        };

        var concreteFallbackPage = 0;
        fake.OnRetrieveMultiple = q =>
        {
            var fetch = ((FetchExpression)q).Query;
            if (fetch.Contains("aggregate=\"true\"", StringComparison.OrdinalIgnoreCase))
            {
                if (!fetch.Contains("4200", StringComparison.Ordinal))
                    throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x8004E023) }, "AggregateQueryRecordLimit");
                return new EntityCollection { MoreRecords = false };
            }

            concreteFallbackPage++;
            var row = new Entity("principalobjectaccess", Guid.NewGuid())
            {
                ["direct_mask"] = new AliasedValue("principalobjectaccess", "accessrightsmask", 1),
                ["inherited_mask"] = new AliasedValue("principalobjectaccess", "inheritedaccessrightsmask", 0),
                ["activity_type"] = new AliasedValue("principalobjectaccess", "objecttypecode", "email")
            };
            return concreteFallbackPage == 1
                ? new EntityCollection([row]) { MoreRecords = true, PagingCookie = "poa-cookie-1" }
                : new EntityCollection([row]) { MoreRecords = false };
        };

        var sent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(sent, "poa-1")))
        {
            var res = ActivityPoaReport.Inspect(fake.Client, null, null, CancellationToken.None);
            Assert.IsFalse(res.IsError == true);
        }

        Assert.AreEqual(3, sent.Count);
        Assert.IsTrue(sent.All(p => p.Progress.Total == null));
        StringAssert.Contains(sent[0].Progress.Message, "page 1");
        StringAssert.Contains(sent[1].Progress.Message, "page 2");
        StringAssert.Contains(sent[2].Progress.Message, "2 page(s)");
    }

    [TestMethod]
    public void MobileOfflineProfileOperations_Publish_EmitsProgressOnLiveAndSkipsDryRun()
    {
        using var fake = new FakeSdkClient();
        var profileId = Guid.NewGuid();
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            PublishXmlRequest => new PublishXmlResponse(),
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            if (q is QueryExpression qe && qe.EntityName == "mobileofflineprofile")
                return new EntityCollection([new Entity("mobileofflineprofile", profileId) { ["name"] = "Field Sales" }]);
            return new EntityCollection();
        };

        var drySent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(drySent, "mop-dry")))
        {
            var res = MobileOfflineProfileOperations.Run(CreateBundle(fake, dryRun: true), "publish", null, profileId.ToString("D"), null, McpPayload.From(null), CancellationToken.None, null);
            Assert.IsFalse(res.IsError == true);
        }
        Assert.AreEqual(0, drySent.Count);

        var liveSent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(liveSent, "mop-live")))
        {
            var res = MobileOfflineProfileOperations.Run(CreateBundle(fake, dryRun: false), "publish", null, profileId.ToString("D"), null, McpPayload.From(null), CancellationToken.None, null);
            Assert.IsFalse(res.IsError == true);
        }
        Assert.AreEqual(2, liveSent.Count);
        CollectionAssert.AreEqual(new[] { 1f, 2f }, liveSent.Select(p => p.Progress.Progress).ToList());
    }

    private static McpProgressReporter CreateReporter(List<ProgressNotificationParams> sink, string token) =>
        new((p, _) => { sink.Add(p); return Task.CompletedTask; }, new ProgressToken(token), minIntervalMs: 0);

    private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
        new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

    private sealed class FakeConnInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://wu01-test.example.invalid");
        public string ConnectedOrgFriendlyName => "WU01 Test";
        public string ConnectedOrgUniqueName => "wu01test";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "test";
    }
}
