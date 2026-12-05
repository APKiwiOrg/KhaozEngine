using System;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D.Internal;
using Vortice.D3DCompiler;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu
{
    public sealed partial class D3D11FxcValidationTests
    {
        readonly ITestOutputHelper? _output;

        public D3D11FxcValidationTests(ITestOutputHelper output) => _output = output;

        /// <summary>The archived full and half render programs with paired FXC fixtures.</summary>
        internal static readonly (string Name, string Source)[] VisibilityPrograms =
        [
            (nameof(ShaderSources.TemporalAccumulateFrag), ShaderSources.TemporalAccumulateFrag),
            (nameof(ShaderSources.TemporalAccumulateHalfFrag), ShaderSources.TemporalAccumulateHalfFrag),
            (nameof(ShaderSources.TemporalAccumulateAtDisplaySizeFrag), ShaderSources.TemporalAccumulateAtDisplaySizeFrag),
            (nameof(ShaderSources.TemporalAccumulateAtDisplaySizeHalfFrag),
                ShaderSources.TemporalAccumulateAtDisplaySizeHalfFrag),
            (nameof(ShaderSources.TemporalResolveFrag), ShaderSources.TemporalResolveFrag),
            (nameof(ShaderSources.TemporalResolveHalfFrag), ShaderSources.TemporalResolveHalfFrag),
        ];

        /// <summary>The decision helper with its decision replaced by one that only calls D, without the tuning
        /// declarations added after D, so its pinned source stays D's.</summary>
        internal static string DHelperProgram
        {
            get
            {
                string program = TemporalVisibilityCompiledFormTests.DecisionHelperProgram
                    .Replace(ShaderSources.TemporalVisibilityGlsl, TemporalVisibilityFrozenD.VisibilityGlsl + DHelperDecision,
                        StringComparison.Ordinal);
                foreach (TemporalVisibilityFrozenDLaterChanges.Change tuning in new[]
                {
                    TemporalVisibilityFrozenDLaterChanges.ShadingFlickerTuning,
                    TemporalVisibilityFrozenDLaterChanges.StillLockTuning,
                    TemporalVisibilityFrozenDLaterChanges.PrecisionFloorTuning,
                })
                    program = TemporalVisibilityFrozenDLaterChanges.Restore(program, tuning);
                return program;
            }
        }

        // A decision that only calls D, so D's helper compiles with the same main as the shipped one.
        const string DHelperDecision = @"
const uint VisibilityFastPath = 1u, VisibilitySlowPath = 2u, VisibilityRangeSkip = 4u, VisibilityChangeComputed = 8u;
bool temporalVisibilityReleases(vec2 uv, ivec2 centre, ivec2 last, vec2 previousUv, float expectedDepth,
    uint currentMask, out float signedChange, out uint path) {
    bool valid = temporalVisibilityChange(uv, centre, last, previousUv, expectedDepth, signedChange);
    path = VisibilitySlowPath | (valid ? VisibilityChangeComputed : 0u);
    return valid && abs(signedChange) > VisibilityReleaseThreshold;
}
";

        [SupportedOSPlatform("windows")]
        internal static string Disassemble(string fragment, string label)
        {
            CrossCompiledPair hlsl = SpirvCrossCompile.GlslPairToHlsl(ShaderSources.FullscreenVert, fragment, label);
            byte[] dxbc = D3D11Fxc.Compile(hlsl.FragmentSource, D3D11ShaderProfile.Fragment, D3D11ShaderDebug.Optimized,
                label);
            return Disassemble(dxbc);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        [SupportedOSPlatform("windows")]
        internal static unsafe string Disassemble(ReadOnlySpan<byte> dxbc)
        {
            fixed (byte* bytes = dxbc)
            {
                using var disassembly = Compiler.Disassemble((nint)bytes, dxbc.Length, DisasmFlags.None, null!);
                return disassembly.AsString();
            }
        }
    }
}
