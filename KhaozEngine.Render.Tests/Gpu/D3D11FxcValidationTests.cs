using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Runs FXC and checks the linkage of bundled Shader Model 5.0 programs without a device.</summary>
    public sealed partial class D3D11FxcValidationTests
    {
        static GpuShaderBundle Fixtures => GpuShaderBundle.FromAssembly(typeof(D3D11FxcValidationTests).Assembly);

        public static TheoryData<string, string> FrozenTemporalKeys()
        {
            var keys = new TheoryData<string, string>();
            foreach (var (id, variant) in TemporalFrozenOraclePrograms.Roster)
                keys.Add(id, variant);
            return keys;
        }

        [Theory, MemberData(nameof(FrozenTemporalKeys))]
        public void EveryFrozenTemporalProgramSurvivesFxcWithAContiguousSignature(string id, string variant)
        {
            GpuShaderProgram program = TemporalFrozenOraclePrograms.Inputs()
                .Single(input => input.Id == id && input.Variant == variant).Program;
            if (!KhaozEngineD3D11.IsPlatformSupported) return;
            var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
            Assert.NotEmpty(compiled.VertexDxbc);
            Assert.NotEmpty(compiled.FragmentDxbc);
        }

        [Theory]
        [InlineData("cascade")]
        [InlineData("gather")]
        public void TheShadowFilterKernels_ExplicitAndGather_SurviveFxc(string variant)
        {
            var program = Fixtures.Get("landing12Scene.shadow-filter", variant);
            if (!KhaozEngineD3D11.IsPlatformSupported) return;
            var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
            Assert.NotEmpty(compiled.VertexDxbc);
            Assert.NotEmpty(compiled.FragmentDxbc);
        }

        [Theory]
        [MemberData(nameof(ShippedShaderBundles.ComputeCases), MemberType = typeof(ShippedShaderBundles))]
        [InlineData("KhaozEngine.Render.Tests", "landing12Compute.reduce", "")]
        [InlineData("KhaozEngine.Render.Tests", "landing12Compute.image-write", "")]
        [InlineData("KhaozEngine.Render.Tests", "landing12Compute.fft-stage", "")]
        public void EveryBundledComputeVariant_SurvivesFxc(string assembly, string id, string variant)
        {
            var bundle = assembly == "KhaozEngine.Render.Tests"
                ? Fixtures
                : GpuShaderBundle.FromAssembly(ShippedShaderBundles.For(assembly));
            var program = bundle.GetCompute(id, variant);
            if (!KhaozEngineD3D11.IsPlatformSupported) return;
            CompileBundledComputeOnWindows(program);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        [SupportedOSPlatform("windows")]
        static void CompileBundledComputeOnWindows(GpuComputeProgram program)
        {
            var compiled = D3D11ShaderBuild.Compute(program, D3D11ShaderDebug.Optimized, cache: null);
            Assert.NotEmpty(compiled.Dxbc);

            if (program.Variant == "n256" && program.Id is ("ocean.row" or "ocean.column"))
            {
                string listing = Disassemble(compiled.Dxbc);
                Assert.Matches(@"(?m)^[ \t]*(?:\d+:[ \t]*)?sync_g_t\b", listing);
                Assert.DoesNotContain("sync_u", listing);
                if (program.Id == "ocean.column")
                {
                    Assert.Contains("store_uav_typed", listing);
                    Assert.DoesNotContain("ld_uav_typed", listing);
                }
            }
        }

        [Fact]
        public void PreciseComputeAndVertexSurviveFxcAndPartitionTheDiskCache()
        {
            var defaultCompute = Fixtures.GetCompute("landing12Compute.scalar-default");
            var preciseCompute = Fixtures.GetCompute("landing12Compute.scalar-precise");
            var defaultGraphics = Fixtures.Get("landing12Compute.vertex-default");
            var preciseGraphics = Fixtures.Get("landing12Compute.vertex-precise");
            Assert.Equal((false, true, false, true),
                (defaultCompute.PreciseMath, preciseCompute.PreciseMath, defaultGraphics.VertexPreciseMath,
                    preciseGraphics.VertexPreciseMath));
            if (!KhaozEngineD3D11.IsPlatformSupported) return;

            const uint flags = D3D11ShaderDebug.Optimized;
            string directory = Path.Combine(Path.GetTempPath(), "ke-precise-dxbc-" + Guid.NewGuid().ToString("N"));
            try
            {
                var cache = new D3D11DxbcCache(directory);
                var compute = new List<byte[]>();
                var vertex = new List<byte[]>();
                foreach (var (computeProgram, graphicsProgram) in new[]
                         {
                             (defaultCompute, defaultGraphics), (preciseCompute, preciseGraphics),
                             (defaultCompute, defaultGraphics), (preciseCompute, preciseGraphics),
                         })
                {
                    compute.Add(D3D11ShaderBuild.Compute(computeProgram, flags, cache).Dxbc);
                    vertex.Add(D3D11ShaderBuild.Program(graphicsProgram, flags, cache).VertexDxbc);
                }
                Assert.Equal(compute[0], compute[2]);
                Assert.Equal(compute[1], compute[3]);
                // The vertex precision policy leaves the bundled fragment and its cache key identical.
                Assert.Equal(vertex[0], vertex[2]);
                Assert.Equal(vertex[1], vertex[3]);
                Assert.Equal(5, Directory.GetFiles(directory).Length);
                AssertCached(D3D11ShaderStage.Compute, preciseCompute.Compute, preciseCompute.PreciseMath);
                AssertCached(D3D11ShaderStage.Fragment, preciseGraphics.Fragment, precise: false);

                void AssertCached(D3D11ShaderStage stage, GpuShaderStageCode code, bool precise)
                    => Assert.NotNull(cache.TryRead(D3D11ShaderKey.ForBundle(stage, flags,
                        new GpuShaderCompileOptions(precise), code.EntryPoint, code.Hlsl)));
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        }

        [Fact]
        public void HlslThatFxcRejects_FailsTheLeg()
        {
            var control = Fixtures.GetCompute("landing12Readers.workgroup");
            Assert.Equal((1024u, 1u, 1u),
                (control.ThreadGroupSizeX, control.ThreadGroupSizeY, control.ThreadGroupSizeZ));
            string hlsl = Regex.Replace(control.Compute.Hlsl, @"(\[numthreads\(1024,\s*)1(,\s*1\)\])", "${1}2$2");
            Assert.NotEqual(control.Compute.Hlsl, hlsl);
            var stage = new GpuShaderStageCode(control.Compute.EntryPoint, control.Compute.Spirv, control.Compute.Msl, hlsl);
            var mutated = new GpuComputeProgram(control.Id, control.Variant, stage, control.Bindings,
                control.ThreadGroupSizeX, control.ThreadGroupSizeY, control.ThreadGroupSizeZ, control.PreciseMath);
            if (KhaozEngineD3D11.IsPlatformSupported)
                VerifyOversizedWorkgroupRefusal(control, mutated);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        [SupportedOSPlatform("windows")]
        static void VerifyOversizedWorkgroupRefusal(GpuComputeProgram control, GpuComputeProgram mutated)
        {
            const uint flags = D3D11ShaderDebug.Optimized;
            Assert.NotEmpty(D3D11ShaderBuild.Compute(control, flags, cache: null).Dxbc);
            var error = Assert.Throws<ShaderValidationException>(() => D3D11ShaderBuild.Compute(mutated, flags, cache: null));
            Assert.Equal(ShaderValidationRefusal.D3D11FxcRejected, error.Reason);
            Assert.Equal(mutated.Id + " [compute]", error.Label);
            Assert.Equal(GpuShaderStages.Compute, error.Stage);
            Assert.Equal("cs_5_0", error.Profile);
            Assert.True(error.HResult < 0);
            Assert.False(string.IsNullOrWhiteSpace(error.Diagnostic));
        }

        [Fact]
        public void ReflectionReadsACompiledModuleAndRefusesOtherBytes()
        {
            var program = Fixtures.GetCompute("landing12Readers.workgroup");
            if (KhaozEngineD3D11.IsPlatformSupported) VerifyReflection(program);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        [SupportedOSPlatform("windows")]
        static void VerifyReflection(GpuComputeProgram program)
        {
            byte[] dxbc = D3D11ShaderBuild.Compute(program, D3D11ShaderDebug.Optimized, cache: null).Dxbc;
            var diagnostics = new D3D11ShaderReflectionApi();
            Assert.True(Assert.Single(diagnostics.Read(dxbc, 4096).Statistics, count => count.Name == "InstructionCount").Value > 0);

            byte[] other = new byte[64];
            var failure = Assert.Throws<GpuDiagnosticFailureException>(() => diagnostics.Read(other, 4096));
            Assert.Equal("d3d11.reflect-native", Assert.Single(failure.Failures).Stage);
            var refusal = Assert.Throws<ShaderValidationException>(() => D3D11Fxc.ReflectVertexInputs(other, "other"));
            Assert.Equal(ShaderValidationRefusal.D3D11VertexReflectionFailed, refusal.Reason);
        }

        [Fact]
        public void TheOverlayMeshVertexSink_KeepsTheEmittedInputSignatureGapFree()
        {
            GpuShaderProgram program = Render3DShaderBundle.Get("effects.overlay-mesh");
            uint[] locations = [0, 1, 2, 3, 4];
            Assert.Equal(locations, Semantics(program.Vertex.Hlsl, "OverlayVertex"));

            if (!KhaozEngineD3D11.IsPlatformSupported) return;
            var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
            Assert.Equal(locations, D3D11Fxc.ReflectVertexInputs(compiled.VertexDxbc, program.Id)
                .Where(input => input.Name == "TEXCOORD").Select(input => input.Index).ToArray());
        }

        [Fact]
        public void TheEmittedSignatureParse_ReadsTheSemanticsItClaimsTo()
        {
            var program = Fixtures.Get("landing12Readers.signature");

            Assert.Equal(new uint[] { 0, 1 }, Semantics(program.Vertex.Hlsl, "VertexInput"));
            Assert.Equal(new uint[] { 0 }, Semantics(program.Vertex.Hlsl, "Varyings"));
            Assert.Equal(new uint[] { 0 }, Semantics(program.Fragment.Hlsl, "Varyings"));
        }

        internal static uint[] Semantics(string hlsl, string structName)
        {
            int start = hlsl.IndexOf("struct " + structName, StringComparison.Ordinal);
            if (start < 0) return Array.Empty<uint>();
            int open = hlsl.IndexOf('{', start);
            int close = open < 0 ? -1 : hlsl.IndexOf('}', open);
            if (close < 0) return Array.Empty<uint>();

            return Regex.Matches(hlsl.Substring(open, close - open), @":\s*TEXCOORD(\d+)\s*;")
                .Select(m => uint.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
                .OrderBy(i => i)
                .ToArray();
        }
    }
}
