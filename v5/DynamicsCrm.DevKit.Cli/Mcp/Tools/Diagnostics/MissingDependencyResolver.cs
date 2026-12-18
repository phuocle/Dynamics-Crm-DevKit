#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Metadata.Query;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics
{
    internal sealed record ResolvedComponentInfo(
        string? DisplayName,
        string? SchemaName,
        bool? IsManaged);

    internal sealed class MissingDependencyContext
    {
        internal IReadOnlyDictionary<int, ComponentDefinition>? Definitions { get; init; }
        internal IReadOnlyDictionary<(int Type, Guid Id), ResolvedComponentInfo> Components { get; init; }
            = new Dictionary<(int, Guid), ResolvedComponentInfo>();
        internal IReadOnlyDictionary<Guid, bool> BaseSolutionManaged { get; init; }
            = new Dictionary<Guid, bool>();

        internal string? ResolveTypeName(Entity row, string typeAttribute, int? typeCode)
        {
            if (typeCode is not int code || code <= 0)
                return null;
            if (row.FormattedValues.TryGetValue(typeAttribute, out var formatted) && !string.IsNullOrWhiteSpace(formatted))
                return formatted;

            var apiName = GetSolutionComponentsTool.GetComponentApiName(code, Definitions);
            if (!string.Equals(apiName, code.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                return apiName;

            return code == 183 ? "EntityDataSource" : null;
        }

        internal ResolvedComponentInfo? GetComponent(int? typeCode, Guid? objectId)
        {
            if (typeCode is not int code || code <= 0 || objectId is not Guid id || id == Guid.Empty)
                return null;
            return Components.TryGetValue((code, id), out var info) ? info : null;
        }

        internal bool? GetBaseSolutionManaged(Entity row, string solutionIdAttribute)
        {
            var solId = row.GetAttributeValue<Guid?>(solutionIdAttribute);
            if (solId is not Guid id || id == Guid.Empty)
                return null;
            return BaseSolutionManaged.TryGetValue(id, out var isManaged) ? isManaged : null;
        }
    }

    internal static class MissingDependencyResolver
    {
        private const int EntityDataSourceComponentType = 183;

        internal static MissingDependencyContext Resolve(IOrganizationService orgService, IReadOnlyList<Entity> rows)
        {
            if (rows.Count == 0)
                return new MissingDependencyContext();

            var byType = new Dictionary<int, HashSet<Guid>>();
            var baseSolutionIds = new HashSet<Guid>();
            var needsDefinitions = false;

            foreach (var row in rows)
            {
                CollectSide(row, "required", byType, ref needsDefinitions);
                CollectSide(row, "dependent", byType, ref needsDefinitions);

                var reqBaseSol = row.GetAttributeValue<Guid?>("requiredcomponentbasesolutionid");
                if (reqBaseSol is Guid solId && solId != Guid.Empty)
                    baseSolutionIds.Add(solId);
            }

            IReadOnlyDictionary<int, ComponentDefinition>? definitions = null;
            if (needsDefinitions)
            {
                try
                {
                    definitions = SolutionComponentDefinitions.Get(orgService);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Best-effort: leave definitions null when solutioncomponentdefinition is unavailable.
                }
            }

            var resolved = new Dictionary<(int, Guid), ResolvedComponentInfo>();
            ResolveMetadataTypes(orgService, byType, resolved);
            ResolveEntityBackedTypes(orgService, byType, definitions, resolved);

            var baseSolutionManaged = ResolveBaseSolutions(orgService, baseSolutionIds);

            return new MissingDependencyContext
            {
                Definitions = definitions,
                Components = resolved,
                BaseSolutionManaged = baseSolutionManaged
            };
        }

        private static void CollectSide(
            Entity row,
            string side,
            Dictionary<int, HashSet<Guid>> byType,
            ref bool needsDefinitions)
        {
            var type = row.GetAttributeValue<OptionSetValue>(side + "componenttype")?.Value;
            if (type is not int code || code <= 0)
                return;

            if (!SolutionComponentDefinitions.FixedTypeNames.ContainsKey(code))
                needsDefinitions = true;

            var id = row.GetAttributeValue<Guid?>(side + "componentobjectid");
            if (id is Guid objId && objId != Guid.Empty)
            {
                if (!byType.TryGetValue(code, out var set))
                {
                    set = [];
                    byType[code] = set;
                }
                set.Add(objId);
            }
        }

        private static void ResolveMetadataTypes(
            IOrganizationService orgService,
            Dictionary<int, HashSet<Guid>> byType,
            Dictionary<(int, Guid), ResolvedComponentInfo> resolved)
        {
            if (byType.TryGetValue(1, out var entityIds) && entityIds.Count > 0)
                ResolveEntityMetadata(orgService, entityIds, resolved);

            if (byType.TryGetValue(2, out var attrIds) && attrIds.Count > 0)
                ResolveAttributeMetadata(orgService, attrIds, resolved);

            var relIds = new HashSet<Guid>();
            if (byType.TryGetValue(3, out var type3)) relIds.UnionWith(type3);
            if (byType.TryGetValue(10, out var type10)) relIds.UnionWith(type10);
            if (relIds.Count > 0)
                ResolveRelationshipMetadata(orgService, relIds, byType, resolved);

            if (byType.TryGetValue(9, out var optionSetIds) && optionSetIds.Count > 0)
                ResolveOptionSetMetadata(orgService, optionSetIds, resolved);
        }

        private static void ResolveEntityMetadata(
            IOrganizationService orgService,
            HashSet<Guid> ids,
            Dictionary<(int, Guid), ResolvedComponentInfo> resolved)
        {
            try
            {
                var query = new EntityQueryExpression
                {
                    Criteria = new MetadataFilterExpression(LogicalOperator.Or),
                    Properties = new MetadataPropertiesExpression("MetadataId", "LogicalName", "SchemaName", "DisplayName", "IsManaged")
                };
                foreach (var id in ids)
                    query.Criteria.Conditions.Add(new MetadataConditionExpression("MetadataId", MetadataConditionOperator.Equals, id));

                if (orgService.Execute(new RetrieveMetadataChangesRequest { Query = query }) is not RetrieveMetadataChangesResponse resp)
                    return;

                foreach (var em in resp.EntityMetadata ?? [])
                {
                    if (em.MetadataId is Guid id && ids.Contains(id))
                    {
                        var display = FirstLabel(em.DisplayName);
                        var schema = NullIfWhiteSpace(em.LogicalName) ?? NullIfWhiteSpace(em.SchemaName);
                        resolved.TryAdd((1, id), new ResolvedComponentInfo(display, schema, em.IsManaged));
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Best-effort metadata lookup.
            }
        }

        private static void ResolveAttributeMetadata(
            IOrganizationService orgService,
            HashSet<Guid> ids,
            Dictionary<(int, Guid), ResolvedComponentInfo> resolved)
        {
            try
            {
                var query = new EntityQueryExpression
                {
                    Properties = new MetadataPropertiesExpression("MetadataId", "LogicalName", "Attributes"),
                    AttributeQuery = new AttributeQueryExpression
                    {
                        Criteria = new MetadataFilterExpression(LogicalOperator.Or),
                        Properties = new MetadataPropertiesExpression("MetadataId", "LogicalName", "SchemaName", "DisplayName", "IsManaged")
                    }
                };
                foreach (var id in ids)
                    query.AttributeQuery.Criteria.Conditions.Add(new MetadataConditionExpression("MetadataId", MetadataConditionOperator.Equals, id));

                if (orgService.Execute(new RetrieveMetadataChangesRequest { Query = query }) is not RetrieveMetadataChangesResponse resp)
                    return;

                foreach (var em in resp.EntityMetadata ?? [])
                {
                    foreach (var attr in em.Attributes ?? [])
                    {
                        if (attr.MetadataId is Guid id && ids.Contains(id))
                        {
                            var attrName = NullIfWhiteSpace(attr.LogicalName) ?? NullIfWhiteSpace(attr.SchemaName);
                            var schema = !string.IsNullOrWhiteSpace(em.LogicalName) && attrName != null
                                ? $"{em.LogicalName}.{attrName}"
                                : attrName;
                            var display = FirstLabel(attr.DisplayName);
                            resolved.TryAdd((2, id), new ResolvedComponentInfo(display, schema, attr.IsManaged));
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Best-effort metadata lookup.
            }
        }

        private static void ResolveRelationshipMetadata(
            IOrganizationService orgService,
            HashSet<Guid> ids,
            Dictionary<int, HashSet<Guid>> byType,
            Dictionary<(int, Guid), ResolvedComponentInfo> resolved)
        {
            try
            {
                var query = new EntityQueryExpression
                {
                    Properties = new MetadataPropertiesExpression("MetadataId", "OneToManyRelationships", "ManyToManyRelationships"),
                    RelationshipQuery = new RelationshipQueryExpression
                    {
                        Criteria = new MetadataFilterExpression(LogicalOperator.Or),
                        Properties = new MetadataPropertiesExpression("MetadataId", "SchemaName", "IsManaged")
                    }
                };
                foreach (var id in ids)
                    query.RelationshipQuery.Criteria.Conditions.Add(new MetadataConditionExpression("MetadataId", MetadataConditionOperator.Equals, id));

                if (orgService.Execute(new RetrieveMetadataChangesRequest { Query = query }) is not RetrieveMetadataChangesResponse resp)
                    return;

                void AddRel(RelationshipMetadataBase rel)
                {
                    if (rel.MetadataId is not Guid id || !ids.Contains(id)) return;
                    var info = new ResolvedComponentInfo(null, NullIfWhiteSpace(rel.SchemaName), rel.IsManaged);
                    if (byType.TryGetValue(3, out var s3) && s3.Contains(id)) resolved.TryAdd((3, id), info);
                    if (byType.TryGetValue(10, out var s10) && s10.Contains(id)) resolved.TryAdd((10, id), info);
                }

                foreach (var em in resp.EntityMetadata ?? [])
                {
                    foreach (var rel in em.OneToManyRelationships ?? []) AddRel(rel);
                    foreach (var rel in em.ManyToManyRelationships ?? []) AddRel(rel);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Best-effort metadata lookup.
            }
        }

        private static void ResolveOptionSetMetadata(
            IOrganizationService orgService,
            HashSet<Guid> ids,
            Dictionary<(int, Guid), ResolvedComponentInfo> resolved)
        {
            try
            {
                OptionSetMetadataBase?[] optionSets;
                if (ids.Count == 1)
                {
                    var onlyId = ids.First();
                    if (orgService.Execute(new RetrieveOptionSetRequest { MetadataId = onlyId, RetrieveAsIfPublished = true })
                        is not RetrieveOptionSetResponse resp)
                        return;
                    optionSets = [resp.OptionSetMetadata];
                }
                else
                {
                    if (orgService.Execute(new RetrieveAllOptionSetsRequest { RetrieveAsIfPublished = true })
                        is not RetrieveAllOptionSetsResponse resp)
                        return;
                    optionSets = resp.OptionSetMetadata ?? [];
                }

                foreach (var os in optionSets)
                {
                    if (os?.MetadataId is Guid id && ids.Contains(id))
                        resolved.TryAdd((9, id), new ResolvedComponentInfo(FirstLabel(os.DisplayName), NullIfWhiteSpace(os.Name), os.IsManaged));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Best-effort metadata lookup.
            }
        }

        private static void ResolveEntityBackedTypes(
            IOrganizationService orgService,
            Dictionary<int, HashSet<Guid>> byType,
            IReadOnlyDictionary<int, ComponentDefinition>? definitions,
            Dictionary<(int, Guid), ResolvedComponentInfo> resolved)
        {
            BatchResolve(orgService, byType, resolved, 20, "role", "roleid", ["name"], e => S(e, "name"), e => S(e, "name"));
            BatchResolve(orgService, byType, resolved, 24, "systemform", "formid", ["name", "objecttypecode"], e => Combine(S(e, "objecttypecode"), S(e, "name"), " / "), e => S(e, "name"));
            BatchResolve(orgService, byType, resolved, 26, "savedquery", "savedqueryid", ["name", "returnedtypecode"], e => Combine(S(e, "returnedtypecode"), S(e, "name"), " / "), e => S(e, "name"));
            BatchResolve(orgService, byType, resolved, 29, "workflow", "workflowid", ["name", "uniquename"], e => S(e, "name"), e => S(e, "uniquename") ?? S(e, "name"));
            BatchResolve(orgService, byType, resolved, 31, "report", "reportid", ["name"], e => S(e, "name"), null);
            BatchResolve(orgService, byType, resolved, 36, "template", "templateid", ["title"], e => S(e, "title"), null);
            BatchResolve(orgService, byType, resolved, 44, "duplicaterule", "duplicateruleid", ["name"], e => S(e, "name"), null);
            BatchResolve(orgService, byType, resolved, 59, "savedqueryvisualization", "savedqueryvisualizationid", ["name", "primaryentitytypecode"], e => Combine(S(e, "primaryentitytypecode"), S(e, "name"), " / "), e => S(e, "name"));
            BatchResolve(orgService, byType, resolved, 60, "systemform", "formid", ["name", "objecttypecode"], e => Combine(S(e, "objecttypecode"), S(e, "name"), " / "), e => S(e, "name"));
            BatchResolve(orgService, byType, resolved, 61, "webresource", "webresourceid", ["displayname", "name"], e => S(e, "displayname"), e => S(e, "name"));
            BatchResolve(orgService, byType, resolved, 62, "sitemap", "sitemapid", ["sitemapname", "sitemapnameunique"], e => S(e, "sitemapname"), e => S(e, "sitemapnameunique"));
            BatchResolve(orgService, byType, resolved, 63, "connectionrole", "connectionroleid", ["name"], e => S(e, "name"), null);
            BatchResolve(orgService, byType, resolved, 66, "customcontrol", "customcontrolid", ["name"], e => S(e, "name"), e => S(e, "name"));
            BatchResolve(orgService, byType, resolved, 70, "fieldsecurityprofile", "fieldsecurityprofileid", ["name"], e => S(e, "name"), e => S(e, "name"));
            BatchResolve(orgService, byType, resolved, 71, "fieldpermission", "fieldpermissionid", ["entityname", "attributelogicalname"], e => Combine(S(e, "entityname"), S(e, "attributelogicalname"), "."), e => Combine(S(e, "entityname"), S(e, "attributelogicalname"), "."));
            BatchResolve(orgService, byType, resolved, 80, "appmodule", "appmoduleid", ["name", "uniquename"], e => S(e, "name"), e => S(e, "uniquename"));
            BatchResolve(orgService, byType, resolved, 90, "plugintype", "plugintypeid", ["friendlyname", "typename"], e => S(e, "friendlyname"), e => S(e, "typename"));
            BatchResolve(orgService, byType, resolved, 91, "pluginassembly", "pluginassemblyid", ["name"], e => S(e, "name"), e => S(e, "name"));
            BatchResolve(orgService, byType, resolved, 92, "sdkmessageprocessingstep", "sdkmessageprocessingstepid", ["name"], e => S(e, "name"), e => S(e, "name"));
            BatchResolve(orgService, byType, resolved, 93, "sdkmessageprocessingstepimage", "sdkmessageprocessingstepimageid", ["name"], e => S(e, "name"), e => S(e, "name"));
            BatchResolve(orgService, byType, resolved, 95, "serviceendpoint", "serviceendpointid", ["name"], e => S(e, "name"), e => S(e, "name"));
            BatchResolve(orgService, byType, resolved, 150, "routingrule", "routingruleid", ["name"], e => S(e, "name"), null);
            BatchResolve(orgService, byType, resolved, 152, "sla", "slaid", ["name"], e => S(e, "name"), null);
            BatchResolve(orgService, byType, resolved, 300, "canvasapp", "canvasappid", ["displayname", "name"], e => S(e, "displayname"), e => S(e, "name"));
            BatchResolve(orgService, byType, resolved, 380, "environmentvariabledefinition", "environmentvariabledefinitionid", ["displayname", "schemaname"], e => S(e, "displayname"), e => S(e, "schemaname"));

            if (byType.TryGetValue(381, out var envVarValueIds) && envVarValueIds.Count > 0)
                ResolveEnvironmentVariableValues(orgService, envVarValueIds, resolved);

            foreach (var typeId in byType.Keys)
            {
                if (SolutionComponentDefinitions.FixedTypeNames.ContainsKey(typeId))
                    continue;

                var primaryEntity = definitions?.GetValueOrDefault(typeId)?.PrimaryEntityName;
                if (string.IsNullOrWhiteSpace(primaryEntity) && typeId == EntityDataSourceComponentType)
                    primaryEntity = "entitydatasource";
                if (string.IsNullOrWhiteSpace(primaryEntity))
                    continue;

                switch (primaryEntity)
                {
                    case "entitydatasource":
                        BatchResolve(orgService, byType, resolved, typeId, "entitydatasource", "entitydatasourceid", ["name", "entityname"], e => S(e, "name"), e => S(e, "entityname") ?? S(e, "name"));
                        break;
                    case "customapi" or "customapirequestparameter" or "customapiresponseproperty":
                        BatchResolve(orgService, byType, resolved, typeId, primaryEntity, primaryEntity + "id", ["displayname", "name", "uniquename"], e => S(e, "displayname") ?? S(e, "name"), e => S(e, "uniquename") ?? S(e, "name"));
                        break;
                    case "connectionreference":
                        BatchResolve(orgService, byType, resolved, typeId, primaryEntity, "connectionreferenceid", ["connectionreferencedisplayname", "connectionreferencelogicalname"], e => S(e, "connectionreferencedisplayname"), e => S(e, "connectionreferencelogicalname"));
                        break;
                    case "appaction":
                        BatchResolve(orgService, byType, resolved, typeId, primaryEntity, "appactionid", ["name", "uniquename"], e => S(e, "name"), e => S(e, "uniquename"));
                        break;
                    case "pluginpackage":
                        BatchResolve(orgService, byType, resolved, typeId, primaryEntity, "pluginpackageid", ["name", "uniquename"], e => S(e, "name"), e => S(e, "uniquename"));
                        break;
                    default:
                        BatchResolve(orgService, byType, resolved, typeId, primaryEntity, primaryEntity + "id", ["name"], e => S(e, "name"), null);
                        break;
                }
            }
        }

        private static void BatchResolve(
            IOrganizationService orgService,
            Dictionary<int, HashSet<Guid>> byType,
            Dictionary<(int, Guid), ResolvedComponentInfo> resolved,
            int typeId,
            string entityName,
            string pkAttribute,
            string[] columns,
            Func<Entity, string?>? displaySelector,
            Func<Entity, string?>? schemaSelector)
        {
            if (!byType.TryGetValue(typeId, out var idSet) || idSet.Count == 0)
                return;

            var ids = idSet.Cast<object>().ToArray();
            var entities = QueryWithOptionalIsManaged(orgService, entityName, pkAttribute, columns, ids);
            if (entities == null)
                return;

            foreach (var entity in entities)
            {
                if (entity.Id == Guid.Empty) continue;
                var display = NullIfWhiteSpace(displaySelector?.Invoke(entity));
                var schema = NullIfWhiteSpace(schemaSelector?.Invoke(entity));
                var isManaged = entity.GetAttributeValue<bool?>("ismanaged");
                resolved.TryAdd((typeId, entity.Id), new ResolvedComponentInfo(display, schema, isManaged));
            }
        }

        private static IEnumerable<Entity>? QueryWithOptionalIsManaged(
            IOrganizationService orgService,
            string entityName,
            string pkAttribute,
            string[] baseColumns,
            object[] ids)
        {
            try
            {
                var cols = new string[baseColumns.Length + 1];
                Array.Copy(baseColumns, cols, baseColumns.Length);
                cols[baseColumns.Length] = "ismanaged";
                return ExecuteInQuery(orgService, entityName, pkAttribute, cols, ids);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                try
                {
                    return ExecuteInQuery(orgService, entityName, pkAttribute, baseColumns, ids);
                }
                catch (Exception retryEx) when (retryEx is not OperationCanceledException)
                {
                    return null;
                }
            }
        }

        private static IEnumerable<Entity> ExecuteInQuery(
            IOrganizationService orgService,
            string entityName,
            string pkAttribute,
            string[] columns,
            object[] ids)
        {
            var query = new QueryExpression(entityName)
            {
                NoLock = true,
                ColumnSet = new ColumnSet(columns),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression(pkAttribute, ConditionOperator.In, ids) }
                }
            };
            return (IEnumerable<Entity>?)orgService.RetrieveMultiple(query)?.Entities ?? [];
        }

        // Never query or return environmentvariablevalue.value — it may contain secrets.
        private static void ResolveEnvironmentVariableValues(
            IOrganizationService orgService,
            HashSet<Guid> ids,
            Dictionary<(int, Guid), ResolvedComponentInfo> resolved)
        {
            try
            {
                var query = new QueryExpression("environmentvariablevalue")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("environmentvariablevalueid", "ismanaged"),
                    Criteria = new FilterExpression
                    {
                        Conditions = { new ConditionExpression("environmentvariablevalueid", ConditionOperator.In, ids.Cast<object>().ToArray()) }
                    }
                };
                var link = query.AddLink("environmentvariabledefinition", "environmentvariabledefinitionid", "environmentvariabledefinitionid", JoinOperator.LeftOuter);
                link.Columns = new ColumnSet("schemaname", "displayname");
                link.EntityAlias = "def";

                foreach (var e in (IEnumerable<Entity>?)orgService.RetrieveMultiple(query)?.Entities ?? [])
                {
                    if (e.Id == Guid.Empty) continue;
                    var display = NullIfWhiteSpace(e.GetAttributeValue<AliasedValue>("def.displayname")?.Value as string);
                    var schema = NullIfWhiteSpace(e.GetAttributeValue<AliasedValue>("def.schemaname")?.Value as string);
                    var isManaged = e.GetAttributeValue<bool?>("ismanaged");
                    resolved.TryAdd((381, e.Id), new ResolvedComponentInfo(display, schema, isManaged));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Best-effort lookup.
            }
        }

        private static Dictionary<Guid, bool> ResolveBaseSolutions(IOrganizationService orgService, HashSet<Guid> solutionIds)
        {
            var result = new Dictionary<Guid, bool>();
            if (solutionIds.Count == 0)
                return result;

            try
            {
                var query = new QueryExpression("solution")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("solutionid", "ismanaged"),
                    Criteria = new FilterExpression
                    {
                        Conditions = { new ConditionExpression("solutionid", ConditionOperator.In, solutionIds.Cast<object>().ToArray()) }
                    }
                };
                foreach (var sol in (IEnumerable<Entity>?)orgService.RetrieveMultiple(query)?.Entities ?? [])
                {
                    var isManaged = sol.GetAttributeValue<bool?>("ismanaged");
                    if (sol.Id != Guid.Empty && isManaged.HasValue)
                        result.TryAdd(sol.Id, isManaged.Value);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Best-effort lookup.
            }

            return result;
        }

        private static string? FirstLabel(Label? label) =>
            NullIfWhiteSpace(label?.UserLocalizedLabel?.Label)
            ?? NullIfWhiteSpace(label?.LocalizedLabels?.FirstOrDefault()?.Label);

        private static string? S(Entity e, string attr) =>
            e.Contains(attr) ? NullIfWhiteSpace(e[attr]?.ToString()) : null;

        private static string? Combine(string? left, string? right, string separator) =>
            left != null && right != null ? $"{left}{separator}{right}" : left ?? right;

        private static string? NullIfWhiteSpace(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
