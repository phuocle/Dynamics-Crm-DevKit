#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed class UserSettingsFiles(string workspace, string env)
{
    internal const int Limit = 5 * 1024 * 1024;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, AllowDuplicateProperties = false, PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };
    internal string Root { get; } = Path.GetFullPath(DevKitWorkspaceHelper.ResolveWorkspace(workspace));
    internal string Resource => DevKitWorkspaceHelper.GetResourceDirectory(Root, env, "user_setting");
    internal string Presets => Path.Combine(Root, ".devkit", "presets", "user_setting");

    internal static string CheckName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 64 || !char.IsAsciiLetterOrDigit(name[0]) ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_') ||
            System.Text.RegularExpressions.Regex.IsMatch(name, "^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new InvalidDataException("Use a preset ID of 1-64 letters, digits, underscores or hyphens starting with a letter or digit.");
        return name;
    }

    internal string Checked(string path)
    {
        var full = Path.GetFullPath(path, Root);
        var relative = Path.GetRelativePath(Root, full);
        if (Path.IsPathRooted(relative) || !full.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a JSON file within the workspace.");
        var current = Root;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') || part.Contains(':'))
                throw new InvalidDataException("Invalid workspace path.");
            current = Path.Combine(current, part);
            if ((File.Exists(current) || Directory.Exists(current)) &&
                File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Workspace paths cannot traverse symbolic links or junctions.");
        }
        return full;
    }

    internal string Read(string path)
    {
        using var stream = File.OpenRead(Checked(path));
        if (stream.Length > Limit) throw new InvalidDataException("Files cannot exceed 5 MB.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal string Write(string path, object data, bool replace = false)
    {
        var full = Checked(path);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data, Json);
        if (bytes.Length > Limit) throw new InvalidDataException("Files cannot exceed 5 MB.");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(temp, full, replace);
                    break;
                }
                catch (Exception ex) when (replace && attempt < 6 && (ex is UnauthorizedAccessException or IOException))
                {
                    System.Threading.Thread.Sleep(attempt * 15);
                }
            }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return full;
    }

    internal static Dictionary<string, object?> Values(JsonElement? input, bool portable = true)
    {
        if (input is not { ValueKind: JsonValueKind.Object } fields) throw new InvalidDataException("Expected a settings object.");
        var values = new Dictionary<string, object?>();
        foreach (var field in fields.EnumerateObject())
        {
            var name = field.Name;
            if (!UserSettingsSelection.Keys.Contains(name) || UserSettingsInput.ReadValue(name, field.Value) is not { } value ||
                (portable && (name is "transaction_currency_id" or "time_zone") && value is not string) ||
                !values.TryAdd(name, value))
                throw new InvalidDataException($"Invalid, duplicate or excluded setting '{name}'. Portable files require currency ISO and time zone standard name.");
        }
        if (values.Count == 0) throw new InvalidDataException("The selection contains no transferable settings.");
        if (UserSettingsValues.ValidatePairs(new Entity(), values, undo: true) != null)
            throw new InvalidDataException("Invalid workday or number separator pair.");
        return values;
    }
}
