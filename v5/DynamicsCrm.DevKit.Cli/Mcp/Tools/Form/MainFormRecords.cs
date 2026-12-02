#nullable enable
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Form
{
    internal static class MainFormRecords
    {
        internal const string ActivationState = "formactivationstate";
        internal const int Inactive = 0;
        internal const int Active = 1;

        internal static int? GetState(Entity form) => form.GetAttributeValue<OptionSetValue>(ActivationState)?.Value;

        internal static Dictionary<Guid, Entity> ReadTable(IOrganizationService orgService, string entity,
            bool unpublished, CancellationToken cancellationToken, params string[] additionalColumns) =>
            ReadTable(orgService, entity, unpublished, (int)DynamicsCrm.DevKit.Shared.FormType.Main, cancellationToken, additionalColumns);

        internal static Dictionary<Guid, Entity> ReadTable(IOrganizationService orgService, string entity,
            bool unpublished, int formType, CancellationToken cancellationToken, params string[] additionalColumns)
        {
            var query = new QueryExpression("systemform")
            {
                ColumnSet = new ColumnSet("name", "type", "formxml", "iscustomizable", ActivationState, "versionnumber"),
                PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
            };
            query.ColumnSet.AddColumns(additionalColumns);
            query.Criteria.AddCondition("objecttypecode", ConditionOperator.Equal, entity);
            query.Criteria.AddCondition("type", ConditionOperator.Equal, formType);
            query.AddOrder("formid", OrderType.Ascending);
            var forms = new Dictionary<Guid, Entity>();
            EntityCollection page;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                page = unpublished
                    ? ((RetrieveUnpublishedMultipleResponse)orgService.Execute(new RetrieveUnpublishedMultipleRequest { Query = query })).EntityCollection
                    : orgService.RetrieveMultiple(query);
                foreach (var form in page.Entities)
                    forms.Add(form.Id, form);
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            } while (page.MoreRecords);
            return forms;
        }

        internal static bool HasUnpublishedChanges(Dictionary<Guid, Entity> published, Dictionary<Guid, Entity> drafts)
        {
            if (published.Count != drafts.Count)
                return true;
            foreach (var (id, form) in published)
            {
                if (!drafts.TryGetValue(id, out var draft) || GetState(form) != GetState(draft) ||
                    !string.Equals(form.GetAttributeValue<string>("formxml"), draft.GetAttributeValue<string>("formxml"), StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
    }
}
