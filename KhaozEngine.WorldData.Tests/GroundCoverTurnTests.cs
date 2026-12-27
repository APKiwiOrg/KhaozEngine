using System;
using System.Linq;
using System.Numerics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using KhaozEngine.Native;
using KhaozEngine.Terrain;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class GroundCoverTurnTests
{
    static readonly Vector3 Slope = Vector3.Normalize(new Vector3(-1f, 2f, 0.5f));

    static readonly GroundCoverCandidateEvaluator Evaluator = GroundCoverDistribution.Prepare(new GroundCoverSettings
    {
        Seed = 17,
        Spacing = 0.5f,
        ScaleMin = 0.8f,
        ScaleMax = 1.4f,
        RootOffset = -0.01f,
        Models = [new GroundCoverModel("reed", 1f)],
    });

    static GroundCoverDecision Plant(int x, int z) =>
        Evaluator.Evaluate(x, z, _ => new GroundCoverSurfaceInput(new GroundCoverSample(2f, Slope, 1f)));

    [Fact]
    public void A_plant_matrix_is_the_operator_product_of_the_portable_turn_where_the_processor_fuses()
    {
        if (!Fma.IsSupported && !AdvSimd.IsSupported) return;
        Vector3 normal = Vector3.Normalize(Slope);
        Vector3 right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, normal));
        Vector3 forward = Vector3.Normalize(Vector3.Cross(right, normal));
        var alignment = new Matrix4x4(right.X, right.Y, right.Z, 0f, normal.X, normal.Y, normal.Z, 0f,
            forward.X, forward.Y, forward.Z, 0f, 0f, 0f, 0f, 1f);
        int same = 0;
        for (int x = -48; x < 48; x++)
            for (int z = -48; z < 48; z++)
            {
                GroundCoverDecision decision = Plant(x, z);
                float sin = PortableMath.Sin(decision.YawRadians), cos = PortableMath.Cos(decision.YawRadians);
                var turn = new Matrix4x4(cos, 0f, -sin, 0f, 0f, 1f, 0f, 0f, sin, 0f, cos, 0f, 0f, 0f, 0f, 1f);
                Matrix4x4 platform = Matrix4x4.CreateRotationY(decision.YawRadians);
                if (platform.M11 == cos && platform.M31 == sin)
                {
                    Assert.Equal(Bits(platform), Bits(turn));
                    same++;
                }
                GroundCoverInstance plant = decision.Instance!.Value;
                Matrix4x4 expected = Matrix4x4.CreateScale(decision.Scale) * turn * alignment *
                    Matrix4x4.CreateTranslation(plant.Position);
                Assert.Equal(Bits(expected), Bits(plant.Transform));
            }
        Assert.True(same > 1000);
    }

    [Theory]
    [InlineData(-48, -48, new uint[] { 0x3E7D18C5, 0x3E9903CA, 0xBF337B32, 0, 0xBEB30919, 0x3F330919, 0x3E330919, 0,
        0x3F2D5BFE, 0x3E810C88, 0x3EB13DDB, 0, 0xC1C108F5, 0x3FFEE1FA, 0xC1C1FDDE, 0x3F800000 })]
    [InlineData(-48, -45, new uint[] { 0xBF5BEA5C, 0xBF1BF3CC, 0x3F37FA78, 0, 0xBF0E7306, 0x3F8E7306, 0x3E8E7306, 0,
        0xBF429EFF, 0xBE013897, 0xBF8202B4, 0, 0xC1BE8A72, 0x3FFEE1FA, 0xC1B3150C, 0x3F800000 })]
    public void A_plant_matrix_has_the_recorded_bits_on_every_processor(int x, int z, uint[] recorded) =>
        Assert.Equal(recorded, Bits(Plant(x, z).Instance!.Value.Transform));

    static uint[] Bits(Matrix4x4 m) => new[]
    {
        m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44,
    }.Select(BitConverter.SingleToUInt32Bits).ToArray();
}
