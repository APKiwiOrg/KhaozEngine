using System;
using System.Linq;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class TemporalFrozenOracleProgramTests
{
    [Fact]
    public void FrozenSourcesAndPrebuiltProgramsMatchTheCaptureRecord()
    {
        if (Environment.GetEnvironmentVariable("KE_CAPTURE_TEMPORAL_ORACLES") is { Length: > 0 } destination)
        {
            TemporalFrozenOracleCapture.Write(destination);
            return;
        }

        var provenance = TemporalFrozenOracleProvenance.Read();
        var inputs = TemporalFrozenOraclePrograms.Inputs().ToArray();
        Assert.Equal(provenance.Compiler.Toolchain, TemporalFrozenOraclePrograms.CapturedCompiler);
        Assert.Equal(provenance.VertexSourceSha256, TemporalFrozenOracleProvenance.Sha256(TemporalVisibilityFrozenDClosure.FullscreenVertex));
        Assert.Equal(provenance.Fragments, inputs.Select(TemporalFrozenOracleProvenance.FragmentInput.From));
        Assert.Equal(inputs.Select(input => (input.Id, input.Variant)).Order(), TemporalFrozenOraclePrograms.Roster.Order());
    }
}
