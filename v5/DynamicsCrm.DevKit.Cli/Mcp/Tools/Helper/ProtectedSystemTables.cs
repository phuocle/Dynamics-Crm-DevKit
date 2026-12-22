#nullable enable
using System;
using System.Collections.Generic;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    /// <summary>
    /// Shared guard blocking direct generic CRUD (manage_data(record), upsert_records, execute_webapi)
    /// against sensitive Dataverse system/metadata/security tables so callers cannot bypass
    /// dedicated MCP tool guardrails, backups, or interactive Elicitation confirmations.
    /// </summary>
    internal static class ProtectedSystemTables
    {
        internal sealed record Rule(string LogicalName, string? RedirectTool, string Reason, string? CustomHint = null);

        private const string PluginRegistrationHint =
            "To unregister or rename a plugin type/step via DevKit CLI, set Unregister = true in [CrmPluginRegistration(...)] and run 'devkit server', or manage it via Plugin Registration Tool / Power Apps UI.";

        private static readonly Dictionary<string, Rule> ByLogicalName = new(StringComparer.OrdinalIgnoreCase)
        {
            ["usersettings"] = new("usersettings", "manage_admin(resource='user_setting')",
                "Personal options require user resolution, validation, permission checks and a backup."),
            ["organization"] = new("organization",
                "manage_admin(resource='env_setting'), manage_admin(resource='audit'), or manage_admin(resource='search_index')",
                "Organization settings control org-wide auditing, Dataverse Search, and platform behavior. Disabling audit or search requires interactive Elicitation."),
            ["solution"] = new("solution",
                "manage_admin(resource='solution')",
                "Solution lifecycle changes and deletions require dedicated guardrails and interactive Elicitation."),
            ["publisher"] = new("publisher",
                "manage_admin(resource='publisher')",
                "Publishers control customization prefixes and solution ownership. Manage via manage_admin(resource='publisher') or Power Apps UI."),
            ["report"] = new("report",
                "manage_assets(resource='report')",
                "SSRS reports require RDL validation, backups, and solution management via manage_assets(resource='report')."),
            ["documenttemplate"] = new("documenttemplate",
                "manage_assets(resource='document_template')",
                "Organization Word/Excel document templates require Office package validation, backups, and confirmation via manage_assets(resource='document_template') with payload.scope='organization'."),
            ["personaldocumenttemplate"] = new("personaldocumenttemplate",
                "manage_assets(resource='document_template')",
                "Personal Word/Excel document templates require Office package validation, backups, and confirmation via manage_assets(resource='document_template') with payload.scope='personal'."),
            ["solutioncomponent"] = new("solutioncomponent", null,
                "Adding/removing solution components directly can corrupt solution exports. Use manage_data(resource='record', action='add_to_solution'|'remove_from_solution'|'add_solution_component') or Power Apps UI."),
            ["msdyn_componentlayer"] = new("msdyn_componentlayer",
                "manage_admin(resource='solution', action='remove_active_layer')",
                "Solution layer writes require interactive user confirmation."),
            ["theme"] = new("theme",
                "manage_ui(resource='theme')",
                "Theme mutations and deletions require dedicated guardrails and interactive Elicitation."),
            ["systemform"] = new("systemform",
                "manage_ui(resource='form') or manage_ui(resource='dashboard')",
                "FormXML defines the UI layout for ALL users. Use manage_ui(resource='form') or manage_ui(resource='dashboard') for validation, backups, and publish."),
            ["savedquery"] = new("savedquery",
                "manage_ui(resource='view')",
                "SavedQuery defines system views for ALL users. Use manage_ui(resource='view') for validation, backups, and dependency checks."),
            ["userquery"] = new("userquery",
                "manage_ui(resource='view')",
                "Personal view mutations and deletions require manage_ui(resource='view') (with interactive Elicitation for delete)."),
            ["savedqueryvisualization"] = new("savedqueryvisualization",
                "manage_ui(resource='chart')",
                "System charts require XML validation, backups, and solution management via manage_ui(resource='chart')."),
            ["sitemap"] = new("sitemap",
                "manage_ui(resource='app') or manage_ui(resource='sitemap')",
                "SiteMap defines app navigation for ALL users. Use manage_ui(resource='app') to edit app navigation or manage_ui(resource='sitemap', action='delete') to delete an unmanaged, unreferenced SiteMap."),
            ["appmodule"] = new("appmodule",
                "manage_ui(resource='app')",
                "Model-driven app definitions control app structure and navigation. Use manage_ui(resource='app')."),
            ["appmodulecomponent"] = new("appmodulecomponent",
                "manage_ui(resource='app')",
                "App module components link model-driven apps to sitemaps, entities, forms, views, and commands. Use manage_ui(resource='app')."),
            ["appsetting"] = new("appsetting",
                "manage_ui(resource='app', action='set_setting'|'reset_setting')",
                "App setting overrides require type validation, backups, and automatic app publish via manage_ui(resource='app')."),
            ["appaction"] = new("appaction",
                "manage_commanding(resource='command')",
                "Modern command bar actions must be managed via manage_commanding(resource='command')."),
            ["appactionrule"] = new("appactionrule",
                "manage_commanding(resource='command')",
                "Command bar visibility/enable rules are managed with their parent appaction via manage_commanding(resource='command')."),
            ["role"] = new("role",
                "manage_admin(resource='role')",
                "Security roles control access for ALL users in a business unit. Use manage_admin(resource='role') for safe CRUD, backups, and assignment."),
            ["fieldsecurityprofile"] = new("fieldsecurityprofile",
                "manage_admin(resource='field_security')",
                "Field Security Profiles control column-level access. Use manage_admin(resource='field_security')."),
            ["fieldpermission"] = new("fieldpermission",
                "manage_admin(resource='field_security')",
                "Field permissions must be managed via manage_admin(resource='field_security', action='set_permissions')."),
            ["maskingrule"] = new("maskingrule",
                "manage_admin(resource='masking_rule')",
                "Secured masking rules control column-level data masking. Use manage_admin(resource='masking_rule')."),
            ["attributemaskingrule"] = new("attributemaskingrule",
                "manage_admin(resource='masking_rule')",
                "Attribute masking rule bindings link masking rules to secured columns. Use manage_admin(resource='masking_rule', action='bind'|'unbind'|'list_bindings')."),
            ["environmentvariabledefinition"] = new("environmentvariabledefinition",
                "manage_admin(resource='env_var')",
                "Environment variable definitions have linked values and solution rules. Use manage_admin(resource='env_var')."),
            ["environmentvariablevalue"] = new("environmentvariablevalue",
                "manage_admin(resource='env_var')",
                "Environment variable values must be managed via manage_admin(resource='env_var')."),
            ["webresource"] = new("webresource",
                "manage_assets(resource='webresource')",
                "Web resources require encoding, customizable checks, publishing, and solution assignment via manage_assets(resource='webresource')."),
            ["customapi"] = new("customapi",
                "manage_logic(resource='custom_api')",
                "Custom APIs have linked parameters and publisher prefix rules. Use manage_logic(resource='custom_api')."),
            ["customapirequestparameter"] = new("customapirequestparameter",
                "manage_logic(resource='custom_api')",
                "Custom API request parameters are managed with their parent Custom API via manage_logic(resource='custom_api')."),
            ["customapiresponseproperty"] = new("customapiresponseproperty",
                "manage_logic(resource='custom_api')",
                "Custom API response properties are managed with their parent Custom API via manage_logic(resource='custom_api')."),
            ["recyclebinconfig"] = new("recyclebinconfig",
                "manage_data(resource='deleted', action='turn')",
                "Recycle Bin configuration controls org-wide soft-delete retention. Use manage_data(resource='deleted', action='turn')."),
            ["pluginassembly"] = new("pluginassembly", null,
                "Plugin assemblies contain server-side business logic. Manage via the DevKit server command or Plugin Registration Tool."),
            ["plugintype"] = new("plugintype", null,
                "Plugin type registrations link assemblies to message processing. Manage via the DevKit server command or Plugin Registration Tool.",
                PluginRegistrationHint),
            ["sdkmessageprocessingstep"] = new("sdkmessageprocessingstep", null,
                "SDK message processing steps control the plugin execution pipeline. Manage via the DevKit server command.",
                PluginRegistrationHint),
            ["sdkmessageprocessingstepimage"] = new("sdkmessageprocessingstepimage", null,
                "SDK message processing step images belong to plugin step registrations. Manage via the DevKit server command or Plugin Registration Tool."),
            ["serviceendpoint"] = new("serviceendpoint", null,
                "Service endpoints configure Azure integration. Manage via Plugin Registration Tool or Power Apps UI."),
            ["pluginpackage"] = new("pluginpackage", null,
                "Plugin packages must be managed together with their plugin assemblies via the DevKit server command."),
            ["workflow"] = new("workflow",
                "manage_logic(resource='flow'|'workflow'|'business_rule'|'bpf')",
                "Workflows and cloud flows contain automation definitions. Use manage_logic to activate/deactivate, or Power Apps/Power Automate to edit."),
            ["canvasapp"] = new("canvasapp", null,
                "Canvas apps have complex internal structure. Manage via Power Apps Studio."),
            ["connectionreference"] = new("connectionreference",
                "manage_admin(resource='connection_ref')",
                "Connection references link flows and apps to external services. Use manage_admin(resource='connection_ref') to list/detail/bind, or manage_data(resource='record', action='add_to_solution'|'remove_from_solution'|'list_solutions') for solution membership."),
            ["mobileofflineprofile"] = new("mobileofflineprofile",
                "manage_ui(resource='offline_profile')",
                "Mobile Offline Profiles must be managed via manage_ui(resource='offline_profile')."),
            ["mobileofflineprofileitem"] = new("mobileofflineprofileitem",
                "manage_ui(resource='offline_profile')",
                "Mobile Offline Profile table items must be managed via manage_ui(resource='offline_profile') (with Elicitation for remove_entity).")
        };

        internal static Rule? MatchLogicalName(string? logicalName)
        {
            if (string.IsNullOrWhiteSpace(logicalName))
                return null;
            return ByLogicalName.TryGetValue(logicalName.Trim(), out var rule) ? rule : null;
        }

        // A relationship change can also set or clear the personal default currency lookup.
        internal static (string Message, string Hint)? CheckUserSettingsRelationship(string first, string second, string action) =>
            string.Equals(first, "usersettings", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(second, "usersettings", StringComparison.OrdinalIgnoreCase)
                ? CheckRecordMutation("usersettings", action) : null;

        internal static (string Message, string Hint)? CheckRecordMutation(string? logicalName, string action)
        {
            var rule = MatchLogicalName(logicalName);
            if (rule == null)
                return null;
            // manage_record(action='create', solution_name=...) is the supported MCP path for creating
            // connectionreference and workflow (Cloud Flow) component records in a solution.
            if (string.Equals(action, "create", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(rule.LogicalName, "connectionreference", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(rule.LogicalName, "workflow", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            var hint = rule.CustomHint
                ?? (rule.RedirectTool != null
                    ? $"Use {rule.RedirectTool} instead."
                    : "Manage this via Power Apps UI, PAC CLI, or the DevKit CLI.");
            return ($"Direct '{action}' on system table '{rule.LogicalName}' is not allowed via generic record CRUD. {rule.Reason}", hint);
        }
    }
}
