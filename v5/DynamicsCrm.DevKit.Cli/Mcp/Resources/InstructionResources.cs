using ModelContextProtocol.Server;
using System;
using System.ComponentModel;
using System.IO;

namespace DynamicsCrm.DevKit.Cli.Mcp.Resources
{
    [McpServerResourceType]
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

        [McpServerResource(
            MimeType = "text/markdown",
            Name = "instructions_for_manage_ribbon",
            Title = "Instructions for classic ribbon operations",
            UriTemplate = "docs://instructions_for_manage_ribbon"),
        Description("Operation fields, examples, and publish workflow for manage_commanding(resource='ribbon'). Read before updating classic ribbon buttons.")]
        public static string ManageRibbonInstructions() => ReadInstruction("instructions_for_manage_ribbon.md");

        [McpServerResource(
            MimeType = "text/markdown",
            Name = "instructions_for_manage_command",
            Title = "Instructions for modern command bar appactions",
            UriTemplate = "docs://instructions_for_manage_command"),
        Description("Create, update, and delete examples and dependency handling for manage_commanding(resource='command').")]
        public static string ManageCommandInstructions() => ReadInstruction("instructions_for_manage_command.md");

        [McpServerResource(
            MimeType = "text/markdown",
            Name = "instructions_for_manage_report",
            Title = "Instructions for SSRS reports and local RDL datasets",
            UriTemplate = "docs://instructions_for_manage_report"),
        Description("Local RDL and dataset workflows, FetchXML support, and Dataverse report deployment for manage_assets(resource='report').")]
        public static string ManageReportInstructions() => ReadInstruction("instructions_for_manage_report.md");

        [McpServerResource(
            MimeType = "text/markdown",
            Name = "instructions_for_manage_webresource",
            Title = "Instructions for Dataverse web resources",
            UriTemplate = "docs://instructions_for_manage_webresource"),
        Description("Create, update, and delete payload examples for manage_assets(resource='webresource').")]
        public static string ManageWebResourceInstructions() => ReadInstruction("instructions_for_manage_webresource.md");

        [McpServerResource(
            MimeType = "text/markdown",
            Name = "instructions_for_manage_admin",
            Title = "Instructions for roles, environment variables, and publishing",
            UriTemplate = "docs://instructions_for_manage_admin"),
        Description("Payload examples for manage_admin roles and environment variables, plus publish inputs.")]
        public static string ManageAdminInstructions() => ReadInstruction("instructions_for_manage_admin.md");

        [McpServerResource(
            MimeType = "text/markdown",
            Name = "instructions_for_manage_app",
            Title = "Instructions for manage_ui(resource='app')",
            UriTemplate = "docs://instructions_for_manage_app"),
        Description(
            "Rules and examples for managing model-driven apps and app navigation through manage_ui(resource='app'). " +
            "Read this before creating or modifying model-driven apps, sitemaps, or app navigation.")]
        public static string ManageAppInstructions() => ReadInstruction("instructions_for_manage_app.md");

        [McpServerResource(
            MimeType = "text/markdown",
            Name = "formxml_instructions",
            Title = "Instructions for manipulating Dataverse FormXML",
            UriTemplate = "docs://instructions_for_formxml"),
        Description(
            "Rules and best practices for modifying Dataverse form XML definitions. " +
            "Read this before making any changes to FormXML via manage_ui(resource='form').")]
        public static string FormXmlInstructions() => ReadInstruction("instructions_for_formxml.md");

        [McpServerResource(
            MimeType = "text/markdown",
            Name = "layoutxml_instructions",
            Title = "Instructions for manipulating Dataverse View LayoutXML",
            UriTemplate = "docs://instructions_for_views"),
        Description(
            "Rules and best practices for modifying Dataverse view definitions. " +
            "Read this before creating or modifying views via manage_ui(resource='view').")]
        public static string ViewInstructions() => ReadInstruction("instructions_for_views.md");

        [McpServerResource(
            MimeType = "text/markdown",
            Name = "schema_tools_guide",
            Title = "Guide for Dataverse schema tools (manage_schema(resource='table'), manage_schema(resource='column'), manage_schema(resource='relationship'))",
            UriTemplate = "docs://schema_tools_guide"),
        Description(
            "Rules, type matrices, and immutable property lists for schema tools. " +
            "Read before complex table, column, or relationship changes and when resolving schema errors.")]
        public static string SchemaToolsGuide() => ReadInstruction("schema_tools_guide.md");

        [McpServerResource(
            MimeType = "text/markdown",
            Name = "data_operations_guide",
            Title = "Guide for Dataverse data operations (manage_data(resource='record'), query_data)",
            UriTemplate = "docs://data_operations_guide"),
        Description(
            "Field type formats, FetchXML relationship joins, and search syntax. " +
            "Read when constructing record values, FetchXML joins, or Dataverse Search queries.")]
        public static string DataOperationsGuide() => ReadInstruction("data_operations_guide.md");

        [McpServerResource(
            MimeType = "text/markdown",
            Name = "server_logic_guide",
            Title = "Guide for server-side logic tools (plugins, workflows, flows, BPFs, business rules, custom APIs)",
            UriTemplate = "docs://server_logic_guide"),
        Description(
            "Custom API mutation payload examples, filtering patterns, list/detail modes, and entity scoping for server-logic tools.")]
        public static string ServerLogicGuide() => ReadInstruction("server_logic_guide.md");

        [McpServerResource(
            MimeType = "text/markdown",
            Name = "instructions_for_sql",
            Title = "Instructions for Dataverse SQL queries",
            UriTemplate = "docs://instructions_for_sql"),
        Description(
            "Rules, supported operators, and T-SQL conversion cheat sheet for query_data(mode='sql'). " +
            "Read this before writing complex SQL SELECT queries against Dataverse.")]
        public static string SqlInstructions() => ReadInstruction("instructions_for_sql.md");
    }
}
