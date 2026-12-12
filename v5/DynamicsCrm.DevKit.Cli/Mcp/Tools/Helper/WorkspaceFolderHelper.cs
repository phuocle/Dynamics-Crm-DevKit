using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    /// <summary>
    /// Resolves the caller's workspace folder. Chain: MCP roots/list (first root)
    /// → nearest ancestor git repository root (directory containing .git)
    /// → Environment.CurrentDirectory.
    /// </summary>
    public static class WorkspaceFolderHelper
    {
        private static readonly AsyncLocal<string> CurrentDirectoryOverride = new AsyncLocal<string>();

        internal static string GetCurrentDirectory() =>
            CurrentDirectoryOverride.Value ?? Environment.CurrentDirectory;

        internal static IDisposable OverrideCurrentDirectory(string directory)
        {
            var previous = CurrentDirectoryOverride.Value;
            CurrentDirectoryOverride.Value = directory;
            return new CurrentDirectoryScope(previous);
        }

        private sealed class CurrentDirectoryScope : IDisposable
        {
            private readonly string _previous;
            private int _disposed;

            public CurrentDirectoryScope(string previous)
            {
                _previous = previous;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    CurrentDirectoryOverride.Value = _previous;
                }
            }
        }

        public static async Task<string> GetAsync(McpServer server, CancellationToken cancellationToken = default)
        {
            try
            {
                // MCP9005: Roots deprecated by SEP-2577 (spec 2026-07-28). Advisory only —
                // guaranteed functional in spec versions until ~2027-07-28. When the SDK removes
                // this API, delete this branch; the fallback below keeps the chain working.
#pragma warning disable MCP9005
                if (server?.ClientCapabilities?.Roots != null)
                {
                    var result = await server.RequestRootsAsync(new ListRootsRequestParams(), cancellationToken);
                    var first = result.Roots?.FirstOrDefault();
                    if (first != null)
                    {
                        var path = new Uri(first.Uri).LocalPath;
                        if (!string.IsNullOrWhiteSpace(path))
                            return path;
                    }
                }
#pragma warning restore MCP9005
            }
            catch
            {
                // roots request failed (client rejected/unsupported) — fall through to git root / cwd
            }
            return ResolveFallbackDirectory(GetCurrentDirectory());
        }

        internal static string ResolveFallbackDirectory(string startDirectory)
        {
            if (string.IsNullOrWhiteSpace(startDirectory))
                return GetCurrentDirectory();

            return FindGitRepositoryRoot(startDirectory) ?? startDirectory;
        }

        internal static string FindGitRepositoryRoot(string startDirectory)
        {
            if (string.IsNullOrWhiteSpace(startDirectory))
                return null;

            try
            {
                var current = new DirectoryInfo(Path.GetFullPath(startDirectory));
                while (current != null)
                {
                    var gitPath = Path.Combine(current.FullName, ".git");
                    if (Directory.Exists(gitPath) || File.Exists(gitPath))
                        return current.FullName;
                    current = current.Parent;
                }
            }
            catch
            {
                // Ignore invalid path or permission errors and fall back to startDirectory.
            }

            return null;
        }
    }
}
