using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Checks the texture instructions in the bundled cascade, gather and visibility reference shaders.</summary>
    public sealed class TemporalShadowGatherCompileTests(ITestOutputHelper output)
    {
        const uint OpImageSampleExplicitLod = 88;
        const uint OpImageFetch = 95;
        const uint OpImageGather = 96;

        [Fact]
        public void The_gather_candidate_compiles_to_a_spirv_image_gather()
        {
            ReadOnlySpan<byte> spirv = ShadowFilter("gather").Spirv.Span;
            int gathers = Count(spirv, OpImageGather);
            int samples = Count(spirv, OpImageSampleExplicitLod);
            output.WriteLine($"Bundled gather SPIR-V: {gathers} OpImageGather, {samples} OpImageSampleExplicitLod.");
            Assert.True(gathers >= 1, "The gather candidate emitted no OpImageGather.");
            Assert.Equal(0, samples);
            Assert.Equal(0, Count(spirv, OpImageFetch));
        }

        [Fact]
        public void The_shipped_filter_uses_explicit_fetches_and_no_gather()
        {
            ReadOnlySpan<byte> spirv = ShadowFilter("cascade").Spirv.Span;
            int gathers = Count(spirv, OpImageGather);
            int samples = Count(spirv, OpImageSampleExplicitLod);
            output.WriteLine($"Bundled cascade SPIR-V: {gathers} OpImageGather, {samples} OpImageSampleExplicitLod.");
            Assert.Equal(0, gathers);
            Assert.True(samples >= 1,
                "The shipped filter has no explicit-LOD fetch, so it is not the point-fetch comparison footprint.");
        }

        [Fact]
        public void The_gather_candidate_cross_compiles_to_msl_and_hlsl_gathers()
        {
            RequireNativeGather(ShadowFilter("gather"));
        }

        internal static void RequireVisibilityOracleSampling(GpuShaderStageCode fragment, bool gather)
        {
            ReadOnlySpan<byte> spirv = fragment.Spirv.Span;
            int gathers = Count(spirv, OpImageGather);
            int fetches = Count(spirv, OpImageFetch);
            Assert.Equal(0, Count(spirv, OpImageSampleExplicitLod));
            if (gather)
            {
                Assert.True(gathers > 0);
                Assert.Equal(0, fetches);
                RequireNativeGather(fragment);
                return;
            }
            Assert.Equal(0, gathers);
            Assert.True(fetches > 0);
            Assert.DoesNotContain(".gather(", fragment.Msl, StringComparison.Ordinal);
            Assert.DoesNotContain(".GatherRed(", fragment.Hlsl, StringComparison.Ordinal);
            Assert.Contains(".read(", fragment.Msl, StringComparison.Ordinal);
            Assert.Contains(".Load(", fragment.Hlsl, StringComparison.Ordinal);
        }

        static GpuShaderStageCode ShadowFilter(string variant) =>
            GpuShaderBundle.FromAssembly(typeof(TemporalShadowGatherCompileTests).Assembly)
                .Get("landing12Scene.shadow-filter", variant).Fragment;

        static void RequireNativeGather(GpuShaderStageCode fragment)
        {
            Assert.Contains(".gather(", fragment.Msl, StringComparison.Ordinal);
            Assert.Contains(".GatherRed(", fragment.Hlsl, StringComparison.Ordinal);
        }

        /// <summary>Counts an opcode by walking the SPIR-V instructions after the five-word header.</summary>
        static int Count(ReadOnlySpan<byte> spirv, uint opcode)
        {
            int n = 0;
            for (int i = 5 * 4; i + 4 <= spirv.Length;)
            {
                uint word = BitConverter.ToUInt32(spirv[i..]);
                if ((word & 0xFFFF) == opcode) n++;
                int words = (int)(word >> 16);
                if (words == 0) throw new InvalidOperationException("A zero-length SPIR-V instruction.");
                i += words * 4;
            }
            return n;
        }
    }
}
