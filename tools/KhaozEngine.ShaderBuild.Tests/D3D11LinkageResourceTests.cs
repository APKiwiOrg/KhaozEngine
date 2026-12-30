using System.IO;
using KhaozEngine.Gpu;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

/// <summary>Which resources graphics stages admit and which register each takes under Direct3D 11.</summary>
public sealed class D3D11LinkageResourceTests : D3D11LinkageCase
{
    [Theory]
    [InlineData("Texture2D<float4>", "RWTexture2D<float4>", "Storage[uint2(0, 0)]", GpuResourceKind.TextureReadOnly)]
    [InlineData("ByteAddressBuffer", "RWByteAddressBuffer", "asfloat(Storage.Load4(0))", GpuResourceKind.StructuredBufferReadOnly)]
    public void Graphics_admits_read_only_resources_and_refuses_writable_resources(
        string readOnlyType, string writableType, string read, GpuResourceKind kind)
    {
        using var readable = new MemoryStream(BuildSource(Source(readOnlyType, "")));
        var binding = Assert.Single(GpuShaderBundle.Load(readable, "linkage").Get("linkage").Bindings);
        Assert.Equal(kind, binding.Kind);

        string format = kind == GpuResourceKind.TextureReadOnly ? """ [[vk::image_format("rgba32f")]]""" : "";
        var refusal = Assert.Throws<ShaderBuildException>(() => BuildSource(Source(writableType, format)));

        Assert.Equal((ShaderBuildFailure.ManifestInvalid, "linkage", "Storage"),
            (refusal.Failure, refusal.ProgramId, refusal.Parameter));

        string Source(string resourceType, string imageFormat) => $$"""
            [[vk::binding(0, 0)]]{{imageFormat}} {{resourceType}} Storage;
            [shader("vertex")] float4 vertexMain(float2 p : TEXCOORD0) : SV_Position
            { return float4(p, 0.0, 1.0) + {{read}}; }
            [shader("fragment")] float fragmentMain() : SV_Depth { return {{read}}.x; }
            """;
    }

    [Theory]
    [InlineData(false, "Texture")]
    [InlineData(true, "Output")]
    public void Mixed_resource_kinds_share_their_register_file_across_sets(bool swapUavs, string firstParameter)
    {
        BundleBinding[] bindings =
        [
            new("Texture", 0, 0, BundleResourceKind.TextureReadOnly, 0, 0),
            new("Output", 0, 1, BundleResourceKind.StructuredBufferReadWrite, 0, 0),
            new("Input", 1, 0, BundleResourceKind.StructuredBufferReadOnly, 1, 1),
            new("Image", 1, 1, BundleResourceKind.TextureReadWrite, 1, 1),
        ];

        D3D11LinkageRules.RequireRegisters(bindings);
        var first = swapUavs ? 1 : 0;
        bindings[first] = bindings[first] with { HlslRegister = 1 };
        bindings[first + 2] = bindings[first + 2] with { HlslRegister = 0 };

        var refusal = Assert.Throws<ShaderBuildException>(() => D3D11LinkageRules.RequireRegisters(bindings));

        Assert.Equal(ShaderBuildFailure.ManifestInvalid, refusal.Failure);
        Assert.Equal(firstParameter, refusal.Parameter);
    }
}
