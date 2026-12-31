using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    /// <summary>
    /// RetrieveUnpublishedMultiple returns the current version, including unchanged records.
    /// Do not merge a second published query: renamed, filtered or deleted rows could reappear.
    /// Never continue an edit from a published snapshot after a failed draft read.
    /// </summary>
    internal static class DraftReader
    {
        internal static EntityCollection Read(IOrganizationService orgService, QueryBase query)
        {
            if (query is QueryExpression { EntityName: "userquery" or "userqueryvisualization" })
                return orgService.RetrieveMultiple(query);

            var response = orgService.Execute(new RetrieveUnpublishedMultipleRequest { Query = query });
            if (response?.Results.TryGetValue("EntityCollection", out var rows) == true && rows is EntityCollection collection)
                return collection;
            throw new InvalidOperationException($"Cannot verify the current draft of {(query as QueryExpression)?.EntityName ?? "the component"}.");
        }

        internal static Entity ReadChart(IOrganizationService orgService, string table, Guid id, ColumnSet columns)
        {
            if (table == "userqueryvisualization")
                return orgService.Retrieve(table, id, columns);

            var response = orgService.Execute(new RetrieveUnpublishedRequest
            {
                Target = new EntityReference(table, id),
                ColumnSet = columns
            });
            if (response?.Results.TryGetValue("Entity", out var row) == true)
            {
                if (row == null) return null;
                if (row is Entity entity && entity.Id == id && entity.LogicalName == table) return entity;
            }
            throw new InvalidOperationException($"Cannot verify the current draft of {table} '{id:D}'.");
        }
    }
}
