#nullable enable
using Microsoft.Xrm.Sdk.Metadata;
using System;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    internal static class TableMetadataUpdate
    {
        // Target values take precedence when the caller explicitly changes the virtual source.
        // DataSourceId is optional. An omitted ExternalName can cause 0x80046BC0 on update.
        internal static bool PreserveVirtualSource(EntityMetadata target, EntityMetadata current)
        {
            if (string.IsNullOrWhiteSpace(target.ExternalName))
                target.ExternalName = current.ExternalName;
            if (string.IsNullOrWhiteSpace(target.ExternalCollectionName))
                target.ExternalCollectionName = current.ExternalCollectionName;
            if (target.DataProviderId.GetValueOrDefault() == Guid.Empty && current.DataProviderId.GetValueOrDefault() != Guid.Empty)
                target.DataProviderId = current.DataProviderId;
            if (target.DataSourceId.GetValueOrDefault() == Guid.Empty && current.DataSourceId.GetValueOrDefault() != Guid.Empty)
                target.DataSourceId = current.DataSourceId;

            return !string.IsNullOrWhiteSpace(target.ExternalName) &&
                !string.IsNullOrWhiteSpace(target.ExternalCollectionName) &&
                target.DataProviderId.GetValueOrDefault() != Guid.Empty;
        }

        internal static string MissingVirtualSource(string name) =>
            $"Cannot update virtual table '{name}' without ExternalName, ExternalCollectionName and DataProviderId.";

        // A targetless publish starts PublishAll. Omitting env can select another organization.
        internal static string PublishFailure(string name, ConnectionBundle? connection)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(connection?.EnvId))
                return "Publishing failed. Verify the environment and publish only this table.";
            return $"Publishing failed. After checking pending changes, use manage_admin(resource='publish', target='{name}', env='{connection.EnvId}').";
        }

        internal static string FailureReason(Exception ex, bool callerCancelled) =>
            ex is OperationCanceledException
                ? (callerCancelled ? "caller_cancelled" : "sdk_cancelled")
                : "post_write_error";
    }
}
