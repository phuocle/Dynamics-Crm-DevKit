#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Cli.Tasks.Tool;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.IO;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.ToolCommands;

[TestClass]
public sealed class ToolSolutionLayerTests
{
    private string _tempDir = null!;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "devkit-cli-sollayer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    private static void SetProp(object target, string name, object? value) =>
        target.GetType().GetProperty(name)!.SetValue(target, value);

    [TestMethod]
    public void ToolSolutionLayerCommand_ValidateAndParseSolutions()
    {
        Assert.AreEqual("Settings are required.", ToolSolutionLayerCommand.ValidateArgs(null));
        Assert.AreEqual("--solutions is required.", ToolSolutionLayerCommand.ValidateArgs(new ToolSolutionLayerCommandArgs()));
        Assert.AreEqual("--solutions must contain at least one solution unique name.",
            ToolSolutionLayerCommand.ValidateArgs(new ToolSolutionLayerCommandArgs { Solutions = " , , " }));
        Assert.IsNull(ToolSolutionLayerCommand.ValidateArgs(new ToolSolutionLayerCommandArgs { Solutions = "Core, Client" }));
        CollectionAssert.AreEqual(new[] { "Core", "Client" }, ToolSolutionLayerCommand.ParseSolutions(" Core , Client , "));
    }

    [TestMethod]
    public void Run_ExpandsIncludeAllEntity_ParsesComponentJson_HandlesFaults_AndWritesReport()
    {
        var solutionId = Guid.NewGuid();
        var accountEntityId = Guid.NewGuid();
        var attrId = Guid.NewGuid();
        var formId = Guid.NewGuid();
        var viewId = Guid.NewGuid();
        var chartId = Guid.NewGuid();
        var relId = Guid.NewGuid();
        var regardingRelId = Guid.NewGuid();

        var accountMeta = new EntityMetadata { SchemaName = "Account" };
        SetProp(accountMeta, nameof(EntityMetadata.LogicalName), "account");
        accountMeta.MetadataId = accountEntityId;
        var attrMeta = new StringAttributeMetadata { LogicalName = "abiz_name", MetadataId = attrId };
        SetProp(accountMeta, nameof(EntityMetadata.Attributes), new AttributeMetadata[] { attrMeta });
        SetProp(accountMeta, nameof(EntityMetadata.OneToManyRelationships), Array.Empty<OneToManyRelationshipMetadata>());
        SetProp(accountMeta, nameof(EntityMetadata.ManyToOneRelationships), Array.Empty<OneToManyRelationshipMetadata>());
        SetProp(accountMeta, nameof(EntityMetadata.ManyToManyRelationships), Array.Empty<ManyToManyRelationshipMetadata>());

        var activityMeta = new EntityMetadata { SchemaName = "Task" };
        SetProp(activityMeta, nameof(EntityMetadata.LogicalName), "task");
        var regardingRel = new OneToManyRelationshipMetadata { SchemaName = "account_Tasks", ReferencingAttribute = "regardingobjectid", MetadataId = regardingRelId };
        SetProp(activityMeta, nameof(EntityMetadata.ManyToOneRelationships), new[] { regardingRel });

        var optionSet = new OptionSetMetadata();
        optionSet.Options.Add(new OptionMetadata(TestMetadata.Lbl("Entity"), 1));
        optionSet.Options.Add(new OptionMetadata(TestMetadata.Lbl("Attribute"), 2));
        optionSet.Options.Add(new OptionMetadata(TestMetadata.Lbl("Saved Query"), 26));
        optionSet.Options.Add(new OptionMetadata(TestMetadata.Lbl("Chart"), 59));
        optionSet.Options.Add(new OptionMetadata(TestMetadata.Lbl("System Form"), 60));

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            return qe.EntityName switch
            {
                "solutioncomponentdefinition" => new EntityCollection(),
                "solution" => new EntityCollection(new[] { new Entity("solution", solutionId) }),
                "solutioncomponent" => new EntityCollection(new[]
                {
                    new Entity("solutioncomponent") { ["objectid"] = accountEntityId, ["componenttype"] = new OptionSetValue(1), ["rootcomponentbehavior"] = new OptionSetValue(0) },
                    new Entity("solutioncomponent") { ["objectid"] = regardingRelId, ["componenttype"] = new OptionSetValue(10) }
                }),
                "systemform" => new EntityCollection(new[] { new Entity("systemform", formId) }),
                "savedquery" => new EntityCollection(new[] { new Entity("savedquery", viewId) }),
                "savedqueryvisualization" => new EntityCollection(new[] { new Entity("savedqueryvisualization", chartId) }),
                _ => new EntityCollection()
            };
        };

