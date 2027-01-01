#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageSchema;

[TestClass]
[DoNotParallelize]
public sealed class ManageSchemaDeletePublishSuppressionTests
{
    private sealed class SimpleResolver(ConnectionBundle bundle) : IMcpConnectionResolver
    {
        public string StartupEnvId => "DEV";
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken) => Task.FromResult(bundle);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new NoopDisposable();
        private sealed class NoopDisposable : IDisposable { public void Dispose() { } }
    }

    private sealed class StubConnInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri { get; } = new("https://dev.crm.dynamics.com");
        public string ConnectedOrgFriendlyName => "DEV";
        public string ConnectedOrgUniqueName => "dev";
        public Version ConnectedOrgVersion => new(9, 2, 0, 0);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "dev.crm.dynamics.com";
    }

    private static ConnectionBundle Bundle(FakeSdkClient fake) =>
        new("DEV", fake.Client, dryRun: false, impersonating: null, fake.Client, fake.Client,
            connectionInfo: new StubConnInfo(), webApi: null!, metadata: null!, dispose: null, bypassElicitation: true);

    private static FakeSdkClient CreateColumnDeleteFake(string entityLogical, string attrLogical, List<OrganizationRequest> executedRequests)
    {
        var entityId = Guid.NewGuid();
        var attrId = Guid.NewGuid();
        var deleted = false;
        var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        fake.OnExecute = req =>
        {
            executedRequests.Add(req);
            if (req is RetrieveAllEntitiesRequest)
            {
                var meta = new EntityMetadata { MetadataId = entityId, LogicalName = entityLogical, SchemaName = entityLogical };
                var resp = new RetrieveAllEntitiesResponse();
                resp.Results["EntityMetadata"] = new[] { meta };
                return resp;
            }
            if (req is RetrieveEntityRequest)
            {
                var meta = new EntityMetadata { MetadataId = entityId, LogicalName = entityLogical, SchemaName = entityLogical };
                var attrs = deleted
                    ? Array.Empty<AttributeMetadata>()
                    : new AttributeMetadata[]
                    {
                        new StringAttributeMetadata
                        {
                            MetadataId = attrId,
                            LogicalName = attrLogical,
                            SchemaName = attrLogical,
                            DisplayName = new Label("Custom Col", 1033)
                        }
                    };
                if (!deleted)
                {
                    typeof(AttributeMetadata).GetProperty("IsCustomAttribute")!.SetValue(attrs[0], true);
                    typeof(AttributeMetadata).GetProperty("IsManaged")!.SetValue(attrs[0], false);
                }
                typeof(EntityMetadata).GetProperty("Attributes")!.SetValue(meta, attrs);
                typeof(EntityMetadata).GetProperty("ManyToOneRelationships")!.SetValue(meta, Array.Empty<OneToManyRelationshipMetadata>());
                var resp = new RetrieveEntityResponse();
                resp.Results["EntityMetadata"] = meta;
                return resp;
            }
            if (req is RetrieveDependenciesForDeleteRequest)
            {
                var r = new RetrieveDependenciesForDeleteResponse();
                r.Results["EntityCollection"] = new EntityCollection();
                return r;
            }
            if (req is DeleteAttributeRequest)
            {
                deleted = true;
                return new DeleteAttributeResponse();
            }
            if (req is PublishXmlRequest)
                return new PublishXmlResponse();
            return new OrganizationResponse();
        };
        return fake;
    }

    private static FakeSdkClient CreateChoiceDeleteFake(string optionSetName, List<OrganizationRequest> executedRequests)
    {
        var osId = Guid.NewGuid();
        var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        fake.OnExecute = req =>
        {
            executedRequests.Add(req);
            if (req is RetrieveAllOptionSetsRequest)
            {
                var os = new OptionSetMetadata(new OptionMetadataCollection
                {
                    new OptionMetadata(new Label("Yes", 1033), 100000000)
                })
                {
                    MetadataId = osId,
                    Name = optionSetName,
                    DisplayName = new Label("Custom Choice", 1033),
                    IsGlobal = true
                };
                typeof(OptionSetMetadataBase).GetProperty("IsCustomOptionSet")!.SetValue(os, true);
                typeof(OptionSetMetadataBase).GetProperty("IsManaged")!.SetValue(os, false);
                var resp = new RetrieveAllOptionSetsResponse();
                resp.Results["OptionSetMetadata"] = new OptionSetMetadataBase[] { os };
                return resp;
            }
            if (req is RetrieveOptionSetRequest)
            {
                var os = new OptionSetMetadata(new OptionMetadataCollection
                {
                    new OptionMetadata(new Label("Yes", 1033), 100000000)
                })
                {
                    MetadataId = osId,
                    Name = optionSetName,
                    DisplayName = new Label("Custom Choice", 1033),
                    IsGlobal = true
                };
                typeof(OptionSetMetadataBase).GetProperty("IsCustomOptionSet")!.SetValue(os, true);
                typeof(OptionSetMetadataBase).GetProperty("IsManaged")!.SetValue(os, false);
                var resp = new RetrieveOptionSetResponse();
                resp.Results["OptionSetMetadata"] = os;
                return resp;
            }
            if (req is RetrieveDependenciesForDeleteRequest)
            {
                var r = new RetrieveDependenciesForDeleteResponse();
                r.Results["EntityCollection"] = new EntityCollection();
                return r;
            }
            if (req is DeleteOptionSetRequest)
                return new DeleteOptionSetResponse();
            if (req is PublishXmlRequest)
                return new PublishXmlResponse();
            return new OrganizationResponse();
        };
        return fake;
    }

    [TestMethod]
    public async Task ColumnDelete_WithPublishFalse_SkipsPublishAndReturnsDeletedSuccess()
    {
        var executed = new List<OrganizationRequest>();
        using var fake = CreateColumnDeleteFake("abiz_member", "abiz_notes", executed);
        using var bundle = Bundle(fake);
        var tool = new ManageSchemaTool(new SimpleResolver(bundle));

        var res = await tool.InvokeAsync(
            resource: "column",
            action: "delete",
            entity_name: "abiz_member",
            name: "abiz_notes",
            payload: new JsonObject { ["publish"] = false });

        Assert.IsFalse(res.IsError == true, res.Content[0].ToString());
        Assert.IsFalse(executed.Any(r => r is PublishXmlRequest or PublishAllXmlRequest), "Publish must not be called when publish=false.");
        Assert.IsTrue(executed.Any(r => r is DeleteAttributeRequest));

        var sc = res.StructuredContent!.Value;
        Assert.AreEqual("deleted", sc.GetProperty("status").GetString());
        Assert.IsFalse(sc.GetProperty("published").GetBoolean());
    }

    [TestMethod]
    public async Task ColumnDelete_DefaultPublishTrue_PublishesAndReturnsPublishedTrue()
    {
        var executed = new List<OrganizationRequest>();
        using var fake = CreateColumnDeleteFake("abiz_member", "abiz_notes", executed);
        using var bundle = Bundle(fake);
        var tool = new ManageSchemaTool(new SimpleResolver(bundle));

        var res = await tool.InvokeAsync(
            resource: "column",
            action: "delete",
            entity_name: "abiz_member",
            name: "abiz_notes");

        Assert.IsFalse(res.IsError == true, res.Content[0].ToString());
        Assert.IsTrue(executed.Any(r => r is PublishXmlRequest), "Publish must be called by default when publish is omitted.");
        var sc = res.StructuredContent!.Value;
        Assert.AreEqual("deleted", sc.GetProperty("status").GetString());
        Assert.IsTrue(sc.GetProperty("published").GetBoolean());
    }

    [TestMethod]
    public async Task ChoiceDelete_WithPublishFalse_SkipsPublishAndReturnsPublishedFalse()
    {
        var executed = new List<OrganizationRequest>();
        using var fake = CreateChoiceDeleteFake("abiz_status_choice", executed);
        using var bundle = Bundle(fake);
        var tool = new ManageSchemaTool(new SimpleResolver(bundle));

        var res = await tool.InvokeAsync(
            resource: "choice",
            action: "delete",
            name: "abiz_status_choice",
            payload: new JsonObject { ["publish"] = false });

        Assert.IsFalse(res.IsError == true, res.Content[0].ToString());
        Assert.IsFalse(executed.Any(r => r is PublishXmlRequest or PublishAllXmlRequest));
        Assert.IsTrue(executed.Any(r => r is DeleteOptionSetRequest));

        var sc = res.StructuredContent!.Value;
        Assert.AreEqual("deleted", sc.GetProperty("status").GetString());
        Assert.IsFalse(sc.GetProperty("published").GetBoolean());
    }

    [TestMethod]
    public async Task ChoiceDelete_DefaultPublishTrue_ReturnsPublishedTrue()
    {
        var executed = new List<OrganizationRequest>();
        using var fake = CreateChoiceDeleteFake("abiz_status_choice", executed);
        using var bundle = Bundle(fake);
        var tool = new ManageSchemaTool(new SimpleResolver(bundle));

        var res = await tool.InvokeAsync(
            resource: "choice",
            action: "delete",
            name: "abiz_status_choice");

        Assert.IsFalse(res.IsError == true, res.Content[0].ToString());
        Assert.IsTrue(executed.Any(r => r is DeleteOptionSetRequest));
        var sc = res.StructuredContent!.Value;
        Assert.AreEqual("deleted", sc.GetProperty("status").GetString());
        Assert.IsTrue(sc.GetProperty("published").GetBoolean());
    }

    [TestMethod]
    public async Task RelationshipDelete_WithPublishFalse_SkipsPublishAndReturnsDeletedSuccess()
    {
        var executed = new List<OrganizationRequest>();
        var relId = Guid.NewGuid();
        using var fake = new FakeSdkClient();
        fake.OnExecute = req =>
        {
            executed.Add(req);
            if (req is RetrieveRelationshipRequest)
            {
                var rel = new OneToManyRelationshipMetadata
                {
                    MetadataId = relId,
                    SchemaName = "abiz_parent_child",
                    ReferencedEntity = "abiz_parent",
                    ReferencingEntity = "abiz_child",
                    ReferencingAttribute = "abiz_parentid"
                };
                typeof(RelationshipMetadataBase).GetProperty("IsCustomRelationship")!.SetValue(rel, true);
                typeof(RelationshipMetadataBase).GetProperty("IsManaged")!.SetValue(rel, false);
                var resp = new RetrieveRelationshipResponse();
                resp.Results["RelationshipMetadata"] = rel;
                return resp;
            }
            if (req is RetrieveDependenciesForDeleteRequest)
            {
                var r = new RetrieveDependenciesForDeleteResponse();
                r.Results["EntityCollection"] = new EntityCollection();
                return r;
            }
            if (req is DeleteRelationshipRequest)
                return new DeleteRelationshipResponse();
            if (req is PublishXmlRequest)
                return new PublishXmlResponse();
            return new OrganizationResponse();
        };

        using var bundle = Bundle(fake);
        var tool = new ManageSchemaTool(new SimpleResolver(bundle));

        var res = await tool.InvokeAsync(
            resource: "relationship",
            action: "delete",
            name: "abiz_parent_child",
            payload: new JsonObject { ["publish"] = false });

        Assert.IsFalse(res.IsError == true, res.Content[0].ToString());
        Assert.IsFalse(executed.Any(r => r is PublishXmlRequest or PublishAllXmlRequest), "Publish must not be called when publish=false.");
        Assert.IsTrue(executed.Any(r => r is DeleteRelationshipRequest));

        var sc = res.StructuredContent!.Value;
        Assert.AreEqual("deleted", sc.GetProperty("status").GetString());
        Assert.IsFalse(sc.GetProperty("published").GetBoolean());
    }
}
