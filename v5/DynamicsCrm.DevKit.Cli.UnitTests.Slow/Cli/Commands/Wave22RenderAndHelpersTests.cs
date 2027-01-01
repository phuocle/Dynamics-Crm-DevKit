#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Reflection;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Commands;

[TestClass]
public sealed class Wave22RenderAndHelpersTests
{
    [TestMethod]
    public void PcfCommand_RenderResult_CoversSuccessAndFailureBranches()
    {
        var mi = typeof(PcfCommand).GetMethod("RenderResult", BindingFlags.Static | BindingFlags.NonPublic)!;

        var okResult = new PcfTaskResult
        {
            Action = "package",
            IsDryRun = true,
            Success = true,
            ExitCode = 0,
            ControlName = "Sample.Control",
            ControlVersion = "1.0.0",
            ArtifactPath = "out/sol.zip",
            Message = "Done",
            PlannedCommands = ["pac solution build"],
            Logs = ["build ok"]
        };
        mi.Invoke(null, [okResult]);

        var failResult = new PcfTaskResult
        {
            Action = "remove",
            IsDryRun = false,
            Success = false,
            ExitCode = 1,
            BlockedReason = "Referenced by form",
            Message = "Blocked",
            BlockingDependencies =
            [
                new PcfDependencyInfo
                {
                    Source = "dependency",
                    ComponentType = "SystemForm",
                    Name = "Main Form",
                    ObjectId = Guid.NewGuid().ToString("D"),
                    Details = "Control used on tab"
                }
            ]
        };
        mi.Invoke(null, [failResult]);
    }

    [TestMethod]
    public void TaskServerUnregister_RenderPlan_CoversAllSections()
    {
        var mi = typeof(TaskServerUnregister).GetMethod("RenderPlan", BindingFlags.Static | BindingFlags.NonPublic)!;
        var plan = new UnregisterPlan
        {
            TargetType = "step",
            TargetId = Guid.NewGuid(),
            TargetName = "MyStep",
            TargetIsManaged = false
        };
        plan.SecureConfigs.Add(new UnregisterSecureConfigInfo { SecureConfigId = Guid.NewGuid(), IsShared = true });
        plan.AffectedSolutions.Add(new UnregisterSolutionImpact { UniqueName = "CoreSol", SolutionId = Guid.NewGuid() });
        plan.Warnings.Add("Shared secure config detected");
        plan.Blockers.Add("Managed dependency");
        plan.DeleteOrder.Add(new UnregisterPlanItem { TargetType = "image", Name = "PreImage", Id = Guid.NewGuid() });
        mi.Invoke(null, [plan, true]);
        mi.Invoke(null, [plan, false]);
    }

    [TestMethod]
    public void TaskServerManagedIdentity_RenderResult_CoversListDetailAndBindingChange()
    {
        var mi = typeof(TaskServerManagedIdentity).GetMethod("RenderResult", BindingFlags.Static | BindingFlags.NonPublic)!;
        var id = new ManagedIdentitySummary
        {
            Id = Guid.NewGuid(),
            Name = "MyMI",
            TenantId = Guid.NewGuid(),
            ApplicationId = Guid.NewGuid(),
            IsManaged = false
        };
        id.Bindings.Add(new ManagedIdentityBinding { TargetType = "pluginassembly", TargetName = "MyAsm", TargetId = Guid.NewGuid() });

        var listRes = new ManagedIdentityResult { Action = "list", DryRun = false };
        listRes.Warnings.Add("w1");
        listRes.Errors.Add("e1");
        listRes.Identities.Add(id);
        mi.Invoke(null, [listRes]);

        var detailRes = new ManagedIdentityResult
        {
            Action = "detail",
            DryRun = true,
            Identity = id,
            BindingChange = new ManagedIdentityBindingChange
            {
                TargetType = "pluginassembly",
                TargetName = "MyAsm",
                TargetId = Guid.NewGuid(),
                PreviousIdentityId = Guid.NewGuid(),
                NewIdentityId = id.Id,
                Verified = true
            }
        };
        mi.Invoke(null, [detailRes]);
    }
}
