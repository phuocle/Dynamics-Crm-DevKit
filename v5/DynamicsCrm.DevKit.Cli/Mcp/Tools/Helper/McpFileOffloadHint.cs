#nullable enable

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    /// <summary>
    /// Standardized hint messages attached whenever an MCP tool offloads large data to a local file,
    /// guiding AI clients to inspect targeted slices instead of pulling the full file into context.
    /// </summary>
    internal static class McpFileOffloadHint
    {
        internal static string InspectFile(string filePath) =>
            $"Full output written to '{filePath}' to save context tokens. " +
            $"Use your file search (grep) or targeted line-range read tool on '{filePath}' to inspect only the specific entries you need — do NOT read the entire file at once.";

        internal static string PassToBulkUpsert(string filePath) =>
            $"Payload written to '{filePath}'. " +
            "Pass this path directly via payload.records_file_path to manage_data(resource='bulk', action='upsert') without reading the full file into context.";
    }
}
