using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal static class DataverseSharingWriter
    {
        internal static void SetDirectAccess(McpExecutionContext context, IOrganizationService orgService,
            EntityReference target, EntityReference principal, AccessRights previous, AccessRights requested)
        {
            OrganizationRequest request;
            if (requested == AccessRights.None)
                request = new RevokeAccessRequest { Target = target, Revokee = principal };
            else
            {
                var access = new PrincipalAccess { Principal = principal, AccessMask = requested };
                request = previous == AccessRights.None
                    ? new GrantAccessRequest { Target = target, PrincipalAccess = access }
                    : new ModifyAccessRequest { Target = target, PrincipalAccess = access };
            }
            DataverseMutationExecutor.Execute(context, orgService, request);
        }
    }
}
