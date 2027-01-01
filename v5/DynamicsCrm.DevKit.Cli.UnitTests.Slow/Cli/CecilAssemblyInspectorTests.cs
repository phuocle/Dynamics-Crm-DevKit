using DynamicsCrm.DevKit.Cli.Tasks.Server;
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mono.Cecil;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli;

[TestClass]
public sealed class CecilAssemblyInspectorTests
{
    private string _tempDir = null!;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DevKitCli_CecilInspector", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    // 1. Parity Test (Reflection vs Cecil) — all 4 constructor overloads + all 34 named properties
    [TestMethod]
    public void ParityTest_AllConstructorsAndNamedProperties_MatchReflectionHelper()
    {
        var parityDllPath = CompileParityFixtureDll();
        var inspected = CecilAssemblyInspector.Inspect(parityDllPath);
        Assert.IsNotNull(inspected);

        var loadedAsm = Assembly.Load(File.ReadAllBytes(parityDllPath));
        var parityTypeNames = new[]
        {
            "ParityNs.ParityPluginStringCtor",
            "ParityNs.ParityPluginEnumCtor",
            "ParityNs.ParityCustomActionCtor",
            "ParityNs.ParityWorkflowCtor",
            "ParityNs.ParityDataProviderCtor"
        };

        foreach (var typeName in parityTypeNames)
        {
            var clrType = loadedAsm.GetType(typeName)!;
            Assert.IsNotNull(clrType, $"CLR type {typeName} not found");

            var reflectionAttrs = clrType.GetTypeInfo().GetCustomAttributesData()
                .Where(a => a.AttributeType.Name == nameof(CrmPluginRegistrationAttribute))
                .Select(Helper.ConvertAttributeToCrmPluginRegistration)
                .ToList();

            var cecilType = inspected.PluginTypes.FirstOrDefault(t => t.FullName == clrType.FullName);
            Assert.IsNotNull(cecilType, $"Cecil did not find {clrType.FullName}");
            Assert.AreEqual(reflectionAttrs.Count, cecilType.Attributes.Count, $"Attribute count mismatch for {clrType.FullName}");

            for (var i = 0; i < reflectionAttrs.Count; i++)
            {
                var expected = reflectionAttrs[i];
                var actual = cecilType.Attributes[i];
                foreach (var prop in typeof(CrmPluginRegistrationAttribute).GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (prop.Name == "TypeId") continue;
                    var expVal = prop.GetValue(expected);
                    var actVal = prop.GetValue(actual);
                    Assert.AreEqual(expVal, actVal, $"Mismatch on {clrType.Name}.{prop.Name}");
                }
            }
        }
    }

    // 2. Workflow CodeActivity without System.Activities.dll on disk (direct + indirect inheritance)
    [TestMethod]
    public void WorkflowCodeActivity_DirectAndIndirect_DetectedWithoutSystemActivitiesDll()
    {
        var dllPath = Path.Combine(_tempDir, "WorkflowNoSysActivities.dll");
        using (var asm = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("WorkflowNoSysActivities", new Version(1, 0, 0, 0)),
            "WorkflowNoSysActivities",
            ModuleKind.Dll))
        {
            var module = asm.MainModule;
            var sysActivitiesRef = new AssemblyNameReference("System.Activities", new Version(4, 0, 0, 0));
            module.AssemblyReferences.Add(sysActivitiesRef);
            var codeActivityRef = new TypeReference("System.Activities", "CodeActivity", module, sysActivitiesRef);

            var directWf = new TypeDefinition("Contoso.Workflows", "DirectWorkflow",
                Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, codeActivityRef);
            AddWorkflowRegistrationAttribute(module, directWf, "DirectWorkflow");
            module.Types.Add(directWf);

            var baseWf = new TypeDefinition("Contoso.Workflows", "BaseWorkflow",
                Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class | Mono.Cecil.TypeAttributes.Abstract, codeActivityRef);
            module.Types.Add(baseWf);

            var derivedWf = new TypeDefinition("Contoso.Workflows", "DerivedWorkflow",
                Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, baseWf);
            AddWorkflowRegistrationAttribute(module, derivedWf, "DerivedWorkflow");
            module.Types.Add(derivedWf);

            asm.Write(dllPath);
        }

        var inspected = CecilAssemblyInspector.Inspect(dllPath);
        Assert.IsNotNull(inspected);
        Assert.AreEqual(2, inspected.PluginTypes.Count);

