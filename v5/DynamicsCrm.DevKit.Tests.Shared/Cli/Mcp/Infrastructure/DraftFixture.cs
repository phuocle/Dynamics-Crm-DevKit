using DynamicsCrm.DevKit.Cli.Mcp;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;

internal static class DraftFixture
{
    internal static IMcpConnectionResolver Resolver(IOrganizationService orgService)
    {
        var info = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => info.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return Resolver(new ConnectionBundle("default", null, false, null, orgService, null, info, null, null, bypassElicitation: true));
    }

    internal static IMcpConnectionResolver Resolver(ConnectionBundle bundle)
    {
        var resolver = A.Fake<IMcpConnectionResolver>();
        A.CallTo(() => resolver.StartupEnvId).Returns(bundle.EnvId);
        A.CallTo(() => resolver.ResolveAsync(A<string>._, A<CancellationToken>._)).Returns(Task.FromResult(bundle));
        return resolver;
    }

    internal static OrganizationResponse? TryRead(IOrganizationService orgService, OrganizationRequest request) =>
        request switch
        {
            RetrieveUnpublishedMultipleRequest read when read.Query is FetchExpression or QueryExpression
                { EntityName: "savedquery" or "savedqueryvisualization" or "sitemap" or "appmodule" or "appsetting" or "webresource" or "systemform" }
                => new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = orgService.RetrieveMultiple(read.Query) } },
            RetrieveUnpublishedRequest read when read.Target.LogicalName == "savedqueryvisualization"
                => new RetrieveUnpublishedResponse { Results = { ["Entity"] = orgService.Retrieve(read.Target.LogicalName, read.Target.Id, read.ColumnSet) } },
            _ => null
        };
}
