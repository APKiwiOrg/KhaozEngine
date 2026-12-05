using System;
using System.IO;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

public sealed class ShaderResourcePlacementTests : IDisposable
{
    private readonly string _folder =
        Path.Combine(Path.GetTempPath(), "khaozengine-resource-placement-tests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("compute", false)]
    [InlineData("compute", true)]
    [InlineData("vertex", false)]
    [InlineData("vertex", true)]
    [InlineData("fragment", false)]
    [InlineData("fragment", true)]
    public void Entry_point_storage_is_refused_before_it_can_disappear_from_the_bundle(string stage, bool writable)
    {
        var source = EntryPointSource(stage, "uniform RESOURCE Storage", "Storage.Load(0)");
        var structured = writable ? "RWStructuredBuffer<uint>" : "StructuredBuffer<uint>";
        var raw = writable ? "RWByteAddressBuffer" : "ByteAddressBuffer";

        AssertRefusal(stage, source.Replace("RESOURCE", structured, StringComparison.Ordinal),
            ShaderBuildFailure.StructuredStorageUnsupported, "Storage", stage + "Main");
        AssertRefusal(stage, source.Replace("RESOURCE", raw, StringComparison.Ordinal),
            ShaderBuildFailure.ResourcePlacementUnsupported, "Storage", stage + "Main");
    }

    [Theory]
    [InlineData("ParameterBlock<Container> Data;", "Data.Storage.Load(0)", "Data", "Data.Storage", ShaderBuildFailure.ManifestInvalid)]
    [InlineData("[[vk::binding(0, 0)]] ConstantBuffer<Container> Data;", "Data.Addend + Data.Storage.Load(0)", "Data", "Data.Storage", ShaderBuildFailure.ManifestInvalid)]
    [InlineData("[[vk::binding(0, 0)]] RESOURCE Storage[1];", "Storage[0].Load(0)", "Storage", "Storage", ShaderBuildFailure.ResourceKindUnsupported)]
    public void Nested_structured_storage_identifies_the_leaf_before_layout_validation(
        string declaration, string read, string root, string member, ShaderBuildFailure rawFailure)
    {
        var source = $$"""
            struct Container { uint Addend; RESOURCE Storage; };
            {{declaration}}
            [[vk::binding(0, 1)]] [[vk::image_format("r32ui")]] WTexture2D<uint> Result;
            [shader("compute")]
            [numthreads(1, 1, 1)]
            void computeMain(uint3 id : SV_DispatchThreadID) { Result.Store(id.xy, {{read}}); }
            """;

        AssertRefusal("compute", source.Replace("RESOURCE", "StructuredBuffer<uint>", StringComparison.Ordinal),
            ShaderBuildFailure.StructuredStorageUnsupported, member);
        AssertRefusal("compute", source.Replace("RESOURCE", "ByteAddressBuffer", StringComparison.Ordinal),
            rawFailure, root, rawFailure == ShaderBuildFailure.ResourceKindUnsupported ? "computeMain" : null);
    }

    [Theory]
    [InlineData("uniform Texture2D<uint> Storage", "Storage.Load(int3(0, 0, 0))")]
    [InlineData("uniform uint Storage", "Storage")]
    public void Entry_point_bindings_are_refused_even_without_a_storage_buffer(string declaration, string read)
    {
        var source = EntryPointSource("compute", declaration, read);

        AssertRefusal("compute", source, ShaderBuildFailure.ResourcePlacementUnsupported, "Storage", "computeMain");
    }

    [Fact]
    public void A_structured_resource_inside_an_entry_point_parameter_names_the_member()
    {
        var source = "struct Container { RESOURCE Storage; };\n" +
            EntryPointSource("compute", "uniform Container Data", "Data.Storage.Load(0)");

        AssertRefusal("compute", source.Replace("RESOURCE", "StructuredBuffer<uint>", StringComparison.Ordinal),
            ShaderBuildFailure.StructuredStorageUnsupported, "Data.Storage", "computeMain");
        AssertRefusal("compute", source.Replace("RESOURCE", "ByteAddressBuffer", StringComparison.Ordinal),
            ShaderBuildFailure.ResourcePlacementUnsupported, "Data.Storage", "computeMain");
    }

    private void AssertRefusal(string stage, string source, ShaderBuildFailure reason, string parameter, string? entryPoint = null)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "probe.slang"), source);
        string stages = stage == "compute" ? "\"compute\": \"computeMain\"" :
            "\"vertex\": \"vertexMain\", \"fragment\": \"fragmentMain\"";
        var manifest = Path.Combine(_folder, "programs.json");
        File.WriteAllText(manifest, $$"""
            { "programs": [{ "id": "placement-probe", "source": "probe.slang", {{stages}} }] }
            """);

        var refusal = Assert.Throws<ShaderBuildException>(() => ShaderBundleBuilder.Build(
            manifest, BundleBuildTests.PinnedSlangc.Value, "2026.23", Environment.GetEnvironmentVariable, TextWriter.Null));

        Assert.Equal((reason, "placement-probe", parameter, entryPoint),
            (refusal.Failure, refusal.ProgramId, refusal.Parameter, refusal.EntryPoint));
    }

    private static string EntryPointSource(string stage, string declaration, string read) => stage switch
    {
        "compute" => $$"""
            [[vk::binding(0, 0)]] [[vk::image_format("r32ui")]] WTexture2D<uint> Result;
            [shader("compute")]
            [numthreads(1, 1, 1)]
            void computeMain(uint3 id : SV_DispatchThreadID, {{declaration}}) { Result.Store(id.xy, {{read}}); }
            """,
        "vertex" => $$"""
            [shader("vertex")]
            float4 vertexMain(float2 p : TEXCOORD0, {{declaration}}) : SV_Position { return float4(p, 0, 1) + float({{read}}); }
            [shader("fragment")]
            float fragmentMain() : SV_Depth { return 0; }
            """,
        "fragment" => $$"""
            [shader("vertex")]
            float4 vertexMain(float2 p : TEXCOORD0) : SV_Position { return float4(p, 0, 1); }
            [shader("fragment")]
            float fragmentMain({{declaration}}) : SV_Depth { return float({{read}}); }
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(stage)),
    };

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }
}
