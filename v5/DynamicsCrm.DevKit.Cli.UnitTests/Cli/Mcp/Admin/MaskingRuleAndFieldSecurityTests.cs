using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Admin;

[TestClass]
public sealed class MaskingRuleAndFieldSecurityTests
{
    private FakeSdkClient _fake = null!;
    private string _workspace = null!;
    private readonly List<Entity> _rules = new();
    private readonly List<Entity> _bindings = new();
    private readonly List<Entity> _fieldPermissions = new();
    private Entity _profile = null!;
    private bool _columnIsSecured = true;
    private int _publishCount;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _workspace = Path.Combine(Path.GetTempPath(), "DevKitMaskingTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workspace);
        _rules.Clear();
        _bindings.Clear();
        _fieldPermissions.Clear();
        _columnIsSecured = true;
        _publishCount = 0;

        _profile = new Entity("fieldsecurityprofile", Guid.NewGuid())
        {
            ["name"] = "Secret Readers",
            ["description"] = "Can read masked secrets",
            ["ismanaged"] = false,
            ["versionnumber"] = 10L
        };

        _fake.OnRetrieve = (entity, id, _) =>
        {
            if (entity == "maskingrule")
                return _rules.FirstOrDefault(r => r.Id == id) ?? throw new InvalidOperationException("does not exist");
            if (entity == "attributemaskingrule")
                return _bindings.FirstOrDefault(b => b.Id == id) ?? throw new InvalidOperationException("does not exist");
            if (entity == "fieldsecurityprofile" && id == _profile.Id)
                return _profile;
            if (entity == "fieldpermission")
                return _fieldPermissions.FirstOrDefault(p => p.Id == id) ?? new Entity(entity, id);
            return new Entity(entity, id);
        };

        _fake.OnCreate = entity =>
        {
            if (entity.Id == Guid.Empty) entity.Id = Guid.NewGuid();
            if (entity.LogicalName == "maskingrule") _rules.Add(Clone(entity));
            else if (entity.LogicalName == "attributemaskingrule") _bindings.Add(Clone(entity));
            else if (entity.LogicalName == "fieldpermission") _fieldPermissions.Add(Clone(entity));
            return entity.Id;
        };

        _fake.OnUpdate = entity =>
        {
            var list = entity.LogicalName switch
            {
                "maskingrule" => _rules,
                "attributemaskingrule" => _bindings,
                "fieldpermission" => _fieldPermissions,
                _ => null
            };
            var existing = list?.FirstOrDefault(x => x.Id == entity.Id);
            if (existing != null)
            {
                foreach (var attr in entity.Attributes)
                    existing[attr.Key] = attr.Value;
            }
        };

        _fake.OnDelete = (entity, id) =>
        {
            if (entity == "maskingrule") _rules.RemoveAll(r => r.Id == id);
            else if (entity == "attributemaskingrule") _bindings.RemoveAll(b => b.Id == id);
        };

        _fake.OnRetrieveMultiple = query => RetrieveMultipleHandler(query);
        _fake.OnExecute = request => ExecuteHandler(request);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _fake.Dispose();
        if (Directory.Exists(_workspace))
            Directory.Delete(_workspace, true);
    }

