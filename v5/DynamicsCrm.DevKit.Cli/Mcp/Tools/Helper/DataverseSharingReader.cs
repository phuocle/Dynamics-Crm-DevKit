using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using System;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal static class DataverseSharingReader
    {
        internal static PrincipalAccess[] ReadDirectShares(IOrganizationService orgService, EntityReference target)
        {
            var response = (RetrieveSharedPrincipalsAndAccessResponse)orgService.Execute(
                new RetrieveSharedPrincipalsAndAccessRequest { Target = target });
            return response.PrincipalAccesses ?? throw new InvalidOperationException("Dataverse did not return sharing permissions.");
        }
    }
}
