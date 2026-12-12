using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;
using Terrain = KhaozEngine.Terrain;
using TerrainRendererLeaseRefusal = KhaozEngine.Terrain.TerrainRendererLeaseRefusal;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_terrain_field_channels;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TerrainParityTests
{
    [NativeFact]
    public void RendererLeaseCapturesLiveBuiltInConfiguration()
    {
        var (config, _) = FlatConfig(1);
        var field = new Terrain.TerrainField(config);
        config.Features = [new Terrain.FlattenFeature(0, 0, 8, 7)];

        AssertRendererHeight(field, 7);
    }

    [NativeFact]
    public void RendererLeaseRefusesMixedFeatures()
    {
        var (config, _) = FlatConfig(1);
        var field = new Terrain.TerrainField(config);
        config.Features = [new Terrain.FlattenFeature(0, 0, 8, 7), new HeightFeature(height => height + 10)];

        bool accepted = field.View.TryAcquireRendererLease(out var lease, out var refusal);
        using (lease)
        {
            Assert.False(accepted);
            Assert.Equal(TerrainRendererLeaseRefusal.CustomFeatures, refusal);
        }
        Bits(17f, field.SampleHeight(0, 0));
    }

    [NativeFact]
    public void RendererLeaseRefusesMalformedSculptUntilRepaired()
    {
        var (config, _) = FlatConfig(1);
        var valid = new Terrain.TerrainSculpt(1, [new(0, 0, TileDeltas(0, 3))]);
        var field = new Terrain.TerrainField(config, valid);

        field.SetSculpt(new Terrain.TerrainSculpt(1, [default]));
        bool accepted = field.View.TryAcquireRendererLease(out var lease, out var refusal);
        using (lease)
        {
            Assert.False(accepted);
            Assert.Equal(TerrainRendererLeaseRefusal.MalformedSculpt, refusal);
        }

        field.SetSculpt(new Terrain.TerrainSculpt(1, [new(0, 0, TileDeltas(0, 8))]));
        AssertRendererHeight(field, 9);
    }

    private static unsafe void AssertRendererHeight(Terrain.TerrainField field, float expected)
    {
        bool accepted = field.View.TryAcquireRendererLease(out var lease, out var refusal);
        using (lease)
        {
            Assert.True(accepted);
            Assert.Equal(TerrainRendererLeaseRefusal.None, refusal);
            khaoz_terrain_field_sample sample;
            Assert.Equal((int)KHAOZ_OK, khaoz_terrain_sample_field_lease(lease.Token, 0, 0, (uint)KHAOZ_TERRAIN_HEIGHT, &sample));
            Bits(expected, sample.height);
        }
    }
}
