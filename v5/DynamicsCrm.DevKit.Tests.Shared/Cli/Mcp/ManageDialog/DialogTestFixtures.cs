using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageDialog;

internal static class DialogFixtures
{
    public static string Read(string name)
    {
        var assembly = typeof(DialogFixtures).Assembly;
        using var stream = assembly.GetManifestResourceStream("DialogFixtures." + name);
        Assert.IsNotNull(stream, name);
        return new StreamReader(stream).ReadToEnd();
    }

    public static XElement Gold => XElement.Parse(Read("reason.xml"));
    public static JsonObject Request => JsonNode.Parse(Read("request.json"))!.AsObject();
}

internal static class DialogSpecHelper
{
    internal static JsonObject Spec => DialogFixtures.Request["payload"]!["spec"]!.AsObject();
    internal static JsonObject Field(JsonObject s) => s["tabs"]![0]!["sections"]![0]!["controls"]![0]!.AsObject();
}

internal sealed class DialogOrgInfo : IMcpConnectionInfo
{
    public Uri ConnectedOrgUri => new("https://dialog.example.invalid");
    public string ConnectedOrgUniqueName => "testdialog";
    public string ConnectedOrgFriendlyName => "Test";
    public Version ConnectedOrgVersion => new(9, 2);
    public Guid TenantId => Guid.Empty;
    public string EnvironmentId => "env-test";
}

internal sealed class Probe : IMcpConnectionResolver, IOrganizationService
{
    public string StartupEnvId => "default";
    public int Resolutions;
    public string? Selected;
    public bool Dry { get; set; }
    public bool Admin = true;
    public string? Impersonated { get; set; }
    public Func<Entity, Guid> CreateHandler = _ => Guid.NewGuid();
    public List<string> Writes = [];
    public List<QueryExpression> Reads = [];
    public Func<QueryExpression, EntityCollection> Query = _ => new();
    public Func<OrganizationRequest, OrganizationResponse> Message = request => throw new NotSupportedException(request.RequestName);
    public static Entity Row(string name = "all_reason", int type = 8) => new("systemform", Guid.NewGuid())
    {
        ["name"] = "Reason",
        ["uniquename"] = name,
        ["type"] = new OptionSetValue(type),
        ["objecttypecode"] = "none",
        ["formactivationstate"] = new OptionSetValue(0),
        ["ismanaged"] = false,
        ["formxml"] = DialogFixtures.Gold.ToString(),
        RowVersion = "17"
    };
    public ConnectionBundle Bundle => new(Selected ?? "default", null!, Dry, Impersonated!, this, null!, new DialogOrgInfo(), null!, null!);
    public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken)
    {
        Resolutions++; Selected = env;
        return Task.FromResult(Bundle);
    }
    public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
    public IDisposable BeginInvocation() => new MemoryStream();
    public Task<CallToolResult> Run(string action, JsonObject? payload = null, string? id = null, string? name = null,
        string? solution = null, string? env = null, CancellationToken ct = default) =>
        new ManageUiTool(this).InvokeAsync(resource: "dialog", action: action, id: id, name: name, solution_name: solution, payload: payload, env: env, cancellationToken: ct);
    public EntityCollection RetrieveMultiple(QueryBase query)
    {
        if (query is FetchExpression) return new(Admin ? [new Entity("role") { ["name"] = "System Administrator" }] : []);
        Reads.Add((QueryExpression)query);
        return Query((QueryExpression)query);
    }
    public OrganizationResponse Execute(OrganizationRequest request) => Message(request);
    public Guid Create(Entity e) { Writes.Add("create"); return CreateHandler(e); }
    public void Update(Entity e) => Writes.Add("update");
    public void Delete(string n, Guid id) => Writes.Add("delete");
    public void Associate(string n, Guid id, Relationship r, EntityReferenceCollection refs) => Writes.Add("associate");
    public void Disassociate(string n, Guid id, Relationship r, EntityReferenceCollection refs) => Writes.Add("disassociate");
    public Entity Retrieve(string n, Guid id, ColumnSet columns) => throw new NotSupportedException();
}

internal sealed class Sandbox
{
    internal Probe Probe = new();
    internal Entity Solution = new("solution", Guid.NewGuid()) { ["uniquename"] = "all_in_one", ["ismanaged"] = false };
    internal Entity Publisher = new("publisher", Guid.NewGuid()) { ["customizationprefix"] = "all" };
    internal Entity? Asset = new("webresource", Guid.NewGuid()) { ["name"] = "all_/dialogs/reject.js", ["webresourcetype"] = new OptionSetValue(3) };
    internal Entity? Published, Draft;
    internal List<string> Requests = [];
    internal Sandbox()
    {
        Solution["publisherid"] = Publisher.ToEntityReference();
        Probe.Query = q => q.EntityName switch
        {
            "solution" => new([Solution]),
            "publisher" => new([Publisher]),
            "organization" => new([new Entity("organization") { ["languagecode"] = 1033 }]),
            "systemform" => new(Published == null ? [] : [Published]),
            "webresource" => new(Asset == null ? [] : [Asset]),
            _ => throw new NotSupportedException(q.EntityName)
        };
        Probe.Message = request =>
        {
            Requests.Add(request.RequestName);
            return request switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
                RetrieveUnpublishedMultipleRequest => new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection(Draft == null ? [] : [Draft]) } },
                _ => throw new NotSupportedException(request.RequestName)
            };
        };
    }
}

internal sealed class AuthoringFixture
{
    public Sandbox Org = new();
    public Probe Service => Org.Probe;
    public Guid Id = Guid.NewGuid();
    public string Failure = "";
    public bool Linked;
    public int PublishedReads;
    public Entity? Sent;
    public AddSolutionComponentRequest? Association;
    public string? Publication;
    public AuthoringFixture()
    {
        var query = Service.Query;
        Service.Query = q =>
        {
            if (q.EntityName == "solutioncomponent") return new(Linked ? [new Entity("solutioncomponent") { ["objectid"] = Id, ["solutionid"] = Org.Solution.Id }] : []);
            if (q.EntityName == "systemform" && Org.Published != null)
            {
                PublishedReads++;
                if (Failure == "stale" && PublishedReads == 1) return new();
                if (Failure == "mismatch") return new([Probe.Row()]);
            }
            return query(q);
        };
        Service.CreateHandler = e =>
        {
            Sent = e;
            var row = Probe.Row();
            row.Id = Id;
            foreach (var a in e.Attributes) row[a.Key] = a.Value;
            row["iscustomizable"] = new BooleanManagedProperty(true);
            Org.Draft = row;
            if (Failure == "timeout") throw new TimeoutException();
            return Failure == "empty" ? Guid.Empty : Id;
        };
        var message = Service.Message;
        Service.Message = request =>
        {
            if (request is AddSolutionComponentRequest add)
            {
                Service.Writes.Add("link");
                Association = add;
                if (Failure == "link") throw new InvalidOperationException();
                Linked = Failure != "membership";
                return new AddSolutionComponentResponse();
            }
            if (request is PublishXmlRequest publish)
            {
                Service.Writes.Add("publish");
                Publication = publish.ParameterXml;
                if (Failure == "publish") throw new TimeoutException();
                Org.Published = Org.Draft;
                return new PublishXmlResponse();
            }
            return message(request);
        };
    }
    public DialogWriter Writer => new(Service.Bundle, CancellationToken.None);
    public CallToolResult Create(bool publish = true) => Writer.Create(DialogSpecHelper.Spec, "Lý do từ chối", "all_in_one", publish);
    public static string Status(CallToolResult r) => r.StructuredContent!.Value.GetProperty("status").GetString()!;
}
