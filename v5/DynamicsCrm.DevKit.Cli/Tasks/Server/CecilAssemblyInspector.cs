using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.Models;
using Mono.Cecil;
using NuGet.Packaging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Tasks.Server
{
    internal sealed class InspectedAssemblyInfo
    {
        public string FilePath { get; init; }
        public string Name { get; init; }
        public string Version { get; init; }
        public string Culture { get; init; }
        public string PublicKeyToken { get; init; }
        public string FullName { get; init; }
        public byte[] RawBytes { get; init; }
        public DynamicsCrmDevKitPluginManagedIdentityAssemblyAttribute ManagedIdentityAttribute { get; init; }
        public List<InspectedPluginType> PluginTypes { get; init; } = new();
    }

    internal sealed class InspectedPluginType
    {
        public string FullName { get; init; }
        public string Name { get; init; }
        public bool IsWorkflow { get; init; }
        public List<CrmPluginRegistrationAttribute> Attributes { get; init; } = new();
    }

    internal static class CecilAssemblyInspector
    {
        internal static InspectedAssemblyInfo Inspect(string dllPath)
        {
            if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
                return null;

            var bytes = File.ReadAllBytes(dllPath);
            var searchDir = Path.GetDirectoryName(dllPath);
            return InspectBytes(bytes, dllPath, searchDir, customResolver: null);
        }

        internal static InspectedAssemblyInfo InspectNuget(string nupkgPath, string additionalSearchDirectory = null)
        {
            if (string.IsNullOrWhiteSpace(nupkgPath) || !File.Exists(nupkgPath))
                return null;

            using var fileStream = new FileStream(nupkgPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var packageArchiveReader = new PackageArchiveReader(fileStream);

            var dllEntries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var libFiles = packageArchiveReader.GetFiles("lib")
                .Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.StartsWith("lib/net462/", StringComparison.OrdinalIgnoreCase)
                           || f.StartsWith("lib\\net462\\", StringComparison.OrdinalIgnoreCase) ? 1 : 0);

            foreach (var libFile in libFiles)
            {
                var entry = packageArchiveReader.GetEntry(libFile);
                if (entry == null || string.IsNullOrEmpty(entry.Name)) continue;
                using var entryStream = entry.Open();
                using var ms = new MemoryStream();
                entryStream.CopyTo(ms);
                dllEntries[entry.Name] = ms.ToArray();
            }

            if (dllEntries.Count == 0)
                return null;

            var packageId = packageArchiveReader.NuspecReader.GetId();
            var expectedDllName = $"{packageId}.dll";
            string mainDllName = dllEntries.Keys.FirstOrDefault(k =>
                string.Equals(k, expectedDllName, StringComparison.OrdinalIgnoreCase));

            if (mainDllName == null)
            {
                var fileNameWithoutExtension = Path.GetFileNameWithoutExtension(nupkgPath);
                var nugetVersion = packageArchiveReader.NuspecReader.GetVersion();
                var versionSuffixes = new[]
                {
                    "." + nugetVersion.ToFullString(),
                    "." + nugetVersion.ToNormalizedString(),
                    "." + nugetVersion.Version.ToString()
                }.Distinct(StringComparer.OrdinalIgnoreCase);

                foreach (var suffix in versionSuffixes)
                {
                    if (fileNameWithoutExtension.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        var candidateDllName = fileNameWithoutExtension.Substring(0, fileNameWithoutExtension.Length - suffix.Length) + ".dll";
                        mainDllName = dllEntries.Keys.FirstOrDefault(k =>
                            string.Equals(k, candidateDllName, StringComparison.OrdinalIgnoreCase));
                        if (mainDllName != null) break;
                    }
                }
            }

            if (string.IsNullOrEmpty(mainDllName) || !dllEntries.TryGetValue(mainDllName, out var mainDllBytes))
                return null;

            using var resolver = new InMemoryNugetAssemblyResolver(dllEntries, additionalSearchDirectory);
            return InspectBytes(mainDllBytes, mainDllName, additionalSearchDirectory, resolver);
        }

        internal static InspectedAssemblyInfo InspectBytes(byte[] bytes, string filePath, string searchDirectory = null, IAssemblyResolver customResolver = null)
        {
            if (bytes == null || bytes.Length == 0)
                return null;

            DefaultAssemblyResolver ownedResolver = null;
            try
            {
                var resolver = customResolver;
                if (resolver == null)
                {
                    ownedResolver = new DefaultAssemblyResolver();
                    if (!string.IsNullOrEmpty(searchDirectory) && Directory.Exists(searchDirectory))
                        ownedResolver.AddSearchDirectory(searchDirectory);
                    resolver = ownedResolver;
                }

                using var ms = new MemoryStream(bytes, writable: false);
                using var module = ModuleDefinition.ReadModule(ms, new ReaderParameters
                {
                    AssemblyResolver = resolver,
                    ReadSymbols = false
                });

                var assembly = module.Assembly;
                var nameDef = assembly.Name;
                var name = nameDef.Name;
                var version = nameDef.Version?.ToString() ?? "0.0.0.0";
                var culture = string.IsNullOrEmpty(nameDef.Culture) ? "neutral" : nameDef.Culture;
                var publicKeyToken = nameDef.PublicKeyToken != null && nameDef.PublicKeyToken.Length > 0
                    ? Convert.ToHexString(nameDef.PublicKeyToken).ToLowerInvariant()
                    : "null";
                var fullName = $"{name}, Version={version}, Culture={culture}, PublicKeyToken={publicKeyToken}";

                var managedIdentity = ReadManagedIdentityAttribute(assembly);
                var pluginTypes = new List<InspectedPluginType>();
                foreach (var typeDef in EnumerateTypes(module.Types))
                {
                    if (!typeDef.HasCustomAttributes) continue;
                    var regAttrs = typeDef.CustomAttributes
                        .Where(a => string.Equals(a.AttributeType?.Name, nameof(CrmPluginRegistrationAttribute), StringComparison.Ordinal))
                        .Select(ConvertRegistrationAttribute)
                        .ToList();
                    if (regAttrs.Count == 0) continue;

                    pluginTypes.Add(new InspectedPluginType
                    {
                        FullName = NormalizeFullName(typeDef.FullName),
                        Name = typeDef.Name,
                        IsWorkflow = IsWorkflowType(typeDef),
                        Attributes = regAttrs
                    });
                }

                pluginTypes = pluginTypes.OrderBy(x => x.FullName).ToList();

                return new InspectedAssemblyInfo
                {
                    FilePath = filePath,
                    Name = name,
                    Version = version,
                    Culture = culture,
                    PublicKeyToken = publicKeyToken,
                    FullName = fullName,
                    RawBytes = bytes,
                    ManagedIdentityAttribute = managedIdentity,
                    PluginTypes = pluginTypes
                };
            }
            finally
            {
                ownedResolver?.Dispose();
            }
        }

        internal static string NormalizeFullName(string cecilFullName)
        {
            if (string.IsNullOrEmpty(cecilFullName)) return cecilFullName;
            return cecilFullName.Replace('/', '+');
        }

        internal static bool IsWorkflowType(TypeDefinition typeDef)
        {
            if (string.Equals(typeDef?.FullName, "System.Activities.CodeActivity", StringComparison.Ordinal))
                return true;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var current = typeDef?.BaseType;
            while (current != null && visited.Add(current.FullName))
            {
                if (string.Equals(current.FullName, "System.Activities.CodeActivity", StringComparison.Ordinal))
                    return true;
                try
                {
                    var resolved = current.Resolve();
                    current = resolved?.BaseType;
                }
                catch
                {
                    break;
                }
            }
            return false;
        }

        internal static CrmPluginRegistrationAttribute ConvertRegistrationAttribute(CustomAttribute data)
        {
            var attribute = new CrmPluginRegistrationAttribute();
            var arguments = data.HasConstructorArguments
                ? data.ConstructorArguments.ToArray()
                : Array.Empty<CustomAttributeArgument>();
            var hasNamedArgumentPluginType = false;
            var isCodeActivity = false;
            var isPlugin = false;

            if (arguments.Length == 8 && arguments[0].Type.Name == "String")
            {
                attribute.Message = arguments[0].Value as string;
                attribute.EntityLogicalName = arguments[1].Value as string;
                attribute.Stage = (StageEnum)Enum.ToObject(typeof(StageEnum), Convert.ToInt32(arguments[2].Value));
                attribute.ExecutionMode = (ExecutionModeEnum)Enum.ToObject(typeof(ExecutionModeEnum), Convert.ToInt32(arguments[3].Value));
                attribute.FilteringAttributes = arguments[4].Value as string;
                attribute.Name = arguments[5].Value as string;
                attribute.ExecutionOrder = Convert.ToInt32(arguments[6].Value);
                attribute.IsolationMode = (IsolationModeEnum)Enum.ToObject(typeof(IsolationModeEnum), Convert.ToInt32(arguments[7].Value));
                isPlugin = true;
            }
            else if (arguments.Length == 8 && arguments[0].Type.Name == "MessageNameEnum")
            {
                attribute.Message = Enum.ToObject(typeof(MessageNameEnum), Convert.ToInt32(arguments[0].Value)).ToString();
                attribute.EntityLogicalName = arguments[1].Value as string;
                attribute.Stage = (StageEnum)Enum.ToObject(typeof(StageEnum), Convert.ToInt32(arguments[2].Value));
                attribute.ExecutionMode = (ExecutionModeEnum)Enum.ToObject(typeof(ExecutionModeEnum), Convert.ToInt32(arguments[3].Value));
                attribute.FilteringAttributes = arguments[4].Value as string;
                attribute.Name = arguments[5].Value as string;
                attribute.ExecutionOrder = Convert.ToInt32(arguments[6].Value);
                attribute.IsolationMode = (IsolationModeEnum)Enum.ToObject(typeof(IsolationModeEnum), Convert.ToInt32(arguments[7].Value));
                isPlugin = true;
            }
            else if (arguments.Length == 5)
            {
                attribute.Name = arguments[0].Value as string;
                attribute.FriendlyName = arguments[1].Value as string;
                attribute.Description = arguments[2].Value as string;
                attribute.GroupName = arguments[3].Value as string;
                attribute.IsolationMode = (IsolationModeEnum)Enum.ToObject(typeof(IsolationModeEnum), Convert.ToInt32(arguments[4].Value));
                isCodeActivity = true;
            }
            else if (arguments.Length == 3)
            {
                attribute.Name = arguments[0].Value as string;
                attribute.Message = arguments[1].Value as string;
                attribute.PluginType = (PluginType)Enum.ToObject(typeof(PluginType), Convert.ToInt32(arguments[2].Value));
            }

            var namedArgs = new List<CustomAttributeNamedArgument>();
            if (data.HasProperties) namedArgs.AddRange(data.Properties);
            if (data.HasFields) namedArgs.AddRange(data.Fields);

            foreach (var namedArgument in namedArgs)
            {
                var rawValue = namedArgument.Argument.Value;
                switch (namedArgument.Name)
                {
                    case "Unregister":
                        attribute.Unregister = Convert.ToBoolean(rawValue);
                        break;
                    case "RunAs":
                        attribute.RunAs = rawValue as string;
                        break;
                    case "FriendlyName":
                        attribute.FriendlyName = rawValue as string;
                        break;
                    case "GroupName":
                        attribute.GroupName = rawValue as string;
                        break;
                    case "Description":
                        attribute.Description = rawValue as string;
                        break;
                    case "DeleteAsyncOperation":
                        attribute.DeleteAsyncOperation = Convert.ToBoolean(rawValue);
                        break;
                    case "Offline":
                        attribute.Offline = Convert.ToBoolean(rawValue);
                        break;
                    case "Server":
                        attribute.Server = Convert.ToBoolean(rawValue);
                        break;
                    case "Action":
                        attribute.Action = (PluginStepOperationEnum)Enum.ToObject(typeof(PluginStepOperationEnum), Convert.ToInt32(rawValue));
                        break;
                    case "IsolationMode":
                        attribute.IsolationMode = (IsolationModeEnum)Enum.ToObject(typeof(IsolationModeEnum), Convert.ToInt32(rawValue));
                        break;
                    case "Message":
                        attribute.Message = rawValue as string;
                        break;
                    case "EntityLogicalName":
                        attribute.EntityLogicalName = rawValue as string;
                        break;
                    case "FilteringAttributes":
                        attribute.FilteringAttributes = rawValue as string;
                        break;
                    case "Name":
                        attribute.Name = rawValue as string;
                        break;
                    case "ExecutionOrder":
                        attribute.ExecutionOrder = Convert.ToInt32(rawValue);
                        break;
                    case "Stage":
                        attribute.Stage = (StageEnum)Enum.ToObject(typeof(StageEnum), Convert.ToInt32(rawValue));
                        break;
                    case "ExecutionMode":
                        attribute.ExecutionMode = (ExecutionModeEnum)Enum.ToObject(typeof(ExecutionModeEnum), Convert.ToInt32(rawValue));
                        break;
                    case "UnSecureConfiguration":
                        attribute.UnSecureConfiguration = rawValue as string;
                        break;
                    case "SecureConfiguration":
                        attribute.SecureConfiguration = rawValue as string;
                        break;
                    case "Image1Name":
                        attribute.Image1Name = rawValue as string;
                        break;
                    case "Image1Alias":
                        attribute.Image1Alias = rawValue as string;
                        break;
                    case "Image1Type":
                        attribute.Image1Type = (ImageTypeEnum)Enum.ToObject(typeof(ImageTypeEnum), Convert.ToInt32(rawValue));
                        break;
                    case "Image1Attributes":
                        attribute.Image1Attributes = rawValue as string;
                        break;
                    case "Image2Name":
                        attribute.Image2Name = rawValue as string;
                        break;
                    case "Image2Alias":
                        attribute.Image2Alias = rawValue as string;
                        break;
                    case "Image2Type":
                        attribute.Image2Type = (ImageTypeEnum)Enum.ToObject(typeof(ImageTypeEnum), Convert.ToInt32(rawValue));
                        break;
                    case "Image2Attributes":
                        attribute.Image2Attributes = rawValue as string;
                        break;
                    case "Image3Name":
                        attribute.Image3Name = rawValue as string;
                        break;
                    case "Image3Alias":
                        attribute.Image3Alias = rawValue as string;
                        break;
                    case "Image3Type":
                        attribute.Image3Type = (ImageTypeEnum)Enum.ToObject(typeof(ImageTypeEnum), Convert.ToInt32(rawValue));
                        break;
                    case "Image3Attributes":
                        attribute.Image3Attributes = rawValue as string;
                        break;
                    case "Image4Name":
                        attribute.Image4Name = rawValue as string;
                        break;
                    case "Image4Alias":
                        attribute.Image4Alias = rawValue as string;
                        break;
                    case "Image4Type":
                        attribute.Image4Type = (ImageTypeEnum)Enum.ToObject(typeof(ImageTypeEnum), Convert.ToInt32(rawValue));
                        break;
                    case "Image4Attributes":
                        attribute.Image4Attributes = rawValue as string;
                        break;
                    case "PluginType":
                        hasNamedArgumentPluginType = true;
                        attribute.PluginType = (PluginType)Enum.ToObject(typeof(PluginType), Convert.ToInt32(rawValue));
                        break;
                    case "DataSource":
                        attribute.DataSource = rawValue as string;
                        break;
                    case "Id":
                        attribute.Id = rawValue as string;
                        break;
                }
            }

            if (!hasNamedArgumentPluginType)
            {
                if (isCodeActivity || (attribute.GroupName != null && attribute.GroupName.Length > 0))
                    attribute.PluginType = PluginType.Workflow;
                if (isPlugin)
                    attribute.PluginType = PluginType.Plugin;
                if (isPlugin && attribute.EntityLogicalName?.ToLower() == "none")
                    attribute.PluginType = PluginType.CustomAction;
            }

            return attribute;
        }

        internal static DynamicsCrmDevKitPluginManagedIdentityAssemblyAttribute ReadManagedIdentityAttribute(AssemblyDefinition assembly)
        {
            if (assembly == null || !assembly.HasCustomAttributes)
                return null;

            // Support both old (typo) and new (correct) attribute names for backward compatibility
            var attributeData = assembly.CustomAttributes
                .FirstOrDefault(data => data.AttributeType?.FullName?.Contains("PluginManagedIdentityAssemblyAttribute", StringComparison.OrdinalIgnoreCase) == true);
            if (attributeData == null)
                return null;

            var attribute = new DynamicsCrmDevKitPluginManagedIdentityAssemblyAttribute();
            var properties = typeof(DynamicsCrmDevKitPluginManagedIdentityAssemblyAttribute).GetProperties();

            var namedArgs = new List<CustomAttributeNamedArgument>();
            if (attributeData.HasProperties) namedArgs.AddRange(attributeData.Properties);
            if (attributeData.HasFields) namedArgs.AddRange(attributeData.Fields);

            foreach (var namedArgument in namedArgs)
            {
                var propertyName = namedArgument.Name;
                var rawValue = namedArgument.Argument.Value;
                var targetProperty = properties.FirstOrDefault(p => p.Name == propertyName);
                if (targetProperty == null) continue;

                object finalValue = rawValue;
                if (rawValue != null)
                {
                    if (targetProperty.PropertyType.IsGenericType && targetProperty.PropertyType.GetGenericTypeDefinition() == typeof(Nullable<>))
                    {
                        var underlyingType = Nullable.GetUnderlyingType(targetProperty.PropertyType);
                        if (underlyingType != null && underlyingType.IsEnum)
                            finalValue = Enum.ToObject(underlyingType, Convert.ToInt32(rawValue));
                    }
                    else if (targetProperty.PropertyType.IsEnum)
                    {
                        finalValue = Enum.ToObject(targetProperty.PropertyType, Convert.ToInt32(rawValue));
                    }
                }
                targetProperty.SetValue(attribute, finalValue);
            }

            return attribute;
        }

        private static IEnumerable<TypeDefinition> EnumerateTypes(IEnumerable<TypeDefinition> types)
        {
            foreach (var type in types)
            {
                if (string.Equals(type.Name, "<Module>", StringComparison.Ordinal))
                    continue;
                yield return type;
                if (type.HasNestedTypes)
                {
                    foreach (var nested in EnumerateTypes(type.NestedTypes))
                        yield return nested;
                }
            }
        }

        private sealed class InMemoryNugetAssemblyResolver : BaseAssemblyResolver
        {
            private readonly Dictionary<string, byte[]> _dllEntries;
            private readonly Dictionary<string, AssemblyDefinition> _resolved = new(StringComparer.OrdinalIgnoreCase);

            public InMemoryNugetAssemblyResolver(Dictionary<string, byte[]> dllEntries, string additionalSearchDirectory)
            {
                _dllEntries = dllEntries;
                if (!string.IsNullOrEmpty(additionalSearchDirectory) && Directory.Exists(additionalSearchDirectory))
                    AddSearchDirectory(additionalSearchDirectory);
            }

            public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
            {
                if (_resolved.TryGetValue(name.Name, out var cached))
                    return cached;

                var fileName = name.Name + ".dll";
                if (_dllEntries.TryGetValue(fileName, out var bytes))
                {
                    var ms = new MemoryStream(bytes, writable: false);
                    var readerParams = new ReaderParameters
                    {
                        AssemblyResolver = this,
                        ReadSymbols = false
                    };
                    var def = AssemblyDefinition.ReadAssembly(ms, readerParams);
                    _resolved[name.Name] = def;
                    return def;
                }

                return base.Resolve(name, parameters);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    foreach (var asm in _resolved.Values)
                    {
                        try { asm.Dispose(); } catch { }
                    }
                    _resolved.Clear();
                }
                base.Dispose(disposing);
            }
        }
    }
}