    private EntityCollection RetrieveMultipleHandler(QueryBase query)
    {
        if (query is FetchExpression)
            return new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }]);

        if (query is QueryExpression qe)
        {
            if (qe.EntityName == "maskingrule")
            {
                IEnumerable<Entity> rows = _rules;
                foreach (var c in qe.Criteria.Conditions)
                {
                    if (c.AttributeName == "name" && c.Values.Count > 0)
                        rows = rows.Where(r => string.Equals(r.GetAttributeValue<string>("name"), c.Values[0]?.ToString(), StringComparison.OrdinalIgnoreCase));
                }
                return new EntityCollection(rows.Select(Clone).ToList());
            }

            if (qe.EntityName == "attributemaskingrule")
            {
                IEnumerable<Entity> rows = _bindings;
                foreach (var c in qe.Criteria.Conditions)
                {
                    if (c.AttributeName == "maskingruleid" && c.Values.Count > 0 && c.Values[0] is Guid ruleId)
                        rows = rows.Where(b => b.GetAttributeValue<EntityReference>("maskingruleid")?.Id == ruleId);
                    if (c.AttributeName == "entityname" && c.Values.Count > 0)
                        rows = rows.Where(b => string.Equals(b.GetAttributeValue<string>("entityname"), c.Values[0]?.ToString(), StringComparison.OrdinalIgnoreCase));
                }
                return new EntityCollection(rows.Select(Clone).ToList());
            }

            if (qe.EntityName == "fieldsecurityprofile")
                return new EntityCollection([Clone(_profile)]);

            if (qe.EntityName == "fieldpermission")
            {
                IEnumerable<Entity> rows = _fieldPermissions;
                foreach (var c in qe.Criteria.Conditions)
                {
                    if (c.AttributeName == "entityname" && c.Values.Count > 0)
                        rows = rows.Where(p => string.Equals(p.GetAttributeValue<string>("entityname"), c.Values[0]?.ToString(), StringComparison.OrdinalIgnoreCase));
                    if (c.AttributeName == "attributelogicalname" && c.Values.Count > 0)
                        rows = rows.Where(p => string.Equals(p.GetAttributeValue<string>("attributelogicalname"), c.Values[0]?.ToString(), StringComparison.OrdinalIgnoreCase));
                }
                return new EntityCollection(rows.Select(Clone).ToList());
            }

            if (qe.EntityName == "organization")
                return new EntityCollection([new Entity("organization", Guid.NewGuid()) { ["name"] = "TestOrg" }]);
        }

        return new EntityCollection();
    }

    private OrganizationResponse ExecuteHandler(OrganizationRequest request)
    {
        switch (request)
        {
            case WhoAmIRequest:
                return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid(), ["OrganizationId"] = Guid.NewGuid() } };
            case RetrieveMultipleRequest rm:
                return new RetrieveMultipleResponse { Results = { ["EntityCollection"] = RetrieveMultipleHandler(rm.Query) } };
            case RetrieveAllEntitiesRequest:
                return new RetrieveAllEntitiesResponse
                {
                    Results =
                    {
                        ["EntityMetadata"] = new[]
                        {
                            TestMetadata.Entity("contact", "Contact")
                        }
                    }
                };
            case RetrieveAttributeRequest ra:
            {
                var attr = new StringAttributeMetadata
                {
                    LogicalName = ra.LogicalName,
                    SchemaName = ra.LogicalName,
                    IsSecured = _columnIsSecured
                };
                typeof(AttributeMetadata).GetProperty("CanBeSecuredForRead")!.SetValue(attr, true);
                typeof(AttributeMetadata).GetProperty("CanBeSecuredForCreate")!.SetValue(attr, true);
                typeof(AttributeMetadata).GetProperty("CanBeSecuredForUpdate")!.SetValue(attr, true);
                return new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = attr } };
            }
            case PublishXmlRequest:
                _publishCount++;
                return new OrganizationResponse();
            case ExecuteTransactionRequest tx:
                foreach (var sub in tx.Requests)
                {
                    if (sub is CreateRequest cr) _fake.OnCreate!(cr.Target);
                    else if (sub is UpdateRequest ur) _fake.OnUpdate!(ur.Target);
                }
                return new ExecuteTransactionResponse();
            default:
                return new OrganizationResponse();
        }
    }

    private ManageAdminTool NewAdminTool(bool acceptConfirmation = true)
    {
        var conn = new ConnectionBundle("dev", _fake.Client, false, null, _fake.Client, _fake.Client, null!, null, null, bypassElicitation: false);
        return new ManageAdminTool(new SingleResolver(conn))
        {
            WorkspaceResolver = _ => Task.FromResult(_workspace),
            UserSettingsConfirmation = (req, _) =>
            {
                var field = req.RequestedSchema!.Properties.Keys.First();
                return Task.FromResult(new ElicitResult
                {
                    Action = acceptConfirmation ? "accept" : "decline",
                    Content = acceptConfirmation
                        ? new Dictionary<string, JsonElement> { [field] = JsonSerializer.Deserialize<JsonElement>("true") }
                        : null
                });
            }
        };
    }

    private static Entity Clone(Entity source)
    {
        var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion ?? "1" };
        foreach (var kv in source.Attributes)
            copy[kv.Key] = kv.Value;
        return copy;
    }

    [TestMethod]
    public async Task MaskingRule_Test_MasksSampleInputsAndRejectsInvalidRegex()
    {
        var tool = NewAdminTool();
        var ok = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "test",
            payload: JsonNode.Parse("""{"regular_expression":"(?<=^.{4}).+","masked_character":"*","sample_input":"Abcd123456"}""")!.AsObject());

        Assert.IsFalse(ok.IsError == true, ok.GetText());
        var first = ok.StructuredContent!.Value.GetProperty("results")[0];
        Assert.AreEqual("Abcd123456", first.GetProperty("input").GetString());
        Assert.AreEqual("Abcd******", first.GetProperty("masked").GetString());

        var bad = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "test",
            payload: JsonNode.Parse("""{"regular_expression":"[unclosed","sample_input":"Abcd123456"}""")!.AsObject());

        Assert.IsTrue(bad.IsError == true);
        StringAssert.Contains(bad.GetText(), "Invalid .NET regular_expression");
    }

    [TestMethod]
    public async Task MaskingRule_CreateUpdateBindUnbindDeleteUndo_EndToEnd()
    {
        var tool = NewAdminTool();

        // 1. Create rule (omitting description -> defaults to display_name)
        var create = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "create",
            payload: JsonNode.Parse("""{"unique_name":"abiz_show_first_4","display_name":"Show First 4","regular_expression":"(?<=^.{4}).","masked_character":"*"}""")!.AsObject());
        Assert.IsFalse(create.IsError == true, create.GetText());
        Assert.AreEqual(1, _rules.Count);
        Assert.AreEqual("abiz_show_first_4", _rules[0].GetAttributeValue<string>("name"));
        Assert.AreEqual("Show First 4", _rules[0].GetAttributeValue<string>("description"));

        // 2. List & detail
        var list = await tool.InvokeAsync(resource: "masking_rule", action: "list");
        Assert.AreEqual(1, list.StructuredContent!.Value.GetProperty("totalCount").GetInt32());

        // 3a. Attempting to change create-only displayname is rejected
        var badUpdate = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "update",
            target: "abiz_show_first_4",
            payload: JsonNode.Parse("""{"display_name":"Show First 4 Chars"}""")!.AsObject());
        Assert.IsTrue(badUpdate.IsError == true);
        StringAssert.Contains(badUpdate.GetText(), "create-only");

        // 3b. Update rule (creates backup)
        var update = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "update",
            target: "abiz_show_first_4",
            payload: JsonNode.Parse("""{"description":"Show first 4 chars only","masked_character":"#"}""")!.AsObject());
        Assert.IsFalse(update.IsError == true, update.GetText());
        Assert.AreEqual("Show first 4 chars only", _rules[0].GetAttributeValue<string>("description"));
        Assert.AreEqual("#", _rules[0].GetAttributeValue<string>("maskedcharacter"));

        // 4. Bind to secured column
        var bind = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "bind",
            target: "abiz_show_first_4",
            entity_name: "contact",
            payload: JsonNode.Parse("""{"attribute_name":"abiz_client_secret"}""")!.AsObject());
        Assert.IsFalse(bind.IsError == true, bind.GetText());
        Assert.AreEqual(1, _bindings.Count);
        Assert.AreEqual("contact", _bindings[0].GetAttributeValue<string>("entityname"));
        Assert.AreEqual("abiz_client_secret", _bindings[0].GetAttributeValue<string>("attributelogicalname"));
        Assert.IsTrue(_publishCount >= 1);

        // 5. Delete while bound -> blocked
        var deleteBlocked = await tool.InvokeAsync(resource: "masking_rule", action: "delete", target: "abiz_show_first_4");
        Assert.IsTrue(deleteBlocked.IsError == true);
        StringAssert.Contains(deleteBlocked.GetText(), "still bound");

        // 6. Unbind column
        var unbind = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "unbind",
            entity_name: "contact",
            payload: JsonNode.Parse("""{"attribute_name":"abiz_client_secret"}""")!.AsObject());
        Assert.IsFalse(unbind.IsError == true, unbind.GetText());
        Assert.AreEqual(0, _bindings.Count);

        // 7. Delete rule (with Elicitation + backup)
        var deleted = await tool.InvokeAsync(resource: "masking_rule", action: "delete", target: "abiz_show_first_4");
        Assert.IsFalse(deleted.IsError == true, deleted.GetText());
        Assert.AreEqual(0, _rules.Count);
        var backupPath = deleted.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backupPath));

        // 8. Undo delete -> recreates rule
        var undone = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "undo",
            payload: JsonNode.Parse(JsonSerializer.Serialize(new { backup_path = backupPath }))!.AsObject());
        Assert.IsFalse(undone.IsError == true, undone.GetText());
        Assert.AreEqual(1, _rules.Count);
        Assert.AreEqual("abiz_show_first_4", _rules[0].GetAttributeValue<string>("name"));
    }

    [TestMethod]
    public async Task MaskingRule_Bind_RejectsUnsecuredColumn()
    {
        _columnIsSecured = false;
        _rules.Add(new Entity("maskingrule", Guid.NewGuid())
        {
            ["name"] = "abiz_mask_all",
            ["displayname"] = "Mask All",
            ["description"] = "Mask All",
            ["regularexpression"] = ".",
            ["maskedcharacter"] = "*"
        });

        var result = await NewAdminTool().InvokeAsync(
            resource: "masking_rule",
            action: "bind",
            target: "abiz_mask_all",
            entity_name: "contact",
            payload: JsonNode.Parse("""{"attribute_name":"abiz_client_secret"}""")!.AsObject());

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "IsSecured=false");
    }

    [TestMethod]
    public async Task FieldSecurity_DetailAndSetPermissions_SupportsCanReadUnmaskedAndPreservesWhenOmitted()
    {
        var tool = NewAdminTool();

        // 1. Set permissions with can_read_unmasked = "OneRecord" (1)
        var set1 = await tool.InvokeAsync(
            resource: "field_security",
            action: "set_permissions",
            target: _profile.Id.ToString("D"),
            payload: JsonNode.Parse("""{"permissions":[{"entity_name":"contact","attribute_name":"abiz_client_secret","can_read":true,"can_create":false,"can_update":false,"can_read_unmasked":"OneRecord"}]}""")!.AsObject());
        Assert.IsFalse(set1.IsError == true, set1.GetText());
        Assert.AreEqual(1, _fieldPermissions.Single().GetAttributeValue<OptionSetValue>("canreadunmasked")?.Value);

        // 2. Detail returns canReadUnmasked = { value: 1, label: "One Record" }
        var detail = await tool.InvokeAsync(
            resource: "field_security",
            action: "detail",
            target: _profile.Id.ToString("D"));
        Assert.IsFalse(detail.IsError == true, detail.GetText());
        var perm = detail.StructuredContent!.Value.GetProperty("permissions")[0];
        Assert.AreEqual(1, perm.GetProperty("canReadUnmasked").GetProperty("value").GetInt32());
        Assert.AreEqual("One Record", perm.GetProperty("canReadUnmasked").GetProperty("label").GetString());

        // 3. Set permissions omitting can_read_unmasked preserves existing value (1)
        var set2 = await tool.InvokeAsync(
            resource: "field_security",
            action: "set_permissions",
            target: _profile.Id.ToString("D"),
            payload: JsonNode.Parse("""{"permissions":[{"entity_name":"contact","attribute_name":"abiz_client_secret","can_read":true,"can_create":true,"can_update":false}]}""")!.AsObject());
        Assert.IsFalse(set2.IsError == true, set2.GetText());
        Assert.AreEqual(1, _fieldPermissions.Single().GetAttributeValue<OptionSetValue>("canreadunmasked")?.Value);

        // 4. Invalid can_read_unmasked rejected
        var bad = await tool.InvokeAsync(
            resource: "field_security",
            action: "set_permissions",
            target: _profile.Id.ToString("D"),
            payload: JsonNode.Parse("""{"permissions":[{"entity_name":"contact","attribute_name":"abiz_client_secret","can_read":true,"can_create":false,"can_update":false,"can_read_unmasked":2}]}""")!.AsObject());
        Assert.IsTrue(bad.IsError == true);
        StringAssert.Contains(bad.GetText(), "can_read_unmasked");
    }

    private sealed class SingleResolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
