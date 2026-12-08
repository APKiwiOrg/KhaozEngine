using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Tests.Native;
using Xunit;
using Oracle = KhaozEngine.Tests.WorldData.TerrainOracle;
using Terrain = KhaozEngine.Terrain;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TerrainParityTests
{
    [NativeTheory]
    [InlineData(-17)]
    [InlineData(0)]
    [InlineData(1337)]
    public void PublicSamplingMatchesPortableOracle(int seed)
    {
        var (config, expectedConfig) = LayeredConfig(seed);
        var actual = new Terrain.TerrainField(config);
        var expected = new Oracle.TerrainField(expectedConfig);
        CompareGrid(actual, expected, Vector2.Zero);
        CompareGrid(actual, expected, new Vector2(1_000_000f, -2_000_000f));

        var (sculpt, expectedSculpt) = Sculpt(0.5f, (-1, -1, 1023, 1f), (0, -1, 992, 4f),
            (-1, 0, 31, 9f), (0, 0, 0, 18f), (0, 0, 31, 7f), (1, 0, 0, -2f), (-2, 0, 31, 12f), (-1, 0, 0, -3f));
        actual.SetSculpt(sculpt);
        expected.SetSculpt(expectedSculpt);
        CompareGrid(actual, expected, Vector2.Zero);
        CompareSample(actual, expected, 15.875f, 0.125f);
        CompareSample(actual, expected, -16.125f, 0.125f);
        Bits(expectedSculpt.SampleDelta(15.875f, 0.125f), sculpt.SampleDelta(15.875f, 0.125f));
        Bits(expectedSculpt.SampleDelta(-16.125f, 0.125f), sculpt.SampleDelta(-16.125f, 0.125f));
        CompareSample(actual, expected, 0, 14);

        var (changed, expectedChanged) = Sculpt(0.5f, (0, 0, 0, -4f));
        actual.SetSculpt(sculpt.With([new Terrain.TerrainSculptTile(0, 0, TileDeltas(0, -4f))], [(-1, 0)]));
        expected.SetSculpt(expectedSculpt.With([new Oracle.TerrainSculptTile(0, 0, TileDeltas(0, -4f))], [(-1, 0)]));
        CompareSample(actual, expected, -0.125f, -0.125f);
        Bits(expectedChanged.SampleDelta(0, 0), changed.SampleDelta(0, 0));

        actual.SetSculpt(new Terrain.TerrainSculpt(2, []));
        expected.SetSculpt(new Oracle.TerrainSculpt(2, []));
        CompareSample(actual, expected, -0.125f, -0.125f);
        actual.SetSculpt(null);
        expected.SetSculpt(null);
        config.Seed = expectedConfig.Seed = 19;
        config.WaterLevel = expectedConfig.WaterLevel = -12;
        config.Biomes![0].BaseHeight = expectedConfig.Biomes![0].BaseHeight = 11;
        var originalBands = config.Biomes;
        var originalOracleBands = expectedConfig.Biomes;
        config.Biomes = [];
        expectedConfig.Biomes = [];
        originalBands[1].HillAmplitude = originalOracleBands[1].HillAmplitude = 8;
        config.Features![0] = new Terrain.FlattenFeature(1, 2, 8, 12);
        expectedConfig.Features![0] = new Oracle.FlattenFeature(1, 2, 8, 12);
        CompareSample(actual, expected, 0.125f, -0.125f);

        var passes = new Terrain.RimPass[] { default };
        var oraclePasses = new Oracle.RimPass[] { default };
        config.Features[3] = new Terrain.RimFeature(Vector2.Zero, 1, 3, 8, 0.4f, passes, -23, 0.2f);
        expectedConfig.Features[3] = new Oracle.RimFeature(Vector2.Zero, 1, 3, 8, 0.4f, oraclePasses, -23, 0.2f);
        CompareSample(actual, expected, 2f, 0f);
        passes[0] = new(0, 0, 0.001f);
        oraclePasses[0] = new(0, 0, 0.001f);
        CompareSample(actual, expected, 2f, 0f);
    }

    [NativeFact]
    public void DetachedSculptReadsLiveCornersAndFieldPublishesReplacementTiles()
    {
        float[] actualDeltas = TileDeltas(0, 4f);
        float[] oracleDeltas = (float[])actualDeltas.Clone();
        var sculpt = new Terrain.TerrainSculpt(0.5f, [new(0, 0, actualDeltas)]);
        var oracleSculpt = new Oracle.TerrainSculpt(0.5f, [new(0, 0, oracleDeltas)]);
        var (config, oracleConfig) = FlatConfig(1);
        var field = new Terrain.TerrainField(config, new Terrain.TerrainSculpt(0.5f, [new(0, 0, (float[])actualDeltas.Clone())]));
        var oracle = new Oracle.TerrainField(oracleConfig, new Oracle.TerrainSculpt(0.5f, [new(0, 0, (float[])oracleDeltas.Clone())]));

        CompareSample(field, oracle, 0.125f, 0.125f);
        actualDeltas[1] = oracleDeltas[1] = 8;
        Bits(oracleSculpt.SampleDelta(0.125f, 0.125f), sculpt.SampleDelta(0.125f, 0.125f));
        field.SetSculpt(sculpt.With([new(0, 0, (float[])actualDeltas.Clone())], null));
        oracle.SetSculpt(oracleSculpt.With([new(0, 0, (float[])oracleDeltas.Clone())], null));
        CompareSample(field, oracle, 0.125f, 0.125f);
    }

    [NativeFact]
    public async Task UnchangedReadCanFinishWhileSculptPublicationIsHeld()
    {
        var (config, _) = FlatConfig(1);
        var field = new Terrain.TerrainField(config);
        var next = new Terrain.TerrainSculpt(1, [new(0, 0, TileDeltas(0, 3))]);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        TimeSpan watchdog = TimeSpan.FromSeconds(15);
        Task publication = Task.Run(() => field.View.SetSculpt(next, () =>
        {
            held.SetResult();
            release.Wait();
        }));

        Task<float>? read = null;
        try
        {
            await held.Task.WaitAsync(watchdog);
            read = Task.Run(() => field.SampleHeight(0, 0));
            Bits(1f, await read.WaitAsync(watchdog));
        }
        finally
        {
            release.Set();
            await publication.WaitAsync(watchdog);
            if (read is not null)
                await read.WaitAsync(watchdog);
        }

        Bits(4f, field.SampleHeight(0, 0));
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void UninitializedSculptTileFailsWhenSampled(bool customFeature)
    {
        var (config, oracleConfig) = FlatConfig(1);
        if (customFeature)
        {
            config.Features = [new HeightFeature(static height => height)];
            oracleConfig.Features = [new OracleHeightFeature(static height => height)];
        }

        var sculpt = new Terrain.TerrainSculpt(1, [default, new(1, 0, TileDeltas(0, 3))]);
        var oracleSculpt = new Oracle.TerrainSculpt(1, [default, new(1, 0, TileDeltas(0, 3))]);
        var field = new Terrain.TerrainField(config, sculpt);
        var oracle = new Oracle.TerrainField(oracleConfig, oracleSculpt);
        Bits(oracle.SampleHeight(32, 0), field.SampleHeight(32, 0));
        Assert.Throws<NullReferenceException>(() => oracle.SampleHeight(0, 0));
        Assert.Throws<NullReferenceException>(() => field.SampleHeight(0, 0));
        Assert.Throws<NullReferenceException>(() => new Terrain.TerrainCollision(field).GroundHeight(0, 0));
        Assert.Throws<NullReferenceException>(() =>
            Terrain.TerrainRaycast.Raycast(field, new(0, 10, 0), -Vector3.UnitY, 20, out _));

        field.SetSculpt(sculpt.With(null, [(0, 0)]));
        oracle.SetSculpt(oracleSculpt.With(null, [(0, 0)]));
        CompareSample(field, oracle, 0, 0);
        CompareSample(field, oracle, 32, 0);
    }

    [NativeFact]
    public void MixedFeaturesReadBaseHeightBeforeAddingCapturedSculpt()
    {
        const float sculptDelta = 33_554_432f;
        float[] deltas = TileDeltas(0, sculptDelta);
        deltas[1] = sculptDelta;
        var sculpt = new Terrain.TerrainSculpt(1, [new(0, 0, deltas)]);
        var expectedSculpt = new Oracle.TerrainSculpt(1, [new(0, 0, (float[])deltas.Clone())]);
        var (config, expectedConfig) = FlatConfig(1);
        var actual = new Terrain.TerrainField(config, sculpt);
        var expected = new Oracle.TerrainField(expectedConfig, expectedSculpt);
        config.Features = [new HeightFeature(height =>
        {
            actual.SetSculpt(null);
            return height == 1f ? 8f : 0f;
        }), new Terrain.FlattenFeature(0, 0, 1, 16, 1)];
        expectedConfig.Features = [new OracleHeightFeature(height =>
        {
            expected.SetSculpt(null);
            return height == 1f ? 8f : 0f;
        }), new Oracle.FlattenFeature(0, 0, 1, 16, 1)];

        float before = expected.SampleHeight(0.5f, 0);
        float after = expected.SampleHeight(0.5f, 0);
        Assert.NotEqual(before, after);
        Bits(before, actual.SampleHeight(0.5f, 0));
        Bits(after, actual.SampleHeight(0.5f, 0));
    }

    private static void CompareGrid(Terrain.TerrainField actual, Oracle.TerrainField expected, Vector2 origin)
    {
        for (int z = -32; z <= 32; z++)
        for (int x = -32; x <= 32; x++)
            CompareSample(actual, expected, origin.X + x / 4f, origin.Y + z / 4f);
    }

    private static void CompareSample(Terrain.TerrainField actual, Oracle.TerrainField expected, float x, float z)
    {
        Bits(expected.SampleHeight(x, z), actual.SampleHeight(x, z), $"height at ({x}, {z})");
        Bits(expected.SampleNormal(x, z), actual.SampleNormal(x, z), $"normal at ({x}, {z})");
        Assert.Equal((byte)expected.SampleBiome(x, z), (byte)actual.SampleBiome(x, z));
        var oracle = expected.SampleBiomeWeights(x, z);
        var weights = actual.SampleBiomeWeights(x, z);
        Assert.Equal((byte)oracle.Dominant, (byte)weights.Dominant);
        foreach (Terrain.BiomeId biome in Enum.GetValues<Terrain.BiomeId>())
            Bits(oracle[(Oracle.BiomeId)biome], weights[biome]);
        Bits(expected.WaterLevel, actual.WaterLevel);
    }

    private static void Bits(float expected, float actual, string? context = null)
    {
        int e = BitConverter.SingleToInt32Bits(expected);
        int a = BitConverter.SingleToInt32Bits(actual);
        Assert.True(e == a, $"{context}: expected {expected} ({e:X8}), got {actual} ({a:X8})");
    }

    private static void Bits(Vector3 expected, Vector3 actual, string? context = null)
    {
        Bits(expected.X, actual.X, $"{context}.X");
        Bits(expected.Y, actual.Y, $"{context}.Y");
        Bits(expected.Z, actual.Z, $"{context}.Z");
    }

    private sealed class HeightFeature(Func<float, float> apply) : Terrain.ITerrainFeature
    {
        public float Apply(float x, float z, float height) => apply(height);
    }

    private sealed class OracleHeightFeature(Func<float, float> apply) : Oracle.ITerrainFeature
    {
        public float Apply(float x, float z, float height) => apply(height);
    }
}
