using System;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

/// <summary>The frozen fine programs cannot drift: each composed program hashes to the pin taken from production at
/// ee9b7037c, at both precisions, on every checkout. Device-free.</summary>
public sealed class TemporalDetailFrozenProgramsTests
{
    /// <summary>Permanent. The oracle is the text the fine history compiled, whatever production becomes.</summary>
    [Fact]
    public void Each_frozen_fine_program_hashes_to_its_pin_at_each_precision()
    {
        foreach (TemporalDetailFrozenPrograms.Role role in Enum.GetValues<TemporalDetailFrozenPrograms.Role>())
            foreach (TemporalResolvePrecision precision in Enum.GetValues<TemporalResolvePrecision>())
            {
                string pin = Assert.Single(TemporalDetailFrozenPrograms.Pins,
                    p => p.Role == role && p.Precision == precision).Sha256;
                Assert.Equal((role, precision, pin),
                    (role, precision, TemporalDetailFrozenPrograms.Sha256(TemporalDetailFrozenPrograms.Program(role, precision))));
            }
    }
}
