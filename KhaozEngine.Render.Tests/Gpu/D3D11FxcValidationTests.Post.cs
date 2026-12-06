using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Render3D.Internal;
using Vortice.D3DCompiler;
using Vortice.Direct3D11.Shader;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class D3D11FxcValidationTests
{
    [Theory]
    [InlineData(PostProgramIds.TransitionSolid, 0, 1)]
    [InlineData(PostProgramIds.TransitionCrossfade, 1, 1)]
    [InlineData(PostProgramIds.MotionVectorsView, 1, 1)]
    [InlineData(PostProgramIds.Palette, 2, 1)]
    [InlineData(PostProgramIds.EdgeTemporal, 2, 2)]
    public void Post_program_links_FXC_varyings_and_targets(string programId, int pixelInputCount, int targetCount)
    {
        if (!KhaozEngineD3D11.IsPlatformSupported) return;

        VerifyFullscreenSignature(programId, "", pixelInputCount, targetCount);
    }

    static IEnumerable<object[]> FineFixtureKeys()
    {
        yield return ["transport", ""];
        yield return ["classify-export", ""];
        yield return ["children", ""];
        yield return ["result", ""];
        yield return ["motion-display", "checked"];
        yield return ["motion-display", "certified"];
        yield return ["motion-fine", ""];
        foreach (string role in new[] { "paths-resolve", "paths-accumulate", "paths-accumulate-display" })
        {
            yield return [role, "reasons"];
            yield return [role, "decision"];
            yield return [role, "footprint"];
        }
        foreach (string role in new[] { "no-barriers-resolve", "no-barriers-accumulate", "no-barriers-accumulate-display" })
            yield return [role, ""];
        foreach (string role in new[] { "shimmer-resolve", "shimmer-accumulate", "shimmer-accumulate-display", "shimmer-debug" })
            yield return [role, ""];
        yield return ["resolve", "nearest"];
        yield return ["resolve", "markers"];
        yield return ["update", "copy-up"];
        foreach (string pass in new[] { "classify", "classify-store", "resolve", "transport", "motion-fine", "debug", "probe" })
            foreach (string gate in new[] { "narrower", "wider", "original", "marks-only" })
                yield return [pass, gate];
    }

    [Fact]
    public void FineFixtureRosterCoversAllCompiledVariants()
    {
        var actual = TemporalDetailFixturePrograms.Bundle.Programs
            .Where(program => program.Id.StartsWith(TemporalDetailFixturePrograms.Prefix, StringComparison.Ordinal))
            .Select(program => (program.Id, program.Variant));
        Assert.Equal(FineFixtureKeys().Select(row => (TemporalDetailFixturePrograms.Prefix + (string)row[0], (string)row[1])).Order(),
            actual.Order());
    }

    public static TheoryData<string, string, int, int> TemporalSignatures()
    {
        var cases = new TheoryData<string, string, int, int>();
        foreach (string variant in new[] { "checked", "certified" })
        {
            cases.Add("temporal.resolve", variant, 2, 2);
            cases.Add("temporal.accumulate", variant, 2, 2);
            cases.Add("temporal.accumulate-display", variant, 2, 2);
            cases.Add("temporal.debug", variant, 1, 1);
            cases.Add("temporal.probe", variant, 1, 1);
        }
        cases.Add("temporal.prepare", "", 2, 5);
        cases.Add("temporal.depth-store", "", 2, 1);
        cases.Add("temporal.depth-visibility-store", "", 2, 2);
        cases.Add("temporal.detail-classify", "", 2, 1);
        cases.Add("temporal.detail-classify-store", "", 2, 3);
        cases.Add("temporal.detail-resolve", "", 2, 6);
        cases.Add("temporal.detail-update", "", 2, 1);
        cases.Add("temporal.detail-debug", "", 1, 1);
        cases.Add("temporal.detail-probe", "", 1, 1);
        cases.Add("temporal.sharpen", "", 1, 1);
        cases.Add("temporalVisibilityProbe.case", "", 2, 6);
        cases.Add("temporalVisibilityProbe.classifier", "", 2, 2);
        cases.Add("temporalVisibilityProbe.unruled", "", 2, 2);
        cases.Add("temporalVisibilityProbe.decision", "", 2, 2);
        cases.Add("temporalVisibilityProbe.decisionSlow", "", 2, 2);
        cases.Add("temporalVisibilityProbe.mask", "", 2, 1);
        cases.Add("temporalVisibilityProbe.lock", "", 2, 1);
        cases.Add("temporalVisibilityProbe.release", "", 2, 1);
        foreach (var key in FineFixtureKeys())
        {
            string pass = (string)key[0];
            int targets = pass switch
            {
                "transport" => 7,
                "resolve" => 6,
                "classify-store" => 3,
                "children" => 4,
                "result" or "motion-display" or "motion-fine" => 2,
                "paths-resolve" or "paths-accumulate" or "paths-accumulate-display" => 2,
                "no-barriers-resolve" or "no-barriers-accumulate" or "no-barriers-accumulate-display" => 2,
                "shimmer-resolve" or "shimmer-accumulate" or "shimmer-accumulate-display" => 2,
                _ => 1,
            };
            cases.Add(TemporalDetailFixturePrograms.Prefix + pass, (string)key[1],
                pass is "children" or "shimmer-debug" or "debug" or "probe" ? 1 : 2, targets);
        }
        return cases;
    }

    [Theory, MemberData(nameof(TemporalSignatures))]
    public void Temporal_program_links_FXC_varyings_and_targets(string programId, string variant,
        int pixelInputCount, int targetCount)
    {
        if (!KhaozEngineD3D11.IsPlatformSupported) return;

        VerifyFullscreenSignature(programId, variant, pixelInputCount, targetCount);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    static void VerifyFullscreenSignature(string programId, string variant, int pixelInputCount, int targetCount)
    {
        GpuShaderProgram program = programId.StartsWith(TemporalDetailFixturePrograms.Prefix, StringComparison.Ordinal)
            || programId.StartsWith("temporalVisibilityProbe.", StringComparison.Ordinal)
            ? TemporalDetailFixturePrograms.Bundle.Get(programId, variant) : Render3DShaderBundle.Get(programId, variant);
        bool captureRole = TemporalDxbcCapture.Roster().Contains((programId, variant));
        var compiled = captureRole ? CompileTemporalWithEvidence(program).Compiled
            : D3D11ShaderBuild.Program(program, D3D11ShaderDebug.Optimized, cache: null);
        using var vertex = Compiler.Reflect<ID3D11ShaderReflection>(compiled.VertexDxbc);
        using var pixel = Compiler.Reflect<ID3D11ShaderReflection>(compiled.FragmentDxbc);

        (string Semantic, int Index, int Register)[] varyings = [("TEXCOORD", 0, 0), ("SV_POSITION", 0, 1)];
        Assert.Equal(varyings, vertex.OutputParameters.Select(Binding));
        Assert.Equal(varyings[..pixelInputCount], pixel.InputParameters.Select(Binding));
        Assert.Equal(Enumerable.Range(0, targetCount).Select(i => ("SV_TARGET", i, i)), pixel.OutputParameters.Select(Binding));
        if (captureRole) TemporalVisibilityDxbcRealProgramTests.RequireActiveShape(program, Disassemble(compiled.FragmentDxbc));
        if (TemporalArtifactRoles.IsNoBarriers(programId))
            Assert.Empty(TemporalActiveDxbc.Inspect(program, Disassemble(compiled.FragmentDxbc)));
    }

    static (string, int, int) Binding(ShaderParameterDescription parameter)
        => (parameter.SemanticName.ToUpperInvariant(), (int)parameter.SemanticIndex, (int)parameter.Register);
}
