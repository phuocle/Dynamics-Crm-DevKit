using System.Collections.Generic;

namespace DynamicsCrm.DevKit.Shared.ConnectionBuilder.Metadata
{
    /// <summary>
    /// Metadata for Workload Identity Federation (OIDC) authentication (CLI/MCP only).
    /// Designed for secretless CI/CD pipelines such as GitHub Actions and Azure DevOps.
    /// </summary>
    public class WorkloadIdentityTypeMetadata : IConnectionTypeMetadata
    {
        public string Type => "WorkloadIdentity";

        public string DisplayName => "Workload Identity (GitHub Actions / Azure DevOps OIDC)";

        public string Description => "Secretless OIDC federated authentication for CI/CD pipelines (GitHub Actions azure/login@v2, Azure DevOps AzureCLI@2, and AKS Workload Identity).";

        public bool SupportedInVsix => false;

        public IReadOnlyList<ConnectionFieldDefinition> Fields => new[]
        {
            new ConnectionFieldDefinition
            {
                FieldName = "Url",
                Label = "Dynamics 365 URL",
                IsRequired = true,
                IsPassword = false,
                Placeholder = "https://yourorg.crm.dynamics.com",
                DisplayOrder = 1
            },
            new ConnectionFieldDefinition
            {
                FieldName = "TenantId",
                Label = "Tenant ID (optional if set via OIDC env)",
                IsRequired = false,
                IsPassword = false,
                Placeholder = "xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
                DisplayOrder = 2
            },
            new ConnectionFieldDefinition
            {
                FieldName = "ClientId",
                Label = "Client ID (optional if set via OIDC env)",
                IsRequired = false,
                IsPassword = false,
                Placeholder = "xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
                DisplayOrder = 3
            }
        };
    }
}
