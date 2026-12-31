#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageWebResource;

[TestClass]
public class ManageWebResourceDependenciesTests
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

    private static ConnectionBundle Bundle(FakeSdkClient fake, bool dryRun = false) =>
        new("DEV", fake.Client, dryRun, impersonating: null, fake.Client, fake.Client,
            connectionInfo: new StubConnInfo(), webApi: null!, metadata: null!, dispose: null, bypassElicitation: true);

    [TestMethod]
    public void ParseDependencies_ExtractsDistinctWebResourceLibraries_AndIgnoresAttributes()
    {
        const string xml = """
            <Dependencies>
              <Dependency componentType="WebResource">
                <Library name="abiz_/lib/shared.js" displayName="Shared" languagecode="" description="" libraryUniqueId="{11111111-1111-1111-1111-111111111111}" />
                <Library name="abiz_/entities/devkit.js" displayName="DevKit" languagecode="1033" description="" libraryUniqueId="{22222222-2222-2222-2222-222222222222}" />
                <Library name="ABIZ_/LIB/SHARED.JS" displayName="Dup" languagecode="" description="" libraryUniqueId="{11111111-1111-1111-1111-111111111111}" />
              </Dependency>
              <Dependency componentType="Attribute">
                <Attribute schemaName="abiz_name" entity="abiz_member" />
              </Dependency>
            </Dependencies>
            """;

        var deps = WebResourceDependencyXmlHelper.ParseDependencies(xml);
        CollectionAssert.AreEqual(new[] { "abiz_/lib/shared.js", "abiz_/entities/devkit.js" }, deps);

        Assert.AreEqual(0, WebResourceDependencyXmlHelper.ParseDependencies(null).Count);
        Assert.AreEqual(0, WebResourceDependencyXmlHelper.ParseDependencies("<not-valid-xml").Count);
    }

    [TestMethod]
    public async Task Detail_ReturnsParsedDependenciesAndRawDependencyXml()
    {
        var wrId = Guid.NewGuid();
        const string depXml = "<Dependencies><Dependency componentType=\"WebResource\"><Library name=\"abiz_/lib/shared.js\" displayName=\"Shared\" languagecode=\"\" description=\"\" libraryUniqueId=\"{11111111-1111-1111-1111-111111111111}\" /><Library name=\"abiz_/entities/devkit.js\" displayName=\"DevKit\" languagecode=\"\" description=\"\" libraryUniqueId=\"{22222222-2222-2222-2222-222222222222}\" /></Dependency></Dependencies>";

        using var fake = new FakeSdkClient { MirrorDraftReads = true };
        fake.OnRetrieveMultiple = query =>
        {
            return new EntityCollection([new Entity("webresource", wrId)
            {
                ["webresourceid"] = wrId,
                ["name"] = "abiz_/entities/abiz_member.js",
                ["displayname"] = "Member Script",
                ["webresourcetype"] = new OptionSetValue(3),
                ["ismanaged"] = false,
                ["dependencyxml"] = depXml
            }]);
        };

        using var bundle = Bundle(fake);
        var tool = new ManageAssetsTool(new SimpleResolver(bundle));

        var res = await tool.InvokeAsync(
            resource: "webresource",
            action: "detail",
            id: wrId.ToString());

        Assert.IsFalse(res.IsError == true, res.Content[0].ToString());
        var wr = res.StructuredContent!.Value.GetProperty("webResources")[0];
        var deps = wr.GetProperty("dependencies").EnumerateArray().Select(e => e.GetString()).ToList();
        CollectionAssert.AreEqual(new[] { "abiz_/lib/shared.js", "abiz_/entities/devkit.js" }, deps);
        Assert.AreEqual(depXml, wr.GetProperty("dependencyXml").GetString());
    }

    [TestMethod]
    public async Task Create_WithDependencies_WritesDependencyXmlAndReturnsDependencies()
    {
        var solId = Guid.NewGuid();
        var pubId = Guid.NewGuid();
        var depId = Guid.NewGuid();
        var depUniqueId = Guid.NewGuid();
        var createdId = Guid.NewGuid();
        Entity? createdEntity = null;

        var tempFile = Path.Combine(Path.GetTempPath(), $"devkit_wr_dep_{Guid.NewGuid():N}.js");
        File.WriteAllText(tempFile, "console.log('hello');");
        try
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            fake.OnRetrieveMultiple = query =>
            {
                if (query is QueryExpression qe)
                {
                    if (qe.EntityName == "solution")
                        return new EntityCollection([new Entity("solution", solId)
                        {
                            ["uniquename"] = "abiz_union_hub",
                            ["friendlyname"] = "Union Hub",
                            ["ismanaged"] = false,
                            ["publisherid"] = new EntityReference("publisher", pubId)
                        }]);
                    if (qe.EntityName == "publisher")
                        return new EntityCollection([new Entity("publisher", pubId) { ["customizationprefix"] = "abiz" }]);
                    if (qe.EntityName == "webresource")
                    {
                        var hasIn = qe.Criteria.Conditions.Any(c => c.AttributeName == "name" && c.Operator == ConditionOperator.In);
                        if (hasIn)
                        {
                            return new EntityCollection([new Entity("webresource", depId)
                            {
                                ["webresourceid"] = depId,
                                ["webresourceidunique"] = depUniqueId,
                                ["name"] = "abiz_/lib/shared.js",
                                ["displayname"] = "Shared Lib",
                                ["description"] = "Shared helpers",
                                ["languagecode"] = 1033
                            }]);
                        }
                        return new EntityCollection();
                    }
                }
                return new EntityCollection();
            };
            fake.OnRetrieve = (entity, id, _) =>
            {
                if (entity == "publisher" && id == pubId)
                    return new Entity("publisher", pubId) { ["customizationprefix"] = "abiz" };
                throw new InvalidOperationException($"Unexpected Retrieve: {entity}");
            };
            fake.OnCreate = e =>
            {
                createdEntity = e;
                return createdId;
            };
            fake.OnExecute = req => new OrganizationResponse();

            using var bundle = Bundle(fake);
            var tool = new ManageAssetsTool(new SimpleResolver(bundle));

            var res = await tool.InvokeAsync(
                resource: "webresource",
                action: "create",
                name: "abiz_/entities/abiz_member.js",
                solution_name: "abiz_union_hub",
                payload: new JsonObject
                {
                    ["file_path"] = tempFile,
                    ["type"] = "js",
                    ["dependencies"] = new JsonArray("abiz_/lib/shared.js")
                });

            Assert.IsFalse(res.IsError == true, res.Content[0].ToString());
            Assert.IsNotNull(createdEntity);
            var writtenXml = createdEntity!.GetAttributeValue<string>("dependencyxml");
            Assert.IsFalse(string.IsNullOrWhiteSpace(writtenXml));
            StringAssert.Contains(writtenXml, "componentType=\"WebResource\"");
            StringAssert.Contains(writtenXml, "name=\"abiz_/lib/shared.js\"");
            StringAssert.Contains(writtenXml, $"libraryUniqueId=\"{{{depUniqueId:D}}}\"");

            var wr = res.StructuredContent!.Value.GetProperty("webResources")[0];
            var deps = wr.GetProperty("dependencies").EnumerateArray().Select(e => e.GetString()).ToList();
            CollectionAssert.AreEqual(new[] { "abiz_/lib/shared.js" }, deps);
        }
        finally
        {
            try { File.Delete(tempFile); } catch { }
        }
    }

    [TestMethod]
    public async Task Create_WithMissingDependency_ReturnsError()
    {
        var solId = Guid.NewGuid();
        var pubId = Guid.NewGuid();
        var tempFile = Path.Combine(Path.GetTempPath(), $"devkit_wr_dep_missing_{Guid.NewGuid():N}.js");
        File.WriteAllText(tempFile, "console.log('hello');");
        try
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            fake.OnRetrieveMultiple = query =>
            {
                if (query is QueryExpression qe && qe.EntityName == "solution")
                    return new EntityCollection([new Entity("solution", solId)
                    {
                        ["uniquename"] = "abiz_union_hub",
                        ["friendlyname"] = "Union Hub",
                        ["ismanaged"] = false,
                        ["publisherid"] = new EntityReference("publisher", pubId)
                    }]);
                return new EntityCollection();
            };
            fake.OnRetrieve = (entity, id, _) =>
            {
                if (entity == "publisher" && id == pubId)
                    return new Entity("publisher", pubId) { ["customizationprefix"] = "abiz" };
                throw new InvalidOperationException($"Unexpected Retrieve: {entity}");
            };

            using var bundle = Bundle(fake);
            var tool = new ManageAssetsTool(new SimpleResolver(bundle));

            var res = await tool.InvokeAsync(
                resource: "webresource",
                action: "create",
                name: "abiz_/entities/abiz_member.js",
                solution_name: "abiz_union_hub",
                payload: new JsonObject
                {
                    ["file_path"] = tempFile,
                    ["type"] = "js",
                    ["dependencies"] = new JsonArray("abiz_/lib/nonexistent.js")
                });

            Assert.IsTrue(res.IsError == true);
            var text = ((ModelContextProtocol.Protocol.TextContentBlock)res.Content[0]).Text;
            StringAssert.Contains(text, "abiz_/lib/nonexistent.js");
        }
        finally
        {
            try { File.Delete(tempFile); } catch { }
        }
    }

    [TestMethod]
    public async Task Update_WithDependencies_SetsAndClearsDependencyXml()
    {
        var wrId = Guid.NewGuid();
        var depId = Guid.NewGuid();
        var depUniqueId = Guid.NewGuid();
        var updates = new List<Entity>();

        using var fake = new FakeSdkClient { MirrorDraftReads = true };
        fake.OnRetrieve = (entity, id, _) =>
        {
            if (entity == "webresource" && id == wrId)
                return new Entity("webresource", wrId)
                {
                    ["name"] = "abiz_/entities/abiz_member.js",
                    ["displayname"] = "Member Script",
                    ["webresourcetype"] = new OptionSetValue(3),
                    ["ismanaged"] = false
                };
            throw new InvalidOperationException($"Unexpected Retrieve: {entity}");
        };
        fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe && qe.EntityName == "webresource")
            {
                var hasIn = qe.Criteria.Conditions.Any(c => c.AttributeName == "name" && c.Operator == ConditionOperator.In);
                if (hasIn)
                {
                    return new EntityCollection([new Entity("webresource", depId)
                    {
                        ["webresourceid"] = depId,
                        ["webresourceidunique"] = depUniqueId,
                        ["name"] = "abiz_/lib/shared.js",
                        ["displayname"] = "Shared Lib"
                    }]);
                }
                return new EntityCollection([new Entity("webresource", wrId)
                {
                    ["webresourceid"] = wrId,
                    ["name"] = "abiz_/entities/abiz_member.js",
                    ["displayname"] = "Member Script",
                    ["webresourcetype"] = new OptionSetValue(3),
                    ["ismanaged"] = false
                }]);
            }
            return new EntityCollection();
        };
        fake.OnUpdate = e => updates.Add(e);
        fake.OnExecute = _ => new OrganizationResponse();

        using var bundle = Bundle(fake);
        var tool = new ManageAssetsTool(new SimpleResolver(bundle));

        // 1. Update only dependencies
        var setRes = await tool.InvokeAsync(
            resource: "webresource",
            action: "update",
            id: wrId.ToString(),
            payload: new JsonObject
            {
                ["dependencies"] = new JsonArray("abiz_/lib/shared.js")
            });
        Assert.IsFalse(setRes.IsError == true, setRes.Content[0].ToString());
        Assert.AreEqual(1, updates.Count);
        StringAssert.Contains(updates[0].GetAttributeValue<string>("dependencyxml"), "abiz_/lib/shared.js");

        // 2. Clear dependencies with []
        var clearRes = await tool.InvokeAsync(
            resource: "webresource",
            action: "update",
            id: wrId.ToString(),
            payload: new JsonObject
            {
                ["dependencies"] = new JsonArray()
            });
        Assert.IsFalse(clearRes.IsError == true, clearRes.Content[0].ToString());
        Assert.AreEqual(2, updates.Count);
        Assert.AreEqual("", updates[1].GetAttributeValue<string>("dependencyxml"));
    }
}
