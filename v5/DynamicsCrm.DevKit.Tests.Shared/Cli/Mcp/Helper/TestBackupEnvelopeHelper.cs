using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using System;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Helper
{
    internal static class TestBackupEnvelopeHelper
    {
        internal static string Wrap(string resource, object data, string action = "update", string tool = "manage_ui", string environmentHost = null, string environment = "default", Guid? objectId = null, string objectName = null, bool undoSupported = true)
        {
            var envelope = new BackupEnvelope
            {
                SchemaVersion = BackupEnvelope.CurrentSchemaVersion,
                Tool = tool,
                Resource = resource,
                Action = action,
                Environment = environment,
                EnvironmentHost = environmentHost,
                BackedUpAtUtc = DateTimeOffset.UtcNow,
                ObjectId = objectId?.ToString("D"),
                ObjectName = objectName,
                UndoSupported = undoSupported,
                Data = JsonSerializer.SerializeToElement(data, McpUndoPipeline.EnvelopeJsonOptions)
            };
            return JsonSerializer.Serialize(envelope, McpUndoPipeline.EnvelopeJsonOptions);
        }

        internal static string WrapRawJson(string resource, string rawDataJson, string action = "update", string tool = "manage_ui", string environmentHost = null, string environment = "default")
        {
            using var doc = JsonDocument.Parse(rawDataJson);
            var envelope = new BackupEnvelope
            {
                SchemaVersion = BackupEnvelope.CurrentSchemaVersion,
                Tool = tool,
                Resource = resource,
                Action = action,
                Environment = environment,
                EnvironmentHost = environmentHost,
                BackedUpAtUtc = DateTimeOffset.UtcNow,
                UndoSupported = true,
                Data = doc.RootElement.Clone()
            };
            return JsonSerializer.Serialize(envelope, McpUndoPipeline.EnvelopeJsonOptions);
        }
    }
}
