using System;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    /// <summary>
    /// Provides automatic retry logic for Dataverse metadata operations that may fail
    /// due to lock contention or transient cache errors.
    ///
    /// Based on patterns from Dataverse-skills dv-metadata reference.
    /// </summary>
    internal static class MetadataRetryHelper
    {
        private const int MaxRetryAttempts = 5;
        private const int BaseRetryDelaySeconds = 10;
        private static readonly AsyncLocal<Exception> LastExceptionStorage = new();

        /// <summary>
        /// Formatted summary of the last Dataverse exception captured when
        /// <see cref="RetryOnLockContention(Action, string)"/> exhausted retries.
        /// Empty when the last call succeeded or no exception was recorded.
        /// </summary>
        public static string LastFailureSummary
        {
            get
            {
                var ex = LastExceptionStorage.Value;
                if (ex == null || string.IsNullOrWhiteSpace(ex.Message))
                    return string.Empty;
                var codeHex = ex is System.ServiceModel.FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault> fault &&
                              fault.Detail != null
                    ? $" (0x{fault.Detail.ErrorCode:X8})"
                    : string.Empty;
                return $" Last Dataverse error{codeHex}: {ex.Message.Trim()}";
            }
        }

        /// <summary>
        /// Executes a metadata operation with automatic retry on lock contention errors.
        /// Uses exponential backoff: 10s, 20s, 30s, 40s between retries.
        /// </summary>
        /// <param name="operation">The operation to execute (void return)</param>
        /// <param name="operationDescription">Human-readable description for error messages</param>
        /// <returns>True if operation succeeded, false if all retries exhausted</returns>
        public static bool RetryOnLockContention(Action operation, string operationDescription) =>
            RetryOnLockContention(operation, operationDescription, out _);

        /// <summary>
        /// Executes a metadata operation with automatic retry on lock contention errors,
        /// returning the last captured exception when all retries are exhausted.
        /// </summary>
        public static bool RetryOnLockContention(Action operation, string operationDescription, out Exception lastException)
        {
            lastException = null;
            LastExceptionStorage.Value = null;

            for (int attempt = 0; attempt < MaxRetryAttempts; attempt++)
            {
                try
                {
                    operation();
                    LastExceptionStorage.Value = null;
                    return true;
                }
                catch (Exception ex)
                {
                    lastException = ex;
                    LastExceptionStorage.Value = ex;

                    // If not a lock contention error, propagate immediately
                    if (!IsLockContentionError(ex))
                        throw;

                    // If this was the last attempt, return false
                    if (attempt == MaxRetryAttempts - 1)
                        return false;

                    // Exponential backoff: 10s, 20s, 30s, 40s
                    var waitSeconds = BaseRetryDelaySeconds * (attempt + 1);
                    WaitForRetryBackoff(operationDescription, attempt, waitSeconds);
                }
            }

            return false;
        }

        /// <summary>
        /// Executes a metadata operation with automatic retry on lock contention errors.
        /// Uses exponential backoff: 10s, 20s, 30s, 40s between retries.
        /// </summary>
        /// <typeparam name="T">Return type of the operation</typeparam>
        /// <param name="operation">The operation to execute</param>
        /// <param name="operationDescription">Human-readable description for error messages</param>
        /// <returns>Result of the operation</returns>
        /// <exception cref="InvalidOperationException">Thrown if all retry attempts fail</exception>
        public static T RetryOnLockContention<T>(Func<T> operation, string operationDescription)
        {
            Exception lastException = null;

            for (int attempt = 0; attempt < MaxRetryAttempts; attempt++)
            {
                try
                {
                    return operation();
                }
                catch (Exception ex)
                {
                    lastException = ex;

                    // If not a lock contention error, propagate immediately
                    if (!IsLockContentionError(ex))
                        throw;

                    // If this was the last attempt, break and throw below
                    if (attempt == MaxRetryAttempts - 1)
                        break;

                    // Exponential backoff: 10s, 20s, 30s, 40s
                    var waitSeconds = BaseRetryDelaySeconds * (attempt + 1);
                    WaitForRetryBackoff(operationDescription, attempt, waitSeconds);
                }
            }

            // All retries exhausted - throw with helpful message
            throw new InvalidOperationException(
                $"Metadata operation '{operationDescription}' failed after {MaxRetryAttempts} attempts due to lock contention.\n" +
                $"Reason: Another metadata operation may be running or metadata has not propagated.\n" +
                $"Action: Wait 30 seconds and retry manually, or check for other running operations.",
                lastException);
        }

        /// <summary>
        /// Scales retry backoff sleeps through the same knob as
        /// <see cref="MetadataOperationWaitHelper"/> so unit tests can skip
        /// real waits against the in-memory fake service.
        /// </summary>
        private static void WaitForRetryBackoff(string operationDescription, int attempt, int waitSeconds)
        {
            var scaled = ScaledSeconds(waitSeconds);
            var label = $"Lock contention on '{operationDescription}' — retrying attempt {attempt + 2}/{MaxRetryAttempts}";
            if (scaled > 0)
            {
                MetadataOperationWaitHelper.WaitWithProgress(scaled, $"{label} in {scaled}s");
            }
            else if (McpProgressContext.Current.IsEnabled)
            {
                McpProgressContext.Current.Report(attempt + 1, MaxRetryAttempts, $"{label}...", force: true);
            }
        }

        private static int ScaledSeconds(int seconds)
        {
            var scaled = (int)Math.Round(seconds * (MetadataOperationWaitHelper.WaitScalePercent / 100.0), MidpointRounding.AwayFromZero);
            return Math.Max(scaled, 0);
        }

        /// <summary>
        /// Determines if an exception is a lock contention or transient metadata error
        /// that should trigger a retry.
        /// </summary>
        private static bool IsLockContentionError(Exception ex)
        {
            var message = (ex.Message ?? string.Empty).ToLowerInvariant();

            // Dataverse uses 0x80040216 (UnexpectedError) for both transient cache errors
            // AND deterministic formula/validation failures (e.g., Power Fx compile errors).
            // Never retry deterministic formula/validation errors for 100s.
            var isDeterministicError = IsDeterministicValidationOrFormulaError(message);

            if (ex is System.ServiceModel.FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault> fault)
            {
                var code = fault.Detail?.ErrorCode ?? 0;
                // 0x8004f00e = Solution/customization lock; 0x80060891 = Cache not ready
                if (code is unchecked((int)0x8004f00e) or unchecked((int)0x80060891))
                    return true;
                // 0x80040216 = Generic platform UnexpectedError (only retry when not a deterministic formula/validation error)
                if (code == unchecked((int)0x80040216))
                    return !isDeterministicError;
            }

            // Check for common lock contention phrases
            if (message.Contains("another") && message.Contains("running"))
                return true;

            if (message.Contains("lock"))
                return true;

            if (message.Contains("solution") && message.Contains("busy"))
                return true;

            // Check for specific Dataverse error codes
            // 0x8004f00e = Concurrent solution / customization lock
            if (message.Contains("0x8004f00e"))
                return true;

            // 0x80040216 = Transient metadata cache error (skip deterministic formula/validation failures)
            if (message.Contains("0x80040216"))
                return !isDeterministicError;

            // 0x80060891 = Metadata cache not ready after table creation
            if (message.Contains("0x80060891"))
                return true;

            return false;
        }

        private static bool IsDeterministicValidationOrFormulaError(string lowerMessage) =>
            lowerMessage.Contains("formula") ||
            lowerMessage.Contains("powerfx") ||
            lowerMessage.Contains("power fx") ||
            lowerMessage.Contains("syntax") ||
            lowerMessage.Contains("not supported") ||
            lowerMessage.Contains("cannot be performed") ||
            lowerMessage.Contains("isn't recognized") ||
            lowerMessage.Contains("unknown or unsupported") ||
            lowerMessage.Contains("invalid") ||
            lowerMessage.Contains("does not exist") ||
            lowerMessage.Contains("already exists") ||
            lowerMessage.Contains("duplicate") ||
            lowerMessage.Contains("cyclical") ||
            lowerMessage.Contains("circular");
    }
}
