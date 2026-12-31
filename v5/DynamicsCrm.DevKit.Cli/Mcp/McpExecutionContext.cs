#nullable enable
using System;

namespace DynamicsCrm.DevKit.Cli.Mcp
{
    /// <summary>
    /// Internal execution context that carries the human-configured mutation policy
    /// (e.g. dry-run) to every MCP tool and mutation helper.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This class is the single source of truth for whether Dataverse mutations are
    /// allowed for one connection. It is created from the startup flag and that
    /// group's frozen .env policy. Connection discovery and whoami expose its
    /// effective state, but tool parameters cannot change it.
    /// </para>
    /// <para>
    /// Action-level previews retain their <c>[DryRun]</c> prefix. The context
    /// itself is never an MCP input; the selected connection supplies it.
    /// </para>
    /// </remarks>
    public sealed class McpExecutionContext
    {
        /// <summary>
        /// <c>true</c> when the server was started in dry-run mode and all Dataverse
        /// mutations must be blocked at the mutation boundary.
        /// </summary>
        public bool MutationsBlocked { get; }

        /// <summary>
        /// Display name of the impersonated user (e.g. "John Doe (john@contoso.com)")
        /// when the server was started with <c>--as-user</c>, or <c>null</c> when
        /// impersonation is not active. Used for audit/log output only — the actual
        /// <c>CallerId</c> is set on the <c>ServiceClient</c> at host startup.
        /// </summary>
        public string? ImpersonatedUser { get; }

        /// <summary>
        /// <c>true</c> when the user configured <c>DEVKIT_*_BYPASS_ELICITATION=true</c>
        /// or <c>--bypass-elicitation</c>. Bypasses interactive Elicitation prompts for
        /// ALL MCP clients (whether or not the client advertises <c>Elicitation.Form</c>).
        /// </summary>
        public bool BypassElicitation { get; }

        /// <summary>
        /// <c>true</c> when the user configured <c>DEVKIT_*_BYPASS_UNSUPPORTED_ELICITATION=true</c>
        /// or <c>--bypass-unsupported-elicitation</c>. Bypasses interactive Elicitation ONLY when
        /// the MCP client does NOT advertise <c>Elicitation.Form</c>; when the client supports
        /// Elicitation and <see cref="BypassElicitation"/> is <c>false</c>, confirmation is still requested.
        /// </summary>
        public bool BypassUnsupportedElicitation { get; }

        internal Tools.Helper.ElicitationBypassPolicy ElicitationPolicy =>
            new(BypassElicitation, BypassUnsupportedElicitation);

        /// <summary>
        /// Create the execution context from the startup policy.
        /// </summary>
        /// <param name="mutationsBlocked">
        /// Pass <c>true</c> when the server was started with <c>--dry-run</c>.
        /// </param>
        /// <param name="impersonatedUser">
        /// Display name of the impersonated user when <c>--as-user</c> is active, or <c>null</c>.
        /// </param>
        /// <param name="bypassElicitation">
        /// Pass <c>true</c> when <c>--bypass-elicitation</c> or <c>DEVKIT_*_BYPASS_ELICITATION=true</c> is set.
        /// </param>
        /// <param name="bypassUnsupportedElicitation">
        /// Pass <c>true</c> when <c>--bypass-unsupported-elicitation</c> or <c>DEVKIT_*_BYPASS_UNSUPPORTED_ELICITATION=true</c> is set.
        /// </param>
        public McpExecutionContext(
            bool mutationsBlocked,
            string? impersonatedUser = null,
            bool bypassElicitation = false,
            bool bypassUnsupportedElicitation = false)
        {
            MutationsBlocked = mutationsBlocked;
            ImpersonatedUser = impersonatedUser;
            BypassElicitation = bypassElicitation;
            BypassUnsupportedElicitation = bypassUnsupportedElicitation;
        }

        /// <summary>
        /// Fail-closed assertion called at every Dataverse mutation boundary.
        /// Throws <see cref="InvalidOperationException"/> when mutations are blocked,
        /// so a caller that forgets the action-level <c>if (_options.DryRun)</c>
        /// preview still cannot mutate Dataverse.
        /// </summary>
        /// <param name="operation">
        /// Short human-readable description of the blocked operation (e.g.
        /// <c>"CreateAsync account"</c>, <c>"PublishXmlRequest"</c>).
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// Thrown when <see cref="MutationsBlocked"/> is <c>true</c>.
        /// </exception>
        internal void AssertMutationAllowed(string operation)
        {
            if (MutationsBlocked)
                throw new InvalidOperationException($"Mutation blocked: {operation}");
            Tools.Helper.InteractiveConfirmationContext.MarkMutationStarted();
        }
    }
}
