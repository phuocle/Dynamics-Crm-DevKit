#nullable enable
using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    /// <summary>Fail-closed gateway for importing a solution zip.</summary>
    internal static class SolutionImportHelper
    {
        internal static void Import(
            McpExecutionContext context,
            IOrganizationService orgService,
            byte[] solutionZip,
            bool overwriteUnmanagedCustomizations = true,
            bool publishWorkflows = true)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (solutionZip == null || solutionZip.Length == 0)
                throw new ArgumentException("Solution zip is required.", nameof(solutionZip));
            context.AssertMutationAllowed("ImportSolutionRequest");
            if (orgService == null) throw new ArgumentNullException(nameof(orgService));
            ValidateGeneratedPackage(solutionZip);
            MetadataRetryHelper.RetryOnLockContention<object>(() =>
            {
                orgService.Execute(new ImportSolutionRequest
                {
                    CustomizationFile = solutionZip,
                    OverwriteUnmanagedCustomizations = overwriteUnmanagedCustomizations,
                    PublishWorkflows = publishWorkflows
                });
                return null!;
            }, "ImportSolutionRequest");
        }

        // Only the internal ribbon and status-transition templates may use this path.
        // Packages supplied by a caller go through SolutionImportOperations and its mandatory form.
        private static void ValidateGeneratedPackage(byte[] solutionZip)
        {
            using var stream = new MemoryStream(solutionZip, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var entry = archive.Entries.Single(e => e.Name.Equals("customizations.xml", StringComparison.OrdinalIgnoreCase));
            using var input = entry.Open();
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = 64 * 1024 * 1024
            });
            var document = XDocument.Load(reader);
            foreach (var info in document.Descendants().Where(e => e.Name.LocalName.Equals("EntityInfo", StringComparison.OrdinalIgnoreCase)))
            {
                if (info.Elements().Any(table => table.Name != "entity" ||
                    table.Elements().Any(setting => setting.Name != "attributes" && setting.Name != "EnforceStateTransitions")))
                    throw new InvalidOperationException("Table settings cannot be imported through a generated solution.");
            }
        }
    }
}
