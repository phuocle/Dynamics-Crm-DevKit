using Microsoft.Xrm.Sdk;
using Pll.LiveMcpTest.Shared;
using System;
using System.Globalization;

namespace Pll.LiveMcpTest.Server
{
    [CrmPluginRegistration("ConvertLunarSolarApi", "pll_convert_lunar_solar", PluginType.CustomApi)]
    public class ConvertLunarSolarApi : IPlugin
    {
        public void Execute(IServiceProvider serviceProvider)
        {
            var context = serviceProvider.GetExecutionContext7();
            var tracing = (ITracingService)serviceProvider.GetService(typeof(ITracingService));
            var serviceFactory = (IOrganizationServiceFactory)serviceProvider.GetService(typeof(IOrganizationServiceFactory));
            var serviceAdmin = serviceFactory.CreateOrganizationService(null);
            var service = serviceFactory.CreateOrganizationService(context.UserId);

            tracing?.DebugContext(context);

            var outputs = ExecuteCustomApi(context, serviceFactory, serviceAdmin, service, tracing);
            foreach (var output in outputs)
                if (context.OutputParameters.Contains(output.Key))
                    context.OutputParameters[output.Key] = output.Value;
        }

        private ParameterCollection ExecuteCustomApi(
            IPluginExecutionContext7 context,
            IOrganizationServiceFactory serviceFactory,
            IOrganizationService serviceAdmin,
            IOrganizationService service,
            ITracingService tracing)
        {
            var eventDay = context.InputParameters.Contains("EventDay") ? Convert.ToInt32(context.InputParameters["EventDay"], CultureInfo.InvariantCulture) : 1;
            var eventMonth = context.InputParameters.Contains("EventMonth") ? Convert.ToInt32(context.InputParameters["EventMonth"], CultureInfo.InvariantCulture) : 1;
            var targetYear = context.InputParameters.Contains("TargetYear") ? Convert.ToInt32(context.InputParameters["TargetYear"], CultureInfo.InvariantCulture) : DateTime.UtcNow.AddHours(7).Year;
            var isLunar = context.InputParameters.Contains("IsLunar") && Convert.ToBoolean(context.InputParameters["IsLunar"], CultureInfo.InvariantCulture);
            var isLeapMonth = context.InputParameters.Contains("IsLeapMonth") && Convert.ToBoolean(context.InputParameters["IsLeapMonth"], CultureInfo.InvariantCulture);

            var (solarDate, lunarLabel) = ConvertLunarSolarUtc7(eventDay, eventMonth, targetYear, isLunar, isLeapMonth);

            return new ParameterCollection
            {
                ["SolarDate"] = solarDate,
                ["LunarLabel"] = lunarLabel
            };
        }

        [DocumentMethod("S4-04", "Convert between Solar date and Vietnamese Lunar date (UTC+7)", DocumentMethodStage.PostSync, "none", DocumentMethodMessage.Action, "EventDay,EventMonth,TargetYear,IsLunar,IsLeapMonth")]
        public static (string SolarDate, string LunarLabel) ConvertLunarSolarUtc7(
            int eventDay,
            int eventMonth,
            int targetYear,
            bool isLunar,
            bool isLeapMonth)
        {
            var calendar = new ChineseLunisolarCalendar();
            if (isLunar)
            {
                var leapMonth = calendar.GetLeapMonth(targetYear);
                var adjustedMonth = eventMonth;
                if (leapMonth > 0)
                {
                    if (isLeapMonth && eventMonth == leapMonth - 1)
                        adjustedMonth = leapMonth;
                    else if (eventMonth >= leapMonth)
                        adjustedMonth = eventMonth + 1;
                }

                var maxDays = calendar.GetDaysInMonth(targetYear, adjustedMonth);
                var safeDay = Math.Min(Math.Max(eventDay, 1), maxDays);
                var solar = calendar.ToDateTime(targetYear, adjustedMonth, safeDay, 0, 0, 0, 0);
                var leapSuffix = isLeapMonth ? " nhuận" : string.Empty;
                return (solar.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), $"{safeDay:00}/{eventMonth:00}{leapSuffix} ÂL");
            }

            var safeSolarDay = Math.Min(Math.Max(eventDay, 1), DateTime.DaysInMonth(targetYear, Math.Min(Math.Max(eventMonth, 1), 12)));
            var solarDt = new DateTime(targetYear, Math.Min(Math.Max(eventMonth, 1), 12), safeSolarDay);
            var lunarYear = calendar.GetYear(solarDt);
            var rawLunarMonth = calendar.GetMonth(solarDt);
            var lunarDay = calendar.GetDayOfMonth(solarDt);
            var leapM = calendar.GetLeapMonth(lunarYear);
            var isLeap = leapM > 0 && rawLunarMonth == leapM;
            var displayMonth = leapM > 0 && rawLunarMonth >= leapM ? rawLunarMonth - 1 : rawLunarMonth;
            var suffix = isLeap ? " nhuận" : string.Empty;
            return (solarDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), $"{lunarDay:00}/{displayMonth:00}{suffix} ÂL");
        }
    }
}