        foreach (var wf in inspected.PluginTypes)
        {
            Assert.IsTrue(wf.IsWorkflow, $"{wf.FullName} should be detected as Workflow");
            Assert.AreEqual(PluginType.Workflow, wf.Attributes[0].PluginType);
        }
    }

    // 3. Missing Dependency DLL — plugin references NonExistent.ThirdParty.dll
    [TestMethod]
    public void MissingDependencyDll_StillReadsRegistrationAttributesWithoutSkipping()
    {
        var dllPath = Path.Combine(_tempDir, "MissingDepPlugin.dll");
        using (var asm = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("MissingDepPlugin", new Version(1, 0, 0, 0)),
            "MissingDepPlugin",
            ModuleKind.Dll))
        {
            var module = asm.MainModule;
            var missingRef = new AssemblyNameReference("NonExistent.ThirdParty", new Version(9, 9, 0, 0));
            module.AssemblyReferences.Add(missingRef);
            var missingType = new TypeReference("NonExistent.ThirdParty", "SomeExternalBase", module, missingRef);

            var pluginType = new TypeDefinition("Contoso.Plugins", "AccountPlugin",
                Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, missingType);
            pluginType.Fields.Add(new FieldDefinition("_dep", Mono.Cecil.FieldAttributes.Private, missingType));
            AddPluginRegistrationAttribute(module, pluginType, "Create", "account", "AccountCreateStep");
            module.Types.Add(pluginType);

            asm.Write(dllPath);
        }

        var inspected = CecilAssemblyInspector.Inspect(dllPath);
        Assert.IsNotNull(inspected);
        Assert.AreEqual(1, inspected.PluginTypes.Count);
        Assert.AreEqual("Contoso.Plugins.AccountPlugin", inspected.PluginTypes[0].FullName);
        Assert.AreEqual("AccountCreateStep", inspected.PluginTypes[0].Attributes[0].Name);
        Assert.IsFalse(inspected.PluginTypes[0].IsWorkflow);
    }

    // 4. Nested Type FullName Normalization ("/" -> "+")
    [TestMethod]
    public void NestedType_FullNameNormalizedFromSlashToPlus()
    {
        var dllPath = Path.Combine(_tempDir, "NestedPlugin.dll");
        using (var asm = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("NestedPlugin", new Version(1, 0, 0, 0)),
            "NestedPlugin",
            ModuleKind.Dll))
        {
            var module = asm.MainModule;
            var outer = new TypeDefinition("Contoso", "Outer",
                Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
            var inner = new TypeDefinition(string.Empty, "InnerPlugin",
                Mono.Cecil.TypeAttributes.NestedPublic | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
            AddPluginRegistrationAttribute(module, inner, "Update", "contact", "InnerStep");
            outer.NestedTypes.Add(inner);
            module.Types.Add(outer);

            asm.Write(dllPath);
        }

        var inspected = CecilAssemblyInspector.Inspect(dllPath);
        Assert.IsNotNull(inspected);
        Assert.AreEqual(1, inspected.PluginTypes.Count);
        Assert.AreEqual("Contoso.Outer+InnerPlugin", inspected.PluginTypes[0].FullName);
        Assert.AreEqual("InnerPlugin", inspected.PluginTypes[0].Name);
    }

    // 5. Assembly Identity & PublicKeyToken (strong-named and unsigned, empty culture -> neutral)
    [TestMethod]
    public void AssemblyIdentity_StrongNamedAndUnsigned_FormattedCorrectly()
    {
        var unsignedPath = Path.Combine(_tempDir, "UnsignedAsm.dll");
        using (var asm = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("UnsignedAsm", new Version(2, 3, 4, 5)),
            "UnsignedAsm",
            ModuleKind.Dll))
        {
            asm.Write(unsignedPath);
        }

        var unsignedInfo = CecilAssemblyInspector.Inspect(unsignedPath);
        Assert.IsNotNull(unsignedInfo);
        Assert.AreEqual("UnsignedAsm", unsignedInfo.Name);
        Assert.AreEqual("2.3.4.5", unsignedInfo.Version);
        Assert.AreEqual("neutral", unsignedInfo.Culture);
        Assert.AreEqual("null", unsignedInfo.PublicKeyToken);
        Assert.AreEqual("UnsignedAsm, Version=2.3.4.5, Culture=neutral, PublicKeyToken=null", unsignedInfo.FullName);

        var strongAssembly = typeof(Microsoft.Xrm.Sdk.Entity).Assembly;
        var expectedName = strongAssembly.GetName();
        var expectedToken = Convert.ToHexString(expectedName.GetPublicKeyToken()!).ToLowerInvariant();
        var strongInfo = CecilAssemblyInspector.Inspect(strongAssembly.Location);
        Assert.IsNotNull(strongInfo);
        Assert.AreEqual(expectedName.Name, strongInfo.Name);
        Assert.AreEqual(expectedName.Version!.ToString(), strongInfo.Version);
        Assert.AreEqual("neutral", strongInfo.Culture);
        Assert.AreEqual(expectedToken, strongInfo.PublicKeyToken);
        Assert.AreEqual(16, strongInfo.PublicKeyToken.Length);
        Assert.AreEqual($"{expectedName.Name}, Version={expectedName.Version}, Culture=neutral, PublicKeyToken={expectedToken}", strongInfo.FullName);
    }

    // 6. Managed Identity Attribute (Old typo + New name)
    [TestMethod]
    public void ManagedIdentityAttribute_ReadsBothOldTypoAndNewAttributeNames()
    {
        foreach (var attrName in new[]
        {
            "DynamicsCrmDevKitPluginManagedIdentityAssemblyAttribute",
            "DynamicsCrmDevKitPlugInManagedIdentityAssemblyAttribute"
        })
        {
            var dllPath = Path.Combine(_tempDir, $"{attrName}.dll");
            using (var asm = AssemblyDefinition.CreateAssembly(
                new AssemblyNameDefinition(attrName, new Version(1, 0, 0, 0)),
                attrName,
                ModuleKind.Dll))
            {
                var module = asm.MainModule;
                var attrType = new TypeDefinition("Custom.Ns", attrName,
                    Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class,
                    module.ImportReference(typeof(Attribute)));
                var ctor = new MethodDefinition(".ctor",
                    Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.HideBySig | Mono.Cecil.MethodAttributes.SpecialName | Mono.Cecil.MethodAttributes.RTSpecialName,
                    module.TypeSystem.Void);
                attrType.Methods.Add(ctor);
                module.Types.Add(attrType);

                var ca = new CustomAttribute(ctor);
                ca.Properties.Add(new Mono.Cecil.CustomAttributeNamedArgument("TenantId", new CustomAttributeArgument(module.TypeSystem.String, "11111111-2222-3333-4444-555555555555")));
                ca.Properties.Add(new Mono.Cecil.CustomAttributeNamedArgument("ApplicationIds", new CustomAttributeArgument(module.TypeSystem.String, "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")));
                ca.Properties.Add(new Mono.Cecil.CustomAttributeNamedArgument("CertificateFileName", new CustomAttributeArgument(module.TypeSystem.String, "cert.pfx")));
                ca.Properties.Add(new Mono.Cecil.CustomAttributeNamedArgument("CertificatePassword", new CustomAttributeArgument(module.TypeSystem.String, "pw123")));
                asm.CustomAttributes.Add(ca);

                asm.Write(dllPath);
            }

            var inspected = CecilAssemblyInspector.Inspect(dllPath);
            Assert.IsNotNull(inspected?.ManagedIdentityAttribute, $"Failed to read {attrName}");
            Assert.AreEqual("11111111-2222-3333-4444-555555555555", inspected.ManagedIdentityAttribute.TenantId);
            Assert.AreEqual("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", inspected.ManagedIdentityAttribute.ApplicationIds);
            Assert.AreEqual("cert.pfx", inspected.ManagedIdentityAttribute.CertificateFileName);
            Assert.AreEqual("pw123", inspected.ManagedIdentityAttribute.CertificatePassword);
        }
    }

    // 7. File Not Locked After Inspect
    [TestMethod]
    public void Inspect_DoesNotLockDllFileOnDisk()
    {
        var dllPath = Path.Combine(_tempDir, "UnlockCheck.dll");
        using (var asm = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("UnlockCheck", new Version(1, 0, 0, 0)),
            "UnlockCheck",
            ModuleKind.Dll))
        {
            asm.Write(dllPath);
        }

        var inspected = CecilAssemblyInspector.Inspect(dllPath);
        Assert.IsNotNull(inspected);

        // Overwrite and delete immediately — would throw IOException if file handle remained open
        File.WriteAllBytes(dllPath, inspected.RawBytes);
        File.Delete(dllPath);
        Assert.IsFalse(File.Exists(dllPath));
    }

    // 8. .nupkg In-Memory Inspect (No Temp Folder, detects Workflow, does not lock .nupkg)
    [TestMethod]
    public void InspectNuget_ReadsInMemoryWithoutTempFolderAndDetectsWorkflowAndReleasesLock()
    {
        var nupkgPath = Path.Combine(_tempDir, "MyPlugin.1.0.0.nupkg");
        byte[] mainDllBytes;
        using (var asm = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("MyPlugin", new Version(1, 0, 0, 0)),
            "MyPlugin",
            ModuleKind.Dll))
        {
            var module = asm.MainModule;
            var plugin = new TypeDefinition("MyPlugin.Plugins", "AccountCreate",
                Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
            AddPluginRegistrationAttribute(module, plugin, "Create", "account", "AccountCreate");
            module.Types.Add(plugin);

            var sysActivitiesRef = new AssemblyNameReference("System.Activities", new Version(4, 0, 0, 0));
            module.AssemblyReferences.Add(sysActivitiesRef);
            var codeActivityRef = new TypeReference("System.Activities", "CodeActivity", module, sysActivitiesRef);
            var wf = new TypeDefinition("MyPlugin.Workflows", "SendMail",
                Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, codeActivityRef);
            AddWorkflowRegistrationAttribute(module, wf, "SendMail");
            module.Types.Add(wf);

            using var ms = new MemoryStream();
            asm.Write(ms);
            mainDllBytes = ms.ToArray();
        }

        byte[] depDllBytes;
        using (var dep = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("MyHelper", new Version(1, 0, 0, 0)),
            "MyHelper",
            ModuleKind.Dll))
        {
            using var ms = new MemoryStream();
            dep.Write(ms);
            depDllBytes = ms.ToArray();
        }

        using (var archive = ZipFile.Open(nupkgPath, ZipArchiveMode.Create))
        {
            var nuspecEntry = archive.CreateEntry("MyPlugin.nuspec");
            using (var w = new StreamWriter(nuspecEntry.Open(), Encoding.UTF8))
            {
                w.Write("""
                    <?xml version="1.0" encoding="utf-8"?>
                    <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                      <metadata>
                        <id>MyPlugin</id>
                        <version>1.0.0</version>
                        <authors>Test</authors>
                        <description>Test package</description>
                      </metadata>
                    </package>
                    """);
            }
            var mainEntry = archive.CreateEntry("lib/net462/MyPlugin.dll");
            using (var s = mainEntry.Open()) s.Write(mainDllBytes, 0, mainDllBytes.Length);
            var depEntry = archive.CreateEntry("lib/net462/MyHelper.dll");
            using (var s = depEntry.Open()) s.Write(depDllBytes, 0, depDllBytes.Length);
        }

        var inspected = CecilAssemblyInspector.InspectNuget(nupkgPath, _tempDir);
        Assert.IsNotNull(inspected);
        Assert.AreEqual("MyPlugin", inspected.Name);
        Assert.AreEqual(2, inspected.PluginTypes.Count);
        Assert.IsTrue(inspected.PluginTypes.Any(t => t.FullName == "MyPlugin.Plugins.AccountCreate" && !t.IsWorkflow));
        Assert.IsTrue(inspected.PluginTypes.Any(t => t.FullName == "MyPlugin.Workflows.SendMail" && t.IsWorkflow && t.Attributes[0].PluginType == PluginType.Workflow));
        Assert.IsFalse(Directory.Exists(Path.Combine(_tempDir, "DynamicsCrm.DevKit.Cli.Temp")));

        // Verify .nupkg is not locked on disk
        File.Delete(nupkgPath);
        Assert.IsFalse(File.Exists(nupkgPath));
    }

    private static void AddPluginRegistrationAttribute(ModuleDefinition module, TypeDefinition target, string message, string entity, string name)
    {
        var ctorInfo = typeof(ParityFixture.CrmPluginRegistrationAttribute).GetConstructor(new[]
        {
            typeof(string), typeof(string), typeof(StageEnum), typeof(ExecutionModeEnum),
            typeof(string), typeof(string), typeof(int), typeof(IsolationModeEnum)
        })!;
        var ctorRef = module.ImportReference(ctorInfo);
        var ca = new CustomAttribute(ctorRef);
        ca.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, message));
        ca.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, entity));
        ca.ConstructorArguments.Add(new CustomAttributeArgument(module.ImportReference(typeof(StageEnum)), (int)StageEnum.PostOperation));
        ca.ConstructorArguments.Add(new CustomAttributeArgument(module.ImportReference(typeof(ExecutionModeEnum)), (int)ExecutionModeEnum.Asynchronous));
        ca.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, ""));
        ca.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, name));
        ca.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.Int32, 1));
        ca.ConstructorArguments.Add(new CustomAttributeArgument(module.ImportReference(typeof(IsolationModeEnum)), (int)IsolationModeEnum.Sandbox));
        target.CustomAttributes.Add(ca);
    }

    private static void AddWorkflowRegistrationAttribute(ModuleDefinition module, TypeDefinition target, string name)
    {
        var ctorInfo = typeof(ParityFixture.CrmPluginRegistrationAttribute).GetConstructor(new[]
        {
            typeof(string), typeof(string), typeof(string), typeof(string), typeof(IsolationModeEnum)
        })!;
        var ctorRef = module.ImportReference(ctorInfo);
        var ca = new CustomAttribute(ctorRef);
        ca.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, name));
        ca.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, name));
        ca.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, "desc"));
        ca.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, "WorkflowGroup"));
        ca.ConstructorArguments.Add(new CustomAttributeArgument(module.ImportReference(typeof(IsolationModeEnum)), (int)IsolationModeEnum.Sandbox));
        target.CustomAttributes.Add(ca);
    }
    private static readonly MetadataReference[] ParityRefs = new MetadataReference[]
    {
        MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(CrmPluginRegistrationAttribute).Assembly.Location),
        MetadataReference.CreateFromFile(Assembly.Load("System.Runtime").Location)
    };

    private string CompileParityFixtureDll()
    {
        var source = """
            using DynamicsCrm.DevKit.Shared.Models;
            using System;

            namespace ParityNs
            {
                [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
                public sealed class CrmPluginRegistrationAttribute : Attribute
                {
                    public CrmPluginRegistrationAttribute(string message, string entityLogicalName, StageEnum stage, ExecutionModeEnum executionMode, string filteringAttributes, string stepName, int executionOrder, IsolationModeEnum isolationModel)
                    {
                        Message = message; EntityLogicalName = entityLogicalName; Stage = stage; ExecutionMode = executionMode;
                        FilteringAttributes = filteringAttributes; Name = stepName; ExecutionOrder = executionOrder; IsolationMode = isolationModel;
                    }
                    public CrmPluginRegistrationAttribute(MessageNameEnum message, string entityLogicalName, StageEnum stage, ExecutionModeEnum executionMode, string filteringAttributes, string stepName, int executionOrder, IsolationModeEnum isolationModel)
                    {
                        Message = message.ToString(); EntityLogicalName = entityLogicalName; Stage = stage; ExecutionMode = executionMode;
                        FilteringAttributes = filteringAttributes; Name = stepName; ExecutionOrder = executionOrder; IsolationMode = isolationModel;
                    }
                    public CrmPluginRegistrationAttribute(string name, string friendlyName, string description, string groupName, IsolationModeEnum isolationModel)
                    {
                        Name = name; FriendlyName = friendlyName; Description = description; GroupName = groupName; IsolationMode = isolationModel;
                    }
                    public CrmPluginRegistrationAttribute(string name, string message, PluginType pluginType)
                    {
                        Name = name; Message = message; PluginType = pluginType;
                    }

                    public bool Unregister { get; set; }
                    public string RunAs { get; set; } = string.Empty;
                    public string FriendlyName { get; set; } = string.Empty;
                    public string GroupName { get; set; } = string.Empty;
                    public string Description { get; set; } = string.Empty;
                    public bool DeleteAsyncOperation { get; set; }
                    public bool Offline { get; set; }
                    public bool Server { get; set; } = true;
                    public PluginStepOperationEnum Action { get; set; }
                    public IsolationModeEnum IsolationMode { get; set; }
                    public string Message { get; set; } = string.Empty;
                    public string EntityLogicalName { get; set; } = string.Empty;
                    public string FilteringAttributes { get; set; } = string.Empty;
                    public string Name { get; set; } = string.Empty;
                    public int ExecutionOrder { get; set; }
                    public StageEnum Stage { get; set; }
                    public ExecutionModeEnum ExecutionMode { get; set; }
                    public string UnSecureConfiguration { get; set; } = string.Empty;
                    public string SecureConfiguration { get; set; } = string.Empty;
                    public string Image1Name { get; set; } = string.Empty;
                    public string Image1Alias { get; set; } = string.Empty;
                    public ImageTypeEnum Image1Type { get; set; }
                    public string Image1Attributes { get; set; } = string.Empty;
                    public string Image2Name { get; set; } = string.Empty;
                    public string Image2Alias { get; set; } = string.Empty;
                    public ImageTypeEnum Image2Type { get; set; }
                    public string Image2Attributes { get; set; } = string.Empty;
                    public string Image3Name { get; set; } = string.Empty;
                    public string Image3Alias { get; set; } = string.Empty;
                    public ImageTypeEnum Image3Type { get; set; }
                    public string Image3Attributes { get; set; } = string.Empty;
                    public string Image4Name { get; set; } = string.Empty;
                    public string Image4Alias { get; set; } = string.Empty;
                    public ImageTypeEnum Image4Type { get; set; }
                    public string Image4Attributes { get; set; } = string.Empty;
                    public PluginType PluginType { get; set; }
                    public string DataSource { get; set; } = string.Empty;
                    public string Id { get; set; } = string.Empty;
                }

                [CrmPluginRegistration(
                    "Update", "account", StageEnum.PostOperation, ExecutionModeEnum.Asynchronous,
                    "name,telephone1", "Parity.StringCtor", 2, IsolationModeEnum.Sandbox,
                    Unregister = false,
                    RunAs = "system",
                    FriendlyName = "Friendly1",
                    Description = "Desc1",
                    DeleteAsyncOperation = true,
                    Offline = true,
                    Server = true,
                    Action = PluginStepOperationEnum.Activate,
                    UnSecureConfiguration = "unsec",
                    SecureConfiguration = "sec",
                    Image1Name = "PreImg", Image1Alias = "PreAlias", Image1Type = ImageTypeEnum.PreImage, Image1Attributes = "name",
                    Image2Name = "PostImg", Image2Alias = "PostAlias", Image2Type = ImageTypeEnum.PostImage, Image2Attributes = "telephone1",
                    Image3Name = "Img3", Image3Alias = "Alias3", Image3Type = ImageTypeEnum.Both, Image3Attributes = "accountnumber",
                    Image4Name = "Img4", Image4Alias = "Alias4", Image4Type = ImageTypeEnum.PostImage, Image4Attributes = "revenue",
                    Id = "12345678-1234-1234-1234-1234567890ab")]
                public sealed class ParityPluginStringCtor { }

                [CrmPluginRegistration(
                    MessageNameEnum.Create, "contact", StageEnum.PreOperation, ExecutionModeEnum.Synchronous,
                    "", "Parity.EnumCtor", 1, IsolationModeEnum.Sandbox,
                    Action = PluginStepOperationEnum.Deactivate)]
                public sealed class ParityPluginEnumCtor { }

                [CrmPluginRegistration(
                    "dev_MyAction", "none", StageEnum.PostOperation, ExecutionModeEnum.Synchronous,
                    "", "Parity.CustomAction", 1, IsolationModeEnum.Sandbox)]
                public sealed class ParityCustomActionCtor { }

                [CrmPluginRegistration(
                    "Parity.Workflow", "WF Friendly", "WF Desc", "WF Group", IsolationModeEnum.Sandbox)]
                public sealed class ParityWorkflowCtor { }

                [CrmPluginRegistration(
                    "Parity.DataProvider", "Retrieve", PluginType.DataProvider, DataSource = "dev_sql")]
                public sealed class ParityDataProviderCtor { }
            }
            """;

        var dllPath = Path.Combine(_tempDir, "ParityFixture.dll");
        var compilation = CSharpCompilation.Create(
            "ParityFixture",
            new[] { CSharpSyntaxTree.ParseText(source) },
            ParityRefs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var emitResult = compilation.Emit(dllPath);
        Assert.IsTrue(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));
        return dllPath;
    }
}

internal static class ParityFixture
{
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
    internal sealed class CrmPluginRegistrationAttribute : Attribute
    {
        public CrmPluginRegistrationAttribute(string message, string entityLogicalName, StageEnum stage, ExecutionModeEnum executionMode, string filteringAttributes, string stepName, int executionOrder, IsolationModeEnum isolationModel) { }
        public CrmPluginRegistrationAttribute(string name, string friendlyName, string description, string groupName, IsolationModeEnum isolationModel) { }
    }
}
