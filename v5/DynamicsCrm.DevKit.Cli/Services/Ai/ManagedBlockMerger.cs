#nullable enable
using System;
using System.Text.RegularExpressions;

namespace DynamicsCrm.DevKit.Cli.Services.Ai
{
    /// <summary>
    /// Idempotently creates or updates DevKit-managed markdown sections wrapped in
    /// explicit BEGIN/END markers while preserving user-authored content outside the
    /// markers byte-for-byte.
    /// </summary>
    internal static class ManagedBlockMerger
    {
        internal const string EndMarker = "<!-- END DEVKIT MANAGED -->";

        private static readonly Regex ManagedBlockRegex = new(
            @"<!--\s*BEGIN DEVKIT MANAGED:.*?-->[\s\S]*?<!--\s*END DEVKIT MANAGED\s*-->",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal static string BuildBeginMarker(string version) =>
            $"<!-- BEGIN DEVKIT MANAGED: DO NOT EDIT INSIDE THIS BLOCK (devkit-cli v{version}) -->";

        internal static string WrapManagedBlock(string innerContent, string version)
        {
            var normalizedInner = NormalizeLf(innerContent).Trim();
            return $"{BuildBeginMarker(version)}\n{normalizedInner}\n{EndMarker}";
        }

        /// <summary>
        /// Merges a DevKit-managed block into an existing markdown file (or creates a new one).
        /// </summary>
        /// <param name="existingContent">Existing file contents, or <c>null</c> if the file does not exist.</param>
        /// <param name="managedInnerContent">Content placed inside the BEGIN/END markers.</param>
        /// <param name="defaultTrailingContent">Trailing section appended only when creating a brand-new file (or with <paramref name="force"/>).</param>
        /// <param name="version">DevKit CLI version stamped into the BEGIN marker.</param>
        /// <param name="update">When <c>true</c>, replaces ONLY the managed block in an existing file.</param>
        /// <param name="force">When <c>true</c>, overwrites the entire file.</param>
        /// <param name="outcome">Resulting action taken.</param>
        internal static string Merge(
            string? existingContent,
            string managedInnerContent,
            string? defaultTrailingContent,
            string version,
            bool update,
            bool force,
            out ConfigMergeOutcome outcome)
        {
            var wrappedLf = WrapManagedBlock(managedInnerContent, version);
            var fullDefaultLf = string.IsNullOrWhiteSpace(defaultTrailingContent)
                ? wrappedLf + "\n"
                : wrappedLf + "\n\n" + NormalizeLf(defaultTrailingContent).Trim() + "\n";

            if (existingContent == null)
            {
                outcome = ConfigMergeOutcome.Created;
                return fullDefaultLf.Replace("\n", Environment.NewLine);
            }

            var newline = existingContent.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

            if (force)
            {
                var forced = fullDefaultLf.Replace("\n", newline);
                outcome = string.Equals(existingContent, forced, StringComparison.Ordinal)
                    ? ConfigMergeOutcome.Skipped
                    : ConfigMergeOutcome.Updated;
                return forced;
            }

            if (!update)
            {
                outcome = ConfigMergeOutcome.Skipped;
                return existingContent;
            }

            var wrappedWithFileNewline = wrappedLf.Replace("\n", newline);
            var match = ManagedBlockRegex.Match(existingContent);
            if (match.Success)
            {
                var replaced = existingContent[..match.Index] + wrappedWithFileNewline + existingContent[(match.Index + match.Length)..];
                outcome = string.Equals(existingContent, replaced, StringComparison.Ordinal)
                    ? ConfigMergeOutcome.Skipped
                    : ConfigMergeOutcome.Updated;
                return replaced;
            }

            // Existing file has no DevKit markers yet: prepend managed block and preserve all existing user content verbatim.
            var separator = existingContent.StartsWith(newline, StringComparison.Ordinal) ? newline : newline + newline;
            var merged = wrappedWithFileNewline + separator + existingContent;
            outcome = ConfigMergeOutcome.Merged;
            return merged;
        }

        private static string NormalizeLf(string text) =>
            text.Replace("\r\n", "\n").Replace("\r", "\n");
    }
}
