#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.SolutionPackaging;

[TestClass]
public sealed class SolutionReaEndToEndMcpTests
{
    private sealed class MultiEnvResolver(IReadOnlyDictionary<string, ConnectionBundle> map) : IMcpConnectionResolver
    {
        public int BeginInvocationCalls { get; private set; }
        public int ActiveLeases { get; private set; }
        public string StartupEnvId => map.Keys.First();
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken)
        {
            var key = string.IsNullOrWhiteSpace(env) ? StartupEnvId : env.Trim();
            if (!map.TryGetValue(key, out var bundle))
                throw new InvalidOperationException($"Unknown env alias '{key}'.");
            return Task.FromResult(bundle);
        }
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation()
        {
            BeginInvocationCalls++;
            ActiveLeases++;
            return new Lease(this);
        }
        private sealed class Lease(MultiEnvResolver owner) : IDisposable
        {
            private bool _disposed;
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                owner.ActiveLeases--;
            }
        }
    }

    private sealed class StubConnectionInfo(string host) : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri { get; } = host.Contains("://", StringComparison.Ordinal) ? new Uri(host) : new Uri("https://" + host);
        public string ConnectedOrgFriendlyName => host;
        public string ConnectedOrgUniqueName => host;
        public Version ConnectedOrgVersion => new(9, 2, 0, 0);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => host;
    }

    private static ConnectionBundle Bundle(
        string envId,
        FakeSdkClient fake,
        bool dryRun = false,
        string? host = null,
        bool bypassElicitation = false) =>
        new(envId, fake.Client, dryRun, impersonating: null, fake.Client, fake.Client,
            connectionInfo: !string.IsNullOrWhiteSpace(host) ? new StubConnectionInfo(host) : null!,
            webApi: null!, metadata: null!, dispose: null, bypassElicitation: bypassElicitation);

    private static Task<ElicitResult> AcceptConfirm(string fieldName, Action? onCalled = null)
    {
        onCalled?.Invoke();
        return Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                [fieldName] = JsonSerializer.SerializeToElement(true)
            }
        });
    }

    private static byte[] BuildValidMsappZip()
    {
        using var ms = new MemoryStream();
        using (var arc = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var s = arc.CreateEntry("Properties.json").Open();
            s.Write(Encoding.UTF8.GetBytes("{\"Name\":\"DemoApp\"}"));
        }
        return ms.ToArray();
    }

    [TestMethod]
    public async Task ReaPreflight_ViaManageAdminTool_EnforcesFailClosedGates_VersionDrift_WhoAmIFailure_And_CheckpointBinding()
    {
        var srcOrgId = Guid.NewGuid();
        var dstOrgId = Guid.NewGuid();
        var otherDstOrgId = Guid.NewGuid();
        var srcSolId = Guid.NewGuid();
        var liveSrcVersion = "2.0.0.0";

        using var srcFake = new FakeSdkClient();
        srcFake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["OrganizationId"] = srcOrgId } }
            : throw new InvalidOperationException();
        srcFake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            var name = qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault()?.ToString();
            if (name == "ContosoManaged")
                return new EntityCollection([new Entity("solution", srcSolId) { ["uniquename"] = "ContosoManaged", ["ismanaged"] = true, ["version"] = liveSrcVersion }]);
            if (name == "AlreadyUnmanaged")
                return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "AlreadyUnmanaged", ["ismanaged"] = false }]);
            return new EntityCollection();
        };

        using var dstFake = new FakeSdkClient();
        dstFake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["OrganizationId"] = dstOrgId } }
            : throw new InvalidOperationException();
        dstFake.OnRetrieveMultiple = _ => new EntityCollection();

        using var sameOrgFake = new FakeSdkClient();
        sameOrgFake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["OrganizationId"] = srcOrgId } }
            : throw new InvalidOperationException();

        using var brokenWhoAmIFake = new FakeSdkClient();
        brokenWhoAmIFake.OnExecute = _ => throw new InvalidOperationException("WhoAmI unavailable");

        using var otherDstFake = new FakeSdkClient();
        otherDstFake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["OrganizationId"] = otherDstOrgId } }
            : throw new InvalidOperationException();
        otherDstFake.OnRetrieveMultiple = _ => new EntityCollection();

        using var srcBundle = Bundle("PROD", srcFake, dryRun: false, host: "prod.crm.dynamics.com");
        using var dstBundle = Bundle("DEV2", dstFake, dryRun: false, host: "dev2.crm.dynamics.com");
        using var dstDryBundle = Bundle("DEV2_DRY", dstFake, dryRun: true, host: "dev2.crm.dynamics.com");
        using var sameOrgBundle = Bundle("PROD_ALIAS2", sameOrgFake, dryRun: false, host: "prod-alias2.crm.dynamics.com");
        using var brokenBundle = Bundle("BROKEN", brokenWhoAmIFake, dryRun: false, host: "broken.crm.dynamics.com");
        using var otherDstBundle = Bundle("UAT", otherDstFake, dryRun: false, host: "uat.crm.dynamics.com");

        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase)
        {
            ["PROD"] = srcBundle,
            ["DEV2"] = dstBundle,
            ["DEV2_DRY"] = dstDryBundle,
            ["PROD_ALIAS2"] = sameOrgBundle,
            ["BROKEN"] = brokenBundle,
            ["UAT"] = otherDstBundle
        });
        var adminTool = new ManageAdminTool(resolver);

        // 1. Rejects raw connection string
        var rRaw = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "ContosoManaged",
            payload: new JsonObject { ["source_env"] = "AuthType=ClientSecret;Url=https://x", ["target_env"] = "DEV2" });
        Assert.IsTrue(rRaw.IsError == true);

        // 2. Rejects different aliases resolving to the SAME OrganizationId
        var rSameOrg = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "ContosoManaged",
            payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "PROD_ALIAS2" });
        Assert.IsTrue(rSameOrg.IsError == true);
        StringAssert.Contains(rSameOrg.Content[0].ToString(), "SAME Dataverse organization");

        // 3. R2-07: WhoAmI failure fails closed (never treats Guid.Empty as distinct org)
        var rBrokenWhoAmI = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "ContosoManaged",
            payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "BROKEN" });
        Assert.IsTrue(rBrokenWhoAmI.IsError == true);
        StringAssert.Contains(rBrokenWhoAmI.Content[0].ToString(), "WhoAmI");

        // 4. Rejects dry-run target
        var rDry = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "ContosoManaged",
            payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2_DRY" });
        Assert.IsTrue(rDry.IsError == true);

        // 5. Rejects already-unmanaged source solution
        var rUnm = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "AlreadyUnmanaged",
            payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2" });
        Assert.IsTrue(rUnm.IsError == true);
        StringAssert.Contains(rUnm.Content[0].ToString(), "UNMANAGED");

        // 6. Rejects system solution
        var rSys = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "Default",
            payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2" });
        Assert.IsTrue(rSys.IsError == true);

        // 7. Valid preflight creates bound checkpoint manifest + id-map.json + progress.json
        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_rea_e2e_" + Guid.NewGuid().ToString("N"));
        try
        {
            var rOk = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "ContosoManaged", solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = tempDir });
            Assert.IsFalse(rOk.IsError == true, rOk.StructuredContent?.GetRawText());
            Assert.IsTrue(File.Exists(Path.Combine(tempDir, "manifest.json")));
            Assert.IsTrue(File.Exists(Path.Combine(tempDir, "id-map.json")));
            Assert.IsTrue(File.Exists(Path.Combine(tempDir, "progress.json")));

            // 8. Re-running with same source/target & version succeeds as resume
            var rResume = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "ContosoManaged", solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = tempDir });
            Assert.IsFalse(rResume.IsError == true);
            Assert.IsTrue(rResume.StructuredContent!.Value.GetProperty("resumedFromCheckpoint").GetBoolean());

            // 9. R2-07: Version drift on source solution fails closed on resume
            liveSrcVersion = "2.1.0.0";
            var rDrift = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "ContosoManaged", solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = tempDir });
            Assert.IsTrue(rDrift.IsError == true);
            StringAssert.Contains(rDrift.Content[0].ToString(), "sourceVersion");
            liveSrcVersion = "2.0.0.0";

            // 10. Re-running with a DIFFERENT target org fails closed (checkpoint mismatch!)
            var rMismatch = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "ContosoManaged", solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "UAT", ["checkpoint_dir"] = tempDir });
            Assert.IsTrue(rMismatch.IsError == true);
            StringAssert.Contains(rMismatch.Content[0].ToString(), "different source/target");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }

        // R2-12: Every invocation acquired and cleanly disposed its lease
        Assert.IsGreaterThanOrEqualTo(10, resolver.BeginInvocationCalls);
        Assert.AreEqual(0, resolver.ActiveLeases);
    }

    [TestMethod]
    public async Task ReaValidation_R2_02_RejectsUnknownKeys_DuplicateAliases_And_InvalidMode_BeforeAnyIo()
    {
        var anyDataverseCall = false;
        using var fake = new FakeSdkClient();
        fake.OnExecute = _ => { anyDataverseCall = true; return new WhoAmIResponse(); };
        fake.OnRetrieveMultiple = _ => { anyDataverseCall = true; return new EntityCollection(); };

        using var bundle = Bundle("PROD", fake);
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle> { ["PROD"] = bundle });
        var adminTool = new ManageAdminTool(resolver);

        // 1. Unknown key (e.g. typo 'tablse' on rea_replay_config) rejected before I/O
        var rUnknown = await adminTool.InvokeAsync(resource: "solution", action: "rea_replay_config",
            payload: new JsonObject { ["target_env"] = "DEV2", ["tablse"] = new JsonArray("sla") });
        Assert.IsTrue(rUnknown.IsError == true);
        StringAssert.Contains(rUnknown.Content[0].ToString(), "tablse");

        // 2. Duplicate alias key rejected before I/O
        var rDup = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "ContosoManaged",
            payload: new JsonObject { ["source_env"] = "PROD", ["sourceEnv"] = "PROD", ["target_env"] = "DEV2" });
        Assert.IsTrue(rDup.IsError == true);
        StringAssert.Contains(rDup.Content[0].ToString(), "duplicate");

        // 3. Invalid mode on rea_canvas_app with output_dir must NOT write files or call Dataverse
        var outDir = Path.Combine(Path.GetTempPath(), "devkit_rea_noio_" + Guid.NewGuid().ToString("N"));
        var rBadMode = await adminTool.InvokeAsync(resource: "solution", action: "rea_canvas_app", target: "con_app",
            payload: new JsonObject { ["mode"] = "bogus", ["output_dir"] = outDir });
        Assert.IsTrue(rBadMode.IsError == true);
        StringAssert.Contains(rBadMode.Content[0].ToString(), "Invalid mode");
        Assert.IsFalse(Directory.Exists(outDir), "Invalid mode must not create output_dir before validation.");
        Assert.IsFalse(anyDataverseCall, "Payload validation failures must perform ZERO Dataverse calls.");
    }

    [TestMethod]
    public async Task ReaMiniSolutionRoutes_R2_01_R2_03_ForwardConfirmation_And_EnforcePreflightGuardrails()
    {
        var srcOrgId = Guid.NewGuid();
        var dstOrgId = Guid.NewGuid();
        var targetSolId = Guid.NewGuid();
        var appId = Guid.NewGuid();
        var pcfId = Guid.NewGuid();
        var connId = Guid.NewGuid();
        var msappBytes = BuildValidMsappZip();

        using var srcFake = new FakeSdkClient();
        srcFake.OnExecute = req =>
        {
            if (req is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["OrganizationId"] = srcOrgId } };
            if (req is InitializeFileBlocksDownloadRequest)
            {
                return new InitializeFileBlocksDownloadResponse
                {
                    Results =
                    {
                        ["FileContinuationToken"] = "tok_e2e",
                        ["FileSizeInBytes"] = (long)msappBytes.Length,
                        ["FileName"] = "con_page_e2e.msapp"
                    }
                };
            }
            if (req is DownloadBlockRequest)
            {
                return new DownloadBlockResponse
                {
                    Results = { ["Data"] = msappBytes }
                };
            }
            throw new InvalidOperationException($"Unexpected src Execute: {req.GetType().Name}");
        };
        srcFake.OnRetrieve = (entity, id, _) => entity switch
        {
            "canvasapp" => new Entity("canvasapp", id)
            {
                ["name"] = "con_page_e2e",
                ["displayname"] = "E2E Page",
                ["canvasapptype"] = new OptionSetValue(2),
                ["document"] = Convert.ToBase64String(msappBytes)
            },
            "customcontrol" => new Entity("customcontrol", id)
            {
                ["name"] = "con_Contoso.Slider",
                ["version"] = "1.0.0",
                ["manifest"] = "<manifest><control namespace=\"Contoso\" constructor=\"Slider\" version=\"1.0.0\"><resources><code path=\"index.ts\" order=\"1\"/></resources></control></manifest>"
            },
            "connector" => new Entity("connector", id)
            {
                ["name"] = "con_api",
                ["displayname"] = "Contoso API",
                ["openapidefinition"] = "{\"swagger\":\"2.0\"}",
                ["ismanaged"] = true
            },
            _ => throw new InvalidOperationException($"Unexpected src Retrieve: {entity}")
        };
        var srcSolId = Guid.NewGuid();
        var srcSolManaged = true;
        var srcSolVersion = "1.0.0.0";
        srcFake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
            {
                var reqName = qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault()?.ToString() ?? "";
                if (string.Equals(reqName, "ContosoManaged", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("solution", srcSolId) { ["uniquename"] = "ContosoManaged", ["ismanaged"] = srcSolManaged, ["version"] = srcSolVersion }]);
            }
            if (qe.EntityName == "webresource")
            {
                return new EntityCollection([new Entity("webresource", Guid.NewGuid())
                {
                    ["name"] = "cc_Contoso.Slider/bundle.js",
                    ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("console.log('ok');"))
                }]);
            }
            return new EntityCollection();
        };

        var importCalls = 0;
        var deleteCalls = 0;
        var tempSolIds = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var attachedToTarget = new List<(int Type, Guid ObjectId)>();
        var targetIsManaged = false;

        using var dstFake = new FakeSdkClient();
        dstFake.OnExecute = req =>
        {
            if (req is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["OrganizationId"] = dstOrgId } };
            if (req is ImportSolutionRequest imp)
            {
                importCalls++;
                using var arc = new ZipArchive(new MemoryStream(imp.CustomizationFile), ZipArchiveMode.Read);
                using var sr = new StreamReader(arc.GetEntry("solution.xml")!.Open());
                var xml = sr.ReadToEnd();
                var start = xml.IndexOf("<UniqueName>", StringComparison.Ordinal) + 12;
                var end = xml.IndexOf("</UniqueName>", start, StringComparison.Ordinal);
                var tmpName = xml[start..end];
                tempSolIds[tmpName] = Guid.NewGuid();
                return new ImportSolutionResponse();
            }
            if (req is AddSolutionComponentRequest addReq)
            {
                attachedToTarget.Add((addReq.ComponentType, addReq.ComponentId));
                return new AddSolutionComponentResponse();
            }
            throw new InvalidOperationException($"Unexpected dst Execute: {req.GetType().Name}");
        };
        dstFake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
            {
                var reqName = qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault()?.ToString() ?? "";
                if (string.Equals(reqName, "ContosoUnmanaged", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("solution", targetSolId) { ["uniquename"] = "ContosoUnmanaged", ["ismanaged"] = targetIsManaged }]);
                if (tempSolIds.TryGetValue(reqName, out var tid))
                    return new EntityCollection([new Entity("solution", tid) { ["uniquename"] = reqName, ["ismanaged"] = false }]);
            }
            if (qe.EntityName == "solutioncomponent")
            {
                var solId = (Guid)qe.Criteria.Conditions.First().Values[0];
                if (solId == targetSolId)
                {
                    return new EntityCollection(attachedToTarget.Select(x => new Entity("solutioncomponent", Guid.NewGuid())
                    {
                        ["componenttype"] = new OptionSetValue(x.Type),
                        ["objectid"] = x.ObjectId
                    }).ToList());
                }
                return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid())
                {
                    ["componenttype"] = new OptionSetValue(300),
                    ["objectid"] = Guid.NewGuid()
                }]);
            }
            return new EntityCollection();
        };
        dstFake.OnDelete = (_, id) =>
        {
            deleteCalls++;
            foreach (var k in tempSolIds.Where(kv => kv.Value == id).Select(kv => kv.Key).ToList())
                tempSolIds.Remove(k);
        };

        using var sameOrgFake = new FakeSdkClient();
        sameOrgFake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["OrganizationId"] = srcOrgId } }
            : throw new InvalidOperationException();

        using var srcBundle = Bundle("PROD", srcFake, host: "prod.crm.dynamics.com");
        using var dstBundle = Bundle("DEV2", dstFake, host: "dev2.crm.dynamics.com", bypassElicitation: false);
        using var dstBypassBundle = Bundle("DEV2_BYPASS", dstFake, host: "dev2-b.crm.dynamics.com", bypassElicitation: true);
        using var dstDryBundle = Bundle("DEV2_DRY", dstFake, dryRun: true, host: "dev2-d.crm.dynamics.com");
        using var sameOrgBundle = Bundle("PROD2", sameOrgFake, host: "prod2.crm.dynamics.com");

        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase)
        {
            ["PROD"] = srcBundle,
            ["DEV2"] = dstBundle,
            ["DEV2_BYPASS"] = dstBypassBundle,
            ["DEV2_DRY"] = dstDryBundle,
            ["PROD2"] = sameOrgBundle
        });

        var routes = new (string Action, string Target)[]
        {
            ("rea_canvas_app", appId.ToString("D")),
            ("rea_pcf", pcfId.ToString("D")),
            ("rea_connector", connId.ToString("D"))
        };

        var cpDir = CreateVerifiedCheckpointDir(srcOrgId, dstOrgId, srcSolId, "ContosoManaged", "ContosoUnmanaged", "1.0.0.0", targetExistedAtPreflight: true, allowReuseUnmanaged: true);
        try
        {
            foreach (var (action, target) in routes)
            {
                // A. Unsupported confirmation (no handler, no bypass) -> independent test, blocked with 0 writes
                var toolNoHandler = new ManageAdminTool(resolver);
                var rUnsupported = await toolNoHandler.InvokeAsync(resource: "solution", action: action, target: target, solution_name: "ContosoUnmanaged",
                    payload: new JsonObject { ["mode"] = "deploy", ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpDir });
                Assert.IsTrue(rUnsupported.IsError == true, $"{action} unsupported must fail");
                StringAssert.Contains(rUnsupported.Content[0].ToString(), "not approved");
                Assert.AreEqual(0, importCalls);
                Assert.AreEqual(0, deleteCalls);
                Assert.AreEqual(0, attachedToTarget.Count);

                // B. Decline -> handler called exactly once, 0 writes
                var declineCount = 0;
                var toolDecline = new ManageAdminTool(resolver)
                {
                    ConfirmationHandler = (_, _) => { declineCount++; return Task.FromResult(new ElicitResult { Action = "decline" }); }
                };
                var rDecline = await toolDecline.InvokeAsync(resource: "solution", action: action, target: target, solution_name: "ContosoUnmanaged",
                    payload: new JsonObject { ["mode"] = "deploy", ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpDir });
                Assert.IsTrue(rDecline.IsError == true, $"{action} declined must fail");
                StringAssert.Contains(rDecline.Content[0].ToString(), "not approved");
                Assert.AreEqual(1, declineCount, $"{action} confirmation handler must be invoked exactly once on decline.");
                Assert.AreEqual(0, importCalls);
                Assert.AreEqual(0, deleteCalls);
                Assert.AreEqual(0, attachedToTarget.Count);

                // R3-14 / R4-03: Use an ACCEPTING handler for all preflight guard negative tests so failures can ONLY come from preflight!
                var guardCallbacks = 0;
                var toolGuardAccept = new ManageAdminTool(resolver)
                {
                    ConfirmationHandler = (_, _) => AcceptConfirm("confirmMiniSolutionImport", () => guardCallbacks++)
                };

                // C. R4-03: Direct call with ONLY source_solution (missing checkpoint_dir) -> rejected before confirmation, 0 writes
                var rNoCheckpoint = await toolGuardAccept.InvokeAsync(resource: "solution", action: action, target: target, solution_name: "ContosoUnmanaged",
                    payload: new JsonObject { ["mode"] = "deploy", ["source_env"] = "PROD", ["target_env"] = "DEV2", ["source_solution"] = "ContosoManaged" });
                Assert.IsTrue(rNoCheckpoint.IsError == true);
                StringAssert.Contains(rNoCheckpoint.Content[0].ToString(), "checkpoint_dir");
                Assert.AreEqual(0, guardCallbacks);
                Assert.AreEqual(0, importCalls);
                Assert.AreEqual(0, deleteCalls);
                Assert.AreEqual(0, attachedToTarget.Count);

                // D. Dry-run target -> blocked by preflight (0 confirmation callbacks, 0 writes)
                var rDry = await toolGuardAccept.InvokeAsync(resource: "solution", action: action, target: target, solution_name: "ContosoUnmanaged",
                    payload: new JsonObject { ["mode"] = "deploy", ["source_env"] = "PROD", ["target_env"] = "DEV2_DRY", ["checkpoint_dir"] = cpDir });
                Assert.IsTrue(rDry.IsError == true);
                StringAssert.Contains(rDry.Content[0].ToString(), "dry-run");
                Assert.AreEqual(0, guardCallbacks);
                Assert.AreEqual(0, importCalls);
                Assert.AreEqual(0, deleteCalls);
                Assert.AreEqual(0, attachedToTarget.Count);

                // E. Same-org target -> blocked by preflight (0 confirmation callbacks, 0 writes)
                var rSameOrg = await toolGuardAccept.InvokeAsync(resource: "solution", action: action, target: target, solution_name: "ContosoUnmanaged",
                    payload: new JsonObject { ["mode"] = "deploy", ["source_env"] = "PROD", ["target_env"] = "PROD2", ["checkpoint_dir"] = cpDir });
                Assert.IsTrue(rSameOrg.IsError == true);
                StringAssert.Contains(rSameOrg.Content[0].ToString(), "SAME Dataverse organization");
                Assert.AreEqual(0, guardCallbacks);
                Assert.AreEqual(0, importCalls);
                Assert.AreEqual(0, deleteCalls);
                Assert.AreEqual(0, attachedToTarget.Count);

                // F. Managed target -> blocked by preflight (0 confirmation callbacks, 0 writes)
                targetIsManaged = true;
                var rManaged = await toolGuardAccept.InvokeAsync(resource: "solution", action: action, target: target, solution_name: "ContosoUnmanaged",
                    payload: new JsonObject { ["mode"] = "deploy", ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpDir });
                targetIsManaged = false;
                Assert.IsTrue(rManaged.IsError == true);
                StringAssert.Contains(rManaged.Content[0].ToString(), "MANAGED");
                Assert.AreEqual(0, guardCallbacks);
                Assert.AreEqual(0, importCalls);
                Assert.AreEqual(0, deleteCalls);
                Assert.AreEqual(0, attachedToTarget.Count);

                // G. Unmanaged source solution -> blocked by preflight (0 confirmation callbacks, 0 writes)
                srcSolManaged = false;
                var rSrcUnmanaged = await toolGuardAccept.InvokeAsync(resource: "solution", action: action, target: target, solution_name: "ContosoUnmanaged",
                    payload: new JsonObject { ["mode"] = "deploy", ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpDir });
                srcSolManaged = true;
                Assert.IsTrue(rSrcUnmanaged.IsError == true);
                StringAssert.Contains(rSrcUnmanaged.Content[0].ToString(), "UNMANAGED");
                Assert.AreEqual(0, guardCallbacks);
                Assert.AreEqual(0, importCalls);
                Assert.AreEqual(0, deleteCalls);
                Assert.AreEqual(0, attachedToTarget.Count);

                // H. Accept -> handler called exactly once, import + attach + readback + delete succeeds
                var acceptCount = 0;
                var toolAccept = new ManageAdminTool(resolver)
                {
                    ConfirmationHandler = (_, _) => AcceptConfirm("confirmMiniSolutionImport", () => acceptCount++)
                };
                var rAccept = await toolAccept.InvokeAsync(resource: "solution", action: action, target: target, solution_name: "ContosoUnmanaged",
                    payload: new JsonObject { ["mode"] = "deploy", ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpDir });
                Assert.IsFalse(rAccept.IsError == true, $"{action} accept failed: {rAccept.Content[0]}");
                Assert.AreEqual(1, acceptCount, $"{action} confirmation handler must be called exactly once.");
                Assert.AreEqual(1, importCalls);
                Assert.AreEqual(1, deleteCalls);
                Assert.AreEqual(1, attachedToTarget.Count);
                importCalls = 0;
                deleteCalls = 0;
                attachedToTarget.Clear();

                // I. Bypass policy -> succeeds without handler (mini-solution policy unchanged)
                var rBypass = await toolNoHandler.InvokeAsync(resource: "solution", action: action, target: target, solution_name: "ContosoUnmanaged",
                    payload: new JsonObject { ["mode"] = "deploy", ["source_env"] = "PROD", ["target_env"] = "DEV2_BYPASS", ["checkpoint_dir"] = cpDir });
                Assert.IsFalse(rBypass.IsError == true, $"{action} bypass failed: {rBypass.Content[0]}");
                Assert.AreEqual(1, importCalls);
                Assert.AreEqual(1, deleteCalls);
                Assert.AreEqual(1, attachedToTarget.Count);
                importCalls = 0;
                deleteCalls = 0;
                attachedToTarget.Clear();
            }
        }
        finally
        {
            try { Directory.Delete(cpDir, recursive: true); } catch { }
        }

        Assert.AreEqual(0, resolver.ActiveLeases);
    }

    [TestMethod]
    public async Task ReaScanGuids_R2_11_EnforcesWorkspaceBoundary_And_ConfirmationBeforeBulkRewrite()
    {
        var workspaceDir = Path.Combine(Path.GetTempPath(), "devkit_rea_ws_" + Guid.NewGuid().ToString("N"));
        var outsideDir = Path.Combine(Path.GetTempPath(), "devkit_rea_out_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(workspaceDir);
            Directory.CreateDirectory(outsideDir);
            var oldId = Guid.NewGuid();
            var newId = Guid.NewGuid();
            var mapPath = Path.Combine(workspaceDir, "id-map.json");
            var store = new IdMapStore();
            store.Record(oldId, newId, "role", "Sales");
            store.SaveToFile(mapPath);

            var csFile = Path.Combine(workspaceDir, "Sample.cs");
            var outsideFile = Path.Combine(outsideDir, "Outside.cs");
            File.WriteAllText(csFile, $"var id = new Guid(\"{oldId:D}\");");
            File.WriteAllText(outsideFile, $"var id = new Guid(\"{oldId:D}\");");

            using var fake = new FakeSdkClient();
            using var bundle = Bundle("DEV2", fake, bypassElicitation: false);
            var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle> { ["DEV2"] = bundle });

            // 1. Read-only scan works without confirmation and modifies 0 files
            var toolNoConfirm = new ManageAdminTool(resolver) { WorkspaceResolver = _ => Task.FromResult(workspaceDir) };
            var scanOnly = await toolNoConfirm.InvokeAsync(resource: "solution", action: "rea_scan_guids",
                payload: new JsonObject { ["directory"] = workspaceDir, ["id_map_path"] = mapPath, ["rewrite"] = false });
            Assert.IsFalse(scanOnly.IsError == true);
            Assert.AreEqual(0, scanOnly.StructuredContent!.Value.GetProperty("FilesModified").GetInt32());

            // 2. Rewrite outside workspace boundary is blocked (0 modifications)
            var toolAccept = new ManageAdminTool(resolver)
            {
                WorkspaceResolver = _ => Task.FromResult(workspaceDir),
                ConfirmationHandler = (_, _) => AcceptConfirm("confirmBulkGuidRewrite")
            };
            var rOutside = await toolAccept.InvokeAsync(resource: "solution", action: "rea_scan_guids",
                payload: new JsonObject { ["directory"] = outsideDir, ["id_map_path"] = mapPath, ["rewrite"] = true });
            Assert.IsTrue(rOutside.IsError == true);
            StringAssert.Contains(rOutside.Content[0].ToString(), "outside workspace");
            StringAssert.Contains(File.ReadAllText(outsideFile), oldId.ToString("D"));

            // 3. Rewrite without confirmation handler (unsupported) is blocked (0 modifications)
            var rUnsupported = await toolNoConfirm.InvokeAsync(resource: "solution", action: "rea_scan_guids",
                payload: new JsonObject { ["directory"] = workspaceDir, ["id_map_path"] = mapPath, ["rewrite"] = true });
            StringAssert.Contains(rUnsupported.StructuredContent?.GetRawText() ?? "", "confirmation_unavailable");
            StringAssert.Contains(File.ReadAllText(csFile), oldId.ToString("D"));

            // 3b. Rewrite declined by user is blocked (0 modifications)
            var toolDecline = new ManageAdminTool(resolver)
            {
                WorkspaceResolver = _ => Task.FromResult(workspaceDir),
                ConfirmationHandler = (_, _) => Task.FromResult(new ElicitResult { Action = "decline" })
            };
            var rDeclined = await toolDecline.InvokeAsync(resource: "solution", action: "rea_scan_guids",
                payload: new JsonObject { ["directory"] = workspaceDir, ["id_map_path"] = mapPath, ["rewrite"] = true });
            StringAssert.Contains(rDeclined.StructuredContent?.GetRawText() ?? "", "confirmation_declined");
            StringAssert.Contains(File.ReadAllText(csFile), oldId.ToString("D"));

            // 4. Rewrite inside workspace with accepted confirmation succeeds
            var rAccepted = await toolAccept.InvokeAsync(resource: "solution", action: "rea_scan_guids",
                payload: new JsonObject { ["directory"] = workspaceDir, ["id_map_path"] = mapPath, ["rewrite"] = true });
            Assert.IsFalse(rAccepted.IsError == true, rAccepted.StructuredContent?.GetRawText());
            Assert.AreEqual(1, rAccepted.StructuredContent!.Value.GetProperty("FilesModified").GetInt32());
            StringAssert.Contains(File.ReadAllText(csFile), newId.ToString("D"));
        }
        finally
        {
            try { Directory.Delete(workspaceDir, recursive: true); } catch { }
            try { Directory.Delete(outsideDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaRemainingRoutes_AllEightActions_And_InspectMetadataFacade_EndToEnd()
    {
        var srcOrgId = Guid.NewGuid();
        var dstOrgId = Guid.NewGuid();
        var solId = Guid.NewGuid();
        var formId = Guid.NewGuid();
        var asmId = Guid.NewGuid();
        var typeId = Guid.NewGuid();
        var stepInSol = Guid.NewGuid();
        var stepOutside = Guid.NewGuid();
        var queue1Id = Guid.NewGuid();
        var queue2Id = Guid.NewGuid();
        var appId = Guid.NewGuid();
        var pcfId = Guid.NewGuid();
        var msappBytes = BuildValidMsappZip();

        using var srcFake = new FakeSdkClient();
        srcFake.OnExecute = req =>
        {
            if (req is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["OrganizationId"] = srcOrgId } };
            if (req is InitializeFileBlocksDownloadRequest)
                return new InitializeFileBlocksDownloadResponse
                {
                    Results = { ["FileContinuationToken"] = "tok2", ["FileSizeInBytes"] = (long)msappBytes.Length, ["FileName"] = "p.msapp" }
                };
            if (req is DownloadBlockRequest)
                return new DownloadBlockResponse { Results = { ["Data"] = msappBytes } };
            throw new InvalidOperationException($"Unexpected src Execute: {req.GetType().Name}");
        };
        srcFake.OnRetrieve = (entity, id, _) => entity switch
        {
            "pluginassembly" => new Entity("pluginassembly", id)
            {
                ["name"] = "Contoso.ReaPlugin",
                ["version"] = "1.0.0.0",
                ["sourcetype"] = new OptionSetValue(0),
                ["isolationmode"] = new OptionSetValue(2),
                ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("MZ_DLL"))
            },
            "canvasapp" => new Entity("canvasapp", id)
            {
                ["name"] = "con_page_meta",
                ["displayname"] = "Meta Page",
                ["canvasapptype"] = new OptionSetValue(2)
            },
            "customcontrol" => new Entity("customcontrol", id)
            {
                ["name"] = "con_Contoso.Widget",
                ["version"] = "1.0.0",
                ["manifest"] = "<manifest><control namespace=\"Contoso\" constructor=\"Widget\" version=\"1.0.0\"><resources><code path=\"index.ts\" order=\"1\"/></resources></control></manifest>"
            },
            _ => throw new InvalidOperationException($"Unexpected src Retrieve: {entity}")
        };
        srcFake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "msdyn_componentlayer")
            {
                return new EntityCollection(
                [
                    new Entity("msdyn_componentlayer", Guid.NewGuid())
                    {
                        ["msdyn_order"] = 1,
                        ["msdyn_solutionname"] = "ContosoManaged",
                        ["msdyn_changes"] = "{\"ChangedProperties\":[\"formxml\"]}"
                    }
                ]);
            }
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", solId) { ["uniquename"] = "ContosoManaged", ["ismanaged"] = true }]);
            if (qe.EntityName == "solutioncomponent")
                return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = stepInSol }]);
            if (qe.EntityName == "plugintype")
                return new EntityCollection([new Entity("plugintype", typeId) { ["typename"] = "Contoso.ReaPlugin.OnUpdate" }]);
            if (qe.EntityName == "sdkmessageprocessingstep")
            {
                return new EntityCollection(
                [
                    new Entity("sdkmessageprocessingstep", stepInSol)
                    {
                        ["plugintypeid"] = new EntityReference("plugintype", typeId),
                        ["name"] = "StepInSol",
                        ["stage"] = new OptionSetValue(40),
                        ["mode"] = new OptionSetValue(0),
                        ["rank"] = 1,
                        ["configuration"] = "secret-ish-unsecure",
                        ["msg.name"] = new AliasedValue("sdkmessage", "name", "Update"),
                        ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "account")
                    },
                    new Entity("sdkmessageprocessingstep", stepOutside)
                    {
                        ["plugintypeid"] = new EntityReference("plugintype", typeId),
                        ["name"] = "StepOutside",
                        ["stage"] = new OptionSetValue(40),
                        ["mode"] = new OptionSetValue(0),
                        ["rank"] = 2,
                        ["msg.name"] = new AliasedValue("sdkmessage", "name", "Create"),
                        ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "account")
                    }
                ]);
            }
            if (qe.EntityName == "queue")
            {
                if (qe.PageInfo.PageNumber == 1)
                    return new EntityCollection([new Entity("queue", queue1Id) { ["name"] = "Queue Page 1" }]) { MoreRecords = true, PagingCookie = "p1" };
                return new EntityCollection([new Entity("queue", queue2Id) { ["name"] = "Queue Page 2" }]) { MoreRecords = false };
            }
            if (qe.EntityName == "webresource")
            {
                return new EntityCollection([new Entity("webresource", Guid.NewGuid())
                {
                    ["name"] = "cc_Contoso.Widget/bundle.js",
                    ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("console.log('widget');"))
                }]);
            }
            return new EntityCollection();
        };

        var createdOnDst = new HashSet<Guid>();
        using var dstFake = new FakeSdkClient();
        dstFake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["OrganizationId"] = dstOrgId } },
            Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer => BuildMetadataResponse(rer.LogicalName),
            _ => throw new InvalidOperationException($"Unexpected dst Execute: {req.GetType().Name}")
        };
        dstFake.OnRetrieve = (entity, id, _) =>
        {
            if (createdOnDst.Contains(id))
                return new Entity(entity, id);
            throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
                new System.ServiceModel.FaultReason("Does Not Exist"));
        };
        dstFake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "ContosoUnmanaged", ["ismanaged"] = false }]);
            return new EntityCollection();
        };
        dstFake.OnCreate = e =>
        {
            var id = e.Id != Guid.Empty ? e.Id : Guid.NewGuid();
            createdOnDst.Add(id);
            return id;
        };

        using var srcBundle = Bundle("PROD", srcFake, host: "prod.crm.dynamics.com");
        using var dstBundle = Bundle("DEV2", dstFake, host: "dev2.crm.dynamics.com");
        using var dstDryBundle = Bundle("DEV2_DRY", dstFake, dryRun: true, host: "dev2-dry.crm.dynamics.com");
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase)
        {
            ["PROD"] = srcBundle,
            ["DEV2"] = dstBundle,
            ["DEV2_DRY"] = dstDryBundle
        });
        var adminTool = new ManageAdminTool(resolver);

        // 6/8: rea_layer_delta via ManageAdminTool
        var rDelta = await adminTool.InvokeAsync(resource: "solution", action: "rea_layer_delta",
            target: formId.ToString("D"), solution_name: "ContosoManaged",
            payload: new JsonObject { ["source_env"] = "PROD", ["component_type"] = 60 });
        Assert.IsFalse(rDelta.IsError == true, rDelta.Content[0].ToString());
        StringAssert.Contains(rDelta.StructuredContent?.GetRawText() ?? "", "formxml");

        // 7/8: rea_plugin via ManageAdminTool (missing solution_name rejected; with solution_name scoped to type=92 & unsecure config redacted by default)
        var rPluginNoSol = await adminTool.InvokeAsync(resource: "solution", action: "rea_plugin",
            target: asmId.ToString("D"), payload: new JsonObject { ["source_env"] = "PROD" });
        Assert.IsTrue(rPluginNoSol.IsError == true);
        StringAssert.Contains(rPluginNoSol.Content[0].ToString(), "source_solution");

        var rPluginOk = await adminTool.InvokeAsync(resource: "solution", action: "rea_plugin",
            target: asmId.ToString("D"), solution_name: "ContosoManaged",
            payload: new JsonObject { ["source_env"] = "PROD" });
        Assert.IsFalse(rPluginOk.IsError == true, rPluginOk.Content[0].ToString());
        var pluginJson = rPluginOk.StructuredContent?.GetRawText() ?? "";
        StringAssert.Contains(pluginJson, "StepInSol");
        Assert.IsFalse(pluginJson.Contains("StepOutside", StringComparison.Ordinal), "Step outside solution must be excluded.");
        Assert.IsFalse(pluginJson.Contains("secret-ish-unsecure", StringComparison.Ordinal), "UnsecureConfiguration must be redacted by default.");

        // 8/8: rea_replay_config via ManageAdminTool (dry-run blocked; paged replay with record_ids filter succeeds)
        var replayCpDir = CreateVerifiedCheckpointDir(srcOrgId, dstOrgId, solId, "ContosoManaged", "ContosoUnmanaged", "1.0.0.0", targetExistedAtPreflight: true, allowReuseUnmanaged: true);
        try
        {
            var rReplayDry = await adminTool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2_DRY",
                    ["checkpoint_dir"] = replayCpDir,
                    ["tables"] = new JsonArray("queue"),
                    ["record_ids"] = new JsonArray(queue2Id.ToString("D"))
                });
            Assert.IsTrue(rReplayDry.IsError == true);
            StringAssert.Contains(rReplayDry.Content[0].ToString(), "dry-run");
            Assert.AreEqual(0, createdOnDst.Count);

            var rReplayOk = await adminTool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = replayCpDir,
                    ["tables"] = new JsonArray("queue"),
                    ["record_ids"] = new JsonArray(queue2Id.ToString("D"))
                });
            Assert.IsFalse(rReplayOk.IsError == true, rReplayOk.Content[0].ToString());
            Assert.IsTrue(createdOnDst.Contains(queue2Id), "Page-2 record matched by record_ids must be replayed.");
            Assert.IsFalse(createdOnDst.Contains(queue1Id), "Record outside record_ids filter must not be replayed.");
        }
        finally
        {
            try { Directory.Delete(replayCpDir, recursive: true); } catch { }
        }

        // InspectMetadataTool facade: pages detail & custom_controls bundle_info
        var inspectTool = new InspectMetadataTool(resolver);
        var rPageDetail = await inspectTool.InvokeAsync(
            resource: "pages", name: appId.ToString("D"), env: "PROD",
            options: new JsonObject { ["action"] = "detail" });
        Assert.IsFalse(rPageDetail.IsError == true, rPageDetail.Content[0].ToString());
        StringAssert.Contains(rPageDetail.StructuredContent?.GetRawText() ?? "", "con_page_meta");

        var rBundleInfo = await inspectTool.InvokeAsync(
            resource: "custom_controls", name: pcfId.ToString("D"), env: "PROD",
            options: new JsonObject { ["action"] = "bundle_info" });
        Assert.IsFalse(rBundleInfo.IsError == true, rBundleInfo.Content[0].ToString());
        StringAssert.Contains(rBundleInfo.StructuredContent?.GetRawText() ?? "", "con_Contoso.Widget");

        Assert.AreEqual(0, resolver.ActiveLeases);
    }

    [TestMethod]
    public async Task ReaReplayConfig_R3_01_R3_03_BlocksEmptyRecordIds_InvalidGuids_MissingPreflight_VersionDrift_And_ConfirmsFullTable()
    {
        var srcOrgId = Guid.NewGuid();
        var dstOrgId = Guid.NewGuid();
        var srcSolId = Guid.NewGuid();
        var liveVersion = "1.0.0.0";
        var q1 = Guid.NewGuid();
        var q2 = Guid.NewGuid();

        var srcReads = 0;
        var dstCreates = 0;
        var dstUpdates = 0;
        var dstDeletes = 0;
        var dstSetStates = 0;

        using var srcFake = new FakeSdkClient();
        srcFake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["OrganizationId"] = srcOrgId } }
            : throw new InvalidOperationException();
        srcFake.OnRetrieveMultiple = q =>
        {
            srcReads++;
            var qe = (QueryExpression)q;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", srcSolId) { ["uniquename"] = "ContosoManaged", ["ismanaged"] = true, ["version"] = liveVersion }]);
            if (qe.EntityName == "queue")
                return new EntityCollection([new Entity("queue", q1) { ["name"] = "Q1" }, new Entity("queue", q2) { ["name"] = "Q2" }]);
            return new EntityCollection();
        };

        using var dstFake = new FakeSdkClient();
        dstFake.OnExecute = req =>
        {
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["OrganizationId"] = dstOrgId } };
            if (req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer) return BuildMetadataResponse(rer.LogicalName);
            if (req is SetStateRequest) { dstSetStates++; return new SetStateResponse(); }
            throw new InvalidOperationException();
        };
        dstFake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "ContosoUnmanaged", ["ismanaged"] = false }]);
            return new EntityCollection();
        };
        dstFake.OnRetrieve = (_, _, _) => throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
            new System.ServiceModel.FaultReason("Does Not Exist"));
        dstFake.OnCreate = e => { dstCreates++; return e.Id != Guid.Empty ? e.Id : Guid.NewGuid(); };
        dstFake.OnUpdate = _ => dstUpdates++;
        dstFake.OnDelete = (_, _) => dstDeletes++;

        using var srcBundle = Bundle("PROD", srcFake, host: "prod.crm.dynamics.com");
        using var dstBundle = Bundle("DEV2", dstFake, host: "dev2.crm.dynamics.com", bypassElicitation: false);
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase)
        {
            ["PROD"] = srcBundle,
            ["DEV2"] = dstBundle
        });

        var confirmCallbacks = 0;
        var toolAccept = new ManageAdminTool(resolver)
        {
            ConfirmationHandler = (_, _) => AcceptConfirm("confirmFullTableReplay", () => confirmCallbacks++)
        };

        var validCpDir = CreateVerifiedCheckpointDir(srcOrgId, dstOrgId, srcSolId, "ContosoManaged", "ContosoUnmanaged", liveVersion, targetExistedAtPreflight: true, allowReuseUnmanaged: true);
        try
        {
            // 1. R3-01: record_ids=[] rejected BEFORE any I/O
            var rEmpty = await toolAccept.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = validCpDir, ["tables"] = new JsonArray("queue"), ["record_ids"] = new JsonArray() });
            Assert.IsTrue(rEmpty.IsError == true);
            StringAssert.Contains(rEmpty.Content[0].ToString(), "cannot be empty");
            Assert.AreEqual(0, srcReads);
            Assert.AreEqual(0, confirmCallbacks);
            Assert.AreEqual(0, dstCreates);
            Assert.AreEqual(0, dstUpdates);
            Assert.AreEqual(0, dstDeletes);
            Assert.AreEqual(0, dstSetStates);

            // 2. R3-01: Invalid GUID & Guid.Empty rejected BEFORE any I/O
            var rBadGuid = await toolAccept.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = validCpDir, ["tables"] = new JsonArray("queue"), ["record_ids"] = new JsonArray(Guid.Empty.ToString("D")) });
            Assert.IsTrue(rBadGuid.IsError == true);
            StringAssert.Contains(rBadGuid.Content[0].ToString(), "Invalid GUID");
            Assert.AreEqual(0, srcReads);
            Assert.AreEqual(0, dstCreates);
            Assert.AreEqual(0, dstUpdates);
            Assert.AreEqual(0, dstDeletes);
            Assert.AreEqual(0, dstSetStates);

            // 3. R3-03: Missing target_solution rejected BEFORE any I/O even with accepting handler
            var rNoTargetSol = await toolAccept.InvokeAsync(resource: "solution", action: "rea_replay_config",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = validCpDir, ["tables"] = new JsonArray("queue"), ["record_ids"] = new JsonArray(q1.ToString("D")) });
            Assert.IsTrue(rNoTargetSol.IsError == true);
            StringAssert.Contains(rNoTargetSol.Content[0].ToString(), "target_solution");
            Assert.AreEqual(0, srcReads);
            Assert.AreEqual(0, dstCreates);

            // 4. R3-03: Checkpoint manifest version drift blocks rea_replay_config with 0 writes
            var driftCpDir = CreateVerifiedCheckpointDir(srcOrgId, dstOrgId, srcSolId, "ContosoManaged", "ContosoUnmanaged", "0.9.0.0", targetExistedAtPreflight: true, allowReuseUnmanaged: true);
            try
            {
                var rDrift = await toolAccept.InvokeAsync(resource: "solution", action: "rea_replay_config",
                    solution_name: "ContosoUnmanaged",
                    payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = driftCpDir, ["tables"] = new JsonArray("queue"), ["record_ids"] = new JsonArray(q1.ToString("D")) });
                Assert.IsTrue(rDrift.IsError == true);
                StringAssert.Contains(rDrift.Content[0].ToString(), "sourceVersion");
                Assert.AreEqual(0, confirmCallbacks);
                Assert.AreEqual(0, dstCreates);
                Assert.AreEqual(0, dstUpdates);
                Assert.AreEqual(0, dstDeletes);
                Assert.AreEqual(0, dstSetStates);
            }
            finally
            {
                try { Directory.Delete(driftCpDir, recursive: true); } catch { }
            }

            // 5. R3-01: Omitted record_ids without confirmation handler (unsupported) -> blocked, 0 writes
            var toolNoHandler = new ManageAdminTool(resolver);
            var rFullUnsupported = await toolNoHandler.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = validCpDir, ["tables"] = new JsonArray("queue") });
            StringAssert.Contains(rFullUnsupported.StructuredContent?.GetRawText() ?? "", "confirmation_unavailable");
            Assert.AreEqual(0, dstCreates);
            Assert.AreEqual(0, dstUpdates);
            Assert.AreEqual(0, dstDeletes);
            Assert.AreEqual(0, dstSetStates);

            // 6. R3-01: Omitted record_ids with declined handler -> blocked, 0 writes
            var declineCount = 0;
            var toolDecline = new ManageAdminTool(resolver)
            {
                ConfirmationHandler = (_, _) => { declineCount++; return Task.FromResult(new ElicitResult { Action = "decline" }); }
            };
            var rFullDecline = await toolDecline.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = validCpDir, ["tables"] = new JsonArray("queue") });
            StringAssert.Contains(rFullDecline.StructuredContent?.GetRawText() ?? "", "confirmation_declined");
            Assert.AreEqual(1, declineCount);
            Assert.AreEqual(0, dstCreates);
            Assert.AreEqual(0, dstUpdates);
            Assert.AreEqual(0, dstDeletes);
            Assert.AreEqual(0, dstSetStates);

            // 7. R3-01: Omitted record_ids with accepted handler -> confirmed once, replays all 2 queues
            var rFullAccept = await toolAccept.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = validCpDir, ["tables"] = new JsonArray("queue") });
            Assert.IsFalse(rFullAccept.IsError == true, rFullAccept.Content[0].ToString());
            Assert.AreEqual(1, confirmCallbacks);
            Assert.AreEqual(2, dstCreates);
            Assert.AreEqual(0, resolver.ActiveLeases);
        }
        finally
        {
            try { Directory.Delete(validCpDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaReplayConfig_R3_04_CheckpointWriteFailureReturnsPartial_And_RetryIsIdempotent()
    {
        var srcOrgId = Guid.NewGuid();
        var dstOrgId = Guid.NewGuid();
        var srcSolId = Guid.NewGuid();
        var q1 = Guid.NewGuid();

        using var srcFake = new FakeSdkClient();
        srcFake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["OrganizationId"] = srcOrgId } }
            : throw new InvalidOperationException();
        srcFake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", srcSolId) { ["uniquename"] = "ContosoManaged", ["ismanaged"] = true, ["version"] = "1.0.0.0" }]);
            if (qe.EntityName == "queue")
                return new EntityCollection([new Entity("queue", q1) { ["name"] = "Q1" }]);
            return new EntityCollection();
        };

        var dstCreated = new Dictionary<Guid, Entity>();
        var dstCreateCalls = 0;
        using var dstFake = new FakeSdkClient();
        dstFake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["OrganizationId"] = dstOrgId } },
            Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer => BuildMetadataResponse(rer.LogicalName),
            _ => throw new InvalidOperationException()
        };
        dstFake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "ContosoUnmanaged", ["ismanaged"] = false }]);
            return new EntityCollection();
        };
        dstFake.OnRetrieve = (entity, id, _) =>
        {
            if (dstCreated.TryGetValue(id, out var existing))
                return existing;
            throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
                new System.ServiceModel.FaultReason("Does Not Exist"));
        };
        Action? onPostCreate = null;
        dstFake.OnCreate = e =>
        {
            dstCreateCalls++;
            var id = e.Id != Guid.Empty ? e.Id : Guid.NewGuid();
            dstCreated[id] = new Entity(e.LogicalName, id) { ["name"] = e.GetAttributeValue<string>("name") };
            onPostCreate?.Invoke();
            return id;
        };

        using var srcBundle = Bundle("PROD", srcFake, host: "prod.crm.dynamics.com");
        using var dstBundle = Bundle("DEV2", dstFake, host: "dev2.crm.dynamics.com");
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase)
        {
            ["PROD"] = srcBundle,
            ["DEV2"] = dstBundle
        });
        var tool = new ManageAdminTool(resolver);

        var cpDir = Path.Combine(Path.GetTempPath(), "devkit-rea-r3-04-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cpDir);
        try
        {
            File.WriteAllText(Path.Combine(cpDir, "manifest.json"), JsonSerializer.Serialize(new
            {
                sourceEnv = "PROD",
                targetEnv = "DEV2",
                sourceOrgId = srcOrgId.ToString("D"),
                targetOrgId = dstOrgId.ToString("D"),
                sourceSolutionId = srcSolId.ToString("D"),
                sourceSolutionName = "ContosoManaged",
                sourceVersion = "1.0.0.0",
                targetSolutionName = "ContosoUnmanaged",
                targetExistedAtPreflight = false,
                allowReuseUnmanaged = false
            }));
            // Simulate post-write progress.json failure AFTER Create succeeds (pre-existing directory is rejected pre-I/O by R5-01)
            var progressPath = Path.Combine(cpDir, "progress.json");
            onPostCreate = () => { if (!Directory.Exists(progressPath)) Directory.CreateDirectory(progressPath); };
            var idMapPath = Path.Combine(cpDir, "id-map.json");

            var rPartial = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cpDir,
                    ["id_map_path"] = idMapPath,
                    ["tables"] = new JsonArray("queue"),
                    ["record_ids"] = new JsonArray(q1.ToString("D"))
                });

            Assert.IsTrue(rPartial.IsError == true, "McpToolResults.Partial sets IsError=true so callers do not treat checkpoint failure as full success.");
            StringAssert.Contains(rPartial.Content[0].ToString(), "[Partial]");
            var partialJson = rPartial.StructuredContent?.GetRawText() ?? "";
            StringAssert.Contains(partialJson, "checkpoint_write_failed");
            StringAssert.Contains(rPartial.Content[0].ToString(), "failed to update progress.json");
            Assert.AreEqual(1, dstCreateCalls);
            Assert.IsTrue(File.Exists(idMapPath), "id-map.json must still be persisted atomically.");

            // Repair progress.json and retry — id-map.json ensures 0 duplicate creates
            Directory.Delete(progressPath, recursive: true);
            File.WriteAllText(progressPath, "{\"batches\":{}}");
            var rRetry = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cpDir,
                    ["id_map_path"] = idMapPath,
                    ["tables"] = new JsonArray("queue"),
                    ["record_ids"] = new JsonArray(q1.ToString("D"))
                });

            Assert.IsFalse(rRetry.IsError == true, rRetry.Content[0].ToString());
            Assert.AreEqual(1, dstCreateCalls, "Retry after partial checkpoint failure must NOT create duplicate records.");
            StringAssert.Contains(File.ReadAllText(Path.Combine(cpDir, "progress.json")), "\"replay_config\"");
        }
        finally
        {
            try { Directory.Delete(cpDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaScanGuids_R3_06_BlocksSymlinkEscape_UnverifiedWorkspace_And_EnforcesPhysicalBoundary()
    {
        var oldGuid = Guid.NewGuid();
        var newGuid = Guid.NewGuid();
        var idMap = new IdMapStore();
        idMap.Record(oldGuid, newGuid, "queue", "SupportQueue");

        var baseTmp = Path.Combine(Path.GetTempPath(), "devkit-rea-r3-06-" + Guid.NewGuid().ToString("N"));
        var wsRoot = Path.Combine(baseTmp, "workspace");
        var outsideDir = Path.Combine(baseTmp, "outside");
        Directory.CreateDirectory(wsRoot);
        Directory.CreateDirectory(outsideDir);

        try
        {
            var idMapPath = Path.Combine(baseTmp, "id-map.json");
            idMap.SaveToFile(idMapPath);

            var outsideFile = Path.Combine(outsideDir, "secret.cs");
            var originalOutsideText = $"var q = new Guid(\"{oldGuid:D}\");";
            File.WriteAllText(outsideFile, originalOutsideText);

            var insideFile = Path.Combine(wsRoot, "valid.cs");
            File.WriteAllText(insideFile, $"var q = new Guid(\"{oldGuid:D}\");");

            using var fake = new FakeSdkClient();
            using var bundle = Bundle("DEV2", fake);
            var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase) { ["DEV2"] = bundle });

            var acceptCallbacks = 0;
            Task<ElicitResult> Accept(ElicitRequestParams _, CancellationToken __)
            {
                acceptCallbacks++;
                return Task.FromResult(new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement> { ["confirmBulkGuidRewrite"] = JsonSerializer.SerializeToElement(true) }
                });
            }

            // 1. Fail closed when WorkspaceResolver returns empty/unverifiable workspace
            var toolEmptyWs = new ManageAdminTool(resolver)
            {
                WorkspaceResolver = _ => Task.FromResult(""),
                ConfirmationHandler = Accept
            };
            var rEmptyWs = await toolEmptyWs.InvokeAsync(resource: "solution", action: "rea_scan_guids",
                payload: new JsonObject { ["directory"] = wsRoot, ["id_map_path"] = idMapPath, ["rewrite"] = true });
            Assert.IsTrue(rEmptyWs.IsError == true);
            StringAssert.Contains(rEmptyWs.Content[0].ToString(), "workspace root could not be resolved");
            Assert.AreEqual(0, acceptCallbacks);
            Assert.AreEqual($"var q = new Guid(\"{oldGuid:D}\");", File.ReadAllText(insideFile));

            // 2. Symlink inside workspace pointing to outside file -> blocked BEFORE confirmation, outside file untouched
            var symlinkPath = Path.Combine(wsRoot, "escape_link.cs");
            try
            {
                File.CreateSymbolicLink(symlinkPath, outsideFile);
            }
            catch (IOException ex) when (ex.HResult == unchecked((int)0x80070522))
            {
                Assert.Inconclusive("Creating symbolic links on Windows requires Developer Mode or Administrator privileges.");
            }

            var toolWithWs = new ManageAdminTool(resolver)
            {
                WorkspaceResolver = _ => Task.FromResult(wsRoot),
                ConfirmationHandler = Accept
            };
            var rSymlink = await toolWithWs.InvokeAsync(resource: "solution", action: "rea_scan_guids",
                payload: new JsonObject { ["directory"] = wsRoot, ["id_map_path"] = idMapPath, ["rewrite"] = true });
            Assert.IsTrue(rSymlink.IsError == true);
            StringAssert.Contains(rSymlink.Content[0].ToString(), "symlink/reparse");
            Assert.AreEqual(0, acceptCallbacks);
            Assert.AreEqual(originalOutsideText, File.ReadAllText(outsideFile), "Outside file must NEVER be modified via symlink.");

            // Remove symlink and verify valid rewrite succeeds after confirmation
            File.Delete(symlinkPath);
            var rValid = await toolWithWs.InvokeAsync(resource: "solution", action: "rea_scan_guids",
                payload: new JsonObject { ["directory"] = wsRoot, ["id_map_path"] = idMapPath, ["rewrite"] = true });
            Assert.IsFalse(rValid.IsError == true, rValid.Content[0].ToString());
            Assert.AreEqual(1, acceptCallbacks);
            StringAssert.Contains(File.ReadAllText(insideFile), newGuid.ToString("D"));
        }
        finally
        {
            try { Directory.Delete(baseTmp, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaCanvasApp_R3_07_OversizedMsappRejectedViaPublicMcpFacades()
    {
        var appId = Guid.NewGuid();
        // Build cumulative 60 MB decompressed .msapp (3 x 20 MB highly compressible entries)
        byte[] bombBytes;
        using (var ms = new MemoryStream())
        {
            using (var arc = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var h = arc.CreateEntry("Header.json");
                using (var hs = h.Open()) { var b = Encoding.UTF8.GetBytes("{\"DocVersion\":\"1.340\"}"); hs.Write(b, 0, b.Length); }
                var chunk = new byte[64 * 1024];
                Array.Fill(chunk, (byte)' ');
                for (var i = 0; i < 3; i++)
                {
                    var e = arc.CreateEntry($"Controls/c{i}.json", CompressionLevel.Optimal);
                    using var es = e.Open();
                    var p = Encoding.UTF8.GetBytes("{\"x\":\"");
                    var s = Encoding.UTF8.GetBytes("\"}");
                    es.Write(p, 0, p.Length);
                    var rem = (20 * 1024 * 1024) - p.Length - s.Length;
                    while (rem > 0)
                    {
                        var n = Math.Min(rem, chunk.Length);
                        es.Write(chunk, 0, n);
                        rem -= n;
                    }
                    es.Write(s, 0, s.Length);
                }
            }
            bombBytes = ms.ToArray();
        }

        using var srcFake = new FakeSdkClient();
        srcFake.OnRetrieve = (entity, id, _) => new Entity("canvasapp", id)
        {
            ["name"] = "con_bomb_app",
            ["displayname"] = "Bomb App",
            ["canvasapptype"] = new OptionSetValue(2)
        };
        srcFake.OnExecute = req =>
        {
            if (req is InitializeFileBlocksDownloadRequest)
                return new InitializeFileBlocksDownloadResponse
                {
                    Results = { ["FileContinuationToken"] = "t1", ["FileSizeInBytes"] = (long)bombBytes.Length, ["FileName"] = "bomb.msapp" }
                };
            if (req is DownloadBlockRequest)
                return new DownloadBlockResponse { Results = { ["Data"] = bombBytes } };
            throw new InvalidOperationException();
        };

        using var srcBundle = Bundle("PROD", srcFake, host: "prod.crm.dynamics.com");
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase) { ["PROD"] = srcBundle });

        // 1. ManageAdminTool rea_canvas_app extract -> blocked by 50 MB aggregate cap
        var adminTool = new ManageAdminTool(resolver);
        var rAdmin = await adminTool.InvokeAsync(resource: "solution", action: "rea_canvas_app",
            target: appId.ToString("D"),
            payload: new JsonObject { ["mode"] = "extract", ["source_env"] = "PROD" });
        Assert.IsTrue(rAdmin.IsError == true);
        StringAssert.Contains(rAdmin.Content[0].ToString(), "exceeds maximum allowed size");

        // 2. InspectMetadataTool pages detail -> blocked by 50 MB aggregate cap
        var inspectTool = new InspectMetadataTool(resolver);
        var rInspect = await inspectTool.InvokeAsync(resource: "pages", name: appId.ToString("D"), env: "PROD",
            options: new JsonObject { ["action"] = "detail" });
        Assert.IsTrue(rInspect.IsError == true);
        StringAssert.Contains(rInspect.Content[0].ToString(), "exceeds maximum allowed size");
    }

    [TestMethod]
    public async Task ReaReplayConfig_R3_12_SeedOnlyScopeReadsAndWritesOnlySeedTables_NeverPullsEnterpriseConfigOrder()
    {
        var srcOrgId = Guid.NewGuid();
        var dstOrgId = Guid.NewGuid();
        var srcSolId = Guid.NewGuid();
        var seedId = Guid.NewGuid();
        var queriedDataTables = new List<string>();
        var createdTables = new List<string>();
        var srcSdkCalls = 0;

        using var srcFake = new FakeSdkClient();
        srcFake.OnExecute = req =>
        {
            srcSdkCalls++;
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["OrganizationId"] = srcOrgId } };
            throw new InvalidOperationException();
        };
        srcFake.OnRetrieveMultiple = query =>
        {
            srcSdkCalls++;
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", srcSolId) { ["uniquename"] = "ContosoManaged", ["ismanaged"] = true, ["version"] = "1.0.0.0" }]);
            queriedDataTables.Add(qe.EntityName);
            if (qe.EntityName == "con_customseed")
                return new EntityCollection([new Entity("con_customseed", seedId) { ["con_name"] = "Seed1" }]);
            return new EntityCollection();
        };

        using var dstFake = new FakeSdkClient();
        dstFake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["OrganizationId"] = dstOrgId } },
            Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer => BuildMetadataResponse(rer.LogicalName),
            _ => throw new InvalidOperationException()
        };
        dstFake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "ContosoUnmanaged", ["ismanaged"] = false }]);
            return new EntityCollection();
        };
        dstFake.OnRetrieve = (_, _, _) => throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
            new System.ServiceModel.FaultReason("Does Not Exist"));
        dstFake.OnCreate = e => { createdTables.Add(e.LogicalName); return e.Id != Guid.Empty ? e.Id : Guid.NewGuid(); };

        using var srcBundle = Bundle("PROD", srcFake, host: "prod.crm.dynamics.com");
        using var dstBundle = Bundle("DEV2", dstFake, host: "dev2.crm.dynamics.com");
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase)
        {
            ["PROD"] = srcBundle,
            ["DEV2"] = dstBundle
        });

        var confirmCount = 0;
        var tool = new ManageAdminTool(resolver)
        {
            ConfirmationHandler = (_, _) => { confirmCount++; return AcceptConfirm("confirmFullTableReplay"); }
        };

        var cpDir = CreateVerifiedCheckpointDir(srcOrgId, dstOrgId, srcSolId, "ContosoManaged", "ContosoUnmanaged", "1.0.0.0", targetExistedAtPreflight: true, allowReuseUnmanaged: true);
        try
        {
            // 1. Empty tables=[] with omitted seed_tables -> rejected BEFORE any Dataverse I/O
            var rEmpty = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cpDir,
                    ["tables"] = new JsonArray()
                });
            Assert.IsTrue(rEmpty.IsError == true);
            StringAssert.Contains(rEmpty.Content[0].ToString(), "payload.tables cannot be empty");
            Assert.AreEqual(0, srcSdkCalls, "Empty table scope must fail BEFORE any Dataverse call.");
            Assert.AreEqual(0, confirmCount);

            // 2. Seed-only (seed_tables supplied, tables omitted) -> reads & writes ONLY con_customseed (never queue/sla/routingrule/etc.)
            var rSeedOnly = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cpDir,
                    ["seed_tables"] = new JsonArray("con_customseed")
                });
            Assert.IsFalse(rSeedOnly.IsError == true, rSeedOnly.Content[0].ToString());
            Assert.AreEqual(1, confirmCount);
            CollectionAssert.AreEqual(new[] { "con_customseed" }, queriedDataTables);
            CollectionAssert.AreEqual(new[] { "con_customseed" }, createdTables);
        }
        finally
        {
            try { Directory.Delete(cpDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaValidation_R3_13_R3_14_RejectsMalformedPayloadBeforeAnyIo_And_IndependentUnsupportedConfirmationChecks()
    {
        var anyDataverseCalls = 0;
        using var srcFake = new FakeSdkClient();
        srcFake.OnExecute = _ => { anyDataverseCalls++; throw new InvalidOperationException(); };
        srcFake.OnRetrieve = (_, _, _) => { anyDataverseCalls++; throw new InvalidOperationException(); };
        srcFake.OnRetrieveMultiple = _ => { anyDataverseCalls++; throw new InvalidOperationException(); };

        using var dstFake = new FakeSdkClient();
        dstFake.OnExecute = _ => { anyDataverseCalls++; throw new InvalidOperationException(); };
        dstFake.OnRetrieve = (_, _, _) => { anyDataverseCalls++; throw new InvalidOperationException(); };
        dstFake.OnRetrieveMultiple = _ => { anyDataverseCalls++; throw new InvalidOperationException(); };

        using var srcBundle = Bundle("PROD", srcFake, host: "prod.crm.dynamics.com");
        using var dstBundle = Bundle("DEV2", dstFake, host: "dev2.crm.dynamics.com");
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase)
        {
            ["PROD"] = srcBundle,
            ["DEV2"] = dstBundle
        });

        var confirmCallbacks = 0;
        var tool = new ManageAdminTool(resolver)
        {
            ConfirmationHandler = (_, _) => { confirmCallbacks++; return AcceptConfirm("confirmMiniSolutionImport"); }
        };

        var unusedOutDir = Path.Combine(Path.GetTempPath(), "devkit-rea-r3-13-" + Guid.NewGuid().ToString("N"));
        try
        {
            // 1. Malformed connection_reference_map (string instead of JSON object) -> blocked BEFORE I/O and BEFORE creating output_dir
            var rBadMapType = await tool.InvokeAsync(resource: "solution", action: "rea_canvas_app",
                target: "con_app", solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["mode"] = "deploy",
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = unusedOutDir,
                    ["output_dir"] = unusedOutDir,
                    ["connection_reference_map"] = "not-an-object"
                });
            Assert.IsTrue(rBadMapType.IsError == true);
            StringAssert.Contains(rBadMapType.Content[0].ToString(), "connection_reference_map must be a JSON object");
            Assert.AreEqual(0, anyDataverseCalls);
            Assert.AreEqual(0, confirmCallbacks);
            Assert.IsFalse(Directory.Exists(unusedOutDir), "Filesystem writes must NOT occur when payload validation fails.");

            // 2. Malformed connection_reference_map entry value (number instead of string) -> blocked BEFORE I/O
            var rBadMapVal = await tool.InvokeAsync(resource: "solution", action: "rea_canvas_app",
                target: "con_app", solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["mode"] = "deploy",
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = unusedOutDir,
                    ["connection_reference_map"] = new JsonObject { ["con_old"] = 42 }
                });
            Assert.IsTrue(rBadMapVal.IsError == true);
            StringAssert.Contains(rBadMapVal.Content[0].ToString(), "must be a non-empty string value");
            Assert.AreEqual(0, anyDataverseCalls);

            // 3. Missing/non-existent id_map_path in rea_canvas_app deploy -> blocked BEFORE I/O
            var rBadIdMap = await tool.InvokeAsync(resource: "solution", action: "rea_canvas_app",
                target: "con_app", solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["mode"] = "deploy",
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = unusedOutDir,
                    ["id_map_path"] = Path.Combine(unusedOutDir, "missing-id-map.json")
                });
            Assert.IsTrue(rBadIdMap.IsError == true);
            StringAssert.Contains(rBadIdMap.Content[0].ToString(), "id_map_path");
            Assert.AreEqual(0, anyDataverseCalls);

            // 4. rea_scan_guids validates missing id_map_path BEFORE checking Directory.Exists(directory)
            var rScanNoIdMap = await tool.InvokeAsync(resource: "solution", action: "rea_scan_guids",
                payload: new JsonObject { ["directory"] = unusedOutDir });
            Assert.IsTrue(rScanNoIdMap.IsError == true);
            StringAssert.Contains(rScanNoIdMap.Content[0].ToString(), "payload.id_map_path is required");
            Assert.AreEqual(0, anyDataverseCalls);
        }
        finally
        {
            try { if (Directory.Exists(unusedOutDir)) Directory.Delete(unusedOutDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaMutation_R4_02_R4_03_FullTableConfirmationMatrix_And_MandatoryPreflightWorkflow()
    {
        var srcOrgId = Guid.NewGuid();
        var dstOrgId = Guid.NewGuid();
        var srcSolId = Guid.NewGuid();
        var q1 = Guid.NewGuid();
        var targetExists = false;
        var dstCreates = 0;
        var dstUpdates = 0;
        var dstDeletes = 0;
        var dstSetStates = 0;

        using var srcFake = new FakeSdkClient();
        srcFake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["OrganizationId"] = srcOrgId } }
            : throw new InvalidOperationException();
        srcFake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", srcSolId) { ["uniquename"] = "ContosoManaged", ["ismanaged"] = true, ["version"] = "1.0.0.0" }]);
            if (qe.EntityName == "queue")
                return new EntityCollection([new Entity("queue", q1) { ["name"] = "Q1" }]);
            return new EntityCollection();
        };

        using var dstFake = new FakeSdkClient();
        dstFake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["OrganizationId"] = dstOrgId } },
            Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer => BuildMetadataResponse(rer.LogicalName),
            SetStateRequest => new Func<SetStateResponse>(() => { dstSetStates++; return new SetStateResponse(); })(),
            _ => throw new InvalidOperationException()
        };
        dstFake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "solution" && targetExists)
                return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "ContosoUnmanaged", ["ismanaged"] = false }]);
            return new EntityCollection();
        };
        dstFake.OnRetrieve = (_, _, _) => throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
            new System.ServiceModel.FaultReason("Does Not Exist"));
        dstFake.OnCreate = e => { dstCreates++; return e.Id != Guid.Empty ? e.Id : Guid.NewGuid(); };
        dstFake.OnUpdate = _ => dstUpdates++;
        dstFake.OnDelete = (_, _) => dstDeletes++;

        using var srcBundle = Bundle("PROD", srcFake, host: "prod.crm.dynamics.com");
        using var dstBundle = Bundle("DEV2", dstFake, host: "dev2.crm.dynamics.com", bypassElicitation: false);
        using var dstBypassBundle = Bundle("DEV2_BYPASS", dstFake, host: "dev2-b.crm.dynamics.com", bypassElicitation: true);
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase)
        {
            ["PROD"] = srcBundle,
            ["DEV2"] = dstBundle,
            ["DEV2_BYPASS"] = dstBypassBundle
        });

        var cpDir = Path.Combine(Path.GetTempPath(), "devkit-r4-02-03-" + Guid.NewGuid().ToString("N"));
        try
        {
            // R4-03 Valid workflow: Preflight BEFORE target exists -> create target -> mutation allowed
            var toolNoHandler = new ManageAdminTool(resolver);
            var rPreflight = await toolNoHandler.InvokeAsync(resource: "solution", action: "rea_preflight",
                target: "ContosoManaged", solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpDir });
            Assert.IsFalse(rPreflight.IsError == true, rPreflight.Content[0].ToString());
            targetExists = true; // Target unmanaged solution created after preflight

            // R4-02: Explicit record_ids: null -> rejected BEFORE any Dataverse I/O
            var rNullIds = await toolNoHandler.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpDir, ["tables"] = new JsonArray("queue"), ["record_ids"] = null });
            Assert.IsTrue(rNullIds.IsError == true);
            StringAssert.Contains(rNullIds.Content[0].ToString(), "cannot be null");
            Assert.AreEqual(0, dstCreates);

            // R4-03: Direct call with ONLY source_solution (no checkpoint_dir) -> rejected even with accepting handler
            var acceptCallbacks = 0;
            var toolAccept = new ManageAdminTool(resolver)
            {
                ConfirmationHandler = (_, _) => AcceptConfirm("confirmFullTableReplay", () => acceptCallbacks++)
            };
            var rDirectNoCp = await toolAccept.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["source_solution"] = "ContosoManaged", ["tables"] = new JsonArray("queue"), ["record_ids"] = new JsonArray(q1.ToString("D")) });
            Assert.IsTrue(rDirectNoCp.IsError == true);
            StringAssert.Contains(rDirectNoCp.Content[0].ToString(), "checkpoint_dir");
            Assert.AreEqual(0, acceptCallbacks);
            Assert.AreEqual(0, dstCreates);

            // R4-03: Manifest with targetExistedAtPreflight=true and allowReuseUnmanaged=false -> blocked
            var disallowedReuseCp = CreateVerifiedCheckpointDir(srcOrgId, dstOrgId, srcSolId, "ContosoManaged", "ContosoUnmanaged", "1.0.0.0", targetExistedAtPreflight: true, allowReuseUnmanaged: false);
            try
            {
                var rReuseBlocked = await toolAccept.InvokeAsync(resource: "solution", action: "rea_replay_config",
                    solution_name: "ContosoUnmanaged",
                    payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = disallowedReuseCp, ["tables"] = new JsonArray("queue"), ["record_ids"] = new JsonArray(q1.ToString("D")) });
                Assert.IsTrue(rReuseBlocked.IsError == true);
                StringAssert.Contains(rReuseBlocked.Content[0].ToString(), "allow_reuse_unmanaged");
                Assert.AreEqual(0, acceptCallbacks);
                Assert.AreEqual(0, dstCreates);
            }
            finally
            {
                try { Directory.Delete(disallowedReuseCp, recursive: true); } catch { }
            }

            // R4-02 Full 7-row confirmation matrix for omitted record_ids (full-table replay):
            // Row 1: handler=null, bypass=false -> BLOCK
            var r1 = await toolNoHandler.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpDir, ["tables"] = new JsonArray("queue") });
            StringAssert.Contains(r1.StructuredContent?.GetRawText() ?? "", "confirmation_unavailable");
            Assert.AreEqual(0, dstCreates + dstUpdates + dstDeletes + dstSetStates);

            // Row 2: handler=null, bypass=true -> STILL BLOCKED (BypassElicitation MUST NOT auto-approve full-table replay!)
            var r2 = await toolNoHandler.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2_BYPASS", ["checkpoint_dir"] = cpDir, ["tables"] = new JsonArray("queue") });
            StringAssert.Contains(r2.StructuredContent?.GetRawText() ?? "", "confirmation_unavailable");
            Assert.AreEqual(0, dstCreates + dstUpdates + dstDeletes + dstSetStates);

            // Row 3 & 4: handler=decline, bypass=false & bypass=true -> BLOCK
            var declineCb = 0;
            var toolDecline = new ManageAdminTool(resolver)
            {
                ConfirmationHandler = (_, _) => { declineCb++; return Task.FromResult(new ElicitResult { Action = "decline" }); }
            };
            foreach (var envAlias in new[] { "DEV2", "DEV2_BYPASS" })
            {
                var rDec = await toolDecline.InvokeAsync(resource: "solution", action: "rea_replay_config",
                    solution_name: "ContosoUnmanaged",
                    payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = envAlias, ["checkpoint_dir"] = cpDir, ["tables"] = new JsonArray("queue") });
                StringAssert.Contains(rDec.StructuredContent?.GetRawText() ?? "", "confirmation_declined");
                Assert.AreEqual(0, dstCreates + dstUpdates + dstDeletes + dstSetStates);
            }
            Assert.AreEqual(2, declineCb);

            // Row 5: handler=cancel, bypass=false & true -> BLOCK
            var cancelCb = 0;
            var toolCancel = new ManageAdminTool(resolver)
            {
                ConfirmationHandler = (_, _) => { cancelCb++; return Task.FromResult(new ElicitResult { Action = "cancel" }); }
            };
            foreach (var envAlias in new[] { "DEV2", "DEV2_BYPASS" })
            {
                var rCancel = await toolCancel.InvokeAsync(resource: "solution", action: "rea_replay_config",
                    solution_name: "ContosoUnmanaged",
                    payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = envAlias, ["checkpoint_dir"] = cpDir, ["tables"] = new JsonArray("queue") });
                var rCancelJson = rCancel.StructuredContent?.GetRawText() ?? "";
                StringAssert.Contains(rCancelJson, "confirmation_declined");
                StringAssert.Contains(rCancelJson, "\"rawOutcome\":\"cancel\"");
                Assert.AreEqual(0, dstCreates + dstUpdates + dstDeletes + dstSetStates);
            }
            Assert.AreEqual(2, cancelCb);

            // Row 6: handler=accept, bypass=false -> SUCCESS (1 callback, 1 create)
            var rAcc1 = await toolAccept.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpDir, ["tables"] = new JsonArray("queue") });
            Assert.IsFalse(rAcc1.IsError == true, rAcc1.Content[0].ToString());
            Assert.AreEqual(1, acceptCallbacks);
            Assert.AreEqual(1, dstCreates);

            // Row 7: handler=accept, bypass=true -> explicit approval STILL invoked (acceptCallbacks increments to 2); idempotent via persisted id-map.json (0 duplicate creates)
            var rAcc2 = await toolAccept.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2_BYPASS", ["checkpoint_dir"] = cpDir, ["tables"] = new JsonArray("queue") });
            Assert.IsFalse(rAcc2.IsError == true, rAcc2.Content[0].ToString());
            Assert.AreEqual(2, acceptCallbacks);
            Assert.AreEqual(1, dstCreates, "Second run against same checkpoint_dir must be idempotent via persisted id-map.json.");
        }
        finally
        {
            try { Directory.Delete(cpDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaReplayConfig_R4_04_CheckpointConsistency_RecoveryRequired_And_CorruptFiles()
    {
        var srcOrgId = Guid.NewGuid();
        var dstOrgId = Guid.NewGuid();
        var srcSolId = Guid.NewGuid();
        var dstSolId = Guid.NewGuid();
        var qId = Guid.NewGuid();
        var platSrcId = Guid.NewGuid();
        var createdRecords = new Dictionary<(string, Guid), Entity>();
        var dstCreates = 0;
        var dstUpdates = 0;
        var dstDeletes = 0;
        var dstSetStates = 0;

        var src = new FakeSdkClient
        {
            OnExecute = req => req is WhoAmIRequest ? new WhoAmIResponse { ["OrganizationId"] = srcOrgId } : new OrganizationResponse(),
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "solution")
                {
                    var e = new Entity("solution", srcSolId);
                    e["uniquename"] = "ContosoManaged";
                    e["ismanaged"] = true;
                    e["version"] = "1.0.0.0";
                    return new EntityCollection(new[] { e });
                }
                if (q is QueryExpression qe2 && qe2.EntityName == "queue")
                {
                    var row = new Entity("queue", qId);
                    row["queueid"] = qId;
                    row["name"] = "Support Queue";
                    return new EntityCollection(new[] { row });
                }
                if (q is QueryExpression qe3 && qe3.EntityName == "connector")
                {
                    var row = new Entity("connector", platSrcId);
                    row["connectorid"] = platSrcId;
                    row["name"] = "contoso_conn";
                    return new EntityCollection(new[] { row });
                }
                return new EntityCollection();
            }
        };

        Action? onPostCreate = null;
        var dst = new FakeSdkClient
        {
            OnExecute = req =>
            {
                if (req is WhoAmIRequest) return new WhoAmIResponse { ["OrganizationId"] = dstOrgId };
                if (req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer) return BuildMetadataResponse(rer.LogicalName);
                if (req is SetStateRequest) { dstSetStates++; return new OrganizationResponse(); }
                return new OrganizationResponse();
            },
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "solution")
                {
                    var e = new Entity("solution", dstSolId);
                    e["uniquename"] = "ContosoUnmanaged";
                    e["ismanaged"] = false;
                    return new EntityCollection(new[] { e });
                }
                return new EntityCollection();
            },
            OnRetrieve = (entityName, id, _) =>
            {
                if (createdRecords.TryGetValue((entityName, id), out var existing))
                    return existing;
                throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
                    new System.ServiceModel.FaultReason("Does Not Exist"));
            },
            OnCreate = entity =>
            {
                dstCreates++;
                var assignedId = entity.Id != Guid.Empty ? entity.Id : Guid.NewGuid();
                var copy = new Entity(entity.LogicalName, assignedId);
                foreach (var kv in entity.Attributes) copy[kv.Key] = kv.Value;
                createdRecords[(entity.LogicalName, assignedId)] = copy;
                onPostCreate?.Invoke();
                return assignedId;
            },
            OnUpdate = _ => dstUpdates++,
            OnDelete = (_, _) => dstDeletes++
        };

        using var srcBundle = Bundle("PROD", src, host: "prod.crm.dynamics.com");
        using var dstBundle = Bundle("DEV2", dst, host: "dev2.crm.dynamics.com");
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase)
        {
            ["PROD"] = srcBundle,
            ["DEV2"] = dstBundle
        });

        var callbacks = 0;
        var tool = new ManageAdminTool(resolver)
        {
            ConfirmationHandler = (_, _) => { callbacks++; return Task.FromResult(new ElicitResult { Action = "accept" }); }
        };

        // Case 1: Post-write IdMap save fails, progress.json writable -> NEVER mark 'done', mark 'checkpoint_failed'
        var cp1 = CreateVerifiedCheckpointDir(srcOrgId, dstOrgId, srcSolId, "ContosoManaged", "ContosoUnmanaged", "1.0.0.0");
        var blockedIdMapDir = Path.Combine(cp1, "unwritable-idmap-dir");
        onPostCreate = () => { if (!Directory.Exists(blockedIdMapDir)) Directory.CreateDirectory(blockedIdMapDir); };
        try
        {
            var r1 = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cp1,
                    ["id_map_path"] = blockedIdMapDir,
                    ["tables"] = new JsonArray("queue"),
                    ["record_ids"] = new JsonArray(qId.ToString("D"))
                });
            Assert.IsTrue(r1.IsError == true);
            var r1Json = r1.StructuredContent?.GetRawText() ?? "";
            StringAssert.Contains(r1Json, "checkpoint_write_failed");
            StringAssert.Contains(r1Json, "\"batchStatus\":\"checkpoint_failed\"");
            Assert.AreEqual(1, dstCreates);

            var progressText = File.ReadAllText(Path.Combine(cp1, "progress.json"));
            Assert.IsFalse(progressText.Contains("\"done\"", StringComparison.OrdinalIgnoreCase),
                "progress.json MUST NOT record 'done' when IdMap persistence failed: " + progressText);
            StringAssert.Contains(progressText, "checkpoint_failed");

            // Case 1 retry without reconciled id-map: 0 duplicates created, fails closed (R5-04 blocks missing id-map.json when progress recorded checkpoint_failed)
            onPostCreate = null;
            var validIdMapPath = Path.Combine(cp1, "id-map.json");
            var rRetryNoProv = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cp1,
                    ["id_map_path"] = validIdMapPath,
                    ["tables"] = new JsonArray("queue"),
                    ["record_ids"] = new JsonArray(qId.ToString("D"))
                });
            Assert.IsTrue(rRetryNoProv.IsError == true, "Without persisted IdMap provenance, retry must fail closed rather than assuming ownership.");
            Assert.AreEqual(1, dstCreates, "Preserved-GUID retry must NOT create duplicate records.");
            StringAssert.Contains(rRetryNoProv.StructuredContent?.GetRawText() ?? "", "missing_id_map");
        }
        finally { onPostCreate = null; try { Directory.Delete(cp1, recursive: true); } catch { } }

        // Case 2: Post-write Progress save fails, IdMap writable -> IdMap persisted, Partial IsError=true
        createdRecords.Clear();
        var createsBeforeCase2 = dstCreates;
        var cp2 = CreateVerifiedCheckpointDir(srcOrgId, dstOrgId, srcSolId, "ContosoManaged", "ContosoUnmanaged", "1.0.0.0");
        var cp2ProgressPath = Path.Combine(cp2, "progress.json");
        onPostCreate = () => { if (!Directory.Exists(cp2ProgressPath)) Directory.CreateDirectory(cp2ProgressPath); };
        try
        {
            var idMap2 = Path.Combine(cp2, "id-map.json");
            var r2 = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cp2,
                    ["id_map_path"] = idMap2,
                    ["tables"] = new JsonArray("queue"),
                    ["record_ids"] = new JsonArray(qId.ToString("D"))
                });
            Assert.IsTrue(r2.IsError == true);
            var r2Json = r2.StructuredContent?.GetRawText() ?? "";
            StringAssert.Contains(r2Json, "checkpoint_write_failed");
            StringAssert.Contains(r2Json, "\"idMapPersisted\":true");
            Assert.IsTrue(File.Exists(idMap2), "id-map.json must be persisted even when progress.json fails.");
            Assert.AreEqual(createsBeforeCase2 + 1, dstCreates);

            // Case 3: Both IdMap and progress.json fail post-write
            createdRecords.Clear();
            Directory.Delete(cp2ProgressPath, recursive: true);
            var blockedIdMapDir2 = Path.Combine(cp2, "blocked-idmap");
            onPostCreate = () =>
            {
                if (!Directory.Exists(cp2ProgressPath)) Directory.CreateDirectory(cp2ProgressPath);
                if (!Directory.Exists(blockedIdMapDir2)) Directory.CreateDirectory(blockedIdMapDir2);
            };
            var r3 = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cp2,
                    ["id_map_path"] = blockedIdMapDir2,
                    ["tables"] = new JsonArray("queue"),
                    ["record_ids"] = new JsonArray(qId.ToString("D"))
                });
            Assert.IsTrue(r3.IsError == true);
            StringAssert.Contains(r3.StructuredContent?.GetRawText() ?? "", "checkpoint_write_failed");

            // Case 6: Repair progress.json and retry with persisted id-map.json -> clean idempotent resume (0 new creates, progress='done')
            onPostCreate = null;
            Directory.Delete(cp2ProgressPath, recursive: true);
            var createsBeforeResume = dstCreates;
            var rResume = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cp2,
                    ["id_map_path"] = idMap2,
                    ["tables"] = new JsonArray("queue"),
                    ["record_ids"] = new JsonArray(qId.ToString("D"))
                });
            Assert.IsFalse(rResume.IsError == true, rResume.Content[0].ToString());
            Assert.AreEqual(createsBeforeResume, dstCreates, "Resuming with persisted id-map.json must create 0 duplicates.");
            StringAssert.Contains(File.ReadAllText(cp2ProgressPath), "\"done\"");
        }
        finally { onPostCreate = null; try { Directory.Delete(cp2, recursive: true); } catch { } }

        // Case 4 & 5: Corrupted progress.json and corrupted id-map.json block BEFORE any Dataverse I/O or confirmation
        var cpCorrupt = CreateVerifiedCheckpointDir(srcOrgId, dstOrgId, srcSolId, "ContosoManaged", "ContosoUnmanaged", "1.0.0.0");
        try
        {
            var createsBeforeCorrupt = dstCreates;
            var cbBeforeCorrupt = callbacks;
            File.WriteAllText(Path.Combine(cpCorrupt, "progress.json"), "{ not valid json");
            var rCorruptProg = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cpCorrupt,
                    ["tables"] = new JsonArray("queue")
                });
            Assert.IsTrue(rCorruptProg.IsError == true);
            StringAssert.Contains(rCorruptProg.Content[0].ToString() ?? "", "corrupted");
            Assert.AreEqual(createsBeforeCorrupt, dstCreates);
            Assert.AreEqual(cbBeforeCorrupt, callbacks);

            File.Delete(Path.Combine(cpCorrupt, "progress.json"));
            var badIdMap = Path.Combine(cpCorrupt, "bad-id-map.json");
            File.WriteAllText(badIdMap, "{ \"schemaVersion\": 99, \"entries\": [] }");
            var rCorruptIdMap = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cpCorrupt,
                    ["id_map_path"] = badIdMap,
                    ["tables"] = new JsonArray("queue")
                });
            Assert.IsTrue(rCorruptIdMap.IsError == true);
            StringAssert.Contains(rCorruptIdMap.Content[0].ToString() ?? "", "invalid or corrupted");
            Assert.AreEqual(createsBeforeCorrupt, dstCreates);
            Assert.AreEqual(cbBeforeCorrupt, callbacks);
        }
        finally { try { Directory.Delete(cpCorrupt, recursive: true); } catch { } }

        // Case 7: Platform-generated GUID (connector) + post-write IdMap save fail -> 'recovery_required', subsequent retry BLOCKED (0 duplicates!)
        createdRecords.Clear();
        var createsBeforePlat = dstCreates;
        var cpPlat = CreateVerifiedCheckpointDir(srcOrgId, dstOrgId, srcSolId, "ContosoManaged", "ContosoUnmanaged", "1.0.0.0");
        var blockedPlatIdMapDir = Path.Combine(cpPlat, "unwritable-plat-idmap");
        onPostCreate = () => { if (!Directory.Exists(blockedPlatIdMapDir)) Directory.CreateDirectory(blockedPlatIdMapDir); };
        try
        {
            var rPlat = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cpPlat,
                    ["id_map_path"] = blockedPlatIdMapDir,
                    ["tables"] = new JsonArray("connector"),
                    ["record_ids"] = new JsonArray(platSrcId.ToString("D"))
                });
            Assert.IsTrue(rPlat.IsError == true);
            var rPlatJson = rPlat.StructuredContent?.GetRawText() ?? "";
            StringAssert.Contains(rPlatJson, "recovery_required");
            Assert.AreEqual(createsBeforePlat + 1, dstCreates);
            StringAssert.Contains(File.ReadAllText(Path.Combine(cpPlat, "progress.json")), "recovery_required");

            // Blind retry MUST be blocked with 0 new Dataverse creates!
            onPostCreate = null;
            var rBlockedRetry = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cpPlat,
                    ["id_map_path"] = Path.Combine(cpPlat, "id-map.json"),
                    ["tables"] = new JsonArray("connector"),
                    ["record_ids"] = new JsonArray(platSrcId.ToString("D"))
                });
            Assert.IsTrue(rBlockedRetry.IsError == true);
            StringAssert.Contains(rBlockedRetry.Content[0].ToString() ?? "", "recovery_required");
            Assert.AreEqual(createsBeforePlat + 1, dstCreates, "Blind retry during recovery_required must NOT create duplicates.");
            Assert.AreEqual(0, dstUpdates + dstDeletes + dstSetStates);
        }
        finally { onPostCreate = null; try { Directory.Delete(cpPlat, recursive: true); } catch { } }
    }

    private static string CreateVerifiedCheckpointDir(
        Guid srcOrgId,
        Guid dstOrgId,
        Guid srcSolId,
        string srcSolName,
        string dstSolName,
        string srcVersion,
        bool targetExistedAtPreflight = false,
        bool allowReuseUnmanaged = false)
    {
        var dir = Path.Combine(Path.GetTempPath(), "devkit-rea-cp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "manifest.json"), JsonSerializer.Serialize(new
        {
            sourceEnv = "PROD",
            targetEnv = "DEV2",
            sourceOrgId = srcOrgId.ToString("D"),
            targetOrgId = dstOrgId.ToString("D"),
            sourceSolutionId = srcSolId.ToString("D"),
            sourceSolutionName = srcSolName,
            sourceVersion = srcVersion,
            targetSolutionName = dstSolName,
            targetExistedAtPreflight,
            allowReuseUnmanaged
        }));
        return dir;
    }

    [TestMethod]
    public async Task ReaScanGuids_R4_06_MultiHopNestedSymlink_BrokenSymlink_And_SymlinkLoop_FailClosed()
    {
        var root = Path.Combine(Path.GetTempPath(), "devkit-r4-06-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(root, "workspace");
        var outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(outside);

        var oldGuid = Guid.NewGuid().ToString("D");
        var newGuid = Guid.NewGuid().ToString("D");
        var idMapPath = Path.Combine(workspace, "id-map.json");
        var store = new IdMapStore();
        store.Record(Guid.Parse(oldGuid), Guid.Parse(newGuid), "queue", "support");
        store.SaveToFile(idMapPath);

        var outsideFile = Path.Combine(outside, "secret.cs");
        var originalOutsideContent = $"// secret {oldGuid}";
        File.WriteAllText(outsideFile, originalOutsideContent);

        using var fake = new FakeSdkClient();
        using var bundle = Bundle("DEV2", fake, host: "dev2.crm.dynamics.com");
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase) { ["DEV2"] = bundle });
        var callbacks = 0;
        var tool = new ManageAdminTool(resolver)
        {
            WorkspaceResolver = _ => Task.FromResult(workspace),
            ConfirmationHandler = (_, _) => AcceptConfirm("confirmBulkGuidRewrite", () => callbacks++)
        };

        try
        {
            // 1. Multi-hop nested directory symlink: workspace/hop1 -> workspace/hop2 -> outside
            var hop2 = Path.Combine(workspace, "hop2");
            var hop1 = Path.Combine(workspace, "hop1");
            try
            {
                Directory.CreateSymbolicLink(hop2, outside);
                Directory.CreateSymbolicLink(hop1, hop2);
            }
            catch (IOException ex) when (ex.HResult == unchecked((int)0x80070522))
            {
                Assert.Inconclusive("Creating symbolic links on Windows requires Developer Mode or Administrator privileges.");
            }

            var rNested = await tool.InvokeAsync(resource: "solution", action: "rea_scan_guids",
                payload: new JsonObject { ["directory"] = workspace, ["id_map_path"] = idMapPath, ["rewrite"] = true });
            Assert.IsTrue(rNested.IsError == true, "Multi-hop nested directory symlink escaping workspace MUST fail closed.");
            StringAssert.Contains(rNested.Content[0].ToString() ?? "", "outside workspace boundary");
            Assert.AreEqual(0, callbacks, "Confirmation MUST NOT be invoked when boundary validation fails.");
            Assert.AreEqual(originalOutsideContent, File.ReadAllText(outsideFile), "Outside file MUST remain untouched.");

            Directory.Delete(hop1);
            Directory.Delete(hop2);

            // 2. Broken symlink -> TryResolvePhysicalPath returns false (never falls back to logical path)
            var brokenLink = Path.Combine(workspace, "broken.cs");
            File.CreateSymbolicLink(brokenLink, Path.Combine(outside, "does-not-exist.cs"));
            Assert.IsFalse(SmartGuidScanner.TryResolvePhysicalPath(brokenLink, out _, out var brokenErr));
            Assert.IsTrue((brokenErr ?? "").Contains("Broken or unresolvable", StringComparison.OrdinalIgnoreCase) ||
                          (brokenErr ?? "").Contains("does not exist or is inaccessible", StringComparison.OrdinalIgnoreCase),
                $"Expected broken symlink error, got: {brokenErr}");
            File.Delete(brokenLink);

            // 3. Symlink loop (loopA -> loopB -> loopA) -> TryResolvePhysicalPath fails closed with loop error
            var loopA = Path.Combine(workspace, "loopA");
            var loopB = Path.Combine(workspace, "loopB");
            Directory.CreateSymbolicLink(loopA, loopB);
            Directory.CreateSymbolicLink(loopB, loopA);
            Assert.IsFalse(SmartGuidScanner.TryResolvePhysicalPath(loopA, out _, out var loopErr));
            Assert.IsTrue((loopErr ?? "").Contains("loop", StringComparison.OrdinalIgnoreCase) ||
                          (loopErr ?? "").Contains("Broken or unresolvable", StringComparison.OrdinalIgnoreCase),
                $"Expected loop/unresolvable error, got: {loopErr}");
            try { File.Delete(loopA); } catch { try { Directory.Delete(loopA); } catch { } }
            try { File.Delete(loopB); } catch { try { Directory.Delete(loopB); } catch { } }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaValidation_R4_07_R4_09_StrictTableScopeValidation_And_PreSideEffectIdMapParsing()
    {
        var sdkCalls = 0;
        var callbacks = 0;
        var srcFake = new FakeSdkClient
        {
            OnExecute = _ => { sdkCalls++; throw new InvalidOperationException("Must not call SDK on invalid payload."); },
            OnRetrieveMultiple = _ => { sdkCalls++; throw new InvalidOperationException("Must not call SDK on invalid payload."); },
            OnRetrieve = (_, _, _) => { sdkCalls++; throw new InvalidOperationException("Must not call SDK on invalid payload."); }
        };
        var dstFake = new FakeSdkClient
        {
            OnExecute = _ => { sdkCalls++; throw new InvalidOperationException("Must not call SDK on invalid payload."); },
            OnCreate = _ => { sdkCalls++; throw new InvalidOperationException("Must not call SDK on invalid payload."); }
        };

        using var srcBundle = Bundle("PROD", srcFake, host: "prod.crm.dynamics.com");
        using var dstBundle = Bundle("DEV2", dstFake, host: "dev2.crm.dynamics.com");
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase)
        {
            ["PROD"] = srcBundle,
            ["DEV2"] = dstBundle
        });
        var tool = new ManageAdminTool(resolver)
        {
            ConfirmationHandler = (_, _) => { callbacks++; return Task.FromResult(new ElicitResult { Action = "accept" }); }
        };

        var root = Path.Combine(Path.GetTempPath(), "devkit-r4-07-09-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // R4-07: Strict JSON scope validation cases -> ALL rejected with 0 SDK calls and 0 callbacks
            var invalidTablePayloads = new (string CaseName, JsonObject Payload, string ExpectedError)[]
            {
                ("tables_null", new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = root, ["tables"] = null }, "payload.tables cannot be null"),
                ("seed_tables_null", new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = root, ["seed_tables"] = null }, "payload.seed_tables cannot be null"),
                ("tables_empty_with_seed", new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = root, ["tables"] = new JsonArray(), ["seed_tables"] = new JsonArray("con_seed") }, "payload.tables cannot be empty"),
                ("seed_tables_empty", new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = root, ["seed_tables"] = new JsonArray() }, "payload.seed_tables cannot be empty"),
                ("tables_number", new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = root, ["tables"] = new JsonArray(123) }, "every table name must be a string"),
                ("tables_bool", new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = root, ["tables"] = new JsonArray(true) }, "every table name must be a string"),
                ("tables_object", new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = root, ["tables"] = new JsonArray(new JsonObject()) }, "every table name must be a string"),
                ("tables_null_item", new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = root, ["tables"] = new JsonArray((JsonNode?)null) }, "every table name must be a string"),
                ("tables_whitespace", new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = root, ["tables"] = new JsonArray("   ") }, "Invalid Dataverse logical table name"),
                ("tables_invalid_chars", new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = root, ["tables"] = new JsonArray("123bad!table") }, "Invalid Dataverse logical table name")
            };

            foreach (var (caseName, payload, expectedErr) in invalidTablePayloads)
            {
                var r = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                    solution_name: "ContosoUnmanaged", payload: payload);
                Assert.IsTrue(r.IsError == true, $"Case '{caseName}' must fail.");
                StringAssert.Contains(r.Content[0].ToString() ?? "", expectedErr, $"Case '{caseName}' error mismatch.");
                Assert.AreEqual(0, sdkCalls, $"Case '{caseName}' must make 0 SDK calls.");
                Assert.AreEqual(0, callbacks, $"Case '{caseName}' must make 0 confirmation callbacks.");
            }

            // R4-09: Invalid id_map_path (malformed JSON, empty file, unsupported schemaVersion) rejected BEFORE ResolveAsync, Extract, SaveToDirectory
            var malformedIdMap = Path.Combine(root, "malformed.json");
            var emptyIdMap = Path.Combine(root, "empty.json");
            var badSchemaIdMap = Path.Combine(root, "bad-schema.json");
            File.WriteAllText(malformedIdMap, "{ broken json");
            File.WriteAllText(emptyIdMap, "   ");
            File.WriteAllText(badSchemaIdMap, "{ \"schemaVersion\": 99, \"entries\": [] }");
            var outDir = Path.Combine(root, "should-not-be-created");

            foreach (var badPath in new[] { malformedIdMap, emptyIdMap, badSchemaIdMap })
            {
                var rCanvas = await tool.InvokeAsync(resource: "solution", action: "rea_canvas_app",
                    target: "con_app", solution_name: "ContosoUnmanaged",
                    payload: new JsonObject
                    {
                        ["mode"] = "deploy",
                        ["source_env"] = "PROD",
                        ["target_env"] = "DEV2",
                        ["checkpoint_dir"] = root,
                        ["id_map_path"] = badPath,
                        ["output_dir"] = outDir
                    });
                Assert.IsTrue(rCanvas.IsError == true);
                StringAssert.Contains(rCanvas.Content[0].ToString() ?? "", "Invalid payload.id_map_path");
                Assert.AreEqual(0, sdkCalls, "Invalid IdMap must be rejected before any Dataverse SDK calls.");
                Assert.AreEqual(0, callbacks);
                Assert.IsFalse(Directory.Exists(outDir), "SaveToDirectory must NOT run when id_map_path is invalid.");

                var rScan = await tool.InvokeAsync(resource: "solution", action: "rea_scan_guids",
                    payload: new JsonObject { ["directory"] = root, ["id_map_path"] = badPath, ["rewrite"] = false });
                Assert.IsTrue(rScan.IsError == true);
                StringAssert.Contains(rScan.Content[0].ToString() ?? "", "Invalid payload.id_map_path");
                Assert.AreEqual(0, callbacks);
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private sealed class SdkMutationCounters
    {
        public int Create { get; set; }
        public int Update { get; set; }
        public int Delete { get; set; }
        public int SetState { get; set; }
        public int ImportSolution { get; set; }
        public int AddSolutionComponent { get; set; }
        public int Total => Create + Update + Delete + SetState + ImportSolution + AddSolutionComponent;

        public void TrackExecute(OrganizationRequest req)
        {
            switch (req)
            {
                case SetStateRequest: SetState++; break;
                case Microsoft.Crm.Sdk.Messages.ImportSolutionRequest: ImportSolution++; break;
                case Microsoft.Crm.Sdk.Messages.AddSolutionComponentRequest: AddSolutionComponent++; break;
            }
        }

        public void AssertAllZero(string context)
        {
            Assert.AreEqual(0, Create, $"{context}: expected Create=0");
            Assert.AreEqual(0, Update, $"{context}: expected Update=0");
            Assert.AreEqual(0, Delete, $"{context}: expected Delete=0");
            Assert.AreEqual(0, SetState, $"{context}: expected SetState=0");
            Assert.AreEqual(0, ImportSolution, $"{context}: expected ImportSolution=0");
            Assert.AreEqual(0, AddSolutionComponent, $"{context}: expected AddSolutionComponent=0");
        }
    }

    [TestMethod]
    public async Task ReaEndToEnd_R4_01_R4_10_PersistedCrossTableIdMapResume_And_IndividualSdkMutationCounters()
    {
        var srcOrgId = Guid.NewGuid();
        var dstOrgId = Guid.NewGuid();
        var srcSolId = Guid.NewGuid();
        var dstSolId = Guid.NewGuid();
        var sharedId = Guid.NewGuid(); // Same source GUID in BOTH 'queue' and 'sla'
        var slaItemId = Guid.NewGuid();
        var createdStore = new Dictionary<(string, Guid), Entity>();
        var counters = new SdkMutationCounters();

        var src = new FakeSdkClient
        {
            OnExecute = req => req is WhoAmIRequest ? new WhoAmIResponse { ["OrganizationId"] = srcOrgId } : new OrganizationResponse(),
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "solution")
                {
                    var solName = qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault()?.ToString() ?? "";
                    if (solName == "ContosoManaged")
                        return new EntityCollection([new Entity("solution", srcSolId) { ["uniquename"] = "ContosoManaged", ["ismanaged"] = true, ["version"] = "1.0.0.0" }]);
                    if (solName == "ContosoUnmanagedSrc")
                        return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "ContosoUnmanagedSrc", ["ismanaged"] = false, ["version"] = "1.0.0.0" }]);
                    return new EntityCollection();
                }
                if (q is QueryExpression qe2 && qe2.EntityName == "queue")
                    return new EntityCollection([new Entity("queue", sharedId) { ["queueid"] = sharedId, ["name"] = "Shared Queue" }]);
                if (q is QueryExpression qe3 && qe3.EntityName == "sla")
                    return new EntityCollection([new Entity("sla", sharedId) { ["slaid"] = sharedId, ["name"] = "Shared SLA" }]);
                if (q is QueryExpression qe4 && qe4.EntityName == "slaitem")
                    return new EntityCollection([new Entity("slaitem", slaItemId) { ["slaitemid"] = slaItemId, ["name"] = "SLA Item", ["slaid"] = new EntityReference("sla", sharedId) }]);
                return new EntityCollection();
            }
        };

        var dst = new FakeSdkClient
        {
            OnExecute = req =>
            {
                if (req is WhoAmIRequest) return new WhoAmIResponse { ["OrganizationId"] = dstOrgId };
                if (req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer) return BuildMetadataResponse(rer.LogicalName);
                counters.TrackExecute(req);
                return new OrganizationResponse();
            },
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "solution")
                {
                    var solName = qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault()?.ToString() ?? "";
                    if (solName == "ContosoUnmanaged")
                        return new EntityCollection([new Entity("solution", dstSolId) { ["uniquename"] = "ContosoUnmanaged", ["ismanaged"] = false }]);
                    if (solName == "ManagedTarget")
                        return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "ManagedTarget", ["ismanaged"] = true }]);
                }
                return new EntityCollection();
            },
            OnRetrieve = (entity, id, _) =>
            {
                if (createdStore.TryGetValue((entity, id), out var existing))
                    return existing;
                throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
                    new System.ServiceModel.FaultReason("Does Not Exist"));
            },
            OnCreate = entity =>
            {
                counters.Create++;
                var assigned = entity.Id != Guid.Empty ? entity.Id : Guid.NewGuid();
                var copy = new Entity(entity.LogicalName, assigned);
                foreach (var kv in entity.Attributes) copy[kv.Key] = kv.Value;
                createdStore[(entity.LogicalName, assigned)] = copy;
                return assigned;
            },
            OnUpdate = _ => counters.Update++,
            OnDelete = (_, _) => counters.Delete++
        };

        using var srcBundle = Bundle("PROD", src, host: "prod.crm.dynamics.com");
        using var dstBundle = Bundle("DEV2", dst, host: "dev2.crm.dynamics.com");
        using var sameHostBundle = Bundle("DEV2_SAMEHOST", dst, host: "prod.crm.dynamics.com");
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase)
        {
            ["PROD"] = srcBundle,
            ["DEV2"] = dstBundle,
            ["DEV2_SAMEHOST"] = sameHostBundle
        });

        var callbacks = 0;
        var tool = new ManageAdminTool(resolver)
        {
            ConfirmationHandler = (_, _) => AcceptConfirm("confirmFullTableReplay", () => callbacks++)
        };

        var cpDir = CreateVerifiedCheckpointDir(srcOrgId, dstOrgId, srcSolId, "ContosoManaged", "ContosoUnmanaged", "1.0.0.0");
        var idMapPath = Path.Combine(cpDir, "id-map.json");
        try
        {
            // R4-10: Negative preflight/validation tests with accepting handler, exact error reasons, 0 callbacks, and individual SDK counters all 0
            var rSameHost = await tool.InvokeAsync(resource: "solution", action: "rea_preflight",
                target: "ContosoManaged", solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2_SAMEHOST" });
            Assert.IsTrue(rSameHost.IsError == true);
            StringAssert.Contains(rSameHost.Content[0].ToString() ?? "", "same host");
            Assert.AreEqual(0, callbacks);
            counters.AssertAllZero("rea_preflight same host");

            var rSrcUnmanaged = await tool.InvokeAsync(resource: "solution", action: "rea_preflight",
                target: "ContosoUnmanagedSrc", solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2" });
            Assert.IsTrue(rSrcUnmanaged.IsError == true);
            StringAssert.Contains(rSrcUnmanaged.Content[0].ToString() ?? "", "UNMANAGED");
            Assert.AreEqual(0, callbacks);
            counters.AssertAllZero("rea_preflight unmanaged source");

            var rDstManaged = await tool.InvokeAsync(resource: "solution", action: "rea_preflight",
                target: "ContosoManaged", solution_name: "ManagedTarget",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2" });
            Assert.IsTrue(rDstManaged.IsError == true);
            StringAssert.Contains(rDstManaged.Content[0].ToString() ?? "", "MANAGED");
            Assert.AreEqual(0, callbacks);
            counters.AssertAllZero("rea_preflight managed target");

            // Distinct record_ids negative cases: syntax-invalid GUID, Guid.Empty, non-array, null
            var recordIdNegatives = new (string Label, JsonNode? Node, string Expected)[]
            {
                ("syntax_invalid", new JsonArray("not-a-guid"), "Invalid GUID"),
                ("guid_empty", new JsonArray(Guid.Empty.ToString("D")), "Invalid GUID"),
                ("non_array", JsonValue.Create("single-guid"), "must be a non-empty JSON array"),
                ("explicit_null", null, "cannot be null")
            };
            foreach (var (label, node, expected) in recordIdNegatives)
            {
                var rNeg = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                    solution_name: "ContosoUnmanaged",
                    payload: new JsonObject
                    {
                        ["source_env"] = "PROD",
                        ["target_env"] = "DEV2",
                        ["checkpoint_dir"] = cpDir,
                        ["tables"] = new JsonArray("queue"),
                        ["record_ids"] = node
                    });
                Assert.IsTrue(rNeg.IsError == true, $"Case '{label}' must fail.");
                StringAssert.Contains(rNeg.Content[0].ToString() ?? "", expected, $"Case '{label}' reason mismatch.");
                Assert.AreEqual(0, callbacks, $"Case '{label}' must not prompt confirmation.");
                counters.AssertAllZero($"record_ids:{label}");
            }

            // R4-01 E2E: Batch 1 replays BOTH 'queue' and 'sla' sharing the SAME source GUID -> persists v2 id-map.json
            var rBatch1 = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cpDir,
                    ["id_map_path"] = idMapPath,
                    ["tables"] = new JsonArray("queue", "sla"),
                    ["record_ids"] = new JsonArray(sharedId.ToString("D"))
                });
            Assert.IsFalse(rBatch1.IsError == true, rBatch1.Content[0].ToString());
            Assert.AreEqual(2, counters.Create, "Both queue and sla must be created.");
            Assert.AreEqual(1, counters.SetState, "sla must be activated.");
            Assert.AreEqual(0, counters.Update + counters.Delete + counters.ImportSolution + counters.AddSolutionComponent);

            var persistedStore = IdMapStore.LoadFromFileStrict(idMapPath);
            Assert.IsTrue(persistedStore.TryResolveForTable("queue", sharedId, out var qMapped) && qMapped == sharedId);
            Assert.IsTrue(persistedStore.TryResolveForTable("sla", sharedId, out var sMapped) && sMapped == sharedId);

            // Batch 2 (child-only resume using persisted id-map.json): slaitem resolves ('sla', sharedId) cleanly!
            var rBatch2 = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cpDir,
                    ["id_map_path"] = idMapPath,
                    ["tables"] = new JsonArray("slaitem"),
                    ["record_ids"] = new JsonArray(slaItemId.ToString("D"))
                });
            Assert.IsFalse(rBatch2.IsError == true, rBatch2.Content[0].ToString());
            Assert.AreEqual(3, counters.Create, "slaitem must be created using persisted ('sla', sharedId) provenance.");
            Assert.AreEqual(sharedId, createdStore[("slaitem", slaItemId)].GetAttributeValue<EntityReference>("slaid").Id);

            // Re-running Batch 1 is 100% idempotent (0 new creates across BOTH queue and sla!)
            var rBatch1Rerun = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD",
                    ["target_env"] = "DEV2",
                    ["checkpoint_dir"] = cpDir,
                    ["id_map_path"] = idMapPath,
                    ["tables"] = new JsonArray("queue", "sla"),
                    ["record_ids"] = new JsonArray(sharedId.ToString("D"))
                });
            Assert.IsFalse(rBatch1Rerun.IsError == true, rBatch1Rerun.Content[0].ToString());
            Assert.AreEqual(3, counters.Create, "Rerunning Batch 1 after persisted v2 IdMap reload must create 0 duplicates for both tables.");
        }
        finally
        {
            try { Directory.Delete(cpDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaRound5_R5_02_R5_03_R5_04_R5_07_ActivationRetry_ManifestBooleans_ProgressSchema_And_DuplicateKeys()
    {
        var srcOrgId = Guid.NewGuid();
        var dstOrgId = Guid.NewGuid();
        var srcSolId = Guid.NewGuid();
        var dstSolId = Guid.NewGuid();
        var slaId = Guid.NewGuid();
        var states = new Dictionary<Guid, int>();
        var counters = new SdkMutationCounters();
        var failFirstSetState = true;

        var src = new FakeSdkClient
        {
            OnExecute = req => req is WhoAmIRequest ? new WhoAmIResponse { ["OrganizationId"] = srcOrgId } : new OrganizationResponse(),
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "solution")
                    return new EntityCollection([new Entity("solution", srcSolId) { ["uniquename"] = "ContosoManaged", ["ismanaged"] = true, ["version"] = "1.0.0.0" }]);
                if (q is QueryExpression qe2 && qe2.EntityName == "sla")
                    return new EntityCollection([new Entity("sla", slaId) { ["slaid"] = slaId, ["name"] = "Gold SLA" }]);
                return new EntityCollection();
            }
        };

        var dst = new FakeSdkClient
        {
            OnExecute = req =>
            {
                if (req is WhoAmIRequest) return new WhoAmIResponse { ["OrganizationId"] = dstOrgId };
                if (req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest rer) return BuildMetadataResponse(rer.LogicalName);
                counters.TrackExecute(req);
                if (req is SetStateRequest ss)
                {
                    if (failFirstSetState)
                    {
                        failFirstSetState = false;
                        throw new InvalidOperationException("Transient SLA activation failure");
                    }
                    states[ss.EntityMoniker.Id] = ss.State.Value;
                    return new SetStateResponse();
                }
                return new OrganizationResponse();
            },
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "solution")
                    return new EntityCollection([new Entity("solution", dstSolId) { ["uniquename"] = "ContosoUnmanaged", ["ismanaged"] = false }]);
                return new EntityCollection();
            },
            OnRetrieve = (entity, id, _) =>
            {
                if (states.TryGetValue(id, out var st))
                    return new Entity(entity, id) { ["statecode"] = new OptionSetValue(st) };
                throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
                    new System.ServiceModel.FaultReason("Does Not Exist"));
            },
            OnCreate = entity =>
            {
                counters.Create++;
                var assigned = entity.Id != Guid.Empty ? entity.Id : Guid.NewGuid();
                states[assigned] = 0; // Draft
                return assigned;
            },
            OnUpdate = _ => counters.Update++,
            OnDelete = (_, _) => counters.Delete++
        };

        using var srcBundle = Bundle("PROD", src, host: "prod.crm.dynamics.com");
        using var dstBundle = Bundle("DEV2", dst, host: "dev2.crm.dynamics.com");
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase)
        {
            ["PROD"] = srcBundle,
            ["DEV2"] = dstBundle
        });

        var callbacks = 0;
        var tool = new ManageAdminTool(resolver)
        {
            ConfirmationHandler = (_, _) => AcceptConfirm("confirmFullTableReplay", () => callbacks++)
        };

        // 1. R5-03: Manifest with string "true" or missing targetExistedAtPreflight -> BLOCKED (0 mutations)
        var cpBadManifest = Path.Combine(Path.GetTempPath(), "devkit-r5-manifest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cpBadManifest);
        try
        {
            File.WriteAllText(Path.Combine(cpBadManifest, "manifest.json"), JsonSerializer.Serialize(new
            {
                sourceOrgId = srcOrgId.ToString("D"),
                targetOrgId = dstOrgId.ToString("D"),
                sourceSolutionId = srcSolId.ToString("D"),
                sourceSolutionName = "ContosoManaged",
                sourceVersion = "1.0.0.0",
                targetSolutionName = "ContosoUnmanaged",
                targetExistedAtPreflight = "true", // non-boolean string!
                allowReuseUnmanaged = false
            }));
            var rStrFlag = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpBadManifest, ["tables"] = new JsonArray("sla"), ["record_ids"] = new JsonArray(slaId.ToString("D")) });
            Assert.IsTrue(rStrFlag.IsError == true);
            StringAssert.Contains(rStrFlag.Content[0].ToString() ?? "", "non-boolean");
            counters.AssertAllZero("R5-03 string boolean manifest");

            // R5-07: Duplicate JSON property in manifest.json -> BLOCKED (0 mutations)
            File.WriteAllText(Path.Combine(cpBadManifest, "manifest.json"),
                $"{{\"sourceOrgId\":\"{srcOrgId:D}\",\"targetOrgId\":\"{dstOrgId:D}\",\"sourceSolutionId\":\"{srcSolId:D}\",\"sourceSolutionName\":\"ContosoManaged\",\"sourceVersion\":\"1.0.0.0\",\"targetSolutionName\":\"ContosoUnmanaged\",\"targetExistedAtPreflight\":true,\"targetExistedAtPreflight\":false,\"allowReuseUnmanaged\":false}}");
            var rDupManifest = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpBadManifest, ["tables"] = new JsonArray("sla"), ["record_ids"] = new JsonArray(slaId.ToString("D")) });
            Assert.IsTrue(rDupManifest.IsError == true);
            StringAssert.Contains(rDupManifest.Content[0].ToString() ?? "", "duplicate JSON property");
            counters.AssertAllZero("R5-07 duplicate manifest property");
        }
        finally { try { Directory.Delete(cpBadManifest, recursive: true); } catch { } }

        // 2. R5-04 + R5-01 + R5-07: Invalid progress.json structure, directory paths, and duplicate IdMap keys -> ALL blocked with 0 mutations
        var cpBadProg = CreateVerifiedCheckpointDir(srcOrgId, dstOrgId, srcSolId, "ContosoManaged", "ContosoUnmanaged", "1.0.0.0");
        try
        {
            foreach (var badProgJson in new[]
            {
                "{\"batches\":[]}",
                "{\"batches\":{\"replay_config\":{\"status\":123}}}",
                "{\"batches\":{\"replay_config\":{\"status\":\"unknown_state\"}}}"
            })
            {
                File.WriteAllText(Path.Combine(cpBadProg, "progress.json"), badProgJson);
                var rBadProg = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                    solution_name: "ContosoUnmanaged",
                    payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpBadProg, ["tables"] = new JsonArray("sla"), ["record_ids"] = new JsonArray(slaId.ToString("D")) });
                Assert.IsTrue(rBadProg.IsError == true, $"Expected failure for progress.json: {badProgJson}");
                counters.AssertAllZero($"R5-04 invalid progress {badProgJson}");
            }
            File.Delete(Path.Combine(cpBadProg, "progress.json"));

            // R5-01 pre-check: directory at id-map.json or progress.json blocked BEFORE Create
            var dirIdMap = Path.Combine(cpBadProg, "id-map.json");
            Directory.CreateDirectory(dirIdMap);
            var rDirIdMap = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpBadProg, ["id_map_path"] = dirIdMap, ["tables"] = new JsonArray("sla"), ["record_ids"] = new JsonArray(slaId.ToString("D")) });
            Assert.IsTrue(rDirIdMap.IsError == true);
            StringAssert.Contains(rDirIdMap.Content[0].ToString() ?? "", "points to a directory");
            counters.AssertAllZero("R5-01 directory id-map pre-check");
            Directory.Delete(dirIdMap);

            // R5-07: Duplicate 'entries' property in id-map.json -> rejected by IdMapStore.ParseJson
            var dupIdMapJson = $"{{\"schemaVersion\":2,\"entries\":[{{\"oldGuid\":\"{slaId:D}\",\"newGuid\":\"{slaId:D}\",\"componentType\":\"sla\"}}],\"entries\":[]}}";
            Assert.Throws<InvalidDataException>(() => IdMapStore.ParseJson(dupIdMapJson));
        }
        finally { try { Directory.Delete(cpBadProg, recursive: true); } catch { } }

        // 3. R5-02 E2E via ManageAdminTool: First run Create=1, SetState=1 (fails) -> partial; Retry Create=1, SetState=2 (succeeds) -> done; Rerun Create=1, SetState=2 (0 unnecessary mutations!)
        var cpRetry = CreateVerifiedCheckpointDir(srcOrgId, dstOrgId, srcSolId, "ContosoManaged", "ContosoUnmanaged", "1.0.0.0");
        var idMapRetry = Path.Combine(cpRetry, "id-map.json");
        try
        {
            var rRun1 = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpRetry, ["id_map_path"] = idMapRetry, ["tables"] = new JsonArray("sla"), ["record_ids"] = new JsonArray(slaId.ToString("D")) });
            Assert.IsTrue(rRun1.IsError == true, "First run must fail when SetState fails.");
            Assert.AreEqual(1, counters.Create);
            Assert.AreEqual(1, counters.SetState);
            Assert.AreEqual(0, states[slaId], "SLA must still be Draft.");
            StringAssert.Contains(File.ReadAllText(Path.Combine(cpRetry, "progress.json")), "\"partial\"");

            // Retry: Create stays 1, SetState becomes 2, SLA becomes Active, progress becomes done
            var rRun2 = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpRetry, ["id_map_path"] = idMapRetry, ["tables"] = new JsonArray("sla"), ["record_ids"] = new JsonArray(slaId.ToString("D")) });
            Assert.IsFalse(rRun2.IsError == true, rRun2.Content[0].ToString());
            Assert.AreEqual(1, counters.Create, "Retry must NOT duplicate SLA.");
            Assert.AreEqual(2, counters.SetState, "Retry MUST retry failed SetState activation.");
            Assert.AreEqual(1, states[slaId], "SLA must now be Active.");
            StringAssert.Contains(File.ReadAllText(Path.Combine(cpRetry, "progress.json")), "\"done\"");

            // Rerun when already Active: 0 Creates, 0 extra SetState calls!
            var rRun3 = await tool.InvokeAsync(resource: "solution", action: "rea_replay_config",
                solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = cpRetry, ["id_map_path"] = idMapRetry, ["tables"] = new JsonArray("sla"), ["record_ids"] = new JsonArray(slaId.ToString("D")) });
            Assert.IsFalse(rRun3.IsError == true, rRun3.Content[0].ToString());
            Assert.AreEqual(1, counters.Create);
            Assert.AreEqual(2, counters.SetState, "Already-Active SLA must NOT trigger unnecessary SetState.");
            Assert.AreEqual(0, counters.Update + counters.Delete + counters.ImportSolution + counters.AddSolutionComponent);
        }
        finally { try { Directory.Delete(cpRetry, recursive: true); } catch { } }
    }

    [TestMethod]
    public async Task Pr186_01_BpfCreateDefinition_AttachesToTargetSolution_And_MatchesPromptAndGuide()
    {
        var solId = Guid.NewGuid();
        var pubId = Guid.NewGuid();
        var createdBpfId = Guid.NewGuid();
        var createCount = 0;
        var addSolutionRequests = new List<Microsoft.Crm.Sdk.Messages.AddSolutionComponentRequest>();

        using var dst = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "solution")
                {
                    return new EntityCollection([new Entity("solution", solId)
                    {
                        ["uniquename"] = "ContosoUnmanaged",
                        ["friendlyname"] = "Contoso Unmanaged",
                        ["ismanaged"] = false,
                        ["publisherid"] = new EntityReference("publisher", pubId)
                    }]);
                }
                return new EntityCollection();
            },
            OnRetrieve = (entity, id, _) =>
            {
                if (entity == "publisher")
                    return new Entity("publisher", id) { ["customizationprefix"] = "con", ["uniquename"] = "contoso", ["friendlyname"] = "Contoso" };
                throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
                    new System.ServiceModel.FaultReason("Does Not Exist"));
            },
            OnCreate = entity =>
            {
                createCount++;
                return entity.Id != Guid.Empty ? entity.Id : createdBpfId;
            },
            OnExecute = req =>
            {
                if (req is Microsoft.Crm.Sdk.Messages.AddSolutionComponentRequest addReq)
                {
                    addSolutionRequests.Add(addReq);
                    return new Microsoft.Crm.Sdk.Messages.AddSolutionComponentResponse();
                }
                throw new InvalidOperationException($"Unexpected Execute: {req.GetType().Name}");
            }
        };

        using var dstBundle = Bundle("DEV2", dst, host: "dev2.crm.dynamics.com");
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase) { ["DEV2"] = dstBundle });
        var logicTool = new ManageLogicTool(resolver);

        var xaml = "<Activity xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\"><Sequence DisplayName=\"BPF\" /></Activity>";
        var res = await logicTool.InvokeAsync(
            resource: "bpf",
            action: "create_definition",
            name: "Contoso Lead BPF",
            entity_name: "lead",
            solution_name: "ContosoUnmanaged",
            env: "DEV2",
            payload: new JsonObject { ["uniquename"] = "con_lead_bpf", ["xaml"] = xaml });

        Assert.IsFalse(res.IsError == true, res.Content[0].ToString());
        Assert.AreEqual(1, createCount, "BPF create_definition must invoke Create exactly once.");
        Assert.HasCount(1, addSolutionRequests, "BPF create_definition with solution_name must invoke AddSolutionComponent exactly once.");
        Assert.AreEqual(29, addSolutionRequests[0].ComponentType, "BPF ComponentType must be 29.");
        Assert.AreEqual(createdBpfId, addSolutionRequests[0].ComponentId, "AddSolutionComponent must reference the created BPF ID.");
        Assert.AreEqual("ContosoUnmanaged", addSolutionRequests[0].SolutionUniqueName);
        StringAssert.Contains(res.StructuredContent?.GetRawText() ?? "", "\"addedToSolution\":true");

        // Verify prompt and guide contain updated BPF contract
        var promptText = DynamicsCrm.DevKit.Cli.Mcp.Prompts.DevKitPrompts.SolutionRea("PROD", "DEV2", "ContosoManaged", "ContosoUnmanaged");
        StringAssert.Contains(promptText, "action='create_definition', env='DEV2', solution_name='ContosoUnmanaged'");
        StringAssert.Contains(promptText, "addedToSolution");
        StringAssert.Contains(promptText, "solutionWarning");
        StringAssert.Contains(promptText, "action='assign_roles'");

        var guideRes = await new ReadInstructionTool().read_instruction(
            JsonValue.Create("docs://solution_rea_guide"),
            JsonValue.Create("replay_order"));
        Assert.IsFalse(guideRes.IsError == true, guideRes.StructuredContent?.GetRawText());
        var guideText = guideRes.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
        StringAssert.Contains(guideText, "action='create_definition', env='<target_env>', solution_name='<target_sol>'");
        StringAssert.Contains(guideText, "addedToSolution");
        StringAssert.Contains(guideText, "solutionWarning");
    }

    [TestMethod]
    public async Task Pr186_02_ReaPlugin_WritesDllWithOutputDir_SupportsMetadataOnly_And_MatchesPromptAndGuide()
    {
        var assemblyId = Guid.NewGuid();
        var srcSolId = Guid.NewGuid();
        var fixtureBytes = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0xDE, 0xAD, 0xBE, 0xEF };

        using var src = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "solution")
                    return new EntityCollection([new Entity("solution", srcSolId) { ["uniquename"] = "ContosoManaged", ["ismanaged"] = true }]);
                return new EntityCollection();
            },
            OnRetrieve = (entity, id, _) =>
            {
                if (entity == "pluginassembly" && id == assemblyId)
                {
                    return new Entity("pluginassembly", assemblyId)
                    {
                        ["name"] = "Contoso.Plugins",
                        ["version"] = "1.0.0.0",
                        ["isolationmode"] = new OptionSetValue(2),
                        ["content"] = Convert.ToBase64String(fixtureBytes)
                    };
                }
                throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" },
                    new System.ServiceModel.FaultReason("Does Not Exist"));
            }
        };

        using var srcBundle = Bundle("PROD", src, host: "prod.crm.dynamics.com");
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase) { ["PROD"] = srcBundle });
        var adminTool = new ManageAdminTool(resolver);

        var outDir = Path.Combine(Path.GetTempPath(), "devkit-pr186-02-" + Guid.NewGuid().ToString("N"));
        try
        {
            // 1. With output_dir -> DLL written to disk with exact fixture bytes
            var rWithOut = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_plugin",
                target: assemblyId.ToString("D"),
                solution_name: "ContosoManaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["output_dir"] = outDir });
            Assert.IsFalse(rWithOut.IsError == true, rWithOut.Content[0].ToString());
            var dllPath = Path.Combine(outDir, "Contoso.Plugins.dll");
            Assert.IsTrue(File.Exists(dllPath), $"Expected DLL to be written at '{dllPath}'.");
            CollectionAssert.AreEqual(fixtureBytes, File.ReadAllBytes(dllPath));

            // 2. Without output_dir -> metadata-only mode still succeeds without writing files
            var rMetaOnly = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_plugin",
                target: assemblyId.ToString("D"),
                solution_name: "ContosoManaged",
                payload: new JsonObject { ["source_env"] = "PROD" });
            Assert.IsFalse(rMetaOnly.IsError == true, rMetaOnly.Content[0].ToString());
            StringAssert.Contains(rMetaOnly.StructuredContent?.GetRawText() ?? "", "Contoso.Plugins");

            // 3. Verify prompt and guide contain output_dir and primaryDllFileName guidance
            var promptText = DynamicsCrm.DevKit.Cli.Mcp.Prompts.DevKitPrompts.SolutionRea("PROD", "DEV2", "ContosoManaged", "ContosoUnmanaged");
            StringAssert.Contains(promptText, "output_dir");
            StringAssert.Contains(promptText, "09-plugins");
            StringAssert.Contains(promptText, "primaryDllFileName");

            var guideRes = await new ReadInstructionTool().read_instruction(
            JsonValue.Create("docs://solution_rea_guide"),
            JsonValue.Create("replay_order"));
        Assert.IsFalse(guideRes.IsError == true, guideRes.StructuredContent?.GetRawText());
        var guideText = guideRes.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
            StringAssert.Contains(guideText, "output_dir");
            StringAssert.Contains(guideText, "09-plugins");
            StringAssert.Contains(guideText, "primaryDllFileName");
        }
        finally
        {
            try { if (Directory.Exists(outDir)) Directory.Delete(outDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task Pr186_03_ReaScanGuids_ExcludesCustomAndDefaultIdMapFiles_InPreviewAndRewrite()
    {
        var guidA = Guid.NewGuid();
        var guidB = Guid.NewGuid();
        var guidAStr = guidA.ToString("D");
        var guidBStr = guidB.ToString("D");

        using var fake = new FakeSdkClient();
        using var bundle = Bundle("DEV2", fake, host: "dev2.crm.dynamics.com");
        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase) { ["DEV2"] = bundle });

        foreach (var mapFileName in new[] { "mapping.json", "id-map.json" })
        {
            var workspace = Path.Combine(Path.GetTempPath(), "devkit-pr186-03-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workspace);
            try
            {
                var configPath = Path.Combine(workspace, "config.js");
                File.WriteAllText(configPath, $"const queueId = \"{guidAStr}\";\n");

                var mapPath = Path.Combine(workspace, mapFileName);
                var store = new IdMapStore();
                store.Record(guidA, guidB, "queue", "support");
                store.SaveToFile(mapPath);
                var originalMapBytes = File.ReadAllBytes(mapPath);

                var callbacks = 0;
                var tool = new ManageAdminTool(resolver)
                {
                    WorkspaceResolver = _ => Task.FromResult(workspace),
                    ConfirmationHandler = (_, _) => AcceptConfirm("confirmBulkGuidRewrite", () => callbacks++)
                };

                // 1. Preview (rewrite=false): reports ONLY config.js, NOT mapping.json / id-map.json
                var rPreview = await tool.InvokeAsync(resource: "solution", action: "rea_scan_guids",
                    payload: new JsonObject { ["directory"] = workspace, ["id_map_path"] = mapPath, ["rewrite"] = false });
                Assert.IsFalse(rPreview.IsError == true, rPreview.Content[0].ToString());
                var previewJson = rPreview.StructuredContent?.GetRawText() ?? "";
                StringAssert.Contains(previewJson, "\"FilesWithHits\":1", $"Case '{mapFileName}': preview must report only config.js.");
                StringAssert.Contains(previewJson, "config.js");
                Assert.IsFalse(previewJson.Contains(mapFileName, StringComparison.OrdinalIgnoreCase),
                    $"Case '{mapFileName}': preview must NOT list the active IdMap file.");
                Assert.AreEqual(0, callbacks);

                // 2. Rewrite (rewrite=true): modifies ONLY config.js, preserves map file byte-for-byte, calls confirmation once
                var rRewrite = await tool.InvokeAsync(resource: "solution", action: "rea_scan_guids",
                    payload: new JsonObject { ["directory"] = workspace, ["id_map_path"] = mapPath, ["rewrite"] = true });
                Assert.IsFalse(rRewrite.IsError == true, rRewrite.Content[0].ToString());
                var rewriteJson = rRewrite.StructuredContent?.GetRawText() ?? "";
                StringAssert.Contains(rewriteJson, "\"FilesModified\":1", $"Case '{mapFileName}': rewrite must modify only config.js.");
                Assert.AreEqual(1, callbacks, $"Case '{mapFileName}': confirmation handler must be invoked once.");

                var rewrittenConfig = File.ReadAllText(configPath);
                StringAssert.Contains(rewrittenConfig, guidBStr);
                Assert.IsFalse(rewrittenConfig.Contains(guidAStr, StringComparison.OrdinalIgnoreCase));

                // 3. Map file is byte-for-byte untouched and still resolves A -> B
                CollectionAssert.AreEqual(originalMapBytes, File.ReadAllBytes(mapPath),
                    $"Case '{mapFileName}': active IdMap file must remain byte-for-byte identical after rewrite.");
                var reloaded = IdMapStore.LoadFromFileStrict(mapPath);
                Assert.IsTrue(reloaded.TryResolveForTable("queue", guidA, out var resolved) && resolved == guidB,
                    $"Case '{mapFileName}': reloaded IdMap must still resolve A -> B.");
            }
            finally
            {
                try { Directory.Delete(workspace, recursive: true); } catch { }
            }
        }
    }

    private static Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse BuildMetadataResponse(string logicalName)
    {
        var meta = new Microsoft.Xrm.Sdk.Metadata.EntityMetadata();
        typeof(Microsoft.Xrm.Sdk.Metadata.EntityMetadata).GetProperty("LogicalName")!.SetValue(meta, logicalName);
        typeof(Microsoft.Xrm.Sdk.Metadata.EntityMetadata).GetProperty("PrimaryIdAttribute")!.SetValue(meta, $"{logicalName}id");

        var defaults = new[]
        {
            "name", "title", "description", "subject", "body",
            "slaid", "routingruleid", "convertruleid", "businessunitid",
            "con_name", "con_queueid", "con_key", "con_value", "connectorid"
        };
        var attrs = defaults.Select(n =>
        {
            var a = new Microsoft.Xrm.Sdk.Metadata.StringAttributeMetadata { LogicalName = n };
            typeof(Microsoft.Xrm.Sdk.Metadata.AttributeMetadata).GetProperty("IsValidForCreate")!.SetValue(a, (bool?)true);
            return (Microsoft.Xrm.Sdk.Metadata.AttributeMetadata)a;
        }).ToArray();
        typeof(Microsoft.Xrm.Sdk.Metadata.EntityMetadata).GetProperty("Attributes")!.SetValue(meta, attrs);

        var resp = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse();
        resp.Results["EntityMetadata"] = meta;
        return resp;
    }
}
