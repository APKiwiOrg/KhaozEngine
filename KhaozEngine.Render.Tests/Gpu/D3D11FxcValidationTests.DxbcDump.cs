using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Render3D.Internal;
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
            GpuShaderProgram program = programId.StartsWith("temporal.", StringComparison.Ordinal)
                ? Render3DShaderBundle.Get(programId, variant)
                : TemporalDetailFixturePrograms.Bundle.Get(programId, variant);
            var compiled = D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
            string key = $"{program.Id}|{(program.Variant.Length == 0 ? "-" : program.Variant)}";
            PrintSource(key, program.Vertex, "vertex", D3D11ShaderStage.Vertex, program.VertexPreciseMath);
            PrintSource(key, program.Fragment, "fragment", D3D11ShaderStage.Fragment, program.VertexPreciseMath);

            // Job logs may lose trailing spaces, which carry no meaning in the FXC listing.
            string[] lines = Disassemble(compiled.FragmentDxbc).ReplaceLineEndings("\n").Split('\n')
                .Select(line => line.TrimEnd()).ToArray();
            for (int i = 0; i < lines.Length; i++)
                _output?.WriteLine($"TAADXBC|{key}|fragment|{i}|{lines[i]}");
            _output?.WriteLine($"TAADXBCEND|{key}|fragment|{lines.Length}|{TemporalDxbcCapture.Hash(string.Join('\n', lines))}");
        }

        void PrintSource(string key, GpuShaderStageCode code, string stageName, D3D11ShaderStage stage, bool vertexPrecise)
        {
            var options = new GpuShaderCompileOptions(vertexPrecise);
            uint flags = D3D11ShaderCompileFlags.For(stage, D3D11ShaderDebug.Optimized, options);
            string hash = TemporalDxbcCapture.Hash(code.Hlsl);
            _output?.WriteLine($"TAAHLSL|{key}|{stageName}|{D3D11ShaderProfile.For(stage)}|{code.EntryPoint}|{flags:x8}|{hash}");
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
