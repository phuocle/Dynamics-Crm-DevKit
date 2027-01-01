#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool;

[TestClass]
public sealed class Wave2Phase1IntelligenceTests
{
    private sealed class MultiEnvResolver : IMcpConnectionResolver
    {
        private readonly Dictionary<string, ConnectionBundle> _bundles;
        public string StartupEnvId { get; }

        public MultiEnvResolver(string startupEnvId, Dictionary<string, ConnectionBundle> bundles)
        {
            StartupEnvId = startupEnvId;
            _bundles = new Dictionary<string, ConnectionBundle>(bundles, StringComparer.OrdinalIgnoreCase);
        }

        public Task<ConnectionBundle> ResolveAsync(string env, CancellationToken cancellationToken)
        {
            var key = string.IsNullOrWhiteSpace(env) ? StartupEnvId : env.Trim();
            if (_bundles.TryGetValue(key, out var bundle))
                return Task.FromResult(bundle);
            throw new McpConnectionSelectionException($"Environment '{key}' not found.", "Check .env", new { key });
        }

        public IReadOnlyList<ConnectionGroupInfo> ListGroups() =>
            _bundles.Select(kv => new ConnectionGroupInfo
            {
                Env = kv.Key,
                Alias = kv.Value.EnvAlias,
                IsStartupDefault = string.Equals(kv.Key, StartupEnvId, StringComparison.OrdinalIgnoreCase),
                Connected = true
            }).ToList();

        public IDisposable BeginInvocation() => new NoopDisposable();
        private sealed class NoopDisposable : IDisposable { public void Dispose() { } }
    }

    private static ConnectionBundle Bundle(string envId, FakeSdkClient fake) =>
        new(envId, fake.Client, dryRun: false, impersonating: null,
            fake.Client, fake.Client, null!, null!, new MetadataService(fake.Client), dispose: null)
        {
            EnvAlias = envId
        };

    private static JsonElement Payload(CallToolResult result)
    {
        Assert.IsFalse(result.IsError == true, $"Expected success but got error: {Text(result)}");
        Assert.IsNotNull(result.StructuredContent);
        return result.StructuredContent!.Value;
    }

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static EntityMetadata BuildEntity(
        string logicalName,
        string displayName,
        AttributeMetadata[] attributes,
        EntityKeyMetadata[]? keys = null,
        OneToManyRelationshipMetadata[]? oneToMany = null,
        OneToManyRelationshipMetadata[]? manyToOne = null)
    {
        var meta = new EntityMetadata
        {
            LogicalName = logicalName,
            SchemaName = logicalName,
            DisplayName = new Label(displayName, 1033),
            MetadataId = Guid.NewGuid()
        };
        SetPrivateProperty(meta, nameof(EntityMetadata.Attributes), attributes);
        if (keys != null) SetPrivateProperty(meta, nameof(EntityMetadata.Keys), keys);
        if (oneToMany != null) SetPrivateProperty(meta, nameof(EntityMetadata.OneToManyRelationships), oneToMany);
        if (manyToOne != null) SetPrivateProperty(meta, nameof(EntityMetadata.ManyToOneRelationships), manyToOne);
        return meta;
    }

    private static void SetPrivateProperty(object target, string propertyName, object value)
    {
        var prop = target.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        prop!.SetValue(target, value);
    }

    // ── WU2-01: Impact Analysis ──────────────────────────────────────────────

