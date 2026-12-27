#nullable enable
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal sealed record GuidPreservationDecision(
        bool Preserve,
        Guid? AssignedId,
        string Reason);

    internal sealed record IdMapEntry(
        [property: JsonPropertyName("newGuid")] string NewGuid,
        [property: JsonPropertyName("componentType")] string ComponentType,
        [property: JsonPropertyName("logicalName")]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? LogicalName = null);

    internal sealed record IdMapPersistedEntry(
        [property: JsonPropertyName("oldGuid")] string OldGuid,
        [property: JsonPropertyName("newGuid")] string NewGuid,
        [property: JsonPropertyName("componentType")] string ComponentType,
        [property: JsonPropertyName("logicalName")]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? LogicalName = null);

    /// <summary>
    /// Canonical id-map.json store for Solution REA.
    /// Schema v2 persists full table-scoped provenance:
    /// { "schemaVersion": 2, "entries": [ { "oldGuid": "...", "newGuid": "...", "componentType": "...", "logicalName": "..." } ] }
    /// Backward-compatible with legacy v1 map files: { "&lt;oldGuid&gt;": { "newGuid": "...", "componentType": "...", "logicalName": "..." } }.
    /// </summary>
    internal sealed class IdMapStore
    {
        public const int CurrentSchemaVersion = 2;

        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private static readonly Regex GuidRegex = new(
            @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b",
            RegexOptions.Compiled);

        private readonly Dictionary<(string ComponentType, string OldGuid), IdMapEntry> _entriesByTable =
            new(TableGuidKeyComparer.Instance);
        private readonly Dictionary<string, List<IdMapEntry>> _entriesByOldGuid =
            new(StringComparer.OrdinalIgnoreCase);

        private sealed class TableGuidKeyComparer : IEqualityComparer<(string ComponentType, string OldGuid)>
        {
            public static readonly TableGuidKeyComparer Instance = new();
            public bool Equals((string ComponentType, string OldGuid) x, (string ComponentType, string OldGuid) y) =>
                string.Equals(x.ComponentType, y.ComponentType, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.OldGuid, y.OldGuid, StringComparison.OrdinalIgnoreCase);
            public int GetHashCode((string ComponentType, string OldGuid) obj) =>
                HashCode.Combine(
                    StringComparer.OrdinalIgnoreCase.GetHashCode(obj.ComponentType ?? ""),
                    StringComparer.OrdinalIgnoreCase.GetHashCode(obj.OldGuid ?? ""));
        }

        public int Count => _entriesByTable.Count;

        /// <summary>
        /// Unambiguous oldGuid -> IdMapEntry view. Entries whose oldGuid maps to multiple distinct
        /// newGuids across different tables are intentionally excluded so callers never pick an arbitrary table.
        /// </summary>
        public IReadOnlyDictionary<string, IdMapEntry> Entries
        {
            get
            {
                var result = new Dictionary<string, IdMapEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in _entriesByOldGuid)
                {
                    if (TryGetUnambiguousEntry(kv.Key, out var entry) && entry != null)
                        result[kv.Key] = entry;
                }
                return result;
            }
        }

        public IReadOnlyList<IdMapPersistedEntry> AllEntries =>
            _entriesByTable
                .OrderBy(kv => kv.Key.ComponentType, StringComparer.OrdinalIgnoreCase)
                .ThenBy(kv => kv.Key.OldGuid, StringComparer.OrdinalIgnoreCase)
                .Select(kv => new IdMapPersistedEntry(
                    OldGuid: kv.Key.OldGuid,
                    NewGuid: kv.Value.NewGuid,
                    ComponentType: kv.Value.ComponentType,
                    LogicalName: kv.Value.LogicalName))
                .ToList();

        public void Record(Guid oldId, Guid newId, string componentType, string? logicalName = null)
        {
            if (oldId == Guid.Empty) throw new ArgumentException("oldId cannot be empty.", nameof(oldId));
            if (newId == Guid.Empty) throw new ArgumentException("newId cannot be empty.", nameof(newId));
            if (string.IsNullOrWhiteSpace(componentType)) throw new ArgumentException("componentType is required.", nameof(componentType));

            var key = oldId.ToString("D").ToLowerInvariant();
            var normalizedType = componentType.Trim();
            var entry = new IdMapEntry(
                newId.ToString("D").ToLowerInvariant(),
                normalizedType,
                string.IsNullOrWhiteSpace(logicalName) ? null : logicalName.Trim());

            _entriesByTable[(normalizedType, key)] = entry;

            if (!_entriesByOldGuid.TryGetValue(key, out var list))
            {
                list = [];
                _entriesByOldGuid[key] = list;
            }
            var existingIdx = list.FindIndex(e => string.Equals(e.ComponentType, normalizedType, StringComparison.OrdinalIgnoreCase));
            if (existingIdx >= 0)
                list[existingIdx] = entry;
            else
                list.Add(entry);
        }

        public bool IsAmbiguous(Guid oldId)
        {
            if (oldId == Guid.Empty) return false;
            return IsAmbiguous(oldId.ToString("D"));
        }

        internal bool IsAmbiguous(string oldGuid)
        {
            if (string.IsNullOrWhiteSpace(oldGuid) || !_entriesByOldGuid.TryGetValue(oldGuid.Trim(), out var list) || list.Count <= 1)
                return false;
            var firstNew = list[0].NewGuid;
            for (var i = 1; i < list.Count; i++)
            {
                if (!string.Equals(list[i].NewGuid, firstNew, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public bool TryGetUnambiguousEntry(string oldGuid, out IdMapEntry? entry)
        {
            entry = null;
            if (string.IsNullOrWhiteSpace(oldGuid)) return false;
            if (!_entriesByOldGuid.TryGetValue(oldGuid.Trim(), out var list) || list.Count == 0)
                return false;
            if (list.Count == 1)
            {
                entry = list[0];
                return true;
            }
            // Multiple tables share oldGuid: only unambiguous if every table maps to the exact same newGuid
            var firstNew = list[0].NewGuid;
            for (var i = 1; i < list.Count; i++)
            {
                if (!string.Equals(list[i].NewGuid, firstNew, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            entry = list[0];
            return true;
        }

        public bool TryResolve(Guid oldId, out Guid newId)
        {
            newId = Guid.Empty;
            if (oldId == Guid.Empty) return false;
            if (TryGetUnambiguousEntry(oldId.ToString("D"), out var entry) &&
                entry != null &&
                Guid.TryParse(entry.NewGuid, out var parsed))
            {
                newId = parsed;
                return true;
            }
            return false;
        }

        /// <summary>
        /// R3-02 / R4-01: Resolves a source GUID strictly within the specified Dataverse table / componentType
        /// so identical GUIDs across different tables never collide or masquerade as verified provenance.
        /// </summary>
        public bool TryResolveForTable(string componentType, Guid oldId, out Guid newId)
        {
            newId = Guid.Empty;
            if (string.IsNullOrWhiteSpace(componentType) || oldId == Guid.Empty)
                return false;
            var key = (componentType.Trim(), oldId.ToString("D").ToLowerInvariant());
            if (_entriesByTable.TryGetValue(key, out var entry) && Guid.TryParse(entry.NewGuid, out var parsed))
            {
                newId = parsed;
                return true;
            }
            return false;
        }

        public string RewriteGuidsInText(string text, out int replacementCount)
        {
            var count = 0;
            if (string.IsNullOrEmpty(text) || _entriesByTable.Count == 0)
            {
                replacementCount = 0;
                return text;
            }

            var rewritten = GuidRegex.Replace(text, match =>
            {
                if (TryGetUnambiguousEntry(match.Value, out var entry) && entry != null)
                {
                    count++;
                    return entry.NewGuid;
                }
                return match.Value;
            });

            replacementCount = count;
            return rewritten;
        }

        public string ToJson()
        {
            var payload = new
            {
                schemaVersion = CurrentSchemaVersion,
                entries = AllEntries
            };
            return JsonSerializer.Serialize(payload, SerializerOptions);
        }

        public void SaveToFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("filePath is required.", nameof(filePath));

            var fullPath = Path.GetFullPath(filePath);
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            var tmpPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmpPath, ToJson(), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tmpPath, fullPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
        }

        public static IdMapStore LoadFromFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return new IdMapStore();

            return LoadFromFileStrict(filePath);
        }

        public static IdMapStore LoadFromFileStrict(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("IdMap file path is required.", nameof(filePath));
            if (!File.Exists(filePath))
                throw new FileNotFoundException($"IdMap file '{filePath}' does not exist.", filePath);

            var json = File.ReadAllText(filePath);
            if (string.IsNullOrWhiteSpace(json))
                throw new InvalidDataException($"IdMap file '{filePath}' is empty.");

            return ParseJson(json);
        }

        public static IdMapStore ParseJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new InvalidDataException("IdMap JSON content cannot be empty.");

            if (HasDuplicateJsonProperties(json, out var dupKey))
                throw new InvalidDataException($"Duplicate JSON property '{dupKey}' is not allowed in IdMap.");

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("IdMap JSON root must be a JSON object.");

            var store = new IdMapStore();

            if (root.TryGetProperty("schemaVersion", out var versionEl))
            {
                if (versionEl.ValueKind != JsonValueKind.Number || !versionEl.TryGetInt32(out var version))
                    throw new InvalidDataException($"Invalid IdMap schemaVersion '{versionEl.GetRawText()}'. Expected integer {CurrentSchemaVersion}.");
                if (version != CurrentSchemaVersion)
                    throw new InvalidDataException($"Unsupported IdMap schemaVersion '{version}'. Supported version is {CurrentSchemaVersion}.");
                if (!root.TryGetProperty("entries", out var entriesEl) || entriesEl.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("IdMap schemaVersion 2 requires an 'entries' JSON array.");

                var index = 0;
                foreach (var item in entriesEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                        throw new InvalidDataException($"IdMap entries[{index}] must be a JSON object.");

                    var oldRaw = GetRequiredString(item, "oldGuid", $"entries[{index}].oldGuid");
                    var newRaw = GetRequiredString(item, "newGuid", $"entries[{index}].newGuid");
                    var componentType = GetRequiredString(item, "componentType", $"entries[{index}].componentType");
                    var logicalName = GetOptionalString(item, "logicalName", $"entries[{index}].logicalName");

                    if (!Guid.TryParse(oldRaw, out var oldId) || oldId == Guid.Empty)
                        throw new InvalidDataException($"IdMap entries[{index}].oldGuid '{oldRaw}' is not a valid non-empty GUID.");
                    if (!Guid.TryParse(newRaw, out var newId) || newId == Guid.Empty)
                        throw new InvalidDataException($"IdMap entries[{index}].newGuid '{newRaw}' is not a valid non-empty GUID.");

                    if (store.TryResolveForTable(componentType, oldId, out var existingNewId) && existingNewId != newId)
                        throw new InvalidDataException(
                            $"Conflicting duplicate IdMap entry for ({componentType}, {oldId:D}): '{existingNewId:D}' vs '{newId:D}'.");

                    store.Record(oldId, newId, componentType, logicalName);
                    index++;
                }

                return store;
            }

            // Legacy v1 format: { "<oldGuid>": { "newGuid": "...", "componentType": "...", "logicalName": "..." } }
            foreach (var prop in root.EnumerateObject())
            {
                if (!Guid.TryParse(prop.Name, out var oldId) || oldId == Guid.Empty)
                    throw new InvalidDataException($"Legacy IdMap key '{prop.Name}' is not a valid non-empty GUID.");
                if (prop.Value.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException($"Legacy IdMap entry '{prop.Name}' must be a JSON object.");

                var newRaw = GetRequiredString(prop.Value, "newGuid", $"{prop.Name}.newGuid");
                var componentType = GetRequiredString(prop.Value, "componentType", $"{prop.Name}.componentType");
                var logicalName = GetOptionalString(prop.Value, "logicalName", $"{prop.Name}.logicalName");

                if (!Guid.TryParse(newRaw, out var newId) || newId == Guid.Empty)
                    throw new InvalidDataException($"Legacy IdMap entry '{prop.Name}.newGuid' ('{newRaw}') is not a valid non-empty GUID.");

                if (store.TryResolveForTable(componentType, oldId, out var existingNewId) && existingNewId != newId)
                    throw new InvalidDataException(
                        $"Conflicting duplicate legacy IdMap entry for ({componentType}, {oldId:D}): '{existingNewId:D}' vs '{newId:D}'.");

                store.Record(oldId, newId, componentType, logicalName);
            }

            return store;
        }

        private static string GetRequiredString(JsonElement obj, string propName, string path)
        {
            if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind != JsonValueKind.String)
                throw new InvalidDataException($"IdMap field '{path}' must be a non-empty string.");
            var val = prop.GetString();
            if (string.IsNullOrWhiteSpace(val))
                throw new InvalidDataException($"IdMap field '{path}' cannot be empty or whitespace.");
            return val.Trim();
        }

        private static string? GetOptionalString(JsonElement obj, string propName, string path)
        {
            if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind == JsonValueKind.Null)
                return null;
            if (prop.ValueKind != JsonValueKind.String)
                throw new InvalidDataException($"IdMap field '{path}' must be a string or null.");
            return prop.GetString();
        }

        /// <summary>
        /// R5-07: Lightweight Utf8JsonReader scan rejecting duplicate property names within any JSON object.
        /// </summary>
        internal static bool HasDuplicateJsonProperties(string json, out string? duplicateKey)
        {
            duplicateKey = null;
            if (string.IsNullOrWhiteSpace(json))
                return false;

            var bytes = System.Text.Encoding.UTF8.GetBytes(json);
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var objectKeyStack = new Stack<HashSet<string>>();

            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                        objectKeyStack.Push(new HashSet<string>(StringComparer.Ordinal));
                        break;
                    case JsonTokenType.EndObject:
                        if (objectKeyStack.Count > 0)
                            objectKeyStack.Pop();
                        break;
                    case JsonTokenType.PropertyName:
                        var name = reader.GetString() ?? "";
                        if (objectKeyStack.Count > 0 && !objectKeyStack.Peek().Add(name))
                        {
                            duplicateKey = name;
                            return true;
                        }
                        break;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Determines whether an entity record can preserve its original GUID on Create in env_target,
    /// checks for collisions, and falls back safely to a freshly generated GUID + id-map.json entry.
    /// </summary>
    internal static class GuidPreservationHelper
    {
        private static readonly HashSet<string> SupportedSystemEntities = new(StringComparer.OrdinalIgnoreCase)
        {
            "systemform",
            "savedquery",
            "savedqueryvisualization",
            "userquery",
            "role",
            "workflow",
            "webresource",
            "fieldsecurityprofile",
            "environmentvariabledefinition",
            "environmentvariablevalue",
            "connectionreference",
            "sla",
            "slaitem",
            "routingrule",
            "routingruleitem",
            "convertrule",
            "convertruleitem",
            "queue",
            "template",
            "report",
            "duplicaterule",
            "duplicaterulecondition"
        };

        private static readonly HashSet<string> PlatformGeneratedEntities = new(StringComparer.OrdinalIgnoreCase)
        {
            "canvasapp",
            "pluginassembly",
            "pluginpackage",
            "plugintype",
            "sdkmessageprocessingstep",
            "sdkmessageprocessingstepimage",
            "customcontrol",
            "connector"
        };

        /// <summary>
        /// Returns true if Dataverse permits setting an explicit Id on Create for this entity
        /// (supported system customization/config tables or publisher-prefixed custom tables).
        /// </summary>
        public static bool SupportsExplicitId(string entityLogicalName)
        {
            if (string.IsNullOrWhiteSpace(entityLogicalName))
                return false;

            var name = entityLogicalName.Trim();
            if (PlatformGeneratedEntities.Contains(name))
                return false;
            if (SupportedSystemEntities.Contains(name))
                return true;

            // Publisher-prefixed custom tables (e.g. "abc_configuration") support explicit GUIDs on Create
            var underscoreIdx = name.IndexOf('_');
            return underscoreIdx > 0 && underscoreIdx < name.Length - 1;
        }

        /// <summary>
        /// Decides whether <paramref name="sourceId"/> can be preserved on Create in <paramref name="orgService"/>.
        /// If the entity supports explicit IDs and no record with <paramref name="sourceId"/> exists on target,
        /// returns Preserve=true with AssignedId=sourceId; otherwise falls back cleanly.
        /// </summary>
        public static GuidPreservationDecision ResolveCreateId(
            IOrganizationService orgService,
            string entityLogicalName,
            Guid sourceId)
        {
            ArgumentNullException.ThrowIfNull(orgService);

            if (sourceId == Guid.Empty)
                return new GuidPreservationDecision(false, null, "empty_source_id");

            if (!SupportsExplicitId(entityLogicalName))
                return new GuidPreservationDecision(false, null, "platform_generated_id");

            if (ExistsOnTarget(orgService, entityLogicalName.Trim(), sourceId))
                return new GuidPreservationDecision(false, null, "target_id_collision");

            return new GuidPreservationDecision(true, sourceId, "preserved");
        }

        /// <summary>
        /// Applies the preservation decision onto <paramref name="targetEntity"/> before Create.
        /// </summary>
        public static GuidPreservationDecision ApplyCreateId(
            IOrganizationService orgService,
            Entity targetEntity,
            Guid sourceId)
        {
            ArgumentNullException.ThrowIfNull(targetEntity);
            var decision = ResolveCreateId(orgService, targetEntity.LogicalName, sourceId);
            if (decision.Preserve && decision.AssignedId.HasValue)
                targetEntity.Id = decision.AssignedId.Value;
            return decision;
        }

        /// <summary>
        /// Records a mapping into <paramref name="idMap"/> when the created ID differs from <paramref name="sourceId"/>.
        /// </summary>
        public static bool RecordIfChanged(
            IdMapStore? idMap,
            Guid sourceId,
            Guid createdId,
            string componentType,
            string? logicalName = null)
        {
            if (idMap == null || sourceId == Guid.Empty || createdId == Guid.Empty || sourceId == createdId)
                return false;

            idMap.Record(sourceId, createdId, componentType, logicalName);
            return true;
        }

        private static bool ExistsOnTarget(IOrganizationService orgService, string entityLogicalName, Guid id)
        {
            try
            {
                var row = orgService.Retrieve(entityLogicalName, id, new ColumnSet(false));
                return row != null;
            }
            catch (FaultException<OrganizationServiceFault> ex) when (IsNotFoundFault(ex))
            {
                return false;
            }
        }

        private static bool IsNotFoundFault(FaultException<OrganizationServiceFault> ex) =>
            // R4-08: ONLY treat Dataverse ObjectDoesNotExist (-2147220969 / 0x80040217) as record absent
            ex.Detail?.ErrorCode == -2147220969;
    }
}
