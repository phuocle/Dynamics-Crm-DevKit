using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Messages;
using ModelContextProtocol.Protocol;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageForm;

[TestClass]
public sealed class ManageFormAdditionalCoverageTests
{
    private static readonly Type ToolType = typeof(ManageFormTool);

    [TestMethod]
    public void Constructor_RequiresOptionsAndContext()
    {
        Assert.Throws<ArgumentNullException>(() => new ManageFormTool(null!, null!, new McpExecutionContext(true)));
        Assert.Throws<ArgumentNullException>(() => new ManageFormTool(null!, new McpDryRunOptions(), null!));
    }

    [TestMethod]
    public async Task PublicValidation_RejectsMissingActionAndEntityBeforeDataverse()
    {
        var tool = new ManageFormTool(null!, new McpDryRunOptions(), new McpExecutionContext(true));
        Assert.IsTrue((await tool.manage_form(null!, action: "")).IsError);
        Assert.IsTrue((await tool.manage_form(null!, action: "list", entity_name: " ")).IsError);
    }

    [TestMethod]
    public void NavigationList_ValidatesIdentifierAndResolvedForm()
    {
        Entity? currentForm = null;
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query => query is Microsoft.Xrm.Sdk.Query.FetchExpression
            ? new EntityCollection(new[] { new Entity("organization") { ["languagecode"] = 1033 } })
            : currentForm == null ? new EntityCollection() : new EntityCollection(new[] { currentForm });
        fake.OnExecute = request => request is RetrieveEntityRequest retrieve
            ? new RetrieveEntityResponse { Results = { ["EntityMetadata"] = new EntityMetadata { LogicalName = retrieve.LogicalName } } }
            : throw new InvalidOperationException(request.RequestName);
        var tool = new ManageFormTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(true));
        var method = ToolType.GetMethod("HandleNavigationList", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var missingId = InvokeNavigationList(method, tool, "account", "", []);
        Assert.IsTrue(missingId.IsError == true);
        Assert.IsTrue(InvokeNavigationList(method, tool, "account", "not-a-guid", []).IsError == true);

        var formId = Guid.NewGuid();
        Assert.IsTrue(InvokeNavigationList(method, tool, "account", formId.ToString("D"), []).IsError == true);

        currentForm = new Entity("systemform", formId)
        {
            ["objecttypecode"] = "contact",
            ["type"] = new OptionSetValue(2),
            ["formxml"] = "<form />"
        };
        Assert.IsTrue(InvokeNavigationList(method, tool, "account", formId.ToString("D"), []).IsError == true);

        currentForm["objecttypecode"] = "account";
        currentForm["formxml"] = " ";
        Assert.IsTrue(InvokeNavigationList(method, tool, "account", formId.ToString("D"), []).IsError == true);

        currentForm["formxml"] = "<form />";
        var valid = InvokeNavigationList(method, tool, "account", formId.ToString("D"), []);
        Assert.IsFalse(valid.IsError == true, valid.StructuredContent?.GetRawText());
    }

