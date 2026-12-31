using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Extensions;
using Pll.LiveMcpTest.Shared;
using System;
using System.Globalization;

namespace Pll.LiveMcpTest.Server
{
    [CrmPluginRegistration(
        "Update",
        pll_family_event.EntityLogicalName,
        StageEnum.PreOperation,
        ExecutionModeEnum.Synchronous,
        pll_family_event.Fields.pll_event_day + "," + pll_family_event.Fields.pll_event_month + "," + pll_family_event.Fields.pll_is_lunar,
        "Pll.LiveMcpTest.Server.PreFamilyEventUpdate",
        1,
        IsolationModeEnum.Sandbox,
        PluginType = PluginType.Plugin,
        Image1Name = "PreImage",
        Image1Alias = "PreImage",
        Image1Type = ImageTypeEnum.PreImage,
        Image1Attributes = pll_family_event.Fields.pll_event_day + "," + pll_family_event.Fields.pll_event_month + "," + pll_family_event.Fields.pll_is_lunar + "," + pll_family_event.Fields.pll_is_leap_month)]
    public class PreFamilyEventUpdate : IPlugin
    {
        public void Execute(IServiceProvider serviceProvider)
        {
            var context = serviceProvider.GetExecutionContext7();
            var tracing = (ITracingService)serviceProvider.GetService(typeof(ITracingService));
            if (!int.Equals(context.Stage, (int)StageEnum.PreOperation)) throw new InvalidPluginExecutionException("Stage does not equals PreOperation");
            if (!string.Equals(context.MessageName, "Update", StringComparison.OrdinalIgnoreCase)) throw new InvalidPluginExecutionException("MessageName does not equals Update");
            if (!string.Equals(context.PrimaryEntityName, pll_family_event.EntityLogicalName, StringComparison.OrdinalIgnoreCase)) throw new InvalidPluginExecutionException("PrimaryEntityName does not equals pll_family_event");
            if (!int.Equals(context.Mode, (int)ExecutionModeEnum.Synchronous)) throw new InvalidPluginExecutionException("Execution does not equals Synchronous");
            var serviceFactory = (IOrganizationServiceFactory)serviceProvider.GetService(typeof(IOrganizationServiceFactory));
            var serviceAdmin = serviceFactory.CreateOrganizationService(null);
            var service = serviceFactory.CreateOrganizationService(context.UserId);

            tracing?.DebugContext(context);

            ExecutePlugin(context, serviceFactory, serviceAdmin, service, tracing);
        }

        private void ExecutePlugin(
            IPluginExecutionContext7 context,
            IOrganizationServiceFactory serviceFactory,
            IOrganizationService serviceAdmin,
            IOrganizationService service,
            ITracingService tracing)
        {
            var targetEntity = context.InputParameterOrDefault<Entity>("Target");
            context.PreEntityImages.TryGetValue("PreImage", out Entity preEntity);
            if (targetEntity == null) return;

            var target = new pll_family_event(targetEntity);
            var pre = preEntity != null ? new pll_family_event(preEntity) : new pll_family_event();
            SyncLunarSolarFields(target, pre);
        }

        [DocumentMethod("S4-04", "Recalculate pll_lunar_date_text, pll_next_solar_date, and pll_debug_context when date fields change", DocumentMethodStage.Pre, pll_family_event.EntityLogicalName, DocumentMethodMessage.Update, pll_family_event.Fields.pll_event_day + "," + pll_family_event.Fields.pll_event_month + "," + pll_family_event.Fields.pll_is_lunar)]
        internal static void SyncLunarSolarFields(pll_family_event target, pll_family_event pre)
        {
            var dayChanged = target.Entity.Contains(pll_family_event.Fields.pll_event_day);
            var monthChanged = target.Entity.Contains(pll_family_event.Fields.pll_event_month);
            var lunarChanged = target.Entity.Contains(pll_family_event.Fields.pll_is_lunar);
            if (!dayChanged && !monthChanged && !lunarChanged) return;

            var day = target.pll_event_day ?? pre.pll_event_day ?? 1;
            var month = target.pll_event_month ?? pre.pll_event_month ?? 1;
            var isLunar = target.pll_is_lunar ?? pre.pll_is_lunar ?? false;
            var isLeap = target.pll_is_leap_month ?? pre.pll_is_leap_month ?? false;
            var year = DateTime.UtcNow.AddHours(7).Year;

            var (solarDate, lunarLabel) = ConvertLunarSolarApi.ConvertLunarSolarUtc7(day, month, year, isLunar, isLeap);
            target.pll_lunar_date_text = lunarLabel;
            if (DateTime.TryParseExact(solarDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                target.pll_next_solar_date = (Date)parsed;
            target.pll_debug_context = $"PreFamilyEventUpdate: synced {day:00}/{month:00} (isLunar={isLunar}) -> {solarDate} | {lunarLabel}";
        }
    }
}
