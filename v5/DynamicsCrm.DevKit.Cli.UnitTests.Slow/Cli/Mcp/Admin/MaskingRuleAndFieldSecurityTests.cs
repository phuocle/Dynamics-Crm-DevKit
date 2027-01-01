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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

[TestClass]
public sealed class MaskingRuleAndFieldSecurityTests
{
    private FakeSdkClient _fake = null!;
    private string _workspace = null!;
    private readonly List<Entity> _rules = new();
    private readonly List<Entity> _bindings = new();
    private readonly List<Entity> _fieldPermissions = new();
    private readonly List<Entity> _componentDefinitions = new();
    private readonly List<CreateRequest> _createRequests = new();
    private readonly List<AddSolutionComponentRequest> _addSolutionRequests = new();
    private Entity _profile = null!;
    private Entity? _solution;
    private Entity? _publisher;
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
        _componentDefinitions.Clear();
        _createRequests.Clear();
        _addSolutionRequests.Clear();
        _solution = null;
        _publisher = null;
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
            if (entity == "publisher" && _publisher != null && id == _publisher.Id)
                return _publisher;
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

            if (qe.EntityName == "solution" && _solution != null)
                return new EntityCollection([Clone(_solution)]);

            if (qe.EntityName == "solutioncomponentdefinition")
                return new EntityCollection(_componentDefinitions.Select(Clone).ToList());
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
            case CreateRequest cr:
                _createRequests.Add(cr);
                return new CreateResponse { Results = { ["id"] = _fake.OnCreate!(cr.Target) } };
            case AddSolutionComponentRequest addSol:
                _addSolutionRequests.Add(addSol);
                return new AddSolutionComponentResponse();
            case RetrieveEntityRequest read:
                return TestMetadata.PublishedTable(read);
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

    private Entity SeedRule(string uniqueName, bool isManaged = false) =>
        SeedEntity(_rules, new Entity("maskingrule", Guid.NewGuid())
        {
            ["name"] = uniqueName,
            ["displayname"] = "Mask sample",
            ["description"] = "Mask sample",
            ["regularexpression"] = ".",
            ["maskedcharacter"] = "*",
            ["ismanaged"] = isManaged
        });

    private Entity SeedBinding(Entity rule, string entityName, string attributeName, bool isManaged = false) =>
        SeedEntity(_bindings, new Entity("attributemaskingrule", Guid.NewGuid())
        {
            ["uniquename"] = $"abiz_{entityName}_{attributeName}",
            ["entityname"] = entityName,
            ["attributelogicalname"] = attributeName,
            ["maskingruleid"] = new EntityReference("maskingrule", rule.Id) { Name = rule.GetAttributeValue<string>("name") },
            ["ismanaged"] = isManaged
        });

    private static Entity SeedEntity(List<Entity> rows, Entity entity)
    {
        rows.Add(entity);
        return entity;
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
    public async Task MaskingRule_CreateAndBind_WithSolutionName_ResolvesDynamicComponentTypesAndAddsToSolution()
    {
        var pubId = Guid.NewGuid();
        _publisher = new Entity("publisher", pubId) { ["customizationprefix"] = "abiz" };
        _solution = new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = "abiz_union_hub",
            ["friendlyname"] = "Union Hub",
            ["ismanaged"] = false,
            ["publisherid"] = new EntityReference("publisher", pubId)
        };
        _componentDefinitions.Add(new Entity("solutioncomponentdefinition", Guid.NewGuid())
        {
            ["solutioncomponenttype"] = 74,
            ["primaryentityname"] = "maskingrule",
            ["name"] = "MaskingRule"
        });
        _componentDefinitions.Add(new Entity("solutioncomponentdefinition", Guid.NewGuid())
        {
            ["solutioncomponenttype"] = 9820,
            ["primaryentityname"] = "attributemaskingrule",
            ["name"] = "AttributeMaskingRule"
        });

        var tool = NewAdminTool();

        var create = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "create",
            solution_name: "abiz_union_hub",
            payload: JsonNode.Parse("""{"unique_name":"abiz_show_first_4","display_name":"Show First 4","regular_expression":"(?<=^.{4}).+","masked_character":"*"}""")!.AsObject());
        Assert.IsFalse(create.IsError == true, create.GetText());
        Assert.IsFalse(create.GetText().Contains("Could not resolve", StringComparison.OrdinalIgnoreCase), create.GetText());
        Assert.AreEqual(1, _createRequests.Count);
        Assert.AreEqual("abiz_union_hub", _createRequests[0]["SolutionUniqueName"]);
        Assert.AreEqual(1, _addSolutionRequests.Count);
        Assert.AreEqual(74, _addSolutionRequests[0].ComponentType);
        Assert.AreEqual(_rules[0].Id, _addSolutionRequests[0].ComponentId);
        Assert.AreEqual("abiz_union_hub", _addSolutionRequests[0].SolutionUniqueName);
        Assert.IsFalse(_addSolutionRequests[0].AddRequiredComponents);
        Assert.IsFalse(_addSolutionRequests[0].DoNotIncludeSubcomponents);

