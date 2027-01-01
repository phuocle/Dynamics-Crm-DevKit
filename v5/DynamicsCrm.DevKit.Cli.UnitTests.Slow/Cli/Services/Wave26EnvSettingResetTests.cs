#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Services;

[TestClass]
public sealed class Wave26EnvSettingResetTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    [TestMethod]
    public async Task ResetOverrideAsync_CoversNoOverrideDryRunSuccessMismatchAndReadbackFail()
    {
        var ws = Path.Combine(Path.GetTempPath(), "devkit-envset-rst-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ws);
        try
        {
            var defId = Guid.NewGuid();
            var ovrId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var roleId = Guid.NewGuid();
            var readCount = 0;
            var mode = "normal";

            var fake = new FakeSdkClient();
            fake.OnDelete = (_, _) => { };
            fake.OnExecute = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = userId } },
                _ => new OrganizationResponse()
            };
            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression)
                    return new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } });
                var qe = (QueryExpression)q;
                if (qe.EntityName == "settingdefinition")
                {
                    if (mode == "fail_readback" && readCount > 0)
                        return new EntityCollection();
                    readCount++;
                    return new EntityCollection(new List<Entity>
                    {
                        new("settingdefinition", defId)
                        {
                            ["uniquename"] = "new_MySetting",
                            ["displayname"] = "My Setting",
                            ["datatype"] = new OptionSetValue(1), // Boolean
                            ["defaultvalue"] = "false",
                            ["overridablelevel"] = new OptionSetValue(0),
                            ["statecode"] = new OptionSetValue(0),
                            ["isoverridable"] = true,
                            ["isreadonly"] = false
                        }
                    });
                }
                if (qe.EntityName == "organizationsetting")
                {
                    if (mode == "none") return new EntityCollection();
                    if (mode == "normal" && readCount > 1) return new EntityCollection();
                    return new EntityCollection(new List<Entity>
                    {
                        new("organizationsetting", ovrId)
                        {
                            ["settingdefinitionid"] = new EntityReference("settingdefinition", defId),
                            ["value"] = "true"
                        }
                    });
                }
                return new EntityCollection();
            };

            // Invalid target
            Assert.IsTrue((await EnvSettingResetOverrideOperations.ResetOverrideAsync(MakeBundle(fake), "", null, () => Task.FromResult(ws), CancellationToken.None)).IsError == true);

            // No override
            mode = "none"; readCount = 0;
            Assert.IsFalse((await EnvSettingResetOverrideOperations.ResetOverrideAsync(MakeBundle(fake), "setting:new_MySetting", null, () => Task.FromResult(ws), CancellationToken.None)).IsError == true);

            // Dry-run
            mode = "normal"; readCount = 0;
            Assert.IsFalse((await EnvSettingResetOverrideOperations.ResetOverrideAsync(MakeBundle(fake, dryRun: true), "setting:new_MySetting", null, () => Task.FromResult(ws), CancellationToken.None)).IsError == true);

            // Real reset -> readback clean
            mode = "normal"; readCount = 0;
            Assert.IsFalse((await EnvSettingResetOverrideOperations.ResetOverrideAsync(MakeBundle(fake), "setting:new_MySetting", null, () => Task.FromResult(ws), CancellationToken.None)).IsError == true);

            // Real reset -> readback mismatch
            mode = "mismatch"; readCount = 0;
            Assert.IsNotNull(await EnvSettingResetOverrideOperations.ResetOverrideAsync(MakeBundle(fake), "setting:new_MySetting", null, () => Task.FromResult(ws), CancellationToken.None));

            // Real reset -> readback fail
            mode = "fail_readback"; readCount = 0;
            Assert.IsNotNull(await EnvSettingResetOverrideOperations.ResetOverrideAsync(MakeBundle(fake), "setting:new_MySetting", null, () => Task.FromResult(ws), CancellationToken.None));
        }
        finally
        {
            try { Directory.Delete(ws, true); } catch { }
        }
    }
}
