using System;
using System.Linq;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class TemporalFrozenOracleProgramTests
{
    [Fact]
    public void FrozenSourcesHaveOnePrebuiltProgramPerRoleAndPrecision()
    {
        if (Environment.GetEnvironmentVariable("KE_CAPTURE_TEMPORAL_ORACLES") is { Length: > 0 } destination)
        {
            TemporalFrozenOracleCapture.Write(destination);
            return;
        }

        Assert.Equal(TemporalFrozenOraclePrograms.Inputs().Select(input => (input.Id, input.Variant)).Order(),
            TemporalFrozenOraclePrograms.Roster.Order());
    }
}
