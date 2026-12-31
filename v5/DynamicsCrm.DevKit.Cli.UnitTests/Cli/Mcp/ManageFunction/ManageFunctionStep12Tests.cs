#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using FakeXrmEasy.Abstractions;
using FakeXrmEasy.Middleware;
using FakeXrmEasy.Middleware.Crud;
using FakeXrmEasy.Middleware.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageFunction;

/// <summary>
/// DEVKIT-FUNCTIONS-001 (L369.1, L369.2, L369.3) coverage:
/// - L369.1: read-only capability detection for public instant/automated messages + authoring gate (0 writes)
/// - L369.2: read-only inspection of automated low-code plug-in steps + automated authoring gate (0 writes)
/// - L369.3: strict invoke conversion for Entity, EntityReference, Money, Picklist with LogicalEntityName validation & no timeout retry
/// </summary>
[TestClass]
public sealed class ManageFunctionStep12Tests
{
    private IXrmFakedContext _ctx = null!;
    private Step12FunctionOrgService _service = null!;

    [TestInitialize]
    public void Setup()
    {
        _ctx = MiddlewareBuilder.New()
            .AddCrud()
            .AddFakeMessageExecutors()
            .UseCrud()
            .UseMessages()
            .SetLicense(FakeXrmEasy.Abstractions.Enums.FakeXrmEasyLicense.RPL_1_5)
            .Build();
        _service = new Step12FunctionOrgService(_ctx.GetOrganizationService());
    }

    private ManageFunctionTool NewTool(bool dryRun = false) =>
        new(_service, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(false));

    private Guid SeedFunction(string uniqueName, bool compiled = true, string expression = "{ Total: 1 }")
    {
        var fxId = Guid.NewGuid();
        var fx = new Entity("fxexpression", fxId)
        {
            ["name"] = uniqueName,
            ["uniquename"] = uniqueName,
            ["expression"] = expression
        };
        if (compiled) fx["compiledexpression"] = "compiled-il";
        _ctx.GetOrganizationService().Create(fx);

        var apiId = Guid.NewGuid();
        var api = new Entity("customapi", apiId)
        {
            ["uniquename"] = uniqueName,
            ["name"] = uniqueName,
            ["displayname"] = uniqueName,
            ["isfunction"] = true,
            ["bindingtype"] = new OptionSetValue(0),
            ["ismanaged"] = false,
            ["statuscode"] = new OptionSetValue(1),
            ["fxexpressionid"] = new EntityReference("fxexpression", fxId)
        };
        _ctx.GetOrganizationService().Create(api);
        return apiId;
    }

    private void SeedInput(string name, int type, bool isOptional = false, string? logicalEntityName = null)
    {
        var row = new Entity("customapirequestparameter", Guid.NewGuid())
        {
            ["uniquename"] = name,
            ["name"] = name,
            ["type"] = new OptionSetValue(type),
            ["isoptional"] = isOptional
        };
        if (!string.IsNullOrWhiteSpace(logicalEntityName))
            row["logicalentityname"] = logicalEntityName;
        _service.RequestParameterRows.Add(row);
    }

    [TestMethod]
    public void L369_1_Capabilities_DetectsPublicMessagesReadOnly_AndGatesAuthoringWithZeroWrites()
    {
        _service.PublicMessages.AddRange([
            "GenerateInstantPlugin", "UpdateInstantPlugin", "DeleteInstantPlugin",
            "GenerateAutomatedPlugin", "UpdateAutomatedPlugin", "DeleteAutomatedPlugin"
        ]);

        var capResult = NewTool().manage_function("capabilities");
        Assert.IsFalse(capResult.IsError == true);
        var json = capResult.StructuredContent?.GetRawText() ?? "";
        StringAssert.Contains(json, "\"authoringSupported\":false");
        StringAssert.Contains(json, "\"writesPerformed\":0");
        StringAssert.Contains(json, "GenerateInstantPlugin");
        StringAssert.Contains(json, "GenerateAutomatedPlugin");
        StringAssert.Contains(json, "\"EntityReference\"");
        StringAssert.Contains(json, "\"Money\"");
        StringAssert.Contains(json, "\"Picklist\"");
        Assert.AreEqual(0, _service.ExecuteCount);

        foreach (var gated in new[] { "create", "update", "delete" })
        {
            var r = NewTool().manage_function(gated, function_name: "devkit_Test");
            Assert.IsTrue(r.IsError == true, gated);
            StringAssert.Contains(r.GetText(), "not available yet");
        }
        Assert.AreEqual(0, _service.ExecuteCount);
    }

