#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageEnvironmentVariable;

[TestClass]
public sealed class ManageEnvironmentVariableAdvancedOptionsTests
{
    private sealed class EnvInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://envvar-adv.example.invalid");
        public string ConnectedOrgFriendlyName => "EnvVar Adv";
        public string ConnectedOrgUniqueName => "envvaradv";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "env-adv";
    }

    private sealed class SingleResolver(ConnectionBundle bundle) : IMcpConnectionResolver
    {
        public string StartupEnvId => bundle.EnvFolderName;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token) => Task.FromResult(bundle);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }

    private sealed class DualResolver(Dictionary<string, ConnectionBundle> map) : IMcpConnectionResolver
    {
        public string StartupEnvId => "src";
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token)
            => Task.FromResult(map[string.IsNullOrEmpty(env) ? "src" : env]);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }

    private static (ManageAdminTool Tool, FakeSdkClient Fake, List<Entity> Created, List<Entity> Updated, List<(string Entity, Guid Id)> Deleted)
        CreateAdminTool(bool dryRun = false, string? workspaceFolder = null, List<Entity>? defs = null, List<Entity>? vals = null)
    {
        var fake = new FakeSdkClient();
        var created = new List<Entity>();
        var updated = new List<Entity>();
        var deleted = new List<(string, Guid)>();
        var defList = defs ?? new List<Entity>();
        var valList = vals ?? new List<Entity>();

        var pubId = Guid.NewGuid();
        var solId = Guid.NewGuid();
        var pub = new Entity("publisher", pubId) { ["uniquename"] = "devkitpub", ["customizationprefix"] = "devkit" };
        var sol = new Entity("solution", solId)
        {
            ["uniquename"] = "DevKit",
            ["friendlyname"] = "DevKit Solution",
            ["ismanaged"] = false,
            ["publisherid"] = new EntityReference("publisher", pubId)
        };

        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "publisher") return pub;
            if (entityName == "solution") return sol;
            return defList.First(d => d.Id == id);
        };

        fake.OnRetrieveMultiple = query =>
        {
            if (query is FetchExpression fe)
            {
                if (fe.Query.Contains("environmentvariabledefinition"))
                    return new EntityCollection(defList);
                return new EntityCollection();
            }
            if (query is QueryExpression qe)
            {
                if (qe.EntityName == "solution") return new EntityCollection([sol]);
                if (qe.EntityName == "publisher") return new EntityCollection([pub]);
                if (qe.EntityName == "environmentvariabledefinition")
                {
                    var rows = defList.AsEnumerable();
                    foreach (var cond in qe.Criteria.Conditions)
                    {
                        if (cond.Operator == ConditionOperator.Equal && cond.Values.Count > 0)
                        {
                            var expected = cond.Values[0]?.ToString() ?? "";
                            rows = rows.Where(r => string.Equals(r.GetAttributeValue<string>(cond.AttributeName), expected, StringComparison.OrdinalIgnoreCase));
                        }
                    }
                    return new EntityCollection(rows.ToList());
                }
                if (qe.EntityName == "environmentvariablevalue")
                    return new EntityCollection(valList);
                if (qe.EntityName == "solutioncomponent")
                    return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = defList.LastOrDefault()?.Id ?? Guid.NewGuid() }]);
            }
            return new EntityCollection();
        };

        fake.OnCreate = entity =>
        {
            var id = entity.Id != Guid.Empty ? entity.Id : Guid.NewGuid();
            entity.Id = id;
            created.Add(entity);
            if (entity.LogicalName == "environmentvariabledefinition")
                defList.Add(entity);
            else if (entity.LogicalName == "environmentvariablevalue")
                valList.Add(entity);
            return id;
        };

        fake.OnUpdate = entity =>
        {
            updated.Add(entity);
            var target = defList.FirstOrDefault(d => d.Id == entity.Id);
            if (target != null)
            {
                foreach (var kv in entity.Attributes)
                    target[kv.Key] = kv.Value;
            }
        };

        fake.OnDelete = (entityName, id) =>
        {
            deleted.Add((entityName, id));
            if (entityName == "environmentvariabledefinition")
                defList.RemoveAll(d => d.Id == id);
            else if (entityName == "environmentvariablevalue")
                valList.RemoveAll(v => v.Id == id);
        };

        fake.OnExecute = req =>
        {
            if (req is AddSolutionComponentRequest)
                return new AddSolutionComponentResponse();
            if (req is RetrieveDependenciesForDeleteRequest)
                return new RetrieveDependenciesForDeleteResponse { Results = new ParameterCollection { { "EntityCollection", new EntityCollection() } } };
            return new OrganizationResponse();
        };

        var bundle = new ConnectionBundle("DEV", fake.Client, dryRun, null, fake.Client, fake.Client, new EnvInfo(), null, null, bypassElicitation: true);
        var tool = new ManageAdminTool(new SingleResolver(bundle))
        {
            WorkspaceResolver = _ => Task.FromResult(workspaceFolder ?? Path.GetTempPath())
        };
        return (tool, fake, created, updated, deleted);
    }

    private static string Text(CallToolResult r) => string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));
    private static JsonElement Data(CallToolResult r) => r.StructuredContent!.Value;

    [TestMethod]
    public async Task Create_Detail_List_WithAdvancedOptions_WritesAndReturnsAllColumns()
    {
        var (tool, fake, created, _, _) = CreateAdminTool();
        using var _ = fake;

        var payload = JsonNode.Parse("""
        {
            "display_name": "SharePoint Site URL",
            "type": "string",
            "is_required": true,
            "hint": "https://contoso.sharepoint.com/sites/hr",
            "learn_more_url": "https://docs.contoso.com/env-vars",
            "input_control_config": {
                "control": { "customerrormessage": "Enter a full SharePoint site URL" },
                "validation": { "minlength": 30, "maxlength": 200, "regex": "^https://[a-z0-9-]+\\.sharepoint\\.com/sites/[^/]+/?$" }
            }
        }
        """)!.AsObject();

        var createRes = await tool.InvokeAsync(resource: "env_var", action: "create", target: "SharePointSiteUrl", solution_name: "DevKit", payload: payload);
        Assert.IsFalse(createRes.IsError == true, Text(createRes));

        var createdDef = created.Single(e => e.LogicalName == "environmentvariabledefinition");
        Assert.AreEqual(true, createdDef.GetAttributeValue<bool>("isrequired"));
        Assert.AreEqual("https://contoso.sharepoint.com/sites/hr", createdDef.GetAttributeValue<string>("hint"));
        Assert.AreEqual("https://docs.contoso.com/env-vars", createdDef.GetAttributeValue<string>("learnmoreurl"));
        Assert.IsFalse(string.IsNullOrWhiteSpace(createdDef.GetAttributeValue<string>("inputcontrolconfig")));

        var createData = Data(createRes);
        Assert.IsTrue(createData.GetProperty("isRequired").GetBoolean());
        Assert.AreEqual("https://contoso.sharepoint.com/sites/hr", createData.GetProperty("hint").GetString());
        Assert.AreEqual("https://docs.contoso.com/env-vars", createData.GetProperty("learnMoreUrl").GetString());
        Assert.AreEqual(30, createData.GetProperty("inputControlConfig").GetProperty("validation").GetProperty("minlength").GetInt32());

        var detailRes = await tool.InvokeAsync(resource: "env_var", action: "detail", target: "devkit_SharePointSiteUrl");
        Assert.IsFalse(detailRes.IsError == true, Text(detailRes));
        var detailData = Data(detailRes);
        Assert.IsTrue(detailData.GetProperty("isRequired").GetBoolean());
        Assert.AreEqual("https://contoso.sharepoint.com/sites/hr", detailData.GetProperty("hint").GetString());
        Assert.AreEqual("https://docs.contoso.com/env-vars", detailData.GetProperty("learnMoreUrl").GetString());
        Assert.AreEqual("Enter a full SharePoint site URL", detailData.GetProperty("inputControlConfig").GetProperty("control").GetProperty("customerrormessage").GetString());

        var listRes = await tool.InvokeAsync(resource: "env_var", action: "list");
        Assert.IsFalse(listRes.IsError == true, Text(listRes));
        var firstItem = Data(listRes).GetProperty("variables")[0];
        Assert.IsTrue(firstItem.GetProperty("isRequired").GetBoolean());
    }

    [TestMethod]
    public async Task Update_AdvancedOptions_UpdatesAndClearsExplicitEmptyValues()
    {
        var defId = Guid.NewGuid();
        var existing = new Entity("environmentvariabledefinition", defId)
        {
            ["schemaname"] = "devkit_SiteUrl",
            ["displayname"] = "Site URL",
            ["type"] = new OptionSetValue(100000000),
            ["isrequired"] = true,
            ["hint"] = "old hint",
            ["learnmoreurl"] = "https://old.example.com",
            ["inputcontrolconfig"] = """{"validation":{"minlength":5}}"""
        };

        var (tool, fake, _, updated, _) = CreateAdminTool(defs: [existing]);
        using var fakeScope = fake;

        var updatePayload = JsonNode.Parse("""
        {
            "is_required": false,
            "hint": "",
            "learn_more_url": null,
            "input_control_config": ""
        }
        """)!.AsObject();

        var res = await tool.InvokeAsync(resource: "env_var", action: "update", target: "devkit_SiteUrl", payload: updatePayload);
        Assert.IsFalse(res.IsError == true, Text(res));

        var patch = updated.Single();
        Assert.AreEqual(false, patch["isrequired"]);
        Assert.IsNull(patch["hint"]);
        Assert.IsNull(patch["learnmoreurl"]);
        Assert.IsNull(patch["inputcontrolconfig"]);

        var data = Data(res);
        Assert.IsFalse(data.GetProperty("isRequired").GetBoolean());
        Assert.IsFalse(data.TryGetProperty("hint", out _));
        Assert.IsFalse(data.TryGetProperty("learnMoreUrl", out _));
        Assert.IsFalse(data.TryGetProperty("inputControlConfig", out _));
    }

    [TestMethod]
    public async Task Create_ValidationErrors_RejectInvalidAdvancedConfigs()
    {
        var (tool, fake, _, _, _) = CreateAdminTool();
        using var _ = fake;

        // 1. hint on boolean
        var r1 = await tool.InvokeAsync(resource: "env_var", action: "create", target: "Flag1", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"display_name":"Flag 1","type":"boolean","hint":"not allowed"}""")!.AsObject());
        Assert.IsTrue(r1.IsError == true);
        StringAssert.Contains(Text(r1), "only supported for 'string'");

        // 2. invalid learn_more_url
        var r2 = await tool.InvokeAsync(resource: "env_var", action: "create", target: "Str1", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"display_name":"Str 1","type":"string","learn_more_url":"ftp://bad.example.com"}""")!.AsObject());
        Assert.IsTrue(r2.IsError == true);
        StringAssert.Contains(Text(r2), "Invalid learn_more_url");

        // 3. required string with minlength=0
        var r3 = await tool.InvokeAsync(resource: "env_var", action: "create", target: "Str2", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"display_name":"Str 2","type":"string","is_required":true,"input_control_config":{"validation":{"minlength":0}}}""")!.AsObject());
        Assert.IsTrue(r3.IsError == true);
        StringAssert.Contains(Text(r3), "minlength of 0");

        // 4. invalid regex
        var r4 = await tool.InvokeAsync(resource: "env_var", action: "create", target: "Str3", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"display_name":"Str 3","type":"string","input_control_config":{"validation":{"regex":"[unclosed"}}}""")!.AsObject());
        Assert.IsTrue(r4.IsError == true);
        StringAssert.Contains(Text(r4), "Invalid regular expression");

        // 5. slider missing step
        var r5 = await tool.InvokeAsync(resource: "env_var", action: "create", target: "Num1", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"display_name":"Num 1","type":"number","input_control_config":{"inputcontroltype":"slider","control":{"minvalue":0,"maxvalue":10}}}""")!.AsObject());
        Assert.IsTrue(r5.IsError == true);
        StringAssert.Contains(Text(r5), "Slider inputcontroltype requires");

        // 6. toggle on string
        var r6 = await tool.InvokeAsync(resource: "env_var", action: "create", target: "Str4", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"display_name":"Str 4","type":"string","input_control_config":{"inputcontroltype":"toggle"}}""")!.AsObject());
        Assert.IsTrue(r6.IsError == true);
        StringAssert.Contains(Text(r6), "not supported");
    }

    [TestMethod]
    public async Task Delete_And_Undo_PreservesAdvancedOptions()
    {
        var tempWorkspace = Path.Combine(Path.GetTempPath(), "devkit-envvar-undo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempWorkspace);
        try
        {
            var defId = Guid.NewGuid();
            var existing = new Entity("environmentvariabledefinition", defId)
            {
                ["schemaname"] = "devkit_ToggleFlag",
                ["displayname"] = "Toggle Flag",
                ["type"] = new OptionSetValue(100000002),
                ["ismanaged"] = false,
                ["isrequired"] = true,
                ["learnmoreurl"] = "https://docs.contoso.com/toggle",
                ["inputcontrolconfig"] = """{"inputcontroltype":"toggle"}"""
            };

            var (tool, fake, created, _, _) = CreateAdminTool(workspaceFolder: tempWorkspace, defs: [existing]);
            using var _ = fake;

            var delRes = await tool.InvokeAsync(resource: "env_var", action: "delete", target: "devkit_ToggleFlag");
            Assert.IsFalse(delRes.IsError == true, Text(delRes));
            var backupPath = Data(delRes).GetProperty("backupPath").GetString()!;
            Assert.IsTrue(File.Exists(backupPath));

            var undoRes = await tool.InvokeAsync(resource: "env_var", action: "undo",
                payload: JsonNode.Parse(JsonSerializer.Serialize(new { backup_path = backupPath }))!.AsObject());
            Assert.IsFalse(undoRes.IsError == true, Text(undoRes));

            var recreated = created.Single(e => e.LogicalName == "environmentvariabledefinition");
            Assert.AreEqual(true, recreated.GetAttributeValue<bool>("isrequired"));
            Assert.AreEqual("https://docs.contoso.com/toggle", recreated.GetAttributeValue<string>("learnmoreurl"));
            Assert.AreEqual("""{"inputcontroltype":"toggle"}""", recreated.GetAttributeValue<string>("inputcontrolconfig"));

            var undoData = Data(undoRes);
            Assert.IsTrue(undoData.GetProperty("isRequired").GetBoolean());
            Assert.AreEqual("https://docs.contoso.com/toggle", undoData.GetProperty("learnMoreUrl").GetString());
            Assert.AreEqual("toggle", undoData.GetProperty("inputControlConfig").GetProperty("inputcontroltype").GetString());
        }
        finally
        {
            if (Directory.Exists(tempWorkspace))
                Directory.Delete(tempWorkspace, recursive: true);
        }
    }

    [TestMethod]
    public void HealthCheck_EnvVars_EscalatesMissingRequiredVariableToError()
    {
        using var fake = new FakeSdkClient();
        var reqId = Guid.NewGuid();
        var optId = Guid.NewGuid();
        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe && qe.EntityName == "environmentvariabledefinition")
            {
                return new EntityCollection([
                    new Entity("environmentvariabledefinition", reqId)
                    {
                        ["schemaname"] = "devkit_RequiredUrl",
                        ["displayname"] = "Required URL",
                        ["isrequired"] = true
                    },
                    new Entity("environmentvariabledefinition", optId)
                    {
                        ["schemaname"] = "devkit_OptionalNote",
                        ["displayname"] = "Optional Note",
                        ["isrequired"] = false
                    }
                ]);
            }
            return new EntityCollection();
        };

        var opts = McpPayload.From(JsonNode.Parse("""{"checks":["env_vars"]}""")!.AsObject());
        var res = HealthCheckInspector.Inspect(fake.Client, opts, CancellationToken.None);
        Assert.IsFalse(res.IsError == true, Text(res));

        var findings = Data(res).GetProperty("findings").EnumerateArray().ToList();
        Assert.AreEqual(2, findings.Count);

        var reqFinding = findings.Single(f => f.GetProperty("title").GetString()!.Contains("devkit_RequiredUrl"));
        Assert.AreEqual("error", reqFinding.GetProperty("severity").GetString());
        Assert.IsTrue(reqFinding.GetProperty("metadata").GetProperty("isRequired").GetBoolean());

        var optFinding = findings.Single(f => f.GetProperty("title").GetString()!.Contains("devkit_OptionalNote"));
        Assert.AreEqual("warning", optFinding.GetProperty("severity").GetString());
        Assert.IsFalse(optFinding.GetProperty("metadata").GetProperty("isRequired").GetBoolean());
    }

    [TestMethod]
    public async Task CrossEnvDiff_EnvVars_DetectsDifferentConfigAcrossEnvironments()
    {
        using var srcFake = new FakeSdkClient();
        using var dstFake = new FakeSdkClient();

        srcFake.OnRetrieveMultiple = q => q is QueryExpression { EntityName: "environmentvariabledefinition" }
            ? new EntityCollection([
                new Entity("environmentvariabledefinition", Guid.NewGuid())
                {
                    ["schemaname"] = "devkit_SiteUrl",
                    ["displayname"] = "Site URL",
                    ["type"] = new OptionSetValue(100000000),
                    ["defaultvalue"] = "https://dev.example.com",
                    ["isrequired"] = true,
                    ["hint"] = "https://contoso.sharepoint.com/sites/dev",
                    ["learnmoreurl"] = "https://docs.contoso.com/v2",
                    ["inputcontrolconfig"] = """{"validation":{"minlength":10}}"""
                }
            ])
            : new EntityCollection();

        dstFake.OnRetrieveMultiple = q => q is QueryExpression { EntityName: "environmentvariabledefinition" }
            ? new EntityCollection([
                new Entity("environmentvariabledefinition", Guid.NewGuid())
                {
                    ["schemaname"] = "devkit_SiteUrl",
                    ["displayname"] = "Site URL",
                    ["type"] = new OptionSetValue(100000000),
                    ["defaultvalue"] = "https://dev.example.com",
                    ["isrequired"] = false,
                    ["hint"] = "old hint"
                }
            ])
            : new EntityCollection();

        var srcBundle = new ConnectionBundle("DEV", srcFake.Client, false, null, srcFake.Client, srcFake.Client, new EnvInfo(), null, null);
        var dstBundle = new ConnectionBundle("PROD", dstFake.Client, false, null, dstFake.Client, dstFake.Client, new EnvInfo(), null, null);
        var resolver = new DualResolver(new Dictionary<string, ConnectionBundle> { ["src"] = srcBundle, ["PROD"] = dstBundle });

        var opts = McpPayload.From(JsonNode.Parse("""{"compare_env":"PROD","scope":"env_vars"}""")!.AsObject());
        var res = await CrossEnvDiffTool.InspectAsync(resolver, null, null, opts, CancellationToken.None);
        Assert.IsFalse(res.IsError == true, Text(res));

        var data = Data(res);
        var diffCfg = data.GetProperty("differentConfig").EnumerateArray().ToList();
        Assert.AreEqual(1, diffCfg.Count);
        Assert.AreEqual("devkit_SiteUrl", diffCfg[0].GetProperty("schemaName").GetString());
        Assert.IsTrue(diffCfg[0].GetProperty("sourceIsRequired").GetBoolean());
        Assert.IsFalse(diffCfg[0].GetProperty("compareIsRequired").GetBoolean());
        Assert.AreEqual("https://contoso.sharepoint.com/sites/dev", diffCfg[0].GetProperty("sourceHint").GetString());
        Assert.AreEqual("old hint", diffCfg[0].GetProperty("compareHint").GetString());
    }
}
