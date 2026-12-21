#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula
{
    internal interface IRollupColumnMetadataProvider
    {
        RollupEntityMetadata? GetEntity(string entityLogicalName);
    }

    internal sealed class RollupEntityMetadata
    {
        public required string LogicalName { get; init; }
        public required string PrimaryIdAttribute { get; init; }
        public Dictionary<string, CalcColumnMetadata> Columns { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<RollupOneToManyMetadata> OneToManyRelationships { get; } = new();
    }

    internal sealed record RollupOneToManyMetadata(
        string SchemaName,
        string ReferencedEntity,
        string ReferencingEntity,
        string ReferencingAttribute,
        bool IsHierarchical);

    internal sealed class DataverseRollupColumnMetadataProvider(IOrganizationService orgService) : IRollupColumnMetadataProvider
    {
        private readonly Dictionary<string, RollupEntityMetadata?> _cache = new(StringComparer.OrdinalIgnoreCase);

        public RollupEntityMetadata? GetEntity(string entityLogicalName)
        {
            if (string.IsNullOrWhiteSpace(entityLogicalName)) return null;
            var key = entityLogicalName.Trim().ToLowerInvariant();
            if (_cache.TryGetValue(key, out var cached))
                return cached;

            try
            {
                var resp = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = key,
                    EntityFilters = EntityFilters.Attributes | EntityFilters.Relationships,
                    RetrieveAsIfPublished = true
                });
                var meta = BuildEntityMetadata(resp.EntityMetadata);
                _cache[key] = meta;
                return meta;
            }
            catch
            {
                _cache[key] = null;
                return null;
            }
        }

        internal static RollupEntityMetadata BuildEntityMetadata(EntityMetadata entityMeta)
        {
            var calcMeta = DataverseCalculatedColumnMetadataProvider.BuildEntityMetadata(entityMeta);
            var result = new RollupEntityMetadata
            {
                LogicalName = entityMeta.LogicalName,
                PrimaryIdAttribute = entityMeta.PrimaryIdAttribute ?? $"{entityMeta.LogicalName}id"
            };
            foreach (var kv in calcMeta.Columns)
                result.Columns[kv.Key] = kv.Value;

            if (entityMeta.OneToManyRelationships != null)
            {
                foreach (var rel in entityMeta.OneToManyRelationships)
                {
                    if (string.IsNullOrWhiteSpace(rel.SchemaName) ||
                        string.IsNullOrWhiteSpace(rel.ReferencingEntity) ||
                        string.IsNullOrWhiteSpace(rel.ReferencingAttribute))
                        continue;

                    result.OneToManyRelationships.Add(new RollupOneToManyMetadata(
                        rel.SchemaName,
                        rel.ReferencedEntity ?? entityMeta.LogicalName,
                        rel.ReferencingEntity,
                        rel.ReferencingAttribute,
                        rel.IsHierarchical == true));
                }
            }

            return result;
        }
    }

    internal sealed class RollupTargetColumnSpec
    {
        public required string EntityLogicalName { get; init; }
        public required string AttributeLogicalName { get; init; }
        public required string AttributeType { get; init; } // integer, decimal, money, datetime
        public string? DateTimeBehavior { get; init; }
    }

    internal sealed class RollupValidationResult
    {
        public bool IsValid => Errors.Count == 0 && Formula != null;
        public ValidatedRollupFormula? Formula { get; init; }
        public List<CalcValidationIssue> Errors { get; } = new();
        public List<CalcValidationIssue> Warnings { get; } = new();
    }

    /// <summary>
    /// Validates a <see cref="RollupColumnDefinition"/> against Dataverse entity, column, and 1:N/hierarchy
    /// relationship metadata, producing a strongly-typed <see cref="ValidatedRollupFormula"/> IR.
    /// </summary>
    internal static class RollupColumnValidator
    {
        private static readonly HashSet<string> DisallowedFilterTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "Memo",
            "Customer",
            "MultiSelectPicklist",
            "File",
            "Image",
            "PartyList",
            "CalendarRules",
            "ManagedProperty",
            "EntityName"
        };

        private static readonly HashSet<string> TextOperators = new(StringComparer.Ordinal)
        {
            "Contains", "DoesNotContain", "BeginsWith", "DoesNotBeginWith", "EndsWith", "DoesNotEndWith"
        };

        private static readonly HashSet<string> OrderedComparisonOperators = new(StringComparer.Ordinal)
        {
            "GreaterThan", "GreaterEqual", "LessThan", "LessEqual"
        };

        public static RollupValidationResult Validate(
            RollupColumnDefinition definition,
            RollupTargetColumnSpec target,
            IRollupColumnMetadataProvider metadataProvider,
            IReadOnlyList<CalcValidationIssue>? parseErrors = null)
        {
            var result = new RollupValidationResult();
            if (parseErrors != null)
            {
                foreach (var e in parseErrors)
                    result.Errors.Add(e);
            }

            if (!TryMapRollupOutputKind(target.AttributeType, out var outputKind))
            {
                result.Errors.Add(new CalcValidationIssue("attribute_type",
                    $"Rollup columns only support attribute_type 'integer', 'decimal', 'money', or 'datetime', not '{target.AttributeType}'."));
                return result;
            }

            var sourceEntity = metadataProvider.GetEntity(target.EntityLogicalName);
            if (sourceEntity == null)
            {
                result.Errors.Add(new CalcValidationIssue("entity_name", $"Entity '{target.EntityLogicalName}' metadata could not be loaded."));
                return result;
            }

            var targetBehavior = outputKind == CalcValueKind.DateTime
                ? NormalizeDateTimeBehavior(target.DateTimeBehavior)
                : null;

            // 1. Resolve Hierarchy if requested
            string? resolvedHierarchyRel = null;
            if (definition.UseHierarchy || !string.IsNullOrWhiteSpace(definition.HierarchyRelationship))
            {
                var selfHierarchicalRels = sourceEntity.OneToManyRelationships
                    .Where(r => r.IsHierarchical &&
                                string.Equals(r.ReferencingEntity, sourceEntity.LogicalName, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (!string.IsNullOrWhiteSpace(definition.HierarchyRelationship))
                {
                    var match = selfHierarchicalRels.FirstOrDefault(r =>
                        string.Equals(r.SchemaName, definition.HierarchyRelationship, StringComparison.OrdinalIgnoreCase));
                    if (match == null)
                    {
                        var available = selfHierarchicalRels.Count > 0
                            ? $" Available hierarchical relationship(s): {string.Join(", ", selfHierarchicalRels.Select(r => r.SchemaName))}."
                            : $" Entity '{sourceEntity.LogicalName}' has no self-referencing hierarchical 1:N relationship.";
                        result.Errors.Add(new CalcValidationIssue("hierarchy_relationship",
                            $"Relationship '{definition.HierarchyRelationship}' is not a valid hierarchical self-relationship on '{sourceEntity.LogicalName}'.{available}"));
                    }
                    else
                    {
                        resolvedHierarchyRel = match.SchemaName;
                    }
                }
                else
                {
                    if (selfHierarchicalRels.Count == 0)
                    {
                        result.Errors.Add(new CalcValidationIssue("use_hierarchy",
                            $"Entity '{sourceEntity.LogicalName}' has no hierarchical 1:N relationship (IsHierarchical=true). Set use_hierarchy=false and specify related_entity."));
                    }
                    else
                    {
                        resolvedHierarchyRel = selfHierarchicalRels[0].SchemaName;
                    }
                }
            }

            // 2. Resolve Related 1:N Entity & Relationship (or verify Self-Hierarchy)
            ValidatedRollupRelatedTarget? resolvedRelated = null;
            RollupEntityMetadata aggregateEntityMeta = sourceEntity;

            if (!string.IsNullOrWhiteSpace(definition.RelatedEntity) || !string.IsNullOrWhiteSpace(definition.Relationship))
            {
                var candidates = sourceEntity.OneToManyRelationships.AsEnumerable();
                if (!string.IsNullOrWhiteSpace(definition.RelatedEntity))
                    candidates = candidates.Where(r => string.Equals(r.ReferencingEntity, definition.RelatedEntity, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(definition.Relationship))
                    candidates = candidates.Where(r => string.Equals(r.SchemaName, definition.Relationship, StringComparison.OrdinalIgnoreCase));

                var matched = candidates.ToList();
                if (matched.Count == 0)
                {
                    var allForEntity = !string.IsNullOrWhiteSpace(definition.RelatedEntity)
                        ? sourceEntity.OneToManyRelationships
                            .Where(r => string.Equals(r.ReferencingEntity, definition.RelatedEntity, StringComparison.OrdinalIgnoreCase))
                            .Select(r => r.SchemaName)
                            .ToList()
                        : new List<string>();
                    var hint = allForEntity.Count > 0
                        ? $" Available 1:N relationships to '{definition.RelatedEntity}': {string.Join(", ", allForEntity)}."
                        : $" Verify 1:N relationships on '{sourceEntity.LogicalName}' with inspect_metadata(resource='tables', name='{sourceEntity.LogicalName}', detail_level='full').";
                    result.Errors.Add(new CalcValidationIssue("relationship",
                        $"No matching 1:N relationship found on '{sourceEntity.LogicalName}' for related_entity='{definition.RelatedEntity ?? ""}', relationship='{definition.Relationship ?? ""}'.{hint}"));
                }
                else if (matched.Count > 1)
                {
                    result.Errors.Add(new CalcValidationIssue("relationship",
                        $"Multiple 1:N relationships exist from '{sourceEntity.LogicalName}' to '{definition.RelatedEntity}'. " +
                        $"Specify 'relationship' explicitly. Candidates: {string.Join(", ", matched.Select(r => $"{r.SchemaName} ({r.ReferencingAttribute})"))}."));
                }
                else
                {
                    var rel = matched[0];
                    resolvedRelated = new ValidatedRollupRelatedTarget(rel.ReferencingEntity, rel.ReferencingAttribute, rel.SchemaName);
                    var childMeta = metadataProvider.GetEntity(rel.ReferencingEntity);
                    if (childMeta == null)
                    {
                        result.Errors.Add(new CalcValidationIssue("related_entity",
                            $"Related entity '{rel.ReferencingEntity}' metadata could not be loaded."));
                    }
                    else
                    {
                        aggregateEntityMeta = childMeta;
                    }
                }
            }
            else
            {
                // Self-rollup requires UseHierarchy = true
                if (!definition.UseHierarchy)
                {
                    result.Errors.Add(new CalcValidationIssue("related_entity",
                        "Rollup definition must specify either 'related_entity' (1:N child table) or 'use_hierarchy': true (self-hierarchy rollup)."));
                }
                if (definition.RelatedFilter != null)
                {
                    result.Errors.Add(new CalcValidationIssue("related_filter",
                        "'related_filter' cannot be used without 'related_entity'. Use 'source_filter' for self-hierarchy rollups."));
                }
            }

            // 3. Validate Source & Related Filters
            ValidatedRollupFilter? validatedSourceFilter = null;
            if (definition.SourceFilter != null)
            {
                if (!definition.UseHierarchy && string.IsNullOrWhiteSpace(resolvedHierarchyRel))
                {
                    // Note: Dataverse Rollup UI associates Source Filter with hierarchy (verified in DKRU-C01)
                    var selfHier = sourceEntity.OneToManyRelationships.FirstOrDefault(r =>
                        r.IsHierarchical &&
                        string.Equals(r.ReferencingEntity, sourceEntity.LogicalName, StringComparison.OrdinalIgnoreCase));
                    if (selfHier != null)
                    {
                        result.Warnings.Add(new CalcValidationIssue("source_filter",
                            $"Source entity filter specified with use_hierarchy=false; Dataverse Rollup Editor normally applies source filters over hierarchy '{selfHier.SchemaName}'.",
                            IsWarning: true));
                    }
                }
                validatedSourceFilter = ValidateFilter(definition.SourceFilter, sourceEntity, target.AttributeLogicalName, result.Errors);
            }

            ValidatedRollupFilter? validatedRelatedFilter = null;
            if (definition.RelatedFilter != null && resolvedRelated != null && !ReferenceEquals(aggregateEntityMeta, sourceEntity))
            {
                validatedRelatedFilter = ValidateFilter(definition.RelatedFilter, aggregateEntityMeta, null, result.Errors);
            }
            else if (definition.RelatedFilter != null && resolvedRelated != null && ReferenceEquals(aggregateEntityMeta, sourceEntity))
            {
                // Self 1:N related entity (e.g. account -> account via custom lookup)
                validatedRelatedFilter = ValidateFilter(definition.RelatedFilter, aggregateEntityMeta, target.AttributeLogicalName, result.Errors);
            }

            // 4. Validate Aggregate Function & Field
            var aggOperator = definition.Aggregate?.OperatorName ?? "";
            var aggFieldLogical = "";

            if (definition.Aggregate != null && !string.IsNullOrWhiteSpace(aggOperator))
            {
                ValidateAggregateCompatibility(outputKind, aggOperator, result.Errors);

                if (aggOperator == "Count")
                {
                    aggFieldLogical = string.IsNullOrWhiteSpace(definition.Aggregate.Field)
                        ? aggregateEntityMeta.PrimaryIdAttribute
                        : definition.Aggregate.Field;
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(definition.Aggregate.Field))
                    {
                        result.Errors.Add(new CalcValidationIssue("aggregate.field",
                            $"Aggregate function '{aggOperator}' requires 'aggregate.field'."));
                    }
                    else
                    {
                        aggFieldLogical = definition.Aggregate.Field;
                    }
                }

                if (!string.IsNullOrWhiteSpace(aggFieldLogical))
                {
                    if (string.Equals(aggregateEntityMeta.LogicalName, sourceEntity.LogicalName, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(aggFieldLogical, target.AttributeLogicalName, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Errors.Add(new CalcValidationIssue("aggregate.field",
                            $"Rollup column '{target.AttributeLogicalName}' cannot aggregate itself (cyclical reference)."));
                    }
                    else if (!aggregateEntityMeta.Columns.TryGetValue(aggFieldLogical, out var aggCol))
                    {
                        // Allow PrimaryIdAttribute for Count even if stub metadata didn't explicitly include PK in Columns
                        var isPkForCount = aggOperator == "Count" &&
                                           string.Equals(aggFieldLogical, aggregateEntityMeta.PrimaryIdAttribute, StringComparison.OrdinalIgnoreCase);
                        if (!isPkForCount)
                        {
                            result.Errors.Add(new CalcValidationIssue("aggregate.field",
                                $"Aggregate column '{aggFieldLogical}' does not exist on entity '{aggregateEntityMeta.LogicalName}'."));
                        }
                    }
                    else
                    {
                        aggFieldLogical = aggCol.LogicalName;
                        ValidateAggregatedColumn(aggCol, aggOperator, outputKind, targetBehavior, aggregateEntityMeta, result.Errors);
                    }
                }
            }

            if (result.Errors.Count > 0)
                return result;

            return new RollupValidationResult
            {
                Formula = new ValidatedRollupFormula
                {
                    SourceEntityLogicalName = sourceEntity.LogicalName,
                    HierarchicalRelationshipName = resolvedHierarchyRel,
                    SourceFilter = validatedSourceFilter,
                    Related = resolvedRelated,
                    RelatedFilter = validatedRelatedFilter,
                    AggregateEntityLogicalName = aggregateEntityMeta.LogicalName,
                    AggregateAttributeLogicalName = aggFieldLogical.ToLowerInvariant(),
                    AggregateOperator = aggOperator
                }
            }.WithWarnings(result.Warnings);
        }

        private static void ValidateAggregateCompatibility(CalcValueKind outputKind, string aggOperator, List<CalcValidationIssue> errors)
        {
            if (outputKind == CalcValueKind.DateTime && aggOperator is not ("Minimum" or "Maximum"))
            {
                errors.Add(new CalcValidationIssue("aggregate.function",
                    $"DateTime Rollup columns only support 'min' (Minimum) or 'max' (Maximum), not '{aggOperator}'."));
            }
            else if (outputKind is CalcValueKind.Decimal or CalcValueKind.Money && aggOperator == "Count")
            {
                errors.Add(new CalcValidationIssue("aggregate.function",
                    $"COUNT() is only valid on Whole Number ('integer') Rollup columns, not '{outputKind.ToString().ToLowerInvariant()}'."));
            }
        }

        private static void ValidateAggregatedColumn(
            CalcColumnMetadata aggCol,
            string aggOperator,
            CalcValueKind outputKind,
            string? targetDateTimeBehavior,
            RollupEntityMetadata entityMeta,
            List<CalcValidationIssue> errors)
        {
            if (aggCol.SourceType == 2)
            {
                errors.Add(new CalcValidationIssue("aggregate.field",
                    $"Column '{aggCol.LogicalName}' is a Rollup column. Dataverse does not allow a Rollup column to aggregate another Rollup column."));
                return;
            }

            if (aggCol.SourceType == 1 && !string.IsNullOrWhiteSpace(aggCol.FormulaDefinition))
            {
                // Dataverse allows Rollup over simple Calculated columns only (no NOW() / no cross-table related_*)
                var stubAttr = new DecimalAttributeMetadata { LogicalName = aggCol.LogicalName, SourceType = 1, FormulaDefinition = aggCol.FormulaDefinition };
                var deps = FormulaReferenceHelper.ExtractDependencies(entityMeta.LogicalName, stubAttr);
                if (deps != null)
                {
                    if (deps.TimeDependent)
                    {
                        errors.Add(new CalcValidationIssue("aggregate.field",
                            $"Calculated column '{aggCol.LogicalName}' uses time-dependent function NOW() and cannot be aggregated by a Rollup column."));
                    }
                    if (deps.HasCrossTableDependencies)
                    {
                        errors.Add(new CalcValidationIssue("aggregate.field",
                            $"Calculated column '{aggCol.LogicalName}' references related tables and cannot be aggregated by a Rollup column. Only simple single-table Calculated columns can be rolled up."));
                    }
                }
            }

            if (aggOperator == "Count")
                return; // Count works on PK or any non-rollup column

            var colType = aggCol.AttributeType.ToLowerInvariant();
            if (outputKind == CalcValueKind.DateTime)
            {
                if (colType != "datetime")
                {
                    errors.Add(new CalcValidationIssue("aggregate.field",
                        $"DateTime Rollup column requires a DateTime aggregate field, but '{aggCol.LogicalName}' is '{aggCol.AttributeType}'."));
                    return;
                }
                if (targetDateTimeBehavior != null)
                {
                    var colBehavior = NormalizeDateTimeBehavior(aggCol.DateTimeBehavior);
                    if (!string.Equals(colBehavior, targetDateTimeBehavior, StringComparison.OrdinalIgnoreCase))
                    {
                        errors.Add(new CalcValidationIssue("aggregate.field",
                            $"DateTimeBehavior mismatch: column '{aggCol.LogicalName}' has Behavior='{colBehavior}', " +
                            $"but target Rollup column requires Behavior='{targetDateTimeBehavior}'."));
                    }
                }
                return;
            }

            if (outputKind == CalcValueKind.Money && colType != "money")
            {
                errors.Add(new CalcValidationIssue("aggregate.field",
                    $"Money Rollup column requires a Money (Currency) aggregate field, but '{aggCol.LogicalName}' is '{aggCol.AttributeType}'."));
            }
            else if (outputKind == CalcValueKind.Integer && colType is not ("integer" or "bigint"))
            {
                errors.Add(new CalcValidationIssue("aggregate.field",
                    $"Integer Rollup column with '{aggOperator}' requires an Integer aggregate field, but '{aggCol.LogicalName}' is '{aggCol.AttributeType}'."));
            }
            else if (outputKind == CalcValueKind.Decimal && colType is not ("decimal" or "integer" or "double" or "float"))
            {
                errors.Add(new CalcValidationIssue("aggregate.field",
                    $"Decimal Rollup column requires a numeric aggregate field, but '{aggCol.LogicalName}' is '{aggCol.AttributeType}'."));
            }
        }

        private static ValidatedRollupFilter ValidateFilter(
            RollupFilterDef filter,
            RollupEntityMetadata entityMeta,
            string? selfAttribute,
            List<CalcValidationIssue> errors)
        {
            var result = new ValidatedRollupFilter
            {
                LogicalOperator = string.Equals(filter.Logic, "or", StringComparison.OrdinalIgnoreCase) ? "Or" : "And"
            };

            foreach (var c in filter.Conditions)
            {
                if (string.IsNullOrWhiteSpace(c.Field)) continue;

                if (selfAttribute != null && string.Equals(c.Field, selfAttribute, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new CalcValidationIssue($"{c.Path}.field",
                        $"Rollup column '{selfAttribute}' cannot filter on itself."));
                    continue;
                }

                if (!entityMeta.Columns.TryGetValue(c.Field, out var col))
                {
                    errors.Add(new CalcValidationIssue($"{c.Path}.field",
                        $"Filter column '{c.Field}' does not exist on entity '{entityMeta.LogicalName}'."));
                    continue;
                }

                if (DisallowedFilterTypes.Contains(col.AttributeType))
                {
                    errors.Add(new CalcValidationIssue($"{c.Path}.field",
                        $"Column '{c.Field}' ({col.AttributeType}) cannot be used in Rollup filters."));
                    continue;
                }

                var leftKind = MapColumnToValueKind(col.AttributeType);

                if (c.Operator is "Null" or "NotNull")
                {
                    if (c.HasValue || c.ValueField != null)
                        errors.Add(new CalcValidationIssue(c.Path, $"Operator '{c.Operator}' must not specify 'value' or 'value_field'."));
                    result.Conditions.Add(new ValidatedRollupCondition { AttributeName = col.LogicalName, Operator = c.Operator });
                    continue;
                }

                if (c.HasValue && c.ValueField != null)
                {
                    errors.Add(new CalcValidationIssue(c.Path, "Filter condition cannot specify both 'value' and 'value_field'."));
                    continue;
                }

                if (!c.HasValue && c.ValueField == null)
                {
                    errors.Add(new CalcValidationIssue(c.Path, $"Operator '{c.Operator}' requires either 'value' or 'value_field'."));
                    continue;
                }

                if (TextOperators.Contains(c.Operator) && leftKind != CalcValueKind.String)
                {
                    errors.Add(new CalcValidationIssue($"{c.Path}.operator",
                        $"Text operator '{c.Operator}' can only be used on String columns (column '{c.Field}' is '{col.AttributeType}')."));
                    continue;
                }

                if (OrderedComparisonOperators.Contains(c.Operator) &&
                    leftKind is not (CalcValueKind.Integer or CalcValueKind.Decimal or CalcValueKind.Money or CalcValueKind.DateTime))
                {
                    errors.Add(new CalcValidationIssue($"{c.Path}.operator",
                        $"Operator '{c.Operator}' is not supported on '{col.AttributeType}' column '{c.Field}'."));
                    continue;
                }

                if (c.ValueField != null)
                {
                    if (!entityMeta.Columns.TryGetValue(c.ValueField, out var rightCol))
                    {
                        errors.Add(new CalcValidationIssue($"{c.Path}.value_field",
                            $"Comparison column '{c.ValueField}' does not exist on entity '{entityMeta.LogicalName}'."));
                        continue;
                    }
                    result.Conditions.Add(new ValidatedRollupCondition
                    {
                        AttributeName = col.LogicalName,
                        Operator = c.Operator,
                        RightAttributeName = rightCol.LogicalName
                    });
                    continue;
                }

                if (leftKind == null)
                {
                    errors.Add(new CalcValidationIssue($"{c.Path}.value",
                        $"Literal comparison is not supported for '{col.AttributeType}' column '{c.Field}'. Use 'null'/'not_null'."));
                    continue;
                }

                var lit = ValidateFilterLiteral(c.Value!, leftKind.Value, col, $"{c.Path}.value", errors);
                if (lit != null)
                {
                    result.Conditions.Add(new ValidatedRollupCondition
                    {
                        AttributeName = col.LogicalName,
                        Operator = c.Operator,
                        RightLiteral = lit
                    });
                }
            }

            return result;
        }

        private static ValidatedRollupLiteral? ValidateFilterLiteral(
            object value,
            CalcValueKind kind,
            CalcColumnMetadata col,
            string path,
            List<CalcValidationIssue> errors)
        {
            switch (kind)
            {
                case CalcValueKind.String:
                    return new ValidatedRollupLiteral(CalcValueKind.String, Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");

                case CalcValueKind.Boolean:
                {
                    if (value is bool b) return new ValidatedRollupLiteral(CalcValueKind.Boolean, b ? "1" : "0");
                    var s = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim().ToLowerInvariant();
                    if (s is "true" or "1" or "yes") return new ValidatedRollupLiteral(CalcValueKind.Boolean, "1");
                    if (s is "false" or "0" or "no") return new ValidatedRollupLiteral(CalcValueKind.Boolean, "0");
                    errors.Add(new CalcValidationIssue(path, $"Invalid boolean filter literal '{value}'. Use true/false."));
                    return null;
                }

                case CalcValueKind.Integer:
                {
                    if (TryParseLong(value, out var l) && l is >= int.MinValue and <= int.MaxValue)
                        return new ValidatedRollupLiteral(CalcValueKind.Integer, ((int)l).ToString(CultureInfo.InvariantCulture));
                    errors.Add(new CalcValidationIssue(path, $"Invalid integer filter literal '{value}'."));
                    return null;
                }

                case CalcValueKind.Decimal:
                case CalcValueKind.Money:
                {
                    if (TryParseDecimal(value, out var d))
                        return new ValidatedRollupLiteral(kind, d.ToString("G29", CultureInfo.InvariantCulture));
                    errors.Add(new CalcValidationIssue(path, $"Invalid {kind.ToString().ToLowerInvariant()} filter literal '{value}'."));
                    return null;
                }

                case CalcValueKind.Picklist:
                {
                    var subtype = col.AttributeType.ToLowerInvariant() switch
                    {
                        "state" => "State",
                        "status" => "Status",
                        _ => "Picklist"
                    };

                    if (TryParseLong(value, out var code) && code is >= int.MinValue and <= int.MaxValue)
                    {
                        var iCode = (int)code;
                        if (col.Options.Count > 0 && !col.Options.ContainsKey(iCode))
                        {
                            errors.Add(new CalcValidationIssue(path,
                                $"Option value {iCode} is not valid for '{col.LogicalName}'. Available: {string.Join(", ", col.Options.Select(kv => $"{kv.Key} ({kv.Value})"))}."));
                            return null;
                        }
                        return new ValidatedRollupLiteral(CalcValueKind.Picklist, iCode.ToString(CultureInfo.InvariantCulture), subtype);
                    }

                    if (value is string label && col.Options.Count > 0)
                    {
                        var matches = col.Options.Where(kv => string.Equals(kv.Value, label.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                        if (matches.Count == 1)
                            return new ValidatedRollupLiteral(CalcValueKind.Picklist, matches[0].Key.ToString(CultureInfo.InvariantCulture), subtype);
                    }

                    errors.Add(new CalcValidationIssue(path, $"Invalid option literal '{value}' for '{col.LogicalName}'."));
                    return null;
                }

                case CalcValueKind.DateTime:
                {
                    var s = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? "";
                    if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _))
                        return new ValidatedRollupLiteral(CalcValueKind.DateTime, s);
                    errors.Add(new CalcValidationIssue(path, $"Invalid DateTime filter literal '{value}'."));
                    return null;
                }

                default:
                    errors.Add(new CalcValidationIssue(path, $"Unsupported filter literal kind '{kind}'."));
                    return null;
            }
        }

        internal static bool TryMapRollupOutputKind(string? attributeType, out CalcValueKind kind)
        {
            kind = default;
            if (string.IsNullOrWhiteSpace(attributeType)) return false;
            switch (attributeType.Trim().ToLowerInvariant())
            {
                case "integer": kind = CalcValueKind.Integer; return true;
                case "decimal": kind = CalcValueKind.Decimal; return true;
                case "money": kind = CalcValueKind.Money; return true;
                case "datetime": kind = CalcValueKind.DateTime; return true;
                default: return false;
            }
        }

        private static CalcValueKind? MapColumnToValueKind(string attributeType) => attributeType.ToLowerInvariant() switch
        {
            "string" => CalcValueKind.String,
            "integer" or "bigint" => CalcValueKind.Integer,
            "decimal" or "double" or "float" => CalcValueKind.Decimal,
            "money" => CalcValueKind.Money,
            "boolean" => CalcValueKind.Boolean,
            "datetime" => CalcValueKind.DateTime,
            "picklist" or "state" or "status" => CalcValueKind.Picklist,
            _ => null
        };

        private static string NormalizeDateTimeBehavior(string? behavior)
        {
            if (string.IsNullOrWhiteSpace(behavior)) return "UserLocal";
            var b = behavior.Trim();
            if (b.Equals("DateOnly", StringComparison.OrdinalIgnoreCase)) return "DateOnly";
            if (b.Equals("TimeZoneIndependent", StringComparison.OrdinalIgnoreCase)) return "TimeZoneIndependent";
            return "UserLocal";
        }

        private static bool TryParseLong(object value, out long result)
        {
            switch (value)
            {
                case int i: result = i; return true;
                case long l: result = l; return true;
                case decimal d when d == Math.Truncate(d) && d is >= long.MinValue and <= long.MaxValue:
                    result = (long)d; return true;
                case double dbl when Math.Abs(dbl % 1) < 1e-12 && dbl is >= long.MinValue and <= long.MaxValue:
                    result = (long)dbl; return true;
                case string s:
                    return long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
                default:
                    result = 0; return false;
            }
        }

        private static bool TryParseDecimal(object value, out decimal result)
        {
            switch (value)
            {
                case int i: result = i; return true;
                case long l: result = l; return true;
                case decimal d: result = d; return true;
                case double dbl:
                    result = Convert.ToDecimal(dbl, CultureInfo.InvariantCulture); return true;
                case string s:
                    return decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out result);
                default:
                    result = 0; return false;
            }
        }
    }

    internal static class RollupValidationResultExtensions
    {
        public static RollupValidationResult WithWarnings(this RollupValidationResult target, IEnumerable<CalcValidationIssue> warnings)
        {
            foreach (var w in warnings) target.Warnings.Add(w);
            return target;
        }
    }
}
