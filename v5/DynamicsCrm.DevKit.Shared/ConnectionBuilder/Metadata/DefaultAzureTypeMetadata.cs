using System.Collections.Generic;

namespace DynamicsCrm.DevKit.Shared.ConnectionBuilder.Metadata
{
    /// <summary>
    /// Metadata for DefaultAzureCredential authentication.
    /// Automatically discovers credentials from Azure CLI, Visual Studio, Managed Identity,
    /// Workload Identity, or Azure environment variables.
    /// </summary>
    public class DefaultAzureTypeMetadata : IConnectionTypeMetadata
    {
        public string Type => "DefaultAzure";

        public string DisplayName => "Default Azure Credential (az login / VS / MI)";

        public string Description => "Authenticate seamlessly using Azure.Identity DefaultAzureCredential (Azure CLI, Visual Studio, Managed Identity, Workload Identity, or environment variables).";

        public bool SupportedInVsix => true;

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
                Label = "Tenant ID (optional)",
                IsRequired = false,
                IsPassword = false,
                Placeholder = "Leave blank to use default tenant",
                DisplayOrder = 2
            }
        };
    }
}