    [TestMethod]
    public void L369_2_ListAutomated_ReadsFxStepsAndFiltersByEntity_AndGatesAutomatedAuthoringZeroWrites()
    {
        var fxId1 = Guid.NewGuid();
        var fxId2 = Guid.NewGuid();
        _service.AutomatedStepRows.Add(new Entity("sdkmessageprocessingstep", Guid.NewGuid())
        {
            ["name"] = "AutoAccountCreate",
            ["stage"] = new OptionSetValue(20),
            ["mode"] = new OptionSetValue(0),
            ["filteringattributes"] = "name,revenue",
            ["statecode"] = new OptionSetValue(0),
            ["ismanaged"] = false,
            ["fxexpressionid"] = new EntityReference("fxexpression", fxId1),
            ["msg.name"] = new AliasedValue("sdkmessage", "name", "Create"),
            ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "account"),
            ["fx.uniquename"] = new AliasedValue("fxexpression", "uniquename", "devkit_auto_acct"),
            ["fx.expression"] = new AliasedValue("fxexpression", "expression", "If(IsBlank(NewRecord.name), Error(\"Required\"))"),
            ["fx.compiledexpression"] = new AliasedValue("fxexpression", "compiledexpression", "compiled")
        });
        _service.AutomatedStepRows.Add(new Entity("sdkmessageprocessingstep", Guid.NewGuid())
        {
            ["name"] = "AutoContactUpdate",
            ["stage"] = new OptionSetValue(30),
            ["mode"] = new OptionSetValue(0),
            ["statecode"] = new OptionSetValue(0),
            ["ismanaged"] = false,
            ["fxexpressionid"] = new EntityReference("fxexpression", fxId2),
            ["msg.name"] = new AliasedValue("sdkmessage", "name", "Update"),
            ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "contact"),
            ["fx.uniquename"] = new AliasedValue("fxexpression", "uniquename", "devkit_auto_contact"),
            ["fx.expression"] = new AliasedValue("fxexpression", "expression", "{}")
        });

        var allResult = NewTool().manage_function("list_automated");
        Assert.IsFalse(allResult.IsError == true);
        var allJson = allResult.StructuredContent?.GetRawText() ?? "";
        StringAssert.Contains(allJson, "\"count\":2");
        StringAssert.Contains(allJson, "\"kind\":\"automated\"");
        StringAssert.Contains(allJson, "\"stageName\":\"PreOperation\"");
        StringAssert.Contains(allJson, "\"stageName\":\"MainOperation\"");
        StringAssert.Contains(allJson, "\"authoringSupported\":false");
        StringAssert.Contains(allJson, "\"writesPerformed\":0");

        var filtered = NewTool().manage_function("list_automated", entity_name: "account");
        Assert.IsFalse(filtered.IsError == true);
        var filteredJson = filtered.StructuredContent?.GetRawText() ?? "";
        StringAssert.Contains(filteredJson, "\"count\":1");
        StringAssert.Contains(filteredJson, "AutoAccountCreate");
        Assert.IsFalse(filteredJson.Contains("AutoContactUpdate"));

        foreach (var gated in new[] { "create_automated", "update_automated", "delete_automated" })
        {
            var r = NewTool().manage_function(gated, function_name: "AutoAccountCreate");
            Assert.IsTrue(r.IsError == true, gated);
            StringAssert.Contains(r.GetText(), "not available yet");
        }
        Assert.AreEqual(0, _service.ExecuteCount);
    }

    [TestMethod]
    public void L369_3_Invoke_EntityReference_Entity_Money_Picklist_ValidAndMismatchedMetadata()
    {
        var apiId = SeedFunction("devkit_ComplexFn");
        SeedInput("AccountRef", 5, logicalEntityName: "account");
        SeedInput("AccountEntity", 3, logicalEntityName: "account");
        SeedInput("Amount", 8);
        SeedInput("Priority", 9);

        var accountId = Guid.NewGuid();

        // Offline prompt example: EntityReference(account) given contact -> rejected BEFORE invoke (0 Execute)
        var mismatchRef = NewTool().manage_function("invoke", function_name: apiId.ToString(),
            arguments_json: $"{{\"AccountRef\":{{\"logicalName\":\"contact\",\"id\":\"{accountId}\"}},\"AccountEntity\":{{\"logicalName\":\"account\",\"id\":\"{accountId}\"}},\"Amount\":100.5,\"Priority\":1}}");
        Assert.IsTrue(mismatchRef.IsError == true);
        StringAssert.Contains(mismatchRef.GetText(), "expects EntityReference for logical entity 'account', but got 'contact'");
        Assert.AreEqual(0, _service.ExecuteCount);

        // Entity(account) given contact -> rejected BEFORE invoke (0 Execute)
        var mismatchEntity = NewTool().manage_function("invoke", function_name: apiId.ToString(),
            arguments_json: $"{{\"AccountRef\":{{\"logicalName\":\"account\",\"id\":\"{accountId}\"}},\"AccountEntity\":{{\"logicalName\":\"contact\",\"id\":\"{accountId}\"}},\"Amount\":100.5,\"Priority\":1}}");
        Assert.IsTrue(mismatchEntity.IsError == true);
        StringAssert.Contains(mismatchEntity.GetText(), "expects Entity for logical entity 'account', but got 'contact'");
        Assert.AreEqual(0, _service.ExecuteCount);

        // Invalid Picklist (float) and invalid Money (string) -> rejected BEFORE invoke (0 Execute)
        var badPicklist = NewTool().manage_function("invoke", function_name: apiId.ToString(),
            arguments_json: $"{{\"AccountRef\":{{\"logicalName\":\"account\",\"id\":\"{accountId}\"}},\"AccountEntity\":{{\"logicalName\":\"account\"}},\"Amount\":100.5,\"Priority\":1.5}}");
        Assert.IsTrue(badPicklist.IsError == true);
        StringAssert.Contains(badPicklist.GetText(), "Picklist");
        Assert.AreEqual(0, _service.ExecuteCount);

        var badMoney = NewTool().manage_function("invoke", function_name: apiId.ToString(),
            arguments_json: $"{{\"AccountRef\":{{\"logicalName\":\"account\",\"id\":\"{accountId}\"}},\"AccountEntity\":{{\"logicalName\":\"account\"}},\"Amount\":\"100.5\",\"Priority\":1}}");
        Assert.IsTrue(badMoney.IsError == true);
        StringAssert.Contains(badMoney.GetText(), "Money");
        Assert.AreEqual(0, _service.ExecuteCount);

        // Valid invocation -> converts all 4 types into exact SDK types and executes once
        _service.InvokeResponse = new OrganizationResponse();
        _service.InvokeResponse["Result"] = new Money(250.75m);

        var ok = NewTool().manage_function("invoke", function_name: apiId.ToString(),
            arguments_json: $"{{\"AccountRef\":{{\"logicalName\":\"account\",\"id\":\"{accountId}\",\"name\":\"Contoso\"}},\"AccountEntity\":{{\"logicalName\":\"account\",\"id\":\"{accountId}\",\"attributes\":{{\"name\":\"Contoso\",\"numberofemployees\":50}}}},\"Amount\":{{\"value\":125.5}},\"Priority\":{{\"value\":100000001}}}}");
        Assert.IsFalse(ok.IsError == true, ok.GetText());
        Assert.AreEqual(1, _service.ExecuteCount);

        var req = _service.LastExecuteRequest!;
        var er = req["AccountRef"] as EntityReference;
        Assert.IsNotNull(er);
        Assert.AreEqual("account", er.LogicalName);
        Assert.AreEqual(accountId, er.Id);
        Assert.AreEqual("Contoso", er.Name);

        var ent = req["AccountEntity"] as Entity;
        Assert.IsNotNull(ent);
        Assert.AreEqual("account", ent.LogicalName);
        Assert.AreEqual(accountId, ent.Id);
        Assert.AreEqual("Contoso", ent["name"]);
        Assert.AreEqual(50, ent["numberofemployees"]);

        var money = req["Amount"] as Money;
        Assert.IsNotNull(money);
        Assert.AreEqual(125.5m, money.Value);

        var picklist = req["Priority"] as OptionSetValue;
        Assert.IsNotNull(picklist);
        Assert.AreEqual(100000001, picklist.Value);
    }

    [TestMethod]
    public void L369_3_Invoke_Timeout_DoesNotAutoRetry_AndValidateNeverExecutes()
    {
        var uncompiledId = SeedFunction("devkit_Uncompiled", compiled: false, expression: "{ Total: 1 }");
        var val = NewTool().manage_function("validate", function_name: uncompiledId.ToString(),
            definition_json: "{\"displayName\":\"Uncompiled\",\"formula\":\"{ Total: 1 }\"}");
        Assert.IsFalse(val.IsError == true);
        var valJson = val.StructuredContent?.GetRawText() ?? "";
        StringAssert.Contains(valJson, "\"validationLevel\":\"structural\\u002Bmetadata\"");
        StringAssert.Contains(valJson, "\"serverValidated\":false");
        StringAssert.Contains(valJson, "\"status\":\"invalid\"");
        Assert.AreEqual(0, _service.ExecuteCount);

        var apiId = SeedFunction("devkit_SlowFn", compiled: true);
        _service.ThrowOnExecute = new TimeoutException("Request timed out");
        var timedOut = NewTool().manage_function("invoke", function_name: apiId.ToString(), arguments_json: "{}");
        Assert.IsTrue(timedOut.IsError == true);
        StringAssert.Contains(timedOut.GetText(), "timed out");
        StringAssert.Contains(timedOut.GetText(), "Do not retry automatically");
        Assert.AreEqual(1, _service.ExecuteCount, "Invoke must never auto-retry after TimeoutException.");
    }

    private sealed class Step12FunctionOrgService(IOrganizationService inner) : IOrganizationService
    {
        public List<Entity> RequestParameterRows { get; } = [];
        public List<Entity> AutomatedStepRows { get; } = [];
        public List<string> PublicMessages { get; } = [];
        public int ExecuteCount { get; private set; }
        public OrganizationRequest? LastExecuteRequest { get; private set; }
        public OrganizationResponse? InvokeResponse { get; set; }
        public Exception? ThrowOnExecute { get; set; }

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            if (query is FetchExpression fetch)
            {
                var xml = fetch.Query;
                if (xml.Contains("aggregate='true'"))
                    return new EntityCollection([new Entity("sdkmessageprocessingstep") { ["count"] = new AliasedValue(null, null, 1) }]);
                if (xml.Contains("name='customapirequestparameter'"))
                    return new EntityCollection(RequestParameterRows.ToList());
                if (xml.Contains("name='customapiresponseproperty'"))
                    return new EntityCollection();
                if (xml.Contains("name='sdkmessageprocessingstep'") && xml.Contains("name='fxexpression'"))
                {
                    IEnumerable<Entity> rows = AutomatedStepRows;
                    var marker = "attribute='primaryobjecttypecode' operator='eq' value='";
                    var idx = xml.IndexOf(marker, StringComparison.Ordinal);
                    if (idx >= 0)
                    {
                        var start = idx + marker.Length;
                        var end = xml.IndexOf('\'', start);
                        var entityFilter = xml.Substring(start, end - start);
                        rows = rows.Where(r => r.TryGetAttributeValue<AliasedValue>("flt.primaryobjecttypecode", out var a)
                            && string.Equals(a?.Value?.ToString(), entityFilter, StringComparison.OrdinalIgnoreCase));
                    }
                    return new EntityCollection(rows.ToList());
                }
                if (xml.Contains("name='sdkmessage'"))
                {
                    return new EntityCollection(PublicMessages
                        .Select(m => new Entity("sdkmessage", Guid.NewGuid()) { ["name"] = m, ["isprivate"] = false })
                        .ToList());
                }
            }
            return inner.RetrieveMultiple(query);
        }

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => inner.Retrieve(entityName, id, columnSet);
        public Guid Create(Entity entity) => inner.Create(entity);
        public void Update(Entity entity) => inner.Update(entity);
        public void Delete(string entityName, Guid id) => inner.Delete(entityName, id);
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            ExecuteCount++;
            LastExecuteRequest = request;
            if (ThrowOnExecute != null) throw ThrowOnExecute;
            return InvokeResponse ?? new OrganizationResponse();
        }
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
    }
}
