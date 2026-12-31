using System.Collections.Generic;

namespace DynamicsCrm.DevKit.Shared.ConnectionBuilder.Metadata
{
    /// <summary>
    /// Metadata for X.509 Certificate (Service Principal) authentication.
    /// Recommended for enterprise unattended and CI/CD scenarios.
    /// </summary>
    public class CertificateTypeMetadata : IConnectionTypeMetadata
    {
        public string Type => "Certificate";

        public string DisplayName => "Certificate (Service Principal)";

        public string Description => "Authenticate using Microsoft Entra ID App Registration with an X.509 certificate (OS certificate store thumbprint or .pfx/.pem file). Recommended for enterprise security.";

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
                FieldName = "ClientId",
                Label = "Client ID (Application ID)",
                IsRequired = true,
                IsPassword = false,
                Placeholder = "xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
                DisplayOrder = 2
            },
            new ConnectionFieldDefinition
            {
                FieldName = "CertificateThumbprint",
                Label = "Certificate Thumbprint (optional if using file path)",
                IsRequired = false,
                IsPassword = false,
                Placeholder = "A1B2C3D4E5F6...",
                DisplayOrder = 3
            },
            new ConnectionFieldDefinition
            {
                FieldName = "CertificatePath",
                Label = "Certificate File Path (.pfx/.pem, optional if using thumbprint)",
                IsRequired = false,
                IsPassword = false,
                Placeholder = "C:\\certs\\app.pfx",
                DisplayOrder = 4
            },
            new ConnectionFieldDefinition
            {
                FieldName = "CertificatePassword",
                Label = "Certificate Password (optional)",
                IsRequired = false,
                IsPassword = true,
                Placeholder = "Leave blank if certificate has no password",
                DisplayOrder = 5
            }
        };
    }
}
