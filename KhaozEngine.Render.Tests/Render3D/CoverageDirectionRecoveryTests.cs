using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class CoverageDirectionRecoveryTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    public void CPU_and_shader_use_candidate_then_uncovered_then_authored_then_fixed(int branch, bool tangent)
    {
        Vector3 candidate = branch == 0 ? Vector3.UnitY : new(float.NaN);
        Vector3 before = branch <= 1 ? -Vector3.UnitX : new(float.PositiveInfinity);
        Vector3 authored = branch <= 2 ? -Vector3.UnitZ : new(float.NaN);
        Vector3 expected = branch == 0 ? Vector3.UnitY : branch == 1 ? -Vector3.UnitX : branch == 2 ? -Vector3.UnitZ : tangent ? Vector3.UnitX : Vector3.UnitZ;
        Assert.Equal(expected, CoverageDirectionRecovery.Resolve(candidate, branch == 0, before, authored, tangent));
        uint[] input = new[] { candidate.X, candidate.Y, candidate.Z, before.X, before.Y, before.Z, authored.X, authored.Y, authored.Z }
            .Select(BitConverter.SingleToUInt32Bits).Concat(new uint[] { branch == 0 ? 1u : 0u, tangent ? 1u : 0u }).ToArray();
        uint[] result = new uint[3];
        new CoverageSpirvExecutor(CoverageGpuArithmeticProbe.Program("direction").Compute.Spirv.ToArray(), new[] { input, result }).Run(1);
        Assert.Equal(new[] { expected.X, expected.Y, expected.Z }.Select(BitConverter.SingleToUInt32Bits), result);
    }
}
