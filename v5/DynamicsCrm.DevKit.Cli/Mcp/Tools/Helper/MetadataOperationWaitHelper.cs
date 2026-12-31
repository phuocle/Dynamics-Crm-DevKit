using System;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    /// <summary>
    /// Provides wait/sleep helpers for Dataverse metadata operations to allow
    /// propagation time before subsequent operations.
    ///
    /// Wait times based on empirical testing from Dataverse-skills dv-metadata reference.
    /// </summary>
    internal static class MetadataOperationWaitHelper
    {
        // Wait times in seconds - based on Dataverse propagation patterns
        public const int DefaultWaitSeconds = 15;
        public const int TableCreationWaitSeconds = 8;
        public const int ColumnCreationWaitSeconds = 5;
        public const int ChoiceCreationWaitSeconds = 3;
        public const int PropagationWaitSeconds = 20;
        public const int FormViewWaitSeconds = 5;
        public const int WebResourceWaitSeconds = 3;

        /// <summary>
        /// Scales every metadata wait. Production default 100 (real waits).
        /// Unit tests set 0 through InternalsVisibleTo: the in-memory fake
        /// service has no propagation delay, so sleeping is pure test time.
        /// </summary>
        internal static int WaitScalePercent { get; set; } = 100;

        /// <summary>
        /// Generic wait after metadata mutation. Use specific methods when available.
        /// </summary>
        /// <param name="seconds">Number of seconds to wait (0 or negative = no wait)</param>
        public static void WaitAfterMutation(int seconds = DefaultWaitSeconds)
        {
            WaitAfterMutation(seconds, "Waiting for Dataverse metadata propagation", null);
        }

        internal static void WaitAfterMutation(int seconds, string reason, McpProgressSubScope subScope = null)
        {
            if (seconds <= 0)
                return;

            var scaled = (int)Math.Round(seconds * (WaitScalePercent / 100.0), MidpointRounding.AwayFromZero);
            if (scaled <= 0)
                return;

            WaitWithProgress(scaled, string.IsNullOrWhiteSpace(reason) ? "Waiting for Dataverse metadata propagation" : reason, subScope);
        }

        internal static void WaitWithProgress(int scaledSeconds, string reason, McpProgressSubScope subScope = null)
        {
            if (scaledSeconds <= 0)
                return;

            var reporter = McpProgressContext.Current;
            if (!reporter.IsEnabled)
            {
                Thread.Sleep(TimeSpan.FromSeconds(scaledSeconds));
                return;
            }

            const int tickSeconds = 2;
            var elapsed = 0;
            ReportWait(reporter, subScope, 0, scaledSeconds, $"{reason} (0/{scaledSeconds}s)...");

            while (elapsed < scaledSeconds)
            {
                reporter.CancellationToken.ThrowIfCancellationRequested();
                var step = Math.Min(tickSeconds, scaledSeconds - elapsed);
                Thread.Sleep(TimeSpan.FromSeconds(step));
                elapsed += step;
                ReportWait(reporter, subScope, elapsed, scaledSeconds, $"{reason} ({elapsed}/{scaledSeconds}s)...");
            }
        }

        private static void ReportWait(McpProgressReporter reporter, McpProgressSubScope subScope, int elapsed, int total, string message)
        {
            if (subScope != null)
                subScope.ReportStep(elapsed, total, message, force: true);
            else
                reporter.Report(elapsed, total, message, force: true);
        }

        /// <summary>
        /// Wait after table (entity) creation before creating columns, keys, or relationships.
        /// Dataverse needs time to propagate table metadata and build indexes.
        /// </summary>
        public static void WaitAfterTableCreation()
        {
            WaitAfterMutation(TableCreationWaitSeconds, "Waiting for table metadata propagation");
        }

        /// <summary>
        /// Wait after column (attribute) creation before creating relationships or adding to forms.
        /// </summary>
        public static void WaitAfterColumnCreation()
        {
            WaitAfterMutation(ColumnCreationWaitSeconds, "Waiting for column metadata propagation");
        }

        /// <summary>
        /// Wait after choice (option set) creation/update before using in columns.
        /// </summary>
        public static void WaitAfterChoiceOperation()
        {
            WaitAfterMutation(ChoiceCreationWaitSeconds, "Waiting for choice metadata propagation");
        }

        /// <summary>
        /// Extended wait for full metadata propagation across all layers.
        /// Use when creating multiple related components in sequence (e.g., relationships).
        /// </summary>
        public static void WaitForPropagation()
        {
            WaitAfterMutation(PropagationWaitSeconds, "Waiting for full metadata propagation");
        }

        /// <summary>
        /// Wait after form or view publish (PublishXmlRequest).
        /// </summary>
        public static void WaitAfterFormView()
        {
            WaitAfterMutation(FormViewWaitSeconds, "Waiting for form/view publish propagation");
        }

        /// <summary>
        /// Wait after web resource publish (PublishXmlRequest).
        /// Shorter wait as web resources are lightweight.
        /// </summary>
        public static void WaitAfterWebResource()
        {
            WaitAfterMutation(WebResourceWaitSeconds, "Waiting for web resource publish propagation");
        }
    }
}
