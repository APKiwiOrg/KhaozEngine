using System;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using OceanUbo = KhaozEngine.Render3D.Rendering.OceanFftProducer.OceanUbo;

namespace KhaozEngine.Tests.Gpu;

public sealed class OceanFftShaderValidationTests
{
    [Fact]
    public void Cascade_ceiling_and_ubo_layout_match_the_compiled_kernels()
    {
        Assert.Equal(3, OceanSpectrum.MaxCascades);
        // Legacy GLSL surface evidence. The water draw reads the live bundled array in OceanFftGoldenTests.
        Assert.Contains($"const int KE_MAX_CASCADES = {OceanSpectrum.MaxCascades};", FrozenWaterShaders.SurfaceVertex);
        Assert.Contains($"const int KE_MAX_CASCADES = {OceanSpectrum.MaxCascades};", FrozenWaterShaders.SurfaceFragment);

        string[] members = [nameof(OceanUbo.Cascade0), nameof(OceanUbo.Cascade1), nameof(OceanUbo.Cascade2),
            nameof(OceanUbo.Timing), nameof(OceanUbo.Foaming)];
        int[] offsets = members.Select(member => Marshal.OffsetOf<OceanUbo>(member).ToInt32()).ToArray();
        Assert.Equal(new[] { 0, 16, 32, 48, 64 }, offsets);
        Assert.Equal(80, Marshal.SizeOf<OceanUbo>());
        Assert.Equal(80u, OceanFftProducer.UboBytes);

        var bundle = GpuShaderBundle.FromAssembly(typeof(OceanFftProducer).Assembly);
        foreach (string id in new[] { "ocean.row", "ocean.column" })
        {
            var code = new OceanSpirvMetadata(bundle.GetCompute(id, "n256").Compute.Spirv.Span);
            var (cascadeCount, slotOffsets, bytes) = code.UniformLayout();
            Assert.Equal(OceanSpectrum.MaxCascades, cascadeCount);
            Assert.Equal(offsets, slotOffsets);
            Assert.Equal(Marshal.SizeOf<OceanUbo>(), bytes);
        }
    }

    [Theory]
    [InlineData("ocean.row")]
    [InlineData("ocean.column")]
    public void Wide_kernels_use_eight_kibibytes_of_scratch_and_only_workgroup_fences(string id)
    {
        var bundle = GpuShaderBundle.FromAssembly(typeof(OceanFftProducer).Assembly);
        var program = bundle.GetCompute(id, "n256");
        var spirv = new OceanSpirvMetadata(program.Compute.Spirv.Span);

        Assert.Equal(8192, spirv.WorkgroupBytes());
        spirv.AssertWorkgroupBarriers();
        Assert.Matches(@"\bthreadgroup_barrier\s*\(\s*(?:metal::)?mem_flags::mem_threadgroup\s*\)", program.Compute.Msl);
        Assert.DoesNotContain("mem_device", program.Compute.Msl);
        Assert.Contains("GroupMemoryBarrierWithGroupSync", program.Compute.Hlsl);
        Assert.DoesNotContain("DeviceMemoryBarrier", program.Compute.Hlsl);
        Assert.DoesNotContain("AllMemoryBarrier", program.Compute.Hlsl);

        if (id == "ocean.column")
        {
            spirv.AssertStoreOnlyRgba16fArray();
            Assert.Matches(@"texture2d_array<float, access::write> OceanMap\w*\b", program.Compute.Msl);
        }
    }

    [Theory]
    [InlineData("ocean.row", "H0Buf", "WorkBuf")]
    [InlineData("ocean.column", "WorkBuf", "FoamBuf")]
    public void Kernels_use_raw_storage_views(string id, string firstBuffer, string secondBuffer)
    {
        var bundle = GpuShaderBundle.FromAssembly(typeof(OceanFftProducer).Assembly);
        var code = bundle.GetCompute(id, "n256").Compute;

        Assert.Equal(new[] { (1, 4), (2, 4) }, new OceanSpirvMetadata(code.Spirv.Span).StorageStrides());
        Assert.Matches($@"\bRWByteAddressBuffer\s+{firstBuffer}\w*\s*:\s*register\(u0\)", code.Hlsl);
        Assert.Matches($@"\bRWByteAddressBuffer\s+{secondBuffer}\w*\s*:\s*register\(u1\)", code.Hlsl);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(96)]
    [InlineData(512)]
    public void An_unsupported_ocean_resolution_refuses_variant_selection(int resolution)
        => Assert.Equal(nameof(resolution), Assert.Throws<ArgumentOutOfRangeException>(
            () => OceanFftPrograms.Variant(resolution)).ParamName);
}
