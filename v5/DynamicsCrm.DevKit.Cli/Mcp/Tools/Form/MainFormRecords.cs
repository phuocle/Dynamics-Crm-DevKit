#nullable enable
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Form
{
    internal static class MainFormRecords
    {
        internal const string ActivationState = "formactivationstate";
        internal const int Inactive = 0;
        internal const int Active = 1;
        internal const int ComponentStatePublished = 0;

        internal const int FormTypeMain = 2;
        internal const int FormTypePreview = 4;
        internal const int FormTypeMobile = 5;
        internal const int FormTypeQuickView = 6;
        internal const int FormTypeQuickCreate = 7;
        internal const int FormTypeDialog = 8;
        internal const int FormTypeCard = 11;
        internal const int FormTypeMainInteractive = 12;

        internal static bool IsWritableEntityFormType(int formType) =>
            formType is FormTypeMain or FormTypeQuickView or FormTypeQuickCreate or FormTypeCard;

        internal static bool IsReadOnlyEntityFormType(int formType) =>
            formType is FormTypePreview or FormTypeMobile or FormTypeMainInteractive;

        internal static string GetFormTypeName(int formType) => formType switch
        {
            0 => "Dashboard",
            FormTypeMain => "Main",
            FormTypePreview => "Preview",
            FormTypeMobile => "Mobile",
            FormTypeQuickView => "QuickView",
            FormTypeQuickCreate => "QuickCreate",
            FormTypeDialog => "Dialog",
            FormTypeCard => "Card",
            FormTypeMainInteractive => "MainInteractive",
            _ => $"Other({formType})"
        };

        internal static string GetFormKindLabel(int formType) => formType switch
        {
            FormTypeMain => "Main Form",
            FormTypeQuickView => "Quick View Form",
            FormTypeQuickCreate => "Quick Create Form",
            FormTypeCard => "Card Form",
            FormTypePreview => "Preview Form",
            FormTypeMobile => "Mobile Express Form",
            FormTypeMainInteractive => "Main Interactive Form",
            FormTypeDialog => "Dialog Form",
            _ => "System Form"
        };

        internal sealed record UnpublishedFormInfo(Guid formId, string name, string reason);

        internal static int? GetState(Entity form) => form.GetAttributeValue<OptionSetValue>(ActivationState)?.Value;

        internal static Dictionary<Guid, Entity> ReadTable(IOrganizationService orgService, string entity,
            bool unpublished, CancellationToken cancellationToken, params string[] additionalColumns) =>
            ReadTable(orgService, entity, unpublished, (int)DynamicsCrm.DevKit.Shared.FormType.Main, cancellationToken, additionalColumns);

        internal static Dictionary<Guid, Entity> ReadTable(IOrganizationService orgService, string entity,
            bool unpublished, int formType, CancellationToken cancellationToken, params string[] additionalColumns)
        {
            var query = new QueryExpression("systemform")
            {
                ColumnSet = new ColumnSet("name", "type", "formxml", "iscustomizable", ActivationState, "versionnumber", "componentstate"),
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

        internal static bool HasUnpublishedChanges(Dictionary<Guid, Entity> published, Dictionary<Guid, Entity> drafts) =>
            FindUnpublishedChanges(published, drafts).Count > 0;

        internal static List<UnpublishedFormInfo> FindUnpublishedChanges(Dictionary<Guid, Entity> published, Dictionary<Guid, Entity> drafts)
        {
            var issues = new List<UnpublishedFormInfo>();
            foreach (var (id, form) in published)
            {
                var name = form.GetAttributeValue<string>("name") ?? id.ToString("D");
                if (!drafts.TryGetValue(id, out var draft))
                {
                    issues.Add(new UnpublishedFormInfo(id, name, "missing_in_drafts"));
                    continue;
                }
                if (HasUnpublishedFormChange(form, draft, out var reason))
                    issues.Add(new UnpublishedFormInfo(id, name, reason));
            }
            foreach (var (id, draft) in drafts)
            {
                if (!published.ContainsKey(id))
                {
                    var name = draft.GetAttributeValue<string>("name") ?? id.ToString("D");
                    issues.Add(new UnpublishedFormInfo(id, name, "draft_only"));
                }
            }
            return issues;
        }

        internal static bool HasUnpublishedFormChange(Entity published, Entity? draft, out string reason)
        {
            if (draft == null)
            {
                reason = "missing_in_drafts";
                return true;
            }
            if (GetState(published) != GetState(draft))
            {
                reason = "state_mismatch";
                return true;
            }

            // When Dataverse's RetrieveUnpublished returns componentstate=0 (Published) with a
            // matching versionnumber, there is no unpublished draft row at all.
            var draftComponentState = draft.GetAttributeValue<OptionSetValue>("componentstate")?.Value;
            if (draftComponentState == ComponentStatePublished)
            {
                var pubVersion = FormSecurityRoles.GetFormRowVersion(published);
                var draftVersion = FormSecurityRoles.GetFormRowVersion(draft);
                if (pubVersion == null || draftVersion == null || string.Equals(pubVersion, draftVersion, StringComparison.Ordinal))
                {
                    reason = "";
                    return false;
                }
            }

            var publishedXml = published.GetAttributeValue<string>("formxml");
            var draftXml = draft.GetAttributeValue<string>("formxml");
            if (!CanonicalXmlEquals(publishedXml, draftXml))
            {
                reason = "formxml_differs";
                return true;
            }

            reason = "";
            return false;
        }

        internal static bool CanonicalXmlEquals(string? left, string? right)
        {
            if (string.Equals(left, right, StringComparison.Ordinal))
                return true;
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
                return string.IsNullOrWhiteSpace(left) && string.IsNullOrWhiteSpace(right);

            try
            {
                var leftRoot = XDocument.Parse(left, LoadOptions.None).Root;
                var rightRoot = XDocument.Parse(right, LoadOptions.None).Root;
                if (leftRoot == null || rightRoot == null)
                    return leftRoot == null && rightRoot == null;
                return XNode.DeepEquals(CanonicalizeElement(leftRoot), CanonicalizeElement(rightRoot));
            }
            catch (XmlException)
            {
                return false;
            }
        }

        private static XElement CanonicalizeElement(XElement element)
        {
            var attrs = element.Attributes()
                .OrderBy(a => a.Name.NamespaceName, StringComparer.Ordinal)
                .ThenBy(a => a.Name.LocalName, StringComparer.Ordinal)
                .Select(a => new XAttribute(a.Name, a.Value));

            var hasChildElements = element.HasElements;
            var children = new List<object>();
            foreach (var node in element.Nodes())
            {
                switch (node)
                {
                    case XElement child:
                        children.Add(CanonicalizeElement(child));
                        break;
                    case XCData cdata:
                        children.Add(new XCData(cdata.Value.Replace("\r\n", "\n")));
                        break;
                    case XText text:
                        if (!hasChildElements || !string.IsNullOrWhiteSpace(text.Value))
                            children.Add(new XText(text.Value.Replace("\r\n", "\n")));
                        break;
                }
            }

            return new XElement(element.Name, attrs.Cast<object>().Concat(children));
        }
    }
}
