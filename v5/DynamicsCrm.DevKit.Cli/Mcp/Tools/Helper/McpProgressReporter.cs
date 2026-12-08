#nullable enable
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    /// <summary>
    /// Thread-safe, best-effort reporter for MCP <c>notifications/progress</c>.
    /// No-ops cleanly when the client did not supply a <see cref="ProgressToken"/>.
    /// </summary>
    internal sealed class McpProgressReporter
    {
        internal static readonly McpProgressReporter None = new();

        internal const int DefaultMinIntervalMs = 500;
        internal const int SyncSendTimeoutMs = 2000;

        private readonly Func<ProgressNotificationParams, CancellationToken, Task>? _sendAsync;
        private readonly ProgressToken _token;
        private readonly CancellationToken _requestCancellationToken;
        private readonly Func<long> _clockMs;
        private readonly int _minIntervalMs;
        private readonly object _stateLock = new();
        private readonly SemaphoreSlim _sendGate = new(1, 1);

        private bool _hasSent;
        private long _lastSentMs;
        private double _lastDeterminateProgress = double.NegativeInfinity;
        private float _lastSentDeterminateProgress = float.NegativeInfinity;
        private volatile bool _disposed;

        private McpProgressReporter()
        {
            _sendAsync = null;
            _clockMs = static () => Environment.TickCount64;
            _minIntervalMs = DefaultMinIntervalMs;
        }

        internal McpProgressReporter(
            McpServer server,
            ProgressToken token,
            CancellationToken requestCancellationToken = default,
            int minIntervalMs = DefaultMinIntervalMs)
            : this(
                (payload, ct) => server.SendNotificationAsync(NotificationMethods.ProgressNotification, payload, cancellationToken: ct),
                token,
                requestCancellationToken,
                minIntervalMs,
                null)
        {
            if (server == null) throw new ArgumentNullException(nameof(server));
        }

        internal McpProgressReporter(
            Func<ProgressNotificationParams, CancellationToken, Task> sendAsync,
            ProgressToken token,
            CancellationToken requestCancellationToken = default,
            int minIntervalMs = DefaultMinIntervalMs,
            Func<long>? clockMs = null)
        {
            _sendAsync = sendAsync ?? throw new ArgumentNullException(nameof(sendAsync));
            _token = token;
            _requestCancellationToken = requestCancellationToken;
            _minIntervalMs = Math.Max(0, minIntervalMs);
            _clockMs = clockMs ?? (static () => Environment.TickCount64);
        }

        internal bool IsEnabled => _sendAsync != null && !_disposed;

        internal CancellationToken CancellationToken => _requestCancellationToken;

        internal async Task ReportAsync(
            double progress,
            double? total,
            string message,
            bool force = false,
            CancellationToken cancellationToken = default)
        {
            if (!IsEnabled)
                return;

            var effectiveProgress = progress;
            lock (_stateLock)
            {
                if (_disposed)
                    return;

                if (total.HasValue)
                {
                    if (total.Value > 0)
                        effectiveProgress = Math.Clamp(effectiveProgress, 0, total.Value);
                    if (effectiveProgress < _lastDeterminateProgress)
                        effectiveProgress = _lastDeterminateProgress;
                }

                var now = _clockMs();
                var isFirst = !_hasSent;
                var isComplete = total.HasValue && effectiveProgress >= total.Value;

                if (!isFirst && !force && !isComplete && (now - _lastSentMs) < _minIntervalMs)
                    return;

                _hasSent = true;
                _lastSentMs = now;
                if (total.HasValue && effectiveProgress > _lastDeterminateProgress)
                    _lastDeterminateProgress = effectiveProgress;
            }

            var payload = new ProgressNotificationParams
            {
                ProgressToken = _token,
                Progress = new ProgressNotificationValue
                {
                    Progress = (float)effectiveProgress,
                    Total = total.HasValue ? (float)total.Value : null,
                    Message = message
                }
            };

            CancellationTokenSource? linkedCts = null;
            CancellationToken effectiveCt;
            if (cancellationToken.CanBeCanceled && _requestCancellationToken.CanBeCanceled && cancellationToken != _requestCancellationToken)
            {
                linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _requestCancellationToken);
                effectiveCt = linkedCts.Token;
            }
            else
            {
                effectiveCt = cancellationToken.CanBeCanceled ? cancellationToken : _requestCancellationToken;
            }

            try
            {
                await _sendGate.WaitAsync(effectiveCt).ConfigureAwait(false);
                try
                {
                    if (_disposed)
                        return;
                    if (payload.Progress.Total.HasValue)
                    {
                        if (payload.Progress.Progress < _lastSentDeterminateProgress)
                        {
                            payload = new ProgressNotificationParams
                            {
                                ProgressToken = _token,
                                Progress = new ProgressNotificationValue
                                {
                                    Progress = _lastSentDeterminateProgress,
                                    Total = payload.Progress.Total,
                                    Message = payload.Progress.Message
                                }
                            };
                        }
                        else
                        {
                            _lastSentDeterminateProgress = payload.Progress.Progress;
                        }
                    }
                    await _sendAsync!(payload, effectiveCt).ConfigureAwait(false);
                }
                finally
                {
                    _sendGate.Release();
                }
            }
            catch (OperationCanceledException) when (effectiveCt.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Best-effort: notification transport failures must never fail the Dataverse operation.
            }
            finally
            {
                linkedCts?.Dispose();
            }
        }

        /// <summary>
        /// Best-effort synchronous progress report for synchronous MCP helpers.
        /// Uses a short send timeout so a stalled client transport never deadlocks the caller.
        /// </summary>
        internal void Report(double progress, double? total, string message, bool force = false)
        {
            if (!IsEnabled)
                return;

            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_requestCancellationToken);
                timeoutCts.CancelAfter(SyncSendTimeoutMs);
                ReportAsync(progress, total, message, force, timeoutCts.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (!_requestCancellationToken.IsCancellationRequested)
            {
                // Local sync-send timeout — swallow so primary operation continues.
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Best-effort: never fail the primary operation.
            }
        }

        /// <summary>
        /// Starts a background heartbeat that periodically updates the progress message with
        /// elapsed seconds during a single blocking SDK call. Always dispose via <c>using</c>.
        /// </summary>
        internal IDisposable StartHeartbeat(
            string baseMessage,
            double progress,
            double? total = null,
            int intervalSeconds = 5)
        {
            return StartHeartbeat(baseMessage, progress, total, TimeSpan.FromSeconds(Math.Max(1, intervalSeconds)));
        }

        internal IDisposable StartHeartbeat(
            string baseMessage,
            double progress,
            double? total,
            TimeSpan interval)
        {
            if (!IsEnabled || interval <= TimeSpan.Zero)
                return NoOpDisposable.Instance;

            return new HeartbeatHandle(this, baseMessage, progress, total, interval);
        }

        internal McpProgressSubScope CreateSubScope(double start, double end, double overallTotal = 100)
        {
            return new McpProgressSubScope(this, start, end, overallTotal);
        }

        internal void MarkDisposed()
        {
            lock (_stateLock)
            {
                _disposed = true;
            }
        }

        private sealed class HeartbeatHandle : IDisposable
        {
            private readonly McpProgressReporter _reporter;
            private readonly string _baseMessage;
            private readonly double _progress;
            private readonly double? _total;
            private readonly TimeSpan _interval;
            private readonly CancellationTokenSource _cts;
            private volatile bool _stopped;

            public HeartbeatHandle(
                McpProgressReporter reporter,
                string baseMessage,
                double progress,
                double? total,
                TimeSpan interval)
            {
                _reporter = reporter;
                _baseMessage = baseMessage;
                _progress = progress;
                _total = total;
                _interval = interval;
                _cts = CancellationTokenSource.CreateLinkedTokenSource(reporter._requestCancellationToken);
                _ = Task.Run(RunAsync);
            }

            private async Task RunAsync()
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    while (!_stopped && !_cts.IsCancellationRequested && _reporter.IsEnabled)
                    {
                        await Task.Delay(_interval, _cts.Token).ConfigureAwait(false);
                        if (_stopped || _cts.IsCancellationRequested || !_reporter.IsEnabled)
                            break;

                        var elapsed = Math.Max(1, (int)Math.Round(sw.Elapsed.TotalSeconds));
                        await _reporter.ReportAsync(
                            _progress,
                            _total,
                            $"{_baseMessage} ({elapsed}s elapsed)...",
                            force: true,
                            cancellationToken: _cts.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Normal shutdown when operation completes or request is cancelled.
                }
                catch (Exception)
                {
                    // Best-effort heartbeat never surfaces unhandled exceptions.
                }
            }

            public void Dispose()
            {
                _stopped = true;
                try
                {
                    _cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
                _cts.Dispose();
            }
        }

        private sealed class NoOpDisposable : IDisposable
        {
            internal static readonly NoOpDisposable Instance = new();
            public void Dispose() { }
        }
    }

    /// <summary>
    /// Maps a sub-operation's local progress (<c>[0..1]</c> or <c>step/totalSteps</c>)
    /// into a slice <c>[start..end]</c> of an overall progress range (default <c>0..100</c>).
    /// </summary>
    internal sealed class McpProgressSubScope
    {
        private readonly McpProgressReporter _reporter;
        private readonly double _start;
        private readonly double _end;
        private readonly double _overallTotal;

        internal McpProgressSubScope(McpProgressReporter reporter, double start, double end, double overallTotal = 100)
        {
            _reporter = reporter ?? McpProgressReporter.None;
            _start = start;
            _end = Math.Max(start, end);
            _overallTotal = overallTotal;
        }

        internal double Map(double fraction)
        {
            var clamped = Math.Clamp(fraction, 0.0, 1.0);
            return _start + ((_end - _start) * clamped);
        }

        internal Task ReportFractionAsync(double fraction, string message, bool force = false, CancellationToken cancellationToken = default) =>
            _reporter.ReportAsync(Map(fraction), _overallTotal, message, force, cancellationToken);

        internal void ReportFraction(double fraction, string message, bool force = false) =>
            _reporter.Report(Map(fraction), _overallTotal, message, force);

        internal Task ReportStepAsync(int completed, int totalSteps, string message, bool force = false, CancellationToken cancellationToken = default)
        {
            var fraction = totalSteps <= 0 ? 1.0 : (double)completed / totalSteps;
            return ReportFractionAsync(fraction, message, force || completed >= totalSteps, cancellationToken);
        }

        internal void ReportStep(int completed, int totalSteps, string message, bool force = false)
        {
            var fraction = totalSteps <= 0 ? 1.0 : (double)completed / totalSteps;
            ReportFraction(fraction, message, force || completed >= totalSteps);
        }
    }
}