        var bind = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "bind",
            target: "abiz_show_first_4",
            entity_name: "contact",
            solution_name: "abiz_union_hub",
            payload: JsonNode.Parse("""{"attribute_name":"abiz_client_secret"}""")!.AsObject());
        Assert.IsFalse(bind.IsError == true, bind.GetText());
        Assert.IsFalse(bind.GetText().Contains("Could not resolve", StringComparison.OrdinalIgnoreCase), bind.GetText());
        Assert.AreEqual(2, _createRequests.Count);
        Assert.AreEqual("abiz_union_hub", _createRequests[1]["SolutionUniqueName"]);
        Assert.AreEqual(2, _addSolutionRequests.Count);
        Assert.AreEqual(9820, _addSolutionRequests[1].ComponentType);
        Assert.AreEqual(_bindings[0].Id, _addSolutionRequests[1].ComponentId);
        Assert.AreEqual("abiz_union_hub", _addSolutionRequests[1].SolutionUniqueName);
        Assert.IsFalse(_addSolutionRequests[1].AddRequiredComponents);
        Assert.IsFalse(_addSolutionRequests[1].DoNotIncludeSubcomponents);
    }

    [TestMethod]
    public async Task MaskingRule_Create_WithSolutionName_FallsBackToDefinitionNameWhenPrimaryEntityMissing()
    {
        var pubId = Guid.NewGuid();
        _publisher = new Entity("publisher", pubId) { ["customizationprefix"] = "abiz" };
        _solution = new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = "abiz_union_hub",
            ["friendlyname"] = "Union Hub",
            ["ismanaged"] = false,
            ["publisherid"] = new EntityReference("publisher", pubId)
        };
        _componentDefinitions.Add(new Entity("solutioncomponentdefinition", Guid.NewGuid())
        {
            ["solutioncomponenttype"] = 74,
            ["name"] = "MaskingRule"
        });

        var create = await NewAdminTool().InvokeAsync(
            resource: "masking_rule",
            action: "create",
            solution_name: "abiz_union_hub",
            payload: JsonNode.Parse("""{"unique_name":"abiz_show_first_4","display_name":"Show First 4","regular_expression":"(?<=^.{4}).+","masked_character":"*"}""")!.AsObject());

        Assert.IsFalse(create.IsError == true, create.GetText());
        Assert.AreEqual(1, _addSolutionRequests.Count);
        Assert.AreEqual(74, _addSolutionRequests[0].ComponentType);
        Assert.IsFalse(_addSolutionRequests[0].DoNotIncludeSubcomponents);
    }

    [TestMethod]
    public async Task MaskingRule_Test_ReplacesMultiCharacterMatchSpansCharacterByCharacter()
    {
        var tool = NewAdminTool();

        var multiSample = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "test",
            payload: JsonNode.Parse("""{"regular_expression":"(?<=^.{4}).+","masked_character":"#","sample_inputs":["Abcd123456","1234","SecretToken99"]}""")!.AsObject());

        Assert.IsFalse(multiSample.IsError == true, multiSample.GetText());
        var results = multiSample.StructuredContent!.Value.GetProperty("results");
        Assert.AreEqual(3, results.GetArrayLength());
        Assert.AreEqual("Abcd######", results[0].GetProperty("masked").GetString());
        Assert.AreEqual("1234", results[1].GetProperty("masked").GetString());
        Assert.AreEqual("Secr#########", results[2].GetProperty("masked").GetString());

        var multiSpan = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "test",
            payload: JsonNode.Parse("""{"regular_expression":"\\d{4}","masked_character":"*","sample_input":"4111-2222-3333-4444"}""")!.AsObject());

        Assert.IsFalse(multiSpan.IsError == true, multiSpan.GetText());
        Assert.AreEqual("****-****-****-****", multiSpan.StructuredContent!.Value.GetProperty("results")[0].GetProperty("masked").GetString());
    }

    [TestMethod]
    public async Task MaskingRule_DetailAndListBindings_ReturnSelectedRuleAndBindings()
    {
        var rule = SeedRule("abiz_mask_secret");
        SeedBinding(rule, "contact", "abiz_secret");
        SeedBinding(rule, "account", "abiz_api_key");
        var tool = NewAdminTool();

        var detail = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "detail",
            target: rule.Id.ToString("D"));

        Assert.IsFalse(detail.IsError == true, detail.GetText());
        Assert.AreEqual(2, detail.StructuredContent!.Value.GetProperty("bindingCount").GetInt32());
        Assert.AreEqual("abiz_mask_secret", detail.StructuredContent.Value.GetProperty("rule").GetProperty("uniqueName").GetString());

        var filtered = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "list_bindings",
            target: "abiz_mask_secret",
            entity_name: "Contact");

        Assert.IsFalse(filtered.IsError == true, filtered.GetText());
        Assert.AreEqual(1, filtered.StructuredContent!.Value.GetProperty("totalCount").GetInt32());
        Assert.AreEqual("contact", filtered.StructuredContent.Value.GetProperty("bindings")[0].GetProperty("entityLogicalName").GetString());

        var all = await tool.InvokeAsync(resource: "masking_rule", action: "list_bindings");
        Assert.IsFalse(all.IsError == true, all.GetText());
        Assert.AreEqual(2, all.StructuredContent!.Value.GetProperty("totalCount").GetInt32());
    }

    [TestMethod]
    public async Task MaskingRule_DetailAndListBindings_ReportMissingSelectorsAndEntities()
    {
        var tool = NewAdminTool();

        var missingDetail = await tool.InvokeAsync(resource: "masking_rule", action: "detail");
        Assert.IsTrue(missingDetail.IsError == true);
        StringAssert.Contains(missingDetail.GetText(), "target (masking rule GUID or uniquename) is required");

        var missingRule = await tool.InvokeAsync(resource: "masking_rule", action: "detail", target: "missing_rule");
        Assert.IsTrue(missingRule.IsError == true);
        StringAssert.Contains(missingRule.GetText(), "was not found");

        var missingEntity = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "list_bindings",
            entity_name: "unknown_table");
        Assert.IsTrue(missingEntity.IsError == true);
        StringAssert.Contains(missingEntity.GetText(), "not found");

        var missingBindingRule = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "list_bindings",
            target: "missing_rule");
        Assert.IsTrue(missingBindingRule.IsError == true);
        StringAssert.Contains(missingBindingRule.GetText(), "was not found");
    }

    [TestMethod]
    public async Task MaskingRule_List_FiltersByUniqueNameAndDisplayNameCaseInsensitively()
    {
        SeedRule("abiz_mask_secret");
        var other = SeedRule("abiz_mask_token");
        other["displayname"] = "Mask API token";

        var byName = await NewAdminTool().InvokeAsync(
            resource: "masking_rule",
            action: "list",
            payload: new JsonObject { ["filter"] = "SECRET" });
        Assert.AreEqual(1, byName.StructuredContent!.Value.GetProperty("totalCount").GetInt32());

        var byDisplayName = await NewAdminTool().InvokeAsync(
            resource: "masking_rule",
            action: "list",
            payload: new JsonObject { ["filter"] = "api token" });
        Assert.AreEqual(1, byDisplayName.StructuredContent!.Value.GetProperty("totalCount").GetInt32());
        Assert.AreEqual("abiz_mask_token", byDisplayName.StructuredContent.Value.GetProperty("rules")[0].GetProperty("uniqueName").GetString());
    }

    [TestMethod]
    public async Task MaskingRule_Test_UsesSavedRuleAndRejectsMissingSampleInputs()
    {
        SeedRule("abiz_mask_secret");
        var tool = NewAdminTool();

        var savedRule = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "test",
            target: "abiz_mask_secret",
            payload: new JsonObject { ["sample_input"] = "secret" });

        Assert.IsFalse(savedRule.IsError == true, savedRule.GetText());
        Assert.AreEqual("******", savedRule.StructuredContent!.Value.GetProperty("results")[0].GetProperty("masked").GetString());
        Assert.AreEqual("abiz_mask_secret", savedRule.StructuredContent.Value.GetProperty("rule").GetString());

        var noSelector = await tool.InvokeAsync(resource: "masking_rule", action: "test", payload: new JsonObject());
        Assert.IsTrue(noSelector.IsError == true);
        StringAssert.Contains(noSelector.GetText(), "Provide payload.regular_expression");

        var noRule = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "test",
            target: "missing_rule",
            payload: new JsonObject { ["sample_input"] = "secret" });
        Assert.IsTrue(noRule.IsError == true);
        StringAssert.Contains(noRule.GetText(), "was not found");

        var noSamples = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "test",
            payload: new JsonObject { ["regular_expression"] = "." });
        Assert.IsTrue(noSamples.IsError == true);
        StringAssert.Contains(noSamples.GetText(), "Provide payload.sample_input");

        var longMask = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "test",
            payload: new JsonObject { ["regular_expression"] = ".", ["masked_character"] = "ab", ["sample_input"] = "secret" });
        Assert.IsTrue(longMask.IsError == true);
        StringAssert.Contains(longMask.GetText(), "single character");
    }

    [TestMethod]
    public async Task MaskingRule_Create_RejectsInvalidAndOversizedFields()
    {
        var cases = new (JsonObject Payload, string Expected)[]
        {
            (new JsonObject { ["display_name"] = "Mask", ["regular_expression"] = "." }, "payload.unique_name"),
            (new JsonObject { ["unique_name"] = "invalid", ["display_name"] = "Mask", ["regular_expression"] = "." }, "Invalid unique_name"),
            (new JsonObject { ["unique_name"] = "abiz_mask_secret", ["regular_expression"] = "." }, "payload.display_name"),
            (new JsonObject { ["unique_name"] = "abiz_mask_secret", ["display_name"] = new string('x', 101), ["regular_expression"] = "." }, "at most 100 characters"),
            (new JsonObject { ["unique_name"] = "abiz_mask_secret", ["display_name"] = "Mask", ["description"] = new string('x', 501), ["regular_expression"] = "." }, "description must be at most 500 characters"),
            (new JsonObject { ["unique_name"] = "abiz_mask_secret", ["display_name"] = "Mask", ["regular_expression"] = "[" }, "Invalid .NET regular_expression"),
            (new JsonObject { ["unique_name"] = "abiz_mask_secret", ["display_name"] = "Mask", ["regular_expression"] = new string('x', 501) }, "regular_expression must be at most 500 characters"),
            (new JsonObject { ["unique_name"] = "abiz_mask_secret", ["display_name"] = "Mask", ["regular_expression"] = ".", ["masked_character"] = "##" }, "masked_character must be a single character")
        };

        foreach (var (payload, expected) in cases)
        {
            var result = await NewAdminTool().InvokeAsync(resource: "masking_rule", action: "create", payload: payload);
            Assert.IsTrue(result.IsError == true, result.GetText());
            StringAssert.Contains(result.GetText(), expected);
        }

        Assert.AreEqual(0, _rules.Count);
    }

    [TestMethod]
    public async Task MaskingRule_Update_RejectsManagedAndInvalidValuesAndReportsNoChanges()
    {
        var rule = SeedRule("abiz_mask_secret");
        var tool = NewAdminTool();

        var noChanges = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "update",
            target: "abiz_mask_secret",
            payload: new JsonObject());
        Assert.IsFalse(noChanges.IsError == true, noChanges.GetText());
        Assert.AreEqual("no_changes", noChanges.StructuredContent!.Value.GetProperty("status").GetString());

        var managed = SeedRule("abiz_managed", isManaged: true);
        var managedResult = await tool.InvokeAsync(
            resource: "masking_rule",
            action: "update",
            target: managed.Id.ToString("D"),
            payload: new JsonObject { ["description"] = "Cannot change" });
        Assert.IsTrue(managedResult.IsError == true);
        StringAssert.Contains(managedResult.GetText(), "cannot be updated");

        var cases = new (JsonObject Payload, string Expected)[]
        {
            (new JsonObject { ["description"] = new string('x', 501) }, "description must be at most 500 characters"),
            (new JsonObject { ["regular_expression"] = "[" }, "Invalid .NET regular_expression"),
            (new JsonObject { ["regular_expression"] = new string('x', 501) }, "regular_expression must be at most 500 characters"),
            (new JsonObject { ["masked_character"] = "##" }, "masked_character must be a single character")
        };
        foreach (var (payload, expected) in cases)
        {
            var result = await tool.InvokeAsync(resource: "masking_rule", action: "update", target: rule.Id.ToString("D"), payload: payload);
            Assert.IsTrue(result.IsError == true, result.GetText());
            StringAssert.Contains(result.GetText(), expected);
        }
    }

    [TestMethod]
    public async Task MaskingRule_Bind_ReportsMissingInputsUnknownRuleEntityAndExistingBinding()
    {
        var tool = NewAdminTool();

        var noRule = await tool.InvokeAsync(resource: "masking_rule", action: "bind",
            payload: new JsonObject { ["attribute_name"] = "secret" });
        Assert.IsTrue(noRule.IsError == true);
        StringAssert.Contains(noRule.GetText(), "target (or payload.rule");

        var noEntity = await tool.InvokeAsync(resource: "masking_rule", action: "bind", target: "abiz_mask",
            payload: new JsonObject { ["attribute_name"] = "secret" });
        Assert.IsTrue(noEntity.IsError == true);
        StringAssert.Contains(noEntity.GetText(), "entity_name");

        var noAttribute = await tool.InvokeAsync(resource: "masking_rule", action: "bind", target: "abiz_mask", entity_name: "contact");
        Assert.IsTrue(noAttribute.IsError == true);
        StringAssert.Contains(noAttribute.GetText(), "attribute_name");

        var missingRule = await tool.InvokeAsync(resource: "masking_rule", action: "bind", target: "abiz_missing",
            entity_name: "contact", payload: new JsonObject { ["attribute_name"] = "secret" });
        Assert.IsTrue(missingRule.IsError == true);
        StringAssert.Contains(missingRule.GetText(), "was not found");

        var rule = SeedRule("abiz_mask");
        var unknownEntity = await tool.InvokeAsync(resource: "masking_rule", action: "bind", target: rule.Id.ToString("D"),
            entity_name: "missing_table", payload: new JsonObject { ["attribute_name"] = "secret" });
        Assert.IsTrue(unknownEntity.IsError == true);
        StringAssert.Contains(unknownEntity.GetText(), "missing_table");

        SeedBinding(rule, "contact", "secret");
        var duplicate = await tool.InvokeAsync(resource: "masking_rule", action: "bind", target: rule.Id.ToString("D"),
            entity_name: "contact", payload: new JsonObject { ["attribute_name"] = "secret" });
        Assert.IsTrue(duplicate.IsError == true);
        StringAssert.Contains(duplicate.GetText(), "already bound");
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
