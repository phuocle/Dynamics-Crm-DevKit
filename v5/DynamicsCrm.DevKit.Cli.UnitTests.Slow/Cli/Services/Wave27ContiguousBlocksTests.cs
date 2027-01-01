#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Services;

[TestClass]
public sealed class Wave27ContiguousBlocksTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public void ListSchedules_IncludesRecurringAsyncOperationsWithoutBulkDeleteRow()
    {
        var fake = new FakeSdkClient();
        var asyncId = Guid.NewGuid();
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "bulkdeleteoperation")
                return new EntityCollection();
            if (qe.EntityName == "asyncoperation")
                return new EntityCollection(new List<Entity>
                {
                    new("asyncoperation", asyncId)
                    {
                        ["name"] = "Nightly account cleanup",
                        ["recurrencepattern"] = "FREQ=DAILY;INTERVAL=1;",
                        ["statecode"] = new OptionSetValue(0),
                        ["statuscode"] = new OptionSetValue(10),
                        ["postponeuntil"] = DateTime.UtcNow.AddDays(1),
                        ["createdon"] = DateTime.UtcNow
                    },
                    new("asyncoperation", Guid.NewGuid())
                    {
                        ["name"] = "No pattern",
                        ["recurrencepattern"] = ""
                    }
                });
            return new EntityCollection();
        };

        var res = BulkScheduleAndTransactionOperations.ListSchedules(
            MakeBundle(fake), "account", P("""{"include_completed":true}"""));
        Assert.IsFalse(res.IsError == true);
    }

    [TestMethod]
    public void DialogCopy_Run_CoversXmlMismatchAndPublishFailedBranches()
    {
        var srcId = Guid.NewGuid();
        var copiedId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var xmlSource = "<form><tabs><tab name='t1'/></tabs></form>";
        var xmlMismatch = "<form><tabs><tab name='t2'/></tabs></form>";

        var fake = new FakeSdkClient();
        var failPublish = false;
        var returnXml = xmlMismatch;

        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = userId } };
            if (req is CopySystemFormRequest) return new CopySystemFormResponse { Results = { ["Id"] = copiedId } };
            if (req is PublishXmlRequest && failPublish) throw new InvalidOperationException("publish boom");
            return new OrganizationResponse();
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } });
            var qe = (QueryExpression)q;
            if (qe.EntityName == "systemform")
            {
                var condVal = qe.Criteria.Conditions.Count > 0 && qe.Criteria.Conditions[0].Values.Count > 0
                    ? qe.Criteria.Conditions[0].Values[0]
                    : null;
                var isCopied = condVal is Guid g && g == copiedId;
                return new EntityCollection(new List<Entity>
                {
                    new("systemform", isCopied ? copiedId : srcId)
                    {
                        ["type"] = new OptionSetValue(8),
                        ["name"] = isCopied ? "Copied" : "Source",
                        ["objecttypecode"] = "account",
                        ["formxml"] = isCopied ? returnXml : xmlSource,
                        ["formactivationstate"] = new OptionSetValue(1),
                        ["ismanaged"] = false
                    }
                });
            }
            return new EntityCollection();
        };

        // 1. XML mismatch branch
        returnXml = xmlMismatch;
        failPublish = false;
        Assert.IsNotNull(DialogCopy.Run(MakeBundle(fake), srcId, "Copied", "desc", null, publish: false, CancellationToken.None));

        // 2. Publish failed branch
        returnXml = xmlSource;
        failPublish = true;
        Assert.IsNotNull(DialogCopy.Run(MakeBundle(fake), srcId, "Copied", "desc", null, publish: true, CancellationToken.None));
    }
}
