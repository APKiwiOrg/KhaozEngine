using System;
using System.Threading;
using KhaozEngine.Tests.Native;
using Xunit;
using Terrain = KhaozEngine.Terrain;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TerrainParityTests
{
    [NativeFact]
    public void ConfigSwapKeepsTheVersionChosenForTheRead()
    {
        var (config, _) = FlatConfig(1);
        config.Features = [new Terrain.FlattenFeature(0, 0, 1, 2)];
        var field = new Terrain.TerrainField(config);

        float first = field.SampleHeight(0, 0, () =>
        {
            config.Features = [new HeightFeature(static _ => 3)];
            Assert.Equal(Terrain.BiomeId.Meadow, field.SampleBiome(0, 0));
        });

        Bits(2, first);
        Bits(3, field.SampleHeight(0, 0));
    }

    [NativeFact]
    public void ManagedCompositionKeepsTheBaseVersionChosenForTheRead()
    {
        var (config, _) = FlatConfig(1);
        config.Features = [new HeightFeature(static height => height + 1)];
        var field = new Terrain.TerrainField(config);

        float first = field.SampleHeight(0, 0, () =>
        {
            config.Biomes![0].BaseHeight = 4;
            config.Features = [new HeightFeature(static height => height + 5)];
            Assert.Equal(Terrain.BiomeId.Meadow, field.SampleBiome(0, 0));
        });

        Bits(2, first);
        Bits(9, field.SampleHeight(0, 0));
    }

    [NativeFact]
    public void RepairCannotReachAReadBeforeItsManagedPublication()
    {
        var (config, _) = FlatConfig(1);
        var field = new Terrain.TerrainField(config, new Terrain.TerrainSculpt(1, [new(0, 0, TileDeltas(0, 1))]));
        var malformed = new Terrain.TerrainSculpt(1, [default]);
        var repaired = new Terrain.TerrainSculpt(1, [new(0, 0, TileDeltas(0, 3))]);

        using var routeChosen = new ManualResetEventSlim();
        using var nativeRepairReady = new ManualResetEventSlim();
        using var sample = new ManualResetEventSlim();
        using var publishRepair = new ManualResetEventSlim();
        float firstHeight = 0;
        var first = TestOwnedThread.Start(() => firstHeight = field.SampleHeight(0, 0, () =>
        {
            routeChosen.Set();
            sample.Wait();
        }));

        TestOwnedThread? repair = null, second = null;
        try
        {
            TestOwnedThread.Await(routeChosen);
            field.SetSculpt(malformed);
            repair = TestOwnedThread.Start(() => field.View.SetSculpt(repaired, afterNativePublication: () =>
            {
                nativeRepairReady.Set();
                publishRepair.Wait();
            }));
            TestOwnedThread.Await(nativeRepairReady);

            sample.Set();
            first.Join();
            second = TestOwnedThread.Start(() => field.SampleHeight(0, 0));
            Assert.Throws<NullReferenceException>(second.Join);
            Bits(2, firstHeight);
        }
        finally
        {
            sample.Set();
            publishRepair.Set();
            repair?.Join();
            first.Join();
        }

        Bits(4, field.SampleHeight(0, 0));
    }
}
