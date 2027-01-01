#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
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
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageForm;

[TestClass]
public sealed class FormSetOrderTests_Step6A
{
    private const string Table = "account";

    private const string FormXmlWithLegacyFooter = """
        <form showImage="true">
          <tabs>
            <tab name="tab_general" id="{D2B7AB0D-AD02-4B3E-9C61-C72D8D9F2A11}" showlabel="true" locklevel="0" expanded="true">
              <labels><label description="General" languagecode="1033" /></labels>
              <columns>
                <column width="100%">
                  <sections>
                    <section name="sec_general" id="{11111111-1111-1111-1111-111111111111}" showlabel="true" locklevel="0" columns="1">
                      <labels><label description="General Section" languagecode="1033" /></labels>
                      <rows />
                    </section>
                  </sections>
                </column>
              </columns>
            </tab>
          </tabs>
          <footer id="{AAAA1111-2222-3333-4444-555566667777}" columns="111" labelwidth="115" celllabelalignment="Left" celllabelposition="Left">
            <rows>
              <row>
                <cell id="{BBBB1111-2222-3333-4444-555566667777}" showlabel="true">
                  <labels><label description="Legacy Status" languagecode="1033" /></labels>
                  <control id="footer_statecode" classid="{3EF39988-22BB-4F0B-BBBE-64B5A3748AEE}" datafieldname="statecode" disabled="true" />
                </cell>
              </row>
            </rows>
          </footer>
        </form>
        """;

    private const string FormXmlWithDuplicateOnLoadHandlers = """
        <form showImage="true">
          <tabs>
            <tab name="tab_general" id="{D2B7AB0D-AD02-4B3E-9C61-C72D8D9F2A11}" showlabel="true" locklevel="0" expanded="true">
              <labels><label description="General" languagecode="1033" /></labels>
              <columns>
                <column width="100%">
                  <sections>
                    <section name="sec_general" id="{11111111-1111-1111-1111-111111111111}" showlabel="true" locklevel="0" columns="1">
                      <labels><label description="General Section" languagecode="1033" /></labels>
                      <rows>
                        <row>
                          <cell id="{CCCC1111-2222-3333-4444-555566667777}" showlabel="true">
                            <labels><label description="Phone" languagecode="1033" /></labels>
                            <control id="telephone1" classid="{4273EDBD-AC1D-40D3-9FB2-095C621B552D}" datafieldname="telephone1" />
                          </cell>
                        </row>
                      </rows>
                    </section>
                  </sections>
                </column>
              </columns>
            </tab>
          </tabs>
          <events>
            <event name="onload" application="false" active="true" eventType="ControlEvent">
              <Handlers>
                <Handler functionName="onLoadHandler" libraryName="new_libA.js" handlerUniqueId="{10000000-0000-0000-0000-000000000001}" enabled="true" passExecutionContext="true" parameters="&quot;fromA&quot;">
                  <dependencies><dependency id="{20000000-0000-0000-0000-000000000001}" /></dependencies>
                </Handler>
                <Handler functionName="onLoadHandler" libraryName="new_libB.js" handlerUniqueId="{10000000-0000-0000-0000-000000000002}" enabled="true" passExecutionContext="true" parameters="&quot;fromB&quot;">
                  <dependencies><dependency id="{20000000-0000-0000-0000-000000000002}" /></dependencies>
                </Handler>
                <Handler functionName="afterInit" libraryName="new_libC.js" handlerUniqueId="{10000000-0000-0000-0000-000000000003}" enabled="false" passExecutionContext="false">
                  <dependencies><dependency id="{20000000-0000-0000-0000-000000000003}" /></dependencies>
                </Handler>
              </Handlers>
            </event>
            <event name="onchange" application="false" active="true" eventType="DataEvent" attribute="telephone1">
              <Handlers>
                <Handler functionName="onPhoneChange" libraryName="new_libA.js" handlerUniqueId="{10000000-0000-0000-0000-000000000004}" enabled="true" passExecutionContext="true">
                  <dependencies><dependency id="{20000000-0000-0000-0000-000000000001}" /></dependencies>
                </Handler>
              </Handlers>
            </event>
          </events>
          <formLibraries>
            <Library name="new_libA.js" libraryUniqueId="{20000000-0000-0000-0000-000000000001}" />
            <Library name="new_libB.js" libraryUniqueId="{20000000-0000-0000-0000-000000000002}" />
            <Library name="new_libC.js" libraryUniqueId="{20000000-0000-0000-0000-000000000003}" />
          </formLibraries>
        </form>
        """;

