using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal static class DataverseSharingReader
    {
        internal static Entity FindRecipient(IOrganizationService orgService, EntityReference principal)
        {
            var isUser = principal.LogicalName == "systemuser";
            var query = new QueryExpression(principal.LogicalName)
            {
                ColumnSet = new ColumnSet(isUser ? "fullname" : "name"),
                TopCount = 1
            };
            query.Criteria.AddCondition(isUser ? "systemuserid" : "teamid", ConditionOperator.Equal, principal.Id);
            return orgService.RetrieveMultiple(query).Entities.FirstOrDefault();
        }

        internal static AccessRights ReadDirectAccess(IOrganizationService orgService, EntityReference target, EntityReference principal) =>
            ReadDirectShares(orgService, target).SingleOrDefault(access => access.Principal?.Id == principal.Id &&
                string.Equals(access.Principal.LogicalName, principal.LogicalName, StringComparison.OrdinalIgnoreCase))?.AccessMask ?? AccessRights.None;

        internal static PrincipalAccess[] ReadDirectShares(IOrganizationService orgService, EntityReference target)
        {
            var response = (RetrieveSharedPrincipalsAndAccessResponse)orgService.Execute(
                new RetrieveSharedPrincipalsAndAccessRequest { Target = target });
            return response.PrincipalAccesses ?? throw new InvalidOperationException("Dataverse did not return sharing permissions.");
        }
    }
}
