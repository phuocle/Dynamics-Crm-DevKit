#nullable enable
using DynamicsCrm.DevKit.Cli.Tasks.Tool;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.IO;
using System.Reflection;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.ToolCommands;

/// <summary>
/// Proves Gói 2 (--code-folders, --clean orphan detection) and Gói 3
/// (Automations.md, EnvironmentVariables.md, SecurityRoles.md, CustomApis.md + README.md links).
/// </summary>
[TestClass]
public sealed class TaskDocumentSolutionDocsTests
{
    private string _tempDir = null!;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "devkit-cli-soldocs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    private static void SetProp(object target, string name, object? value) =>
        target.GetType().GetProperty(name)!.SetValue(target, value);

    private static EntityMetadata MakeSimpleEntity(string logicalName, string schemaName)
    {
        var entity = TestMetadata.Entity(logicalName, schemaName,
            TestMetadata.String("name", "Name"));
        SetProp(entity, nameof(EntityMetadata.PrimaryIdAttribute), logicalName + "id");
        SetProp(entity, nameof(EntityMetadata.PrimaryNameAttribute), "name");
        SetProp(entity, nameof(EntityMetadata.DisplayCollectionName), TestMetadata.Lbl(schemaName + "s"));
        SetProp(entity, nameof(EntityMetadata.CreatedOn), (DateTime?)new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        SetProp(entity, nameof(EntityMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));
        SetProp(entity, nameof(EntityMetadata.OwnershipType), (OwnershipTypes?)OwnershipTypes.UserOwned);
        SetProp(entity, nameof(EntityMetadata.Keys), Array.Empty<EntityKeyMetadata>());
        SetProp(entity, nameof(EntityMetadata.OneToManyRelationships), Array.Empty<OneToManyRelationshipMetadata>());
        SetProp(entity, nameof(EntityMetadata.ManyToOneRelationships), Array.Empty<OneToManyRelationshipMetadata>());
        SetProp(entity, nameof(EntityMetadata.ManyToManyRelationships), Array.Empty<ManyToManyRelationshipMetadata>());
        foreach (var a in entity.Attributes)
            SetProp(a, nameof(AttributeMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));
        return entity;
    }

    [TestMethod]
    public void Run_GeneratesAllFourSolutionDocs_LinksInReadme_AndCleansOrphans()
    {
        var account = MakeSimpleEntity("account", "Account");
        account.IconVectorName = "abiz_/images/entity/account.svg";
        var wfId = Guid.NewGuid();
        var flowId = Guid.NewGuid();
        var bpfId = Guid.NewGuid();
        var stage1Id = Guid.NewGuid();
        var stage2Id = Guid.NewGuid();
        var envStrId = Guid.NewGuid();
        var envSecretId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var apiId = Guid.NewGuid();

        const string sampleClassicWorkflowXaml = @"
<Activity xmlns=""http://schemas.microsoft.com/netfx/2009/xaml/activities""
          xmlns:mcwb=""clr-namespace:Microsoft.Crm.Workflow.BusinessLogic;assembly=Microsoft.Crm.Workflow""
          xmlns:mxswa=""clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow"">
  <Sequence DisplayName=""Workflow"">
    <TerminateWorkflow DisplayName=""StopWorkflowStep1: Cancel invalid record""
                       Exception=""[New Microsoft.Xrm.Sdk.InvalidPluginExecutionException(Microsoft.Xrm.Sdk.OperationStatus.Canceled)]""
                       Reason=""Account name is invalid"" />
  </Sequence>
</Activity>";

        const string sampleFlowClientData = @"{
  ""properties"": {
    ""connectionReferences"": {
      ""shared_commondataserviceforapps"": {
        ""api"": { ""name"": ""shared_commondataserviceforapps"" },
        ""connection"": { ""connectionReferenceLogicalName"": ""abiz_sharedcommondataservice"" },
        ""runtimeSource"": ""embedded""
      }
    },
    ""definition"": {
      ""triggers"": {
        ""When_a_row_is_added"": {
          ""type"": ""OpenApiConnectionWebhook"",
          ""inputs"": { ""host"": { ""operationId"": ""SubscribeWebhookTrigger"" } }
        }
      },
      ""actions"": {
        ""Get_a_row"": { ""type"": ""OpenApiConnection"" },
        ""Send_email"": { ""type"": ""OpenApiConnection"" }
      }
    }
  }
}";

        var sampleBpfClientData = $@"{{
  ""steps"": {{
    ""list"": [
      {{ ""__class"": ""StageStep:1"", ""stageId"": ""{stage2Id}"" }},
      {{ ""__class"": ""StageStep:2"", ""stageId"": ""{stage1Id}"" }}
    ]
  }}
}}";

        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { account } } },
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };

        fake.OnRetrieveMultiple = query =>
        {
            var fetch = ((FetchExpression)query).Query;
            if (fetch.Contains("<entity name=\"solutioncomponent\">") && fetch.Contains("entityid"))
            {
                var e = new Entity("solutioncomponent");
                e["entity.name"] = new AliasedValue("entity", "name", "account");
                return new EntityCollection(new[] { e });
            }
            if (fetch.Contains("<entity name=\"workflow\">") && fetch.Contains("<condition attribute=\"category\" operator=\"in\">"))
            {
                var wf = new Entity("workflow", wfId)
                {
                    ["workflowid"] = wfId,
                    ["name"] = "Validate Account Name",
                    ["category"] = new OptionSetValue(0),
                    ["primaryentity"] = "account",
                    ["mode"] = new OptionSetValue(1),
                    ["triggeroncreate"] = true,
                    ["triggeronupdateattributelist"] = "name,telephone1",
                    ["description"] = "Ensures valid account name",
                    ["xaml"] = sampleClassicWorkflowXaml
                };
                wf.FormattedValues["mode"] = "Real-time";
                wf.FormattedValues["scope"] = "Organization";
                wf.FormattedValues["statecode"] = "Activated";

                var flow = new Entity("workflow", flowId)
                {
                    ["workflowid"] = flowId,
                    ["name"] = "Notify On New Account",
                    ["category"] = new OptionSetValue(5),
                    ["description"] = "Sends welcome email",
                    ["clientdata"] = sampleFlowClientData
                };
                flow.FormattedValues["statecode"] = "Activated";

                var bpf = new Entity("workflow", bpfId)
                {
                    ["workflowid"] = bpfId,
                    ["name"] = "Account Onboarding Process",
                    ["category"] = new OptionSetValue(4),
                    ["primaryentity"] = "account",
                    ["description"] = "2-stage onboarding",
                    ["clientdata"] = sampleBpfClientData
                };
                bpf.FormattedValues["statecode"] = "Activated";

                return new EntityCollection(new[] { wf, flow, bpf });
            }
            if (fetch.Contains("<entity name=\"processstage\">"))
            {
                var s1 = new Entity("processstage", stage1Id)
                {
                    ["processid"] = new EntityReference("workflow", bpfId),
                    ["stagename"] = "Finalize",
                    ["primaryentitytypecode"] = "account"
                };
                var s2 = new Entity("processstage", stage2Id)
                {
                    ["processid"] = new EntityReference("workflow", bpfId),
                    ["stagename"] = "Intake",
                    ["primaryentitytypecode"] = "account"
                };
                return new EntityCollection(new[] { s1, s2 });
            }
            if (fetch.Contains("<entity name=\"environmentvariabledefinition\">"))
            {
                var v1 = new Entity("environmentvariabledefinition", envStrId)
                {
                    ["environmentvariabledefinitionid"] = envStrId,
                    ["schemaname"] = "abiz_ApiEndpoint",
                    ["displayname"] = "API Endpoint",
                    ["type"] = new OptionSetValue(100000000),
                    ["defaultvalue"] = "https://dev.api.local",
                    ["description"] = "Base URL"
                };
                var v2 = new Entity("environmentvariabledefinition", envSecretId)
                {
                    ["environmentvariabledefinitionid"] = envSecretId,
                    ["schemaname"] = "abiz_ApiSecret",
                    ["displayname"] = "API Secret",
                    ["type"] = new OptionSetValue(100000005),
                    ["defaultvalue"] = "super-secret-default",
                    ["description"] = "Key Vault secret"
                };
                return new EntityCollection(new[] { v1, v2 });
            }
            if (fetch.Contains("<entity name=\"environmentvariablevalue\">"))
            {
                var cv1 = new Entity("environmentvariablevalue", Guid.NewGuid())
                {
                    ["environmentvariabledefinitionid"] = new EntityReference("environmentvariabledefinition", envStrId),
                    ["value"] = "https://prod.api.local"
                };
                var cv2 = new Entity("environmentvariablevalue", Guid.NewGuid())
                {
                    ["environmentvariabledefinitionid"] = new EntityReference("environmentvariabledefinition", envSecretId),
                    ["value"] = "super-secret-current"
                };
                return new EntityCollection(new[] { cv1, cv2 });
            }
            if (fetch.Contains("<entity name=\"role\">"))
            {
                var r = new Entity("role", roleId)
                {
                    ["roleid"] = roleId,
                    ["name"] = "Union Hub Admin"
                };
                return new EntityCollection(new[] { r });
            }
            if (fetch.Contains("<entity name=\"roleprivileges\">"))
            {
                Entity MakePriv(string privName, int depthMask)
                {
                    var p = new Entity("roleprivileges");
                    p["priv.name"] = new AliasedValue("priv", "name", privName);
                    p["privilegedepthmask"] = depthMask;
                    return p;
                }
                return new EntityCollection(new[]
                {
                    MakePriv("prvCreateAccount", 8),
                    MakePriv("prvReadAccount", 8),
                    MakePriv("prvWriteAccount", 4),
                    MakePriv("prvDeleteAccount", 1)
                });
            }
            if (fetch.Contains("<entity name=\"customapi\">"))
            {
                var api = new Entity("customapi", apiId)
                {
                    ["customapiid"] = apiId,
                    ["uniquename"] = "abiz_CalculateFee",
                    ["displayname"] = "Calculate Fee",
                    ["bindingtype"] = new OptionSetValue(1),
                    ["boundentitylogicalname"] = "account",
                    ["isfunction"] = false,
                    ["isprivate"] = false,
                    ["allowedcustomprocessingsteptype"] = new OptionSetValue(2),
                    ["description"] = "Calculates union fee"
                };
                return new EntityCollection(new[] { api });
            }
            if (fetch.Contains("<entity name=\"customapirequestparameter\">"))
            {
                var req = new Entity("customapirequestparameter", Guid.NewGuid())
                {
                    ["customapiid"] = new EntityReference("customapi", apiId),
                    ["uniquename"] = "abiz_Year",
                    ["displayname"] = "Year",
                    ["type"] = new OptionSetValue(7),
                    ["isoptional"] = false,
                    ["description"] = "Fiscal year"
                };
                return new EntityCollection(new[] { req });
            }
            if (fetch.Contains("<entity name=\"customapiresponseproperty\">"))
            {
                var resp = new Entity("customapiresponseproperty", Guid.NewGuid())
                {
                    ["customapiid"] = new EntityReference("customapi", apiId),
                    ["uniquename"] = "abiz_TotalAmount",
                    ["displayname"] = "Total Amount",
                    ["type"] = new OptionSetValue(8),
                    ["description"] = "Calculated fee amount"
                };
                return new EntityCollection(new[] { resp });
            }
            return new EntityCollection();
        };

        // Pre-seed a stale DevKit orphan and a manual user note + an empty code folder
        var codeDir = Path.Combine(_tempDir, "code");
        Directory.CreateDirectory(codeDir);
        var outDir = Path.Combine(_tempDir, "docs");
        Directory.CreateDirectory(outDir);
        var orphanFile = Path.Combine(outDir, "old_deleted_entity.md");
        var manualFile = Path.Combine(outDir, "MANUAL_NOTES.md");
        File.WriteAllText(orphanFile, "# Old\r\n>This file generated by tool ***DynamicsCrm.DevKit.Cli.Tool.Doc***\r\n");
        File.WriteAllText(manualFile, "# Team Notes\r\nKeep me.\r\n");

        TaskDocumentGenerator.Run(fake.Client, outDir, "UnionHub", "+7", "github", codeDir, null, null, null);

        // Orphan cleaned automatically, manual preserved
        Assert.IsFalse(File.Exists(orphanFile), "Stale DevKit-generated orphan must be removed automatically.");
        Assert.IsTrue(File.Exists(manualFile), "Manual notes must never be removed.");

        // 1. Automations.md
        var automationsPath = Path.Combine(outDir, "Automations.md");
        Assert.IsTrue(File.Exists(automationsPath));
        var automations = File.ReadAllText(automationsPath);
        StringAssert.Contains(automations, "- **Home:** [Home](README.md)");
        StringAssert.Contains(automations, "- **Solutions:** ");
        Assert.IsFalse(automations.Contains("- **Sections:**", StringComparison.Ordinal), "Automations.md must not have an inconsistent Sections line.");
        StringAssert.Contains(automations, "## Classic Workflows");
        StringAssert.Contains(automations, "Validate Account Name");
        StringAssert.Contains(automations, "Create, Update (name, telephone1)");
        StringAssert.Contains(automations, "STOP WORKFLOW Canceled: Account name is invalid");
        Assert.IsFalse(automations.Contains("<Activity", StringComparison.OrdinalIgnoreCase), "Raw XAML leaked into Automations.md");
        StringAssert.Contains(automations, "## Cloud Flows");
        StringAssert.Contains(automations, "Notify On New Account");
        StringAssert.Contains(automations, "OpenApiConnectionWebhook (`SubscribeWebhookTrigger`)");
        StringAssert.Contains(automations, "`abiz_sharedcommondataservice`");
        StringAssert.Contains(automations, "## Business Process Flows");
        StringAssert.Contains(automations, "Intake (`account`) → Finalize (`account`)");

        // 2. EnvironmentVariables.md (Secret masked!)
        var envVarsPath = Path.Combine(outDir, "EnvironmentVariables.md");
        Assert.IsTrue(File.Exists(envVarsPath));
        var envVars = File.ReadAllText(envVarsPath);
        StringAssert.Contains(envVars, "- **Home:** [Home](README.md)");
        StringAssert.Contains(envVars, "- **Solutions:** ");
        StringAssert.Contains(envVars, "## Environment Variables");
        StringAssert.Contains(envVars, "<details><summary>Environment Variables (2)</summary>");
        Assert.IsFalse(envVars.Contains("## Overview", StringComparison.Ordinal));
        StringAssert.Contains(envVars, "`abiz_ApiEndpoint`");
        StringAssert.Contains(envVars, "`https://dev.api.local`");
        StringAssert.Contains(envVars, "`https://prod.api.local`");
        StringAssert.Contains(envVars, "`abiz_ApiSecret`");
        StringAssert.Contains(envVars, "`***`");
        Assert.IsFalse(envVars.Contains("super-secret-default", StringComparison.Ordinal), "Secret default value leaked!");
        Assert.IsFalse(envVars.Contains("super-secret-current", StringComparison.Ordinal), "Secret current value leaked!");

        // 3. SecurityRoles.md
        var rolesPath = Path.Combine(outDir, "SecurityRoles.md");
        Assert.IsTrue(File.Exists(rolesPath));
        var roles = File.ReadAllText(rolesPath);
        Assert.IsFalse(roles.Contains("## Overview", StringComparison.Ordinal));
        StringAssert.Contains(roles, "## Union Hub Admin");
        StringAssert.Contains(roles, "|[account](account.md)|🌐|🌐|🏢|👤|—|—|—|—|");

        // 4. CustomApis.md
        var apisPath = Path.Combine(outDir, "CustomApis.md");
        Assert.IsTrue(File.Exists(apisPath));
        var apis = File.ReadAllText(apisPath);
        Assert.IsFalse(apis.Contains("## Overview", StringComparison.Ordinal));
        StringAssert.Contains(apis, "## abiz_CalculateFee");
        StringAssert.Contains(apis, "### Request Parameters (1)");
        StringAssert.Contains(apis, "|1|`abiz_Year`|Year|`Integer`|✅|—|Fiscal year|");
        StringAssert.Contains(apis, "### Response Properties (1)");
        StringAssert.Contains(apis, "|1|`abiz_TotalAmount`|Total Amount|`Money`|—|Calculated fee amount|");

        // 5. README.md links all 4 solution docs
        var readme = File.ReadAllText(Path.Combine(outDir, "README.md"));
        StringAssert.Contains(readme, "[Automations (3)](Automations.md)");
        StringAssert.Contains(readme, "[Environment Variables (2)](EnvironmentVariables.md)");
        StringAssert.Contains(readme, "[Security Roles (1)](SecurityRoles.md)");
        StringAssert.Contains(readme, "[Custom APIs (1)](CustomApis.md)");
    }

    [TestMethod]
    public void Run_WhenNoSolutionExtrasExist_SkipsGeneratingEmptySolutionDocs()
    {
        var account = MakeSimpleEntity("account", "Account");
        account.IconVectorName = "abiz_/images/entity/account.svg";
        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { account } } },
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };
        fake.OnRetrieveMultiple = query =>
        {
            var fetch = ((FetchExpression)query).Query;
            if (fetch.Contains("<entity name=\"solutioncomponent\">") && fetch.Contains("entityid"))
            {
                var e = new Entity("solutioncomponent");
                e["entity.name"] = new AliasedValue("entity", "name", "account");
                return new EntityCollection(new[] { e });
            }
            return new EntityCollection();
        };

        TaskDocumentGenerator.Run(fake.Client, _tempDir, "EmptySol", "+7");

        Assert.IsFalse(File.Exists(Path.Combine(_tempDir, "Automations.md")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempDir, "EnvironmentVariables.md")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempDir, "SecurityRoles.md")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempDir, "CustomApis.md")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempDir, "Apps.md")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempDir, "WebResources.md")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempDir, "PluginSteps.md")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempDir, "ReportsAndDashboards.md")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempDir, "FieldSecurityProfiles.md")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempDir, "ConnectionReferences.md")));
    }

    [TestMethod]
    public void Run_GeneratesAllGoi4SolutionDocs_AndLinksInReadme()
    {
        var account = MakeSimpleEntity("account", "Account");
        account.IconVectorName = "abiz_/images/entity/account.svg";
        var appId = Guid.NewGuid();
        var appUniqueId = Guid.NewGuid();
        var siteMapId = Guid.NewGuid();
        var stepId = Guid.NewGuid();
        var fspId = Guid.NewGuid();

        const string sampleSiteMapXml = @"
<SiteMap>
  <Area Id=""area_main"" Title=""Union Hub"">
    <Group Id=""grp_core"" Title=""Core"">
      <SubArea Id=""sub_acc"" Entity=""account"" Title=""Accounts"" />
      <SubArea Id=""sub_page"" Page=""abiz_dashboard_page"" Title=""Dashboard Page"" />
    </Group>
  </Area>
</SiteMap>";

        const string sampleFormXml = @"
<form>
  <events>
    <event name=""onload"" application=""false"" active=""true"">
      <Handlers>
        <Handler functionName=""Abiz.Account.onLoad"" libraryName=""abiz_/js/account.js"" enabled=""true"" />
      </Handlers>
    </event>
    <event name=""onchange"" attribute=""name"" active=""true"">
      <Handlers>
        <Handler functionName=""Abiz.Account.onNameChange"" libraryName=""abiz_/js/account.js"" enabled=""false"" />
      </Handlers>
    </event>
  </events>
</form>";

        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { account } } },
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };

        fake.OnRetrieveMultiple = query =>
        {
            var fetch = ((FetchExpression)query).Query;
            if (fetch.Contains("<entity name=\"solutioncomponent\">") && fetch.Contains("entityid"))
            {
                return new EntityCollection(new[] { new Entity("solutioncomponent") { ["entity.name"] = new AliasedValue("entity", "name", "account") } });
            }
            if (fetch.Contains("<entity name=\"appmodule\">"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("appmodule", appId)
                    {
                        ["appmoduleid"] = appId,
                        ["appmoduleidunique"] = appUniqueId,
                        ["name"] = "Union Hub",
                        ["uniquename"] = "abiz_UnionHub",
                        ["url"] = "abiz_UnionHub",
                        ["description"] = "Main Model-Driven App"
                    }
                });
            }
            if (fetch.Contains("<entity name=\"appmodulecomponent\">"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("appmodulecomponent", Guid.NewGuid())
                    {
                        ["appmoduleidunique"] = new EntityReference("appmodule", appUniqueId),
                        ["objectid"] = siteMapId
                    }
                });
            }
            if (fetch.Contains("<entity name=\"sitemap\">"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("sitemap", siteMapId)
                    {
                        ["sitemapid"] = siteMapId,
                        ["sitemapxml"] = sampleSiteMapXml
                    }
                });
            }
            if (fetch.Contains("<entity name=\"appmoduleroles\">"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("appmoduleroles")
                    {
                        ["appmoduleid"] = appId,
                        ["r.name"] = new AliasedValue("r", "name", "Union Hub - Admin")
                    }
                });
            }
            if (fetch.Contains("<entity name=\"webresource\">") && fetch.Contains("<attribute name=\"content\" />"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("webresource", Guid.NewGuid())
                    {
                        ["name"] = "abiz_/images/entity/account.svg",
                        ["webresourcetype"] = new OptionSetValue(11),
                        ["content"] = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>"))
                    }
                });
            }
            if (fetch.Contains("<entity name=\"webresource\">"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("webresource", Guid.NewGuid())
                    {
                        ["name"] = "abiz_/js/account.js",
                        ["displayname"] = "Account Form Script",
                        ["webresourcetype"] = new OptionSetValue(3),
                        ["description"] = "Main form script"
                    }
                });
            }
            if (fetch.Contains("<entity name=\"systemform\">") && fetch.Contains("<attribute name=\"formxml\" />"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("systemform", Guid.NewGuid())
                    {
                        ["name"] = "Account Main",
                        ["objecttypecode"] = "account",
                        ["formxml"] = sampleFormXml
                    }
                });
            }
            if (fetch.Contains("<entity name=\"pluginassembly\">"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("pluginassembly", Guid.NewGuid())
                    {
                        ["name"] = "Abiz.UnionHub.Server",
                        ["version"] = "1.0.0.0",
                        ["isolationmode"] = new OptionSetValue(2),
                        ["description"] = "Core plugins"
                    }
                });
            }
            if (fetch.Contains("<entity name=\"sdkmessageprocessingstep\">"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("sdkmessageprocessingstep", stepId)
                    {
                        ["sdkmessageprocessingstepid"] = stepId,
                        ["name"] = "Account PreUpdate",
                        ["msg.name"] = new AliasedValue("msg", "name", "Update"),
                        ["flt.primaryobjecttypecode"] = new AliasedValue("flt", "primaryobjecttypecode", "account"),
                        ["pt.typename"] = new AliasedValue("pt", "typename", "Abiz.UnionHub.Server.Plugin.Account.Pre"),
                        ["stage"] = new OptionSetValue(20),
                        ["mode"] = new OptionSetValue(0),
                        ["rank"] = 1,
                        ["filteringattributes"] = "name,telephone1",
                        ["statecode"] = new OptionSetValue(0)
                    }
                });
            }
            if (fetch.Contains("<entity name=\"sdkmessageprocessingstepimage\">"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("sdkmessageprocessingstepimage", Guid.NewGuid())
                    {
                        ["sdkmessageprocessingstepid"] = new EntityReference("sdkmessageprocessingstep", stepId),
                        ["name"] = "PreImage",
                        ["entityalias"] = "PreImage",
                        ["imagetype"] = new OptionSetValue(0),
                        ["attributes"] = "name"
                    }
                });
            }
            if (fetch.Contains("<entity name=\"report\">"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("report", Guid.NewGuid())
                    {
                        ["name"] = "Monthly Fee Summary",
                        ["filename"] = "MonthlyFeeSummary.rdl",
                        ["reporttypecode"] = new OptionSetValue(1),
                        ["description"] = "SSRS report"
                    }
                });
            }
            if (fetch.Contains("<entity name=\"systemform\">") && fetch.Contains("<value>10</value>"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("systemform", Guid.NewGuid())
                    {
                        ["name"] = "Union Hub Dashboard",
                        ["type"] = new OptionSetValue(0),
                        ["description"] = "Main dashboard"
                    }
                });
            }
            if (fetch.Contains("<entity name=\"canvasapp\">"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("canvasapp", Guid.NewGuid())
                    {
                        ["name"] = "abiz_dashboard_page",
                        ["displayname"] = "Union Hub Custom Page",
                        ["canvasapptype"] = new OptionSetValue(2),
                        ["description"] = "Embedded custom page"
                    }
                });
            }
            if (fetch.Contains("<entity name=\"fieldsecurityprofile\">"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("fieldsecurityprofile", fspId)
                    {
                        ["fieldsecurityprofileid"] = fspId,
                        ["name"] = "Salary Viewer",
                        ["description"] = "Can read salary"
                    }
                });
            }
            if (fetch.Contains("<entity name=\"fieldpermission\">"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("fieldpermission", Guid.NewGuid())
                    {
                        ["fieldsecurityprofileid"] = new EntityReference("fieldsecurityprofile", fspId),
                        ["entityname"] = "account",
                        ["attributelogicalname"] = "abiz_salary",
                        ["canread"] = new OptionSetValue(4),
                        ["cancreate"] = new OptionSetValue(0),
                        ["canupdate"] = new OptionSetValue(0)
                    }
                });
            }
            if (fetch.Contains("<entity name=\"connectionreference\">"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("connectionreference", Guid.NewGuid())
                    {
                        ["connectionreferencelogicalname"] = "abiz_sharedcommondataservice",
                        ["connectionreferencedisplayname"] = "Dataverse Connection",
                        ["connectorid"] = "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps",
                        ["connectionid"] = "conn-123",
                        ["description"] = "Dataverse connector"
                    }
                });
            }
            return new EntityCollection();
        };

        TaskDocumentGenerator.Run(fake.Client, _tempDir, "Sol_Entities, Sol_WebResources", "+7");

        // 1. Apps.md
        var apps = File.ReadAllText(Path.Combine(_tempDir, "Apps.md"));
        StringAssert.Contains(apps, "# Model-Driven Apps & SiteMap — `Sol_Entities`, `Sol_WebResources`");
        Assert.IsFalse(apps.Contains("## Overview", StringComparison.Ordinal));
        StringAssert.Contains(apps, "Union Hub");
        StringAssert.Contains(apps, "Union Hub - Admin");
        StringAssert.Contains(apps, "Table: [account](account.md)");
        StringAssert.Contains(apps, "Custom Page: `abiz_dashboard_page`");

        // 2. WebResources.md
        var wrs = File.ReadAllText(Path.Combine(_tempDir, "WebResources.md"));
        Assert.IsFalse(wrs.Contains("> **Total:**", StringComparison.Ordinal), "WebResources.md should not have a summary Total banner.");
        StringAssert.Contains(wrs, "`abiz_/js/account.js`");
        StringAssert.Contains(wrs, "`Abiz.Account.onLoad`");
        StringAssert.Contains(wrs, "`onchange (name)`");
        StringAssert.Contains(wrs, "|⬜|");

        // 3. PluginSteps.md
        var steps = File.ReadAllText(Path.Combine(_tempDir, "PluginSteps.md"));
        Assert.IsFalse(steps.Contains("> **Assemblies:**", StringComparison.Ordinal), "PluginSteps.md should not have a summary Assemblies banner.");
        StringAssert.Contains(steps, "`Abiz.UnionHub.Server`");
        StringAssert.Contains(steps, "`Abiz.UnionHub.Server.Plugin.Account.Pre`");
        StringAssert.Contains(steps, "`PreOperation`");
        StringAssert.Contains(steps, "`PreImage` PreImage `(name)`");

        // 4. ReportsAndDashboards.md
        var rpts = File.ReadAllText(Path.Combine(_tempDir, "ReportsAndDashboards.md"));
        StringAssert.Contains(rpts, "- **Home:** [Home](README.md)");
        StringAssert.Contains(rpts, "- **Solutions:** ");
        Assert.IsFalse(rpts.Contains("- **Sections:**", StringComparison.Ordinal), "ReportsAndDashboards.md must not have an inconsistent Sections line.");
        StringAssert.Contains(rpts, "Monthly Fee Summary");
        StringAssert.Contains(rpts, "`MonthlyFeeSummary.rdl`");
        StringAssert.Contains(rpts, "Union Hub Dashboard");
        StringAssert.Contains(rpts, "Union Hub Custom Page");
        StringAssert.Contains(rpts, "`Custom Page`");

        // 5. FieldSecurityProfiles.md & ConnectionReferences.md
        var fsp = File.ReadAllText(Path.Combine(_tempDir, "FieldSecurityProfiles.md"));
        StringAssert.Contains(fsp, "- **Home:** [Home](README.md)");
        Assert.IsFalse(fsp.Contains("## Overview", StringComparison.Ordinal));
        StringAssert.Contains(fsp, "## Salary Viewer");
        StringAssert.Contains(fsp, "<details><summary>Salary Viewer (1 columns)</summary>");
        StringAssert.Contains(fsp, "|1|[account](account.md)|`abiz_salary`|✅|⬜|⬜|");

        var cr = File.ReadAllText(Path.Combine(_tempDir, "ConnectionReferences.md"));
        StringAssert.Contains(cr, "- **Home:** [Home](README.md)");
        Assert.IsFalse(cr.Contains("## Overview", StringComparison.Ordinal));
        StringAssert.Contains(cr, "## Connection References");
        StringAssert.Contains(cr, "<details><summary>Connection References (1)</summary>");
        StringAssert.Contains(cr, "`abiz_sharedcommondataservice`");
        StringAssert.Contains(cr, "`shared_commondataserviceforapps`");
        StringAssert.Contains(cr, "|✅|");

        // 6. README.md links all 6 new files + Entity SVG icon exported & embedded
        Assert.IsTrue(File.Exists(Path.Combine(_tempDir, "icons", "account.svg")));
        StringAssert.Contains(File.ReadAllText(Path.Combine(_tempDir, "account.md")), "<img src=\"icons/account.svg\" width=\"28\" height=\"28\" alt=\"\" /> ");
        var readme = File.ReadAllText(Path.Combine(_tempDir, "README.md"));
        StringAssert.Contains(readme, "<img src=\"icons/account.svg\" width=\"18\" height=\"18\" alt=\"\" /> [Account](account.md)");
        StringAssert.Contains(readme, "[Apps (1)](Apps.md)");
        StringAssert.Contains(readme, "[Web Resources (1)](WebResources.md)");
        StringAssert.Contains(readme, "[Plugin Steps (1)](PluginSteps.md)");
        StringAssert.Contains(readme, "[Reports & Dashboards (3)](ReportsAndDashboards.md)");
        StringAssert.Contains(readme, "[Field Security (1)](FieldSecurityProfiles.md)");
        StringAssert.Contains(readme, "[Connection References (1)](ConnectionReferences.md)");
    }

    [TestMethod]
    public void Run_ErdOptionA_GroupsMultipleLookupsWithLabels_ExcludesNonSolutionTargets_AndShowsStereotypes()
    {
        var bank = MakeSimpleEntity("abiz_bank", "abiz_bank");
        var tx = TestMetadata.Entity("abiz_bank_transaction", "abiz_bank_transaction",
            TestMetadata.String("name", "Name"),
            TestMetadata.Lookup("abiz_source_account_id", "Source", "abiz_bank"),
            TestMetadata.Lookup("abiz_beneficiary_account_id", "Beneficiary", "abiz_bank"),
            TestMetadata.Lookup("abiz_external_id", "External", "externalparty"));
        SetProp(tx, nameof(EntityMetadata.PrimaryIdAttribute), "abiz_bank_transactionid");
        SetProp(tx, nameof(EntityMetadata.PrimaryNameAttribute), "name");
        SetProp(tx, nameof(EntityMetadata.DisplayCollectionName), TestMetadata.Lbl("Transactions"));
        SetProp(tx, nameof(EntityMetadata.CreatedOn), (DateTime?)new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        SetProp(tx, nameof(EntityMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));
        SetProp(tx, nameof(EntityMetadata.OwnershipType), (OwnershipTypes?)OwnershipTypes.UserOwned);
        SetProp(tx, nameof(EntityMetadata.Keys), Array.Empty<EntityKeyMetadata>());
        SetProp(tx, nameof(EntityMetadata.OneToManyRelationships), Array.Empty<OneToManyRelationshipMetadata>());
        SetProp(tx, nameof(EntityMetadata.ManyToManyRelationships), Array.Empty<ManyToManyRelationshipMetadata>());
        SetProp(tx, nameof(EntityMetadata.ManyToOneRelationships), new[]
        {
            new OneToManyRelationshipMetadata { SchemaName = "rel_source", ReferencingEntity = "abiz_bank_transaction", ReferencingAttribute = "abiz_source_account_id", ReferencedEntity = "abiz_bank", ReferencedAttribute = "abiz_bankid" },
            new OneToManyRelationshipMetadata { SchemaName = "rel_beneficiary", ReferencingEntity = "abiz_bank_transaction", ReferencingAttribute = "abiz_beneficiary_account_id", ReferencedEntity = "abiz_bank", ReferencedAttribute = "abiz_bankid" },
            new OneToManyRelationshipMetadata { SchemaName = "rel_external", ReferencingEntity = "abiz_bank_transaction", ReferencingAttribute = "abiz_external_id", ReferencedEntity = "externalparty", ReferencedAttribute = "externalpartyid" }
        });
        foreach (var a in tx.Attributes)
            SetProp(a, nameof(AttributeMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));

        var external = MakeSimpleEntity("externalparty", "ExternalParty");

        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { bank, tx, external } } },
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };
        fake.OnRetrieveMultiple = query =>
        {
            var fetch = ((FetchExpression)query).Query;
            if (fetch.Contains("<entity name=\"solutioncomponent\">") && fetch.Contains("entityid"))
            {
                var e1 = new Entity("solutioncomponent") { ["entity.name"] = new AliasedValue("entity", "name", "abiz_bank") };
                var e2 = new Entity("solutioncomponent") { ["entity.name"] = new AliasedValue("entity", "name", "abiz_bank_transaction") };
                return new EntityCollection(new[] { e1, e2 });
            }
            return new EntityCollection();
        };

        TaskDocumentGenerator.Run(fake.Client, _tempDir, "BankSol", "+7");

        var erd = File.ReadAllText(Path.Combine(_tempDir, "Erd.md"));
        StringAssert.Contains(erd, "direction LR");
        StringAssert.Contains(erd, "<<Custom · User>>");
        StringAssert.Contains(erd, "Abizbanktransaction \"N\" --> \"1\" Abizbank : abiz_beneficiary_account_id, abiz_source_account_id");
        Assert.IsFalse(erd.Contains("ExternalParty", StringComparison.OrdinalIgnoreCase), "Non-solution entity must not appear as an ERD edge target.");
    }

    [TestMethod]
    public void Run_SubcomponentsOnlyEntity_FiltersColumnsKeysRelationshipsFormsViewsAndBusinessRulesToSolution()
    {
        var inSolCustomAttrId = Guid.NewGuid();
        var outSolCustomAttrId = Guid.NewGuid();
        var inSolSystemAttrId = Guid.NewGuid();
        var outSolSystemAttrId = Guid.NewGuid();
        var inSolLookupAttrId = Guid.NewGuid();
        var outSolLookupAttrId = Guid.NewGuid();
        var inSolKeyId = Guid.NewGuid();
        var outSolKeyId = Guid.NewGuid();
        var inSolRelId = Guid.NewGuid();
        var outSolRelId = Guid.NewGuid();
        var inSolFormId = Guid.NewGuid();
        var outSolFormId = Guid.NewGuid();
        var inSolViewId = Guid.NewGuid();
        var outSolViewId = Guid.NewGuid();
        var inSolBrId = Guid.NewGuid();
        var outSolBrId = Guid.NewGuid();

        AttributeMetadata StampAttr(AttributeMetadata a, Guid id, bool isCustom)
        {
            a.MetadataId = id;
            SetProp(a, nameof(AttributeMetadata.IsCustomAttribute), (bool?)isCustom);
            SetProp(a, nameof(AttributeMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));
            SetProp(a, nameof(AttributeMetadata.CreatedOn), (DateTime?)new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            return a;
        }

        var inSolKey = new EntityKeyMetadata { LogicalName = "abiz_emp_key", DisplayName = TestMetadata.Lbl("Employee Key"), KeyAttributes = new[] { "abiz_employee_code" } };
        inSolKey.MetadataId = inSolKeyId;
        var outSolKey = new EntityKeyMetadata { LogicalName = "oob_noise_key", DisplayName = TestMetadata.Lbl("OOB Key"), KeyAttributes = new[] { "telephone1" } };
        outSolKey.MetadataId = outSolKeyId;

        var inSolRel = new OneToManyRelationshipMetadata { SchemaName = "abiz_contact_position", ReferencingEntity = "contact", ReferencingAttribute = "abiz_position_id", ReferencedEntity = "abiz_position", ReferencedAttribute = "abiz_positionid" };
        inSolRel.MetadataId = inSolRelId;
        SetProp(inSolRel, nameof(RelationshipMetadataBase.IsCustomRelationship), (bool?)true);

        var outSolRel = new OneToManyRelationshipMetadata { SchemaName = "msa_contact_noise", ReferencingEntity = "contact", ReferencingAttribute = "msa_managingpartnerid", ReferencedEntity = "abiz_position", ReferencedAttribute = "abiz_positionid" };
        outSolRel.MetadataId = outSolRelId;
        SetProp(outSolRel, nameof(RelationshipMetadataBase.IsCustomRelationship), (bool?)true);

        // Relationship owned by include-all entity 'abiz_bank' pointing to 'contact' (no explicit componenttype=10 row needed)
        var ownedByIncludeAllRel = new OneToManyRelationshipMetadata { SchemaName = "abiz_bank_contact_emp", ReferencingEntity = "abiz_bank", ReferencingAttribute = "abiz_employee_id", ReferencedEntity = "contact", ReferencedAttribute = "contactid" };
        ownedByIncludeAllRel.MetadataId = Guid.NewGuid();
        SetProp(ownedByIncludeAllRel, nameof(RelationshipMetadataBase.IsCustomRelationship), (bool?)true);

        var contact = TestMetadata.Entity("contact", "Contact",
            StampAttr(TestMetadata.String("fullname", "Full Name"), Guid.NewGuid(), isCustom: false),
            StampAttr(TestMetadata.String("abiz_employee_code", "Employee Code"), inSolCustomAttrId, isCustom: true),
            StampAttr(TestMetadata.String("adx_portal_noise", "Portal Noise"), outSolCustomAttrId, isCustom: true),
            StampAttr(TestMetadata.String("emailaddress1", "Email"), inSolSystemAttrId, isCustom: false),
            StampAttr(TestMetadata.String("telephone1", "Phone"), outSolSystemAttrId, isCustom: false),
            StampAttr(TestMetadata.Lookup("abiz_position_id", "Position", "abiz_position"), inSolLookupAttrId, isCustom: true),
            StampAttr(TestMetadata.Lookup("msa_managingpartnerid", "Managing Partner", "abiz_position"), outSolLookupAttrId, isCustom: true));
        SetProp(contact, nameof(EntityMetadata.IsCustomEntity), (bool?)false);
        SetProp(contact, nameof(EntityMetadata.PrimaryIdAttribute), "contactid");
        SetProp(contact, nameof(EntityMetadata.PrimaryNameAttribute), "fullname");
        SetProp(contact, nameof(EntityMetadata.DisplayCollectionName), TestMetadata.Lbl("Contacts"));
        SetProp(contact, nameof(EntityMetadata.CreatedOn), (DateTime?)new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        SetProp(contact, nameof(EntityMetadata.ModifiedOn), (DateTime?)new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));
        SetProp(contact, nameof(EntityMetadata.OwnershipType), (OwnershipTypes?)OwnershipTypes.UserOwned);
        SetProp(contact, nameof(EntityMetadata.Keys), new[] { inSolKey, outSolKey });
        SetProp(contact, nameof(EntityMetadata.OneToManyRelationships), new[] { ownedByIncludeAllRel });
        SetProp(contact, nameof(EntityMetadata.ManyToOneRelationships), new[] { inSolRel, outSolRel });
        SetProp(contact, nameof(EntityMetadata.ManyToManyRelationships), Array.Empty<ManyToManyRelationshipMetadata>());

        var bank = MakeSimpleEntity("abiz_bank", "abiz_bank");
        var pos = MakeSimpleEntity("abiz_position", "abiz_position");

        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { contact, bank, pos } } },
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };

        fake.OnRetrieveMultiple = query =>
        {
            var fetch = ((FetchExpression)query).Query;
            if (fetch.Contains("<entity name=\"solutioncomponent\">") && fetch.Contains("entityid"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("solutioncomponent") { ["entity.name"] = new AliasedValue("entity", "name", "contact"), ["rootcomponentbehavior"] = new OptionSetValue(1) },
                    new Entity("solutioncomponent") { ["entity.name"] = new AliasedValue("entity", "name", "abiz_bank"), ["rootcomponentbehavior"] = new OptionSetValue(0) },
                    new Entity("solutioncomponent") { ["entity.name"] = new AliasedValue("entity", "name", "abiz_position"), ["rootcomponentbehavior"] = new OptionSetValue(0) }
                });
            }
            if (fetch.Contains("<entity name=\"solutioncomponent\">") && fetch.Contains("<value>60</value>"))
            {
                Entity Sub(int type, Guid id) => new Entity("solutioncomponent") { ["componenttype"] = new OptionSetValue(type), ["objectid"] = id };
                return new EntityCollection(new[]
                {
                    Sub(2, inSolCustomAttrId),
                    Sub(2, inSolSystemAttrId),
                    Sub(2, inSolLookupAttrId),
                    Sub(10, inSolRelId),
                    Sub(14, inSolKeyId),
                    Sub(60, inSolFormId),
                    Sub(26, inSolViewId),
                    Sub(29, inSolBrId)
                });
            }
            if (fetch.Contains("<entity name=\"systemform\">"))
            {
                var f1 = new Entity("systemform", inSolFormId) { ["formid"] = inSolFormId, ["name"] = "Employee Main", ["objecttypecode"] = "contact" };
                f1.FormattedValues["type"] = "Main";
                var f2 = new Entity("systemform", outSolFormId) { ["formid"] = outSolFormId, ["name"] = "OOB Portal Form", ["objecttypecode"] = "contact" };
                f2.FormattedValues["type"] = "Main";
                return new EntityCollection(new[] { f1, f2 });
            }
            if (fetch.Contains("<entity name=\"savedquery\">"))
            {
                return new EntityCollection(new[]
                {
                    new Entity("savedquery", inSolViewId) { ["savedqueryid"] = inSolViewId, ["name"] = "Active Employees", ["returnedtypecode"] = "contact", ["isdefault"] = true },
                    new Entity("savedquery", outSolViewId) { ["savedqueryid"] = outSolViewId, ["name"] = "OOB Portal View", ["returnedtypecode"] = "contact", ["isdefault"] = false }
                });
            }
            if (fetch.Contains("<entity name=\"workflow\">") && fetch.Contains("value=\"2\""))
            {
                var br1 = new Entity("workflow", inSolBrId) { ["workflowid"] = inSolBrId, ["name"] = "Employee Rule", ["primaryentity"] = "contact" };
                br1.FormattedValues["statuscode"] = "Activated";
                br1.FormattedValues["scope"] = "Entity";
                var br2 = new Entity("workflow", outSolBrId) { ["workflowid"] = outSolBrId, ["name"] = "OOB Portal Rule", ["primaryentity"] = "contact" };
                br2.FormattedValues["statuscode"] = "Activated";
                br2.FormattedValues["scope"] = "Entity";
                return new EntityCollection(new[] { br1, br2 });
            }
            return new EntityCollection();
        };

        TaskDocumentGenerator.Run(fake.Client, _tempDir, "UnionHub", "+7");

        var contactMd = File.ReadAllText(Path.Combine(_tempDir, "contact.md"));
        var erdMd = File.ReadAllText(Path.Combine(_tempDir, "Erd.md"));
        var bankMd = File.ReadAllText(Path.Combine(_tempDir, "abiz_bank.md"));

        // In-solution subcomponents MUST appear on contact.md
        StringAssert.Contains(contactMd, "abiz_employee_code");
        StringAssert.Contains(contactMd, "emailaddress1");
        StringAssert.Contains(contactMd, "abiz_position_id");
        StringAssert.Contains(contactMd, "abiz_emp_key");
        StringAssert.Contains(contactMd, "abiz_contact_position");
        StringAssert.Contains(contactMd, "abiz_bank_contact_emp");
        StringAssert.Contains(contactMd, "Employee Main");
        StringAssert.Contains(contactMd, "Active Employees");
        StringAssert.Contains(contactMd, "Employee Rule");
        StringAssert.Contains(contactMd, "[Custom (2)](#custom-columns)");
        StringAssert.Contains(contactMd, "[System (1)](#system-columns)");
        StringAssert.Contains(contactMd, "[Keys (1)](#keys)");
        StringAssert.Contains(contactMd, "[Forms (1)](#forms)");
        StringAssert.Contains(contactMd, "[Views (1)](#views)");
        StringAssert.Contains(contactMd, "[Business Rules (1)](#business-rules)");

        // Out-of-solution noise MUST NOT appear on contact.md or Erd.md
        Assert.IsFalse(contactMd.Contains("adx_portal_noise", StringComparison.Ordinal));
        Assert.IsFalse(contactMd.Contains("telephone1", StringComparison.Ordinal));
        Assert.IsFalse(contactMd.Contains("msa_managingpartnerid", StringComparison.Ordinal));
        Assert.IsFalse(contactMd.Contains("oob_noise_key", StringComparison.Ordinal));
        Assert.IsFalse(contactMd.Contains("msa_contact_noise", StringComparison.Ordinal));
        Assert.IsFalse(contactMd.Contains("OOB Portal Form", StringComparison.Ordinal));
        Assert.IsFalse(contactMd.Contains("OOB Portal View", StringComparison.Ordinal));
        Assert.IsFalse(contactMd.Contains("OOB Portal Rule", StringComparison.Ordinal));

        StringAssert.Contains(erdMd, "+Lookup: abiz_position_id");
        Assert.IsFalse(erdMd.Contains("msa_managingpartnerid", StringComparison.Ordinal));

        // Include-all custom entity (rootcomponentbehavior = 0) still includes all its attributes
        StringAssert.Contains(bankMd, "name");
    }
}
