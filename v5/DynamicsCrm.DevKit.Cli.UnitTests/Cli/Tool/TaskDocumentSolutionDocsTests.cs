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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.ToolCommands;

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

        TaskDocumentGenerator.Run(fake.Client, outDir, "UnionHub", "+7", "github", codeDir, null, null, null, cleanOrphans: true);

        // Orphan cleaned, manual preserved
        Assert.IsFalse(File.Exists(orphanFile), "Stale DevKit-generated orphan must be removed with cleanOrphans=true.");
        Assert.IsTrue(File.Exists(manualFile), "Manual notes must never be removed.");

        // 1. Automations.md
        var automationsPath = Path.Combine(outDir, "Automations.md");
        Assert.IsTrue(File.Exists(automationsPath));
        var automations = File.ReadAllText(automationsPath);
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
        StringAssert.Contains(roles, "## Union Hub Admin");
        StringAssert.Contains(roles, "|[account](account.md)|🌐|🌐|🏢|👤|—|—|—|—|");

        // 4. CustomApis.md
        var apisPath = Path.Combine(outDir, "CustomApis.md");
        Assert.IsTrue(File.Exists(apisPath));
        var apis = File.ReadAllText(apisPath);
        StringAssert.Contains(apis, "`abiz_CalculateFee`");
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
}
