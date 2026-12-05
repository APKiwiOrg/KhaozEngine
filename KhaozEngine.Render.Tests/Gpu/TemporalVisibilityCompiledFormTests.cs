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
    public sealed partial class TemporalVisibilityCompiledFormTests(ITestOutputHelper output)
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

        public static TheoryData<string, bool, int, int, int> HistoricalCounts => new()
        {
            { nameof(ShaderSources.TemporalAccumulateFrag), true, 30, 0, 14 },
            { nameof(ShaderSources.TemporalAccumulateHalfFrag), true, 30, 0, 14 },
            { nameof(ShaderSources.TemporalAccumulateAtDisplaySizeFrag), true, 30, 0, 14 },
            { nameof(ShaderSources.TemporalAccumulateAtDisplaySizeHalfFrag), true, 30, 0, 14 },
            { "frozen D helper", false, 7, 0, 4 },
            { nameof(ShaderSources.TemporalAccumulateFrag) + " (Metal)", false, 42, 8, 14 },
            { nameof(ShaderSources.TemporalAccumulateHalfFrag) + " (Metal)", false, 42, 8, 14 },
            { nameof(ShaderSources.TemporalAccumulateAtDisplaySizeFrag) + " (Metal)", false, 42, 8, 14 },
            { nameof(ShaderSources.TemporalAccumulateAtDisplaySizeHalfFrag) + " (Metal)", false, 42, 8, 14 },
            { "shipped decision helper (Metal)", false, 16, 8, 4 },
        };

        static string Program(string name) => name switch
            {
                nameof(ShaderSources.TemporalAccumulateFrag) => ShaderSources.TemporalAccumulateFrag,
                nameof(ShaderSources.TemporalAccumulateHalfFrag) => ShaderSources.TemporalAccumulateHalfFrag,
                nameof(ShaderSources.TemporalAccumulateAtDisplaySizeFrag) => ShaderSources.TemporalAccumulateAtDisplaySizeFrag,
                nameof(ShaderSources.TemporalAccumulateAtDisplaySizeHalfFrag)
                    => ShaderSources.TemporalAccumulateAtDisplaySizeHalfFrag,
                "frozen D helper" => HelperProgram,
                "shipped decision helper" => DecisionHelperProgram,
                _ => throw new ArgumentOutOfRangeException(nameof(name), name, "not a counted program"),
            };

        static string FrozenMetalProxy(string program)
        {
            string key = program switch
            {
                nameof(ShaderSources.TemporalAccumulateFrag) => "accumulate-full",
                nameof(ShaderSources.TemporalAccumulateHalfFrag) => "accumulate-half",
                nameof(ShaderSources.TemporalAccumulateAtDisplaySizeFrag) => "accumulate-display-full",
                nameof(ShaderSources.TemporalAccumulateAtDisplaySizeHalfFrag) => "accumulate-display-half",
                "shipped decision helper" => "decision",
                _ => throw new ArgumentOutOfRangeException(nameof(program), program, "Unknown historical Metal-policy input."),
            };
            using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", "taa-visibility-frozen",
                key + "-metal-proxy.glsl.gz"));
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip);
            string captured = reader.ReadToEnd();
            string legacy = TemporalVisibilityGatherPolicy.ForBackend(Program(program), GpuBackendKind.MetalNative);
            Assert.Equal(captured, legacy.Replace("\r\n", "\n", StringComparison.Ordinal));
            return captured;
        }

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
        [MemberData(nameof(HistoricalCounts))]
        public void HistoricalPassTwoHasItsPinnedOpcodeCounts(string program, bool asD, int fetches, int gathers, int loops)
        {
            string source = program.EndsWith(" (Metal)", StringComparison.Ordinal) ? FrozenMetalProxy(program[..^8])
                : asD ? FrozenAccumulate(program) : Program(program);
            byte[] spirv = SpirvFrontEnd.ToSpirv(source, GpuShaderStages.Fragment, "visibility form " + program);
            (int f, int g, int l) = (Count(spirv, OpImageFetch), Count(spirv, OpImageGather), Count(spirv, OpLoopMerge));
            output.WriteLine($"{program}{(asD ? " as D" : "")}: {f} OpImageFetch, {g} OpImageGather, {l} OpLoopMerge, "
                + $"{spirv.Length / 4} words");
            Assert.Equal((fetches, gathers, loops), (f, g, l));
        }

        static string FrozenAccumulate(string program)
        {
            var role = program.Contains("AtDisplaySize", StringComparison.Ordinal)
                ? TemporalVisibilityFrozenDClosure.Role.AccumulateDisplay : TemporalVisibilityFrozenDClosure.Role.Accumulate;
            return TemporalVisibilityFrozenDClosure.Fragment(role, program.Contains("Half", StringComparison.Ordinal),
                TemporalVisibilityFrozenDClosure.Lock.Precise);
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
