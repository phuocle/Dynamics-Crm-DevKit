#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Shared.Services;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageView;

[TestClass]
[DoNotParallelize]
public sealed class ManageViewQueryOnlyColumnsTests
{
    private static readonly Guid PositionLookupViewId = new("f554b7b0-1eb1-4e32-a0a3-ac9b15d3b5ed");
    private static readonly Guid BpfPublicViewId = new("11111111-2222-3333-4444-555555555555");

    private sealed class StubWebApiClient : IWebApiExecutor, IDisposable
    {
        private readonly List<HttpResponseMessage> _responses = new();

        public HttpResponseMessage ExecuteWebRequest(HttpMethod method, string queryString, string body,
            Dictionary<string, List<string>> customHeaders, string? contentType = null, CancellationToken cancellationToken = default)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"value\":[]}") };
            _responses.Add(response);
            return response;
        }

        public Task<HttpResponseMessage> ExecuteWebRequestAsync(HttpMethod method, string queryString, string body,
            Dictionary<string, List<string>> customHeaders, string? contentType = null, CancellationToken cancellationToken = default)
            => Task.FromResult(ExecuteWebRequest(method, queryString, body, customHeaders, contentType, cancellationToken));

        public string CurrentAccessToken => "fake-token";

        public void Dispose()
        {
            foreach (var r in _responses) r.Dispose();
        }
    }

    private FakeSdkClient _fake = null!;
    private StubWebApiClient _webApi = null!;
    private readonly List<Entity> _savedQueries = new();
    private readonly List<EntityMetadata> _metadata = new();
    private readonly List<Entity> _updatedEntities = new();
    private int _previousWaitScalePercent;

    [TestInitialize]
    public void Setup()
    {
        _previousWaitScalePercent = MetadataOperationWaitHelper.WaitScalePercent;
        MetadataOperationWaitHelper.WaitScalePercent = 0;

        _fake = new FakeSdkClient();
        _webApi = new StubWebApiClient();
        _savedQueries.Clear();
        _metadata.Clear();
        _updatedEntities.Clear();

        _metadata.Add(TestMetadata.Entity(
            "position", "Position",
            TestMetadata.String("positionid", "Position"),
            TestMetadata.String("name", "Name"),
            TestMetadata.String("parentpositionid", "Parent Position"),
            TestMetadata.String("statecode", "Status")));

        _metadata.Add(TestMetadata.Entity(
            "abiz_unionhubbpf", "Union Hub BPF",
            TestMetadata.String("businessprocessflowinstanceid", "BPF Instance"),
            TestMetadata.String("bpf_name", "Name"),
            TestMetadata.String("activestageid", "Active Stage"),
            TestMetadata.String("traversedpath", "Traversed Path"),
            TestMetadata.String("bpf_abiz_documentid", "Document"),
            TestMetadata.String("processid", "Process")));

        _fake.OnRetrieve = (entityName, id, _) =>
            _savedQueries.FirstOrDefault(e => e.Id == id) ?? new Entity(entityName, id);

        _fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe && qe.EntityName == "savedquery")
                return new EntityCollection(_savedQueries);
            return new EntityCollection();
        };

        _fake.OnUpdate = entity => _updatedEntities.Add(entity);

        _fake.OnExecute = request => request switch
        {
            RetrieveUnpublishedRequest { Target.LogicalName: "savedquery" } req =>
                new RetrieveUnpublishedResponse { Results = { ["Entity"] = _savedQueries.FirstOrDefault(e => e.Id == req.Target.Id) } },
            RetrieveUnpublishedMultipleRequest { Query: QueryExpression qe } when qe.EntityName == "savedquery" =>
                new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection(_savedQueries) } },
            RetrieveEntityRequest req =>
                new RetrieveEntityResponse { Results = { ["EntityMetadata"] = _metadata.First(m => string.Equals(m.LogicalName, req.LogicalName, StringComparison.OrdinalIgnoreCase)) } },
            RetrieveAllEntitiesRequest =>
                new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = _metadata.ToArray() } },
            FetchXmlToQueryExpressionRequest =>
                new FetchXmlToQueryExpressionResponse { Results = { ["Query"] = new QueryExpression() } },
            PublishXmlRequest => new PublishXmlResponse(),
            _ => new OrganizationResponse()
        };
    }

    [TestCleanup]
    public void Cleanup()
    {
        MetadataOperationWaitHelper.WaitScalePercent = _previousWaitScalePercent;
        _webApi.Dispose();
        _fake.Dispose();
    }

    private ManageViewTool NewTool() =>
        new(_fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), webApi: _webApi);

    [TestMethod]
    public async Task Update_PositionLookupView_QueryOnlyParentPositionId_IsAllowedWithoutHiddenCell()
    {
        const string fetchXml = """
            <fetch version="1.0" output-format="xml-platform" mapping="logical">
              <entity name="position">
                <attribute name="name" />
                <attribute name="parentpositionid" />
                <attribute name="positionid" />
                <order attribute="name" descending="false" />
                <filter type="and">
                  <condition attribute="statecode" operator="eq" value="0" />
                </filter>
              </entity>
            </fetch>
            """;
        const string layoutXml = """
            <grid name="positions" jump="name" select="1" icon="1" preview="0">
              <row name="position" id="positionid">
                <cell name="name" width="300" />
              </row>
            </grid>
            """;

        _savedQueries.Add(new Entity("savedquery", PositionLookupViewId)
        {
            ["savedqueryid"] = PositionLookupViewId,
            ["name"] = "Position Lookup View",
            ["returnedtypecode"] = "position",
            ["querytype"] = 64,
            ["fetchxml"] = fetchXml,
            ["layoutxml"] = layoutXml
        });

        var result = await NewTool().manage_view(
            server: null!,
            action: "update",
            entity_name: "position",
            view_id: PositionLookupViewId.ToString("D"),
            fetchxml: fetchXml,
            layoutxml: layoutXml);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _updatedEntities.Count);
        Assert.AreEqual(PositionLookupViewId, _updatedEntities[0].Id);
    }

    [TestMethod]
    public async Task Update_BpfView_QueryOnlyRuntimeColumns_IsAllowedWithoutHiddenCells()
    {
        const string fetchXml = """
            <fetch version="1.0" output-format="xml-platform" mapping="logical">
              <entity name="abiz_unionhubbpf">
                <attribute name="businessprocessflowinstanceid" />
                <attribute name="bpf_name" />
                <attribute name="activestageid" />
                <attribute name="traversedpath" />
                <attribute name="bpf_abiz_documentid" />
                <order attribute="bpf_name" descending="false" />
              </entity>
            </fetch>
            """;
        const string layoutXml = """
            <grid name="resultset" jump="bpf_name" select="1" icon="1" preview="1">
              <row name="result" id="businessprocessflowinstanceid">
                <cell name="bpf_name" width="200" />
                <cell name="activestageid" width="150" />
              </row>
            </grid>
            """;

        _savedQueries.Add(new Entity("savedquery", BpfPublicViewId)
        {
            ["savedqueryid"] = BpfPublicViewId,
            ["name"] = "Active Union Hub BPFs",
            ["returnedtypecode"] = "abiz_unionhubbpf",
            ["querytype"] = 0,
            ["fetchxml"] = fetchXml,
            ["layoutxml"] = layoutXml
        });

        var result = await NewTool().manage_view(
            server: null!,
            action: "update",
            entity_name: "abiz_unionhubbpf",
            view_id: BpfPublicViewId.ToString("D"),
            fetchxml: fetchXml,
            layoutxml: layoutXml);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _updatedEntities.Count);
        Assert.AreEqual(BpfPublicViewId, _updatedEntities[0].Id);
    }

    [TestMethod]
    public async Task Update_LookupAndBpfViews_StillBlockInvalidLayoutCellsAndUnknownAliases()
    {
        const string fetchXml = """
            <fetch version="1.0" output-format="xml-platform" mapping="logical">
              <entity name="position">
                <attribute name="name" />
                <attribute name="parentpositionid" />
                <attribute name="positionid" />
                <link-entity name="position" from="positionid" to="parentpositionid" alias="pp" link-type="outer">
                  <attribute name="name" />
                </link-entity>
              </entity>
            </fetch>
            """;

        const string validLayoutXml = """
            <grid name="positions" jump="name" select="1" icon="1" preview="0">
              <row name="position" id="positionid">
                <cell name="name" width="300" />
              </row>
            </grid>
            """;

        _savedQueries.Add(new Entity("savedquery", PositionLookupViewId)
        {
            ["savedqueryid"] = PositionLookupViewId,
            ["name"] = "Position Lookup View",
            ["returnedtypecode"] = "position",
            ["querytype"] = 64,
            ["fetchxml"] = fetchXml,
            ["layoutxml"] = validLayoutXml
        });

        // 1. Layout cell referencing non-existent column on entity -> blocked
        const string missingColumnLayout = """
            <grid name="positions" jump="name" select="1" icon="1" preview="0">
              <row name="position" id="positionid">
                <cell name="name" width="300" />
                <cell name="ghost_column" width="150" />
              </row>
            </grid>
            """;
        var missingColResult = await NewTool().manage_view(
            server: null!,
            action: "update",
            entity_name: "position",
            view_id: PositionLookupViewId.ToString("D"),
            fetchxml: fetchXml,
            layoutxml: missingColumnLayout);

        Assert.IsTrue(missingColResult.IsError == true, missingColResult.GetText());
        StringAssert.Contains(missingColResult.GetText(), "ghost_column");

        // 2. Layout cell referencing non-existent link-entity alias -> blocked
        const string missingAliasLayout = """
            <grid name="positions" jump="name" select="1" icon="1" preview="0">
              <row name="position" id="positionid">
                <cell name="name" width="300" />
                <cell name="badalias.name" width="150" />
              </row>
            </grid>
            """;
        var missingAliasResult = await NewTool().manage_view(
            server: null!,
            action: "update",
            entity_name: "position",
            view_id: PositionLookupViewId.ToString("D"),
            fetchxml: fetchXml,
            layoutxml: missingAliasLayout);

        Assert.IsTrue(missingAliasResult.IsError == true, missingAliasResult.GetText());
        StringAssert.Contains(missingAliasResult.GetText(), "badalias");

        // 3. Layout cell referencing missing attribute on valid link-entity alias -> blocked
        const string missingLinkedAttrLayout = """
            <grid name="positions" jump="name" select="1" icon="1" preview="0">
              <row name="position" id="positionid">
                <cell name="name" width="300" />
                <cell name="pp.nonexistent_attr" width="150" />
              </row>
            </grid>
            """;
        var missingLinkedAttrResult = await NewTool().manage_view(
            server: null!,
            action: "update",
            entity_name: "position",
            view_id: PositionLookupViewId.ToString("D"),
            fetchxml: fetchXml,
            layoutxml: missingLinkedAttrLayout);

        Assert.IsTrue(missingLinkedAttrResult.IsError == true, missingLinkedAttrResult.GetText());
        StringAssert.Contains(missingLinkedAttrResult.GetText(), "nonexistent_attr");
        Assert.AreEqual(0, _updatedEntities.Count);
    }
}
