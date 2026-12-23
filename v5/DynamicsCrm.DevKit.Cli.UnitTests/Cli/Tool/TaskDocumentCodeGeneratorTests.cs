using DynamicsCrm.DevKit.Cli.Tasks.Tool;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mono.Cecil;
using Mono.Cecil.Cil;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.ToolCommands;

[TestClass]
public sealed class TaskDocumentCodeGeneratorTests
{
    private string tempDir;

    [TestInitialize]
    public void Setup()
    {
        tempDir = Path.Combine(Path.GetTempPath(), "devkit-cli-tests-doccodegen", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
    }

    [TestMethod]
    public void Run_MissingFolder_Throws()
    {
        Assert.ThrowsExactly<DirectoryNotFoundException>(() =>
            TaskDocumentCodeGenerator.Run(Path.Combine(tempDir, "missing"), Path.Combine(tempDir, "out"), null, null, null));
    }

    [TestMethod]
    public void Run_EmptyFolder_NothingGenerated()
    {
        var folder = Path.Combine(tempDir, "empty");
        Directory.CreateDirectory(folder);
        var output = Path.Combine(tempDir, "out-empty");
        TaskDocumentCodeGenerator.Run(folder, output, null, null, null);
        Assert.AreEqual(0, Directory.GetFiles(output, "*.md").Length);
    }

    [TestMethod]
    public void Run_GarbageDll_WritesErrorMarkdown()
    {
        var folder = Path.Combine(tempDir, "garbage");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "Broken.dll"), new byte[] { 1, 2, 3, 4 });
        var output = Path.Combine(tempDir, "out-garbage");
        TaskDocumentCodeGenerator.Run(folder, output, null, null, null);
        var md = Path.Combine(output, "Broken.md");
        Assert.IsTrue(File.Exists(md));
        StringAssert.Contains(File.ReadAllText(md), "Error while loading or scanning assembly.");
    }

    [TestMethod]
    public void Run_WithAttributedAssembly_GeneratesMarkdownAndSkipsUnchangedRewrite()
    {
        var folder = Path.Combine(tempDir, "src");
        Directory.CreateDirectory(folder);
        var output = Path.Combine(tempDir, "out-docs");
        var sibling = Path.Combine(tempDir, "TestCodeGenPlugin");
        Directory.CreateDirectory(Path.Combine(sibling, "Data"));

        BuildTestAssembly(Path.Combine(folder, "TestCodeGenPlugin.dll"));

        TaskDocumentCodeGenerator.Run(folder, output, "AzureDevOps", "myorg", "my project");

        var md = Path.Combine(output, "TestCodeGenPlugin.md");
        Assert.IsTrue(File.Exists(md));
        var content = File.ReadAllText(md);
        StringAssert.Contains(content, "# TestCodeGenPlugin");
        StringAssert.Contains(content, "[← Index](README.md)");
        StringAssert.Contains(content, "Assembly: `TestCodeGenPlugin.dll`");
        StringAssert.Contains(content, "| **Class** | **Methods** |");
        StringAssert.Contains(content, "`CreateRecord`");
        StringAssert.Contains(content, "`PostCreateRecord`");
        StringAssert.Contains(content, "`PreValidationCreate`");
        StringAssert.Contains(content, "https://dev.azure.com/myorg/my%20project/_workitems/edit/3");
        StringAssert.Contains(content, "https://dev.azure.com/myorg/my%20project/_workitems/edit/5");
        StringAssert.Contains(content, "`field_a`, `field_b`");
        StringAssert.Contains(content, "Target Entity: [account](account.md)");
        StringAssert.Contains(content, "escaped \\| pipe");
        StringAssert.Contains(content, "## [TestCodeGenPlugin.Plugin](../TestCodeGenPlugin/Plugin.cs)");
        StringAssert.Contains(content, "Tool.DocCode");

        // Second run with identical core skips rewrite
        var firstWrite = File.GetLastWriteTimeUtc(md);
        System.Threading.Thread.Sleep(50);
        TaskDocumentCodeGenerator.Run(folder, output, "AzureDevOps", "myorg", "my project");
        Assert.AreEqual(firstWrite, File.GetLastWriteTimeUtc(md));
    }

    private const string AssemblyName = "TestCodeGenPlugin";

    internal static void BuildTestAssembly(string dllPath)
    {
        var cliAssemblyDir = Path.GetDirectoryName(typeof(DocumentMethodStage).Assembly.Location);

        using var module = ModuleDefinition.CreateModule(AssemblyName, new ModuleParameters
        {
            Kind = ModuleKind.Dll,
            AssemblyResolver = CreateResolver(cliAssemblyDir, Path.GetDirectoryName(dllPath))
        });

        var attributeType = BuildAttributeType(module);
        module.Types.Add(attributeType);

        var pluginType = new TypeDefinition(AssemblyName, "Plugin",
            TypeAttributes.Public | TypeAttributes.BeforeFieldInit, module.TypeSystem.Object);
        module.Types.Add(pluginType);

        AddAttributedMethod(module, pluginType, attributeType, "CreateRecord",
            wi: "5, 3", description: "Creates a record", stage: DocumentMethodStage.Pre,
            entity: "account", message: DocumentMethodMessage.Create, fields: "field_a, field_b");
        AddAttributedMethod(module, pluginType, attributeType, "PostCreateRecord",
            wi: "9", description: "escaped | pipe", stage: DocumentMethodStage.PostSync,
            entity: "account", message: DocumentMethodMessage.CreateUpdate, fields: "x|y");
        AddAttributedMethodWithProperties(module, pluginType, attributeType, "PreValidationCreate",
            wi: "1", description: "Named property version", stage: DocumentMethodStage.PreValidation,
            entity: "contact", message: DocumentMethodMessage.Action, fields: "f1");

        module.Write(dllPath);
    }

    private static DefaultAssemblyResolver CreateResolver(params string[] directories)
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));
        foreach (var dir in directories.Where(d => !string.IsNullOrEmpty(d)))
            resolver.AddSearchDirectory(dir);
        return resolver;
    }

    private static TypeDefinition BuildAttributeType(ModuleDefinition module)
    {
        var attributeType = new TypeDefinition(AssemblyName, "DocumentMethodAttribute",
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
            module.ImportReference(typeof(Attribute)));

        foreach (var (name, type) in new[]
        {
            ("WI", typeof(string)), ("Description", typeof(string)),
            ("Fields", typeof(string)), ("Entity", typeof(string)),
            ("Stage", typeof(DocumentMethodStage)), ("Message", typeof(DocumentMethodMessage))
        })
        {
            var propertyType = module.ImportReference(type);
            var backingField = new FieldDefinition($"<{name}>k__BackingField",
                FieldAttributes.Private, propertyType);
            attributeType.Fields.Add(backingField);

            var setter = new MethodDefinition($"set_{name}",
                MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName,
                module.TypeSystem.Void);
            setter.Parameters.Add(new ParameterDefinition("value", ParameterAttributes.None, propertyType));
            var il = setter.Body.GetILProcessor();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Stfld, backingField);
            il.Emit(OpCodes.Ret);
            attributeType.Methods.Add(setter);

            attributeType.Properties.Add(new PropertyDefinition(name, PropertyAttributes.None, propertyType)
            {
                SetMethod = setter
            });
        }

        var ctor = new MethodDefinition(".ctor",
            MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
            module.TypeSystem.Void);
        ctor.Parameters.Add(new ParameterDefinition("wi", ParameterAttributes.None, module.TypeSystem.String));
        ctor.Parameters.Add(new ParameterDefinition("description", ParameterAttributes.None, module.TypeSystem.String));
        ctor.Parameters.Add(new ParameterDefinition("stage", ParameterAttributes.None, module.ImportReference(typeof(DocumentMethodStage))));
        ctor.Parameters.Add(new ParameterDefinition("entity", ParameterAttributes.None, module.TypeSystem.String));
        ctor.Parameters.Add(new ParameterDefinition("message", ParameterAttributes.None, module.ImportReference(typeof(DocumentMethodMessage))));
        ctor.Parameters.Add(new ParameterDefinition("fields", ParameterAttributes.None, module.TypeSystem.String));

        var ctorIl = ctor.Body.GetILProcessor();
        ctorIl.Emit(OpCodes.Ldarg_0);
        ctorIl.Emit(OpCodes.Call, module.ImportReference(typeof(Attribute).GetConstructor(
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, Type.EmptyTypes, null)));
        ctorIl.Emit(OpCodes.Ret);
        attributeType.Methods.Add(ctor);
        return attributeType;
    }

    private static void AddAttributedMethod(ModuleDefinition module, TypeDefinition type,
        TypeDefinition attributeType, string methodName, string wi, string description,
        DocumentMethodStage stage, string entity, DocumentMethodMessage message, string fields)
    {
        var method = new MethodDefinition(methodName,
            MethodAttributes.Public | MethodAttributes.HideBySig, module.TypeSystem.Void);
        type.Methods.Add(method);

        var ctor = attributeType.Methods.First(m => m.IsConstructor);
        var customAttribute = new CustomAttribute(ctor);
        customAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, wi));
        customAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, description));
        customAttribute.ConstructorArguments.Add(new CustomAttributeArgument(
            module.ImportReference(typeof(DocumentMethodStage)), (int)stage));
        customAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, entity));
        customAttribute.ConstructorArguments.Add(new CustomAttributeArgument(
            module.ImportReference(typeof(DocumentMethodMessage)), (int)message));
        customAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, fields));
        method.CustomAttributes.Add(customAttribute);

        method.Body.GetILProcessor().Emit(OpCodes.Ret);
    }

    private static void AddAttributedMethodWithProperties(ModuleDefinition module, TypeDefinition type,
        TypeDefinition attributeType, string methodName, string wi, string description,
        DocumentMethodStage stage, string entity, DocumentMethodMessage message, string fields)
    {
        var method = new MethodDefinition(methodName,
            MethodAttributes.Public | MethodAttributes.HideBySig, module.TypeSystem.Void);
        type.Methods.Add(method);

        var ctor = attributeType.Methods.First(m => m.IsConstructor);
        var customAttribute = new CustomAttribute(ctor);
        customAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, string.Empty));
        customAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, string.Empty));
        customAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.ImportReference(typeof(DocumentMethodStage)), 0));
        customAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, string.Empty));
        customAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.ImportReference(typeof(DocumentMethodMessage)), 0));
        customAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, string.Empty));

        foreach (var (name, value) in new[] { ("WI", wi), ("Description", description), ("Fields", fields), ("Entity", entity) })
        {
            var property = attributeType.Properties.First(p => p.Name == name);
            customAttribute.Properties.Add(new CustomAttributeNamedArgument(property.Name,
                new CustomAttributeArgument(module.TypeSystem.String, value)));
        }
        customAttribute.Properties.Add(new CustomAttributeNamedArgument("Stage",
            new CustomAttributeArgument(module.ImportReference(typeof(DocumentMethodStage)), (int)stage)));
        customAttribute.Properties.Add(new CustomAttributeNamedArgument("Message",
            new CustomAttributeArgument(module.ImportReference(typeof(DocumentMethodMessage)), (int)message)));

        method.CustomAttributes.Add(customAttribute);
        method.Body.GetILProcessor().Emit(OpCodes.Ret);
    }
}
