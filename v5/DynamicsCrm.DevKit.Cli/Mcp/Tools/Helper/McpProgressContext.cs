#nullable enable
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    /// <summary>
    /// Ambient <see cref="AsyncLocal{T}"/> scope carrying the active <see cref="McpProgressReporter"/>
    /// for the current MCP tool invocation. Automatically flows across <c>await</c> and
    /// <c>Parallel.ForEachAsync</c> without altering tool signatures or JSON input schemas,
    /// and isolates concurrent tool calls and MethodLevel-parallel unit tests.
    /// </summary>
    internal static class McpProgressContext
    {
        private static readonly AsyncLocal<McpProgressReporter?> _current = new();

        internal static McpProgressReporter Current => _current.Value ?? McpProgressReporter.None;

        internal static IDisposable Begin(
            McpServer? server,
            ProgressToken? progressToken,
            CancellationToken cancellationToken = default)
        {
            if (server == null || progressToken == null)
                return Begin(McpProgressReporter.None, disposeReporter: false);

            var reporter = new McpProgressReporter(server, progressToken.Value, cancellationToken);
            return Begin(reporter, disposeReporter: true);
        }

        internal static IDisposable Begin(McpProgressReporter reporter, bool disposeReporter = true)
        {
            var previous = _current.Value;
            _current.Value = reporter ?? McpProgressReporter.None;
            return new Scope(previous, disposeReporter ? reporter : null);
        }

        private sealed class Scope : IDisposable
        {
            private readonly McpProgressReporter? _previous;
            private readonly McpProgressReporter? _ownedReporter;
            private bool _disposed;

            public Scope(McpProgressReporter? previous, McpProgressReporter? ownedReporter)
            {
                _previous = previous;
                _ownedReporter = ownedReporter;
            }

            public void Dispose()
            {
                if (_disposed)
                    return;
                _disposed = true;
                _ownedReporter?.MarkDisposed();
                _current.Value = _previous;
            }
        }
    }
}
