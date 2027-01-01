using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class ManageFormTool : McpToolBase
    {
        private const int DashboardFormType = 0;
        internal const int SystemFormComponentType = 60;
        private const int MainFormType = (int)DynamicsCrm.DevKit.Shared.FormType.Main;
        private const int QuickViewFormType = (int)DynamicsCrm.DevKit.Shared.FormType.QuickView;
        private const int QuickCreateFormType = (int)DynamicsCrm.DevKit.Shared.FormType.QuickCreate;
        private const int CardFormType = 11;
        private readonly IOrganizationService _orgService;
        private static XmlSchemaSet _cachedSchemaSet;
        private static readonly object _schemaLock = new();

        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;
        private string _workspaceFolder;
        private bool? _explicitIncludeFormXml;
        internal string _envFolder = "default";
        internal string _environmentHost;

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;

        public ManageFormTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context) : this(orgService, options, context, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ManageFormTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        
        [Description(
            "Manage Dataverse entity forms and system dashboards (systemform). Actions: 'list', 'detail', 'navigation_list' (read-only) | 'create', 'update', 'rename', 'undo' (mutations — require System Administrator).\n\n" +
            "WHEN TO USE:\n" +
            "- List or inspect entity forms and system dashboards (list, detail) before editing. For system dashboards, omit entity_name and use form_type=0.\n" +
            "- List the Related menu of an entity form with navigation_list and form_id before changing it with manage_navigation operations\n" +
            "- Create Main (2), Quick View (6), Quick Create (7), or Card (11) forms from inline FormXML or a file. Main, Quick View, and Card default to dry-run.\n" +
            "- Create a system dashboard with form_type=0, form_name, and formxml. Dashboard detail accepts form_id or a unique form_name match. Update and undo require form_id.\n" +
            "- Apply form operations via action=update (recommended: operations JSON) or raw formxml (advanced/undo)\n" +
            "- Add, update, remove, or move HTML and image web resource controls in the form body with manage_webresource operations.\n" +
            "- Bind installed PCF controls to field or subgrid instances with manage_custom_control operations. Discover names and manifest parameters with inspect_metadata(resource='custom_controls').\n" +
            "- Rename a form, or restore a form from a .formxml backup (undo) — the result's backupPath points to the pre-change backup; pass it as formxml to action='undo' to restore\n\n" +
            "RELATED TOOLS:\n" +
            "- inspect_metadata(resource='tables') → entity logical names; manage_ui(resource='view') → entity views; manage_admin(resource='publish') → batch publish\n" +
            "- See schema://formxml + docs://instructions_for_formxml for FormXML structure and operation examples")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            McpServer server,
            [Description("'list', 'detail', 'create', 'update', 'rename', 'undo', 'navigation_list'.")] string action = "",
            [Description("Entity display or logical name, e.g. 'Account' or 'account'. Omit for system dashboard list/detail/create/update/undo.")] string entity_name = "",
            [Description("Form GUID. Required for update/rename/undo/navigation_list. For detail, provide form_id or a form_name filter; use the GUID when name matches are ambiguous.")] string form_id = "",
            [Description("create/rename: new form name. list/detail: name contains filter. Dashboard list returns all matches. Entity list with one name match returns detail. In detail, ignored if form_id is set.")] string form_name = "",
            [Description("System dashboards: 0 (default) with entity_name omitted. Entity create: 2=Main, 6=QuickView, 7=QuickCreate, 11=Card. Entity list/detail: 0 or omit for all types, 2=Main, 4=Preview, 5=Mobile, 6=QuickView, 7=QuickCreate, 8=Dialog, 11=Card, 12=MainInteractive.")] int form_type = 0,
            [Description("List mode: include formxml in each entry (default false). Detail: include formxml (default true). Set false to omit it.")] bool? include_formxml = null,
            [Description("Raw FormXML or a file path for create/update. Required for dashboards. For undo, use the backupPath from update.")] string formxml = "",
            [Description("Entity-form update only: serialized JSON operation array. Each object uses action for the family and manage_action for its verb. See docs://instructions_for_formxml.")] string operations = "",
            [Description("Optional unmanaged solution unique or display name. Entity forms: create/update/rename/undo. System dashboards: create/update.")] string solution_name = "",
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default,
            [Description("Create only. Defaults to true for Main, Quick View, and Card. Server dry-run still applies.")] bool? dry_run = null)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new ManageFormTool(conn.OrgService, conn.Options, conn.Context) { _envFolder = conn.EnvFolderName };
                return worker.manage_form(server, action, entity_name, form_id, form_name, form_type, include_formxml, formxml, operations, solution_name, dry_run);
            }, cancellationToken);
        }

        public async Task<CallToolResult> manage_form(
            McpServer server,
            [Description("'list', 'detail', 'create', 'update', 'rename', 'undo', 'navigation_list'.")] string action = "",
            [Description("Entity display or logical name, e.g. 'Account' or 'account'. Omit for system dashboard list/detail/create/update/undo.")] string entity_name = "",
            [Description("Form GUID. Required for update/rename/undo/navigation_list. For detail, provide form_id or a form_name filter; use the GUID when name matches are ambiguous.")] string form_id = "",
            [Description("create/rename: new form name. list/detail: name contains filter. Dashboard list returns all matches. Entity list with one name match returns detail. In detail, ignored if form_id is set.")] string form_name = "",
            [Description("System dashboards: 0 (default) with entity_name omitted. Entity create: 2=Main, 6=QuickView, 7=QuickCreate, 11=Card. Entity list/detail: 0 or omit for all types, 2=Main, 4=Preview, 5=Mobile, 6=QuickView, 7=QuickCreate, 8=Dialog, 11=Card, 12=MainInteractive.")] int form_type = 0,
            [Description("List mode: include formxml in each entry (default false). Detail: include formxml (default true). Set false to omit it.")] bool? include_formxml = null,
            [Description("Raw FormXML or a file path for create/update. Required for dashboards. For undo, use the backupPath from update.")] string formxml = "",
            [Description("Entity-form update only: serialized JSON operation array. Each object uses action for the family and manage_action for its verb. See docs://instructions_for_formxml.")] string operations = "",
            [Description("Optional unmanaged solution unique or display name. Entity forms: create/update/rename/undo. System dashboards: create/update.")] string solution_name = "",
            [Description("Create only. Defaults to true for Main, Quick View, and Card. Server dry-run still applies.")] bool? dry_run = null,
            [Description("Undo only: .formxml.json backup file path returned by a previous update/rename/delete.")] string backup_path = "")
        {
            try
            {
                if (string.IsNullOrWhiteSpace(action))
                    return Error("action is required.", "Valid values: 'list', 'detail', 'create', 'update', 'rename', 'undo', 'navigation_list'.");

                var normalizedAction = action.Trim().ToLowerInvariant();
                if (normalizedAction.Contains("footer", StringComparison.Ordinal))
                    return Error(
                        "Model-driven form footers are deprecated (since October 2021) and cannot be created or edited. Existing legacy <footer> XML is preserved unchanged when modifying other parts of FormXML.",
                        "Dialog type 8 button footers are managed via manage_ui(resource='dialog').");
                _explicitIncludeFormXml = include_formxml;
                var includeFormXml = include_formxml ?? (normalizedAction == "detail");
                if (string.IsNullOrWhiteSpace(entity_name) &&
                    normalizedAction is "detail" or "update" &&
                    Guid.TryParse(form_id?.Trim(), out var lookupFormId) && lookupFormId != Guid.Empty)
                {
                    try
                    {
                        var formRecord = _orgService?.Retrieve("systemform", lookupFormId, new ColumnSet("objecttypecode", "type"));
                        if (formRecord != null)
                        {
                            var actualType = formRecord.GetAttributeValue<OptionSetValue>("type")?.Value;
                            var actualEntity = formRecord.GetAttributeValue<string>("objecttypecode");
                            if (actualType is DashboardFormType or 10)
                                return Error(
                                    "System Dashboards moved to manage_ui(resource='dashboard').",
                                    "Use manage_ui(resource='dashboard', action='list'|'detail'|'create'|'update'|'rename'|'set_default'|'delete'|'undo') instead.");
                            if (!string.IsNullOrWhiteSpace(actualEntity) && !string.Equals(actualEntity, "none", StringComparison.OrdinalIgnoreCase))
                            {
                                entity_name = actualEntity;
                                if (actualType.HasValue && form_type == 0)
                                    form_type = actualType.Value;
                            }
                        }
                    }
                    catch
                    {
                        // Fall through to standard validation when form lookup is unavailable.
                    }
                }
                var dashboard = string.IsNullOrWhiteSpace(entity_name) && form_type == DashboardFormType &&
                    normalizedAction is "list" or "detail" or "create" or "update";
                if (dashboard)
                    return Error(
                        "System Dashboards moved to manage_ui(resource='dashboard').",
                        "Use manage_ui(resource='dashboard', action='list'|'detail'|'create'|'update'|'rename'|'set_default'|'delete'|'undo') instead.");
                EntityMetadata entity = null;
                EntityMetadata[] entityCatalog = [];
                if (!dashboard && !(normalizedAction == "undo" && string.IsNullOrWhiteSpace(entity_name)))
                {
                    if (string.IsNullOrWhiteSpace(entity_name))
                        return Error("entity_name is required.", "Use inspect_metadata(resource='tables') to find the entity logical name.");
                    var entityResult = DisplayNameFirstResolver.ResolveEntity(_orgService, entity_name.Trim(), "manage_ui(resource='form')", out entityCatalog);
                    if (!entityResult.IsSuccess)
                        return Error(entityResult.Error);
                    entity = entityResult.Value;
                }
                var entityName = entity?.LogicalName;

                // Rule12: gate form mutations behind System Administrator.
                if (normalizedAction is "create" or "update" or "rename" or "undo"
                    && RoleGateHelper.EnsureSystemAdministrator(_orgService) is { } gate)
                    return gate;

                if (normalizedAction is "create" or "update" or "rename" or "undo")
                    _workspaceFolder = await WorkspaceFolderHelper.GetAsync(server);

                string solution = null;
                if (!string.IsNullOrWhiteSpace(solution_name))
                {
                    var supportsSolution = normalizedAction is "create" or "update"
                        || (!dashboard && normalizedAction is ("rename" or "undo"));
                    if (!supportsSolution)
                        return Error("solution_name is supported for entity form create, update, rename and undo, and system dashboard create and update.");
                    var resolved = SolutionResolverHelper.Resolve(_orgService, solution_name, requireUnmanaged: true);
                    if (!resolved.IsSuccess || string.IsNullOrWhiteSpace(resolved.UniqueName))
                        return Error(resolved.Error ?? $"Solution '{solution_name}' has no unique name.",
                            "Use inspect_metadata(resource='solution_components') to find valid solution names.");
                    solution = resolved.UniqueName;
                }

                return normalizedAction switch
                {
                    "list" => HandleList(entityName, form_name, form_type, includeFormXml),
                    "detail" => HandleDetail(entityName, form_id, form_name, form_type, includeFormXml),
                    "navigation_list" => HandleNavigationList(entityName, form_id, entityCatalog),
                    "create" => HandleCreate(entity, form_id, form_name, form_type, formxml, operations, solution, dry_run),
                    "update" => HandleUpdate(entityName, form_id, formxml, operations, solution, entityCatalog, dry_run),
                    "rename" => HandleRename(entityName, form_id, form_name, solution),
                    "undo" => HandleUndo(entityName, form_id, backup_path, solution),
                    _ => Error($"'{action}' is not a valid action.", "Valid actions: list, detail, create, update, rename, undo, navigation_list.")
                };
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        // ── Action: list ──────────────────────────────────────────────────

        private CallToolResult HandleList(string entityName, string formName, int formType, bool includeFormXml)
        {
            if (entityName != null && !string.IsNullOrWhiteSpace(formName))
                return FindFormsByName(entityName, formName.Trim(), formType, _explicitIncludeFormXml ?? true);

            if (formType != 0 && !ValidFormTypes.Contains(formType))
                return Error($"form_type={formType} is not valid.", "Valid values: 2=Main, 4=Preview, 5=Mobile, 6=QuickView, 7=QuickCreate, 8=Dialog, 11=Card, 12=MainInteractive. Use 0 or omit for all types.");

            var query = BuildListQuery(entityName, formType, includeFormXml);
            if (!string.IsNullOrWhiteSpace(formName))
                AddNameContainsFilter(query, formName.Trim());
            var result = _orgService.RetrieveMultiple(query);
            var forms = result.Entities;

            if (forms.Count == 0)
            {
                var typeHint = formType > 0 ? $" with type={formType}" : "";
                var message = entityName == null ? "No system dashboards found." : $"No forms found for '{entityName}'{typeHint}.";
                return Success(message, new UpsertFormResult
                {
                    Action = "list", Entity = entityName, TotalCount = 0, Status = "success"
                });
            }

            var entries = BuildFormListEntries(forms, includeFormXml);
            var summary = entityName == null
                ? $"Found {entries.Count} system dashboard(s)."
                : $"Found {entries.Count} form(s) for '{entityName}'.";
            return Success(summary, new UpsertFormResult
            {
                Action = "list", Entity = entityName, TotalCount = entries.Count,
                Forms = entries, Status = "success"
            });
        }

        private CallToolResult FindFormsByName(string entityName, string formName, int formType, bool includeFormXml = true)
        {
            if (formType != 0 && !ValidFormTypes.Contains(formType))
                return Error($"form_type={formType} is not valid.", "Valid values: 2=Main, 4=Preview, 5=Mobile, 6=QuickView, 7=QuickCreate, 8=Dialog, 11=Card, 12=MainInteractive. Use 0 or omit for all types.");

            var query = BuildListQuery(entityName, formType, includeFormXml: false);
            AddNameContainsFilter(query, formName);

            var result = _orgService.RetrieveMultiple(query);
            var forms = result.Entities;

            if (forms.Count == 0)
            {
                var typeHint = formType > 0 ? $" (type={MapFormType(formType)})" : "";
                return Error(
                    $"No form found matching '{formName}' for entity '{entityName}'{typeHint}.",
                    $"Use manage_ui(resource='form') with action='list' and entity_name='{entityName}' to list all available forms.");
            }

            if (forms.Count == 1)
                return HandleDetail(entityName, forms[0].GetAttributeValue<Guid>("formid").ToString(), "", formType, includeFormXml);

            // Multiple matches — return list for disambiguation
            var entries = BuildFormListEntries(forms, includeFormXml: false);
            return Error(
                $"Multiple forms match '{formName}' for '{entityName}' — provide form_id to proceed.",
                "See the 'forms' array in structuredContent for candidate form IDs.",
                new UpsertFormResult
                {
                    Action = "list", Entity = entityName, TotalCount = entries.Count,
                    Forms = entries, Status = "ambiguous"
                });
        }

        private static List<FormListEntry> BuildFormListEntries(ICollection<Entity> forms, bool includeFormXml)
        {
            var entries = new List<FormListEntry>(forms.Count);
            foreach (var form in forms)
            {
                var type = form.GetAttributeValue<OptionSetValue>("type")?.Value ?? 0;
                var activationState = form.GetAttributeValue<OptionSetValue>("formactivationstate")?.Value ?? 0;
                var entry = new FormListEntry
                {
                    FormId = form.GetAttributeValue<Guid>("formid").ToString(),
                    FormName = form.GetAttributeValue<string>("name") ?? "",
                    FormType = type,
                    FormTypeName = MapFormType(type),
                    IsDefault = form.GetAttributeValue<bool>("isdefault"),
                    IsActive = activationState == 1,
                    IsManaged = form.GetAttributeValue<bool>("ismanaged"),
                    Version = form.GetAttributeValue<int>("version")
                };
                if (includeFormXml)
                    entry.FormXml = form.GetAttributeValue<string>("formxml");
                entries.Add(entry);
            }
            return entries;
        }

        // ── Action: detail ────────────────────────────────────────────────

        private CallToolResult HandleDetail(string entityName, string formId, string formName, int formType = 0, bool includeFormXml = true)
        {
            var listCall = entityName == null
                ? "manage_ui(resource='form', action='list', form_type=0)"
                : $"manage_ui(resource='form', action='list', entity_name='{entityName}')";
            if (string.IsNullOrWhiteSpace(formId) && string.IsNullOrWhiteSpace(formName))
                return Error("form_id or form_name is required when action='detail'.",
                    entityName == null ? $"Use {listCall} to find system dashboard IDs."
                        : $"Pass form_id (GUID) or form_name (name filter). Use manage_ui(resource='form') with action='list' and entity_name='{entityName}' to find valid form IDs.");

            if (formType != 0 && !ValidFormTypes.Contains(formType))
                return Error($"form_type={formType} is not valid.", "Valid values: 2=Main, 4=Preview, 5=Mobile, 6=QuickView, 7=QuickCreate, 8=Dialog, 11=Card, 12=MainInteractive. Use 0 or omit for all types.");

            if (!string.IsNullOrWhiteSpace(formId))
            {
                if (!Guid.TryParse(formId.Trim(), out var id))
                    return Error($"'{formId}' is not a valid GUID.",
                        $"Pass a form GUID (e.g. from {listCall}), or use form_name instead.");
                return GetFormDetailResult(entityName, id, includeFormXml);
            }

            // form_name provided, no form_id
            var nameFilter = formName.Trim();
            var query = BuildListQuery(entityName, formType, includeFormXml: false);
            AddNameContainsFilter(query, nameFilter);

            IList<Entity> forms = _orgService.RetrieveMultiple(query).Entities;
            if (entityName != null && forms.Count > 1)
            {
                var exactMatches = forms.Where(form =>
                    string.Equals(form.GetAttributeValue<string>("name"), nameFilter, StringComparison.OrdinalIgnoreCase)).ToList();
                if (exactMatches.Count > 0)
                    forms = exactMatches;
            }

            if (forms.Count == 0)
            {
                var typeHint = formType > 0 ? $" with type '{MapFormType(formType)}'" : "";
                return Error(
                    entityName == null ? $"No system dashboard found matching name '{nameFilter}'."
                        : $"No form found matching name '{nameFilter}'{typeHint} for entity '{entityName}'.",
                    entityName == null ? $"Use {listCall} to list system dashboards."
                        : $"Use manage_ui(resource='form') with action='list' and entity_name='{entityName}' to list all available forms.");
            }

            if (forms.Count == 1)
                return GetFormDetailResult(entityName, forms[0].GetAttributeValue<Guid>("formid"), includeFormXml);

            // Multiple matches — return candidates for disambiguation
            var entries = BuildFormListEntries(forms, includeFormXml: false);
            return Error(
                entityName == null ? $"Multiple system dashboards match '{nameFilter}' — provide form_id for detail."
                    : $"Multiple forms match '{nameFilter}' for '{entityName}' — provide form_id for detail.",
                "See the 'forms' array in structuredContent for candidate form IDs.",
                new UpsertFormResult
                {
                    Action = "detail", Entity = entityName, TotalCount = entries.Count,
                    Forms = entries, Status = "ambiguous"
                });
        }

        private CallToolResult GetFormDetailResult(string entityName, Guid formId, bool includeFormXml = true)
        {
            var form = RetrieveFormById(formId, new ColumnSet(true), unpublished: true);

            if (form == null)
                return Error(
                    $"No form found with ID '{formId}'.",
                    entityName == null ? "Use manage_ui(resource='form', action='list', form_type=0) to find system dashboard IDs."
                        : $"Use manage_ui(resource='form') with action='list' and entity_name='{entityName}' to find valid form IDs.");

            var objectTypeCode = form.GetAttributeValue<string>("objecttypecode") ?? "";

            if (entityName == null && !IsSystemDashboard(form))
                return Error($"Form '{formId}' is not a system dashboard.", "Provide entity_name to inspect an entity form.");
            if (entityName != null && !string.Equals(entityName, objectTypeCode, StringComparison.OrdinalIgnoreCase))
                return Error(
                    $"Form '{formId}' belongs to '{objectTypeCode}', not '{entityName}'.",
                    $"Use action='list' entity_name='{entityName}' to find forms for that entity.");

            var name = form.GetAttributeValue<string>("name") ?? "";
            var type = form.GetAttributeValue<OptionSetValue>("type")?.Value ?? 0;
            var isDefault = form.GetAttributeValue<bool>("isdefault");
            var activationState = form.GetAttributeValue<OptionSetValue>("formactivationstate")?.Value ?? 0;
            var isManaged = form.GetAttributeValue<bool>("ismanaged");
            var version = form.GetAttributeValue<int>("version");
            var description = form.GetAttributeValue<string>("description");
            var formXml = form.GetAttributeValue<string>("formxml") ?? "";

            const int formXmlOffloadByteLimit = 24 * 1024;
            string inlineFormXml = null;
            string offloadPath = null;
            if (includeFormXml && !string.IsNullOrEmpty(formXml))
            {
                var formattedXml = PrettyPrintXml(formXml);
                if (Encoding.UTF8.GetByteCount(formattedXml) > formXmlOffloadByteLimit && !_options.DryRun)
                {
                    var resourceSubdir = entityName == null ? "dashboard" : objectTypeCode;
                    var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(_workspaceFolder, _envFolder, "form", resourceSubdir);
                    offloadPath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, formId, "formxml.xml", formattedXml);
                }
                else
                {
                    inlineFormXml = formattedXml;
                }
            }

            var scope = entityName == null ? "system dashboard" : $"'{objectTypeCode}' — {MapFormType(type)} form";
            var xmlNote = offloadPath != null
                ? $" formxml ({formXml.Length:N0} chars) written to '{offloadPath}'."
                : (includeFormXml ? " formxml in structuredContent." : "");
            var text = $"'{name}' ({formId}) on {scope}, " +
                $"{(activationState == 1 ? "active" : "inactive")}" +
                (isDefault ? ", default" : "") +
                (isManaged ? ", managed" : "") +
                $", version {version}." + xmlNote;

            var detailResult = new UpsertFormResult
            {
                Action = "detail",
                Entity = entityName == null ? null : objectTypeCode,
                FormId = formId.ToString(),
                FormName = name,
                Status = "success",
                FormType = type,
                FormTypeName = MapFormType(type),
                IsDefault = isDefault,
                IsActive = activationState == 1,
                IsManaged = isManaged,
                Version = version,
                Description = description,
                FormXml = inlineFormXml,
                FilePath = offloadPath
            };
            return offloadPath != null
                ? Success(text, detailResult, hint: McpFileOffloadHint.InspectFile(offloadPath))
                : Success(text, detailResult);
        }

        private CallToolResult HandleNavigationList(string entityName, string formId, EntityMetadata[] entityCatalog)
        {
            if (string.IsNullOrWhiteSpace(formId))
                return Error("form_id is required when action='navigation_list'.",
                    $"Use manage_ui(resource='form') with action='list' and entity_name='{entityName}' to find valid form IDs.");

            if (!Guid.TryParse(formId.Trim(), out var id))
                return Error($"'{formId}' is not a valid GUID.");

            var form = RetrieveForm(id);
            if (form == null)
                return Error($"Form '{id}' not found.");

            var objectTypeCode = form.GetAttributeValue<string>("objecttypecode");
            if (IsSystemDashboard(form) || !string.Equals(entityName, objectTypeCode, StringComparison.OrdinalIgnoreCase))
                return Error($"Form '{id}' belongs to '{objectTypeCode}', not '{entityName}'.");

            var formXml = form.GetAttributeValue<string>("formxml");
            if (string.IsNullOrWhiteSpace(formXml))
                return Error($"Form '{id}' has empty FormXML.");

            var document = XDocument.Parse(formXml);
            var navigation = new FormNavigation(_orgService, entityName, entityCatalog).List(document);
            var formName = form.GetAttributeValue<string>("name") ?? "";
            return Success($"Found {navigation.Count} Related navigation item(s) for form '{formName}' ({id}).", new UpsertFormResult
            {
                Action = "navigation_list", Entity = entityName, FormId = id.ToString(), FormName = formName,
                Status = "success", Navigation = navigation, TotalCount = navigation.Count
            });
        }

        // ── Action: create ────────────────────────────────────────────────

        private CallToolResult HandleCreate(EntityMetadata entity, string formId, string formName, int formType,
            string formxml, string operations, string solution, bool? dryRun)
        {
            var dashboard = entity == null;
            var verifyPublished = formType is MainFormType or QuickViewFormType or CardFormType;
            if (!dashboard && MainFormRecords.IsReadOnlyEntityFormType(formType))
                return Error($"Form type {formType} ({MapFormType(formType)}) is read-only and does not support 'create'. action='create' requires form_type=2 (Main), 6 (Quick View), 7 (Quick Create), or 11 (Card) for entity forms.");
            if (!dashboard && !verifyPublished && formType != QuickCreateFormType)
                return Error("action='create' requires form_type=2 (Main), 6 (Quick View), 7 (Quick Create), or 11 (Card) for entity forms. For a system dashboard, use form_type=0 and omit entity_name.");
            var kind = formType switch
            {
                DashboardFormType => "Dashboard",
                MainFormType => "Main form",
                QuickViewFormType => "Quick View form",
                CardFormType => "Card form",
                _ => "Quick Create form"
            };
            var entityName = entity?.LogicalName;
            var scope = dashboard ? "" : $" on '{entityName}'";
            if (string.IsNullOrWhiteSpace(formName) || formName.Trim().Length > 100)
                return Error("form_name must contain 1 to 100 characters when action='create'.");
            if (!string.IsNullOrWhiteSpace(formId) || !string.IsNullOrWhiteSpace(operations))
                return Error("action='create' does not accept form_id or operations.",
                    $"Pass form_name, form_type={formType}, and formxml. Dataverse assigns the new form ID.");
            if (string.IsNullOrWhiteSpace(formxml))
                return Error("formxml is required when action='create'.",
                    $"Pass FormXML for the {kind} inline or as a file path.");
            if (entity?.CanCreateForms?.Value == false)
                return Error($"Dataverse does not allow new forms on '{entityName}'.");

            formName = formName.Trim();
            var result = new UpsertFormResult
            {
                Action = "create", Entity = entityName, FormName = formName,
                FormType = formType, FormTypeName = MapFormType(formType), SolutionName = solution
            };

            var duplicate = FindFormByName(entityName, formName, formType, includeUnpublished: verifyPublished);
            if (duplicate != null)
            {
                result.FormId = duplicate.Id.ToString();
                result.Status = "already_exists";
                return Error($"A {kind} named '{formName}' already exists{scope} ({result.FormId}).",
                    "Use the existing form ID for detail or update. If only publishing failed, use manage_admin(resource='publish').", result);
            }

            var resolvedXml = ResolveFormXmlInputForWorkspace(formxml.Trim(), deleteTempFileAfterRead: false);
            if (resolvedXml == null)
                return Error($"FormXML file not found at '{formxml.Trim()}'.", "Pass inline FormXML or an existing file path.");

            var newFormXml = StripXmlDeclaration(resolvedXml);
            var (errors, warnings) = ValidateFormXmlCore(newFormXml, requireFormRoot: true, formKind: dashboard ? "dashboard" : kind);
            result.Validated = true;
            result.ValidationWarnings = warnings.Count > 0 ? warnings : null;
            if (errors.Count > 0)
            {
                result.Status = "blocked_validation";
                result.ValidationErrors = errors;
                return Error($"FormXML validation failed for new form '{formName}' — {errors.Count} error(s). First: {errors[0]}",
                    "Fix the FormXML errors and retry. Call read_instruction(name='docs://instructions_for_formxml', section='structure_reference') first (or schema://formxml via resources/read for full XSD).", result);
            }

            if (dryRun == true || _options.DryRun || _context.MutationsBlocked)
            {
                result.Status = "not_executed";
                return DryRun($"Would CREATE {kind} '{formName}'{scope}.", result);
            }

            var form = new Entity("systemform")
            {
                ["name"] = formName,
                ["type"] = new OptionSetValue(formType),
                ["formactivationstate"] = new OptionSetValue(1),
                ["formxml"] = newFormXml
            };
            if (!dashboard)
                form["objecttypecode"] = entityName;
            var id = DataverseMutationExecutor.Create(_context, _orgService, form);
            result.Action = "created";
            result.FormId = id.ToString();
            result.IsActive = true;
            AddFormToSolution(id, solution, result);
            result.Published = PublishForm(entityName, id);
            var publishSuppressed = PublishHelper.IsPublishSuppressed;
            result.Status = result.Published || publishSuppressed ? "created" : "created_publish_failed";

            if (verifyPublished && result.Published)
            {
                try
                {
                    var publishedForm = RetrieveForm(id, unpublished: false);
                    if (publishedForm == null || publishedForm.GetAttributeValue<OptionSetValue>("type")?.Value != formType ||
                        !string.Equals(publishedForm.GetAttributeValue<string>("objecttypecode"), entityName, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(publishedForm.GetAttributeValue<string>("name"), formName, StringComparison.Ordinal) ||
                        string.IsNullOrWhiteSpace(publishedForm.GetAttributeValue<string>("formxml")))
                    {
                        result.Status = "created_readback_mismatch";
                        return Partial($"Created {kind} '{formName}' ({id}){scope}. The published form did not match the expected name, type, table, or FormXML.", result);
                    }
                }
                catch (Exception ex)
                {
                    result.Status = "created_readback_failed";
                    return Partial($"Created {kind} '{formName}' ({id}){scope}. Could not verify the published form: {ex.Message}", result);
                }
            }

            var summary = result.Published
                ? $"Created and published {kind} '{formName}' ({id}){scope}."
                : publishSuppressed
                    ? $"Created {kind} '{formName}' ({id}){scope} (publish skipped; publish=false)."
                    : $"Created {kind} '{formName}' ({id}){scope} but publish failed. Retry with manage_admin(resource='publish').";
            return ReportFormMutation(summary, result);
        }

        // ── Action: update ────────────────────────────────────────────────

        private CallToolResult HandleUpdate(string entityName, string formId,
            string formxml, string operations, string solution, EntityMetadata[] entityCatalog, bool? dryRun = null)
        {
            if (string.IsNullOrWhiteSpace(formId))
                return Error("form_id is required when action='update'.",
                    $"Pass the target form GUID. Use manage_ui(resource='form') with action='list' and entity_name='{entityName}' to find valid form IDs.");

            if (!Guid.TryParse(formId.Trim(), out var id))
                return Error($"'{formId}' is not a valid GUID.",
                    $"Pass a form GUID (e.g. from manage_ui(resource='form', action='list', entity_name='{entityName}')).");

            var hasOperations = !string.IsNullOrWhiteSpace(operations);
            var hasFormxml    = !string.IsNullOrWhiteSpace(formxml);

            if (entityName == null && (!hasFormxml || hasOperations))
                return Error("System dashboard update requires formxml.", "Pass the full dashboard FormXML inline or as a file path.");

            if (!hasOperations && !hasFormxml)
                return Error(
                    "Provide 'operations' (recommended) or 'formxml' for action='update'.",
                    "- operations: JSON array of form operations (auto-builds + imports)\n- formxml: raw FormXML string or file path from a previous export. Call read_instruction(name='docs://instructions_for_formxml', section='operation_contract').");

            if (hasOperations && hasFormxml)
                return Error(
                    "Provide either 'operations' or 'formxml', not both.",
                    "Use 'operations' for the recommended inline build+import flow; 'formxml' for advanced/undo scenarios only.");

            if (hasOperations)
                return HandleUpdateWithOperations(entityName, id, operations, solution, entityCatalog, dryRun);

            return HandleUpdateWithFormXml(entityName, id, formxml, solution, dryRun);
        }

        private CallToolResult HandleUpdateWithOperations(string entityName, Guid id,
            string operations, string solution, EntityMetadata[] entityCatalog, bool? dryRun = null)
        {
            // 1. Parse operations JSON (JsonException bubbles to entry catch)
            var ops = JsonSerializer.Deserialize<List<JsonElement>>(operations);
            if (ops == null || ops.Count == 0)
                return Error("operations must be a non-empty JSON array.", "Call read_instruction(name='docs://instructions_for_formxml', section='operation_contract') for format and examples.");

            // 2. Retrieve current form
            var currentForm = RetrieveForm(id);
            if (currentForm == null)
                return Error(
                    $"Form '{id}' not found.",
                    $"Use manage_ui(resource='form') with action='list' and entity_name='{entityName}' to find valid form IDs.");

            var currentFormXml = currentForm.GetAttributeValue<string>("formxml") ?? "";
            var formName       = currentForm.GetAttributeValue<string>("name") ?? "";
            var objectTypeCode = currentForm.GetAttributeValue<string>("objecttypecode") ?? entityName;

            if (IsSystemDashboard(currentForm) || !string.Equals(entityName, objectTypeCode, StringComparison.OrdinalIgnoreCase))
                return Error(
                    $"Form '{id}' belongs to '{objectTypeCode}', not '{entityName}'.",
                    $"Use action='list' entity_name='{entityName}' to find forms for that entity.");

            var currentFormType = currentForm.GetAttributeValue<OptionSetValue>("type")?.Value;
            if (currentFormType.HasValue && MainFormRecords.IsReadOnlyEntityFormType(currentFormType.Value))
                return Error(
                    $"Form '{id}' (type {currentFormType.Value} - {MapFormType(currentFormType.Value)}) is read-only and cannot be updated.",
                    "Supported writable entity form types: 2 (Main), 6 (Quick View), 7 (Quick Create), 11 (Card).");

            if (string.IsNullOrWhiteSpace(currentFormXml))
                return Error($"Form '{id}' has empty FormXML.",
                    "The form record has no FormXML to modify. Restore it from a backup with action='undo', or edit the form in the maker portal.");

            // 3. Apply operations via runner (exceptions bubble to entry catch)
            var runner = new FormXmlOperationsRunner(_orgService, entityCatalog);
            var (modifiedFormXml, opSummaries, classIdMap) = runner.Run(currentFormXml, entityName, ops);

            // 5. Validate XSD (always — no bypass)
            var (errors, warnings) = ValidateFormXml(modifiedFormXml);
            if (runner.Warnings.Count > 0)
                warnings.AddRange(runner.Warnings);
            List<string> validationWarnings = warnings.Count > 0 ? warnings : null;
            var hintSuffix = runner.Hints.Count > 0
                ? string.Concat(runner.Hints.Select(h => $"\n[Hint] {h}"))
                : string.Empty;
            if (errors.Count > 0)
            {
                var allIssues = new List<string>(errors);
                if (warnings.Count > 0) allIssues.AddRange(warnings);
                return Error(
                    $"FormXML validation failed for form '{formName}' ({id}) — {errors.Count} error(s). First: {errors[0]}",
                    "Fix the FormXML errors and retry. Call read_instruction(name='docs://instructions_for_formxml', section='structure_reference') first (or schema://formxml via resources/read for full XSD).",
                    new UpsertFormResult
                    {
                        Action = "update",
                        Entity = entityName,
                        FormId = id.ToString(),
                        FormName = formName,
                        Status = "blocked_validation",
                        Validated = true,
                        ValidationErrors = allIssues,
                        ValidationWarnings = validationWarnings,
                        Published = false,
                        OperationsCount = ops?.Count
                    });
            }

            // 6. Update + Publish
            var updateEntity = new Entity("systemform", id);
            updateEntity["formxml"] = modifiedFormXml;
            if (dryRun == true || _options.DryRun || _context.MutationsBlocked)
                return DryRun($"Would UPDATE FormXML (operations) for form '{formName}' ({id}) on entity '{entityName}'.{hintSuffix}", new UpsertFormResult
                {
                    Action = "update",
                    Entity = entityName,
                    FormId = id.ToString(),
                    FormName = formName,
                    Status = "not_executed",
                    Validated = true,
                    ValidationWarnings = validationWarnings,
                    Published = false,
                    OperationsCount = ops?.Count,
                    SolutionName = solution
                });

            // Backup (fail-safe: exception bubbles to entry catch) — only when actually mutating
            var backupPath = SaveBackup(entityName, id, formName, currentFormXml, "update");
            DataverseMutationExecutor.Update(_context, _orgService, updateEntity);

            var result = new UpsertFormResult
            {
                Action = "updated", Entity = entityName, FormId = id.ToString(),
                FormName = formName,
                Validated = true, ValidationWarnings = validationWarnings,
                BackupPath = backupPath, SolutionName = solution,
                OperationsCount = ops.Count, FieldsResolved = classIdMap.Count
            };
            AddFormToSolution(id, solution, result);
            result.Published = PublishHelper.PublishEntity(_context, _orgService, objectTypeCode);
            var publishSuppressed = PublishHelper.IsPublishSuppressed;
            result.Status = result.Published || publishSuppressed ? "updated" : "updated_publish_failed";
            var summary = (result.Published || publishSuppressed
                ? $"Updated form '{formName}' ({id}) on '{entityName}' — {ops.Count} operation(s), validated, {(result.Published ? "published" : "publish skipped (publish=false)")}. Backup saved." +
                    (classIdMap.Count > 0 ? $" {classIdMap.Count} field(s) resolved." : "") +
                    (validationWarnings?.Count > 0 ? $" {validationWarnings.Count} validation warning(s) (see validationWarnings)." : "")
                : $"Updated form '{formName}' ({id}) on '{entityName}' but publish failed — Dataverse rejected the publish.") + hintSuffix;
            return ReportFormMutation(summary, result);
        }

        private CallToolResult HandleUpdateWithFormXml(string entityName, Guid id,
            string formxml, string solution, bool? dryRun = null)
        {
            var dashboard = entityName == null;
            // Resolve formxml: if it's a file path, read content from file.
            // In dry-run never delete the source file — zero disk side effects.
            var resolvedFormXml = ResolveFormXmlInputForWorkspace(formxml.Trim(), deleteTempFileAfterRead: !dashboard && !_options.DryRun);
            if (resolvedFormXml == null)
                return Error(
                    $"FormXML file not found at '{formxml.Trim()}'.",
                    "The file path may have been deleted. Re-run the export or use 'operations' for inline build+import.");

            // Step 1: Retrieve current form
            var currentForm = RetrieveForm(id, dashboard);
            if (currentForm == null)
                return Error(
                    $"Form '{id}' not found.",
                    $"Use manage_ui(resource='form') with action='list' and entity_name='{entityName}' to find valid form IDs.");

            var currentFormXml = currentForm.GetAttributeValue<string>("formxml") ?? "";
            var formName = currentForm.GetAttributeValue<string>("name") ?? "";
            var objectTypeCode = currentForm.GetAttributeValue<string>("objecttypecode") ?? entityName;

            if (dashboard && !IsSystemDashboard(currentForm))
                return Error($"Form '{id}' is not a system dashboard.", "Provide entity_name to update an entity form.");
            if (!dashboard && IsSystemDashboard(currentForm))
                return Error($"Form '{id}' is a system dashboard. Omit entity_name to update it.");

            // Validate entity name matches the form's actual entity
            if (!dashboard && !string.Equals(entityName, objectTypeCode, StringComparison.OrdinalIgnoreCase))
                return Error(
                    $"Form '{id}' belongs to '{objectTypeCode}', not '{entityName}'.",
                    $"Use action='list' entity_name='{entityName}' to find forms for that entity.");

            var currentFormType = currentForm.GetAttributeValue<OptionSetValue>("type")?.Value;
            if (!dashboard && currentFormType.HasValue && MainFormRecords.IsReadOnlyEntityFormType(currentFormType.Value))
                return Error(
                    $"Form '{id}' (type {currentFormType.Value} - {MapFormType(currentFormType.Value)}) is read-only and cannot be updated.",
                    "Supported writable entity form types: 2 (Main), 6 (Quick View), 7 (Quick Create), 11 (Card).");

            // Strip XML declaration from input
            var newFormXml = StripXmlDeclaration(resolvedFormXml);

            // Step 3: Validate new FormXML against XSD (always — no bypass)
            var (errors, warnings) = ValidateFormXml(newFormXml, requireFormRoot: dashboard, dashboard: dashboard);
            List<string> validationWarnings = warnings.Count > 0 ? warnings : null;

            if (errors.Count > 0)
            {
                var allIssues = new List<string>(errors);
                if (warnings.Count > 0) allIssues.AddRange(warnings);
                return Error(
                    $"FormXML validation failed for form '{formName}' ({id}) — {errors.Count} error(s). First: {errors[0]}",
                    "Fix the FormXML errors and retry. Call read_instruction(name='docs://instructions_for_formxml', section='structure_reference') first (or schema://formxml via resources/read for full XSD).",
                    new UpsertFormResult
                    {
                        Action = "update",
                        Entity = entityName,
                        FormId = id.ToString(),
                        FormName = formName,
                        Status = "blocked_validation",
                        Validated = true,
                        ValidationErrors = allIssues,
                        ValidationWarnings = validationWarnings,
                        Published = false
                    });
            }

            // Step 4: Update form record in Dataverse
            var update = new Entity("systemform", id);
            update["formxml"] = newFormXml;
            var result = new UpsertFormResult
            {
                Action = "update",
                Entity = entityName,
                FormId = id.ToString(),
                FormName = formName,
                Status = "not_executed",
                Validated = true,
                FormType = dashboard ? DashboardFormType : null,
                FormTypeName = dashboard ? "Dashboard" : null,
                SolutionName = solution
            };
            var target = dashboard ? $"dashboard '{formName}' ({id})" : $"form '{formName}' ({id}) on '{entityName}'";
            if (dryRun == true || _options.DryRun || _context.MutationsBlocked)
                return DryRun(dashboard ? $"Would UPDATE FormXML for {target}." :
                    $"Would UPDATE FormXML for form '{formName}' ({id}) on entity '{entityName}'.", result);

            // Backup (fail-safe: exception bubbles to entry catch) — only when actually mutating
            result.BackupPath = SaveBackup(entityName, id, formName, currentFormXml, "update");
            DataverseMutationExecutor.Update(_context, _orgService, update);

            AddFormToSolution(id, solution, result);
            result.Published = PublishForm(dashboard ? null : objectTypeCode, id);
            var publishSuppressed = PublishHelper.IsPublishSuppressed;
            result.Action = "updated";
            result.Status = result.Published || publishSuppressed ? "updated" : "updated_publish_failed";
            result.ValidationWarnings = validationWarnings;
            var summary = result.Published || publishSuppressed
                ? $"Updated {target} — raw FormXML import, validated, {(result.Published ? "published" : "publish skipped (publish=false)")}. Backup saved." +
                (validationWarnings?.Count > 0 ? $" {validationWarnings.Count} validation warning(s) (see validationWarnings)." : "")
                : $"Updated {target} but publish failed — Dataverse rejected the publish.";
            return ReportFormMutation(summary, result);
        }

        // ── Action: rename ────────────────────────────────────────────────

        private CallToolResult HandleRename(string entityName, string formId, string formName, string solution)
        {
            if (string.IsNullOrWhiteSpace(formId))
                return Error("form_id is required when action='rename'.",
                    $"Pass the target form GUID. Use manage_ui(resource='form') with action='list' and entity_name='{entityName}' to find valid form IDs.");

            if (!Guid.TryParse(formId.Trim(), out var id))
                return Error($"'{formId}' is not a valid GUID.",
                    $"Pass a form GUID (e.g. from manage_ui(resource='form', action='list', entity_name='{entityName}')).");

            if (string.IsNullOrWhiteSpace(formName))
                return Error("form_name is required when action='rename'.",
                    "Pass the new form name in form_name.");

            formName = formName.Trim();

            // Step 1: Retrieve current form
            var currentForm = RetrieveForm(id);
            if (currentForm == null)
                return Error(
                    $"Form '{id}' not found.",
                    $"Use manage_ui(resource='form') with action='list' and entity_name='{entityName}' to find valid form IDs.");

            var oldName = currentForm.GetAttributeValue<string>("name") ?? "";
            var objectTypeCode = currentForm.GetAttributeValue<string>("objecttypecode") ?? entityName;
            var formType = currentForm.GetAttributeValue<OptionSetValue>("type")?.Value;

            // Validate entity name matches the form's actual entity
            if (IsSystemDashboard(currentForm) || !string.Equals(entityName, objectTypeCode, StringComparison.OrdinalIgnoreCase))
                return Error(
                    $"Form '{id}' belongs to '{objectTypeCode}', not '{entityName}'.",
                    $"Use action='list' entity_name='{entityName}' to find forms for that entity.");

            if (formType.HasValue && MainFormRecords.IsReadOnlyEntityFormType(formType.Value))
                return Error(
                    $"Form '{id}' (type {formType.Value} - {MapFormType(formType.Value)}) is read-only and cannot be renamed.",
                    "Supported writable entity form types: 2 (Main), 6 (Quick View), 7 (Quick Create), 11 (Card).");

            // Step 2: Check for duplicate name (same entity + same form type, excluding current form)
            var duplicate = FindFormByName(objectTypeCode, formName, formType, excludeFormId: id);
            if (duplicate != null)
            {
                var dupId = duplicate.GetAttributeValue<Guid>("formid");
                return Error(
                    $"A form named '{formName}' already exists on '{entityName}' (FormId {dupId}).",
                    "Choose a different name.");
            }

            // Step 3: Rename
            var update = new Entity("systemform", id)
            {
                ["name"] = formName
            };
            if (_options.DryRun)
                return DryRun($"Would RENAME form '{oldName}' to '{formName}' ({id}) on entity '{entityName}'.", new UpsertFormResult
                {
                    Action = "rename",
                    Entity = entityName,
                    FormId = id.ToString(),
                    FormName = formName,
                    Status = "not_executed",
                    SolutionName = solution,
                    Published = false
                });

            // Backup (fail-safe: exception bubbles to entry catch) — only when actually mutating
            var currentFormXml = currentForm.GetAttributeValue<string>("formxml") ?? "";
            var backupPath = SaveBackup(entityName, id, oldName, currentFormXml, "rename");
            DataverseMutationExecutor.Update(_context, _orgService, update);

            var result = new UpsertFormResult
            {
                Action = "renamed",
                Entity = entityName,
                FormId = id.ToString(),
                FormName = formName,
                Validated = false,
                BackupPath = backupPath,
                SolutionName = solution
            };
            AddFormToSolution(id, solution, result);
            result.Published = PublishHelper.PublishEntity(_context, _orgService, objectTypeCode);
            var publishSuppressed = PublishHelper.IsPublishSuppressed;
            result.Status = result.Published || publishSuppressed ? "renamed" : "renamed_publish_failed";
            var summary = result.Published || publishSuppressed
                ? $"Renamed form '{oldName}' → '{formName}' ({id}) on '{entityName}', {(result.Published ? "published" : "publish skipped (publish=false)")}. Backup saved."
                : $"Renamed form '{oldName}' → '{formName}' ({id}) on '{entityName}' but publish failed — Dataverse rejected the publish.";
            return ReportFormMutation(summary, result);
        }

        // ── Action: undo ──────────────────────────────────────────────────

        private CallToolResult HandleUndo(string entityName, string formId,
            string backupFilePath, string solution)
        {
            var currentHost = McpUndoPipeline.ResolveHost(_orgService, _environmentHost);
            Guid requestedId = Guid.Empty;
            if (!string.IsNullOrWhiteSpace(formId))
            {
                if (!Guid.TryParse(formId.Trim(), out requestedId) || requestedId == Guid.Empty)
                    return Error($"'{formId}' is not a valid GUID.",
                        $"Pass a form GUID (e.g. from manage_ui(resource='form', action='list', entity_name='{entityName}')).");
            }

            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupFilePath,
                _workspaceFolder,
                expectedResource: "form",
                currentEnvironmentHost: currentHost,
                requiredExtension: ".formxml.json");
            if (loadError != null)
                return loadError;

            backupFilePath = loaded.ResolvedPath;
            var backupData = loaded.Envelope.Data.Deserialize<FormBackup>(McpUndoPipeline.EnvelopeJsonOptions);
            if (backupData == null || string.IsNullOrWhiteSpace(backupData.FormXml))
                return Error(
                    $"Backup file '{backupFilePath}' is empty or invalid.",
                    "The backup file must be an Envelope v2 .formxml.json file with a 'formxml' field.");

            Guid id = requestedId;
            if (!string.IsNullOrWhiteSpace(backupData.FormId))
            {
                if (!Guid.TryParse(backupData.FormId, out var backupFormId) || backupFormId == Guid.Empty)
                    return Error(
                        $"Backup file has invalid formId '{backupData.FormId}'.",
                        "Pass the backupPath created for the target form_id.");
                if (requestedId != Guid.Empty && backupFormId != requestedId)
                    return Error(
                        $"Backup file belongs to form '{backupData.FormId}', not '{requestedId}'.",
                        "Pass the backupPath created for the target form_id.");
                if (id == Guid.Empty)
                    id = backupFormId;
            }
            if (id == Guid.Empty)
                return Error("form_id is required when backup file has no formId.",
                    "Pass id or use a backup file containing formId.");

            var effectiveEntity = !string.IsNullOrWhiteSpace(entityName) ? entityName : backupData.Entity;
            if (!string.IsNullOrWhiteSpace(entityName) && !string.IsNullOrWhiteSpace(backupData.Entity) &&
                !string.Equals(backupData.Entity, entityName, StringComparison.OrdinalIgnoreCase))
                return Error(
                    $"Backup file belongs to entity '{backupData.Entity}', not '{entityName}'.",
                    "Pass a backup file created for the target entity.");
            if (string.IsNullOrWhiteSpace(effectiveEntity))
                return Error("entity_name is required when backup file has no entity.",
                    "Pass entity_name or use a backup file containing entity.");

            var restoredFormXml = StripXmlDeclaration(backupData.FormXml.Trim());

            // Step 2: Validate restored FormXML against XSD before touching Dataverse
            var (errors, warnings) = ValidateFormXml(restoredFormXml, requireFormRoot: false, dashboard: false);
            List<string> validationWarnings = warnings.Count > 0 ? warnings : null;

            var currentForm = RetrieveForm(id, dashboard: false);
            var formName = currentForm?.GetAttributeValue<string>("name") ?? backupData.FormName ?? "Restored Form";

            if (errors.Count > 0)
            {
                var allIssues = new List<string>(errors);
                if (warnings.Count > 0) allIssues.AddRange(warnings);
                return Error(
                    $"Backup file failed FormXML validation for form '{formName}' ({id}) — {errors.Count} error(s). First: {errors[0]}",
                    "The backup file may be corrupted. Re-run update/rename to create a fresh backup, or fix the FormXML in the file. Read schema://formxml for valid structure.",
                    new UpsertFormResult
                    {
                        Action = "undo",
                        Entity = effectiveEntity,
                        FormId = id.ToString(),
                        FormName = formName,
                        Status = "blocked_validation",
                        Validated = true,
                        ValidationErrors = allIssues,
                        ValidationWarnings = validationWarnings,
                        RestoredFromBackup = backupFilePath,
                        Published = false
                    });
            }

            // Branch A: Existing form -> Update + pre_undo backup
            if (currentForm != null)
            {
                var objectTypeCode = currentForm.GetAttributeValue<string>("objecttypecode") ?? effectiveEntity;
                var currentFormXml = currentForm.GetAttributeValue<string>("formxml") ?? "";

                if (IsSystemDashboard(currentForm))
                    return Error($"Form '{id}' is a system dashboard. Use manage_ui(resource='dashboard', action='undo').");
                if (!string.Equals(effectiveEntity, objectTypeCode, StringComparison.OrdinalIgnoreCase))
                    return Error(
                        $"Form '{id}' belongs to '{objectTypeCode}', not '{effectiveEntity}'.",
                        $"Use action='list' entity_name='{effectiveEntity}' to find forms for that entity.");

                var update = new Entity("systemform", id);
                update["formxml"] = restoredFormXml;
                if (_options.DryRun)
                    return DryRun($"Would UNDO form '{formName}' ({id}) from backup on entity '{effectiveEntity}'.", new UpsertFormResult
                    {
                        Action = "undo",
                        Entity = effectiveEntity,
                        FormId = id.ToString(),
                        FormName = formName,
                        Status = "not_executed",
                        Validated = true,
                        RestoredFromBackup = backupFilePath,
                        SolutionName = solution,
                        Published = false
                    });
                var preUndoBackupPath = SaveBackup(effectiveEntity, id, formName, currentFormXml, "pre_undo");
                DataverseMutationExecutor.Update(_context, _orgService, update);

                var target = $"form '{formName}' ({id}) on '{effectiveEntity}'";
                var result = new UpsertFormResult
                {
                    Action = "undo",
                    Entity = effectiveEntity,
                    FormId = id.ToString(),
                    FormName = formName,
                    Validated = true,
                    ValidationWarnings = validationWarnings,
                    BackupPath = preUndoBackupPath,
                    RestoredFromBackup = backupFilePath,
                    SolutionName = solution
                };
                AddFormToSolution(id, solution, result);
                result.Published = PublishForm(objectTypeCode, id);
                var publishSuppressed = PublishHelper.IsPublishSuppressed;
                result.Status = result.Published || publishSuppressed ? "undone" : "undone_publish_failed";
                var summary = result.Published || publishSuppressed
                    ? $"Undid {target} from '{backupFilePath}', validated, {(result.Published ? "published" : "publish skipped (publish=false)")}." +
                        (validationWarnings?.Count > 0 ? $" {validationWarnings.Count} validation warning(s) (see validationWarnings)." : "")
                    : $"Undid {target} from '{backupFilePath}' but publish failed — Dataverse rejected the publish.";
                return ReportFormMutation(summary, result);
            }

            // Branch B: Deleted form -> Re-create via TryCreateWithOriginalGuid
            var formType = backupData.FormType is > 0 ? backupData.FormType.Value : MainFormType;
            if (_options.DryRun)
                return DryRun($"Would UNDO delete (re-create) form '{formName}' ({id}) on entity '{effectiveEntity}' from backup '{backupFilePath}'.", new UpsertFormResult
                {
                    Action = "undo",
                    Entity = effectiveEntity,
                    FormId = id.ToString(),
                    FormName = formName,
                    Status = "not_executed",
                    Validated = true,
                    RestoredFromBackup = backupFilePath,
                    SolutionName = solution,
                    Published = false
                });

            var createEntity = new Entity("systemform")
            {
                ["name"] = formName,
                ["objecttypecode"] = effectiveEntity,
                ["type"] = new OptionSetValue(formType),
                ["formxml"] = restoredFormXml
            };
            if (!string.IsNullOrEmpty(backupData.Description))
                createEntity["description"] = backupData.Description;
            if (backupData.FormActivationState.HasValue)
                createEntity["formactivationstate"] = new OptionSetValue(backupData.FormActivationState.Value);
            if (backupData.IsDesktopEnabled.HasValue)
                createEntity["isdesktopenabled"] = backupData.IsDesktopEnabled.Value;
            if (backupData.IsTabletEnabled.HasValue)
                createEntity["istabletenabled"] = backupData.IsTabletEnabled.Value;
            if (!string.IsNullOrWhiteSpace(backupData.FormJson))
                createEntity["formjson"] = backupData.FormJson;

            var createdId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                _context, _orgService, createEntity, id,
                out var reusedOriginalGuid, out var fallbackWarning);

            if (fallbackWarning != null)
            {
                validationWarnings ??= new List<string>();
                validationWarnings.Add(fallbackWarning);
            }

            var recreateResult = new UpsertFormResult
            {
                Action = "undo",
                Entity = effectiveEntity,
                FormId = createdId.ToString(),
                FormName = formName,
                Validated = true,
                ValidationWarnings = validationWarnings,
                RestoredFromBackup = backupFilePath,
                SolutionName = solution
            };
            AddFormToSolution(createdId, solution, recreateResult);
            recreateResult.Published = PublishForm(effectiveEntity, createdId);
            var recreatePublishSuppressed = PublishHelper.IsPublishSuppressed;
            recreateResult.Status = recreateResult.Published || recreatePublishSuppressed ? "undone" : "undone_publish_failed";
            var guidSummary = reusedOriginalGuid
                ? $"original form ID ({createdId}) preserved"
                : $"assigned NEW form ID ({createdId}; original {id} fallback)";
            var recreateSummary = recreateResult.Published || recreatePublishSuppressed
                ? $"Undid delete — re-created form '{formName}' ({guidSummary}) on '{effectiveEntity}' from '{backupFilePath}', validated, {(recreateResult.Published ? "published" : "publish skipped (publish=false)")}."
                : $"Undid delete — re-created form '{formName}' ({guidSummary}) on '{effectiveEntity}' from '{backupFilePath}' but publish failed.";
            return ReportFormMutation(recreateSummary, recreateResult);
        }

        // ── List/Detail Helpers ───────────────────────────────────────────

        private static readonly int[] ValidFormTypes = { 0, 2, 4, 5, 6, 7, 8, 11, 12 };

        private static QueryExpression BuildListQuery(string entityName, int formType, bool includeFormXml)
        {
            var columns = new ColumnSet(
                "formid", "name", "type", "formactivationstate",
                "isdefault", "description", "ismanaged", "version");

            if (includeFormXml)
                columns.AddColumn("formxml");

            var query = new QueryExpression("systemform")
            {
                ColumnSet = columns
            };

            if (entityName == null)
            {
                query.Criteria.AddCondition("type", ConditionOperator.Equal, DashboardFormType);
                var scope = query.Criteria.AddFilter(LogicalOperator.Or);
                scope.AddCondition("objecttypecode", ConditionOperator.Equal, "none");
                scope.AddCondition("objecttypecode", ConditionOperator.Null);
            }
            else
            {
                query.Criteria.AddCondition("objecttypecode", ConditionOperator.Equal, entityName);
                query.Criteria.AddCondition("formactivationstate", ConditionOperator.Equal, 1);
                if (formType != 0)
                    query.Criteria.AddCondition("type", ConditionOperator.Equal, formType);
            }

            query.AddOrder("type", OrderType.Ascending);
            query.AddOrder("name", OrderType.Ascending);

            return query;
        }

        private static void AddNameContainsFilter(QueryExpression query, string name)
        {
            var escapedName = name.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");
            query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{escapedName}%");
        }

        private static string MapFormType(int type) => type switch
        {
            0 => "Dashboard",
            2 => "Main",
            4 => "Preview",
            5 => "Mobile",
            6 => "QuickView",
            7 => "QuickCreate",
            8 => "Dialog",
            11 => "Card",
            12 => "MainInteractive",
            _ => $"Other({type})"
        };

        private static string PrettyPrintXml(string xml)
        {
            var doc = XDocument.Parse(xml);
            var settings = new XmlWriterSettings
            {
                Indent = true,
                IndentChars = "  ",
                OmitXmlDeclaration = true
            };
            var sb = new StringBuilder(xml.Length + 256);
            using (var writer = XmlWriter.Create(sb, settings))
            {
                doc.WriteTo(writer);
            }
            return sb.ToString();
        }

        // ── Shared Helpers (write actions) ────────────────────────────────

        private static bool IsSystemDashboard(Entity form) =>
            form.GetAttributeValue<OptionSetValue>("type")?.Value == DashboardFormType;

        private bool PublishForm(string entityName, Guid id) => entityName == null
            ? PublishHelper.PublishDashboard(_context, _orgService, id)
            : PublishHelper.PublishEntity(_context, _orgService, entityName);

        private void AddFormToSolution(Guid id, string solution, UpsertFormResult result)
        {
            if (solution == null) return;
            var association = SolutionComponentCreateHelper.AddExistingComponent(
                _context, _orgService, id, SystemFormComponentType, solution);
            result.IsAddToSolution = association.IsAddToSolution;
            result.SolutionWarning = association.AddToSolutionWarning;
        }

        private CallToolResult ReportFormMutation(string summary, UpsertFormResult result)
        {
            var publishOk = result.Published || PublishHelper.IsPublishSuppressed;
            if (result.SolutionWarning != null)
            {
                if (publishOk)
                    result.Status += "_solution_failed";
                var kind = result.Entity == null ? "dashboard" : "form";
                return Partial($"{summary} Could not add the {kind} to solution '{result.SolutionName}'. {result.SolutionWarning}", result);
            }
            return publishOk ? Success(summary, result) : Partial(summary, result);
        }

        private Entity RetrieveForm(Guid formId, bool dashboard = false, bool unpublished = true) =>
            RetrieveFormById(formId, new ColumnSet("formxml", "name", "objecttypecode", "type"), unpublished: unpublished || dashboard);

        private Entity RetrieveFormById(Guid formId, ColumnSet columns, bool unpublished)
        {
            if (unpublished)
            {
                try
                {
                    var response = (RetrieveUnpublishedResponse)_orgService.Execute(new RetrieveUnpublishedRequest
                    {
                        Target = new EntityReference("systemform", formId),
                        ColumnSet = columns
                    });
                    if (response?.Entity != null)
                        return response.Entity;
                }
                catch (Exception) { /* Fall back to query-based retrieval when RetrieveUnpublished is unavailable or row is missing. */ }
            }

            // RetrieveMultiple never throws on a missing row (Retrieve does) — returns empty set.
            var query = new QueryExpression("systemform")
            {
                ColumnSet = columns,
                TopCount = 1
            };
            query.Criteria.AddCondition("formid", ConditionOperator.Equal, formId);
            var result = unpublished ? RetrieveDashboardForms(query) : _orgService.RetrieveMultiple(query);
            return result.Entities.Count > 0 ? result.Entities[0] : null;
        }

        private EntityCollection RetrieveDashboardForms(QueryExpression query)
        {
            try
            {
                var response = (RetrieveUnpublishedMultipleResponse)_orgService.Execute(
                    new RetrieveUnpublishedMultipleRequest { Query = query });
                if (response.EntityCollection?.Entities.Count > 0)
                    return response.EntityCollection;
            }
            catch (Exception) { /* Some environments expose only the published records. */ }
            return _orgService.RetrieveMultiple(query);
        }

        /// <summary>
        /// Resolves the formxml input: detects whether the input is a file path or inline XML,
        /// reads the file if needed, and returns the raw FormXML string.
        /// Supported file types:
        ///   .formxml.json / .json — backup envelope written by SaveBackup; extracts the "formxml" field.
        ///   .formxml / .xml       — raw FormXML file; returned as-is (temp .formxml files are deleted after read).
        /// Returns null if the path was detected but the file does not exist.
        /// </summary>
        private string ResolveFormXmlInputForWorkspace(string formxml, bool deleteTempFileAfterRead = true)
        {
            if (string.IsNullOrWhiteSpace(formxml) || formxml.TrimStart().StartsWith("<"))
                return ResolveFormXmlInput(formxml, deleteTempFileAfterRead);

            var trimmed = formxml.Trim();
            if (!Path.IsPathRooted(trimmed) && LooksLikeFormXmlPath(trimmed))
            {
                var workspacePath = DevKitWorkspaceHelper.ResolveBackupPath(trimmed, _workspaceFolder);
                if (File.Exists(workspacePath))
                    return ResolveFormXmlInput(workspacePath, deleteTempFileAfterRead);
            }

            return ResolveFormXmlInput(trimmed, deleteTempFileAfterRead);
        }

        private static bool LooksLikeFormXmlPath(string formxml) =>
            formxml.Contains('\\') ||
            formxml.Contains('/') ||
            formxml.Contains(':') ||
            formxml.EndsWith(".formxml", StringComparison.OrdinalIgnoreCase) ||
            formxml.EndsWith(".formxml.json", StringComparison.OrdinalIgnoreCase) ||
            formxml.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
            formxml.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

        private static string ResolveFormXmlInput(string formxml, bool deleteTempFileAfterRead = true)
        {
            // Inline XML always starts with '<' — return immediately without any file I/O.
            if (formxml.TrimStart().StartsWith("<"))
                return formxml;

            // Detect whether the value looks like a file path.
            // A path contains a separator character (\, /) or a drive-letter colon (:),
            // or ends with one of the known FormXML file extensions.
            if (!LooksLikeFormXmlPath(formxml))
                return formxml; // Treat as raw XML; the XML parser will surface a clear error if invalid.

            // Path detected — verify the file exists before reading.
            if (!File.Exists(formxml))
                return null; // Signals "file not found" to the caller.

            // ── .formxml.json / .json — backup envelope ──────────────────
            // Backup files written by SaveBackup are JSON objects with a "formxml" field.
            // Try to parse as the envelope first; fall through to raw read on failure.
            if (formxml.EndsWith(".formxml.json", StringComparison.OrdinalIgnoreCase) ||
                formxml.EndsWith(".json",         StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var jsonText = File.ReadAllText(formxml, Encoding.UTF8);
                    using var doc = JsonDocument.Parse(jsonText);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        if (doc.RootElement.TryGetProperty("data", out var dataEl) &&
                            dataEl.ValueKind == JsonValueKind.Object)
                        {
                            var envelopeBackup = dataEl.Deserialize<FormBackup>(McpUndoPipeline.EnvelopeJsonOptions);
                            if (envelopeBackup != null && !string.IsNullOrWhiteSpace(envelopeBackup.FormXml))
                                return envelopeBackup.FormXml.Trim();
                        }
                        var backupData = doc.RootElement.Deserialize<FormBackup>(McpUndoPipeline.EnvelopeJsonOptions);
                        if (backupData != null && !string.IsNullOrWhiteSpace(backupData.FormXml))
                            return backupData.FormXml.Trim();
                    }
                    // If FormXml field is missing/empty, fall through to raw read below.
                }
                catch (JsonException)
                {
                    // Not a valid backup JSON — fall through and try reading as raw XML.
                }
                // Backup files are intentionally kept; do not delete them.
                return File.ReadAllText(formxml, Encoding.UTF8).Trim();
            }

            // ── .formxml / .xml — raw FormXML file ───────────────────────
            var content = File.ReadAllText(formxml, Encoding.UTF8).Trim();

            // Delete only bare .formxml temp files (generated by build_form_xml).
            // Do NOT delete .xml or any other extension — those are user files.
            // Skipped in dry-run: the path is caller-controlled and a dry-run session
            // must leave zero disk side effects.
            if (deleteTempFileAfterRead && formxml.EndsWith(".formxml", StringComparison.OrdinalIgnoreCase))
                try { File.Delete(formxml); } catch { /* best effort cleanup */ }

            return content;
        }

        private Entity FindFormByName(string entityName, string formName, int? formType, Guid? excludeFormId = null,
            bool includeUnpublished = false)
        {
            var query = new QueryExpression("systemform")
            {
                ColumnSet = new ColumnSet("formid", "name"),
                TopCount = 1
            };
            if (entityName != null)
                query.Criteria.AddCondition("objecttypecode", ConditionOperator.Equal, entityName);
            query.Criteria.AddCondition("name", ConditionOperator.Equal, formName);

            if (formType.HasValue)
                query.Criteria.AddCondition("type", ConditionOperator.Equal, formType.Value);

            if (excludeFormId.HasValue)
                query.Criteria.AddCondition("formid", ConditionOperator.NotEqual, excludeFormId.Value);

            var result = includeUnpublished
                ? ((RetrieveUnpublishedMultipleResponse)_orgService.Execute(new RetrieveUnpublishedMultipleRequest { Query = query })).EntityCollection
                    ?? throw new InvalidOperationException("Dataverse did not return the form collection for the duplicate check.")
                : entityName == null ? RetrieveDashboardForms(query) : _orgService.RetrieveMultiple(query);
            return result.Entities.Count > 0 ? result.Entities[0] : null;
        }

        private string SaveBackup(string entityName, Guid formId, string formName, string currentFormXml, string action = "update")
        {
            var prettyXml = PrettyPrintXml(currentFormXml);
            var singleLineXml = prettyXml
                .Replace("\r\n", "").Replace("\n", "").Replace("\r", "");
            singleLineXml = System.Text.RegularExpressions.Regex.Replace(singleLineXml, @">\s+<", "><");
            return WriteBackup(_workspaceFolder, _envFolder, entityName, formId, formName, singleLineXml, action,
                environmentHost: McpUndoPipeline.ResolveHost(_orgService, _environmentHost));
        }

        internal static string WriteBackup(string workspaceFolder, string envFolder, string entityName,
            Guid formId, string formName, string formXml, string action,
            string environmentHost = null,
            int? formType = null,
            string description = null,
            int? formActivationState = null,
            bool? isDesktopEnabled = null,
            bool? isTabletEnabled = null,
            string formJson = null)
        {
            var safeAction = string.IsNullOrWhiteSpace(action) ? "update" : action.Trim().ToLowerInvariant();
            var backupData = new FormBackup
            {
                Entity = entityName,
                FormId = formId.ToString(),
                FormName = formName,
                FormType = formType,
                Description = description,
                FormActivationState = formActivationState,
                IsDesktopEnabled = isDesktopEnabled,
                IsTabletEnabled = isTabletEnabled,
                FormJson = formJson,
                Timestamp = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
                TimestampUtc = DateTime.UtcNow.ToString("O"),
                FormXml = formXml
            };

            return McpUndoPipeline.SaveEnvelopeBackup(
                workspaceFolder,
                envFolder,
                environmentHost,
                tool: "manage_ui",
                resource: "form",
                action: safeAction,
                objectId: formId,
                objectName: formName,
                undoSupported: true,
                suffixWithExt: $"{safeAction}.formxml.json",
                data: backupData,
                subSegments: entityName ?? "dashboard");
        }

        internal static (List<string> Errors, List<string> Warnings) ValidateFormXml(string formXml, bool requireFormRoot = false,
            bool dashboard = false) => ValidateFormXmlCore(formXml, requireFormRoot, dashboard ? "dashboard" : "Quick Create form");

        private static (List<string> Errors, List<string> Warnings) ValidateFormXmlCore(string formXml, bool requireFormRoot, string formKind)
        {
            var errors = new List<string>();
            var warnings = new List<string>();

            try
            {
                var schemaSet = GetSchemaSet();
                if (schemaSet == null || schemaSet.Count == 0)
                {
                    if (requireFormRoot) errors.Add("Error: The FormXML schema is unavailable.");
                    return (errors, warnings);
                }

                var settings = new XmlReaderSettings
                {
                    ValidationType = ValidationType.Schema,
                    Schemas = schemaSet
                };

                settings.ValidationEventHandler += (sender, e) =>
                {
                    var location = "";
                    if (e.Exception?.LineNumber > 0)
                        location = $"Line {e.Exception.LineNumber}, Col {e.Exception.LinePosition}: ";

                    var message = e.Message;

                    if (IsSchemaEvolutionError(message))
                    {
                        warnings.Add($"Warning: {location}{message}");
                    }
                    else if (e.Severity == XmlSeverityType.Warning)
                    {
                        warnings.Add($"Warning: {location}{message}");
                    }
                    else
                    {
                        errors.Add($"Error: {location}{message}");
                    }
                };

                using var stringReader = new StringReader(formXml);
                using var xmlReader = XmlReader.Create(stringReader, settings);
                if (requireFormRoot && (xmlReader.MoveToContent() != XmlNodeType.Element || xmlReader.Name != "form" || xmlReader.NamespaceURI.Length != 0))
                {
                    errors.Add($"Error: FormXML for a {formKind} must have a <form> root element.");
                    return (errors, warnings);
                }
                while (xmlReader.Read()) { }
            }
            catch (XmlException xmlEx)
            {
                errors.Add($"Error: XML Parsing Error at Line {xmlEx.LineNumber}, Col {xmlEx.LinePosition}: {xmlEx.Message}");
            }
            catch (Exception ex)
            {
                errors.Add($"Error: Validation failed: {ex.Message}");
            }

            return (errors, warnings);
        }

        private static bool IsSchemaEvolutionError(string message)
        {
            return message.Contains("attribute is not declared") ||
                   message.Contains("is not declared");
        }

        private static XmlSchemaSet GetSchemaSet()
        {
            if (_cachedSchemaSet != null) return _cachedSchemaSet;

            lock (_schemaLock)
            {
                if (_cachedSchemaSet != null) return _cachedSchemaSet;

                var assembly = Assembly.GetExecutingAssembly();
                var resourceNames = assembly.GetManifestResourceNames();

                string[] schemaFiles = ["FormXml.xsd", "RibbonCore.xsd", "RibbonTypes.xsd", "RibbonWSS.xsd"];

                var schemas = new XmlSchemaSet();

                foreach (var schemaFile in schemaFiles)
                {
                    var resourceName = resourceNames.FirstOrDefault(n => n.EndsWith(schemaFile));
                    if (resourceName == null) continue;

                    using var stream = assembly.GetManifestResourceStream(resourceName);
                    if (stream == null) continue;

                    var schema = XmlSchema.Read(stream, null);
                    if (schema != null)
                        schemas.Add(schema);
                }

                if (schemas.Count > 0)
                {
                    schemas.Compile();
                    _cachedSchemaSet = schemas;
                }

                return _cachedSchemaSet;
            }
        }

        private static string StripXmlDeclaration(string xml)
        {
            if (xml.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
            {
                var endIndex = xml.IndexOf("?>", StringComparison.Ordinal);
                if (endIndex >= 0)
                    return xml.Substring(endIndex + 2).TrimStart();
            }
            return xml;
        }

        // ── Backup model ──────────────────────────────────────────────────

        private sealed class FormBackup
        {
            [JsonPropertyName("entity")]
            public string Entity { get; set; }

            [JsonPropertyName("formId")]
            public string FormId { get; set; }

            [JsonPropertyName("formName")]
            public string FormName { get; set; }

            [JsonPropertyName("formType")]
            public int? FormType { get; set; }

            [JsonPropertyName("description")]
            public string Description { get; set; }

            [JsonPropertyName("formActivationState")]
            public int? FormActivationState { get; set; }

            [JsonPropertyName("isDesktopEnabled")]
            public bool? IsDesktopEnabled { get; set; }

            [JsonPropertyName("isTabletEnabled")]
            public bool? IsTabletEnabled { get; set; }

            [JsonPropertyName("formJson")]
            public string FormJson { get; set; }

            [JsonPropertyName("timestamp")]
            public string Timestamp { get; set; }

            [JsonPropertyName("timestampUtc")]
            public string TimestampUtc { get; set; }

            [JsonPropertyName("formxml")]
            public string FormXml { get; set; }
        }
    }
}
