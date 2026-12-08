using System;
using System.Threading;
using System.Threading.Tasks;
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
    public async Task RepairCannotReachAReadBeforeItsManagedPublication()
    {
        var (config, _) = FlatConfig(1);
        var field = new Terrain.TerrainField(config, new Terrain.TerrainSculpt(1, [new(0, 0, TileDeltas(0, 1))]));
        var malformed = new Terrain.TerrainSculpt(1, [default]);
        var repaired = new Terrain.TerrainSculpt(1, [new(0, 0, TileDeltas(0, 3))]);

        var routeChosen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nativeRepairReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sample = new ManualResetEventSlim();
        using var publishRepair = new ManualResetEventSlim();
        TimeSpan watchdog = TimeSpan.FromSeconds(15);
        Task<float> first = Task.Run(() => field.SampleHeight(0, 0, () =>
        {
            routeChosen.SetResult();
            sample.Wait();
        }));

        Task? repair = null;
        Task<float>? second = null;
        try
        {
            await routeChosen.Task.WaitAsync(watchdog);
            field.SetSculpt(malformed);
            repair = Task.Run(() => field.View.SetSculpt(repaired, afterNativePublication: () =>
            {
                nativeRepairReady.SetResult();
                publishRepair.Wait();
            }));
            await nativeRepairReady.Task.WaitAsync(watchdog);

            sample.Set();
            float firstHeight = await first.WaitAsync(watchdog);
            second = Task.Run(() => field.SampleHeight(0, 0));
            await Assert.ThrowsAsync<NullReferenceException>(() => second.WaitAsync(watchdog));
            Bits(2, firstHeight);
        }
        finally
        {
            sample.Set();
            publishRepair.Set();
            if (repair is not null)
                await repair.WaitAsync(watchdog);
            await first.WaitAsync(watchdog);
            if (second is not null)
                await Task.WhenAny(second).WaitAsync(watchdog);
        }

        Bits(4, field.SampleHeight(0, 0));
    }
}
