#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageForm;

[TestClass]
public sealed class FormSetOrderTests
{
    private const string Table = "all_form_order_fixture";

    [TestMethod]
    public async Task DiscoversPublishedMainFormsAcrossPagesIncludingInactiveAndMissingOrders()
    {
        using var probe = new Probe();
        probe.Published[probe.First]["formxml"] = Xml(null);
        var result = await probe.Tool.InvokeAsync(resource: "form", action: "set_order", entity_name: $" {Table.ToUpperInvariant()} ");
        var output = Output(result, "current_order");
        CollectionAssert.AreEqual(new[] { probe.Second, probe.First }, Ids(output.GetProperty("currentOrder")));
        Assert.IsFalse(output.GetProperty("currentOrder")[0].GetProperty("isActive").GetBoolean());
        Assert.AreEqual(JsonValueKind.Null, output.GetProperty("currentOrder")[1].GetProperty("order").ValueKind);
        Assert.AreEqual(2, probe.PublishedReads);
        Assert.AreEqual(0, probe.DraftReads);
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    public async Task PreviewsRequestedPositionsWithoutWritesOrBackups()
    {
        using var probe = new Probe(dryRun: true);
        var payload = new JsonObject { ["form_ids"] = new JsonArray(probe.Second.ToString(), probe.First.ToString()) };
        var output = Output(await probe.Tool.InvokeAsync(resource: "form", action: "set_order", entity_name: Table, payload: payload),
            "not_executed");
        CollectionAssert.AreEqual(new[] { probe.First, probe.Second }, Ids(output.GetProperty("currentOrder")));
        var desired = output.GetProperty("desiredOrder");
        CollectionAssert.AreEqual(new[] { probe.Second, probe.First }, Ids(desired));
        Assert.AreEqual(1, desired[0].GetProperty("order").GetInt32());
        Assert.AreEqual(2, desired[1].GetProperty("order").GetInt32());
        Assert.AreEqual(2, output.GetProperty("changedCount").GetInt32());
        Assert.IsFalse(output.GetProperty("published").GetBoolean());
        Assert.HasCount(0, probe.Writes);
        Assert.AreEqual(0, probe.WorkspaceReads);
    }

    [TestMethod]
    public async Task RejectsInvalidPayloadAndIncompleteOrForeignFormSets()
    {
        using var probe = new Probe();
        var invalid = new (string Json, string Message)[]
        {
            ("""{"dry_run":false}""", "Unknown option/payload key"),
            ("""{"form_ids":null}""", "non-empty ordered array"),
            ("""{"form_ids":[]}""", "non-empty ordered array"),
            ("""{"form_ids":[42]}""", "distinct non-empty"),
            ($$"""{"form_ids":["{{probe.First}}","{{probe.First:B}}"]}""", "distinct non-empty"),
            ("""{"dry_run":"false"}""", "Unknown option/payload key")
        };
        foreach (var (json, message) in invalid)
        {
            var result = await probe.Tool.InvokeAsync(resource: "form", action: "set_order", entity_name: Table,
                payload: JsonNode.Parse(json)!.AsObject());
            Assert.IsTrue(result.IsError == true);
            StringAssert.Contains(Message(result), message);
        }
        Assert.AreEqual(0, probe.PublishedReads);
        Output(await probe.Apply(false, [probe.First]), "invalid_form_set", isError: true);
        Output(await probe.Apply(false, [probe.First, Guid.NewGuid()]), "invalid_form_set", isError: true);
        Assert.AreEqual(0, probe.DraftReads);
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    [DataRow("unpublished", "blocked_unpublished")]
    [DataRow("draft-only", "blocked_unpublished")]
    [DataRow("activation", "blocked_unpublished")]
    [DataRow("version", "row_version_missing")]
    [DataRow("protected", "blocked_protected")]
    public async Task BlocksUnsafeChangesBeforeBackupsAndWrites(string reason, string status)
    {
        using var probe = new Probe();
        switch (reason)
        {
            case "unpublished": probe.Drafts[probe.First]["formxml"] = Xml(8); break;
            case "draft-only":
                var draft = NewForm(Guid.NewGuid(), 3, true, "950");
                probe.Drafts.Add(draft.Id, draft);
                break;
            case "activation": probe.Drafts[probe.First]["formactivationstate"] = new OptionSetValue(0); break;
            case "version": probe.Drafts[probe.First].RowVersion = null; break;
            case "protected": probe.Published[probe.First]["iscustomizable"] = new BooleanManagedProperty(false); break;
        }
        Output(await probe.Apply(false, [probe.Second, probe.First]), status, isError: true);
        Assert.AreEqual(0, probe.WorkspaceReads);
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    public async Task FormattingDifferencesAndPublishedComponentStateDoNotTriggerBlockedUnpublished()
    {
        using var probe = new Probe();
        // Draft 1 differs only in XML formatting/indentation; Draft 2 explicitly reports componentstate=0 (Published)
        var prettyFirst = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
            XDocument.Parse(probe.Drafts[probe.First].GetAttributeValue<string>("formxml")).ToString(SaveOptions.None);
        probe.Drafts[probe.First]["formxml"] = prettyFirst;
        probe.Drafts[probe.Second]["componentstate"] = new OptionSetValue(0);

        var output = Output(await probe.Apply(false, [probe.Second, probe.First]), "updated");
        Assert.IsTrue(output.GetProperty("published").GetBoolean());
        Assert.HasCount(2, probe.Writes);
    }

    [TestMethod]
    public async Task BlockedUnpublishedReportsWhichFormsHaveUnpublishedChanges()
    {
        using var probe = new Probe();
        probe.Drafts[probe.First]["formxml"] = Xml(8);

        var output = Output(await probe.Apply(false, [probe.Second, probe.First]), "blocked_unpublished", isError: true);
        var unpublished = output.GetProperty("unpublishedForms");
        Assert.AreEqual(1, unpublished.GetArrayLength());
        Assert.AreEqual(probe.First, unpublished[0].GetProperty("formId").GetGuid());
        Assert.AreEqual("formxml_differs", unpublished[0].GetProperty("reason").GetString());
    }

    [TestMethod]
    public async Task BacksUpBothFormsAndChangesOnlyOrderInOneConditionalTransactionThenPublishes()
    {
        using var probe = new Probe();
        var originals = probe.Published.ToDictionary(pair => pair.Key, pair => pair.Value.GetAttributeValue<string>("formxml"));
        var output = Output(await probe.Apply(false, [probe.Second, probe.First]), "updated");
        Assert.HasCount(2, probe.Writes);
        var transaction = (ExecuteTransactionRequest)probe.Writes[0];
        var publish = (PublishXmlRequest)probe.Writes[1];
        Assert.HasCount(2, transaction.Requests);
        CollectionAssert.AreEqual(new[] { probe.Second, probe.First }, transaction.Requests.Cast<UpdateRequest>().Select(r => r.Target.Id).ToArray());
        StringAssert.Contains(publish.ParameterXml, $"<entity>{Table}</entity>");
        Assert.IsTrue(output.GetProperty("published").GetBoolean());
        Assert.HasCount(2, probe.BackupsAtTransaction);
        foreach (var (request, index) in transaction.Requests.Cast<UpdateRequest>().Select((r, i) => (r, i)))
        {
            Assert.HasCount(1, request.Target.Attributes);
            Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, request.ConcurrencyBehavior);
            Assert.AreEqual(index == 0 ? "815" : "813", request.Target.RowVersion);
            var expected = XElement.Parse(originals[request.Target.Id], LoadOptions.PreserveWhitespace);
            expected.Element("DisplayConditions")!.SetAttributeValue("Order", index + 1);
            var actual = XElement.Parse(request.Target.GetAttributeValue<string>("formxml"), LoadOptions.PreserveWhitespace);
            Assert.IsTrue(XNode.DeepEquals(expected, actual));
            var path = output.GetProperty("backups")[index].GetProperty("backupPath").GetString()!;
            CollectionAssert.Contains(probe.BackupsAtTransaction, path);
            using var backup = JsonDocument.Parse(File.ReadAllText(path));
            Assert.AreEqual(originals[request.Target.Id], backup.RootElement.GetProperty("data").GetProperty("formxml").GetString());
        }
    }

    [TestMethod]
    public async Task AddsOrderWhenDisplayConditionsAreAbsentAndBacksUpOnlyChangedForm()
    {
        using var probe = new Probe();
        var first = XElement.Parse(Xml(null), LoadOptions.PreserveWhitespace);
        first.Element("DisplayConditions")!.Remove();
        probe.Published[probe.First]["formxml"] = probe.Drafts[probe.First]["formxml"] = first.ToString(SaveOptions.DisableFormatting);
        var output = Output(await probe.Apply(false, [probe.First, probe.Second]), "updated");
        var update = (UpdateRequest)((ExecuteTransactionRequest)probe.Writes[0]).Requests.Single();
        Assert.AreEqual(probe.First, update.Target.Id);
        first.Add(new XElement("DisplayConditions", new XAttribute("Order", 1)));
        Assert.IsTrue(XNode.DeepEquals(first, XElement.Parse(update.Target.GetAttributeValue<string>("formxml"), LoadOptions.PreserveWhitespace)));
        Assert.AreEqual(1, output.GetProperty("backups").GetArrayLength());
    }

    [TestMethod]
    public async Task NoChangeDoesNotReadDraftsOrPublish()
    {
        using var probe = new Probe();
        Output(await probe.Apply(false, [probe.First, probe.Second]), "no_changes");
        Assert.AreEqual(0, probe.DraftReads);
        Assert.AreEqual(0, probe.WorkspaceReads);
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    [DataRow("transaction", "transaction_failed")]
    [DataRow("publish", "updated_publish_failed")]
    [DataRow("readback", "updated_readback_mismatch")]
    public async Task KeepsBackupsAndReportsFailureWithoutRepeatingWrites(string failedStep, string status)
    {
        using var probe = new Probe { FailedStep = failedStep };
        var result = await probe.Apply(false, [probe.Second, probe.First]);
        Assert.IsTrue(result.IsError == true, Message(result));
        Assert.HasCount(2, probe.BackupsAtTransaction);
        Assert.HasCount(failedStep == "transaction" ? 1 : 2, probe.Writes);
        Assert.AreEqual(2, Output(result, status, isError: true).GetProperty("backups").GetArrayLength());
    }

    private static JsonElement Output(CallToolResult result, string status, bool isError = false)
    {
        Assert.AreEqual(isError, result.IsError == true, Message(result));
        var output = result.StructuredContent!.Value;
        if (output.TryGetProperty("details", out var details))
            output = details;
        Assert.AreEqual(status, output.GetProperty("status").GetString());
        return output;
    }

    private static string Message(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static Guid[] Ids(JsonElement forms) => forms.EnumerateArray().Select(form => form.GetProperty("formId").GetGuid()).ToArray();

    private static Entity NewForm(Guid id, int order, bool active, string version) => new("systemform", id)
    {
        RowVersion = version,
        ["name"] = $"Form {order}",
        ["type"] = new OptionSetValue(2),
        ["formactivationstate"] = new OptionSetValue(active ? 1 : 0),
        ["iscustomizable"] = new BooleanManagedProperty(true),
        ["formxml"] = Xml(order)
    };

    private static string Xml(int? order)
    {
        var attribute = order is int value ? $" Order=\"{value}\"" : "";
        return $$"""
            <form showImage="true"><!-- Preserved layout -->
              <tabs><tab name="tab_general" id="{D2B7AB0D-AD02-4B3E-9C61-C72D8D9F2A11}" showlabel="true" locklevel="0" expanded="true">
                <columns><column width="100%"><sections /></column></columns>
              </tab></tabs>
              <DisplayConditions FallbackForm="true"{{attribute}}><Role Id="{22222222-2222-2222-2222-222222222222}" /></DisplayConditions>
            </form>
            """;
    }

    private sealed class Probe : IDisposable
    {
        private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("devkit-form-order-");
        private readonly FakeSdkClient _fake = new();
        private readonly ConnectionBundle _connection;
        public Guid First { get; } = Guid.NewGuid();
        public Guid Second { get; } = Guid.NewGuid();
        public ManageUiTool Tool { get; }
        public Dictionary<Guid, Entity> Published { get; private set; }
        public Dictionary<Guid, Entity> Drafts { get; }
        public List<OrganizationRequest> Writes { get; } = [];
        public string[] BackupsAtTransaction { get; private set; } = [];
        public int WorkspaceReads { get; private set; }
        public int PublishedReads { get; private set; }
        public int DraftReads { get; private set; }
        public string? FailedStep { get; init; }

        public Probe(bool dryRun = false)
        {
            _connection = new ConnectionBundle("default", _fake.Client, dryRun, null, _fake.Client, _fake.Client, null!, null!, null!);
            Tool = new ManageUiTool(new Resolver(_connection));
            Published = new() { [First] = NewForm(First, 1, true, "813"), [Second] = NewForm(Second, 2, false, "815") };
            Drafts = new() { [First] = NewForm(First, 1, true, "813"), [Second] = NewForm(Second, 2, false, "815") };
            _fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression)
                    return new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }]);
                PublishedReads++;
                return ReadPage((QueryExpression)query, Published);
            };
            _fake.OnExecute = request =>
            {
                switch (request)
                {
                    case WhoAmIRequest:
                        return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                    case RetrieveUnpublishedMultipleRequest draft:
                        DraftReads++;
                        return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = ReadPage((QueryExpression)draft.Query, Drafts) } };
                    case ExecuteTransactionRequest transaction:
                        Writes.Add(transaction);
                        BackupsAtTransaction = Directory.GetFiles(_workspace.FullName, "*-set_order.formxml.json", SearchOption.AllDirectories);
                        if (FailedStep == "transaction")
                            throw new InvalidOperationException("Simulated row version conflict.");
                        foreach (var update in transaction.Requests.Cast<UpdateRequest>())
                            Drafts[update.Target.Id]["formxml"] = update.Target["formxml"];
                        return new ExecuteTransactionResponse();
                    case RetrieveEntityRequest read:
                        return TestMetadata.PublishedTable(read);
                    case PublishXmlRequest publish:
                        Writes.Add(publish);
                        if (FailedStep == "publish")
                            throw new InvalidOperationException("Simulated publish failure.");
                        if (FailedStep != "readback")
                            Published = new(Drafts);
                        return new PublishXmlResponse();
                    default:
                        throw new AssertFailedException($"Unexpected SDK request {request.RequestName}.");
                }
            };
        }

        private static EntityCollection ReadPage(QueryExpression query, Dictionary<Guid, Entity> forms)
        {
            Assert.AreEqual("systemform", query.EntityName);
            Assert.HasCount(2, query.Criteria.Conditions);
            Assert.AreEqual(Table, query.Criteria.Conditions.Single(c => c.AttributeName == "objecttypecode").Values[0]);
            Assert.AreEqual(2, query.Criteria.Conditions.Single(c => c.AttributeName == "type").Values[0]);
            Assert.AreEqual("formid", query.Orders.Single().AttributeName);
            var pageNumber = query.PageInfo.PageNumber;
            if (pageNumber > 1)
                Assert.AreEqual($"page-{pageNumber - 1}", query.PageInfo.PagingCookie);
            return new EntityCollection(forms.Values.OrderBy(form => form.Id).Skip(pageNumber - 1).Take(1).ToArray())
            {
                MoreRecords = pageNumber < forms.Count,
                PagingCookie = $"page-{pageNumber}"
            };
        }

        public Task<CallToolResult> Apply(bool dryRun, Guid[] ids) => FormOrder.SetAsync(_connection, Table, ids, dryRun, () =>
        {
            WorkspaceReads++;
            return Task.FromResult(_workspace.FullName);
        }, CancellationToken.None);

        public void Dispose()
        {
            _fake.Dispose();
            _workspace.Delete(recursive: true);
        }
    }

    private sealed class Resolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
