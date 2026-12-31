#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow
{
    internal sealed record BusinessRuleFormInfo(Guid FormId, string Name, HashSet<string> FieldsOnForm);
    internal sealed record ExistingEntityBusinessRule(Guid WorkflowId, string Name, string Xaml);

    internal interface IBusinessRuleMetadataProvider
    {
        EntityMetadata? GetEntityMetadata(string logicalName);
        BusinessRuleFormInfo? ResolveForm(string entityLogicalName, string formInput, out string? error);
        string? ResolveLookupRecordName(string targetEntityLogicalName, Guid recordId, out string? error);
        List<ExistingEntityBusinessRule> GetActiveEntityScopeBusinessRules(string entityLogicalName, int? objectTypeCode, Guid? excludeWorkflowId);
    }

    internal sealed class DataverseBusinessRuleMetadataProvider(IOrganizationService orgService) : IBusinessRuleMetadataProvider
    {
        private readonly Dictionary<string, EntityMetadata?> _entities = new(StringComparer.OrdinalIgnoreCase);

        public EntityMetadata? GetEntityMetadata(string logicalName)
        {
            if (string.IsNullOrWhiteSpace(logicalName)) return null;
            if (_entities.TryGetValue(logicalName, out var cached)) return cached;
            try
            {
                var resp = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = logicalName,
                    EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                    RetrieveAsIfPublished = true
                });
                _entities[logicalName] = resp.EntityMetadata;
                return resp.EntityMetadata;
            }
            catch
            {
                _entities[logicalName] = null;
                return null;
            }
        }

        public BusinessRuleFormInfo? ResolveForm(string entityLogicalName, string formInput, out string? error)
        {
            error = null;
            var trimmed = formInput.Trim();
            var query = new QueryExpression("systemform")
            {
                ColumnSet = new ColumnSet("formid", "name", "type", "formxml", "objecttypecode"),
                Criteria = new FilterExpression(LogicalOperator.And)
            };
            query.Criteria.AddCondition("objecttypecode", ConditionOperator.Equal, entityLogicalName);
            query.Criteria.AddCondition("type", ConditionOperator.Equal, 2); // Main form

            if (Guid.TryParse(trimmed, out var formGuid) && formGuid != Guid.Empty)
            {
                query.Criteria.AddCondition("formid", ConditionOperator.Equal, formGuid);
                query.TopCount = 1;
                var byId = orgService.RetrieveMultiple(query).Entities;
                if (byId.Count == 0)
                {
                    error = $"Main form '{formGuid:D}' was not found on table '{entityLogicalName}'.";
                    return null;
                }
                return ToFormInfo(byId[0]);
            }

            var forms = orgService.RetrieveMultiple(query).Entities;
            var exact = forms.Where(f => string.Equals(f.GetAttributeValue<string>("name"), trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count == 1)
                return ToFormInfo(exact[0]);

            var matches = exact.Count > 1
                ? exact
                : forms.Where(f => (f.GetAttributeValue<string>("name") ?? "").Contains(trimmed, StringComparison.OrdinalIgnoreCase)).ToList();

            if (matches.Count == 1)
                return ToFormInfo(matches[0]);

            if (matches.Count > 1)
            {
                var names = string.Join(", ", matches.Select(f => $"'{f.GetAttributeValue<string>("name")}' ({f.Id:D})"));
                error = $"Form '{trimmed}' is ambiguous on table '{entityLogicalName}'. Candidates: {names}. Pass the exact form GUID.";
                return null;
            }

            var available = string.Join(", ", forms.Take(10).Select(f => $"'{f.GetAttributeValue<string>("name")}' ({f.Id:D})"));
            error = $"Main form '{trimmed}' was not found on table '{entityLogicalName}'." +
                    (string.IsNullOrEmpty(available) ? "" : $" Available Main forms: {available}.");
            return null;
        }

        public string? ResolveLookupRecordName(string targetEntityLogicalName, Guid recordId, out string? error)
        {
            error = null;
            var meta = GetEntityMetadata(targetEntityLogicalName);
            var primaryName = meta?.PrimaryNameAttribute;
            if (string.IsNullOrWhiteSpace(primaryName))
                return "";
            try
            {
                var row = orgService.Retrieve(targetEntityLogicalName, recordId, new ColumnSet(primaryName));
                return row.GetAttributeValue<string>(primaryName) ?? "";
            }
            catch (Exception ex)
            {
                error = $"Could not retrieve lookup target '{targetEntityLogicalName}' ({recordId:D}): {ex.Message}";
                return null;
            }
        }

        public List<ExistingEntityBusinessRule> GetActiveEntityScopeBusinessRules(string entityLogicalName, int? objectTypeCode, Guid? excludeWorkflowId)
        {
            var results = new List<ExistingEntityBusinessRule>();
            if (!objectTypeCode.HasValue) return results;
            try
            {
                var query = new QueryExpression("workflow")
                {
                    ColumnSet = new ColumnSet("workflowid", "name", "xaml"),
                    TopCount = 200,
                    Criteria = new FilterExpression(LogicalOperator.And)
                };
                query.Criteria.AddCondition("category", ConditionOperator.Equal, 2);
                query.Criteria.AddCondition("type", ConditionOperator.Equal, 1);
                query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 1);
                query.Criteria.AddCondition("processtriggerscope", ConditionOperator.Equal, 2);
                query.Criteria.AddCondition("primaryentity", ConditionOperator.Equal, objectTypeCode.Value);
                if (excludeWorkflowId.HasValue && excludeWorkflowId.Value != Guid.Empty)
                    query.Criteria.AddCondition("workflowid", ConditionOperator.NotEqual, excludeWorkflowId.Value);

                foreach (var e in orgService.RetrieveMultiple(query).Entities)
                {
                    var xaml = e.GetAttributeValue<string>("xaml");
                    if (!string.IsNullOrWhiteSpace(xaml))
                        results.Add(new ExistingEntityBusinessRule(e.Id, e.GetAttributeValue<string>("name") ?? e.Id.ToString("D"), xaml));
                }
            }
            catch
            {
                // Best-effort advisory check; never block validation on read error.
            }
            return results;
        }

        private static BusinessRuleFormInfo ToFormInfo(Entity form)
        {
            var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var formXml = form.GetAttributeValue<string>("formxml");
            if (!string.IsNullOrWhiteSpace(formXml))
            {
                try
                {
                    var doc = XDocument.Parse(formXml);
                    foreach (var ctrl in doc.Descendants("control"))
                    {
                        var df = (string?)ctrl.Attribute("datafieldname");
                        if (!string.IsNullOrWhiteSpace(df)) fields.Add(df.Trim());
                    }
                }
                catch { }
            }
            return new BusinessRuleFormInfo(form.Id, form.GetAttributeValue<string>("name") ?? form.Id.ToString("D"), fields);
        }
    }

    internal sealed class BusinessRuleValidationResult
    {
        public ResolvedBusinessRule? Rule { get; init; }
        public List<BusinessRuleValidationIssue> Errors { get; init; } = [];
        public List<BusinessRuleValidationIssue> Warnings { get; init; } = [];
        public bool IsValid => Errors.Count == 0 && Rule != null;
    }

    internal static class BusinessRuleValidator
    {
        internal const int MaxNameLength = 100;

        internal static BusinessRuleValidationResult Validate(
            BusinessRuleDefinition definition,
            string entityLogicalName,
            IBusinessRuleMetadataProvider metadata,
            string? nameOverride = null,
            Guid? excludeWorkflowId = null,
            List<BusinessRuleValidationIssue>? parseErrors = null)
        {
            var errors = new List<BusinessRuleValidationIssue>();
            if (parseErrors != null) errors.AddRange(parseErrors);
            var warnings = new List<BusinessRuleValidationIssue>();

            var entityMeta = metadata.GetEntityMetadata(entityLogicalName);
            if (entityMeta == null)
            {
                errors.Add(new BusinessRuleValidationIssue(
                    "ENTITY_NOT_FOUND",
                    "$",
                    $"Table '{entityLogicalName}' metadata could not be loaded."));
                return new BusinessRuleValidationResult { Errors = errors, Warnings = warnings };
            }

            var attributes = (entityMeta.Attributes ?? [])
                .Where(a => !string.IsNullOrWhiteSpace(a.LogicalName))
                .ToDictionary(a => a.LogicalName, a => a, StringComparer.OrdinalIgnoreCase);

            // 1. Name
            var effectiveName = !string.IsNullOrWhiteSpace(nameOverride)
                ? nameOverride.Trim()
                : definition.Name?.Trim();
            if (string.IsNullOrWhiteSpace(effectiveName))
                errors.Add(new BusinessRuleValidationIssue("MISSING_NAME", "$.name", "Business rule name is required (top-level name or definition.name)."));
            else if (effectiveName.Length > MaxNameLength)
                errors.Add(new BusinessRuleValidationIssue(
                    "NAME_TOO_LONG",
                    "$.name",
                    $"Business rule name length is {effectiveName.Length}, exceeding Dataverse maximum of {MaxNameLength} characters."));

            // 2. Scope & Form
            var scopeRaw = string.IsNullOrWhiteSpace(definition.Scope) ? "entity" : definition.Scope.Trim().ToLowerInvariant();
            BusinessRuleScopeKind scope;
            switch (scopeRaw)
            {
                case "entity":
                case "table":
                    scope = BusinessRuleScopeKind.Entity;
                    break;
                case "all_forms":
                case "allforms":
                case "all forms":
                    scope = BusinessRuleScopeKind.AllForms;
                    break;
                case "form":
                case "one_form":
                case "specific_form":
                    scope = BusinessRuleScopeKind.Form;
                    break;
                default:
                    scope = BusinessRuleScopeKind.Entity;
                    errors.Add(new BusinessRuleValidationIssue(
                        "INVALID_SCOPE",
                        "$.scope",
                        $"Invalid scope '{definition.Scope}'. Allowed values: 'entity', 'all_forms', 'form'."));
                    break;
            }

            BusinessRuleFormInfo? resolvedForm = null;
            if (scope == BusinessRuleScopeKind.Form)
            {
                if (string.IsNullOrWhiteSpace(definition.Form))
                {
                    errors.Add(new BusinessRuleValidationIssue("MISSING_FORM", "$.form", "form (Main form name or GUID) is required when scope is 'form'."));
                }
                else
                {
                    resolvedForm = metadata.ResolveForm(entityLogicalName, definition.Form, out var formErr);
                    if (resolvedForm == null)
                        errors.Add(new BusinessRuleValidationIssue("FORM_NOT_FOUND", "$.form", formErr ?? $"Form '{definition.Form}' not found."));
                }
            }
            else if (!string.IsNullOrWhiteSpace(definition.Form))
            {
                errors.Add(new BusinessRuleValidationIssue("UNEXPECTED_FORM", "$.form", "form can only be specified when scope is 'form'."));
            }

            // 3. Branches
            if (definition.Branches.Count == 0)
            {
                errors.Add(new BusinessRuleValidationIssue("MISSING_BRANCHES", "$.branches", "At least one branch (IF) is required."));
            }

            var resolvedBranches = new List<ResolvedBranch>();
            var readFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var writeFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var referencedFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var clientOnlyActionsUsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < definition.Branches.Count; i++)
            {
                var b = definition.Branches[i];
                var bPath = $"$.branches[{i}]";

                if (b.IsElse)
                {
                    if (i == 0)
                        errors.Add(new BusinessRuleValidationIssue("INVALID_ELSE_POSITION", $"{bPath}.is_else", "The first branch cannot be ELSE; start with an IF branch."));
                    if (i < definition.Branches.Count - 1)
                        errors.Add(new BusinessRuleValidationIssue("INVALID_ELSE_POSITION", $"{bPath}.is_else", "ELSE branch must be the last branch."));
                    if (b.Conditions.Count > 0)
                        errors.Add(new BusinessRuleValidationIssue("ELSE_WITH_CONDITIONS", $"{bPath}.conditions", "ELSE branch cannot have conditions."));
                }
                else if (b.Conditions.Count == 0)
                {
                    errors.Add(new BusinessRuleValidationIssue(
                        "MISSING_CONDITIONS",
                        $"{bPath}.conditions",
                        "Non-ELSE branch must have at least one condition (or set is_else=true on the final branch)."));
                }

                var logicRaw = string.IsNullOrWhiteSpace(b.Logic) ? "and" : b.Logic.Trim().ToLowerInvariant();
                var isOrLogic = false;
                if (logicRaw == "or") isOrLogic = true;
                else if (logicRaw != "and")
                    errors.Add(new BusinessRuleValidationIssue("INVALID_LOGIC", $"{bPath}.logic", $"Invalid logic '{b.Logic}'. Allowed values: 'and', 'or'."));

                var resolvedConditions = new List<ResolvedCondition>();
                for (var cIdx = 0; cIdx < b.Conditions.Count; cIdx++)
                {
                    var rc = ValidateCondition(
                        b.Conditions[cIdx],
                        $"{bPath}.conditions[{cIdx}]",
                        attributes,
                        metadata,
                        readFields,
                        referencedFields,
                        errors);
                    if (rc != null) resolvedConditions.Add(rc);
                }

                if (b.Actions.Count == 0 && !b.HasNestedBranches)
                    errors.Add(new BusinessRuleValidationIssue("MISSING_ACTIONS", $"{bPath}.actions", "Each branch must have at least one action."));

                var resolvedActions = new List<ResolvedAction>();
                for (var aIdx = 0; aIdx < b.Actions.Count; aIdx++)
                {
                    var ra = ValidateAction(
                        b.Actions[aIdx],
                        $"{bPath}.actions[{aIdx}]",
                        inRecommendation: false,
                        attributes,
                        metadata,
                        readFields,
                        writeFields,
                        referencedFields,
                        clientOnlyActionsUsed,
                        errors);
                    if (ra != null) resolvedActions.Add(ra);
                }

                resolvedBranches.Add(new ResolvedBranch
                {
                    Description = string.IsNullOrWhiteSpace(b.Name) ? null : b.Name.Trim(),
                    IsElse = b.IsElse,
                    IsOrLogic = isOrLogic,
                    Conditions = resolvedConditions,
                    Actions = resolvedActions
                });
            }

            // 4. Scope-specific warnings
            if (scope == BusinessRuleScopeKind.Entity && clientOnlyActionsUsed.Count > 0)
            {
                warnings.Add(new BusinessRuleValidationIssue(
                    "CLIENT_ACTION_IN_ENTITY_SCOPE",
                    "$.scope",
                    $"Entity-scoped rule uses client-only action(s): {string.Join(", ", clientOnlyActionsUsed)}. These actions run on forms only, not on server-side Create/Update."));
            }

            if (scope == BusinessRuleScopeKind.Form && resolvedForm != null && resolvedForm.FieldsOnForm.Count > 0)
            {
                var missingOnForm = referencedFields.Where(f => !resolvedForm.FieldsOnForm.Contains(f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                if (missingOnForm.Count > 0)
                {
                    warnings.Add(new BusinessRuleValidationIssue(
                        "FIELD_NOT_ON_FORM",
                        "$.form",
                        $"Referenced column(s) are not placed on form '{resolvedForm.Name}': {string.Join(", ", missingOnForm)}. Dataverse client business rule JS exits early if a referenced field is missing from the form."));
                }
            }

            if (scope == BusinessRuleScopeKind.Entity && errors.Count == 0 && (readFields.Count > 0 || writeFields.Count > 0))
            {
                CheckEntityScopeCyclicalRisk(entityLogicalName, entityMeta.ObjectTypeCode, excludeWorkflowId, readFields, writeFields, metadata, warnings);
            }

            if (errors.Count > 0)
                return new BusinessRuleValidationResult { Errors = errors, Warnings = warnings };

            return new BusinessRuleValidationResult
            {
                Rule = new ResolvedBusinessRule
                {
                    EntityName = entityLogicalName,
                    Name = effectiveName!,
                    Description = string.IsNullOrWhiteSpace(definition.Description) ? null : definition.Description.Trim(),
                    Scope = scope,
                    FormId = resolvedForm?.FormId,
                    FormName = resolvedForm?.Name,
                    Branches = resolvedBranches
                },
                Errors = errors,
                Warnings = warnings
            };
        }

        private static ResolvedCondition? ValidateCondition(
            BusinessRuleConditionDefinition cond,
            string path,
            Dictionary<string, AttributeMetadata> attributes,
            IBusinessRuleMetadataProvider metadata,
            HashSet<string> readFields,
            HashSet<string> referencedFields,
            List<BusinessRuleValidationIssue> errors)
        {
            if (cond.BpfStageProperties.Count > 0)
            {
                var props = FormatProperties(cond.BpfStageProperties);
                errors.Add(new BusinessRuleValidationIssue(
                    "unsupported_bpf_stage_condition",
                    path,
                    $"Business Rules cannot evaluate Business Process Flow (BPF) stage condition ({props}) in any scope ('entity', 'all_forms', 'form'). Write is blocked without dropping the condition or publishing a partial rule.",
                    "Use the BPF Designer to configure stage-specific steps or conditional branches, or implement custom logic with a JavaScript form script / Plug-in."));
                return null;
            }

            if (cond.RelatedEntityProperties.Count > 0)
            {
                var props = FormatProperties(cond.RelatedEntityProperties);
                errors.Add(new BusinessRuleValidationIssue(
                    "unsupported_related_entity_condition",
                    path,
                    $"Business Rules cannot evaluate related-entity / cross-table condition ({props}) in any scope ('entity', 'all_forms', 'form') because XAML only accesses primaryEntity. Write is blocked without dropping the condition or publishing a partial rule.",
                    "Use a Formula/Calculated column (Power Fx formula_expression or formula_source_type='calculated' with raw_formula_definition), a JavaScript form script, or a Plug-in/Custom logic."));
                return null;
            }

            if (!TryResolveField(cond.Field, $"{path}.field", attributes, allowImage: true, out var fieldMeta, out var fieldType, errors))
                return null;

            readFields.Add(fieldMeta!.LogicalName);
            referencedFields.Add(fieldMeta.LogicalName);

            if (!TryParseConditionOperator(cond.Operator, out var op))
            {
                errors.Add(new BusinessRuleValidationIssue(
                    "INVALID_OPERATOR",
                    $"{path}.operator",
                    $"Invalid condition operator '{cond.Operator}'. Allowed: equal, not_equal, greater_than, greater_or_equal, less_than, less_or_equal, contains, does_not_contain, begins_with, does_not_begin_with, ends_with, does_not_end_with, null, not_null."));
                return null;
            }

            // Image only supports Null / NotNull (verified DKBR-B09)
            if (fieldType == BusinessRuleValueType.Image && op is not (BusinessRuleConditionOperator.Null or BusinessRuleConditionOperator.NotNull))
            {
                errors.Add(new BusinessRuleValidationIssue(
                    "UNSUPPORTED_OPERATOR_FOR_TYPE",
                    $"{path}.operator",
                    $"Image column '{fieldMeta.LogicalName}' only supports 'null' (does_not_contain_data) and 'not_null' (contains_data) operators."));
                return null;
            }

            // Operator compatibility with field type
            if (!IsOperatorCompatible(fieldType, op))
            {
                errors.Add(new BusinessRuleValidationIssue(
                    "UNSUPPORTED_OPERATOR_FOR_TYPE",
                    $"{path}.operator",
                    $"Operator '{cond.Operator}' is not supported for column '{fieldMeta.LogicalName}' of type '{fieldType}'."));
                return null;
            }

            var rhsCount = (cond.HasValue ? 1 : 0) + (!string.IsNullOrWhiteSpace(cond.CompareField) ? 1 : 0) +
                           (cond.Lookup != null ? 1 : 0) + (cond.Formula != null ? 1 : 0);

            if (op is BusinessRuleConditionOperator.Null or BusinessRuleConditionOperator.NotNull)
            {
                if (rhsCount > 0)
                    errors.Add(new BusinessRuleValidationIssue("UNEXPECTED_OPERAND", path, $"Unary operator '{cond.Operator}' must not specify value, compare_field, lookup, or formula."));
                return new ResolvedCondition { Field = fieldMeta.LogicalName, FieldType = fieldType, Operator = op };
            }

            if (rhsCount == 0)
            {
                errors.Add(new BusinessRuleValidationIssue("MISSING_OPERAND", path, $"Binary operator '{cond.Operator}' requires exactly one of: value, compare_field, lookup, or formula."));
                return null;
            }
            if (rhsCount > 1)
            {
                errors.Add(new BusinessRuleValidationIssue("AMBIGUOUS_OPERAND", path, "Specify only one of: value, compare_field, lookup, or formula."));
                return null;
            }

            if (!string.IsNullOrWhiteSpace(cond.CompareField))
            {
                if (!TryResolveField(cond.CompareField, $"{path}.compare_field", attributes, allowImage: false, out var cmpMeta, out var cmpType, errors))
                    return null;
                if (!AreTypesComparable(fieldType, cmpType))
                {
                    errors.Add(new BusinessRuleValidationIssue(
                        "INCOMPATIBLE_FIELD_TYPES",
                        $"{path}.compare_field",
                        $"Cannot compare '{fieldMeta.LogicalName}' ({fieldType}) with '{cmpMeta!.LogicalName}' ({cmpType})."));
                    return null;
                }
                readFields.Add(cmpMeta!.LogicalName);
                referencedFields.Add(cmpMeta.LogicalName);
                return new ResolvedCondition { Field = fieldMeta.LogicalName, FieldType = fieldType, Operator = op, CompareField = cmpMeta.LogicalName };
            }

            if (cond.Formula != null)
            {
                var rf = ValidateFormula(cond.Formula, $"{path}.formula", fieldType, attributes, readFields, referencedFields, errors);
                if (rf == null) return null;
                return new ResolvedCondition { Field = fieldMeta.LogicalName, FieldType = fieldType, Operator = op, Formula = rf };
            }

            if (cond.Lookup != null)
            {
                var rv = ValidateLookup(cond.Lookup, $"{path}.lookup", fieldMeta, fieldType, metadata, errors);
                if (rv == null) return null;
                return new ResolvedCondition { Field = fieldMeta.LogicalName, FieldType = fieldType, Operator = op, LiteralValue = rv };
            }

            var literal = ValidateScalarLiteral(cond.Value, $"{path}.value", fieldMeta, fieldType, errors);
            if (literal == null) return null;
            return new ResolvedCondition { Field = fieldMeta.LogicalName, FieldType = fieldType, Operator = op, LiteralValue = literal };
        }

        private static ResolvedAction? ValidateAction(
            BusinessRuleActionDefinition act,
            string path,
            bool inRecommendation,
            Dictionary<string, AttributeMetadata> attributes,
            IBusinessRuleMetadataProvider metadata,
            HashSet<string> readFields,
            HashSet<string> writeFields,
            HashSet<string> referencedFields,
            HashSet<string> clientOnlyActionsUsed,
            List<BusinessRuleValidationIssue> errors)
        {
            if (act.IsNestedBranch)
                return null;

            if (act.BpfStageProperties.Count > 0)
            {
                var props = FormatProperties(act.BpfStageProperties);
                errors.Add(new BusinessRuleValidationIssue(
                    "unsupported_bpf_stage_condition",
                    path,
                    $"Business Rules cannot reference Business Process Flow (BPF) stage property ({props}) in any scope ('entity', 'all_forms', 'form'). Write is blocked without dropping the step or publishing a partial rule.",
                    "Use the BPF Designer to configure stage-specific steps or conditional branches, or implement custom logic with a JavaScript form script / Plug-in."));
                return null;
            }

            if (act.RelatedEntityProperties.Count > 0)
            {
                var props = FormatProperties(act.RelatedEntityProperties);
                errors.Add(new BusinessRuleValidationIssue(
                    "unsupported_related_entity_condition",
                    path,
                    $"Business Rules cannot target related-entity / cross-table columns ({props}) in any scope ('entity', 'all_forms', 'form') because XAML only accesses primaryEntity. Write is blocked without dropping the step or publishing a partial rule.",
                    "Use a Formula/Calculated column (Power Fx formula_expression or formula_source_type='calculated' with raw_formula_definition), a JavaScript form script, or a Plug-in/Custom logic."));
                return null;
            }

            if (!TryParseActionKind(act.Type, out var kind))
            {
                errors.Add(new BusinessRuleValidationIssue(
                    "INVALID_ACTION_TYPE",
                    $"{path}.type",
                    $"Invalid action type '{act.Type}'. Allowed: lock, unlock, show, hide, set_required, set_optional, set_value, clear, set_default, show_error, recommendation."));
                return null;
            }

            if (inRecommendation && kind is not (BusinessRuleActionKind.SetValue or BusinessRuleActionKind.Clear))
            {
                errors.Add(new BusinessRuleValidationIssue(
                    "UNSUPPORTED_RECOMMENDATION_ACTION",
                    $"{path}.type",
                    "Recommendation Apply actions only support 'set_value' or 'clear'."));
                return null;
            }

            if (!TryResolveField(act.Field, $"{path}.field", attributes, allowImage: false, out var fieldMeta, out var fieldType, errors))
                return null;

            referencedFields.Add(fieldMeta!.LogicalName);

            if (kind is BusinessRuleActionKind.Lock or BusinessRuleActionKind.Unlock
                or BusinessRuleActionKind.Show or BusinessRuleActionKind.Hide
                or BusinessRuleActionKind.Recommendation)
            {
                clientOnlyActionsUsed.Add(act.Type!.Trim().ToLowerInvariant());
            }

            var label = string.IsNullOrWhiteSpace(act.Label) ? null : act.Label.Trim();
            var langCode = act.LanguageCode ?? 1033;

            switch (kind)
            {
                case BusinessRuleActionKind.Lock:
                case BusinessRuleActionKind.Unlock:
                case BusinessRuleActionKind.Show:
                case BusinessRuleActionKind.Hide:
                case BusinessRuleActionKind.SetRequired:
                case BusinessRuleActionKind.SetOptional:
                    return new ResolvedAction { Kind = kind, Field = fieldMeta.LogicalName, FieldType = fieldType, Label = label };

                case BusinessRuleActionKind.ShowError:
                    if (string.IsNullOrWhiteSpace(act.Message))
                    {
                        errors.Add(new BusinessRuleValidationIssue("MISSING_MESSAGE", $"{path}.message", "show_error requires a non-empty 'message'."));
                        return null;
                    }
                    return new ResolvedAction
                    {
                        Kind = kind,
                        Field = fieldMeta.LogicalName,
                        FieldType = fieldType,
                        Label = label,
                        Message = act.Message.Trim(),
                        LanguageCode = langCode
                    };

                case BusinessRuleActionKind.Recommendation:
                    if (string.IsNullOrWhiteSpace(act.Title))
                    {
                        errors.Add(new BusinessRuleValidationIssue("MISSING_TITLE", $"{path}.title", "recommendation requires a non-empty 'title'."));
                        return null;
                    }
                    if (act.Actions.Count == 0)
                    {
                        errors.Add(new BusinessRuleValidationIssue("MISSING_RECOMMENDATION_ACTIONS", $"{path}.actions", "recommendation requires at least one Apply action under 'actions'."));
                        return null;
                    }
                    var childResolved = new List<ResolvedAction>();
                    for (var i = 0; i < act.Actions.Count; i++)
                    {
                        var child = ValidateAction(
                            act.Actions[i],
                            $"{path}.actions[{i}]",
                            inRecommendation: true,
                            attributes,
                            metadata,
                            readFields,
                            writeFields,
                            referencedFields,
                            clientOnlyActionsUsed,
                            errors);
                        if (child != null) childResolved.Add(child);
                    }
                    return new ResolvedAction
                    {
                        Kind = kind,
                        Field = fieldMeta.LogicalName,
                        FieldType = fieldType,
                        Label = label,
                        Title = act.Title.Trim(),
                        Details = !string.IsNullOrWhiteSpace(act.Details) ? act.Details.Trim()
                            : !string.IsNullOrWhiteSpace(act.Message) ? act.Message.Trim()
                            : act.Title.Trim(),
                        LanguageCode = langCode,
                        ChildActions = childResolved
                    };

                case BusinessRuleActionKind.Clear:
                    if (!CheckWritableTarget(fieldMeta, path, errors)) return null;
                    writeFields.Add(fieldMeta.LogicalName);
                    return new ResolvedAction { Kind = kind, Field = fieldMeta.LogicalName, FieldType = fieldType, Label = label };

                case BusinessRuleActionKind.SetValue:
                case BusinessRuleActionKind.SetDefault:
                    if (!CheckWritableTarget(fieldMeta, path, errors)) return null;
                    writeFields.Add(fieldMeta.LogicalName);

                    var srcCount = (act.HasValue ? 1 : 0) + (!string.IsNullOrWhiteSpace(act.SourceField) ? 1 : 0) +
                                   (act.Lookup != null ? 1 : 0) + (act.Formula != null ? 1 : 0);
                    if (srcCount == 0)
                    {
                        errors.Add(new BusinessRuleValidationIssue("MISSING_VALUE", path, $"'{act.Type}' requires exactly one of: value, source_field, lookup, or formula."));
                        return null;
                    }
                    if (srcCount > 1)
                    {
                        errors.Add(new BusinessRuleValidationIssue("AMBIGUOUS_VALUE", path, "Specify only one of: value, source_field, lookup, or formula."));
                        return null;
                    }

                    if (!string.IsNullOrWhiteSpace(act.SourceField))
                    {
                        if (!TryResolveField(act.SourceField, $"{path}.source_field", attributes, allowImage: false, out var srcMeta, out var srcType, errors))
                            return null;
                        if (!AreTypesComparable(fieldType, srcType))
                        {
                            errors.Add(new BusinessRuleValidationIssue(
                                "INCOMPATIBLE_FIELD_TYPES",
                                $"{path}.source_field",
                                $"Cannot assign '{srcMeta!.LogicalName}' ({srcType}) to '{fieldMeta.LogicalName}' ({fieldType})."));
                            return null;
                        }
                        readFields.Add(srcMeta!.LogicalName);
                        referencedFields.Add(srcMeta.LogicalName);
                        return new ResolvedAction { Kind = kind, Field = fieldMeta.LogicalName, FieldType = fieldType, Label = label, SourceField = srcMeta.LogicalName };
                    }

                    if (act.Formula != null)
                    {
                        var rf = ValidateFormula(act.Formula, $"{path}.formula", fieldType, attributes, readFields, referencedFields, errors);
                        if (rf == null) return null;
                        return new ResolvedAction { Kind = kind, Field = fieldMeta.LogicalName, FieldType = fieldType, Label = label, Formula = rf };
                    }

                    if (act.Lookup != null)
                    {
                        var rv = ValidateLookup(act.Lookup, $"{path}.lookup", fieldMeta, fieldType, metadata, errors);
                        if (rv == null) return null;
                        return new ResolvedAction { Kind = kind, Field = fieldMeta.LogicalName, FieldType = fieldType, Label = label, LiteralValue = rv };
                    }

                    var lit = ValidateScalarLiteral(act.Value, $"{path}.value", fieldMeta, fieldType, errors);
                    if (lit == null) return null;
                    return new ResolvedAction { Kind = kind, Field = fieldMeta.LogicalName, FieldType = fieldType, Label = label, LiteralValue = lit };

                default:
                    return null;
            }
        }

        private static ResolvedFormula? ValidateFormula(
            BusinessRuleFormulaDefinition f,
            string path,
            BusinessRuleValueType expectedResultType,
            Dictionary<string, AttributeMetadata> attributes,
            HashSet<string> readFields,
            HashSet<string> referencedFields,
            List<BusinessRuleValidationIssue> errors)
        {
            if (!TryResolveField(f.Field, $"{path}.field", attributes, allowImage: false, out var leftMeta, out var leftType, errors))
                return null;

            readFields.Add(leftMeta!.LogicalName);
            referencedFields.Add(leftMeta.LogicalName);

            if (!TryParseFormulaOperator(f.Operator, out var op))
            {
                errors.Add(new BusinessRuleValidationIssue("INVALID_FORMULA_OPERATOR", $"{path}.op", $"Invalid formula operator '{f.Operator}'. Allowed: add, subtract, multiply, divide."));
                return null;
            }

            var isDate = leftType is BusinessRuleValueType.DateOnly or BusinessRuleValueType.DateTime;
            var isNumeric = IsNumericOrMoney(leftType);
            if (!isDate && !isNumeric)
            {
                errors.Add(new BusinessRuleValidationIssue("UNSUPPORTED_FORMULA_TYPE", $"{path}.field", $"Formula left field '{leftMeta.LogicalName}' ({leftType}) must be numeric, money, or date/datetime."));
                return null;
            }

            if (isDate)
            {
                if (op is not (BusinessRuleFormulaOperator.Add or BusinessRuleFormulaOperator.Subtract))
                {
                    errors.Add(new BusinessRuleValidationIssue("UNSUPPORTED_DATE_FORMULA_OP", $"{path}.op", "Date formulas only support 'add' and 'subtract'."));
                    return null;
                }
                if (expectedResultType is not (BusinessRuleValueType.DateOnly or BusinessRuleValueType.DateTime))
                {
                    errors.Add(new BusinessRuleValidationIssue("INCOMPATIBLE_FORMULA_RESULT", path, $"Date formula cannot be used with target type '{expectedResultType}'."));
                    return null;
                }
                var years = f.Years ?? 0;
                var months = f.Months ?? 0;
                var days = f.Days ?? 0;
                var hours = f.Hours ?? 0;
                var minutes = f.Minutes ?? 0;
                if (years < 0 || months < 0 || days < 0 || hours < 0 || minutes < 0)
                {
                    errors.Add(new BusinessRuleValidationIssue("INVALID_TIMESPAN", path, "Date formula timespan values (years/months/days/hours/minutes) must be non-negative; use op='subtract' to subtract."));
                    return null;
                }
                if (years == 0 && months == 0 && days == 0 && hours == 0 && minutes == 0)
                {
                    errors.Add(new BusinessRuleValidationIssue("MISSING_TIMESPAN", path, "Date formula requires at least one positive unit (days, hours, minutes, months, or years)."));
                    return null;
                }
                return new ResolvedFormula
                {
                    LeftField = leftMeta.LogicalName,
                    ResultType = expectedResultType,
                    Operator = op,
                    RightTimeSpan = new ResolvedTimeSpan(years, months, days, hours, minutes)
                };
            }

            // Numeric / Money formula
            if (!IsNumericOrMoney(expectedResultType))
            {
                errors.Add(new BusinessRuleValidationIssue("INCOMPATIBLE_FORMULA_RESULT", path, $"Numeric formula cannot be used with target type '{expectedResultType}'."));
                return null;
            }

            var hasField = !string.IsNullOrWhiteSpace(f.ValueField);
            if (hasField && f.HasValue)
            {
                errors.Add(new BusinessRuleValidationIssue("AMBIGUOUS_FORMULA_OPERAND", path, "Specify either 'value' or 'value_field', not both."));
                return null;
            }
            if (!hasField && !f.HasValue)
            {
                errors.Add(new BusinessRuleValidationIssue("MISSING_FORMULA_OPERAND", path, "Numeric formula requires either 'value' or 'value_field'."));
                return null;
            }

            if (hasField)
            {
                if (!TryResolveField(f.ValueField, $"{path}.value_field", attributes, allowImage: false, out var rightMeta, out var rightType, errors))
                    return null;
                if (!IsNumericOrMoney(rightType))
                {
                    errors.Add(new BusinessRuleValidationIssue("UNSUPPORTED_FORMULA_TYPE", $"{path}.value_field", $"Formula value_field '{rightMeta!.LogicalName}' ({rightType}) must be numeric or money."));
                    return null;
                }
                readFields.Add(rightMeta!.LogicalName);
                referencedFields.Add(rightMeta.LogicalName);
                return new ResolvedFormula
                {
                    LeftField = leftMeta.LogicalName,
                    ResultType = expectedResultType,
                    Operator = op,
                    RightField = rightMeta.LogicalName
                };
            }

            var rightLit = ValidateNumericLiteral(f.Value, $"{path}.value", expectedResultType, errors);
            if (rightLit == null) return null;
            return new ResolvedFormula
            {
                LeftField = leftMeta.LogicalName,
                ResultType = expectedResultType,
                Operator = op,
                RightLiteral = rightLit
            };
        }

        private static ResolvedTypedValue? ValidateLookup(
            BusinessRuleLookupDefinition lookup,
            string path,
            AttributeMetadata fieldMeta,
            BusinessRuleValueType fieldType,
            IBusinessRuleMetadataProvider metadata,
            List<BusinessRuleValidationIssue> errors)
        {
            if (fieldType is not (BusinessRuleValueType.Lookup or BusinessRuleValueType.Customer or BusinessRuleValueType.Owner))
            {
                errors.Add(new BusinessRuleValidationIssue("UNEXPECTED_LOOKUP", path, $"Column '{fieldMeta.LogicalName}' ({fieldType}) is not a lookup, customer, or owner column."));
                return null;
            }

            if (string.IsNullOrWhiteSpace(lookup.Entity))
            {
                errors.Add(new BusinessRuleValidationIssue("MISSING_LOOKUP_ENTITY", $"{path}.entity", "lookup.entity is required."));
                return null;
            }
            var targetEntity = lookup.Entity.Trim().ToLowerInvariant();

            if (!Guid.TryParse(lookup.Id?.Trim(), out var recordGuid) || recordGuid == Guid.Empty)
            {
                errors.Add(new BusinessRuleValidationIssue("INVALID_LOOKUP_ID", $"{path}.id", "lookup.id must be a non-empty GUID."));
                return null;
            }

            string[]? allowedTargets = null;
            if (fieldMeta is LookupAttributeMetadata lookupMeta && lookupMeta.Targets is { Length: > 0 })
                allowedTargets = lookupMeta.Targets;
            else if (fieldType == BusinessRuleValueType.Owner)
                allowedTargets = ["systemuser", "team"];

            if (allowedTargets != null && !allowedTargets.Contains(targetEntity, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add(new BusinessRuleValidationIssue(
                    "INVALID_LOOKUP_TARGET",
                    $"{path}.entity",
                    $"Target entity '{targetEntity}' is not valid for '{fieldMeta.LogicalName}'. Allowed target(s): {string.Join(", ", allowedTargets)}."));
                return null;
            }

            var recordName = lookup.Name;
            if (string.IsNullOrWhiteSpace(recordName))
            {
                var resolvedName = metadata.ResolveLookupRecordName(targetEntity, recordGuid, out var lookupErr);
                if (resolvedName == null)
                {
                    errors.Add(new BusinessRuleValidationIssue("LOOKUP_RECORD_NOT_FOUND", $"{path}.id", lookupErr ?? $"Record '{targetEntity}' ({recordGuid:D}) could not be resolved."));
                    return null;
                }
                recordName = resolvedName;
            }

            return new ResolvedTypedValue
            {
                ValueType = fieldType,
                LookupEntity = targetEntity,
                LookupId = recordGuid,
                LookupEncodedName = BusinessRuleXamlCompiler.EncodeLookupDisplayName(recordName)
            };
        }

        private static ResolvedTypedValue? ValidateScalarLiteral(
            JsonElement? element,
            string path,
            AttributeMetadata fieldMeta,
            BusinessRuleValueType fieldType,
            List<BusinessRuleValidationIssue> errors)
        {
            if (fieldType is BusinessRuleValueType.Lookup or BusinessRuleValueType.Customer or BusinessRuleValueType.Owner)
            {
                errors.Add(new BusinessRuleValidationIssue(
                    "LOOKUP_REQUIRES_OBJECT",
                    path,
                    $"Column '{fieldMeta.LogicalName}' ({fieldType}) requires 'lookup': {{\"entity\":\"...\",\"id\":\"<guid>\"}} instead of scalar 'value'."));
                return null;
            }

            if (element == null || element.Value.ValueKind == JsonValueKind.Null)
            {
                errors.Add(new BusinessRuleValidationIssue("NULL_VALUE", path, "Literal value cannot be null. Use operator 'null' for conditions or action 'clear' to clear a field."));
                return null;
            }

            var el = element.Value;
            switch (fieldType)
            {
                case BusinessRuleValueType.String:
                case BusinessRuleValueType.Memo:
                {
                    var text = el.ValueKind == JsonValueKind.String ? el.GetString()! : el.GetRawText();
                    return new ResolvedTypedValue { ValueType = fieldType, FormattedValue = text, SubType = "String" };
                }

                case BusinessRuleValueType.Boolean:
                    return ResolveBooleanLiteral(el, path, fieldMeta as BooleanAttributeMetadata, errors);

                case BusinessRuleValueType.Integer:
                case BusinessRuleValueType.BigInt:
                case BusinessRuleValueType.Decimal:
                case BusinessRuleValueType.Float:
                case BusinessRuleValueType.Money:
                    return ValidateNumericLiteral(el, path, fieldType, errors);

                case BusinessRuleValueType.DateOnly:
                case BusinessRuleValueType.DateTime:
                    return ResolveDateLiteral(el, path, fieldType, errors);

                case BusinessRuleValueType.Picklist:
                case BusinessRuleValueType.State:
                case BusinessRuleValueType.Status:
                    return ResolveOptionSetLiteral(el, path, fieldMeta as EnumAttributeMetadata, fieldType, errors);

                default:
                    errors.Add(new BusinessRuleValidationIssue("UNSUPPORTED_COLUMN_TYPE", path, $"Literal value is not supported for type '{fieldType}'."));
                    return null;
            }
        }

        private static ResolvedTypedValue? ResolveBooleanLiteral(
            JsonElement el,
            string path,
            BooleanAttributeMetadata? boolMeta,
            List<BusinessRuleValidationIssue> errors)
        {
            bool? parsed = null;
            if (el.ValueKind == JsonValueKind.True) parsed = true;
            else if (el.ValueKind == JsonValueKind.False) parsed = false;
            else if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var num) && (num == 0 || num == 1))
                parsed = num == 1;
            else if (el.ValueKind == JsonValueKind.String)
            {
                var s = el.GetString()?.Trim() ?? "";
                if (s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1" || s.Equals("yes", StringComparison.OrdinalIgnoreCase))
                    parsed = true;
                else if (s.Equals("false", StringComparison.OrdinalIgnoreCase) || s == "0" || s.Equals("no", StringComparison.OrdinalIgnoreCase))
                    parsed = false;
                else if (boolMeta?.OptionSet != null)
                {
                    var trueLabel = GetLabel(boolMeta.OptionSet.TrueOption?.Label);
                    var falseLabel = GetLabel(boolMeta.OptionSet.FalseOption?.Label);
                    if (!string.IsNullOrEmpty(trueLabel) && s.Equals(trueLabel, StringComparison.OrdinalIgnoreCase)) parsed = true;
                    else if (!string.IsNullOrEmpty(falseLabel) && s.Equals(falseLabel, StringComparison.OrdinalIgnoreCase)) parsed = false;
                }
            }

            if (!parsed.HasValue)
            {
                errors.Add(new BusinessRuleValidationIssue("INVALID_BOOLEAN", path, $"Cannot parse '{el.GetRawText()}' as boolean (use true/false, 1/0, yes/no, or the option label)."));
                return null;
            }

            return new ResolvedTypedValue
            {
                ValueType = BusinessRuleValueType.Boolean,
                FormattedValue = parsed.Value ? "1" : "0"
            };
        }

        private static ResolvedTypedValue? ValidateNumericLiteral(
            JsonElement? element,
            string path,
            BusinessRuleValueType targetType,
            List<BusinessRuleValidationIssue> errors)
        {
            if (element == null)
            {
                errors.Add(new BusinessRuleValidationIssue("MISSING_VALUE", path, "Numeric value is required."));
                return null;
            }

            var el = element.Value;
            string raw = el.ValueKind == JsonValueKind.String ? (el.GetString()?.Trim() ?? "") : el.GetRawText();

            if (targetType is BusinessRuleValueType.Integer or BusinessRuleValueType.BigInt)
            {
                if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal))
                {
                    errors.Add(new BusinessRuleValidationIssue("INVALID_NUMBER", path, $"Value '{raw}' is not a valid integer."));
                    return null;
                }
                return new ResolvedTypedValue { ValueType = targetType, FormattedValue = intVal.ToString(CultureInfo.InvariantCulture) };
            }

            if (targetType == BusinessRuleValueType.Float)
            {
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var dblVal) || double.IsNaN(dblVal) || double.IsInfinity(dblVal))
                {
                    errors.Add(new BusinessRuleValidationIssue("INVALID_NUMBER", path, $"Value '{raw}' is not a valid floating-point number."));
                    return null;
                }
                return new ResolvedTypedValue { ValueType = targetType, FormattedValue = dblVal.ToString("G", CultureInfo.InvariantCulture) };
            }

            if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var decVal))
            {
                errors.Add(new BusinessRuleValidationIssue("INVALID_NUMBER", path, $"Value '{raw}' is not a valid decimal/currency number."));
                return null;
            }
            return new ResolvedTypedValue { ValueType = targetType, FormattedValue = decVal.ToString(CultureInfo.InvariantCulture) };
        }

        private static ResolvedTypedValue? ResolveDateLiteral(
            JsonElement el,
            string path,
            BusinessRuleValueType dateType,
            List<BusinessRuleValidationIssue> errors)
        {
            if (el.ValueKind != JsonValueKind.String)
            {
                errors.Add(new BusinessRuleValidationIssue("INVALID_DATE", path, "Date/DateTime value must be an ISO 8601 string (e.g. '2026-12-25' or '2026-12-25T02:30:00Z')."));
                return null;
            }

            var raw = el.GetString()?.Trim() ?? "";
            if (!DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
            {
                errors.Add(new BusinessRuleValidationIssue("INVALID_DATE", path, $"Cannot parse '{raw}' as an ISO 8601 date/datetime."));
                return null;
            }

            // Verified DKBR-A05 & DKBR-B03:
            // DateOnly -> yyyy-MM-ddT00:00:00 (NO 'Z')
            // DateTime -> yyyy-MM-ddTHH:mm:ssZ (UTC with 'Z')
            var formatted = dateType == BusinessRuleValueType.DateOnly
                ? dto.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00"
                : dto.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

            return new ResolvedTypedValue { ValueType = dateType, FormattedValue = formatted };
        }

        private static ResolvedTypedValue? ResolveOptionSetLiteral(
            JsonElement el,
            string path,
            EnumAttributeMetadata? enumMeta,
            BusinessRuleValueType valueType,
            List<BusinessRuleValidationIssue> errors)
        {
            var options = enumMeta?.OptionSet?.Options ?? [];
            int? resolvedCode = null;

            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var numCode))
            {
                if (options.Count == 0 || options.Any(o => o.Value == numCode))
                    resolvedCode = numCode;
            }
            else if (el.ValueKind == JsonValueKind.String)
            {
                var s = el.GetString()?.Trim() ?? "";
                if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCode))
                {
                    if (options.Count == 0 || options.Any(o => o.Value == parsedCode))
                        resolvedCode = parsedCode;
                }
                else
                {
                    var match = options.FirstOrDefault(o =>
                        string.Equals(GetLabel(o.Label), s, StringComparison.OrdinalIgnoreCase));
                    if (match?.Value != null)
                        resolvedCode = match.Value.Value;
                }
            }

            if (!resolvedCode.HasValue)
            {
                var validList = options.Count > 0
                    ? " Valid options: " + string.Join(", ", options.Select(o => $"{GetLabel(o.Label)}={o.Value}")) + "."
                    : "";
                errors.Add(new BusinessRuleValidationIssue("INVALID_OPTION_VALUE", path, $"Option value '{el.GetRawText()}' is not valid for choice column.{validList}"));
                return null;
            }

            var subType = valueType switch
            {
                BusinessRuleValueType.State => "State",
                BusinessRuleValueType.Status => "Status",
                _ => "Picklist"
            };

            return new ResolvedTypedValue
            {
                ValueType = valueType,
                FormattedValue = resolvedCode.Value.ToString(CultureInfo.InvariantCulture),
                SubType = subType
            };
        }

        private static bool TryResolveField(
            string? fieldInput,
            string path,
            Dictionary<string, AttributeMetadata> attributes,
            bool allowImage,
            out AttributeMetadata? meta,
            out BusinessRuleValueType valueType,
            List<BusinessRuleValidationIssue> errors)
        {
            meta = null;
            valueType = BusinessRuleValueType.String;

            if (string.IsNullOrWhiteSpace(fieldInput))
            {
                errors.Add(new BusinessRuleValidationIssue("MISSING_FIELD", path, "Column logical name is required."));
                return false;
            }

            var trimmed = fieldInput.Trim();
            if (IsBpfStageField(trimmed))
            {
                errors.Add(new BusinessRuleValidationIssue(
                    "unsupported_bpf_stage_condition",
                    path,
                    $"Business Rules cannot evaluate Business Process Flow (BPF) stage field '{trimmed}' in any scope ('entity', 'all_forms', 'form'). Write is blocked without dropping the condition or publishing a partial rule.",
                    "Use the BPF Designer to configure stage-specific steps or conditional branches, or implement custom logic with a JavaScript form script / Plug-in."));
                return false;
            }

            if (trimmed.Contains('.', StringComparison.Ordinal))
            {
                var parts = trimmed.Split('.', 2);
                errors.Add(new BusinessRuleValidationIssue(
                    "RELATED_FIELD_NOT_SUPPORTED",
                    path,
                    $"Business Rules cannot read related-table path '{trimmed}' directly in any scope ('entity', 'all_forms', 'form') because XAML only accesses primaryEntity. Write is blocked without dropping the condition or publishing a partial rule.",
                    $"2-step workaround: (1) Create an intermediate Formula/Calculated column on the primary table via manage_schema(resource='column', action='create'): use Power Fx formula_expression for plain Text columns, or formula_source_type='calculated' with raw_formula_definition (InputEntities(\"related_{parts[0]}#<target>\")) for Email-format columns. (2) Reference the new column in this business rule, or use a JavaScript form script / Plug-in/Custom logic."));
                return false;
            }

            if (!attributes.TryGetValue(trimmed, out meta))
            {
                errors.Add(new BusinessRuleValidationIssue("FIELD_NOT_FOUND", path, $"Column '{trimmed}' does not exist on the target table."));
                return false;
            }

            if (!TryMapAttributeType(meta, out valueType, out var unsupportedReason))
            {
                errors.Add(new BusinessRuleValidationIssue("UNSUPPORTED_COLUMN_TYPE", path, unsupportedReason!));
                return false;
            }

            if (valueType == BusinessRuleValueType.Image && !allowImage)
            {
                errors.Add(new BusinessRuleValidationIssue(
                    "UNSUPPORTED_COLUMN_TYPE",
                    path,
                    $"Image column '{meta.LogicalName}' is only supported in Condition with 'null'/'not_null', not in actions or value comparisons."));
                return false;
            }

            return true;
        }

        private static bool CheckWritableTarget(AttributeMetadata fieldMeta, string path, List<BusinessRuleValidationIssue> errors)
        {
            if (fieldMeta.SourceType is 1 or 2 or 3)
            {
                errors.Add(new BusinessRuleValidationIssue(
                    "READONLY_TARGET_FIELD",
                    $"{path}.field",
                    $"Column '{fieldMeta.LogicalName}' is a calculated/rollup/formula column (SourceType={fieldMeta.SourceType}) and cannot be written by a Business Rule."));
                return false;
            }
            if (fieldMeta.IsValidForCreate == false && fieldMeta.IsValidForUpdate == false)
            {
                errors.Add(new BusinessRuleValidationIssue(
                    "READONLY_TARGET_FIELD",
                    $"{path}.field",
                    $"Column '{fieldMeta.LogicalName}' is read-only and cannot be written by a Business Rule."));
                return false;
            }
            return true;
        }

        internal static bool TryMapAttributeType(AttributeMetadata meta, out BusinessRuleValueType valueType, out string? unsupportedReason)
        {
            unsupportedReason = null;
            valueType = BusinessRuleValueType.String;

            if (meta is MultiSelectPicklistAttributeMetadata ||
                string.Equals(meta.AttributeTypeName?.Value, "MultiSelectPicklistType", StringComparison.OrdinalIgnoreCase))
            {
                unsupportedReason = $"Multi-select choice column '{meta.LogicalName}' is not supported by Dataverse Business Rules.";
                return false;
            }

            if (meta is FileAttributeMetadata ||
                string.Equals(meta.AttributeTypeName?.Value, "FileType", StringComparison.OrdinalIgnoreCase))
            {
                unsupportedReason = $"File column '{meta.LogicalName}' is not supported by Dataverse Business Rules.";
                return false;
            }

            if (meta is ImageAttributeMetadata ||
                string.Equals(meta.AttributeTypeName?.Value, "ImageType", StringComparison.OrdinalIgnoreCase))
            {
                valueType = BusinessRuleValueType.Image;
                return true;
            }

            switch (meta.AttributeType)
            {
                case AttributeTypeCode.String:
                    valueType = BusinessRuleValueType.String;
                    return true;
                case AttributeTypeCode.Memo:
                    valueType = BusinessRuleValueType.Memo;
                    return true;
                case AttributeTypeCode.Boolean:
                    valueType = BusinessRuleValueType.Boolean;
                    return true;
                case AttributeTypeCode.Integer:
                    valueType = BusinessRuleValueType.Integer;
                    return true;
                case AttributeTypeCode.BigInt:
                    valueType = BusinessRuleValueType.BigInt;
                    return true;
                case AttributeTypeCode.Decimal:
                    valueType = BusinessRuleValueType.Decimal;
                    return true;
                case AttributeTypeCode.Double:
                    valueType = BusinessRuleValueType.Float;
                    return true;
                case AttributeTypeCode.Money:
                    valueType = BusinessRuleValueType.Money;
                    return true;
                case AttributeTypeCode.DateTime:
                    var dtMeta = meta as DateTimeAttributeMetadata;
                    var isDateOnly = dtMeta?.DateTimeBehavior == DateTimeBehavior.DateOnly || dtMeta?.Format == DateTimeFormat.DateOnly;
                    valueType = isDateOnly ? BusinessRuleValueType.DateOnly : BusinessRuleValueType.DateTime;
                    return true;
                case AttributeTypeCode.Picklist:
                    valueType = BusinessRuleValueType.Picklist;
                    return true;
                case AttributeTypeCode.State:
                    valueType = BusinessRuleValueType.State;
                    return true;
                case AttributeTypeCode.Status:
                    valueType = BusinessRuleValueType.Status;
                    return true;
                case AttributeTypeCode.Lookup:
                    valueType = BusinessRuleValueType.Lookup;
                    return true;
                case AttributeTypeCode.Customer:
                    valueType = BusinessRuleValueType.Customer;
                    return true;
                case AttributeTypeCode.Owner:
                    valueType = BusinessRuleValueType.Owner;
                    return true;
                default:
                    unsupportedReason = $"Column '{meta.LogicalName}' with type '{meta.AttributeType}' is not supported by Dataverse Business Rules.";
                    return false;
            }
        }

        private static void CheckEntityScopeCyclicalRisk(
            string entityLogicalName,
            int? objectTypeCode,
            Guid? excludeWorkflowId,
            HashSet<string> candidateReads,
            HashSet<string> candidateWrites,
            IBusinessRuleMetadataProvider metadata,
            List<BusinessRuleValidationIssue> warnings)
        {
            var existing = metadata.GetActiveEntityScopeBusinessRules(entityLogicalName, objectTypeCode, excludeWorkflowId);
            if (existing.Count == 0) return;

            var conflictingRules = new List<string>();
            foreach (var rule in existing)
            {
                var (otherReads, otherWrites) = ExtractXamlReadWriteFields(rule.Xaml);
                var candidateReadsOtherWrite = candidateReads.Overlaps(otherWrites);
                var otherReadsCandidateWrite = otherReads.Overlaps(candidateWrites);
                var bothWriteSame = candidateWrites.Overlaps(otherWrites);

                if ((candidateReadsOtherWrite && otherReadsCandidateWrite) ||
                    (candidateReadsOtherWrite && candidateWrites.Count > 0) ||
                    (otherReadsCandidateWrite && otherWrites.Count > 0) ||
                    (bothWriteSame && candidateReadsOtherWrite))
                {
                    var shared = candidateReads.Intersect(otherWrites, StringComparer.OrdinalIgnoreCase)
                        .Concat(otherReads.Intersect(candidateWrites, StringComparer.OrdinalIgnoreCase))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
                    conflictingRules.Add($"'{rule.Name}' (overlap: {string.Join(", ", shared)})");
                }
            }

            if (conflictingRules.Count > 0)
            {
                warnings.Add(new BusinessRuleValidationIssue(
                    "CYCLICAL_REFERENCE_RISK",
                    "$.scope",
                    $"Potential cross-rule cyclical reference at Scope=Entity with active Entity-scoped business rule(s): {string.Join("; ", conflictingRules)}.",
                    "If Dataverse rejects activation with 'cyclical reference', either use disjoint columns or change scope to 'all_forms' or 'form'."));
            }
        }

        internal static (HashSet<string> Reads, HashSet<string> Writes) ExtractXamlReadWriteFields(string xaml)
        {
            var reads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var writes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var doc = XDocument.Parse(xaml);
                foreach (var el in doc.Descendants())
                {
                    var local = el.Name.LocalName;
                    if (local == "GetEntityProperty")
                    {
                        var attr = (string?)el.Attribute("Attribute");
                        if (!string.IsNullOrWhiteSpace(attr)) reads.Add(attr);
                    }
                    else if (local == "SetEntityProperty")
                    {
                        var attr = (string?)el.Attribute("Attribute");
                        if (!string.IsNullOrWhiteSpace(attr)) writes.Add(attr);
                    }
                }
            }
            catch { }
            return (reads, writes);
        }

        private static bool TryParseConditionOperator(string? raw, out BusinessRuleConditionOperator op)
        {
            op = BusinessRuleConditionOperator.Equal;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            switch (raw.Trim().ToLowerInvariant().Replace("-", "_").Replace(" ", "_"))
            {
                case "equal": case "eq": case "equals": case "=":
                    op = BusinessRuleConditionOperator.Equal; return true;
                case "not_equal": case "ne": case "neq": case "not_equals": case "!=":
                    op = BusinessRuleConditionOperator.NotEqual; return true;
                case "greater_than": case "gt": case ">":
                    op = BusinessRuleConditionOperator.GreaterThan; return true;
                case "greater_or_equal": case "greater_than_or_equal": case "ge": case "gte": case ">=":
                    op = BusinessRuleConditionOperator.GreaterEqual; return true;
                case "less_than": case "lt": case "<":
                    op = BusinessRuleConditionOperator.LessThan; return true;
                case "less_or_equal": case "less_than_or_equal": case "le": case "lte": case "<=":
                    op = BusinessRuleConditionOperator.LessEqual; return true;
                case "contains":
                    op = BusinessRuleConditionOperator.Contains; return true;
                case "does_not_contain": case "not_contains":
                    op = BusinessRuleConditionOperator.DoesNotContain; return true;
                case "begins_with": case "starts_with":
                    op = BusinessRuleConditionOperator.BeginsWith; return true;
                case "does_not_begin_with": case "does_not_start_with":
                    op = BusinessRuleConditionOperator.DoesNotBeginWith; return true;
                case "ends_with":
                    op = BusinessRuleConditionOperator.EndsWith; return true;
                case "does_not_end_with":
                    op = BusinessRuleConditionOperator.DoesNotEndWith; return true;
                case "null": case "is_null": case "does_not_contain_data":
                    op = BusinessRuleConditionOperator.Null; return true;
                case "not_null": case "is_not_null": case "contains_data":
                    op = BusinessRuleConditionOperator.NotNull; return true;
                default:
                    return false;
            }
        }

        private static bool TryParseFormulaOperator(string? raw, out BusinessRuleFormulaOperator op)
        {
            op = BusinessRuleFormulaOperator.Add;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            switch (raw.Trim().ToLowerInvariant())
            {
                case "add": case "+":
                    op = BusinessRuleFormulaOperator.Add; return true;
                case "subtract": case "sub": case "-":
                    op = BusinessRuleFormulaOperator.Subtract; return true;
                case "multiply": case "mul": case "*":
                    op = BusinessRuleFormulaOperator.Multiply; return true;
                case "divide": case "div": case "/":
                    op = BusinessRuleFormulaOperator.Divide; return true;
                default:
                    return false;
            }
        }

        private static bool TryParseActionKind(string? raw, out BusinessRuleActionKind kind)
        {
            kind = BusinessRuleActionKind.Lock;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            switch (raw.Trim().ToLowerInvariant().Replace("-", "_").Replace(" ", "_"))
            {
                case "lock": kind = BusinessRuleActionKind.Lock; return true;
                case "unlock": kind = BusinessRuleActionKind.Unlock; return true;
                case "show": kind = BusinessRuleActionKind.Show; return true;
                case "hide": kind = BusinessRuleActionKind.Hide; return true;
                case "set_required": case "require": case "business_required":
                    kind = BusinessRuleActionKind.SetRequired; return true;
                case "set_optional": case "optional": case "not_business_required":
                    kind = BusinessRuleActionKind.SetOptional; return true;
                case "set_value": case "set_field_value": case "set":
                    kind = BusinessRuleActionKind.SetValue; return true;
                case "clear": case "clear_value":
                    kind = BusinessRuleActionKind.Clear; return true;
                case "set_default": case "set_default_value":
                    kind = BusinessRuleActionKind.SetDefault; return true;
                case "show_error": case "show_error_message": case "error":
                    kind = BusinessRuleActionKind.ShowError; return true;
                case "recommendation": case "show_recommendation":
                    kind = BusinessRuleActionKind.Recommendation; return true;
                default:
                    return false;
            }
        }

        private static bool IsOperatorCompatible(BusinessRuleValueType type, BusinessRuleConditionOperator op)
        {
            if (op is BusinessRuleConditionOperator.Null or BusinessRuleConditionOperator.NotNull)
                return true;
            if (op is BusinessRuleConditionOperator.Contains or BusinessRuleConditionOperator.DoesNotContain
                or BusinessRuleConditionOperator.BeginsWith or BusinessRuleConditionOperator.DoesNotBeginWith
                or BusinessRuleConditionOperator.EndsWith or BusinessRuleConditionOperator.DoesNotEndWith)
                return type is BusinessRuleValueType.String or BusinessRuleValueType.Memo;
            if (op is BusinessRuleConditionOperator.GreaterThan or BusinessRuleConditionOperator.GreaterEqual
                or BusinessRuleConditionOperator.LessThan or BusinessRuleConditionOperator.LessEqual)
                return IsNumericOrMoney(type) || type is BusinessRuleValueType.DateOnly or BusinessRuleValueType.DateTime;
            return type != BusinessRuleValueType.Image;
        }

        private static bool IsNumericOrMoney(BusinessRuleValueType type) =>
            type is BusinessRuleValueType.Integer or BusinessRuleValueType.BigInt
                or BusinessRuleValueType.Decimal or BusinessRuleValueType.Float or BusinessRuleValueType.Money;

        private static bool AreTypesComparable(BusinessRuleValueType a, BusinessRuleValueType b)
        {
            if (a == b) return true;
            if (a is BusinessRuleValueType.String or BusinessRuleValueType.Memo &&
                b is BusinessRuleValueType.String or BusinessRuleValueType.Memo) return true;
            if (a is BusinessRuleValueType.DateOnly or BusinessRuleValueType.DateTime &&
                b is BusinessRuleValueType.DateOnly or BusinessRuleValueType.DateTime) return true;
            if (IsNumericOrMoney(a) && IsNumericOrMoney(b)) return true;
            return false;
        }

        private static readonly HashSet<string> BpfStageFieldNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "stageid", "processid", "activestageid", "traversedpath"
        };

        private static bool IsBpfStageField(string fieldName)
        {
            if (BpfStageFieldNames.Contains(fieldName))
                return true;
            return fieldName.StartsWith("processstage.", StringComparison.OrdinalIgnoreCase)
                || fieldName.StartsWith("bpf.", StringComparison.OrdinalIgnoreCase);
        }

        private static string FormatProperties(List<KeyValuePair<string, string?>> props) =>
            string.Join(", ", props.Select(kv => string.IsNullOrEmpty(kv.Value) ? kv.Key : $"{kv.Key}={kv.Value}"));

        private static string? GetLabel(Label? label) =>
            label?.UserLocalizedLabel?.Label ?? label?.LocalizedLabels?.FirstOrDefault()?.Label;
    }
}