    [TestMethod]
    public void RetrieveDashboardForms_UsesUnpublishedResultsAndFallsBackToPublishedRows()
    {
        var form = new Entity("systemform", Guid.NewGuid()) { ["name"] = "Dashboard" };
        var method = ToolType.GetMethod("RetrieveDashboardForms", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var query = new Microsoft.Xrm.Sdk.Query.QueryExpression("systemform");

        using (var fake = new FakeSdkClient())
        {
            fake.OnExecute = _ => new RetrieveUnpublishedMultipleResponse
            {
                Results = { ["EntityCollection"] = new EntityCollection(new[] { form }) }
            };
            var tool = new ManageFormTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(true));
            var result = (EntityCollection)method.Invoke(tool, new object[] { query })!;
            Assert.AreSame(form, result.Entities.Single());
        }

        using (var fake = new FakeSdkClient())
        {
            fake.OnExecute = _ => throw new InvalidOperationException("Unpublished forms are unavailable.");
            fake.OnRetrieveMultiple = _ => new EntityCollection(new[] { form });
            var tool = new ManageFormTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(true));
            var result = (EntityCollection)method.Invoke(tool, new object[] { query })!;
            Assert.AreSame(form, result.Entities.Single());
        }
    }

    private static CallToolResult InvokeNavigationList(MethodInfo method, ManageFormTool tool,
        string entity, string formId, EntityMetadata[] catalog) =>
        (CallToolResult)method.Invoke(tool, new object[] { entity, formId, catalog })!;

    [TestMethod]
    public void QueryXmlAndFormXmlHelpers_CoverOfflineBranches()
    {
        var all = (Microsoft.Xrm.Sdk.Query.QueryExpression)InstanceStatic("BuildListQuery", "account", 0, false);
        var typed = (Microsoft.Xrm.Sdk.Query.QueryExpression)InstanceStatic("BuildListQuery", "account", 2, true);
        Assert.AreEqual(2, all.Criteria.Conditions.Count);
        Assert.AreEqual("objecttypecode", all.Criteria.Conditions[0].AttributeName);
        Assert.AreEqual(3, typed.Criteria.Conditions.Count);
        CollectionAssert.Contains(typed.ColumnSet.Columns.ToList(), "formxml");
        StringAssert.Contains((string)InstanceStatic("PrettyPrintXml", "<form><tabs /></form>"), "<tabs />");
        Assert.Throws<TargetInvocationException>(() => InstanceStatic("PrettyPrintXml", "not xml"));
    }

    [TestMethod]
    public void HandleList_DashboardNameFilter_IsTrimmedAndAppliedToQuery()
    {
        Microsoft.Xrm.Sdk.Query.QueryExpression? captured = null;
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query =>
        {
            captured = query as Microsoft.Xrm.Sdk.Query.QueryExpression;
            return new EntityCollection();
        };
        var tool = new ManageFormTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(true));
        var method = ToolType.GetMethod("HandleList", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var result = (CallToolResult)method.Invoke(tool, new object[] { null!, "  Sales Dashboard  ", 0, false })!;

        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        Assert.IsNotNull(captured);
        Assert.IsTrue(captured.Criteria.Conditions.Any(condition =>
            condition.AttributeName == "name" && condition.Operator == Microsoft.Xrm.Sdk.Query.ConditionOperator.Like &&
            Equals(condition.Values.SingleOrDefault(), "%Sales Dashboard%")));
    }

    [TestMethod]
    public void HandleList_RejectsUnsupportedFormTypeBeforeQuerying()
    {
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => throw new AssertFailedException("Invalid form type should short-circuit before Dataverse.");
        var tool = new ManageFormTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(true));
        var method = ToolType.GetMethod("HandleList", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var result = (CallToolResult)method.Invoke(tool, new object[] { "account", "", 999, false })!;

        Assert.IsTrue(result.IsError == true);
        Assert.IsNotNull(result.Content);
    }

    [TestMethod]
    public void ValidateFormXml_ReportsWrongRootAndMalformedXml()
    {
        var wrongRoot = ManageFormTool.ValidateFormXml("<dashboard />", requireFormRoot: true);
        Assert.IsTrue(wrongRoot.Errors.Any(error => error.Contains("must have a <form> root element", StringComparison.Ordinal)));

        var malformed = ManageFormTool.ValidateFormXml("<form><tabs></form>", requireFormRoot: true);
        Assert.IsTrue(malformed.Errors.Any(error => error.Contains("XML Parsing Error", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void ResolveFormXmlInput_ReadsAndOptionallyDeletesTempFiles()
    {
        var file = Path.GetTempFileName() + ".formxml";
        File.WriteAllText(file, "<form />");
        Assert.AreEqual("<form />", InstanceStatic("ResolveFormXmlInput", file, true));
        Assert.IsFalse(File.Exists(file));
        Assert.AreEqual("<form />", InstanceStatic("ResolveFormXmlInput", "<form />", true));
    }

    private static object InstanceStatic(string name, params object[] args) =>
        ToolType.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, args)!;
}
