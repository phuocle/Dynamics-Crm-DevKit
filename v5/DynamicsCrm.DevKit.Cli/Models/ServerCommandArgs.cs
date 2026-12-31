using Spectre.Console.Cli;
using Microsoft.PowerPlatform.Dataverse.Client;
using System.IO;
using System.ComponentModel;

namespace DynamicsCrm.DevKit.Shared.Models
{
    /// <summary>
    /// Command settings for 'devkit server' command.
    /// Supports: servers, plugins, workflows, dataproviders, datasources, unregister, managedidentity
    /// </summary>
    public class ServerCommandArgs : DevKitCommandArgs
    {
        [CommandOption("--onlyupdateassembly|--only-assembly|-o")]
        [Description("Only update assembly without registering steps")]
        public bool OnlyUpdateAssembly { get; set; }

        /// <summary>
        /// Server type: servers, plugins, workflows, dataproviders, datasources, unregister, managedidentity
        /// Set by the command based on which command was invoked or via --type for legacy syntax
        /// </summary>
        [CommandOption("--type|-t")]
        [Description("Task type (servers, plugins, workflows, dataproviders, datasources, unregister, managedidentity)")]
        public string ServerType { get; set; }

        [CommandOption("--action")]
        [Description("Action for --type managedidentity (list, detail, create, update, bind, unbind, delete)")]
        public string Action { get; set; }

        [CommandOption("--target-type")]
        [Description("Target component type: image, step, assembly, package (for unregister; 'package' deletes steps/images then package and lets Dataverse cascade child assemblies/types; package-owned assemblies must use 'package') or assembly, package (for managedidentity bind/unbind)")]
        public string TargetType { get; set; }

        [CommandOption("--id")]
        [Description("Record GUID for unregister target or managedidentity record")]
        public string Id { get; set; }

        [CommandOption("--target-id")]
        [Description("Target pluginassembly or pluginpackage GUID for managedidentity bind/unbind")]
        public string TargetId { get; set; }

        [CommandOption("--identity-tenant-id")]
        [Description("Entra tenant GUID for managedidentity operations (does not alter CLI auth --tenantid)")]
        public string IdentityTenantId { get; set; }

        [CommandOption("--expected-tenant-id")]
        [Description("Expected environment tenant GUID used to validate managedidentity tenant")]
        public string ExpectedTenantId { get; set; }

        [CommandOption("--application-id")]
        [Description("Entra application GUID for managedidentity operations")]
        public string ApplicationId { get; set; }

        [CommandOption("--name")]
        [Description("Display name or filter for managedidentity operations")]
        public string Name { get; set; }

        [CommandOption("--solution")]
        [Description("Optional solution unique name for managedidentity create/bind")]
        public string Solution { get; set; }

        [CommandOption("--dry-run")]
        [Description("Preview planned unregister or managedidentity changes without writing or deleting")]
        public bool DryRun { get; set; }

        [CommandOption("--yes|-y")]
        [Description("Skip interactive confirmation prompts for unregister or managedidentity operations")]
        public bool Yes { get; set; }
    }
}
