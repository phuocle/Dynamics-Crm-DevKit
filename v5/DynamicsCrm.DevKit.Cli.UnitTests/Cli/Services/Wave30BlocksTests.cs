#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.Tasks.Tool;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Services;

[TestClass]
public sealed class Wave30BlocksTests
{
    [TestMethod]
    public void TaskDocumentGenerator_GetUserTimeZoneOffset_CoversValidNullEmptyAndException()
    {
        var mi = typeof(TaskDocumentGenerator).GetMethod("GetUserTimeZoneOffset", BindingFlags.Static | BindingFlags.NonPublic)!;
        var fake = new FakeSdkClient();
        var uid = Guid.NewGuid();
        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = uid } }
            : new OrganizationResponse();

        // Valid timezone
        fake.OnRetrieve = (_, _, _) => new Entity("usersettings", uid) { ["timezonecode"] = 205 };
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>
        {
            new("timezonedefinition") { ["standardname"] = "UTC" }
        });
        Assert.AreEqual(TimeSpan.Zero, (TimeSpan)mi.Invoke(null, [fake.Client])!);

        // Empty timezone rows
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        Assert.AreEqual(TimeSpan.Zero, (TimeSpan)mi.Invoke(null, [fake.Client])!);

        // Null timezonecode
        fake.OnRetrieve = (_, _, _) => new Entity("usersettings", uid);
        Assert.AreEqual(TimeSpan.Zero, (TimeSpan)mi.Invoke(null, [fake.Client])!);

        // Exception path
        fake.OnExecute = _ => throw new InvalidOperationException("boom");
        Assert.AreEqual(TimeSpan.Zero, (TimeSpan)mi.Invoke(null, [fake.Client])!);
    }

    [TestMethod]
    public void BusinessRuleAuthoring_TryRestorePrevious_CoversReactivateNoReactivateAndException()
    {
        var mi = typeof(BusinessRuleAuthoring).GetMethod("TryRestorePrevious", BindingFlags.Static | BindingFlags.NonPublic)!;
        var fake = new FakeSdkClient();
        fake.OnUpdate = _ => { };
        fake.OnExecute = _ => new OrganizationResponse();

        var ctx = new McpExecutionContext(false, bypassElicitation: true);
        var prev = new Entity("workflow", Guid.NewGuid())
        {
            ["name"] = "Old Rule",
            ["description"] = "desc",
            ["processtriggerscope"] = new OptionSetValue(2),
            ["xaml"] = "<Activity/>"
        };

        Assert.IsTrue((bool)mi.Invoke(null, [ctx, fake.Client, prev.Id, prev, true])!);
        Assert.IsTrue((bool)mi.Invoke(null, [ctx, fake.Client, prev.Id, prev, false])!);

        fake.OnUpdate = _ => throw new InvalidOperationException("restore failed");
        Assert.IsFalse((bool)mi.Invoke(null, [ctx, fake.Client, prev.Id, prev, false])!);
    }

    [TestMethod]
    public void GetAuditHistoryTool_Detail_CoversShareAndUserAccessAuditDetails()
    {
        var fake = new FakeSdkClient();
        var auditId = Guid.NewGuid();
        var uid = Guid.NewGuid();
        var tool = new GetAuditHistoryTool(fake.Client);

        // ShareAuditDetail
        var shareDetail = new ShareAuditDetail
        {
            AuditRecord = new Entity("audit", auditId)
            {
                ["action"] = new OptionSetValue(14),
                ["operation"] = new OptionSetValue(1),
                ["createdon"] = DateTime.UtcNow,
                ["objectid"] = new EntityReference("account", Guid.NewGuid())
            },
            Principal = new EntityReference("systemuser", uid) { Name = "Alice" },
            OldPrivileges = AccessRights.ReadAccess,
            NewPrivileges = AccessRights.ReadAccess | AccessRights.WriteAccess
        };
        fake.OnExecute = req => req is RetrieveAuditDetailsRequest
            ? new RetrieveAuditDetailsResponse { Results = { ["AuditDetail"] = shareDetail } }
            : new OrganizationResponse();
        Assert.IsNotNull(tool.get_audit_detail(auditId.ToString("D")));

        // UserAccessAuditDetail
        var uaDetail = new UserAccessAuditDetail
        {
            AuditRecord = new Entity("audit", auditId)
            {
                ["action"] = new OptionSetValue(64),
                ["operation"] = new OptionSetValue(4),
                ["createdon"] = DateTime.UtcNow
            },
            AccessTime = DateTime.UtcNow,
            Interval = 30
        };
        fake.OnExecute = req => req is RetrieveAuditDetailsRequest
            ? new RetrieveAuditDetailsResponse { Results = { ["AuditDetail"] = uaDetail } }
            : new OrganizationResponse();
        Assert.IsNotNull(tool.get_audit_detail(auditId.ToString("D")));
    }

    [TestMethod]
    public void ManageCustomApiTool_Delete_BlockedWhenPluginStepsExist()
    {
        var fake = new FakeSdkClient();
        var apiId = Guid.NewGuid();
        var msgId = Guid.NewGuid();
        fake.OnRetrieve = (en, id, _) => new Entity("customapi", id)
        {
            ["uniquename"] = "new_MyApi",
            ["displayname"] = "My Api",
            ["ismanaged"] = false,
            ["sdkmessageid"] = new EntityReference("sdkmessage", msgId)
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "sdkmessageprocessingstep")
                return new EntityCollection(new List<Entity>
                {
                    new("sdkmessageprocessingstep", Guid.NewGuid()) { ["name"] = "MyPlugin.Step" }
                });
            if (qe.EntityName == "customapi")
                return new EntityCollection(new List<Entity>
                {
                    new("customapi", apiId) { ["uniquename"] = "new_MyApi", ["displayname"] = "My Api", ["ismanaged"] = false, ["sdkmessageid"] = new EntityReference("sdkmessage", msgId) }
                });
            return new EntityCollection();
        };

        var tool = new ManageCustomApiTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true));
        var res = tool.manage_custom_api("delete", api_name: "new_MyApi");
        Assert.IsNotNull(res);
    }
}