    [TestMethod]
    public async Task WU2_01_ImpactAnalysis_ColumnScope_FindsFormsViewsFormulasPluginsWorkflowsKeysAndDeps()
    {
        using var fake = new FakeSdkClient();
        var priceAttr = new MoneyAttributeMetadata
        {
            LogicalName = "cr_price",
            SchemaName = "cr_Price",
            DisplayName = new Label("Price", 1033),
            MetadataId = Guid.NewGuid()
        };
        var totalFormula = new MoneyAttributeMetadata
        {
            LogicalName = "cr_total",
            SchemaName = "cr_Total",
            DisplayName = new Label("Total", 1033),
            SourceType = 3,
            FormulaDefinition = "cr_price * 2",
            MetadataId = Guid.NewGuid()
        };
        var key = new EntityKeyMetadata
        {
            LogicalName = "cr_price_key",
            SchemaName = "cr_PriceKey",
            KeyAttributes = ["cr_price"]
        };
        var accountMeta = BuildEntity("account", "Account", [priceAttr, totalFormula], keys: [key]);

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = new ParameterCollection { ["EntityMetadata"] = new[] { accountMeta } }
            },
            RetrieveEntityRequest => new RetrieveEntityResponse
            {
                Results = new ParameterCollection { ["EntityMetadata"] = accountMeta }
            },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse
            {
                Results = new ParameterCollection
                {
                    ["EntityCollection"] = new EntityCollection(new[]
                    {
                        new Entity("dependency", Guid.NewGuid())
                        {
                            ["dependentcomponenttype"] = new OptionSetValue(60),
                            ["dependentcomponentobjectid"] = Guid.NewGuid()
                        }
                    })
                }
            },
            _ => throw new NotSupportedException(req.RequestName)
        };

        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            return qe.EntityName switch
            {
                "systemform" => new EntityCollection(new[]
                {
                    new Entity("systemform", Guid.NewGuid())
                    {
                        ["name"] = "Account Main",
                        ["type"] = new OptionSetValue(2),
                        ["formxml"] = "<form><tabs><tab><columns><column><sections><section><rows><row><cell><control id='cr_price' datafieldname='cr_price' /></cell></row></rows></section></sections></column></columns></tab></tabs><events><event name='onchange' attribute='cr_price' /></events></form>"
                    }
                }),
                "savedquery" => new EntityCollection(new[]
                {
                    new Entity("savedquery", Guid.NewGuid())
                    {
                        ["name"] = "Active Accounts",
                        ["querytype"] = 0,
                        ["layoutxml"] = "<grid><row><cell name='cr_price' width='100' /></row></grid>",
                        ["fetchxml"] = "<fetch><entity name='account'><filter><condition attribute='cr_price' operator='gt' value='0' /></filter></entity></fetch>"
                    }
                }),
                "savedqueryvisualization" => new EntityCollection(new[]
                {
                    new Entity("savedqueryvisualization", Guid.NewGuid())
                    {
                        ["name"] = "Price Chart",
                        ["datadescription"] = "<datadescription><fetch><entity name='account'><attribute name='cr_price' /></entity></fetch></datadescription>"
                    }
                }),
                "sdkmessageprocessingstep" => new EntityCollection(new[]
                {
                    new Entity("sdkmessageprocessingstep", Guid.NewGuid())
                    {
                        ["name"] = "Account Update Plugin",
                        ["filteringattributes"] = "name,cr_price",
                        ["stage"] = new OptionSetValue(20),
                        ["mode"] = new OptionSetValue(0),
                        ["statecode"] = new OptionSetValue(0),
                        ["msg.name"] = new AliasedValue("sdkmessage", "name", "Update")
                    }
                }),
                "workflow" => new EntityCollection(new[]
                {
                    new Entity("workflow", Guid.NewGuid())
                    {
                        ["name"] = "Price Sync Rule",
                        ["category"] = new OptionSetValue(2),
                        ["statecode"] = new OptionSetValue(1),
                        ["triggeronupdateattributelist"] = "cr_price",
                        ["xaml"] = "<Activity Attribute=\"cr_price\" />"
                    }
                }),
                _ => new EntityCollection()
            };
        };

        var resolver = new MultiEnvResolver("DEV", new Dictionary<string, ConnectionBundle> { ["DEV"] = Bundle("DEV", fake) });
        var tool = new InspectMetadataTool(resolver);

        var result = await tool.InvokeAsync(resource: "impact", name: "account", filter: "cr_price");
        var root = Payload(result);

        Assert.AreEqual("column", root.GetProperty("scope").GetString());
        Assert.AreEqual("account", root.GetProperty("table").GetString());
        Assert.AreEqual("cr_price", root.GetProperty("column").GetString());
        Assert.AreEqual("high", root.GetProperty("riskSummary").GetProperty("level").GetString());
        Assert.AreEqual(1, root.GetProperty("forms").GetArrayLength());
        Assert.AreEqual(1, root.GetProperty("views").GetArrayLength());
        Assert.AreEqual(1, root.GetProperty("charts").GetArrayLength());
        Assert.AreEqual(1, root.GetProperty("formulas").GetArrayLength());
        Assert.AreEqual(1, root.GetProperty("plugins").GetArrayLength());
        Assert.AreEqual(1, root.GetProperty("automations").GetArrayLength());
        Assert.AreEqual(1, root.GetProperty("schema").GetProperty("alternateKeys").GetArrayLength());
        Assert.AreEqual(1, root.GetProperty("sdkDependencies").GetArrayLength());
    }

    [TestMethod]
    public async Task WU2_01_ImpactAnalysis_MissingEntityName_ReturnsError()
    {
        using var fake = new FakeSdkClient();
        var resolver = new MultiEnvResolver("DEV", new Dictionary<string, ConnectionBundle> { ["DEV"] = Bundle("DEV", fake) });
        var tool = new InspectMetadataTool(resolver);

        var result = await tool.InvokeAsync(resource: "impact", name: "");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "name");
    }

    // ── WU2-02: Cross-Env Diff ───────────────────────────────────────────────

    [TestMethod]
    public async Task WU2_02_CrossEnvDiff_TableScope_DetectsAddedRemovedAndChangedColumns()
    {
        using var devFake = new FakeSdkClient();
        using var uatFake = new FakeSdkClient();

        var devMeta = BuildEntity("account", "Account",
        [
            new StringAttributeMetadata { LogicalName = "name", MaxLength = 200 },
            new StringAttributeMetadata { LogicalName = "cr_dev_only", MaxLength = 100 }
        ]);
        var uatMeta = BuildEntity("account", "Account",
        [
            new StringAttributeMetadata { LogicalName = "name", MaxLength = 100 },
            new StringAttributeMetadata { LogicalName = "cr_uat_only", MaxLength = 100 }
        ]);

        devFake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = new ParameterCollection { ["EntityMetadata"] = new[] { devMeta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = devMeta } },
            _ => throw new NotSupportedException(req.RequestName)
        };
        uatFake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = new ParameterCollection { ["EntityMetadata"] = new[] { uatMeta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = uatMeta } },
            _ => throw new NotSupportedException(req.RequestName)
        };

        var resolver = new MultiEnvResolver("DEV", new Dictionary<string, ConnectionBundle>
        {
            ["DEV"] = Bundle("DEV", devFake),
            ["UAT"] = Bundle("UAT", uatFake)
        });
        var tool = new InspectMetadataTool(resolver);

        var opts = JsonNode.Parse("""{"compare_env":"UAT","scope":"table"}""")!.AsObject();
        var result = await tool.InvokeAsync(resource: "env_diff", name: "account", options: opts);
        var root = Payload(result);

        Assert.AreEqual("table", root.GetProperty("scope").GetString());
        var cols = root.GetProperty("columns");
        Assert.AreEqual(1, cols.GetProperty("onlyInSource").GetArrayLength());
        Assert.AreEqual("cr_dev_only", cols.GetProperty("onlyInSource")[0].GetProperty("logicalName").GetString());
        Assert.AreEqual(1, cols.GetProperty("onlyInCompare").GetArrayLength());
        Assert.AreEqual("cr_uat_only", cols.GetProperty("onlyInCompare")[0].GetProperty("logicalName").GetString());
        Assert.AreEqual(1, cols.GetProperty("changed").GetArrayLength());
        Assert.AreEqual("name", cols.GetProperty("changed")[0].GetProperty("logicalName").GetString());
    }

    [TestMethod]
    public async Task WU2_02_CrossEnvDiff_SolutionScope_DetectsDeltaAndActiveLayers()
    {
        using var devFake = new FakeSdkClient();
        using var uatFake = new FakeSdkClient();
        var solDevId = Guid.NewGuid();
        var solUatId = Guid.NewGuid();
        var sharedCompId = Guid.NewGuid();
        var devOnlyCompId = Guid.NewGuid();

        devFake.OnRetrieveMultiple = q => ((QueryExpression)q).EntityName switch
        {
            "solution" => new EntityCollection(new[]
            {
                new Entity("solution", solDevId) { ["uniquename"] = "CoreSol", ["version"] = "1.2.0.0", ["ismanaged"] = false }
            }),
            "solutioncomponent" => new EntityCollection(new[]
            {
                new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(61), ["objectid"] = sharedCompId },
                new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(61), ["objectid"] = devOnlyCompId }
            }),
            _ => new EntityCollection()
        };

        uatFake.OnRetrieveMultiple = q => ((QueryExpression)q).EntityName switch
        {
            "solution" => new EntityCollection(new[]
            {
                new Entity("solution", solUatId) { ["uniquename"] = "CoreSol", ["version"] = "1.1.0.0", ["ismanaged"] = true }
            }),
            "solutioncomponent" => new EntityCollection(new[]
            {
                new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(61), ["objectid"] = sharedCompId }
            }),
            "msdyn_componentlayer" => new EntityCollection(new[]
            {
                new Entity("msdyn_componentlayer", Guid.NewGuid()) { ["msdyn_order"] = 2, ["msdyn_solutionname"] = "Active" },
                new Entity("msdyn_componentlayer", Guid.NewGuid()) { ["msdyn_order"] = 1, ["msdyn_solutionname"] = "CoreSol" }
            }),
            _ => new EntityCollection()
        };

        var resolver = new MultiEnvResolver("DEV", new Dictionary<string, ConnectionBundle>
        {
            ["DEV"] = Bundle("DEV", devFake),
            ["UAT"] = Bundle("UAT", uatFake)
        });
        var tool = new InspectMetadataTool(resolver);

        var opts = JsonNode.Parse("""{"compare_env":"UAT","scope":"solution","include_active_layers":true}""")!.AsObject();
        var result = await tool.InvokeAsync(resource: "env_diff", name: "CoreSol", options: opts);
        var root = Payload(result);

        Assert.IsFalse(root.GetProperty("versionMatches").GetBoolean());
        Assert.AreEqual(1, root.GetProperty("onlyInSourceCount").GetInt32());
        Assert.AreEqual(0, root.GetProperty("onlyInTargetCount").GetInt32());
        Assert.AreEqual(1, root.GetProperty("targetActiveLayersCount").GetInt32());
    }

    [TestMethod]
    public async Task WU2_02_CrossEnvDiff_SameEnv_ReturnsError()
    {
        using var devFake = new FakeSdkClient();
        var resolver = new MultiEnvResolver("DEV", new Dictionary<string, ConnectionBundle> { ["DEV"] = Bundle("DEV", devFake) });
        var tool = new InspectMetadataTool(resolver);

        var opts = JsonNode.Parse("""{"compare_env":"DEV","scope":"env_vars"}""")!.AsObject();
        var result = await tool.InvokeAsync(resource: "env_diff", options: opts);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "same connection");
    }

    // ── WU2-03: Effective User Privileges & Role Diff ────────────────────────

    [TestMethod]
    public async Task WU2_03_RoleDiagnostics_EffectivePrivileges_MergesDirectAndTeamRolesToMaxDepth()
    {
        using var fake = new FakeSdkClient();
        var userId = Guid.NewGuid();
        var directRoleId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var teamRoleId = Guid.NewGuid();

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = new ParameterCollection { ["EntityMetadata"] = new[] { BuildEntity("account", "Account", []) } }
            },
            _ => throw new NotSupportedException(req.RequestName)
        };

        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "systemuser")
                return new EntityCollection(new[]
                {
                    new Entity("systemuser", userId) { ["fullname"] = "Alice", ["internalemailaddress"] = "alice@contoso.com" }
                });
            if (qe.EntityName == "role")
            {
                var linkEntity = qe.LinkEntities.FirstOrDefault()?.LinkToEntityName;
                if (linkEntity == "systemuserroles")
                    return new EntityCollection(new[] { new Entity("role", directRoleId) { ["name"] = "Basic Sales" } });
                if (linkEntity == "teamroles")
                    return new EntityCollection(new[] { new Entity("role", teamRoleId) { ["name"] = "Org Reader" } });
            }
            if (qe.EntityName == "team")
                return new EntityCollection(new[] { new Entity("team", teamId) { ["name"] = "APAC Team" } });
            if (qe.EntityName == "roleprivileges")
            {
                var roleCond = (Guid)qe.Criteria.Conditions.First(c => c.AttributeName == "roleid").Values[0];
                if (roleCond == directRoleId)
                    return new EntityCollection(new[]
                    {
                        new Entity("roleprivileges", Guid.NewGuid()) { ["privilegedepthmask"] = 1, ["p.name"] = new AliasedValue("privilege", "name", "prvReadAccount") },
                        new Entity("roleprivileges", Guid.NewGuid()) { ["privilegedepthmask"] = 2, ["p.name"] = new AliasedValue("privilege", "name", "prvWriteAccount") }
                    });
                if (roleCond == teamRoleId)
                    return new EntityCollection(new[]
                    {
                        new Entity("roleprivileges", Guid.NewGuid()) { ["privilegedepthmask"] = 8, ["p.name"] = new AliasedValue("privilege", "name", "prvReadAccount") }
                    });
            }
            return new EntityCollection();
        };

        var resolver = new MultiEnvResolver("DEV", new Dictionary<string, ConnectionBundle> { ["DEV"] = Bundle("DEV", fake) });
        var tool = new ManageAdminTool(resolver);

        var result = await tool.InvokeAsync(resource: "role", action: "effective_privileges", target: "alice@contoso.com", entity_name: "account");
        var root = Payload(result);

        Assert.AreEqual(2, root.GetProperty("effectivePrivilegeCount").GetInt32());
        var privs = root.GetProperty("privileges").EnumerateArray().ToList();
        var readPriv = privs.Single(p => p.GetProperty("privilege").GetString() == "prvReadAccount");
        Assert.AreEqual("Organization", readPriv.GetProperty("maxDepth").GetString());
        Assert.AreEqual("Team(APAC Team): Org Reader", readPriv.GetProperty("grantedBy")[0].GetString());
    }

    [TestMethod]
    public async Task WU2_03_RoleDiagnostics_Compare_ReportsDiffs()
    {
        using var fake = new FakeSdkClient();
        var roleAId = Guid.NewGuid();
        var roleBId = Guid.NewGuid();

        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "role")
            {
                var nameVal = qe.Criteria.Conditions.First(c => c.AttributeName == "name").Values[0]?.ToString();
                if (nameVal == "RoleA") return new EntityCollection(new[] { new Entity("role", roleAId) { ["name"] = "RoleA" } });
                if (nameVal == "RoleB") return new EntityCollection(new[] { new Entity("role", roleBId) { ["name"] = "RoleB" } });
            }
            if (qe.EntityName == "roleprivileges")
            {
                var roleCond = (Guid)qe.Criteria.Conditions.First(c => c.AttributeName == "roleid").Values[0];
                if (roleCond == roleAId)
                    return new EntityCollection(new[]
                    {
                        new Entity("roleprivileges", Guid.NewGuid()) { ["privilegedepthmask"] = 1, ["p.name"] = new AliasedValue("privilege", "name", "prvReadAccount") },
                        new Entity("roleprivileges", Guid.NewGuid()) { ["privilegedepthmask"] = 2, ["p.name"] = new AliasedValue("privilege", "name", "prvDeleteAccount") }
                    });
                if (roleCond == roleBId)
                    return new EntityCollection(new[]
                    {
                        new Entity("roleprivileges", Guid.NewGuid()) { ["privilegedepthmask"] = 8, ["p.name"] = new AliasedValue("privilege", "name", "prvReadAccount") },
                        new Entity("roleprivileges", Guid.NewGuid()) { ["privilegedepthmask"] = 4, ["p.name"] = new AliasedValue("privilege", "name", "prvShareAccount") }
                    });
            }
            return new EntityCollection();
        };

        var resolver = new MultiEnvResolver("DEV", new Dictionary<string, ConnectionBundle> { ["DEV"] = Bundle("DEV", fake) });
        var tool = new ManageAdminTool(resolver);

        var payload = JsonNode.Parse("""{"compare_role":"RoleB"}""")!.AsObject();
        var result = await tool.InvokeAsync(resource: "role", action: "compare", target: "RoleA", payload: payload);
        var root = Payload(result);

        Assert.AreEqual(1, root.GetProperty("onlyInRoleACount").GetInt32());
        Assert.AreEqual(1, root.GetProperty("onlyInRoleBCount").GetInt32());
        Assert.AreEqual(1, root.GetProperty("depthChangedCount").GetInt32());
        Assert.AreEqual("User", root.GetProperty("depthChanged")[0].GetProperty("roleADepth").GetString());
        Assert.AreEqual("Organization", root.GetProperty("depthChanged")[0].GetProperty("roleBDepth").GetString());
    }

    // ── WU2-04: Pre-Release Health Check ─────────────────────────────────────

    [TestMethod]
    public async Task WU2_04_HealthCheck_ReportsActiveLayersMissingDepsUnfilteredPluginsEmptyEnvVarsAndAudit()
    {
        using var fake = new FakeSdkClient();
        var solId = Guid.NewGuid();
        var compId = Guid.NewGuid();

        fake.OnExecute = req => req switch
        {
            RetrieveMissingDependenciesRequest => new RetrieveMissingDependenciesResponse
            {
                Results = new ParameterCollection
                {
                    ["EntityCollection"] = new EntityCollection(new[]
                    {
                        new Entity("dependency", Guid.NewGuid())
                        {
                            ["requiredcomponenttype"] = new OptionSetValue(1),
                            ["requiredcomponentschemaname"] = "cr_missingtable",
                            ["dependentcomponentschemaname"] = "cr_mainform"
                        }
                    })
                }
            },
            _ => throw new NotSupportedException(req.RequestName)
        };

        fake.OnRetrieveMultiple = q => ((QueryExpression)q).EntityName switch
        {
            "solution" => new EntityCollection(new[]
            {
                new Entity("solution", solId) { ["uniquename"] = "ReleaseSol", ["ismanaged"] = true }
            }),
            "solutioncomponent" => new EntityCollection(new[]
            {
                new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(61), ["objectid"] = compId }
            }),
            "msdyn_componentlayer" => new EntityCollection(new[]
            {
                new Entity("msdyn_componentlayer", Guid.NewGuid()) { ["msdyn_order"] = 2, ["msdyn_solutionname"] = "Active" }
            }),
            "sdkmessageprocessingstep" => new EntityCollection(new[]
            {
                new Entity("sdkmessageprocessingstep", Guid.NewGuid())
                {
                    ["name"] = "Unfiltered Update Step",
                    ["filteringattributes"] = "",
                    ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "account")
                }
            }),
            "environmentvariabledefinition" => new EntityCollection(new[]
            {
                new Entity("environmentvariabledefinition", Guid.NewGuid())
                {
                    ["schemaname"] = "cr_api_url",
                    ["displayname"] = "API URL",
                    ["defaultvalue"] = ""
                }
            }),
            "environmentvariablevalue" => new EntityCollection(),
            "organization" => new EntityCollection(new[]
            {
                new Entity("organization", Guid.NewGuid()) { ["isauditenabled"] = false }
            }),
            "plugintracelog" => new EntityCollection(new[]
            {
                new Entity("plugintracelog", Guid.NewGuid()) { ["exceptiondetails"] = "NullReferenceException" }
            }),
            _ => new EntityCollection()
        };

        var resolver = new MultiEnvResolver("DEV", new Dictionary<string, ConnectionBundle> { ["DEV"] = Bundle("DEV", fake) });
        var tool = new InspectDiagnosticsTool(resolver);

        var opts = JsonNode.Parse("""{"solution_name":"ReleaseSol"}""")!.AsObject();
        var result = await tool.InvokeAsync(resource: "health_check", options: opts);
        var root = Payload(result);

        Assert.AreEqual("critical", root.GetProperty("healthStatus").GetString());
        Assert.AreEqual(2, root.GetProperty("counts").GetProperty("errors").GetInt32()); // active layer (managed) + missing dep
        Assert.AreEqual(4, root.GetProperty("counts").GetProperty("warnings").GetInt32()); // unfiltered plugin + empty env var + audit disabled + trace exception

        // Verify severity_filter='error'
        var errOpts = JsonNode.Parse("""{"solution_name":"ReleaseSol","severity_filter":"error"}""")!.AsObject();
        var errResult = await tool.InvokeAsync(resource: "health_check", options: errOpts);
        var errRoot = Payload(errResult);
        Assert.AreEqual(2, errRoot.GetProperty("findings").GetArrayLength());
    }
}