    // ── L268.1: Deprecated footer guard & legacy <footer> preservation ────────

    [TestMethod]
    public void L268_1_EditingOtherFormXmlPartsPreservesLegacyFooter()
    {
        using var fake = new FakeSdkClient();
        var runner = new FormXmlOperationsRunner(fake.Client);
        var ops = JsonSerializer.Deserialize<List<JsonElement>>("""
            [
              {
                "action": "manage_tab",
                "manage_action": "update",
                "tab": "tab_general",
                "label": "General Updated"
              }
            ]
            """)!;

        var (modifiedXml, _, _) = runner.Run(FormXmlWithLegacyFooter, Table, ops);

        var originalFooter = XDocument.Parse(FormXmlWithLegacyFooter).Root!.Element("footer")!;
        var updatedDoc = XDocument.Parse(modifiedXml);
        var updatedFooter = updatedDoc.Root!.Element("footer");

        Assert.IsNotNull(updatedFooter, "Existing legacy <footer> must be preserved when editing other parts of FormXML.");
        Assert.IsTrue(XNode.DeepEquals(originalFooter, updatedFooter), "Legacy <footer> XML must remain completely unchanged.");
        Assert.AreEqual("General Updated", updatedDoc.Root.Element("tabs")!.Element("tab")!.Element("labels")!.Element("label")!.Attribute("description")!.Value);
    }

