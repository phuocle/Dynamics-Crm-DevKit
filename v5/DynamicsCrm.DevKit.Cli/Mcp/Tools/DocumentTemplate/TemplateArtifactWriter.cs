#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate
{
    internal static class TemplateArtifactWriter
    {
        internal static (string FilePath, string SourcePath) WriteTemplateWithManifest(
            string workspaceFolder,
            string envFolder,
            DocumentTemplateScopeDescriptor scope,
            string subFolder, // "downloads" or "generated"
            Guid stemGuid,
            string actionLabel,
            DocumentTemplateType docType,
            byte[] packageBytes,
            TemplateSourceManifest manifest)
        {
            var directory = DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, envFolder, "document_template", scope.ScopeName, subFolder);
            var ext = DocumentTemplateRequest.GetExtension(docType);
            var manifestJson = JsonSerializer.Serialize(manifest, McpUndoPipeline.EnvelopeJsonOptions);
            var manifestBytes = Encoding.UTF8.GetBytes(manifestJson);

            return DevKitWorkspaceHelper.CreateUniqueBackupPair(
                directory,
                stemGuid == Guid.Empty ? Guid.NewGuid() : stemGuid,
                actionLabel,
                ext,
                ".source.json",
                stream => stream.Write(packageBytes, 0, packageBytes.Length),
                stream => stream.Write(manifestBytes, 0, manifestBytes.Length));
        }

        internal static (string PreviewFilePath, string PreviewSourcePath) PreviewPaths(
            string workspaceFolder,
            string envFolder,
            DocumentTemplateScopeDescriptor scope,
            string subFolder,
            Guid stemGuid,
            string actionLabel,
            DocumentTemplateType docType)
        {
            var directory = DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, envFolder, "document_template", scope.ScopeName, subFolder);
            var ext = DocumentTemplateRequest.GetExtension(docType);
            var stem = $"{(stemGuid == Guid.Empty ? Guid.NewGuid() : stemGuid):N}-<timestamp>-{actionLabel}";
            return (Path.Combine(directory, stem + ext), Path.Combine(directory, stem + ".source.json"));
        }
    }
}
