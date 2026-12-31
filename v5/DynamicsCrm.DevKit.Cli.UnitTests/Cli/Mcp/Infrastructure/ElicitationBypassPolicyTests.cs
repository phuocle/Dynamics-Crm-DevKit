#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;

[TestClass]
public sealed class ElicitationBypassPolicyTests
{
    [TestMethod]
    public async Task InteractiveConfirmation_TruthTable_RespectsBothBypassFlags()
    {
        var promptCalls = 0;
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> supportedClient = (_, _) =>
        {
            promptCalls++;
            return Task.FromResult(new ElicitResult { Action = "decline" });
        };

        // 1. BypassAll=true, BypassWhenUnsupported=false:
        //    - Supported client -> ACCEPTED without calling handler!
        //    - Unsupported client -> ACCEPTED!
        var ctxAll = new McpExecutionContext(false, bypassElicitation: true, bypassUnsupportedElicitation: false);
        var r1Supported = await InteractiveConfirmation.RequestAsync(
            supportedClient, "Delete?", "confirm", "Yes", CancellationToken.None, ctxAll.ElicitationPolicy);
        Assert.AreEqual(ConfirmationDecision.Accepted, r1Supported.Decision);
        Assert.AreEqual(0, promptCalls, "DEVKIT_BYPASS_ELICITATION=true must NOT prompt supported clients.");

        var r1Unsupported = await InteractiveConfirmation.RequestAsync(
            null, "Delete?", "confirm", "Yes", CancellationToken.None, ctxAll.ElicitationPolicy);
        Assert.AreEqual(ConfirmationDecision.Accepted, r1Unsupported.Decision);

        // 2. BypassAll=false, BypassWhenUnsupported=true:
        //    - Supported client -> PROMPTS user (and respects decline)!
        //    - Unsupported client -> ACCEPTED (bypassed)!
        var ctxUnsupported = new McpExecutionContext(false, bypassElicitation: false, bypassUnsupportedElicitation: true);
        var r2Supported = await InteractiveConfirmation.RequestAsync(
            supportedClient, "Delete?", "confirm", "Yes", CancellationToken.None, ctxUnsupported.ElicitationPolicy);
        Assert.AreEqual(ConfirmationDecision.Declined, r2Supported.Decision);
        Assert.AreEqual(1, promptCalls, "DEVKIT_BYPASS_UNSUPPORTED_ELICITATION=true must still prompt supported clients.");

        var r2Unsupported = await InteractiveConfirmation.RequestAsync(
            null, "Delete?", "confirm", "Yes", CancellationToken.None, ctxUnsupported.ElicitationPolicy);
        Assert.AreEqual(ConfirmationDecision.Accepted, r2Unsupported.Decision);

        // 3. BypassAll=false, BypassWhenUnsupported=false (default):
        //    - Supported client -> PROMPTS user!
        //    - Unsupported client -> BLOCKED (Unsupported)!
        var ctxDefault = new McpExecutionContext(false, bypassElicitation: false, bypassUnsupportedElicitation: false);
        var r3Supported = await InteractiveConfirmation.RequestAsync(
            supportedClient, "Delete?", "confirm", "Yes", CancellationToken.None, ctxDefault.ElicitationPolicy);
        Assert.AreEqual(ConfirmationDecision.Declined, r3Supported.Decision);
        Assert.AreEqual(2, promptCalls);

        var r3Unsupported = await InteractiveConfirmation.RequestAsync(
            null, "Delete?", "confirm", "Yes", CancellationToken.None, ctxDefault.ElicitationPolicy);
        Assert.AreEqual(ConfirmationDecision.Unsupported, r3Unsupported.Decision);
    }

    [TestMethod]
    public void McpConnectionSnapshot_ParsesAndInheritsBothBypassEnvKeysPerGroup()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["DEVKIT_AUTH_TYPE"] = "FromPac",
            ["DEVKIT_BYPASS_UNSUPPORTED_ELICITATION"] = "true",
            ["DEVKIT_1_ALIAS"] = "dev",
            ["DEVKIT_1_AUTH_TYPE"] = "FromPac",
            ["DEVKIT_1_BYPASS_ELICITATION"] = "true",
            ["DEVKIT_1_BYPASS_UNSUPPORTED_ELICITATION"] = "false",
            ["DEVKIT_2_ALIAS"] = "prod",
            ["DEVKIT_2_AUTH_TYPE"] = "FromPac",
            ["DEVKIT_2_BYPASS_ELICITATION"] = "false"
        };

        var snapshot = new McpConnectionSnapshot(values);

        // default group: BypassElicitation=false, BypassUnsupportedElicitation=true
        Assert.IsFalse(snapshot.BypassElicitation("default", false));
        Assert.IsTrue(snapshot.BypassUnsupportedElicitation("default", false));

        // group 1 ("dev"): overrides both
        var devArgs = snapshot.CreateGroupArgs("1", dryRunFlag: false);
        Assert.IsTrue(devArgs.BypassElicitation);
        Assert.IsFalse(devArgs.BypassUnsupportedElicitation);

        // group 2 ("prod"): BypassElicitation=false, inherits DEVKIT_BYPASS_UNSUPPORTED_ELICITATION=true from default
        var prodArgs = snapshot.CreateGroupArgs("2", dryRunFlag: false);
        Assert.IsFalse(prodArgs.BypassElicitation);
        Assert.IsTrue(prodArgs.BypassUnsupportedElicitation);

        // Invalid boolean value fails fast at startup
        var invalidValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["DEVKIT_AUTH_TYPE"] = "FromPac",
            ["DEVKIT_BYPASS_UNSUPPORTED_ELICITATION"] = "maybe"
        };
        Assert.Throws<McpConnectionConfigurationException>(() => new McpConnectionSnapshot(invalidValues));
    }

    [TestMethod]
    public void McpStartupConfiguration_ArgsOnlyDetectsBypassUnsupportedElicitationFlag()
    {
        var args = new McpCommandArgs
        {
            AuthType = "FromPac",
            BypassUnsupportedElicitation = true,
            Env = "1"
        };

        Assert.Throws<McpConnectionConfigurationException>(() => McpStartupConfiguration.Resolve(args));
    }
}
