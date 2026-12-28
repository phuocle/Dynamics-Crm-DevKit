#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui;
using DynamicsCrm.DevKit.Cli.Tasks;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Models;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Services;

[TestClass]
public sealed class Wave35CommandsAndAdminTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static EntityMetadata MakeAccountMeta(int objectTypeCode = 1)
    {
        var m = new EntityMetadata { LogicalName = "account", SchemaName = "Account" };
        typeof(EntityMetadata).GetProperty("ObjectTypeCode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(m, objectTypeCode);
        typeof(EntityMetadata).GetProperty("PrimaryIdAttribute", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(m, "accountid");
        typeof(EntityMetadata).GetProperty("PrimaryNameAttribute", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(m, "name");
        return m;
    }

    private sealed class TestableServerCommand : ServerCommand
    {
        public List<string[]> CallBuildArgRows(ServerCommandArgs args) => BuildArgRows(args);
    }

    [TestMethod]
    public void ServerCommand_BuildArgRows_CoversAllOptionalFlags()
    {
        var cmd = new TestableServerCommand();
        var args = new ServerCommandArgs
        {
            ServerType = "plugins",
            OnlyUpdateAssembly = true,
            Action = "deploy",
            TargetType = "step",
            Id = Guid.NewGuid().ToString("D"),
            TargetId = Guid.NewGuid().ToString("D"),
            IdentityTenantId = Guid.NewGuid().ToString("D"),
            ApplicationId = Guid.NewGuid().ToString("D"),
            Name = "MyPlugin",
            DryRun = true,
            Yes = true
        };
        var rows = cmd.CallBuildArgRows(args);
        Assert.IsTrue(rows.Count >= 11);
    }

    [TestMethod]
    public async Task PcfCommand_RunTaskAsync_CoversDryRunBuildAndFailureMapping()
    {
        var cmd = new PcfCommand
        {
            OrgServiceOverride = A.Fake<IOrganizationService>(),
            ProcessRunner = A.Fake<IPcfProcessRunner>()
        };
        var runMethod = typeof(PcfCommand).GetMethod("RunTaskAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

        // Dry-run build succeeds when package.json + ControlManifest.Input.xml exist
        var tempProj = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "devkit-pcf-w35-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(tempProj);
        try
        {
            await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(tempProj, "package.json"), """{"name":"test-pcf","version":"1.0.0"}""");
            await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(tempProj, "ControlManifest.Input.xml"), """<manifest><control namespace="Test" constructor="Test" version="0.0.1" display-name-key="Test" description-key="Test" control-type="standard"><property name="val" display-name-key="val" of-type="SingleLine.Text" usage="bound" required="true" /><resources></resources></control></manifest>""");
            var settings = new PcfCommandSettings
            {
                ActionOption = "build",
                Project = tempProj,
                Configuration = "Release",
                DryRun = true
            };
            var task = (Task)runMethod.Invoke(cmd, [settings])!;
            await task;
        }
        finally
        {
            if (System.IO.Directory.Exists(tempProj)) System.IO.Directory.Delete(tempProj, true);
        }

        // Invalid action triggers ValidationError mapping
        var badSettings = new PcfCommandSettings
        {
            ActionOption = "bogus_action",
            Project = ".",
            DryRun = true
        };
        await Assert.ThrowsExactlyAsync<DevKitValidationException>(async () =>
        {
            var t = (Task)runMethod.Invoke(cmd, [badSettings])!;
            await t;
        });
    }

    [TestMethod]
    public async Task MobileOfflineProfileExtended_RemoveAssociation_CoversAllBranches()
    {
        var profileId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var assocId = Guid.NewGuid();
        var relId = Guid.NewGuid();
        var matchesMode = "single";

        var fake = new FakeSdkClient();
        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = MakeAccountMeta(1) } },
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { MakeAccountMeta(1) } } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "mobileofflineprofile")
                return new EntityCollection(new List<Entity> { new("mobileofflineprofile", profileId) { ["name"] = "P1", ["ismanaged"] = false } });
            if (qe.EntityName == "mobileofflineprofileitem")
                return new EntityCollection(new List<Entity>
                {
                    new("mobileofflineprofileitem", itemId) { ["selectedentitytypecode"] = 1, ["ismanaged"] = false }
                });
            if (qe.EntityName == "mobileofflineprofileitemassociation")
            {
                if (matchesMode == "none") return new EntityCollection();
                if (matchesMode == "multi")
                    return new EntityCollection(new List<Entity>
                    {
                        new("mobileofflineprofileitemassociation", assocId) { ["mobileofflineprofileitemid"] = new EntityReference("mobileofflineprofileitem", itemId), ["relationshipid"] = relId, ["relationshipname"] = "acc_rel", ["ismanaged"] = false },
                        new("mobileofflineprofileitemassociation", Guid.NewGuid()) { ["mobileofflineprofileitemid"] = new EntityReference("mobileofflineprofileitem", itemId), ["relationshipid"] = relId, ["relationshipname"] = "acc_rel", ["ismanaged"] = false }
                    });
                return new EntityCollection(new List<Entity>
                {
                    new("mobileofflineprofileitemassociation", assocId) { ["mobileofflineprofileitemid"] = new EntityReference("mobileofflineprofileitem", itemId), ["relationshipid"] = relId, ["relationshipname"] = "acc_rel", ["ismanaged"] = matchesMode == "managed" }
                });
            }
            return new EntityCollection();
        };

        var dry = MakeBundle(fake, dryRun: true);
        var mi = typeof(MobileOfflineProfileExtendedOperations).GetMethod("HandleRemoveAssociationAsync", BindingFlags.Static | BindingFlags.NonPublic)!;

        // 0 matches by entity + relationship
        matchesMode = "none";
        var r0 = await (Task<ModelContextProtocol.Protocol.CallToolResult>)mi.Invoke(null, [dry, profileId.ToString("D"), null, "account", P("""{"relationship_name":"acc_rel"}"""), null, CancellationToken.None])!;
        Assert.IsTrue(r0.IsError == true);

        // Multiple matches
        matchesMode = "multi";
        var r1 = await (Task<ModelContextProtocol.Protocol.CallToolResult>)mi.Invoke(null, [dry, profileId.ToString("D"), null, "account", P("""{"relationship_name":"acc_rel"}"""), null, CancellationToken.None])!;
        Assert.IsTrue(r1.IsError == true);

        // Managed association
        matchesMode = "managed";
        var r2 = await (Task<ModelContextProtocol.Protocol.CallToolResult>)mi.Invoke(null, [dry, profileId.ToString("D"), null, "account", P("""{"relationship_name":"acc_rel"}"""), null, CancellationToken.None])!;
        Assert.IsTrue(r2.IsError == true);

        // Dry-run success
        matchesMode = "single";
        var r3 = await (Task<ModelContextProtocol.Protocol.CallToolResult>)mi.Invoke(null, [dry, profileId.ToString("D"), null, "account", P("""{"relationship_name":"acc_rel"}"""), null, CancellationToken.None])!;
        Assert.IsNotNull(r3);
        Assert.IsFalse(r3.IsError == true);
    }

    [TestMethod]
    public async Task InspectMetadataTool_GetLabelsAndAutoNumber_ValidationBranches()
    {
        var tool = new InspectMetadataTool(A.Fake<IMcpConnectionResolver>());
        // Disallowed combo with get_auto_number_seed
        Assert.IsTrue((await tool.InvokeAsync("tables", name: "account", detail_level: "full", options: new JsonObject { ["action"] = "get_auto_number_seed", ["option_value"] = 1, ["lcids"] = new JsonArray(1033) })).IsError == true);
        // Invalid option_value type
        Assert.IsTrue((await tool.InvokeAsync("tables", name: "account", options: new JsonObject { ["action"] = "get_labels", ["option_value"] = "not-int" })).IsError == true);
        // Invalid lcids (not array)
        Assert.IsTrue((await tool.InvokeAsync("tables", name: "account", options: new JsonObject { ["action"] = "get_labels", ["lcids"] = "bad" })).IsError == true);
        // Invalid lcids (negative int)
        Assert.IsTrue((await tool.InvokeAsync("tables", name: "account", options: new JsonObject { ["action"] = "get_labels", ["lcids"] = new JsonArray(-5) })).IsError == true);
    }
}
