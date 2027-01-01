#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Tasks;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Lib;
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.Models;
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
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageReport;

[TestClass]
public sealed class ReportDatasetAndTemplateTests
{
    private const string RdlNs = "http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition";
    private const string RdNs = "http://schemas.microsoft.com/SQLServer/reporting/reportdesigner";
    private const string TemplateHardcodedReportId = "aae7048b-4018-4f9f-b6fa-df60c344eccc";

    private string _root = "";

    [TestInitialize]
    public void Init()
    {
        _root = Path.Combine(Path.GetTempPath(), "devkit-rpt-fix-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    // ── 1. MCP Schema & list_datasets / delete_dataset / undo / dry_run ──

    [TestMethod]
    public void ManageAssets_Schema_ExposesDatasetActionsAndForce()
    {
        var tool = new Tool
        {
            Name = "manage_assets",
            InputSchema = JsonSerializer.SerializeToElement(new
            {
                type = "object",
                properties = new
                {
                    resource = new { type = "string" },
                    action = new { type = "string" },
                    payload = new { type = "object" }
                }
            })
        };
        McpInputSchemaEnricher.Enrich(tool);
        var root = JsonNode.Parse(tool.InputSchema.GetRawText())!.AsObject();
        var actions = root["properties"]!["action"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        CollectionAssert.Contains(actions, "delete_dataset");
        CollectionAssert.Contains(actions, "list_datasets");
        CollectionAssert.Contains(actions, "validate_dataset");

        var payloadProps = root["properties"]!["payload"]!["properties"]!.AsObject();
        Assert.IsTrue(payloadProps.ContainsKey("force"));
        Assert.AreEqual(false, payloadProps["force"]!["default"]!.GetValue<bool>());
    }

    [TestMethod]
    public async Task DeleteDataset_BlocksReferencedWithoutForce_AndDeletesWithForceAndUndo()
    {
        var rdlPath = Path.Combine(_root, "RefReport.rdl");
        var originalRdl = await CreateTemplateRdlWithReferenceAsync("Account");
        await File.WriteAllTextAsync(rdlPath, originalRdl, new UTF8Encoding(false));

        using var fake = new FakeSdkClient();
        var tool = NewTool(fake, envFolder: "mcp-dev");

        // Blocked without force
        var blocked = await tool.manage_report(null!, "delete_dataset", file_path: rdlPath, dataset_name: "Account", force: false);
        Assert.IsTrue(blocked.IsError == true, Text(blocked));
        StringAssert.Contains(Text(blocked), "still referenced");

        // Dry run does not modify file
        var dryTool = NewTool(fake, envFolder: "mcp-dev", dryRun: true);
        var dryRes = await dryTool.manage_report(null!, "delete_dataset", file_path: rdlPath, dataset_name: "Account", force: true);
        Assert.IsFalse(dryRes.IsError == true, Text(dryRes));
        Assert.AreEqual("not_executed", Data(dryRes).GetProperty("status").GetString());
        Assert.IsTrue((await File.ReadAllTextAsync(rdlPath)).Contains("Name=\"Account\""));

        // Force delete removes dataset, cleans CRM_FilteredAccount, keeps CRM_URL/CRM_UILanguageId, and saves backup in .devkit/mcp-dev/report
        var deleted = await tool.manage_report(null!, "delete_dataset", file_path: rdlPath, dataset_name: "Account", force: true);
        Assert.IsFalse(deleted.IsError == true, Text(deleted));
        var data = Data(deleted);
        Assert.AreEqual("deleted_local", data.GetProperty("status").GetString());
        var backupPath = data.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backupPath));
        StringAssert.Contains(backupPath, Path.Combine(_root, ".devkit", "mcp-dev", "report"));

        var updatedBytes = await File.ReadAllBytesAsync(rdlPath);
        var updatedText = Encoding.UTF8.GetString(updatedBytes);
        Assert.IsTrue(updatedText.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", StringComparison.Ordinal));
        Assert.IsFalse(updatedText.Contains("Name=\"Account\""));
        Assert.IsFalse(updatedText.Contains("CRM_FilteredAccount"));
        Assert.IsFalse(updatedText.Contains("ReportFilter"));
        Assert.IsFalse(updatedText.Contains("<CustomProperties"));
        Assert.IsTrue(updatedText.Contains("CRM_URL"));
        Assert.IsTrue(updatedText.Contains("CRM_UILanguageId"));

        // Undo restores original file
        var undo = await tool.manage_report(null!, "undo", backup_path: backupPath);
        Assert.IsFalse(undo.IsError == true, Text(undo));
        Assert.AreEqual(originalRdl, await File.ReadAllTextAsync(rdlPath));
    }

    [TestMethod]
    public async Task ListDatasets_ReturnsDatasetsWithoutDataverseCalls()
    {
        var rdlPath = Path.Combine(_root, "ListTest.rdl");
        var template = await DynamicsCrm.DevKit.Shared.Helper.ReadEmbeddedResourceAsync("DynamicsCrm.DevKit.Cli.Resources.ReportTemplate.rdl");
        await File.WriteAllTextAsync(rdlPath, template, new UTF8Encoding(false));

        using var fake = new FakeSdkClient
        {
            OnExecute = req => throw new InvalidOperationException($"Unexpected Dataverse Execute: {req.RequestName}"),
            OnRetrieveMultiple = _ => throw new InvalidOperationException("Unexpected Dataverse RetrieveMultiple")
        };
        var tool = NewTool(fake);
        var res = await tool.manage_report(null!, "list_datasets", file_path: rdlPath);
        Assert.IsFalse(res.IsError == true, Text(res));
        var data = Data(res);
        Assert.AreEqual(1, data.GetProperty("totalCount").GetInt32());
        var first = data.GetProperty("datasets")[0];
        Assert.AreEqual("Account", first.GetProperty("name").GetString());
        Assert.AreEqual("account", first.GetProperty("rootEntityName").GetString());
    }

    [TestMethod]
    public async Task ValidateDataset_RevalidatesExistingDatasetCommandText()
    {
        var rdlPath = Path.Combine(_root, "ValidateTest.rdl");
        var template = await DynamicsCrm.DevKit.Shared.Helper.ReadEmbeddedResourceAsync("DynamicsCrm.DevKit.Cli.Resources.ReportTemplate.rdl");
        await File.WriteAllTextAsync(rdlPath, template, new UTF8Encoding(false));

        using var fake = CreateAccountMetadataFake();
        var tool = NewTool(fake);
        var res = await tool.manage_report(null!, "validate_dataset", file_path: rdlPath, dataset_name: "Account");
        Assert.IsFalse(res.IsError == true, Text(res));
        var data = Data(res);
        Assert.AreEqual("valid", data.GetProperty("status").GetString());
        Assert.AreEqual("Account", data.GetProperty("datasetName").GetString());
    }

    // ── 2. Orphaned pre-filter cleanup (Delete + Update + shared prefilter retention) ──

    [TestMethod]
    public async Task ReportDatasetService_DeleteAccount_CleansOrphanedPrefilterAndKeepsReferencedPrefilterAndOtherCrmParams()
    {
        var rdlPath = Path.Combine(_root, "MultiDataset.rdl");
        var rdl = $@"<?xml version=""1.0"" encoding=""utf-8""?>
<Report xmlns=""{RdlNs}"" xmlns:rd=""{RdNs}"">
  <DataSources>
    <DataSource Name=""Dynamics365"">
      <ConnectionProperties><DataProvider>MSCRMFETCH</DataProvider><ConnectString>https://org.crm.dynamics.com/;org</ConnectString></ConnectionProperties>
    </DataSource>
  </DataSources>
  <DataSets>
    <DataSet Name=""Account"">
      <Query>
        <DataSourceName>Dynamics365</DataSourceName>
        <QueryParameters><QueryParameter Name=""CRM_FilteredAccount""><Value>=Parameters!CRM_FilteredAccount.Value</Value></QueryParameter></QueryParameters>
        <CommandText>&lt;fetch&gt;&lt;entity name=""account"" enableprefiltering=""1"" prefilterparametername=""CRM_FilteredAccount""&gt;&lt;attribute name=""name""/&gt;&lt;/entity&gt;&lt;/fetch&gt;</CommandText>
      </Query>
      <Fields><Field Name=""name""><DataField>name</DataField></Field></Fields>
    </DataSet>
    <DataSet Name=""Contact"">
      <Query>
        <DataSourceName>Dynamics365</DataSourceName>
        <QueryParameters><QueryParameter Name=""CRM_FilteredContact""><Value>=Parameters!CRM_FilteredContact.Value</Value></QueryParameter></QueryParameters>
        <CommandText>&lt;fetch&gt;&lt;entity name=""contact"" enableprefiltering=""1"" prefilterparametername=""CRM_FilteredContact""&gt;&lt;attribute name=""fullname""/&gt;&lt;/entity&gt;&lt;/fetch&gt;</CommandText>
      </Query>
      <Fields><Field Name=""fullname""><DataField>fullname</DataField></Field></Fields>
    </DataSet>
  </DataSets>
  <ReportParameters>
    <ReportParameter Name=""CRM_UILanguageId""><DataType>String</DataType></ReportParameter>
    <ReportParameter Name=""CRM_FilteredAccount""><DataType>String</DataType></ReportParameter>
    <ReportParameter Name=""CRM_FilteredContact""><DataType>String</DataType></ReportParameter>
  </ReportParameters>
  <ReportParametersLayout>
    <GridLayoutDefinition>
      <NumberOfColumns>2</NumberOfColumns>
      <NumberOfRows>2</NumberOfRows>
      <CellDefinitions>
        <CellDefinition><ColumnIndex>0</ColumnIndex><RowIndex>0</RowIndex><ParameterName>CRM_UILanguageId</ParameterName></CellDefinition>
        <CellDefinition><ColumnIndex>1</ColumnIndex><RowIndex>0</RowIndex><ParameterName>CRM_FilteredAccount</ParameterName></CellDefinition>
        <CellDefinition><ColumnIndex>0</ColumnIndex><RowIndex>1</RowIndex><ParameterName>CRM_FilteredContact</ParameterName></CellDefinition>
      </CellDefinitions>
    </GridLayoutDefinition>
  </ReportParametersLayout>
  <CustomProperties>
    <CustomProperty>
      <Name>Custom</Name>
      <Value>&lt;MSCRM xmlns=&quot;mscrm&quot;&gt;&amp;lt;ReportFilter&amp;gt;&amp;lt;ReportEntity paramname=&quot;CRM_FilteredAccount&quot; displayname=&quot;account&quot; donotconvert=&quot;1&quot;&amp;gt;&amp;lt;fetch/&amp;gt;&amp;lt;/ReportEntity&amp;gt;&amp;lt;ReportEntity paramname=&quot;CRM_FilteredContact&quot; displayname=&quot;contact&quot; donotconvert=&quot;1&quot;&amp;gt;&amp;lt;fetch/&amp;gt;&amp;lt;/ReportEntity&amp;gt;&amp;lt;/ReportFilter&amp;gt;&lt;/MSCRM&gt;</Value>
    </CustomProperty>
  </CustomProperties>
</Report>";
        await File.WriteAllTextAsync(rdlPath, rdl, new UTF8Encoding(false));

        var service = new ReportDatasetService(rdlPath);
        service.Delete("Account");
        await service.SaveAsync(_root);

        var afterFirst = await File.ReadAllTextAsync(rdlPath);
        Assert.IsFalse(afterFirst.Contains("CRM_FilteredAccount"));
        Assert.IsTrue(afterFirst.Contains("CRM_FilteredContact"));
        Assert.IsTrue(afterFirst.Contains("CRM_UILanguageId"));
        Assert.IsTrue(afterFirst.Contains("<CustomProperties>"));

        // Now delete Contact -> ReportFilter becomes empty, CustomProperty & CustomProperties removed
        service.Delete("Contact");
        await service.SaveAsync(_root);

        var afterSecond = await File.ReadAllTextAsync(rdlPath);
        Assert.IsFalse(afterSecond.Contains("CRM_FilteredContact"));
        Assert.IsFalse(afterSecond.Contains("<CustomProperty>"));
        Assert.IsFalse(afterSecond.Contains("<CustomProperties"));
        Assert.IsTrue(afterSecond.Contains("CRM_UILanguageId"));
    }

    [TestMethod]
    public async Task UpdateDataset_DisablingPrefilter_CleansOrphanedPrefilterArtifacts()
    {
        var rdlPath = Path.Combine(_root, "UpdatePrefilter.rdl");
        var template = await DynamicsCrm.DevKit.Shared.Helper.ReadEmbeddedResourceAsync("DynamicsCrm.DevKit.Cli.Resources.ReportTemplate.rdl");
        await File.WriteAllTextAsync(rdlPath, template, new UTF8Encoding(false));

        using var fake = CreateAccountMetadataFake();
        var tool = NewTool(fake);
        var res = await tool.manage_report(
            null!,
            "update_dataset",
            file_path: rdlPath,
            dataset_name: "Account",
            fetchxml: "<fetch><entity name=\"account\"><attribute name=\"name\"/></entity></fetch>",
            prefilter: false);

        Assert.IsFalse(res.IsError == true, Text(res));
        var data = Data(res);
        var removed = data.GetProperty("removedPrefilterParameters").EnumerateArray().Select(e => e.GetString()).ToList();
        CollectionAssert.Contains(removed, "CRM_FilteredAccount");

        var saved = await File.ReadAllTextAsync(rdlPath);
        Assert.IsFalse(saved.Contains("CRM_FilteredAccount"));
        Assert.IsFalse(saved.Contains("<CustomProperties"));
        Assert.IsTrue(saved.Contains("CRM_URL"));
        Assert.IsTrue(saved.Contains("CRM_UILanguageId"));
    }

    // ── 3. CLI backup workspace path ──────────────────────────────────────

    [TestMethod]
    public async Task TaskReportDataset_Delete_SavesBackupAtWorkspaceGitRootNotRdlSubfolder()
    {
        var workspace = Path.Combine(_root, "Abiz.UnionHub");
        Directory.CreateDirectory(Path.Combine(workspace, ".git"));
        var reportFolder = Path.Combine(workspace, "Abiz.UnionHub.Report");
        Directory.CreateDirectory(reportFolder);
        var rdlPath = Path.Combine(reportFolder, "HolidayScheduleReport.rdl");

        var template = await DynamicsCrm.DevKit.Shared.Helper.ReadEmbeddedResourceAsync("DynamicsCrm.DevKit.Cli.Resources.ReportTemplate.rdl");
        await File.WriteAllTextAsync(rdlPath, template, new UTF8Encoding(false));

        var args = new CommandLineArgs { File = rdlPath };
        var task = new TaskReportDataset(args, new ReportDatasetRequest { Action = "delete", Name = "Account", Force = true })
        {
            CurrentDirectory = workspace
        };
        await task.RunAsync();

        var expectedBackupDir = Path.Combine(workspace, ".devkit", "default", "report");
        var wrongNestedDir = Path.Combine(reportFolder, ".devkit");
        Assert.IsTrue(Directory.Exists(expectedBackupDir), $"Expected backup directory at '{expectedBackupDir}'.");
        Assert.IsTrue(Directory.GetFiles(expectedBackupDir, "*HolidayScheduleReport.rdl").Length == 1);
        Assert.IsFalse(Directory.Exists(wrongNestedDir), $"Did not expect nested '.devkit' inside '{reportFolder}'.");
    }

    // ── 4. Create from embedded template normalization ────────────────────

    [TestMethod]
    public async Task Create_EmbeddedTemplate_StartsWithXmlDeclarationAtByte0_AndGeneratesUniqueReportIds()
    {
        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = query =>
            {
                if ((query is QueryExpression qe && qe.EntityName == "organization") ||
                    (query is FetchExpression fe && fe.Query.Contains("organization", StringComparison.OrdinalIgnoreCase)))
                    return new EntityCollection([new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 }]);
                return new EntityCollection();
            }
        };
        var tool = NewTool(fake);

        var first = await tool.manage_report(null!, "create", name: "ReportOne", output_folder: "Reports");
        var second = await tool.manage_report(null!, "create", name: "ReportTwo", output_folder: "Reports");
        Assert.IsFalse(first.IsError == true, Text(first));
        Assert.IsFalse(second.IsError == true, Text(second));

        var path1 = Data(first).GetProperty("savedPath").GetString()!;
        var path2 = Data(second).GetProperty("savedPath").GetString()!;
        var bytes1 = await File.ReadAllBytesAsync(path1);
        var bytes2 = await File.ReadAllBytesAsync(path2);

        var expectedPrefix = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        CollectionAssert.AreEqual(expectedPrefix, bytes1.Take(expectedPrefix.Length).ToArray(),
            "Created RDL must start with UTF-8 XML declaration at byte 0 with no BOM or leading blank line.");

        var actualSha1 = Convert.ToHexString(SHA256.HashData(bytes1)).ToLowerInvariant();
        Assert.AreEqual(Data(first).GetProperty("sha256").GetString(), actualSha1);

        var id1 = XDocument.Parse(Encoding.UTF8.GetString(bytes1)).Root!.Element(XNamespace.Get(RdNs) + "ReportID")!.Value;
        var id2 = XDocument.Parse(Encoding.UTF8.GetString(bytes2)).Root!.Element(XNamespace.Get(RdNs) + "ReportID")!.Value;
        Assert.IsTrue(Guid.TryParse(id1, out _));
        Assert.IsTrue(Guid.TryParse(id2, out _));
        Assert.AreNotEqual(TemplateHardcodedReportId, id1.ToLowerInvariant());
        Assert.AreNotEqual(TemplateHardcodedReportId, id2.ToLowerInvariant());
        Assert.AreNotEqual(id1, id2, "Each created report must receive a distinct rd:ReportID GUID.");
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private ManageReportTool NewTool(FakeSdkClient fake, string envFolder = "default", bool dryRun = false) =>
        new(fake.Client, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(dryRun),
            new StubConnInfo(new Uri("https://org.crm.dynamics.com"), "org123"))
        {
            _workspaceFolder = _root,
            _envFolder = envFolder
        };

    private static FakeSdkClient CreateAccountMetadataFake()
    {
        var meta = new EntityMetadata { LogicalName = "account" };
        var attrs = new AttributeMetadata[]
        {
            new StringAttributeMetadata { LogicalName = "name" },
            new UniqueIdentifierAttributeMetadata { LogicalName = "accountid" }
        };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(meta, attrs);
        return new FakeSdkClient
        {
            OnExecute = req => req is RetrieveEntityRequest
                ? new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } }
                : new OrganizationResponse(),
            OnRetrieveMultiple = _ => new EntityCollection()
        };
    }

    private static async Task<string> CreateTemplateRdlWithReferenceAsync(string datasetName)
    {
        var template = await DynamicsCrm.DevKit.Shared.Helper.ReadEmbeddedResourceAsync("DynamicsCrm.DevKit.Cli.Resources.ReportTemplate.rdl");
        var doc = XDocument.Parse(template, LoadOptions.PreserveWhitespace);
        var ns = doc.Root!.GetDefaultNamespace();
        var body = doc.Root.Descendants(ns + "Body").First();
        body.Add(new XElement(ns + "ReportItems",
            new XElement(ns + "Tablix", new XAttribute("Name", "Tablix1"),
                new XElement(ns + "DataSetName", datasetName))));
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" + doc.Root.ToString(SaveOptions.DisableFormatting);
    }

    private static string Text(CallToolResult r) =>
        string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static JsonElement Data(CallToolResult r)
    {
        var root = r.StructuredContent!.Value;
        return root.TryGetProperty("details", out var d) ? d : root;
    }

    private sealed class StubConnInfo(Uri uri, string uniqueName) : IMcpConnectionInfo
    {
        public string? ConnectedOrgUniqueName => uniqueName;
        public string? ConnectedOrgFriendlyName => "Test Org";
        public Uri? ConnectedOrgUri => uri;
        public Version? ConnectedOrgVersion => new(9, 2, 0, 0);
        public Guid TenantId => Guid.Empty;
        public string? EnvironmentId => null;
    }
}
