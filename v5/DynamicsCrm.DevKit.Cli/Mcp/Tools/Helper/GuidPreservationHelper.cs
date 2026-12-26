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

    /// <summary>
    /// Canonical id-map.json store for Solution REA:
    /// { "&lt;oldGuid&gt;": { "newGuid": "&lt;newGuid&gt;", "componentType": "...", "logicalName": "..." } }
    /// </summary>
    internal sealed class IdMapStore
    {
        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private static readonly Regex GuidRegex = new(
            @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b",
            RegexOptions.Compiled);

        private readonly Dictionary<string, IdMapEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string ComponentType, string OldGuid), IdMapEntry> _entriesByTable =
            new(TableGuidKeyComparer.Instance);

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

        public int Count => _entries.Count;

        public IReadOnlyDictionary<string, IdMapEntry> Entries => _entries;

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
            _entries[key] = entry;
            _entriesByTable[(normalizedType, key)] = entry;
        }

        public bool TryResolve(Guid oldId, out Guid newId)
        {
            newId = Guid.Empty;
            if (oldId == Guid.Empty) return false;
            if (_entries.TryGetValue(oldId.ToString("D"), out var entry) && Guid.TryParse(entry.NewGuid, out var parsed))
            {
                newId = parsed;
                return true;
            }
            return false;
        }

        /// <summary>
        /// R3-02: Resolves a source GUID strictly within the specified Dataverse table / componentType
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
            if (string.IsNullOrEmpty(text) || _entries.Count == 0)
            {
                replacementCount = 0;
                return text;
            }

            var rewritten = GuidRegex.Replace(text, match =>
            {
                if (_entries.TryGetValue(match.Value, out var entry))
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
            var sorted = new SortedDictionary<string, IdMapEntry>(_entries, StringComparer.OrdinalIgnoreCase);
            return JsonSerializer.Serialize(sorted, SerializerOptions);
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
                File.WriteAllText(tmpPath, ToJson());
                File.Move(tmpPath, fullPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
        }

        public static IdMapStore LoadFromFile(string filePath)
        {
            var store = new IdMapStore();
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return store;

            var json = File.ReadAllText(filePath);
            if (string.IsNullOrWhiteSpace(json))
                return store;

            var dict = JsonSerializer.Deserialize<Dictionary<string, IdMapEntry>>(json);
            if (dict == null) return store;

            foreach (var kv in dict)
            {
                if (Guid.TryParse(kv.Key, out var oldId) &&
                    kv.Value != null &&
                    Guid.TryParse(kv.Value.NewGuid, out var newId) &&
                    !string.IsNullOrWhiteSpace(kv.Value.ComponentType))
                {
                    store.Record(oldId, newId, kv.Value.ComponentType, kv.Value.LogicalName);
                }
            }

            return store;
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
            catch (FaultException ex) when (IsNotFoundMessage(ex.Message))
            {
                return false;
            }
        }

        private static bool IsNotFoundFault(FaultException<OrganizationServiceFault> ex)
        {
            // Dataverse ObjectDoesNotExist = -2147220969 (0x80040217)
            if (ex.Detail?.ErrorCode == -2147220969)
                return true;
            return IsNotFoundMessage(ex.Detail?.Message) || IsNotFoundMessage(ex.Message);
        }

        private static bool IsNotFoundMessage(string? message)
        {
            if (string.IsNullOrWhiteSpace(message)) return false;
            return message.Contains("Does Not Exist", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("0x80040217", StringComparison.OrdinalIgnoreCase);
        }
    }
}
