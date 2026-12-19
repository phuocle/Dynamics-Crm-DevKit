using ModelContextProtocol.Server;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Resources
{
    [McpServerResourceType]
    public class SchemaResources
    {
        [McpServerResource(
            MimeType = "application/xml",
            Name = "formxml_schema",
            Title = "Dataverse FormXML Schema",
            UriTemplate = "schema://formxml"),
        Description(
            "Returns the XML schema defining the structure of Dataverse forms. " +
            "FormType is the root element. Structure: form > tabs > tab > columns > column > " +
            "sections > section > rows > row > cell > control. " +
            "Advanced/edge-case XSD reference: standard edits via manage_ui(resource='form') use JSON operations (see docs://instructions_for_formxml) and validate XSD server-side.")]
        public async Task<string> FormXmlSchema()
        {
            return await ReadEmbeddedResourceAsync("FormXml.xsd") ?? "Schema not found";
        }

        [McpServerResource(
            MimeType = "application/xml",
            Name = "layoutxml_schema",
            Title = "Dataverse LayoutXML Schema",
            UriTemplate = "schema://layoutxml"),
        Description(
            "Returns the XML schema defining the column layout of Dataverse views. " +
            "Structure: grid > row > cell (with name and width attributes). " +
            "Optional XSD reference when authoring custom payload.layoutxml on manage_ui(resource='view') create/update; omitted layoutxml is auto-generated from FetchXML.")]
        public async Task<string> LayoutXmlSchema()
        {
            return await ReadEmbeddedResourceAsync("LayoutXml.xsd") ?? "Schema not found";
        }

        [McpServerResource(
            MimeType = "application/xml",
            Name = "fetchxml_schema",
            Title = "Dataverse FetchXML Schema",
            UriTemplate = "schema://fetchxml"),
        Description(
            "Returns the XML schema defining the FetchXML query language. " +
            "Structure: fetch > entity > attribute, filter, link-entity, order. " +
            "Note: The query_data(mode='fetchxml') tool description and read_instruction(name='docs://data_operations_guide', section='fetchxml_query') provide a curated guide. " +
            "This schema is for advanced/edge cases.")]
        public async Task<string> FetchXmlSchema()
        {
            return await ReadEmbeddedResourceAsync("Fetch.xsd") ?? "Schema not found";
        }

        [McpServerResource(MimeType = "application/xml", Name = "dialogxml_schema",
            Title = "Native dialog structural schema", UriTemplate = "schema://dialogxml"),
         Description("Structural profile for inner systemform type 8 XML. Use manage_ui dialog validate for semantic checks.")]
        public async Task<string> DialogXmlSchema() =>
            await ReadEmbeddedResourceAsync("DialogType8.xsd") ?? throw new InvalidDataException("Dialog schema missing.");

        internal static async Task<string> ReadEmbeddedResourceAsync(string fileName)
        {
            var assembly = Assembly.GetExecutingAssembly();
            var resourceName = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(fileName));
            if (resourceName == null) return null;

            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null) return null;

            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync();
        }
    }
}
