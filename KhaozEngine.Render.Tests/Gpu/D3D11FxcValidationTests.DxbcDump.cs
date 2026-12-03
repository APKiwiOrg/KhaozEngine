using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11;
using KhaozEngine.Gpu.D3D11.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    public sealed partial class D3D11FxcValidationTests
    {
        [VisibilityDxbcDumpFact]
        public void DumpVisibilityDisassembly()
        {
            if (!KhaozEngineD3D11.IsPlatformSupported) return;
            Dump();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        [SupportedOSPlatform("windows")]
        void Dump()
        {
            foreach (var key in TemporalDxbcCapture.Roster())
                Print(key.ProgramId, key.Variant);
            Assert.Fail("Bundled temporal DXBC dump printed. This failure retains the capture in the job log.");
        }

        [SupportedOSPlatform("windows")]
        void Print(string programId, string variant)
        {
            GpuShaderProgram program = TemporalDxbcCapture.Program(programId, variant);
            var (compiled, vertex, fragment) = CompileTemporalWithEvidence(program);
            string key = $"{program.Id}|{(program.Variant.Length == 0 ? "-" : program.Variant)}";
            PrintSource(key, "vertex", vertex);
            PrintSource(key, "fragment", fragment);

            // Job logs may lose trailing spaces, which carry no meaning in the FXC listing.
            string[] lines = Disassemble(compiled.FragmentDxbc).ReplaceLineEndings("\n").Split('\n')
                .Select(line => line.TrimEnd()).ToArray();
            for (int i = 0; i < lines.Length; i++)
                _output?.WriteLine($"TAADXBC|{key}|fragment|{i}|{lines[i]}");
            _output?.WriteLine($"TAADXBCEND|{key}|fragment|{lines.Length}|{TemporalDxbcCapture.Hash(string.Join('\n', lines))}");
        }

        void PrintSource(string key, string stage, D3D11ShaderCompileRecord record)
            => _output?.WriteLine($"TAAHLSL|{key}|{stage}|{record.FxcProfile}|{record.EntryPoint}|{record.FxcFlags:x8}|{record.HlslSha256}");

        [SupportedOSPlatform("windows")]
        static (D3D11CompiledPair Compiled, D3D11ShaderCompileRecord Vertex, D3D11ShaderCompileRecord Fragment)
            CompileTemporalWithEvidence(GpuShaderProgram program)
        {
            var diagnostics = new D3D11ShaderCompileDiagnostics();
            using var scope = diagnostics.Use();
            var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
            var records = diagnostics.GetRecords();
            Assert.Equal(2, records.Length);
            var vertex = Assert.Single(records, row => row.Stage == GpuShaderStages.Vertex);
            var fragment = Assert.Single(records, row => row.Stage == GpuShaderStages.Fragment);
            RequireStage(vertex, program.Vertex, "vs_5_0");
            RequireStage(fragment, program.Fragment, "ps_5_0");
            return (compiled, vertex, fragment);

            static void RequireStage(D3D11ShaderCompileRecord record, GpuShaderStageCode code, string profile)
            {
                Assert.False(record.CacheHit);
                Assert.Equal((uint?)Vortice.D3DCompiler.ShaderFlags.OptimizationLevel3, record.FxcFlags);
                Assert.Equal(profile, record.FxcProfile);
                Assert.Equal(code.EntryPoint, record.EntryPoint);
                Assert.Equal(TemporalDxbcCapture.Hash(code.Hlsl), record.HlslSha256);
            }
        }
    }

    /// <summary>Arms the bundled temporal DXBC dump on Windows.</summary>
    public sealed class VisibilityDxbcDumpFactAttribute : FactAttribute
    {
        /// <summary>The variable that arms the dump.</summary>
        public const string EnvironmentVariable = "KE_DUMP_VISIBILITY_DXBC";

        /// <summary>Skips off Windows, or unless <see cref="EnvironmentVariable"/> is <c>1</c>.</summary>
        public VisibilityDxbcDumpFactAttribute()
        {
            if (!OperatingSystem.IsWindows()) Skip = "the visibility DXBC dump needs FXC, which runs on Windows only";
            else if (Environment.GetEnvironmentVariable(EnvironmentVariable) != "1")
                Skip = "set " + EnvironmentVariable + "=1 to print the visibility DXBC";
        }
    }
}
