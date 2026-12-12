using System.Collections.Generic;

namespace DynamicsCrm.DevKit.Shared.ConnectionBuilder.Metadata
{
    /// <summary>
    /// Metadata for Azure Managed Identity authentication (CLI/MCP only).
    /// Supports both System-Assigned (omit ClientId) and User-Assigned (provide ClientId).
    /// </summary>
    public class ManagedIdentityTypeMetadata : IConnectionTypeMetadata
    {
        public string Type => "ManagedIdentity";

        public string DisplayName => "Managed Identity (Azure VM / Dev Box / App Service)";

        public string Description => "Authenticate using Azure Managed Identity without storing secrets. Omit Client ID for System-Assigned MI or specify Client ID for User-Assigned MI.";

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
                FieldName = "ClientId",
                Label = "User-Assigned MI Client ID (optional)",
                IsRequired = false,
                IsPassword = false,
                Placeholder = "Leave blank for System-Assigned Managed Identity",
                DisplayOrder = 2
            }
        };
    }
}