        fake.OnExecute = request =>
        {
            if (request is RetrieveOptionSetRequest)
                return new RetrieveOptionSetResponse { Results = { ["OptionSetMetadata"] = optionSet } };

            if (request is RetrieveMetadataChangesRequest metaReq)
            {
                var isActivityQuery = metaReq.Query.Criteria.Conditions.Any(c => c.PropertyName == "IsActivity");
                var col = new EntityMetadataCollection();
                col.Add(isActivityQuery ? activityMeta : accountMeta);
                return new RetrieveMetadataChangesResponse { Results = { ["EntityMetadata"] = col } };
            }

            if (request is ExecuteMultipleRequest bulk)
            {
                var responses = new ExecuteMultipleResponseItemCollection();
                for (int i = 0; i < bulk.Requests.Count; i++)
                {
                    var inner = (RetrieveMultipleRequest)bulk.Requests[i];
                    var innerQ = (QueryExpression)inner.Query;
                    var compId = (Guid)innerQ.Criteria.Conditions.First(c => c.AttributeName == "msdyn_componentid").Values[0];

                    if (compId == accountEntityId)
                    {
                        responses.Add(new ExecuteMultipleResponseItem { RequestIndex = i, Fault = new OrganizationServiceFault { Message = "simulated fault" } });
                        continue;
                    }

                    Entity? activeLayer = null;
                    if (compId == attrId)
                    {
                        activeLayer = new Entity("msdyn_componentlayer")
                        {
                            ["msdyn_solutionname"] = "Active",
                            ["msdyn_componentid"] = attrId,
                            ["msdyn_componentjson"] = $"{{\"Attributes\":[{{\"Key\":\"entityid\",\"Value\":\"{accountEntityId}\"}},{{\"Key\":\"logicalname\",\"Value\":\"abiz_name\"}}]}}"
                        };
                    }
                    else if (compId == viewId)
                    {
                        activeLayer = new Entity("msdyn_componentlayer")
                        {
                            ["msdyn_solutionname"] = "Active",
                            ["msdyn_name"] = "Active Accounts",
                            ["msdyn_componentid"] = viewId,
                            ["msdyn_componentjson"] = "{\"Attributes\":[{\"Key\":\"returnedtypecode\",\"Value\":\"account\"}]}"
                        };
                    }
                    else if (compId == chartId)
                    {
                        activeLayer = new Entity("msdyn_componentlayer")
                        {
                            ["msdyn_solutionname"] = "Active",
                            ["msdyn_name"] = "Accounts by Owner",
                            ["msdyn_componentid"] = chartId,
                            ["msdyn_componentjson"] = "{\"Attributes\":[{\"Key\":\"primaryentitytypecode\",\"Value\":\"account\"}]}"
                        };
                    }
                    else if (compId == formId)
                    {
                        activeLayer = new Entity("msdyn_componentlayer")
                        {
                            ["msdyn_solutionname"] = "Active",
                            ["msdyn_name"] = "Main Form",
                            ["msdyn_componentid"] = formId,
                            ["msdyn_componentjson"] = "{\"Attributes\":[{\"Key\":\"objecttypecode\",\"Value\":\"account\"}]}"
                        };
                    }

                    var ec = activeLayer != null ? new EntityCollection(new[] { activeLayer }) : new EntityCollection();
                    responses.Add(new ExecuteMultipleResponseItem
                    {
                        RequestIndex = i,
                        Response = new RetrieveMultipleResponse { Results = { ["EntityCollection"] = ec } }
                    });
                }

                return new ExecuteMultipleResponse { Results = { ["Responses"] = responses } };
            }

            throw new InvalidOperationException($"Unexpected request '{request.RequestName}'");
        };

        var reportPath = Path.Combine(_tempDir, "out", "layers.txt");
        var report = TaskSolutionLayer.Run(fake.Client, new[] { "Core" }, reportPath);

        Assert.IsTrue(File.Exists(reportPath));
        var fileContent = File.ReadAllText(reportPath);
        Assert.AreEqual(report, fileContent);

        StringAssert.Contains(report, "SOLUTION: Core");
        StringAssert.Contains(report, $"[account].[abiz_name] - [{attrId}]");
        StringAssert.Contains(report, $"[account].[Active Accounts] - [{viewId}]");
        StringAssert.Contains(report, $"[account].[Accounts by Owner] - [{chartId}]");
        StringAssert.Contains(report, $"[account].[Main Form] - [{formId}]");
        StringAssert.Contains(report, "Take:");
    }

    [TestMethod]
    public void Run_MissingSolution_Throws()
    {
        var optionSet = new OptionSetMetadata();
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        fake.OnExecute = request => request is RetrieveOptionSetRequest
            ? new RetrieveOptionSetResponse { Results = { ["OptionSetMetadata"] = optionSet } }
            : throw new InvalidOperationException(request.RequestName);

        var ex = Assert.ThrowsExactly<InvalidOperationException>(() =>
            TaskSolutionLayer.Run(fake.Client, new[] { "MissingSol" }, null));
        StringAssert.Contains(ex.Message, "Solution 'MissingSol' not found");
    }
}
