using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class SlangReflectionTests
{
    private const string StorageProgramId = "storage-reflection";

    [Fact]
    public void Joins_the_sprite_reflection_into_three_bindings()
    {
        var bindings = SlangReflection.Join("sprite", Recorded("spirv"), Recorded("metal"), Recorded("hlsl"));

        Assert.Equal(
            new[]
            {
                new BundleBinding("Tex", 0, 0, BundleResourceKind.TextureReadOnly, 0, 0),
                new BundleBinding("Samp", 0, 1, BundleResourceKind.Sampler, 0, 0),
                new BundleBinding("Vp", 1, 0, BundleResourceKind.UniformBuffer, 0, 0),
            },
            bindings);
    }

    [Fact]
    public void Storage_reflection_joins_by_name_across_target_categories()
    {
        var bindings = SlangReflection.Join(
            StorageProgramId,
            Recorded("spirv", "storage.compute"), Recorded("metal", "storage.compute"), Recorded("hlsl", "storage.compute"));

        Assert.Equal(
            new[]
            {
                new BundleBinding("Config", 0, 0, BundleResourceKind.UniformBuffer, 0, 0),
                new BundleBinding("Source", 0, 1, BundleResourceKind.TextureReadOnly, 0, 0),
                new BundleBinding("LinearSampler", 0, 2, BundleResourceKind.Sampler, 0, 0),
                new BundleBinding("Output", 0, 3, BundleResourceKind.StructuredBufferReadWrite, 1, 0),
                new BundleBinding("Input", 1, 0, BundleResourceKind.StructuredBufferReadOnly, 2, 1),
                new BundleBinding("Image", 1, 1, BundleResourceKind.TextureReadWrite, 1, 1),
            },
            bindings);
    }

    [Fact]
    public void Byte_address_input_uses_the_existing_read_only_storage_binding()
    {
        var binding = Assert.Single(SlangReflection.Join(
            StorageProgramId,
            Reflection("RawInput", """{ "kind": "descriptorTableSlot", "space": 1, "index": 0 }""", ByteAddressType),
            Reflection("RawInput", """{ "kind": "constantBuffer", "index": 6 }""", ByteAddressType),
            Reflection("RawInput", """{ "kind": "shaderResource", "index": 13 }""", ByteAddressType)));

        Assert.Equal(new BundleBinding("RawInput", 1, 0, BundleResourceKind.StructuredBufferReadOnly, 6, 13), binding);
    }

    [Theory]
    [InlineData(BufferType, "constantBuffer", "constantBuffer", true)]
    [InlineData(ByteAddressType, "constantBuffer", "shaderResource", true)]
    [InlineData(MutableByteAddressType, "constantBuffer", "unorderedAccess", true)]
    [InlineData(StorageImageType, "shaderResource", "unorderedAccess", false)]
    public void Only_metal_buffer_arguments_reserve_indices_above_fifteen(
        string type, string metalTable, string hlslFile, bool isBuffer)
    {
        IReadOnlyList<BundleBinding> JoinAt(int index) => SlangReflection.Join(
            StorageProgramId,
            Reflection("Resource", """{ "kind": "descriptorTableSlot", "index": 0 }""", type),
            Reflection("Resource", $$"""{ "kind": "{{metalTable}}", "index": {{index}} }""", type),
            Reflection("Resource", $$"""{ "kind": "{{hlslFile}}", "index": 0 }""", type));

        Assert.Equal(15, Assert.Single(JoinAt(15)).MetalIndex);
        if (isBuffer)
        {
            var refusal = Assert.Throws<ShaderBuildException>(() => JoinAt(16));

            Assert.Equal(ShaderBuildFailure.MetalIndexInStreamRange, refusal.Failure);
            Assert.Equal("Resource", refusal.Parameter);
        }
        else
        {
            Assert.Equal(16, Assert.Single(JoinAt(16)).MetalIndex);
        }
    }

    [Theory]
    [InlineData("""{ "kind": "resource", "baseShape": "texture1D" }""")]
    [InlineData("""{ "kind": "resource", "baseShape": "texture2D", "array": true }""")]
    [InlineData("""{ "kind": "resource", "baseShape": "texture2D", "multisample": true }""")]
    [InlineData("""{ "kind": "resource", "baseShape": "texture3D" }""")]
    [InlineData("""{ "kind": "resource", "baseShape": "textureCube", "array": true }""")]
    public void Joins_every_sampled_texture_shape_as_a_read_only_texture(string type)
    {
        var binding = Assert.Single(JoinShaderResource("Tex", type));

        Assert.Equal(BundleResourceKind.TextureReadOnly, binding.Kind);
    }

    [Theory]
    [InlineData("texture1D", false)]
    [InlineData("texture1D", true)]
    [InlineData("texture2D", false)]
    [InlineData("texture2D", true)]
    [InlineData("texture3D", false)]
    public void Joins_supported_storage_texture_shapes_with_either_write_access(string shape, bool array)
    {
        string ImageType(string access) => $$"""
            { "kind": "resource", "baseShape": "{{shape}}", "array": {{(array ? "true" : "false")}}, "access": "{{access}}" }
            """;

        var binding = Assert.Single(SlangReflection.Join(
            StorageProgramId,
            Reflection("Image", """{ "kind": "descriptorTableSlot", "index": 0 }""", ImageType("write")),
            Reflection("Image", """{ "kind": "shaderResource", "index": 0 }""", ImageType("write")),
            Reflection("Image", """{ "kind": "unorderedAccess", "index": 0 }""", ImageType("readWrite"))));

        Assert.Equal(BundleResourceKind.TextureReadWrite, binding.Kind);
    }

    [Theory]
    [InlineData("Image", """{ "kind": "resource", "baseShape": "texture2D", "feedback": true }""")]
    [InlineData("Source", """{ "kind": "resource", "baseShape": "textureBuffer" }""")]
    [InlineData("Image", """{ "kind": "resource", "baseShape": "texture2D", "array": true, "multisample": true, "access": "write" }""")]
    [InlineData("Image", """{ "kind": "resource", "baseShape": "texture3D", "array": true, "access": "write" }""")]
    [InlineData("Image", """{ "kind": "resource", "baseShape": "textureCube", "array": true, "access": "write" }""")]
    [InlineData("Image", """{ "kind": "array", "elementCount": 1, "elementType": { "kind": "resource", "baseShape": "texture2D", "array": true, "access": "write" } }""")]
    public void Unsupported_storage_shapes_are_refused_by_parameter(string parameter, string type)
    {
        string Changed(string target) => WithParameterField(target, parameter, "type", type);

        var refusal = Assert.Throws<ShaderBuildException>(() => SlangReflection.Join(StorageProgramId, Changed("spirv"), Changed("metal"), Changed("hlsl")));

        Assert.Equal((ShaderBuildFailure.ResourceKindUnsupported, StorageProgramId, parameter),
            (refusal.Failure, refusal.ProgramId, refusal.Parameter));
    }

    [Theory]
    [InlineData("append")]
    [InlineData("consume")]
    public void Reflected_structured_storage_refusal_names_the_program_and_parameter(string access)
    {
        string Changed(string target) => WithParameterField(target, "Output", "type",
            $$"""{ "kind": "resource", "baseShape": "structuredBuffer", "access": "{{access}}" }""");

        var refusal = Assert.Throws<ShaderBuildException>(() => SlangReflection.Join(StorageProgramId, Changed("spirv"), Changed("metal"), Changed("hlsl")));

        Assert.Equal((ShaderBuildFailure.StructuredStorageUnsupported, StorageProgramId, "Output"),
            (refusal.Failure, refusal.ProgramId, refusal.Parameter));
    }

    [Theory]
    [InlineData("spirv", "Image", "type", """{ "kind": "resource", "baseShape": "texture2D", "array": true }""")]
    [InlineData("metal", "Image", "type", """{ "kind": "resource", "baseShape": "texture2D", "access": "write" }""")]
    [InlineData("hlsl", "Source", "type", ByteAddressType)]
    [InlineData("spirv", "Input", "binding", """{ "kind": "descriptorTableSlot", "space": -1, "index": 0 }""")]
    [InlineData("spirv", "Input", "binding", """{ "kind": "descriptorTableSlot", "space": 1, "index": 0, "count": 2 }""")]
    [InlineData("metal", "Input", "binding", """{ "kind": "shaderResource", "index": 2 }""")]
    [InlineData("metal", "Output", "binding", """{ "kind": "constantBuffer", "index": 0 }""")]
    [InlineData("metal", "Image", "binding", """{ "kind": "shaderResource", "index": -1 }""")]
    [InlineData("metal", "Image", "binding", """{ "kind": "shaderResource", "index": 1, "space": 1 }""")]
    [InlineData("metal", "Image", "binding", """{ "kind": "shaderResource", "index": 2147483648 }""")]
    [InlineData("hlsl", "Image", "binding", """{ "kind": "samplerState", "index": 1 }""")]
    [InlineData("hlsl", "Image", "binding", """{ "kind": "unorderedAccess", "index": 0 }""")]
    [InlineData("hlsl", "Image", "binding", """{ "kind": "unorderedAccess", "index": 1, "space": 1 }""")]
    [InlineData("hlsl", "Image", "bindings", """[{ "kind": "unorderedAccess", "index": 1 }, { "kind": "shaderResource", "index": 2 }]""")]
    public void A_disagreeing_target_type_or_slot_is_refused_by_parameter(string target, string parameter, string field, string value)
    {
        string Reflected(string backend) => backend == target
            ? WithParameterField(backend, parameter, field, value)
            : Recorded(backend, "storage.compute");

        var refusal = Assert.Throws<ShaderBuildException>(() => SlangReflection.Join(StorageProgramId, Reflected("spirv"), Reflected("metal"), Reflected("hlsl")));

        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal(parameter, refusal.Parameter);
    }

    [Theory]
    [InlineData("""{ "kind": "constantBuffer", "index": 16, "index": 0 }""")]
    [InlineData("""{ "kind": "shaderResource", "kind": "constantBuffer", "index": 0 }""")]
    [InlineData("""{ "kind": "constantBuffer", "index": 0, "space": 1, "space": 0 }""")]
    [InlineData("""{ "kind": "constantBuffer", "index": 0, "count": 2, "count": 1 }""")]
    public void Duplicate_slot_members_are_refused_by_parameter(string metalBinding)
    {
        const string spirvBinding = """{ "kind": "descriptorTableSlot", "index": 0 }""";
        const string hlslBinding = """{ "kind": "constantBuffer", "index": 0 }""";
        var refusal = Assert.Throws<ShaderBuildException>(() => SlangReflection.Join(
            StorageProgramId,
            Reflection("Config", spirvBinding, BufferType),
            Reflection("Config", metalBinding, BufferType),
            Reflection("Config", hlslBinding, BufferType)));

        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal("Config", refusal.Parameter);
    }

    [Fact]
    public void A_duplicate_reflected_name_is_refused_by_parameter()
    {
        var refusal = Assert.Throws<ShaderBuildException>(() => SlangReflection.Join(
            StorageProgramId,
            Recorded("spirv", "storage.compute"),
            WithParameterField("metal", "Output", "name", "\"Config\""),
            Recorded("hlsl", "storage.compute")));

        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal("Config", refusal.Parameter);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(0)]
    public void Refuses_bindings_in_a_set_that_are_not_contiguous_from_zero(int sampBinding)
    {
        Assert.Equal(1, JoinTextureAndSampler(1)[1].Binding);

        var refusal = Assert.Throws<ShaderBuildException>(() => JoinTextureAndSampler(sampBinding));

        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal("Samp", refusal.Parameter);
    }

    private static IReadOnlyList<BundleBinding> JoinTextureAndSampler(int sampBinding)
    {
        const string texture = """{ "kind": "resource", "baseShape": "texture2D" }""";
        const string sampler = """{ "kind": "samplerState" }""";
        static string Target(string textureBinding, string samplerBinding) => $$"""
            { "parameters": [
                { "name": "Tex", "binding": {{textureBinding}}, "type": {{texture}} },
                { "name": "Samp", "binding": {{samplerBinding}}, "type": {{sampler}} } ] }
            """;

        return SlangReflection.Join(
            StorageProgramId,
            Target("""{ "kind": "descriptorTableSlot", "index": 0 }""", $$"""{ "kind": "descriptorTableSlot", "index": {{sampBinding}} }"""),
            Target("""{ "kind": "shaderResource", "index": 0 }""", """{ "kind": "samplerState", "index": 0 }"""),
            Target("""{ "kind": "shaderResource", "index": 0 }""", """{ "kind": "samplerState", "index": 0 }"""));
    }

    private static IReadOnlyList<BundleBinding> JoinShaderResource(string name, string type)
        => SlangReflection.Join(
            StorageProgramId,
            Reflection(name, """{ "kind": "descriptorTableSlot", "index": 0 }""", type),
            Reflection(name, """{ "kind": "shaderResource", "index": 0 }""", type),
            Reflection(name, """{ "kind": "shaderResource", "index": 0 }""", type));

    private const string BufferType = """{ "kind": "constantBuffer" }""";
    private const string ByteAddressType = """{ "kind": "resource", "baseShape": "byteAddressBuffer" }""";
    private const string MutableByteAddressType = """{ "kind": "resource", "baseShape": "byteAddressBuffer", "access": "readWrite" }""";
    private const string StorageImageType = """{ "kind": "resource", "baseShape": "texture2D", "array": true, "access": "write" }""";

    private static string Reflection(string name, string binding, string type)
        => $$"""{ "parameters": [ { "name": "{{name}}", "binding": {{binding}}, "type": {{type}} } ] }""";

    private static string WithParameterField(string target, string name, string field, string value)
    {
        var reflection = JsonNode.Parse(Recorded(target, "storage.compute"))!;
        var parameter = reflection["parameters"]!.AsArray().Single(p => (string?)p!["name"] == name)!;
        parameter[field] = JsonNode.Parse(value);
        return reflection.ToJsonString();
    }

    private static string Recorded(string target, string stage = "sprite.vertex")
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "reflection", $"{stage}.{target}.json"));
}
