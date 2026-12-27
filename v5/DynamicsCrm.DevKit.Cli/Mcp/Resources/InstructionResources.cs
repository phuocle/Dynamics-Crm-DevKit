using System;
using System.IO;

namespace DynamicsCrm.DevKit.Cli.Mcp.Resources
{
    /// <summary>
    /// Embedded Markdown instruction loaders backing <see cref="Tools.ReadInstructionTool"/>.
    /// Root docs:// guides are intentionally NOT registered as MCP resources so clients
    /// must read specific H2 sections via read_instruction(name, section).
    /// </summary>
    public class InstructionResources
    {
        private static string ReadInstruction(string fileName)
        {
            var resourceName = $"DynamicsCrm.DevKit.Cli.Mcp.Resources.Instructions.{fileName}";
            using var stream = typeof(InstructionResources).Assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Embedded instruction resource not found: {resourceName}");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        public static string ManageRibbonInstructions() => ReadInstruction("instructions_for_manage_ribbon.md");

        public static string ManageCommandInstructions() => ReadInstruction("instructions_for_manage_command.md");

        public static string ManageReportInstructions() => ReadInstruction("instructions_for_manage_report.md");

        public static string ManageDocumentTemplateInstructions() => ReadInstruction("instructions_for_manage_document_template.md");

        public static string ManageWebResourceInstructions() => ReadInstruction("instructions_for_manage_webresource.md");

        public static string ManageAdminInstructions() => ReadInstruction("instructions_for_manage_admin.md");

        public static string ManageAppInstructions() => ReadInstruction("instructions_for_manage_app.md");

        public static string DialogInstructions() => ReadInstruction("instructions_for_dialogxml.md");

        public static string FormXmlInstructions() => ReadInstruction("instructions_for_formxml.md");

        public static string ViewInstructions() => ReadInstruction("instructions_for_views.md");

        public static string SchemaToolsGuide() => ReadInstruction("schema_tools_guide.md");

        public static string DataOperationsGuide() => ReadInstruction("data_operations_guide.md");

        public static string ServerLogicGuide() => ReadInstruction("server_logic_guide.md");

        public static string SqlInstructions() => ReadInstruction("instructions_for_sql.md");

        public static string SolutionReaGuide() => ReadInstruction("solution_rea_guide.md");
    }
}
