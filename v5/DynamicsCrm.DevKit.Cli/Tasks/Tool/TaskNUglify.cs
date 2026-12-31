using NUglify;
using System;
using System.IO;
using System.Linq;
using System.Text;

namespace DynamicsCrm.DevKit.Cli.Tasks.Tool
{
    internal static class TaskNUglify
    {
        private static readonly string[] Supported = { ".html", ".css", ".js" };

        internal static void Run(string source, string destination)
        {
            if (!File.Exists(source))
                throw new FileNotFoundException($"Source file not found: {source}");

            var extension = Path.GetExtension(source).ToLowerInvariant();
            if (!Supported.Contains(extension))
                throw new NotSupportedException($"Unsupported extension: {extension}. Supported: {string.Join(", ", Supported)}");

            SpectreLog.ActionWithLevel0("Source", source);
            SpectreLog.ActionWithLevel0("Type", extension);

            var content = File.ReadAllText(source);
            UglifyResult result = extension switch
            {
                ".html" => Uglify.Html(content),
                ".css" => Uglify.Css(content),
                _ => Uglify.Js(content)
            };

            if (result.HasErrors)
                throw new InvalidOperationException($"Minification failed: {string.Join("; ", result.Errors.Select(e => e.Message))}");

            ForceWriteAllText(destination, result.Code);
            SpectreLog.ActionWithLevel0("Done", destination);
        }

        internal static void ForceWriteAllText(string path, string content)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            if (File.Exists(path))
            {
                var attrs = File.GetAttributes(path);
                if ((attrs & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                    File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            }

            File.WriteAllText(path, content, Encoding.UTF8);
        }
    }
}
