using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Cli;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Command;

/// <summary>
/// FakeSdkClient coverage for manage_command hide/show and the flyout update
/// paths: command_id lookup (not found, OOB override delete, no-op, toggle),
/// label-based lookup (found/not found, entity/location/app validation),
/// classic-ribbon blocking via the devkit_ribbon solution export, override
/// creation from an OOB template, and font/icon clearing on update_split_button.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ManageCommandHideShowFakeSdkTests
{
    private FakeSdkClient _fake = null!;
    private List<Entity> _appActions = new();
    private List<Entity> _appModules = new();
    private EntityMetadata _accountMeta = null!;
    private List<Entity> _labelLookupRows = new();
    private List<Entity> _oobTemplateRows = new();
    private Dictionary<RibbonLocationFilters, byte[]> _entityRibbonZips = new();
    private Entity? _entityRecord;
    private byte[]? _ribbonSolutionZip;
    private readonly List<Entity> _updatedEntities = new();
    private readonly List<Guid> _deletedIds = new();
    private readonly List<Entity> _createdEntities = new();
    private int _previousWaitScalePercent;

    [TestInitialize]
    public void Setup()
    {
        // Skip the 5s publish propagation wait — the fake service has no delay.
        _previousWaitScalePercent = MetadataOperationWaitHelper.WaitScalePercent;
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        _fake = new FakeSdkClient();
        _accountMeta = TestMetadata.Entity("account", "Account", TestMetadata.String("name", "Name"));
        _appActions = new List<Entity>();
        _appModules = new List<Entity>
        {
            new Entity("appmodule", Guid.NewGuid()) { ["name"] = "Sales Hub", ["uniquename"] = "saleshub" }
        };
        _labelLookupRows = new List<Entity>();
        _oobTemplateRows = new List<Entity>();
        _entityRibbonZips = new Dictionary<RibbonLocationFilters, byte[]>();
        _entityRecord = new Entity("entity", Guid.NewGuid()) { ["logicalname"] = "account" };
        // Default export has no LocLabel matching the test label — classic-ribbon
        // detection returns false so hide/show proceeds. The blocked test swaps it.
        _ribbonSolutionZip = RibbonZip("Unrelated Label");
        _updatedEntities.Clear();
        _deletedIds.Clear();
        _createdEntities.Clear();

        _fake.OnExecute = ExecuteHandler;
        _fake.OnRetrieveMultiple = RetrieveMultipleHandler;
        _fake.OnRetrieve = (entityName, id, columnSet) =>
        {
            if (entityName == "appmodule")
                return _appModules.Find(a => a.Id == id) ?? new Entity("appmodule", id);
            return new Entity(entityName, id);
        };
        _fake.OnUpdate = entity =>
        {
            _updatedEntities.Add(entity);
            // Merge into the stored row so subsequent lookups observe the update.
            var stored = _appActions.Find(a => a.Id == entity.Id);
            if (stored != null)
                foreach (var a in entity.Attributes)
                    stored[a.Key] = a.Value;
        };
        _fake.OnDelete = (entityName, id) => _deletedIds.Add(id);
        _fake.OnCreate = entity =>
        {
            var id = Guid.NewGuid();
            entity.Id = id;
            _createdEntities.Add(entity);
            if (entity.LogicalName == "appaction")
                _appActions.Add(entity);
            return id;
        };
    }

    [TestCleanup]
    public void Dispose()
    {
        _fake.Dispose();
        MetadataOperationWaitHelper.WaitScalePercent = _previousWaitScalePercent;
    }

    private OrganizationResponse ExecuteHandler(OrganizationRequest request) => request switch
    {
        RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
        {
            Results = { ["EntityMetadata"] = new[] { _accountMeta } }
        },
        RetrieveEntityRequest => new RetrieveEntityResponse
        {
            Results = { ["EntityMetadata"] = _accountMeta }
        },
        RetrieveEntityRibbonRequest ribbonReq when _entityRibbonZips.TryGetValue(ribbonReq.RibbonLocationFilter, out var compressed) =>
            new RetrieveEntityRibbonResponse
            {
                Results = { ["CompressedEntityXml"] = compressed }
            },
        ExportSolutionRequest => new ExportSolutionResponse
        {
            Results = { ["ExportSolutionFile"] = _ribbonSolutionZip ?? Array.Empty<byte>() }
        },
        PublishXmlRequest => new OrganizationResponse(),
        _ => new OrganizationResponse()
    };

    private EntityCollection RetrieveMultipleHandler(QueryBase query)
    {
        if (query is FetchExpression fe)
        {
            var fetch = fe.Query;
            if (fetch.Contains("entity name='appaction'"))
            {
                if (fetch.Contains("attribute='appactionid'"))
                {
                    var idValue = fetch.Split(new[] { "value='" }, StringSplitOptions.None)[1]
                        .Split('\'')[0];
                    var match = _appActions.FirstOrDefault(a => a.Id == Guid.Parse(idValue));
                    return match != null ? new EntityCollection(new[] { match }) : new EntityCollection();
                }

                // Global OOB template queries (context=0)
                if (fetch.Contains("attribute='context' operator='eq' value='0'"))
                {
                    if (fetch.Contains("attribute='buttonlabeltext' operator='eq'"))
                    {
                        var labelVal = ExtractFetchConditionValue(fetch, "buttonlabeltext");
                        var matched = _oobTemplateRows
                            .Where(t => string.Equals(t.GetAttributeValue<string>("buttonlabeltext"), labelVal, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        if (matched.Count > 0)
                            return new EntityCollection(matched);
                        return new EntityCollection(_labelLookupRows);
                    }
                    return new EntityCollection(_oobTemplateRows);
                }

                // Scoped command lookup by name (FindCommandByNameScoped)
                if (fetch.Contains("attribute='contextvalue'") && fetch.Contains("attribute='name' operator='eq'"))
                {
                    var locVal = int.TryParse(ExtractFetchConditionValue(fetch, "location"), out var parsedLoc) ? parsedLoc : -1;
                    var requireNullApp = fetch.Contains("attribute='appmoduleid' operator='null'");
                    var appIdFilter = ExtractFetchConditionValue(fetch, "appmoduleid");
                    var scopedMatches = _appActions
                        .Concat(_labelLookupRows)
                        .GroupBy(e => e.Id)
                        .Select(g => g.First())
                        .Where(e =>
                            (locVal < 0 || e.GetAttributeValue<OptionSetValue>("location")?.Value == locVal)
                            && (!requireNullApp || e.GetAttributeValue<EntityReference>("appmoduleid") == null)
                            && (string.IsNullOrWhiteSpace(appIdFilter)
                                || string.Equals(e.GetAttributeValue<EntityReference>("appmoduleid")?.Id.ToString(), appIdFilter, StringComparison.OrdinalIgnoreCase))
                            && !string.IsNullOrWhiteSpace(e.GetAttributeValue<string>("contextvalue"))
                            && !string.IsNullOrWhiteSpace(e.GetAttributeValue<string>("name"))
                            && fetch.Contains($"value='{e.GetAttributeValue<string>("name")}'", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    return new EntityCollection(scopedMatches);
                }

                // OOB template lookup by name (FindOobTemplate)
                if (fetch.Contains("attribute='name' operator='eq'"))
                {
                    var nameVal = ExtractFetchConditionValue(fetch, "name");
                    var locVal = int.TryParse(ExtractFetchConditionValue(fetch, "location"), out var parsedLoc) ? parsedLoc : -1;
                    var namedMatches = _oobTemplateRows
                        .Where(t =>
                            (locVal < 0 || !t.Contains("location") || t.GetAttributeValue<OptionSetValue>("location")?.Value == locVal)
                            && (string.IsNullOrWhiteSpace(t.GetAttributeValue<string>("name"))
                                || string.Equals(t.GetAttributeValue<string>("name"), nameVal, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                    return new EntityCollection(namedMatches);
                }

                if (fetch.Contains("attribute='buttonlabeltext' operator='eq'"))
                    return new EntityCollection(_labelLookupRows);

                return new EntityCollection();
            }
            if (fetch.Contains("entity name='entity'"))
                return _entityRecord != null ? new EntityCollection(new[] { _entityRecord }) : new EntityCollection();
            return new EntityCollection();
        }

        if (query is QueryExpression qe)
        {
            return qe.EntityName switch
            {
                "appmodule" => new EntityCollection(_appModules),
                "appaction" => new EntityCollection(_appActions),
                _ => new EntityCollection()
            };
        }
        return new EntityCollection();
    }

    private ManageCommandTool NewTool(bool dryRun = false) =>
        new(_fake.Client, new McpDryRunOptions { DryRun = dryRun }, DryRunTestHelpers.NormalContext());

    private Entity NewCommand(bool hidden = false, int origin = 0, string? name = null, int type = 0)
    {
        var id = Guid.NewGuid();
        var e = new Entity("appaction", id)
        {
            ["name"] = name ?? "dev_cmd",
            ["buttonlabeltext"] = "My Button",
            ["contextvalue"] = "account",
            ["location"] = new OptionSetValue(0),
            ["type"] = new OptionSetValue(type),
            ["origin"] = new OptionSetValue(origin),
            ["statecode"] = new OptionSetValue(0),
            ["hidden"] = hidden,
            ["isdisabled"] = false,
            ["sequence"] = 10m
        };
        _appActions.Add(e);
        return e;
    }

    private static string ExtractFetchConditionValue(string fetchXml, string attributeName)
    {
        var marker = $"attribute='{attributeName}' operator='eq' value='";
        var idx = fetchXml.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return "";
        var start = idx + marker.Length;
        var end = fetchXml.IndexOf('\'', start);
        return end > start ? fetchXml.Substring(start, end - start) : "";
    }

    private static byte[] BuildRibbonXmlZip(string ribbonXml)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("RibbonXml.xml");
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(ribbonXml);
        }
        return ms.ToArray();
    }

    private static byte[] RibbonZip(string label) => BuildZip($"""
<RibbonDefinitions>
  <Entity>
    <Name>account</Name>
    <RibbonDiffXml>
      <LocLabels>
        <LocLabel Id="lbl.1"><Titles><Title description="{label}" languagecode="1033" /></Titles></LocLabel>
      </LocLabels>
    </RibbonDiffXml>
  </Entity>
</RibbonDefinitions>
""");

    private static byte[] BuildZip(string customizationsXml)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("customizations.xml");
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(customizationsXml);
        }
        return ms.ToArray();
    }

    // ── command_id path ──

    [TestMethod]
    public void Show_CommandIdNotFound_ReturnsError()
    {
        var result = NewTool().manage_command(action: "show", command_id: Guid.NewGuid().ToString());

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "not found");
        StringAssert.Contains(result.GetText(), "manage_commanding(resource='command', action='list')");
    }

    [TestMethod]
    public void Show_OobOverrideCommand_DeletesOverrideAndPublishes()
    {
        var oob = NewCommand(hidden: true, origin: 2, name: "Mscrm.Form.{!EntityLogicalName}.Activate");

        var result = NewTool().manage_command(action: "show", command_id: oob.Id.ToString());

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "OOB command override");
        StringAssert.Contains(result.GetText(), "deleted");
        CollectionAssert.Contains(_deletedIds, oob.Id);
    }

    [TestMethod]
    public void Hide_AlreadyHidden_IsNoOp()
    {
        var cmd = NewCommand(hidden: true);

        var result = NewTool().manage_command(action: "hide", command_id: cmd.Id.ToString());

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "already hidden");
        Assert.AreEqual(0, _updatedEntities.Count);
    }

    [TestMethod]
    public void Show_AlreadyVisible_IsNoOp()
    {
        var cmd = NewCommand(hidden: false);

        var result = NewTool().manage_command(action: "show", command_id: cmd.Id.ToString());

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "already visible");
        Assert.AreEqual(0, _updatedEntities.Count);
    }

    [TestMethod]
    public void Hide_ThenShow_TogglesHiddenFlag()
    {
        var cmd = NewCommand(hidden: false);
        var tool = NewTool();

        var hide = tool.manage_command(action: "hide", command_id: cmd.Id.ToString());
        Assert.IsFalse(hide.IsError == true, hide.GetText());
        StringAssert.Contains(hide.GetText(), "is now hidden");
        Assert.AreEqual(1, _updatedEntities.Count);
        Assert.AreEqual(true, _updatedEntities[0].GetAttributeValue<bool>("hidden"));

        var show = tool.manage_command(action: "show", command_id: cmd.Id.ToString());
        Assert.IsFalse(show.IsError == true, show.GetText());
        StringAssert.Contains(show.GetText(), "is now visible");
        Assert.AreEqual(false, _updatedEntities[1].GetAttributeValue<bool>("hidden"));
    }

    // ── label path validation ──

    [TestMethod]
    public void Show_LabelWithoutEntity_ReturnsError()
    {
        var result = NewTool().manage_command(action: "show", label: "My Button");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "entity_name is required");
    }

    [TestMethod]
    public void Show_LabelWithoutLocation_ReturnsError()
    {
        var result = NewTool().manage_command(action: "show", label: "My Button", entity_name: "Account");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "location is required");
    }

    [TestMethod]
    public void Hide_LabelWithoutApp_ReturnsError()
    {
        var result = NewTool().manage_command(action: "hide", label: "My Button",
            entity_name: "Account", location: "form");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "app_id or app_name is required");
    }

    [TestMethod]
    public void Show_LabelWithInvalidLocation_ReturnsError()
    {
        var result = NewTool().manage_command(action: "show", label: "My Button",
            entity_name: "Account", location: "ribbon_bar");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "Invalid location 'ribbon_bar'");
    }

    [TestMethod]
    public void Show_LabelWithUnknownEntity_ReturnsResolutionError()
    {
        var emptyEntitiesMeta = new List<EntityMetadata>();
        _fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = emptyEntitiesMeta.ToArray() }
            },
            _ => new OrganizationResponse()
        };

        var result = NewTool().manage_command(action: "show", label: "My Button",
            entity_name: "Nope", location: "form");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "entity_name 'Nope'");
    }

    // ── label path success flows ──

    [TestMethod]
    public void Show_NoOverrideRecord_OobVisibleByDefault()
    {
        _labelLookupRows.Clear();

        var result = NewTool().manage_command(action: "show", label: "My Button",
            entity_name: "Account", location: "form");

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "no appaction override record");
        StringAssert.Contains(result.GetText(), "visible by default");
    }

    [TestMethod]
    public void Hide_LabelFound_ClassicRibbonButton_Blocked()
    {
        _labelLookupRows.Clear();
        _ribbonSolutionZip = RibbonZip("My Button");

        var result = NewTool().manage_command(action: "hide", label: "My Button",
            entity_name: "Account", location: "form", app_id: _appModules[0].Id.ToString());

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "classic ribbon button");
        StringAssert.Contains(result.GetText(), "manage_commanding(resource='ribbon')");
    }

    [TestMethod]
    public void Hide_LabelFound_TogglesHidden()
    {
        var found = NewCommand(hidden: false);
        _labelLookupRows = new List<Entity> { found };

        var result = NewTool().manage_command(action: "hide", label: "My Button",
            entity_name: "Account", location: "form", app_id: _appModules[0].Id.ToString());

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "is now hidden");
        Assert.AreEqual(1, _updatedEntities.Count);
        Assert.AreEqual(found.Id, _updatedEntities[0].Id);
    }

    [TestMethod]
    public void Hide_LabelNotFound_CreatesAppActionOverrideWithOobTemplate()
    {
        _labelLookupRows.Clear();
        var template = new Entity("appaction", Guid.NewGuid())
        {
            ["name"] = "Mscrm.Form.{!EntityLogicalName}.Activate",
            ["buttonlabeltext"] = "Activate",
            ["context"] = new OptionSetValue(0),
            ["location"] = new OptionSetValue(0),
            ["sequence"] = 42m,
            ["fonticon"] = "Accept",
            ["onclickeventtype"] = new OptionSetValue(2),
            ["onclickeventjavascriptfunctionname"] = "XrmCore.Commands.Activate.activatePrimaryRecord",
            ["visibilitytype"] = new OptionSetValue(0)
        };
        _oobTemplateRows = new List<Entity> { template };

        var result = NewTool().manage_command(action: "hide", label: "Activate",
            entity_name: "Account", location: "form", app_id: _appModules[0].Id.ToString());

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "Created appaction override");
        StringAssert.Contains(result.GetText(), "is now hidden");
        var created = _createdEntities.Single(e => e.LogicalName == "appaction");
        Assert.AreEqual("Mscrm.Form.{!EntityLogicalName}.Activate", created.GetAttributeValue<string>("name"));
        Assert.AreEqual(42m, created.GetAttributeValue<decimal>("sequence"));
        Assert.AreEqual("Accept", created.GetAttributeValue<string>("fonticon"));
        Assert.AreEqual(2, created.GetAttributeValue<OptionSetValue>("onclickeventtype").Value);
        Assert.AreEqual(true, created.GetAttributeValue<bool>("hidden"));
    }

    [TestMethod]
    public void Hide_LabelNotFound_NoMatchingCommand_ReturnsErrorWithoutCreatingStub()
    {
        _labelLookupRows.Clear();
        _oobTemplateRows.Clear();

        var result = NewTool().manage_command(action: "hide", label: "NonExistentButton",
            entity_name: "Account", location: "form", app_name: "Sales Hub");

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "Command 'NonExistentButton' not found");
        Assert.AreEqual(0, _createdEntities.Count, "Must not synthesize an orphan appaction stub.");
        Assert.AreEqual(0, _updatedEntities.Count);
    }

    [TestMethod]
    public void Hide_SubGrid_New_ResolvesToAddNewStandard_ViaRibbonResourceToken()
    {
        _labelLookupRows.Clear();
        _entityRibbonZips[RibbonLocationFilters.SubGrid] = BuildRibbonXmlZip("""
<RibbonDefinitions>
  <Group Id="Mscrm.SubGrid.account.MainTab.Actions">
    <Controls>
      <Button Id="Mscrm.SubGrid.account.AddNewStandard" Sequence="10" LabelText="$Resources(EntityDisplayName):Ribbon.SubGrid.AddNew" SolutionUniqueName="System" />
      <Button Id="Mscrm.SubGrid.account.AddExistingStandard" Sequence="20" LabelText="$Resources(EntityDisplayName):Ribbon.SubGrid.AddExisting" SolutionUniqueName="System" />
    </Controls>
  </Group>
</RibbonDefinitions>
""");
        var addNewTemplate = new Entity("appaction", Guid.NewGuid())
        {
            ["name"] = "Mscrm.SubGrid.{!EntityLogicalName}.AddNewStandard",
            ["buttonlabeltext"] = "$Resources(EntityDisplayName):Ribbon.SubGrid.AddNew",
            ["context"] = new OptionSetValue(0),
            ["location"] = new OptionSetValue(2),
            ["sequence"] = 10m,
            ["fonticon"] = "$clientsvg:Add",
            ["onclickeventtype"] = new OptionSetValue(2),
            ["onclickeventjavascriptfunctionname"] = "XrmCore.Commands.Open.addNewFromSubGridStandard",
            ["visibilitytype"] = new OptionSetValue(2)
        };
        _oobTemplateRows = new List<Entity> { addNewTemplate };

        var result = NewTool().manage_command(
            action: "hide",
            label: "New",
            entity_name: "Account",
            location: "sub_grid",
            app_name: "Sales Hub");

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "Created appaction override");
        var created = _createdEntities.Single(e => e.LogicalName == "appaction");
        Assert.AreEqual("Mscrm.SubGrid.{!EntityLogicalName}.AddNewStandard", created.GetAttributeValue<string>("name"));
        Assert.AreEqual(2, created.GetAttributeValue<OptionSetValue>("onclickeventtype").Value);
        Assert.AreEqual("XrmCore.Commands.Open.addNewFromSubGridStandard", created.GetAttributeValue<string>("onclickeventjavascriptfunctionname"));
        Assert.AreEqual(10m, created.GetAttributeValue<decimal>("sequence"));
        Assert.AreEqual(true, created.GetAttributeValue<bool>("hidden"));
    }

    [TestMethod]
    public void Hide_SubGrid_And_AssociatedGrid_New_ResolvesToAddNewStandard_ViaGlobalTemplateFallback()
    {
        _labelLookupRows.Clear();
        var addNewTemplate = new Entity("appaction", Guid.NewGuid())
        {
            ["name"] = "Mscrm.SubGrid.{!EntityLogicalName}.AddNewStandard",
            ["buttonlabeltext"] = "$Resources(EntityDisplayName):Ribbon.SubGrid.AddNew",
            ["context"] = new OptionSetValue(0),
            ["sequence"] = 10m,
            ["onclickeventtype"] = new OptionSetValue(2),
            ["onclickeventjavascriptfunctionname"] = "XrmCore.Commands.Open.addNewFromSubGridStandard",
            ["visibilitytype"] = new OptionSetValue(2)
        };
        _oobTemplateRows = new List<Entity> { addNewTemplate };

        var subGridRes = NewTool().manage_command(
            action: "hide",
            label: "Add New",
            entity_name: "Account",
            location: "sub_grid",
            app_name: "Sales Hub");
        Assert.IsFalse(subGridRes.IsError == true, subGridRes.GetText());
        Assert.AreEqual("Mscrm.SubGrid.{!EntityLogicalName}.AddNewStandard",
            _createdEntities.Last().GetAttributeValue<string>("name"));

        var assocGridRes = NewTool().manage_command(
            action: "hide",
            label: "New",
            entity_name: "Account",
            location: "associated_grid",
            app_name: "Sales Hub");
        Assert.IsFalse(assocGridRes.IsError == true, assocGridRes.GetText());
        Assert.AreEqual("Mscrm.SubGrid.{!EntityLogicalName}.AddNewStandard",
            _createdEntities.Last().GetAttributeValue<string>("name"));
        Assert.AreEqual(3, _createdEntities.Last().GetAttributeValue<OptionSetValue>("location").Value);
    }

    [TestMethod]
    public void Hide_SubGrid_NonExistentButton_ReturnsErrorWithSuggestionsAndZeroWrites()
    {
        _labelLookupRows.Clear();
        _entityRibbonZips[RibbonLocationFilters.SubGrid] = BuildRibbonXmlZip("""
<RibbonDefinitions>
  <Group Id="Mscrm.SubGrid.account.MainTab.Actions">
    <Controls>
      <Button Id="Mscrm.SubGrid.account.AddNewStandard" Sequence="10" LabelText="$Resources(EntityDisplayName):Ribbon.SubGrid.AddNew" SolutionUniqueName="System" />
      <Button Id="Mscrm.SubGrid.account.AddExistingStandard" Sequence="20" LabelText="$Resources(EntityDisplayName):Ribbon.SubGrid.AddExisting" SolutionUniqueName="System" />
    </Controls>
  </Group>
</RibbonDefinitions>
""");

        var result = NewTool().manage_command(
            action: "hide",
            label: "NonExistentButton",
            entity_name: "Account",
            location: "sub_grid",
            app_name: "Sales Hub");

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "Command 'NonExistentButton' not found in 'SubGrid' for 'account'");
        StringAssert.Contains(result.GetText(), "Mscrm.SubGrid.account.AddNewStandard");
        Assert.AreEqual(0, _createdEntities.Count, "No stub record should be created.");
        Assert.AreEqual(0, _updatedEntities.Count);
    }

    [TestMethod]
    public void Hide_MainGrid_And_Form_New_ResolvesToNewRecord_Idempotently()
    {
        _labelLookupRows.Clear();
        var mainGridTpl = new Entity("appaction", Guid.NewGuid())
        {
            ["name"] = "Mscrm.HomepageGrid.{!EntityLogicalName}.NewRecord",
            ["buttonlabeltext"] = "New",
            ["context"] = new OptionSetValue(0),
            ["location"] = new OptionSetValue(1),
            ["sequence"] = 10m,
            ["onclickeventtype"] = new OptionSetValue(2),
            ["onclickeventjavascriptfunctionname"] = "XrmCore.Commands.Open.openNewRecord"
        };
        var formTpl = new Entity("appaction", Guid.NewGuid())
        {
            ["name"] = "Mscrm.Form.{!EntityLogicalName}.NewRecord",
            ["buttonlabeltext"] = "New",
            ["context"] = new OptionSetValue(0),
            ["location"] = new OptionSetValue(0),
            ["sequence"] = 10m,
            ["onclickeventtype"] = new OptionSetValue(2),
            ["onclickeventjavascriptfunctionname"] = "XrmCore.Commands.Open.openNewRecord"
        };
        _oobTemplateRows = new List<Entity> { mainGridTpl, formTpl };
        var tool = NewTool();

        // MainGrid: first hide creates override, second hide is idempotent no-op
        var mainFirst = tool.manage_command(action: "hide", label: "New", entity_name: "Account", location: "main_grid", app_name: "Sales Hub");
        Assert.IsFalse(mainFirst.IsError == true, mainFirst.GetText());
        Assert.AreEqual(1, _createdEntities.Count);
        Assert.AreEqual("Mscrm.HomepageGrid.{!EntityLogicalName}.NewRecord", _createdEntities[0].GetAttributeValue<string>("name"));

        var mainSecond = tool.manage_command(action: "hide", label: "New", entity_name: "Account", location: "main_grid", app_name: "Sales Hub");
        Assert.IsFalse(mainSecond.IsError == true, mainSecond.GetText());
        StringAssert.Contains(mainSecond.GetText(), "already hidden");
        Assert.AreEqual(1, _createdEntities.Count);

        // Form: first hide creates override, second hide is idempotent no-op
        var formFirst = tool.manage_command(action: "hide", label: "New", entity_name: "Account", location: "form", app_name: "Sales Hub");
        Assert.IsFalse(formFirst.IsError == true, formFirst.GetText());
        Assert.AreEqual(2, _createdEntities.Count);
        Assert.AreEqual("Mscrm.Form.{!EntityLogicalName}.NewRecord", _createdEntities[1].GetAttributeValue<string>("name"));

        var formSecond = tool.manage_command(action: "hide", label: "New", entity_name: "Account", location: "form", app_name: "Sales Hub");
        Assert.IsFalse(formSecond.IsError == true, formSecond.GetText());
        StringAssert.Contains(formSecond.GetText(), "already hidden");
        Assert.AreEqual(2, _createdEntities.Count);
    }

    // ── flyout / split update paths ──

    [TestMethod]
    public void UpdateSplitButton_ClearsFontIconAndIconWebResource()
    {
        var split = NewCommand(type: 2, name: "dev_split");

        var result = NewTool().manage_command(action: "update_split_button", command_id: split.Id.ToString(),
            font_icon: "none", icon_webresource: "none", tooltip_title: "Split T", tooltip_description: "Split D");

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "fontIcon=cleared");
        StringAssert.Contains(result.GetText(), "iconWebResource=cleared");
        var updated = _updatedEntities.Single(e => e.Id == split.Id);
        Assert.AreEqual("Split T", updated.GetAttributeValue<string>("buttontooltiptitle"));
    }

    [TestMethod]
    public void AddFlyoutItem_InvalidOnclickType_ReturnsError()
    {
        var flyout = NewCommand(type: 1, name: "dev_flyout");
        flyout["appmoduleid"] = new EntityReference("appmodule", _appModules[0].Id);

        var result = NewTool().manage_command(action: "add_flyout_item", flyout_command_id: flyout.Id.ToString(),
            label: "Item", onclick_type: "macro");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "Invalid onclick_type 'macro'");
    }

    [TestMethod]
    public void HideShow_TableAndGlobalScopes_ValidateAndToggle()
    {
        var tool = NewTool();

        // Invalid scope
        var badScope = tool.manage_command(action: "hide", label: "GlobalBtn", location: "global_header", scope: "bad");
        Assert.IsTrue(badScope.IsError == true);
        StringAssert.Contains(badScope.GetText(), "Invalid scope 'bad'");

        // Global scope validations
        Assert.IsTrue(tool.manage_command(action: "hide", location: "global_header", scope: "global").IsError == true);
        Assert.IsTrue(tool.manage_command(action: "hide", label: "G", entity_name: "account", location: "global_header", scope: "global").IsError == true);
        Assert.IsTrue(tool.manage_command(action: "hide", label: "G", scope: "global").IsError == true);
        Assert.IsTrue(tool.manage_command(action: "hide", label: "G", location: "bad_loc", scope: "global").IsError == true);

        // Global not found
        _labelLookupRows.Clear();
        var notFoundGlobal = tool.manage_command(action: "hide", label: "G", location: "global_header", scope: "global");
        Assert.IsTrue(notFoundGlobal.IsError == true);
        StringAssert.Contains(notFoundGlobal.GetText(), "Global command 'G' not found");

        // Global found and toggled
        var globalCmd = new Entity("appaction", Guid.NewGuid())
        {
            ["name"] = "devkit.all.G.GlobalHeader.Button",
            ["hidden"] = false,
            ["context"] = new OptionSetValue(0)
        };
        _appActions.Add(globalCmd);
        _labelLookupRows = new List<Entity> { globalCmd };

        var hideGlobal = tool.manage_command(action: "hide", label: "G", location: "global_header", scope: "global");
        Assert.IsFalse(hideGlobal.IsError == true, hideGlobal.GetText());
        StringAssert.Contains(hideGlobal.GetText(), "Global command bar published.");

        // Global already hidden no-op
        var hideGlobalNoop = tool.manage_command(action: "hide", label: "G", location: "global_header", scope: "global");
        Assert.IsFalse(hideGlobalNoop.IsError == true, hideGlobalNoop.GetText());
        StringAssert.Contains(hideGlobalNoop.GetText(), "already hidden");

        // Table scope validations
        Assert.IsTrue(tool.manage_command(action: "hide", entity_name: "Account", location: "form", scope: "table").IsError == true);
        Assert.IsTrue(tool.manage_command(action: "hide", label: "T", entity_name: "Account", location: "form", app_name: "Sales Hub", scope: "table").IsError == true);
        Assert.IsTrue(tool.manage_command(action: "hide", label: "T", location: "form", scope: "table").IsError == true);
        Assert.IsTrue(tool.manage_command(action: "hide", label: "T", entity_name: "Account", scope: "table").IsError == true);
        Assert.IsTrue(tool.manage_command(action: "hide", label: "T", entity_name: "Account", location: "bad_loc", scope: "table").IsError == true);

        // Table not found -> creates table-scoped OOB override record (no appmoduleid)
        _labelLookupRows.Clear();
        _createdEntities.Clear();
        _oobTemplateRows = new List<Entity>
        {
            new Entity("appaction", Guid.NewGuid())
            {
                ["name"] = "Mscrm.Form.{!EntityLogicalName}.Activate",
                ["buttonlabeltext"] = "Activate",
                ["context"] = new OptionSetValue(0),
                ["location"] = new OptionSetValue(0),
                ["sequence"] = 50m,
                ["onclickeventtype"] = new OptionSetValue(2)
            }
        };
        var createdTableOverride = tool.manage_command(action: "hide", label: "Activate", entity_name: "Account", location: "form", scope: "table");
        Assert.IsFalse(createdTableOverride.IsError == true, createdTableOverride.GetText());
        StringAssert.Contains(createdTableOverride.GetText(), "Created appaction override");
        var tableOverrideEntity = _createdEntities.Single(e => e.LogicalName == "appaction");
        Assert.AreEqual("Mscrm.Form.{!EntityLogicalName}.Activate", tableOverrideEntity.GetAttributeValue<string>("name"));
        Assert.AreEqual(1, tableOverrideEntity.GetAttributeValue<OptionSetValue>("context").Value);
        Assert.AreEqual("account", tableOverrideEntity.GetAttributeValue<string>("contextvalue"));
        Assert.IsNull(tableOverrideEntity.GetAttributeValue<EntityReference>("appmoduleid"));
        Assert.AreEqual(true, tableOverrideEntity.GetAttributeValue<bool>("hidden"));

        // Table show when OOB override exists -> deletes override
        tableOverrideEntity.Id = Guid.NewGuid();
        _labelLookupRows = new List<Entity> { tableOverrideEntity };
        var showTableOverride = tool.manage_command(action: "show", label: "Activate", entity_name: "Account", location: "form", scope: "table");
        Assert.IsFalse(showTableOverride.IsError == true, showTableOverride.GetText());
        StringAssert.Contains(showTableOverride.GetText(), "OOB command override");
        StringAssert.Contains(showTableOverride.GetText(), "deleted");
        CollectionAssert.Contains(_deletedIds, tableOverrideEntity.Id);

        // Table found and toggled
        var tableCmd = NewCommand(hidden: false, name: "devkit.account.T.Form.Button");
        _labelLookupRows = new List<Entity> { tableCmd };
        var hideTable = tool.manage_command(action: "hide", label: "T", entity_name: "Account", location: "form", scope: "table");
        Assert.IsFalse(hideTable.IsError == true, hideTable.GetText());
        StringAssert.Contains(hideTable.GetText(), "Entity published.");

        // Table already hidden no-op
        var hideTableNoop = tool.manage_command(action: "hide", label: "T", entity_name: "Account", location: "form", scope: "table");
        Assert.IsFalse(hideTableNoop.IsError == true, hideTableNoop.GetText());
        StringAssert.Contains(hideTableNoop.GetText(), "already hidden");
    }

    [TestMethod]
    public void HideShow_GlobalCommandIdWithTableOrAppScope_CreatesOverrideWithoutMutatingGlobalRow()
    {
        var tool = NewTool();
        var globalOob = new Entity("appaction", Guid.NewGuid())
        {
            ["name"] = "Mscrm.Form.{!EntityLogicalName}.Activate",
            ["buttonlabeltext"] = "Activate",
            ["context"] = new OptionSetValue(0),
            ["location"] = new OptionSetValue(0),
            ["origin"] = new OptionSetValue(1),
            ["hidden"] = false,
            ["sequence"] = 50m,
            ["fonticon"] = "Activate"
        };
        _appActions.Add(globalOob);
        _labelLookupRows.Clear();

        // Calling hide with global OOB command_id without entity_name or scope='global' is blocked
        var directGlobalHide = tool.manage_command(action: "hide", command_id: globalOob.Id.ToString());
        Assert.IsTrue(directGlobalHide.IsError == true);
        StringAssert.Contains(directGlobalHide.GetText(), "global OOB command (context=All)");
        Assert.AreEqual(0, _updatedEntities.Count);

        // Calling hide with global OOB command_id + entity_name + scope='table' creates table override
        var tableOverrideRes = tool.manage_command(
            action: "hide",
            command_id: globalOob.Id.ToString(),
            entity_name: "Account",
            scope: "table");
        Assert.IsFalse(tableOverrideRes.IsError == true, tableOverrideRes.GetText());
        StringAssert.Contains(tableOverrideRes.GetText(), "Created appaction override");
        Assert.AreEqual(0, _updatedEntities.Count, "Global OOB row must not be mutated.");
        var createdTable = _createdEntities.Single(e => e.LogicalName == "appaction");
        Assert.AreEqual("Mscrm.Form.{!EntityLogicalName}.Activate", createdTable.GetAttributeValue<string>("name"));
        Assert.AreEqual(1, createdTable.GetAttributeValue<OptionSetValue>("context").Value);
        Assert.AreEqual("account", createdTable.GetAttributeValue<string>("contextvalue"));
        Assert.IsNull(createdTable.GetAttributeValue<EntityReference>("appmoduleid"));
        Assert.AreEqual(50m, createdTable.GetAttributeValue<decimal>("sequence"));

        // Calling hide with global OOB command_id + entity_name + app_name creates app override
        _createdEntities.Clear();
        var appOverrideRes = tool.manage_command(
            action: "hide",
            command_id: globalOob.Id.ToString(),
            entity_name: "Account",
            app_name: "Sales Hub");
        Assert.IsFalse(appOverrideRes.IsError == true, appOverrideRes.GetText());
        StringAssert.Contains(appOverrideRes.GetText(), "Created appaction override");
        var createdApp = _createdEntities.Single(e => e.LogicalName == "appaction");
        Assert.AreEqual(_appModules[0].Id, createdApp.GetAttributeValue<EntityReference>("appmoduleid").Id);
    }

    [TestMethod]
    public void Hide_WhenDevKitRibbonSolutionDoesNotExist_DoesNotThrowAndCreatesOverride()
    {
        _labelLookupRows.Clear();
        _oobTemplateRows = new List<Entity>
        {
            new Entity("appaction", Guid.NewGuid())
            {
                ["name"] = "Mscrm.Form.{!EntityLogicalName}.Activate",
                ["buttonlabeltext"] = "Activate",
                ["context"] = new OptionSetValue(0),
                ["location"] = new OptionSetValue(0),
                ["sequence"] = 50m,
                ["onclickeventtype"] = new OptionSetValue(2)
            }
        };
        _fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = new[] { _accountMeta } }
            },
            RetrieveEntityRequest => new RetrieveEntityResponse
            {
                Results = { ["EntityMetadata"] = _accountMeta }
            },
            ExportSolutionRequest => throw new InvalidOperationException("The given solution unique name (devkit_ribbon) is not valid (0x80040217)"),
            PublishXmlRequest => new OrganizationResponse(),
            _ => new OrganizationResponse()
        };

        var result = NewTool().manage_command(
            action: "hide",
            label: "Activate",
            entity_name: "Account",
            location: "form",
            scope: "table");

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "Created appaction override");
        Assert.AreEqual(1, _createdEntities.Count);
    }
}
