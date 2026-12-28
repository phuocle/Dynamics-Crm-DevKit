#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Diagnostics;

[TestClass]
public sealed class Wave16CoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public void SolutionHistoryInspector_Inspect_CoversHistoryAndImportLog()
    {
        var fake = new FakeSdkClient();
        var jobId = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => new Entity("importjob", id)
        {
            ["solutionname"] = "MySol",
            ["progress"] = 100.0,
            ["data"] = "<importexportxml><solutionManifests/></importexportxml>",
            ["startedon"] = DateTime.UtcNow.AddMinutes(-5),
            ["completedon"] = DateTime.UtcNow
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "msdyn_solutionhistory")
                return new EntityCollection(new List<Entity>
                {
                    new("msdyn_solutionhistory", Guid.NewGuid())
                    {
                        ["msdyn_name"] = "MySol",
                        ["msdyn_operation"] = new OptionSetValue(0),
                        ["msdyn_result"] = true,
                        ["msdyn_starttime"] = DateTime.UtcNow.AddMinutes(-10),
                        ["msdyn_endtime"] = DateTime.UtcNow
                    }
                });
            return new EntityCollection();
        };

        Assert.IsTrue(SolutionHistoryInspector.Inspect(fake.Client, null, null, P("""{"action":"bogus"}""")).IsError == true);
        Assert.IsNotNull(SolutionHistoryInspector.Inspect(fake.Client, null, 20, P("""{"action":"history","operation":"import","status":"succeeded","solution_name":"MySol"}""")));
        Assert.IsNotNull(SolutionHistoryInspector.Inspect(fake.Client, jobId.ToString("D"), null, P("""{"action":"import_log"}""")));
        Assert.IsNotNull(SolutionHistoryInspector.Inspect(fake.Client, null, null, P($$"""{"import_job_id":"{{jobId:D}}"}""")));
        Assert.IsTrue(SolutionHistoryInspector.Inspect(fake.Client, null, 999, P("""{"action":"history"}""")).IsError == true);
    }

    [TestMethod]
    public void MobileOfflineProfileExtended_HandleUpdateProfile_CoversAllBranches()
    {
        var fake = new FakeSdkClient();
        var pid = Guid.NewGuid();
        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        // Managed profile blocked
        var managedProfile = new Entity("mobileofflineprofile", pid)
        {
            ["name"] = "ManagedProfile",
            ["ismanaged"] = true
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity> { managedProfile });
        Assert.IsTrue(MobileOfflineProfileExtendedOperations.HandleUpdateProfile(bundle, pid.ToString("D"), null, P("""{"new_name":"X"}""")).IsError == true);

        // Unmanaged profile checks
        var unmanagedProfile = new Entity("mobileofflineprofile", pid)
        {
            ["name"] = "MyProfile",
            ["description"] = "old desc",
            ["ismanaged"] = false
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity> { unmanagedProfile });

        Assert.IsTrue(MobileOfflineProfileExtendedOperations.HandleUpdateProfile(bundle, pid.ToString("D"), null, P("""{"new_name":"   "}""")).IsError == true);
        Assert.IsTrue(MobileOfflineProfileExtendedOperations.HandleUpdateProfile(bundle, pid.ToString("D"), null, P("""{}""")).IsError == true);
        Assert.IsFalse(MobileOfflineProfileExtendedOperations.HandleUpdateProfile(bundle, pid.ToString("D"), null, P("""{"new_name":"MyProfile","description":"old desc"}""")).IsError == true);
        Assert.IsNotNull(MobileOfflineProfileExtendedOperations.HandleUpdateProfile(dry, pid.ToString("D"), null, P("""{"new_name":"NewProfile","description":"new desc"}""")));

        // Duplicate name blocked
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>
        {
            unmanagedProfile,
            new("mobileofflineprofile", Guid.NewGuid()) { ["name"] = "Taken" }
        });
        Assert.IsTrue(MobileOfflineProfileExtendedOperations.HandleUpdateProfile(bundle, pid.ToString("D"), null, P("""{"new_name":"Taken"}""")).IsError == true);
    }

    [TestMethod]
    public void CloudFlowSecretRedactor_RedactsUrlsQueriesHeadersAndJsonNodes()
    {
        Assert.AreEqual("", CloudFlowSecretRedactor.RedactString(null));
        var url = "https://prod-01.westus.logic.azure.com/workflows/abc?sig=secret123";
        StringAssert.Contains(CloudFlowSecretRedactor.RedactString(url), CloudFlowSecretRedactor.RedactedPlaceholder);
        StringAssert.Contains(CloudFlowSecretRedactor.RedactString("Bearer eyJhbGciOi.abc.def"), CloudFlowSecretRedactor.RedactedPlaceholder);
        Assert.IsTrue(CloudFlowSecretRedactor.ContainsSensitivePattern(url));
        Assert.IsFalse(CloudFlowSecretRedactor.ContainsSensitivePattern("plain safe text"));
        Assert.IsTrue(CloudFlowSecretRedactor.IsSensitiveKey("clientSecret"));
        Assert.IsFalse(CloudFlowSecretRedactor.IsSensitiveKey("displayName"));
        Assert.IsNull(CloudFlowSecretRedactor.RedactJsonNode(null));

        var obj = JsonNode.Parse("""{"name":"flow","apiKey":"abc","nested":{"token":"xyz","arr":[{"password":"p"},"https://api.flow.microsoft.com/foo"]}}""");
        var redacted = CloudFlowSecretRedactor.RedactJsonNode(obj) as JsonObject;
        Assert.IsNotNull(redacted);
        Assert.AreEqual(CloudFlowSecretRedactor.RedactedPlaceholder, redacted!["apiKey"]!.GetValue<string>());
    }
}
