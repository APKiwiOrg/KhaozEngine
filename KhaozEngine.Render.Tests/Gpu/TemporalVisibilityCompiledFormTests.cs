using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Pins the bundled second pass and its standalone visibility decision on Vulkan and Metal.</summary>
    public sealed partial class TemporalVisibilityCompiledFormTests
    {
        const uint OpImageFetch = 95, OpImageGather = 96, OpLoopMerge = 246;

        const string HelperBindings = "#version 450\n" + @"
layout(set=0,binding=0) uniform texture2D SceneDepth;
layout(set=0,binding=1) uniform texture2D MotionTex;
layout(set=0,binding=2) uniform texture2D PrevDepth;
layout(set=0,binding=3) uniform texture2D KeyShadowVisibility;
layout(set=0,binding=4) uniform texture2D PreviousKeyShadowVisibility;
layout(set=0,binding=5) uniform sampler LinearClamp;
layout(set=0,binding=6) uniform Probe { vec4 CurrentDepth; vec4 Sizes; vec4 Jitter; vec4 PreviousJitter; vec4 Site; };
" + ShaderSources.TemporalCommonGlsl + ShaderSources.TemporalResolveTuningGlsl;

        // D's helper alone, with every input it reads bound, so its own fetches and loops count apart from the pass.
        const string HelperProgram = HelperBindings + TemporalVisibilityFrozenD.VisibilityGlsl + @"
layout(location=0) out vec4 Result;
void main() {
    float change = 0.0;
    bool valid = temporalVisibilityChange(Site.xy, ivec2(Site.zw), ivec2(Sizes.xy) - 1, Site.xy + Jitter.xy,
        Sizes.z, change);
    Result = vec4(change, valid ? 1.0 : 0.0, 0.0, 1.0);
}";

        /// <summary>The shipped decision alone, D's slow path and the fast path, with the same bindings and its
        /// current mask from the uniforms.</summary>
        internal const string DecisionHelperProgram = HelperBindings + ShaderSources.TemporalVisibilityMaskGlsl
            + ShaderSources.TemporalVisibilityGlsl + @"
layout(location=0) out vec4 Result;
void main() {
    float change = 0.0;
    uint path = 0u;
    bool release = temporalVisibilityReleases(Site.xy, ivec2(Site.zw), ivec2(Sizes.xy) - 1, Site.xy + Jitter.xy,
        Sizes.z, floatBitsToUint(Sizes.w), change, path);
    Result = vec4(change, release ? 1.0 : 0.0, float(path), 1.0);
}";

        [Theory]
        [InlineData("temporal.accumulate", "checked", 35, 12, 14, 40, 1, 16)]
        [InlineData("temporal.accumulate-display", "checked", 35, 12, 14, 40, 1, 16)]
        [InlineData("temporalVisibilityProbe.decision", "", 17, 12, 6, 22, 1, 8)]
        public void PassTwoHasItsPinnedOpcodeCounts(string id, string variant, int fetches, int gathers, int loops,
            int metalReads, int metalGathers, int metalLoops)
        {
            GpuShaderProgram program = TemporalDxbcCapture.Program(id, variant);
            ReadOnlySpan<byte> spirv = program.Fragment.Spirv.Span;
            Assert.Equal((fetches, gathers, loops),
                (Count(spirv, OpImageFetch), Count(spirv, OpImageGather), Count(spirv, OpLoopMerge)));
            string msl = program.Fragment.Msl;
            Assert.Equal((metalReads, metalGathers, metalLoops), (Regex.Matches(msl, @"\.read\(").Count,
                Regex.Matches(msl, @"\.gather\(").Count, Regex.Matches(msl, @"\b(?:for|while)\s*\(").Count));
        }

        [Theory]
        [MemberData(nameof(TemporalVisibilityDxbcRealProgramTests.ActiveFragments), MemberType = typeof(TemporalVisibilityDxbcRealProgramTests))]
        public void BundledVulkanAndMetalFragmentsPreserveTheTemporalReadsAndOrderedRelease(string id, string variant)
        {
            var program = TemporalDxbcCapture.Program(id, variant);
            Assert.Empty(TemporalBundledSpirv.Inspect(program, program.Fragment.Spirv.Span));
            Assert.Empty(TemporalBundledMetal.Inspect(program, program.Fragment.Msl));
            if (variant == "certified")
                Assert.DoesNotContain(program.Bindings,
                    binding => binding.Name is "KeyShadowVisibility" or "PreviousKeyShadowVisibility" or "VisibilityHistory");
        }

        [Theory]
        [InlineData("resolve")]
        [InlineData("accumulate")]
        [InlineData("accumulate-display")]
        public void BundledPathExportsUseTheCheckedProgramsExactLayouts(string role)
        {
            GpuShaderProgram production = Render3DShaderBundle.Get("temporal." + role, "checked");
            foreach (string variant in new[] { "reasons", "decision", "footprint" })
            {
                GpuShaderProgram export = TemporalDetailFixturePrograms.Get("paths-" + role, variant);
                Assert.Equal(production.Bindings.ToArray(), export.Bindings.ToArray());
                Assert.False(production.Fragment.Spirv.Span.SequenceEqual(export.Fragment.Spirv.Span));
                Assert.NotEqual(production.Fragment.Hlsl, export.Fragment.Hlsl);
                Assert.NotEqual(production.Fragment.Msl, export.Fragment.Msl);
            }
        }

        /// <summary>Instructions with <paramref name="opcode"/> in a SPIR-V module, walked by word count after the
        /// five-word header.</summary>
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
