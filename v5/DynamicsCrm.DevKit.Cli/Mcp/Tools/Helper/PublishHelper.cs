using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
public static class PublishHelper
    {
        private static readonly AsyncLocal<bool> SuppressPublishFlag = new();

        public static bool IsPublishSuppressed => SuppressPublishFlag.Value;

        internal const string Skipped = "Publish skipped (publish=false).";

        // A false return can mean either an intentional skip or an SDK failure.
        internal static bool Failed(bool published) => !published && !IsPublishSuppressed;

        internal static string Status(bool published, string success) =>
            Failed(published) ? success + "_publish_failed" : success;

        internal static string Suffix(bool published) => published ? " and published."
            : IsPublishSuppressed ? ". " + Skipped : ". Publishing failed.";

        public static IDisposable SuppressPublish()
        {
            var previous = SuppressPublishFlag.Value;
            SuppressPublishFlag.Value = true;
            return new PublishSuppressionScope(previous);
        }

        private sealed class PublishSuppressionScope(bool previous) : IDisposable
        {
            public void Dispose() => SuppressPublishFlag.Value = previous;
        }

        public static bool PublishEntities(McpExecutionContext context, IOrganizationService orgService, IEnumerable<string> entityNames, int waitSeconds = 5) =>
            PublishEntities(context, orgService, entityNames, waitSeconds, null);

        private static bool PublishEntities(McpExecutionContext context, IOrganizationService orgService, IEnumerable<string> entityNames, int waitSeconds, TablePublishGuard.Approval approval)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (orgService == null)
                throw new ArgumentNullException(nameof(orgService));
            if (IsPublishSuppressed)
                return false;

            var entities = entityNames?.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            if (entities == null || entities.Count == 0)
                return true;

            var entityXml = string.Join(string.Empty, entities.Select(n => $"<entity>{SecurityElement.Escape(n)}</entity>"));
            var parameterXml = $"<importexportxml><entities>{entityXml}</entities></importexportxml>";

            try
            {
                var label = entities.Count == 1 ? $"table '{entities[0]}'" : $"{entities.Count} tables";
                ExecutePublishAndWait(
                    context,
                    orgService,
                    new PublishXmlRequest { ParameterXml = parameterXml },
                    $"PublishXmlRequest entities={string.Join(",", entities)}",
                    label,
                    waitSeconds, approval);
                return true;
            }
            catch (TablePublishGuard.BlockedException) when (approval != null) { throw; }
            catch (OperationCanceledException) when (approval != null) { throw; }
            catch
            {
                return false;
            }
        }

        internal static bool PublishApprovedTable(McpExecutionContext context, IOrganizationService orgService,
            string name, TablePublishGuard.Approval approval) => PublishEntities(context, orgService, [name], 5, approval);

        public static bool PublishEntity(McpExecutionContext context, IOrganizationService orgService, string entityName, int waitSeconds = 5)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                throw new ArgumentException("Entity name is required.", nameof(entityName));

            return PublishEntities(context, orgService, new[] { entityName }, waitSeconds);
        }

        public static bool PublishEntityRibbon(McpExecutionContext context, IOrganizationService orgService, string entityName, int waitSeconds = 5)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (orgService == null) throw new ArgumentNullException(nameof(orgService));
            if (string.IsNullOrWhiteSpace(entityName))
                throw new ArgumentException("Entity name is required.", nameof(entityName));
            if (IsPublishSuppressed)
                return false;

            var parameterXml =
                $"<importexportxml><entities><entity>{SecurityElement.Escape(entityName)}</entity></entities><ribbons><ribbon></ribbon></ribbons></importexportxml>";

            try
            {
                ExecutePublishAndWait(
                    context,
                    orgService,
                    new PublishXmlRequest { ParameterXml = parameterXml },
                    $"PublishXmlRequest entity+ribbon={entityName}",
                    $"table '{entityName}' ribbon",
                    waitSeconds);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool PublishOptionSets(McpExecutionContext context, IOrganizationService orgService, IEnumerable<string> optionSetNames, int waitSeconds = 3)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (orgService == null)
                throw new ArgumentNullException(nameof(orgService));
            if (IsPublishSuppressed)
                return false;

            var optionSets = optionSetNames?.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            if (optionSets == null || optionSets.Count == 0)
                return true;

            var optionSetXml = string.Join(string.Empty, optionSets.Select(n => $"<optionset>{SecurityElement.Escape(n)}</optionset>"));
            var parameterXml = $"<importexportxml><optionsets>{optionSetXml}</optionsets></importexportxml>";

            try
            {
                var label = optionSets.Count == 1 ? $"choice '{optionSets[0]}'" : $"{optionSets.Count} choices";
                ExecutePublishAndWait(
                    context,
                    orgService,
                    new PublishXmlRequest { ParameterXml = parameterXml },
                    $"PublishXmlRequest optionsets={string.Join(",", optionSets)}",
                    label,
                    waitSeconds);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool PublishOptionSet(McpExecutionContext context, IOrganizationService orgService, string optionSetName, int waitSeconds = 3)
        {
            if (string.IsNullOrWhiteSpace(optionSetName))
                throw new ArgumentException("Option set name is required.", nameof(optionSetName));

            return PublishOptionSets(context, orgService, new[] { optionSetName }, waitSeconds);
        }

        public static bool PublishWebResources(McpExecutionContext context, IOrganizationService orgService, IEnumerable<Guid> webResourceIds, int waitSeconds = 3)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (orgService == null) throw new ArgumentNullException(nameof(orgService));
            if (IsPublishSuppressed)
                return false;

            var ids = webResourceIds?.Where(id => id != Guid.Empty).Distinct().ToList();
            if (ids == null || ids.Count == 0)
                return true;

            var xml = string.Join(string.Empty, ids.Select(id => $"<webresource>{id:D}</webresource>"));
            var parameterXml = $"<importexportxml><webresources>{xml}</webresources></importexportxml>";

            try
            {
                var label = ids.Count == 1 ? "web resource" : $"{ids.Count} web resources";
                ExecutePublishAndWait(
                    context,
                    orgService,
                    new PublishXmlRequest { ParameterXml = parameterXml },
                    $"PublishWebResources {string.Join(",", ids)}",
                    label,
                    waitSeconds);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool PublishWebResource(McpExecutionContext context, IOrganizationService orgService, Guid webResourceId, int waitSeconds = 3)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (orgService == null) throw new ArgumentNullException(nameof(orgService));
            if (webResourceId == Guid.Empty)
                throw new ArgumentException("Webresource id is required.", nameof(webResourceId));

            return PublishWebResources(context, orgService, new[] { webResourceId }, waitSeconds);
        }

        public static bool PublishAppModules(McpExecutionContext context, IOrganizationService orgService, IEnumerable<Guid> appModuleIds, int waitSeconds = 5)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (orgService == null) throw new ArgumentNullException(nameof(orgService));
            if (IsPublishSuppressed)
                return false;

            var ids = appModuleIds?.Where(id => id != Guid.Empty).Distinct().ToList();
            if (ids == null || ids.Count == 0)
                return true;

            var xml = string.Join(string.Empty, ids.Select(id => $"<appmodule>{id:D}</appmodule>"));
            var parameterXml = $"<importexportxml><appmodules>{xml}</appmodules></importexportxml>";

            try
            {
                var label = ids.Count == 1 ? "model-driven app" : $"{ids.Count} model-driven apps";
                ExecutePublishAndWait(
                    context,
                    orgService,
                    new PublishXmlRequest { ParameterXml = parameterXml },
                    $"PublishAppModules {string.Join(",", ids)}",
                    label,
                    waitSeconds);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool PublishAppModule(McpExecutionContext context, IOrganizationService orgService, Guid appModuleId, int waitSeconds = 5)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (orgService == null) throw new ArgumentNullException(nameof(orgService));
            if (appModuleId == Guid.Empty)
                throw new ArgumentException("App module id is required.", nameof(appModuleId));

            return PublishAppModules(context, orgService, new[] { appModuleId }, waitSeconds);
        }

        public static bool PublishRibbon(McpExecutionContext context, IOrganizationService orgService, int waitSeconds = 5)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (orgService == null) throw new ArgumentNullException(nameof(orgService));
            if (IsPublishSuppressed)
                return false;

            try
            {
                ExecutePublishAndWait(
                    context,
                    orgService,
                    new PublishXmlRequest
                    {
                        ParameterXml = "<importexportxml><ribbons><ribbon></ribbon></ribbons></importexportxml>"
                    },
                    "PublishRibbon",
                    "application ribbon",
                    waitSeconds);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool PublishDashboards(McpExecutionContext context, IOrganizationService orgService, IEnumerable<Guid> dashboardIds, int waitSeconds = 5)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (orgService == null) throw new ArgumentNullException(nameof(orgService));
            if (IsPublishSuppressed)
                return false;

            var ids = dashboardIds?.Where(id => id != Guid.Empty).Distinct().ToList();
            if (ids == null || ids.Count == 0)
                return true;

            var dashXml = string.Join(string.Empty, ids.Select(id => $"<dashboard>{id:D}</dashboard>"));
            var parameterXml = $"<importexportxml><dashboards>{dashXml}</dashboards></importexportxml>";

            try
            {
                var label = ids.Count == 1 ? "dashboard" : $"{ids.Count} dashboards";
                ExecutePublishAndWait(
                    context,
                    orgService,
                    new PublishXmlRequest { ParameterXml = parameterXml },
                    $"PublishDashboards {string.Join(",", ids)}",
                    label,
                    waitSeconds);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool PublishDashboard(McpExecutionContext context, IOrganizationService orgService, Guid dashboardId, int waitSeconds = 5)
        {
            if (dashboardId == Guid.Empty)
                throw new ArgumentException("Dashboard id is required.", nameof(dashboardId));

            return PublishDashboards(context, orgService, new[] { dashboardId }, waitSeconds);
        }

        public static bool PublishSiteMap(McpExecutionContext context, IOrganizationService orgService, int waitSeconds = 5)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (orgService == null) throw new ArgumentNullException(nameof(orgService));
            if (IsPublishSuppressed)
                return false;

            try
            {
                ExecutePublishAndWait(
                    context,
                    orgService,
                    new PublishXmlRequest
                    {
                        ParameterXml = "<importexportxml><sitemaps><sitemap></sitemap></sitemaps></importexportxml>"
                    },
                    "PublishSiteMap",
                    "sitemap",
                    waitSeconds);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool PublishTargeted(McpExecutionContext context, IOrganizationService orgService, PublishTargetedPayload payload, int waitSeconds = 5) =>
            PublishTargeted(context, orgService, payload, waitSeconds, null);

        internal static bool PublishTargeted(McpExecutionContext context, IOrganizationService orgService, PublishTargetedPayload payload, int waitSeconds, TablePublishGuard.Approval approval)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (orgService == null) throw new ArgumentNullException(nameof(orgService));
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (IsPublishSuppressed)
                return false;

            var parameterXml = BuildTargetedXml(payload);
            if (parameterXml == null)
                return true;

            try
            {
                ExecutePublishAndWait(
                    context,
                    orgService,
                    new PublishXmlRequest { ParameterXml = parameterXml },
                    "PublishXmlRequest (targeted)",
                    "targeted customizations",
                    waitSeconds, approval);
                return true;
            }
            catch (TablePublishGuard.BlockedException) when (approval != null) { throw; }
            catch (OperationCanceledException) when (approval != null) { throw; }
            catch
            {
                return false;
            }
        }

        private static string BuildTargetedXml(PublishTargetedPayload p)
        {
            var entities = p.EntityNames?.Where(n => !string.IsNullOrWhiteSpace(n)).ToList() ?? new List<string>();
            var appModules = p.AppModuleIds?.Where(id => id != Guid.Empty).Distinct().ToList() ?? new List<Guid>();
            var optionSets = p.OptionSetNames?.Where(n => !string.IsNullOrWhiteSpace(n)).ToList() ?? new List<string>();
            var dashboards = p.DashboardIds?.Where(id => id != Guid.Empty).Distinct().ToList() ?? new List<Guid>();
            var webResources = p.WebResourceIds?.Where(id => id != Guid.Empty).Distinct().ToList() ?? new List<Guid>();
            var siteMapId = p.SiteMapId.GetValueOrDefault();

            var hasAny = entities.Count > 0 || appModules.Count > 0 || optionSets.Count > 0
                || p.IncludeGlobalOptionSets || dashboards.Count > 0
                || webResources.Count > 0 || p.IncludeRibbons || p.IncludeSiteMap || siteMapId != Guid.Empty;

            if (!hasAny)
                return null;

            var sb = new StringBuilder();
            sb.Append("<importexportxml>");

            sb.Append("<entities>");
            foreach (var e in entities) sb.Append($"<entity>{SecurityElement.Escape(e)}</entity>");
            sb.Append("</entities>");

            if (appModules.Count > 0)
            {
                sb.Append("<appmodules>");
                foreach (var id in appModules) sb.Append($"<appmodule>{id:D}</appmodule>");
                sb.Append("</appmodules>");
            }

            if (optionSets.Count > 0)
            {
                sb.Append("<optionsets>");
                foreach (var n in optionSets) sb.Append($"<optionset>{SecurityElement.Escape(n)}</optionset>");
                sb.Append("</optionsets>");
            }
            else if (p.IncludeGlobalOptionSets)
            {
                sb.Append("<optionsets><optionset>all</optionset></optionsets>");
            }
            else
            {
                sb.Append("<optionsets />");
            }

            if (p.IncludeRibbons)
                sb.Append("<ribbons><ribbon /></ribbons>");

            if (dashboards.Count > 0)
            {
                sb.Append("<dashboards>");
                foreach (var id in dashboards) sb.Append($"<dashboard>{id:D}</dashboard>");
                sb.Append("</dashboards>");
            }

            if (webResources.Count > 0)
            {
                sb.Append("<webresources>");
                foreach (var id in webResources) sb.Append($"<webresource>{id:D}</webresource>");
                sb.Append("</webresources>");
            }

            if (siteMapId != Guid.Empty)
                sb.Append($"<sitemaps><sitemap>{siteMapId:D}</sitemap></sitemaps>");
            else
                sb.Append(p.IncludeSiteMap ? "<sitemaps><sitemap /></sitemaps>" : "<sitemaps />");

            sb.Append("</importexportxml>");
            return sb.ToString();
        }

        public static Guid PublishAllAsync(McpExecutionContext context, IOrganizationService orgService) =>
            PublishAllAsync(context, orgService, null);

        internal static Guid PublishAllAsync(McpExecutionContext context, IOrganizationService orgService, TablePublishGuard.Approval approval)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (orgService == null) throw new ArgumentNullException(nameof(orgService));
            if (IsPublishSuppressed)
                return Guid.Empty;

            context.AssertMutationAllowed("PublishAllXmlAsyncRequest");
            var request = new PublishAllXmlAsyncRequest();
            TablePublishGuard.Validate(orgService, request, approval);
            var response = (PublishAllXmlAsyncResponse)orgService.Execute(request);
            return response.AsyncOperationId;
        }

        public static bool PublishAllXml(McpExecutionContext context, IOrganizationService orgService, int waitSeconds = 20)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (orgService == null) throw new ArgumentNullException(nameof(orgService));
            if (IsPublishSuppressed)
                return false;

            try
            {
                ExecutePublishAndWait(
                    context,
                    orgService,
                    new PublishAllXmlRequest(),
                    "PublishAllXmlRequest",
                    "all customizations",
                    waitSeconds);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void ExecutePublishAndWait(
            McpExecutionContext context,
            IOrganizationService orgService,
            OrganizationRequest request,
            string assertionOperation,
            string progressLabel,
            int waitSeconds,
            TablePublishGuard.Approval approval = null)
        {
            context.AssertMutationAllowed(assertionOperation);

            var reporter = McpProgressContext.Current;
            if (!reporter.IsEnabled)
            {
                TablePublishGuard.Validate(orgService, request, approval);
                orgService.Execute(request);
                MetadataOperationWaitHelper.WaitAfterMutation(waitSeconds);
                return;
            }

            reporter.Report(10, 100, $"Publishing {progressLabel}...", force: true);
            using (reporter.StartHeartbeat($"Publishing {progressLabel}", 25, 100))
            {
                TablePublishGuard.Validate(orgService, request, approval);
                orgService.Execute(request);
            }

            if (waitSeconds > 0)
            {
                MetadataOperationWaitHelper.WaitAfterMutation(
                    waitSeconds,
                    $"Waiting for {progressLabel} publish propagation",
                    reporter.CreateSubScope(50, 95));
            }

            reporter.Report(100, 100, $"Published {progressLabel}.", force: true);
        }
    }
}
