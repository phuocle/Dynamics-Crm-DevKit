using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Form
{
    internal sealed class FormXmlOperationsRunner
    {
        private readonly IOrganizationService _orgService;
        private readonly EntityMetadata[] _entityCatalog;

        public List<string> Hints { get; } = new();
        public List<string> Warnings { get; } = new();

        public FormXmlOperationsRunner(IOrganizationService orgService) : this(orgService, null)
        {
        }

        public FormXmlOperationsRunner(IOrganizationService orgService, EntityMetadata[] entityCatalog)
        {
            _orgService = orgService;
            _entityCatalog = entityCatalog;
        }

        /// <summary>
        /// Applies a list of JSON operations to the given FormXML string.
        /// Returns modified FormXML + per-operation summaries + classId map.
        /// Throws <see cref="FormXmlOperationsException"/> for field validation errors.
        /// Throws <see cref="InvalidOperationException"/> for unknown actions.
        /// </summary>
        public (string ModifiedFormXml, List<string> OperationSummaries, Dictionary<string, string> ClassIdMap)
            Run(string currentFormXml, string entityName, List<JsonElement> ops)
        {
            Hints.Clear();
            Warnings.Clear();

            // 0. Fail fast on deprecated model-driven form footer operations before any metadata read or mutation.
            foreach (var op in ops)
            {
                var preAction = FormXmlHelpers.GetStringProp(op, "action")?.ToLowerInvariant();
                var preManageAction = NormalizeManageAction(FormXmlHelpers.GetStringProp(op, "manage_action"));
                RejectDeprecatedFooterOperation(op, preAction, preManageAction);
            }

            // Parse FormXML early when valid so BPF/related-entity manage_fields(update) controls can be recognized.
            XDocument formDoc = null;
            Exception parseError = null;
            try
            {
                formDoc = XDocument.Parse(currentFormXml);
            }
            catch (Exception ex)
            {
                parseError = ex;
            }

            // 1. Collect field names referenced by ops + load metadata + validate
            var referencedFields = FormFieldMetadata.CollectFieldNames(ops, formDoc, out var relatedUpdateRelationships);

            var attrMap = new Dictionary<string, AttributeMetadata>(StringComparer.OrdinalIgnoreCase);
            if (referencedFields.Count > 0)
            {
                var fieldMeta = new FormFieldMetadata(_orgService);
                try
                {
                    attrMap = fieldMeta.LoadEntityAttributeMap(entityName);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        $"Failed to retrieve metadata for entity '{entityName}': {ex.Message}", ex);
                }

                if (relatedUpdateRelationships.Count > 0 && referencedFields.Any(f => !attrMap.ContainsKey(f)))
                {
                    var relResolver = new FormCustomControlParameters(_orgService, entityName);
                    var loadedRelatedEntities = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { entityName };
                    foreach (var relName in relatedUpdateRelationships)
                    {
                        var relatedEntity = relResolver.ResolveRelationshipEntity(relName);
                        if (!loadedRelatedEntities.Add(relatedEntity))
                            continue;
                        foreach (var kv in fieldMeta.LoadEntityAttributeMap(relatedEntity))
                            attrMap.TryAdd(kv.Key, kv.Value);
                    }
                }

                var fieldNameMap = FormFieldMetadata.ResolveFieldReferences(entityName, referencedFields, attrMap);
                ops = FormFieldMetadata.NormalizeFieldReferences(ops, fieldNameMap);
                referencedFields = FormFieldMetadata.CollectFieldNames(ops, formDoc, out _);
                FormFieldMetadata.ValidateFieldsExist(entityName, referencedFields, attrMap);
            }

            // 2. Ensure FormXML parsed cleanly
            if (parseError != null)
                throw new InvalidOperationException($"Failed to parse current FormXML: {parseError.Message}", parseError);

            // 3. Init operation helpers
            var builder  = new FormXmlBuilder(_orgService);
            var tabSec   = new FormTabSectionOperations(_orgService, builder);
            var fieldEvt = new FormFieldEventOperations(_orgService, builder);
            var subgridOps = new FormSubgridOperations(_orgService);
            FormWebResourceOperations webResources = null;
            FormCustomControlOperations customControls = null;
            FormNavigation navigation = null;
            FormSpecializedControlOperations specialized = null;
            var classIdMap  = new Dictionary<string, string>();
            var opSummaries = new List<string>();

            // 4. Dispatch loop
            foreach (var op in ops)
            {
                if (!op.TryGetProperty("action", out var actionProp))
                    throw new InvalidOperationException(
                        "Each operation must have an 'action' field.\n" +
                        "Important: operation.action is the operation family, not the verb. Use 'manage_action' for add/update/remove/move.\n" +
                        "Example: {\"action\":\"manage_subgrid\",\"manage_action\":\"add\",...}\n" +
                        "Valid actions: manage_tab, manage_section, manage_fields, manage_subgrid, manage_library, manage_event, manage_navigation, manage_custom_control, manage_webresource, manage_quick_view, manage_form_component, manage_timeline, manage_iframe, manage_lookup, manage_form_properties, manage_spacer, manage_timer, manage_kb_search.\n" +
                        "Call read_instruction(name='docs://instructions_for_formxml', section='operation_contract') for the operation format and examples.");

                var action       = actionProp.GetString()?.ToLowerInvariant();
                var manageAction = NormalizeManageAction(FormXmlHelpers.GetStringProp(op, "manage_action"));
                RejectDeprecatedFooterOperation(op, action, manageAction);
                var removesControls = (action is "manage_tab" or "manage_section" or "manage_fields" or "manage_subgrid" or "manage_webresource" or "manage_form_component") &&
                    (manageAction is "remove" or "remove_header") &&
                    formDoc.Root.Element("controlDescriptions") != null;
                var previousIds = removesControls ? FormCustomControlOperations.InstanceIds(formDoc).ToHashSet() : null;

                switch (action)
                {
                    case "manage_tab":
                        FormTabSectionOperations.ValidateTabProperties(op, manageAction);
                        opSummaries.Add(manageAction switch
                        {
                            "add"    => tabSec.ExecuteAddTab(formDoc, op, attrMap, classIdMap),
                            "update" => tabSec.ExecuteUpdateTab(formDoc, op),
                            "move"   => FormTabSectionOperations.ExecuteMoveTab(formDoc, op),
                            "remove" => FormTabSectionOperations.ExecuteRemoveTab(formDoc, op),
                            _ => throw new InvalidOperationException(
                                $"Unknown manage_action '{manageAction}' for manage_tab. Valid: add, rename, update, move, remove, delete")
                        });
                        break;
                    case "manage_section":
                        opSummaries.Add(manageAction switch
                        {
                            "add"    => tabSec.ExecuteAddSection(formDoc, op, attrMap, classIdMap),
                            "update" => tabSec.ExecuteUpdateSection(formDoc, op),
                            "move"   => FormTabSectionOperations.ExecuteMoveSection(formDoc, op),
                            "remove" => FormTabSectionOperations.ExecuteRemoveSection(formDoc, op),
                            _ => throw new InvalidOperationException(
                                $"Unknown manage_action '{manageAction}' for manage_section. Valid: add, rename, update, move, remove, delete")
                        });
                        break;
                    case "manage_fields":
                        opSummaries.Add(manageAction switch
                        {
                            "add"           => fieldEvt.ExecuteAddFields(formDoc, op, attrMap, classIdMap),
                            "update"        => fieldEvt.ExecuteUpdateFields(formDoc, op, attrMap, classIdMap),
                            "move"          => FormFieldEventOperations.ExecuteMoveFields(formDoc, op, attrMap, classIdMap),
                            "remove"        => FormFieldEventOperations.ExecuteRemoveFields(formDoc, op),
                            "add_header"    => fieldEvt.ExecuteAddHeaderFields(formDoc, op, attrMap, classIdMap),
                            "update_header" => fieldEvt.ExecuteUpdateHeaderFields(formDoc, op, attrMap, classIdMap),
                            "remove_header" => FormFieldEventOperations.ExecuteRemoveHeaderFields(formDoc, op),
                            _ => throw new InvalidOperationException(
                                $"Unknown manage_action '{manageAction}' for manage_fields. Valid: add, update, move, remove, delete, add_header, update_header, remove_header, delete_header")
                        });
                        break;
                    case "manage_subgrid":
                        opSummaries.Add(manageAction switch
                        {
                            "add"    => subgridOps.ExecuteAddSubgrid(formDoc, op),
                            "update" => FormSubgridOperations.ExecuteUpdateSubgrid(formDoc, op),
                            "move"   => FormSubgridOperations.ExecuteMoveSubgrid(formDoc, op),
                            "remove" => FormSubgridOperations.ExecuteRemoveSubgrid(formDoc, op),
                            "bind_control" or "update_control" or "unbind_control" =>
                                (customControls ??= new FormCustomControlOperations(_orgService, entityName)).ApplySubgridGridControl(formDoc, op, manageAction),
                            _ => throw new InvalidOperationException(
                                $"Unknown manage_action '{manageAction}' for manage_subgrid. Valid: add, update, move, remove, bind_control, update_control, unbind_control")
                        });
                        break;
                    case "manage_webresource":
                        webResources ??= new FormWebResourceOperations(_orgService);
                        opSummaries.Add(webResources.Apply(formDoc, op, manageAction));
                        break;
                    case "manage_library":
                        opSummaries.Add(manageAction switch
                        {
                            "add"    => FormFieldEventOperations.ExecuteAddLibrary(formDoc, op),
                            "remove" => FormFieldEventOperations.ExecuteRemoveLibrary(formDoc, op),
                            _ => throw new InvalidOperationException(
                                $"Unknown manage_action '{manageAction}' for manage_library. Valid: add, remove")
                        });
                        break;
                    case "manage_event":
                        var eventAction = string.IsNullOrEmpty(manageAction)
                            ? NormalizeManageAction(FormXmlHelpers.GetStringProp(op, "event_action"))
                            : manageAction;
                        opSummaries.Add(eventAction switch
                        {
                            "add"                                        => FormFieldEventOperations.ExecuteAddEvent(formDoc, op),
                            "update" or "update_event" or "update_handler" => FormFieldEventOperations.ExecuteUpdateEvent(formDoc, op),
                            "remove"                                     => FormFieldEventOperations.ExecuteRemoveEvent(formDoc, op),
                            _ => throw new InvalidOperationException(
                                $"Unknown manage_action '{eventAction}' for manage_event. Valid: add, update, remove")
                        });
                        break;
                    case "update_event":
                    case "update_handler":
                        opSummaries.Add(FormFieldEventOperations.ExecuteUpdateEvent(formDoc, op));
                        break;
                    case "manage_navigation":
                        navigation ??= new FormNavigation(_orgService, entityName, _entityCatalog);
                        opSummaries.Add(navigation.Apply(formDoc, op, manageAction));
                        break;
                    case "manage_custom_control":
                        customControls ??= new FormCustomControlOperations(_orgService, entityName);
                        opSummaries.Add(customControls.Apply(formDoc, op, manageAction));
                        break;
                    case "manage_quick_view":
                        specialized ??= new FormSpecializedControlOperations(_orgService, entityName);
                        opSummaries.Add(specialized.ApplyQuickView(formDoc, op, manageAction));
                        break;
                    case "manage_form_component":
                        specialized ??= new FormSpecializedControlOperations(_orgService, entityName);
                        opSummaries.Add(specialized.ApplyFormComponent(formDoc, op, manageAction));
                        break;
                    case "manage_timeline":
                        specialized ??= new FormSpecializedControlOperations(_orgService, entityName);
                        opSummaries.Add(specialized.ApplyTimeline(formDoc, op, manageAction));
                        break;
                    case "manage_iframe":
                        specialized ??= new FormSpecializedControlOperations(_orgService, entityName);
                        opSummaries.Add(specialized.ApplyIFrame(formDoc, op, manageAction));
                        break;
                    case "manage_lookup":
                        specialized ??= new FormSpecializedControlOperations(_orgService, entityName);
                        opSummaries.Add(specialized.ApplyLookup(formDoc, op, manageAction));
                        break;
                    case "manage_form_properties":
                        specialized ??= new FormSpecializedControlOperations(_orgService, entityName);
                        opSummaries.Add(specialized.ApplyFormProperties(formDoc, op, manageAction));
                        break;
                    case "manage_spacer":
                        specialized ??= new FormSpecializedControlOperations(_orgService, entityName);
                        opSummaries.Add(specialized.ApplySpacer(formDoc, op, manageAction));
                        break;
                    case "manage_timer":
                        specialized ??= new FormSpecializedControlOperations(_orgService, entityName);
                        opSummaries.Add(specialized.ApplyTimer(formDoc, op, manageAction));
                        break;
                    case "manage_kb_search":
                        specialized ??= new FormSpecializedControlOperations(_orgService, entityName);
                        opSummaries.Add(specialized.ApplyKbSearch(formDoc, op, manageAction));
                        break;
                    default:
                        throw new InvalidOperationException(
                            $"Unknown action '{action}'.\n" +
                            $"operation.action must be the operation family, not the verb. Use manage_action='{action}' only if the operation action is one of the valid families.\n" +
                            $"Example: {{\"action\":\"manage_subgrid\",\"manage_action\":\"{action}\",...}}\n" +
                            $"Valid action families: manage_tab | manage_section | manage_fields | manage_subgrid | manage_library | manage_event | manage_navigation | manage_custom_control | manage_webresource | manage_quick_view | manage_form_component | manage_timeline | manage_iframe | manage_lookup | manage_form_properties | manage_spacer | manage_timer | manage_kb_search.\n" +
                            $"Call read_instruction(name='docs://instructions_for_formxml', section='operation_contract') for the operation format and examples.");
                }
                if (previousIds != null)
                    FormCustomControlOperations.RemoveDeletedBindings(formDoc, previousIds);
            }

            if (specialized != null)
            {
                if (specialized.OperationHints.Count > 0) Hints.AddRange(specialized.OperationHints);
                if (specialized.OperationWarnings.Count > 0) Warnings.AddRange(specialized.OperationWarnings);
            }

            var modifiedFormXml = formDoc.ToString(SaveOptions.None);
            return (modifiedFormXml, opSummaries, classIdMap);
        }

        private static void RejectDeprecatedFooterOperation(JsonElement op, string action, string manageAction)
        {
            var isFooterAction = !string.IsNullOrEmpty(action) && action.Contains("footer", StringComparison.OrdinalIgnoreCase);
            var isFooterManageAction = !string.IsNullOrEmpty(manageAction) && manageAction.Contains("footer", StringComparison.OrdinalIgnoreCase);
            var tab = FormXmlHelpers.GetStringProp(op, "tab")?.Trim();
            var target = FormXmlHelpers.GetStringProp(op, "target")?.Trim();
            var isFooterTarget = string.Equals(tab, "footer", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(target, "footer", StringComparison.OrdinalIgnoreCase);
            var hasFooterProperty = op.ValueKind == JsonValueKind.Object &&
                op.EnumerateObject().Any(prop => prop.Name.Contains("footer", StringComparison.OrdinalIgnoreCase));

            if (isFooterAction || isFooterManageAction || isFooterTarget || hasFooterProperty)
                throw new InvalidOperationException(
                    "Model-driven form footers are deprecated (since October 2021) and cannot be created or edited. " +
                    "Existing legacy <footer> XML is preserved unchanged when modifying other parts of FormXML. " +
                    "(Dialog type 8 button footers are managed via manage_ui(resource='dialog').)");
        }

        private static string NormalizeManageAction(string manageAction)
        {
            var normalized = manageAction?.Trim().ToLowerInvariant() ?? "";
            return normalized switch
            {
                "rename" => "update",
                "delete" => "remove",
                "delete_header" => "remove_header",
                _ => normalized
            };
        }
    }
}