    [TestMethod]
    [DataRow("""[{"action":"manage_footer","manage_action":"add"}]""")]
    [DataRow("""[{"action":"manage_fields","manage_action":"add_footer","fields":["name"]}]""")]
    [DataRow("""[{"action":"manage_fields","manage_action":"add","target":"footer","fields":["name"]}]""")]
    [DataRow("""[{"action":"manage_fields","manage_action":"add","tab":"footer","fields":["name"]}]""")]
    [DataRow("""[{"action":"manage_form_properties","manage_action":"update","show_footer":true}]""")]
    public async Task L268_1_BlocksFooterEditOperationsWithZeroWrites(string operationsJson)
    {
        using var probe = new FormToolProbe(formType: 2, formXml: FormXmlWithLegacyFooter);
        var result = await probe.Tool.manage_form(
            server: null,
            action: "update",
            entity_name: Table,
            form_id: probe.FormId.ToString("D"),
            operations: operationsJson);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "footer");
        StringAssert.Contains(Text(result), "deprecated");
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    public async Task L268_1_BlocksTopLevelFooterActionWithZeroWrites()
    {
        using var probe = new FormToolProbe(formType: 2, formXml: FormXmlWithLegacyFooter);
        var result = await probe.Tool.manage_form(
            server: null,
            action: "manage_footer",
            entity_name: Table,
            form_id: probe.FormId.ToString("D"));

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "deprecated");
        Assert.HasCount(0, probe.Writes);
    }

    // ── L269.1: Form type matrix (7 readable, 3 read-only, 4 writable) ──────

    [TestMethod]
    [DataRow(2, "Main")]
    [DataRow(4, "Preview")]
    [DataRow(5, "Mobile")]
    [DataRow(6, "QuickView")]
    [DataRow(7, "QuickCreate")]
    [DataRow(11, "Card")]
    [DataRow(12, "MainInteractive")]
    public async Task L269_1_ReadListSupportsAllSevenEntityFormTypes(int formType, string expectedTypeName)
    {
        using var probe = new FormToolProbe(formType: formType, formXml: FormXmlWithLegacyFooter);
        var result = await probe.Tool.manage_form(
            server: null,
            action: "list",
            entity_name: Table,
            form_type: formType);

        Assert.IsTrue(result.IsError != true, Text(result));
        var data = result.StructuredContent!.Value;
        Assert.AreEqual(1, data.GetProperty("totalCount").GetInt32());
        Assert.AreEqual(expectedTypeName, data.GetProperty("forms")[0].GetProperty("formTypeName").GetString());
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    [DataRow(4, "Preview")]
    [DataRow(5, "Mobile")]
    [DataRow(12, "MainInteractive")]
    public async Task L269_1_ReadOnlyFormTypesBlockCreateCopyDeleteSetOrderUpdateAndRenameWithZeroWrites(int formType, string typeName)
    {
        using var probe = new FormToolProbe(formType: formType, formXml: FormXmlWithLegacyFooter);

        // 1. create
        var createRes = await probe.Tool.manage_form(
            server: null,
            action: "create",
            entity_name: Table,
            form_name: $"New {typeName}",
            form_type: formType,
            formxml: "<form><tabs /></form>");
        Assert.IsTrue(createRes.IsError == true, Text(createRes));
        StringAssert.Contains(Text(createRes), "read-only");

        // 2. copy
        var copyRes = FormCopy.Run(probe.Connection, probe.FormId, $"Copy {typeName}", null, null, dryRun: false, CancellationToken.None);
        Assert.IsTrue(copyRes.IsError == true, Text(copyRes));
        StringAssert.Contains(Text(copyRes), "read-only");

        // 3. delete
        var deleteRes = await FormDelete.RunAsync(probe.Connection, probe.FormId, dryRun: false,
            () => Task.FromResult(probe.WorkspacePath), CancellationToken.None);
        Assert.IsTrue(deleteRes.IsError == true, Text(deleteRes));
        StringAssert.Contains(Text(deleteRes), "read-only");
        Assert.AreEqual("blocked_form_type", Details(deleteRes).GetProperty("status").GetString());

        // 4. set_order
        var orderRes = await FormOrder.SetAsync(probe.Connection, Table, [probe.FormId], dryRun: false,
            () => Task.FromResult(probe.WorkspacePath), CancellationToken.None, formType);
        Assert.IsTrue(orderRes.IsError == true, Text(orderRes));
        StringAssert.Contains(Text(orderRes), "read-only");

        // 5. update
        var updateRes = await probe.Tool.manage_form(
            server: null,
            action: "update",
            entity_name: Table,
            form_id: probe.FormId.ToString("D"),
            operations: """[{"action":"manage_tab","manage_action":"update","tab":"tab_general","label":"Blocked"}]""");
        Assert.IsTrue(updateRes.IsError == true, Text(updateRes));
        StringAssert.Contains(Text(updateRes), "read-only");

        // 6. rename
        var renameRes = await probe.Tool.manage_form(
            server: null,
            action: "rename",
            entity_name: Table,
            form_id: probe.FormId.ToString("D"),
            form_name: "Renamed Blocked");
        Assert.IsTrue(renameRes.IsError == true, Text(renameRes));
        StringAssert.Contains(Text(renameRes), "read-only");

        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    [DataRow(6)]
    [DataRow(7)]
    [DataRow(11)]
    public async Task L269_1_WritableNonMainFormTypesSupportSetOrderViaFormXmlWithoutPrivateMessages(int formType)
    {
        using var probe = new FormOrderMatrixProbe(formType);
        var result = await FormOrder.SetAsync(probe.Connection, Table, [probe.Second, probe.First], dryRun: false,
            () => Task.FromResult(probe.WorkspacePath), CancellationToken.None, formType);

        Assert.IsTrue(result.IsError != true, Text(result));
        var details = Details(result);
        Assert.AreEqual("updated", details.GetProperty("status").GetString());
        Assert.AreEqual(formType, details.GetProperty("formType").GetInt32());
        Assert.IsTrue(details.GetProperty("published").GetBoolean());
        Assert.HasCount(2, probe.Writes);
        Assert.IsInstanceOfType<ExecuteTransactionRequest>(probe.Writes[0]);
        Assert.IsInstanceOfType<PublishXmlRequest>(probe.Writes[1]);
    }

    // ── L269.2: set_state, get_roles, set_roles restricted to Main (2) ──────

    [TestMethod]
    [DataRow(6)]
    [DataRow(7)]
    [DataRow(11)]
    [DataRow(4)]
    [DataRow(5)]
    [DataRow(12)]
    public async Task L269_2_NonMainFormTypesBlockSetStateGetRolesAndSetRolesWithZeroWrites(int formType)
    {
        using var probe = new FormToolProbe(formType: formType, formXml: FormXmlWithLegacyFooter);

        // 1. set_state
        var stateRes = FormState.Set(probe.Connection, probe.FormId, activate: false, dryRun: false, CancellationToken.None);
        Assert.IsTrue(stateRes.IsError == true, Text(stateRes));
        StringAssert.Contains(Text(stateRes), "not a Main Form");

        // 2. get_roles
        var getRolesRes = FormSecurityRoles.Read(probe.Connection.OrgService, probe.FormId, CancellationToken.None);
        Assert.IsTrue(getRolesRes.IsError == true, Text(getRolesRes));
        StringAssert.Contains(Text(getRolesRes), "not a Main Form");

        // 3. set_roles
        var setRolesRes = await FormSecurityRoles.SetAsync(probe.Connection, probe.FormId, new HashSet<Guid>(), dryRun: false,
            () => Task.FromResult(probe.WorkspacePath), CancellationToken.None);
        Assert.IsTrue(setRolesRes.IsError == true, Text(setRolesRes));
        StringAssert.Contains(Text(setRolesRes), "not a Main Form");

        Assert.HasCount(0, probe.Writes);
    }

    // ── L269.3: manage_event direct handler update ──────────────────────────

    [TestMethod]
    public void L269_3_UpdateEventWithSameFunctionNameAcrossTwoLibrariesPreservesOrderFlagsAndSibling()
    {
        using var fake = new FakeSdkClient();
        var runner = new FormXmlOperationsRunner(fake.Client);
        var ops = JsonSerializer.Deserialize<List<JsonElement>>("""
            [
              {
                "action": "manage_event",
                "manage_action": "update",
                "event_name": "onload",
                "library": "new_libB.js",
                "function_name": "onLoadHandler",
                "enabled": false,
                "parameters": "\"updatedB\""
              }
            ]
            """)!;

        var (modifiedXml, summaries, _) = runner.Run(FormXmlWithDuplicateOnLoadHandlers, Table, ops);

        Assert.HasCount(1, summaries);
        StringAssert.Contains(summaries[0], "update_event");

        var doc = XDocument.Parse(modifiedXml);
        var handlers = doc.Root!.Element("events")!
            .Elements("event").Single(e => e.Attribute("name")?.Value == "onload")
            .Element("Handlers")!.Elements("Handler").ToList();

        Assert.HasCount(3, handlers);

        // Exact order preserved: [libA, libB, libC]
        CollectionAssert.AreEqual(
            new[] { "new_libA.js", "new_libB.js", "new_libC.js" },
            handlers.Select(h => h.Attribute("libraryName")?.Value).ToArray());

        // Sibling 0 (libA) completely untouched
        Assert.AreEqual("onLoadHandler", handlers[0].Attribute("functionName")?.Value);
        Assert.AreEqual("true", handlers[0].Attribute("enabled")?.Value);
        Assert.AreEqual("true", handlers[0].Attribute("passExecutionContext")?.Value);
        Assert.AreEqual("\"fromA\"", handlers[0].Attribute("parameters")?.Value);
        Assert.AreEqual("{10000000-0000-0000-0000-000000000001}", handlers[0].Attribute("handlerUniqueId")?.Value);

        // Target 1 (libB) updated in-place; unpassed passExecutionContext flag preserved
        Assert.AreEqual("onLoadHandler", handlers[1].Attribute("functionName")?.Value);
        Assert.AreEqual("false", handlers[1].Attribute("enabled")?.Value);
        Assert.AreEqual("true", handlers[1].Attribute("passExecutionContext")?.Value);
        Assert.AreEqual("\"updatedB\"", handlers[1].Attribute("parameters")?.Value);
        Assert.AreEqual("{10000000-0000-0000-0000-000000000002}", handlers[1].Attribute("handlerUniqueId")?.Value);

        // Sibling 2 (libC) completely untouched
        Assert.AreEqual("afterInit", handlers[2].Attribute("functionName")?.Value);
        Assert.AreEqual("false", handlers[2].Attribute("enabled")?.Value);
        Assert.AreEqual("false", handlers[2].Attribute("passExecutionContext")?.Value);
    }

    [TestMethod]
    public async Task L269_3_UpdateEventRejectsAmbiguousHandlerWhenLibraryOmittedWithZeroWrites()
    {
        using var probe = new FormToolProbe(formType: 2, formXml: FormXmlWithDuplicateOnLoadHandlers);
        var opsJson = """
            [
              {
                "action": "manage_event",
                "event_action": "update",
                "event_name": "onload",
                "function_name": "onLoadHandler",
                "enabled": false
              }
            ]
            """;

        var result = await probe.Tool.manage_form(
            server: null,
            action: "update",
            entity_name: Table,
            form_id: probe.FormId.ToString("D"),
            operations: opsJson);

        Assert.IsTrue(result.IsError == true, Text(result));
        var error = Text(result);
        StringAssert.Contains(error, "ambiguous");
        StringAssert.Contains(error, "new_libA.js");
        StringAssert.Contains(error, "new_libB.js");
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    public void L269_3_UpdateEventSupportsRenameLibrarySwitchAndOnChangeControlNameFilter()
    {
        using var fake = new FakeSdkClient();
        var runner = new FormXmlOperationsRunner(fake.Client);
        var ops = JsonSerializer.Deserialize<List<JsonElement>>("""
            [
              {
                "action": "update_event",
                "event_name": "onchange",
                "control_name": "telephone1",
                "library": "new_libA.js",
                "function_name": "onPhoneChange",
                "new_function_name": "onPhoneChangeV2",
                "new_library": "new_libD.js",
                "pass_execution_context": false,
                "parameters": "\"v2\""
              }
            ]
            """)!;

        var (modifiedXml, _, _) = runner.Run(FormXmlWithDuplicateOnLoadHandlers, Table, ops);
        var doc = XDocument.Parse(modifiedXml);

        var onChangeHandler = doc.Root!.Element("events")!
            .Elements("event").Single(e => e.Attribute("name")?.Value == "onchange")
            .Element("Handlers")!.Element("Handler")!;

        Assert.AreEqual("onPhoneChangeV2", onChangeHandler.Attribute("functionName")?.Value);
        Assert.AreEqual("new_libD.js", onChangeHandler.Attribute("libraryName")?.Value);
        Assert.AreEqual("true", onChangeHandler.Attribute("enabled")?.Value);
        Assert.AreEqual("false", onChangeHandler.Attribute("passExecutionContext")?.Value);
        Assert.AreEqual("\"v2\"", onChangeHandler.Attribute("parameters")?.Value);

        var libD = doc.Root.Element("formLibraries")!.Elements("Library")
            .SingleOrDefault(l => l.Attribute("name")?.Value == "new_libD.js");
        Assert.IsNotNull(libD, "new_library must be added to <formLibraries>.");
        var libDId = libD!.Attribute("libraryUniqueId")!.Value;
        Assert.IsTrue(onChangeHandler.Element("dependencies")!.Elements("dependency")
            .Any(d => d.Attribute("id")?.Value == libDId));
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task L269_3_UpdateEventDryRunPerformsZeroWrites(bool serverDryRun, bool explicitDryRun)
    {
        using var probe = new FormToolProbe(formType: 2, formXml: FormXmlWithDuplicateOnLoadHandlers, dryRun: serverDryRun);
        var opsJson = """
            [
              {
                "action": "manage_event",
                "manage_action": "update",
                "event_name": "onload",
                "library": "new_libB.js",
                "function_name": "onLoadHandler",
                "enabled": false
              }
            ]
            """;

        var result = await probe.Tool.manage_form(
            server: null,
            action: "update",
            entity_name: Table,
            form_id: probe.FormId.ToString("D"),
            operations: opsJson,
            dry_run: explicitDryRun ? true : null);

        Assert.IsTrue(result.IsError != true, Text(result));
        var data = Details(result);
        Assert.AreEqual("not_executed", data.GetProperty("status").GetString());
        Assert.HasCount(0, probe.Writes);
    }

    // ── Helpers & Probes ─────────────────────────────────────────────────────

    private static JsonElement Details(CallToolResult result)
    {
        var data = result.StructuredContent!.Value;
        return data.TryGetProperty("details", out var details) ? details : data;
    }

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private sealed class FormToolProbe : IDisposable
    {
        private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("devkit-form-step6a-");
        private readonly FakeSdkClient _fake = new();
        private readonly int _formType;
        private readonly string _formXml;

        public Guid FormId { get; } = Guid.NewGuid();
        public ConnectionBundle Connection { get; }
        public ManageFormTool Tool { get; }
        public string WorkspacePath => _workspace.FullName;
        public List<OrganizationRequest> Writes { get; } = [];

        public FormToolProbe(int formType, string formXml, bool dryRun = false)
        {
            _formType = formType;
            _formXml = formXml;
            Connection = new ConnectionBundle("default", _fake.Client, dryRun, null, _fake.Client, _fake.Client, null!, null!, null!);
            Tool = new ManageFormTool(_fake.Client, Connection.Options, Connection.Context);

            _fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression)
                    return new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }]);
                var qe = (QueryExpression)query;
                if (qe.EntityName == "systemform")
                    return new EntityCollection([BuildFormRecord()]);
                return new EntityCollection();
            };

            _fake.OnExecute = request =>
            {
                switch (request)
                {
                    case WhoAmIRequest:
                        return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                    case RetrieveAllEntitiesRequest:
                        return new RetrieveAllEntitiesResponse
                        {
                            Results = { ["EntityMetadata"] = new[] { TestMetadata.Entity(Table, "Account") } }
                        };
                    case RetrieveEntityRequest read:
                        return TestMetadata.PublishedTable(read);
                    case RetrieveUnpublishedRequest:
                        return new RetrieveUnpublishedResponse { Results = { ["Entity"] = BuildFormRecord() } };
                    case RetrieveUnpublishedMultipleRequest:
                        return new RetrieveUnpublishedMultipleResponse
                        {
                            Results = { ["EntityCollection"] = new EntityCollection([BuildFormRecord()]) }
                        };
                    case CreateRequest or UpdateRequest or DeleteRequest or ExecuteTransactionRequest or PublishXmlRequest:
                        Writes.Add(request);
                        return new OrganizationResponse();
                    default:
                        throw new AssertFailedException($"Unexpected SDK request {request.RequestName}.");
                }
            };
        }

        private Entity BuildFormRecord() => new("systemform", FormId)
        {
            RowVersion = "901",
            ["formid"] = FormId,
            ["name"] = $"Fixture Form {_formType}",
            ["objecttypecode"] = Table,
            ["type"] = new OptionSetValue(_formType),
            ["formactivationstate"] = new OptionSetValue(1),
            ["isdefault"] = false,
            ["ismanaged"] = false,
            ["canbedeleted"] = new BooleanManagedProperty(true),
            ["iscustomizable"] = new BooleanManagedProperty(true),
            ["componentstate"] = new OptionSetValue(0),
            ["version"] = 1,
            ["formxml"] = _formXml
        };

        public void Dispose()
        {
            _fake.Dispose();
            _workspace.Delete(recursive: true);
        }
    }

    private sealed class FormOrderMatrixProbe : IDisposable
    {
        private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("devkit-form-order-matrix-");
        private readonly FakeSdkClient _fake = new();
        private readonly int _formType;
        private Dictionary<Guid, Entity> _published;
        private readonly Dictionary<Guid, Entity> _drafts;

        public Guid First { get; } = Guid.NewGuid();
        public Guid Second { get; } = Guid.NewGuid();
        public ConnectionBundle Connection { get; }
        public string WorkspacePath => _workspace.FullName;
        public List<OrganizationRequest> Writes { get; } = [];

        public FormOrderMatrixProbe(int formType)
        {
            _formType = formType;
            Connection = new ConnectionBundle("default", _fake.Client, false, null, _fake.Client, _fake.Client, null!, null!, null!);
            _published = new()
            {
                [First] = NewOrderForm(First, 1, "811"),
                [Second] = NewOrderForm(Second, 2, "812")
            };
            _drafts = new()
            {
                [First] = NewOrderForm(First, 1, "811"),
                [Second] = NewOrderForm(Second, 2, "812")
            };

            _fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression)
                    return new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }]);
                return new EntityCollection(_published.Values.OrderBy(e => e.Id).ToArray());
            };

            _fake.OnExecute = request =>
            {
                switch (request)
                {
                    case WhoAmIRequest:
                        return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                    case RetrieveUnpublishedMultipleRequest:
                        return new RetrieveUnpublishedMultipleResponse
                        {
                            Results = { ["EntityCollection"] = new EntityCollection(_drafts.Values.OrderBy(e => e.Id).ToArray()) }
                        };
                    case ExecuteTransactionRequest tx:
                        Writes.Add(tx);
                        foreach (var upd in tx.Requests.Cast<UpdateRequest>())
                            _drafts[upd.Target.Id]["formxml"] = upd.Target["formxml"];
                        return new ExecuteTransactionResponse();
                    case RetrieveEntityRequest read:
                        return TestMetadata.PublishedTable(read);
                    case PublishXmlRequest pub:
                        Writes.Add(pub);
                        _published = new(_drafts);
                        return new PublishXmlResponse();
                    default:
                        throw new AssertFailedException($"Unexpected SDK request {request.RequestName}.");
                }
            };
        }

        private Entity NewOrderForm(Guid id, int order, string version) => new("systemform", id)
        {
            RowVersion = version,
            ["name"] = $"Form {order}",
            ["type"] = new OptionSetValue(_formType),
            ["formactivationstate"] = new OptionSetValue(1),
            ["iscustomizable"] = new BooleanManagedProperty(true),
            ["formxml"] = $$"""
                <form>
                  <tabs><tab name="tab_general" id="{D2B7AB0D-AD02-4B3E-9C61-C72D8D9F2A11}" showlabel="true" locklevel="0" expanded="true">
                    <columns><column width="100%"><sections /></column></columns>
                  </tab></tabs>
                  <DisplayConditions Order="{{order}}" />
                </form>
                """
        };

        public void Dispose()
        {
            _fake.Dispose();
            _workspace.Delete(recursive: true);
        }
    }
}
