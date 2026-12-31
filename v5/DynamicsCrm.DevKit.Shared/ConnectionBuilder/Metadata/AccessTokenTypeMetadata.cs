using System.Collections.Generic;

namespace DynamicsCrm.DevKit.Shared.ConnectionBuilder.Metadata
{
    /// <summary>
    /// Metadata for pre-acquired OAuth2 bearer access token authentication (CLI/MCP only).
    /// </summary>
    public class AccessTokenTypeMetadata : IConnectionTypeMetadata
    {
        public string Type => "AccessToken";

        public string DisplayName => "Access Token (Pre-acquired Bearer Token)";

        public string Description => "Authenticate using a pre-acquired Dataverse OAuth2 bearer access token (CLI/MCP only, useful for CI/CD pipelines or external token brokers).";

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
                FieldName = "AccessToken",
                Label = "Access Token",
                IsRequired = true,
                IsPassword = true,
                Placeholder = "eyJ0eXAiOiJKV1QiLC...",
                DisplayOrder = 2
            }
        };
    }
}
