using System;
using System.Collections;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;
using Oracle = KhaozEngine.Tests.WorldData.TerrainOracle;
using Terrain = KhaozEngine.Terrain;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TerrainParityTests
{
    [NativeFact]
    public void PublicQueriesMatchPortableOracle()
    {
        var (config, oracleConfig) = LayeredConfig(-17);
        var actual = new Terrain.TerrainField(config);
        var expected = new Oracle.TerrainField(oracleConfig);
        var ground = new Terrain.TerrainCollision(actual);
        var oracleGround = new Oracle.TerrainCollision(expected);

        foreach (Vector2 point in new Vector2[] { new(-0.125f, -0.125f), new(5.25f, 0.25f), new(-7, 4), new(20, 14) })
        {
            Bits(oracleGround.GroundHeight(point.X, point.Y), ground.GroundHeight(point.X, point.Y));
            Bits(oracleGround.GroundNormal(point.X, point.Y), ground.GroundNormal(point.X, point.Y));
            foreach (float cutoff in new[] { 0f, 0.35f, 1.5f, float.NaN })
                Assert.Equal(oracleGround.IsWalkable(point.X, point.Y, cutoff), ground.IsWalkable(point.X, point.Y, cutoff));

            float x = point.X;
            float z = point.Y;
            for (int i = 0; i < config.Features!.Length; i++)
                Bits(oracleConfig.Features![i].Apply(x, z, 7), config.Features[i].Apply(x, z, 7));

            Bits(Oracle.TerrainNoise.SmoothStep(-2, 3, x), Terrain.TerrainNoise.SmoothStep(-2, 3, x));
            Bits(Oracle.TerrainNoise.Hash2((int)x, (int)z, -17), Terrain.TerrainNoise.Hash2((int)x, (int)z, -17));
            Bits(Oracle.TerrainNoise.ValueNoise(x, z, -17), Terrain.TerrainNoise.ValueNoise(x, z, -17));
            Bits(Oracle.TerrainNoise.Fbm(x, z, -17, 3, 1.7f, 0.55f), Terrain.TerrainNoise.Fbm(x, z, -17, 3, 1.7f, 0.55f));
            Bits(Oracle.TerrainNoise.Turbulence(x, z, -17), Terrain.TerrainNoise.Turbulence(x, z, -17));
        }

        foreach (var (origin, direction, distance, step, refinement) in new (Vector3, Vector3, float, float, int)[]
        {
            (new(5.25f, 30, 0.25f), new(0.2f, -2, 0.1f), 30f, 0.33f, 24),
            (new(0, -50, 0), Vector3.UnitY, 2f, 0.25f, 0),
            (new(0, 50, 0), Vector3.UnitY, 2f, 0.25f, 24),
            (new(0, 50, 0), -Vector3.UnitY, 52f, 60f, 6),
        })
        {
            bool oracleHit = Oracle.TerrainRaycast.Raycast(expected, origin, direction, distance, out Vector3 expectedHit, step, refinement);
            Assert.Equal(oracleHit, Terrain.TerrainRaycast.Raycast(actual, origin, direction, distance, out Vector3 hit, step, refinement));
            Bits(expectedHit, hit);

            oracleHit = Oracle.TerrainRaycast.Raycast(Plane, origin, direction, distance, out expectedHit, step, refinement);
            Assert.Equal(oracleHit, Terrain.TerrainRaycast.Raycast(Plane, origin, direction, distance, out hit, step, refinement));
            Bits(expectedHit, hit);
        }

        static float Plane(float x, float z) => x * 0.25f - z * 0.5f;
    }

    [NativeFact]
    public unsafe void DocumentHandleKeepsAnActiveBorrowValid()
    {
        using var owner = Terrain.TerrainDocumentHandle.Create();
        ulong token;
        using (var borrow = owner.Borrow())
        {
            token = borrow.Token;
            owner.Dispose();
            khaoz_terrain_field_sample sample;
            Assert.Equal((int)KHAOZ_OK, khaoz_terrain_sample_field(token, 0, 0, 0, &sample));
        }

        khaoz_terrain_field_sample unused;
        Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, khaoz_terrain_sample_field(token, 0, 0, 0, &unused));
    }

    [NativeFact]
    public unsafe void ConfigPublishesOnlyWhenBitsChange()
    {
        var config = new Terrain.TerrainConfig { WaterLevel = 0f };
        var field = new Terrain.TerrainField(config);
        using var borrow = field.View.BorrowDocumentForTests();
        ulong token = borrow.Token;
        ulong before = Generation(token);

        Bits(0f, field.WaterLevel);
        Assert.Equal(before, Generation(token));
        config.WaterLevel = BitConverter.UInt32BitsToSingle(0x8000_0000);
        Bits(config.WaterLevel, field.WaterLevel);
        Assert.Equal(before + 1, Generation(token));

        static ulong Generation(ulong document)
        {
            khaoz_worldstore_lease_info info;
            Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_lease_current(document, &info));
            Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_release_lease(info.lease));
            return info.generation;
        }
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScatterMatchesPortableOracleInOutputOrder(bool custom)
    {
        var (config, expectedConfig) = FlatConfig(1);
        Terrain.IArea2D first = custom ? new CustomArea() : new Terrain.DiscArea2D(0, 0, 3);
        Oracle.IArea2D expectedFirst = custom ? new OracleCustomArea() : new Oracle.DiscArea2D(0, 0, 3);
        var scatter = new Terrain.ScatterConfig
        {
            CellSize = 1.25f, Jitter = 0.375f, ClearingRadius = 0.5f, MaxHeight = 2,
            Biomes = [new() { Density = 1, Kinds = [new("pine", 2), new("oak", 1), new("pine", 1)] }],
            Exclusions = [new Terrain.BoxArea2D(-3, -3, -1, -1), new Terrain.PolygonArea2D([new(1, 1), new(4, 1), new(1, 4)])],
            Overrides = [new() { Area = first, Kinds = [new("first", 1)] }, new() { Area = new Terrain.BoxArea2D(-2, -2, 2, 2), Kinds = [new("second", 1)] }],
        };
        var oracleScatter = new Oracle.ScatterConfig
        {
            CellSize = 1.25f, Jitter = 0.375f, ClearingRadius = 0.5f, MaxHeight = 2,
            Biomes = [new() { Density = 1, Kinds = [new("pine", 2), new("oak", 1), new("pine", 1)] }],
            Exclusions = [new Oracle.BoxArea2D(-3, -3, -1, -1), new Oracle.PolygonArea2D([new(1, 1), new(4, 1), new(1, 4)])],
            Overrides = [new() { Area = expectedFirst, Kinds = [new("first", 1)] }, new() { Area = new Oracle.BoxArea2D(-2, -2, 2, 2), Kinds = [new("second", 1)] }],
        };

        var field = new Terrain.TerrainField(config);
        var oracleField = new Oracle.TerrainField(expectedConfig);
        var placements = Terrain.PropScatter.Generate(field, scatter, new(-5, -5, 5, 5));
        var expected = Oracle.PropScatter.Generate(oracleField, oracleScatter, new(-5, -5, 5, 5));
        Assert.Contains(placements, placement => placement.Id == "first");
        ComparePlacements(expected, placements);

        var companions = new Terrain.CompanionConfig { Kinds = [new("fern", 2), new("flower", 1)], HostKinds = ["first"], MaxHeight = 2 };
        var oracleCompanions = new Oracle.CompanionConfig { Kinds = [new("fern", 2), new("flower", 1)], HostKinds = ["first"], MaxHeight = 2 };
        ComparePlacements(Oracle.PropScatter.GenerateCompanions(oracleField, expected, oracleCompanions),
            Terrain.PropScatter.GenerateCompanions(field, placements, companions));
    }

    [NativeTheory]
    [InlineData(1)]
    [InlineData(2)]
    public void CompanionScatterSamplesEachHostBeforeReadingTheNextIndexer(int hostCount)
    {
        var (config, oracleConfig) = FlatConfig(1);
        var field = new Terrain.TerrainField(config);
        var oracleField = new Oracle.TerrainField(oracleConfig);
        var actualHosts = new IndexedHosts<Terrain.PropPlacement>(hostCount, index =>
        {
            config.Biomes![0].BaseHeight = index + 2;
            return new("pine", index, 0, 0, 1, 0, index);
        });
        var expectedHosts = new IndexedHosts<Oracle.PropPlacement>(hostCount, index =>
        {
            oracleConfig.Biomes![0].BaseHeight = index + 2;
            return new("pine", index, 0, 0, 1, 0, index);
        });

        var actual = Terrain.PropScatter.GenerateCompanions(field, actualHosts, new()
        {
            Kinds = [new("fern", 1)], CountMin = 1, CountMax = 1, RadiusMin = 0, RadiusMax = 0,
        });
        var expected = Oracle.PropScatter.GenerateCompanions(oracleField, expectedHosts, new()
        {
            Kinds = [new("fern", 1)], CountMin = 1, CountMax = 1, RadiusMin = 0, RadiusMax = 0,
        });

        Assert.Equal(hostCount, actual.Count);
        Bits(2f, actual[0].Y);
        ComparePlacements(expected, actual);
    }

    [NativeFact]
    public void GroundCoverMatchesPortableOracleIncludingDrawMatrices()
    {
        var settings = new Terrain.GroundCoverSettings
        {
            Seed = -17, Spacing = 0.75f, ScaleMin = 0.4f, ScaleMax = 2, RootOffset = 0.27f,
            Models = [new("fern", 3), new("grass", 1)],
        };
        var oracleSettings = new Oracle.GroundCoverSettings
        {
            Seed = -17, Spacing = 0.75f, ScaleMin = 0.4f, ScaleMax = 2, RootOffset = 0.27f,
            Models = [new("fern", 3), new("grass", 1)],
        };
        Terrain.GroundCoverSample sample = new(2, new Vector3(0.1f, 2, 0.3f), 0.75f);
        Oracle.GroundCoverSample oracleSample = new(sample.Height, sample.Normal, sample.Density);

        var evaluator = Terrain.GroundCoverDistribution.Prepare(settings);
        var oracleEvaluator = Oracle.GroundCoverDistribution.Prepare(oracleSettings);
        CompareCandidate(oracleEvaluator.Candidate(-2, 1), evaluator.Candidate(-2, 1));
        foreach (float? density in new float?[] { null, 0f, float.Epsilon, 1f })
        {
            var expected = oracleEvaluator.Evaluate(-2, 1,
                _ => new(density is float d ? oracleSample with { Density = d } : null));
            var actual = evaluator.Evaluate(-2, 1,
                _ => new(density is float d ? sample with { Density = d } : null));
            CompareDecision(expected, actual);
        }

        var rows = new List<Terrain.GroundCoverDecision>();
        var expectedRows = new List<Oracle.GroundCoverDecision>();
        var traced = Terrain.GroundCoverDistribution.GenerateTraced(new(-2, -2, 2, 2), settings,
            candidate => new(candidate.X == 0 ? null : sample), rows.Add);
        var expectedTraced = Oracle.GroundCoverDistribution.GenerateTraced(new(-2, -2, 2, 2), oracleSettings,
            candidate => new(candidate.X == 0 ? null : oracleSample), expectedRows.Add);
        Assert.Contains(rows, row => row.Kind == Terrain.GroundCoverDecisionKind.OutsideArea);
        Assert.Equal(expectedRows.Count, rows.Count);
        for (int i = 0; i < rows.Count; i++)
            CompareDecision(expectedRows[i], rows[i]);
        CompareInstances(expectedTraced, traced);
        CompareInstances(Oracle.GroundCoverDistribution.Generate(new(-2, -2, 2, 2), oracleSettings, (_, _) => oracleSample),
            Terrain.GroundCoverDistribution.Generate(new(-2, -2, 2, 2), settings, (_, _) => sample));
    }

    [NativeFact]
    public void CoverDiagnosticsCountCandidateDecisionAndExplicitReads()
    {
        var evaluator = Terrain.GroundCoverDistribution.Prepare(new()
        {
            Seed = -17, Models = [new("grass", 1)],
        });
        var counts = new long[7];
        long[]? prior = Terrain.GroundCoverCandidateEvaluator.HashCounts;
        Terrain.GroundCoverCandidateEvaluator.HashCounts = counts;
        try
        {
            Assert.Equal(Terrain.GroundCoverDecisionKind.DensityRejected, evaluator.Evaluate(-2, 1,
                _ => new(new(2, Vector3.UnitY, float.Epsilon))).Kind);
            Assert.Equal(new long[] { 1, 1, 1, 0, 0, 0, 0 }, counts);
            Array.Clear(counts);
            Assert.Equal(Terrain.GroundCoverDecisionKind.Accepted, evaluator.Evaluate(-2, 1, candidate =>
            {
                _ = candidate.DensityPick;
                return new(new(2, Vector3.UnitY, 1));
            }).Kind);
            Assert.Equal(new long[] { 1, 1, 2, 1, 1, 1, 1 }, counts);
            Array.Clear(counts);
            Assert.Throws<OperationCanceledException>(() => evaluator.Evaluate(-2, 1, _ => throw new OperationCanceledException()));
            Assert.Equal(new long[] { 1, 1, 0, 0, 0, 0, 0 }, counts);
            Array.Clear(counts);
            Assert.Throws<ArgumentException>("sample", () => evaluator.Evaluate(-2, 1, _ => new(new(2, Vector3.UnitY, 2))));
            Assert.Equal(new long[] { 1, 1, 0, 0, 0, 0, 0 }, counts);
        }
        finally
        {
            Terrain.GroundCoverCandidateEvaluator.HashCounts = prior;
        }
    }

    private static void ComparePlacements(IReadOnlyList<Oracle.PropPlacement> expected, IReadOnlyList<Terrain.PropPlacement> actual)
    {
        Assert.NotEmpty(expected);
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Id, actual[i].Id);
            Assert.Equal(expected[i].Variant, actual[i].Variant);
            Bits(new Vector3(expected[i].X, expected[i].Y, expected[i].Z), new(actual[i].X, actual[i].Y, actual[i].Z));
            Bits(expected[i].Scale, actual[i].Scale);
            Bits(expected[i].Yaw, actual[i].Yaw);
        }
    }

    private static void CompareCandidate(Oracle.GroundCoverCandidate expected, Terrain.GroundCoverCandidate actual)
    {
        Assert.Equal((expected.X, expected.Z), (actual.X, actual.Z));
        Bits(expected.WorldX, actual.WorldX);
        Bits(expected.WorldZ, actual.WorldZ);
        Bits(expected.JitterX, actual.JitterX);
        Bits(expected.JitterZ, actual.JitterZ);
        Bits(expected.DensityPick, actual.DensityPick);
        Bits(expected.ModelPick, actual.ModelPick);
        Bits(expected.ScalePick, actual.ScalePick);
        Bits(expected.YawPick, actual.YawPick);
        Bits(expected.Rank, actual.Rank);
    }

    private static void CompareDecision(Oracle.GroundCoverDecision expected, Terrain.GroundCoverDecision actual)
    {
        CompareCandidate(expected.Candidate, actual.Candidate);
        Assert.Equal((int)expected.Kind, (int)actual.Kind);
        Bits(expected.Scale, actual.Scale);
        Bits(expected.YawRadians, actual.YawRadians);
        Assert.Equal(expected.Sample.HasValue, actual.Sample.HasValue);
        if (expected.Sample is { } sample && actual.Sample is { } actualSample)
        {
            Bits(sample.Normal, actualSample.Normal);
            Bits(sample.Height, actualSample.Height);
            Bits(sample.Density, actualSample.Density);
        }
        Assert.Equal(expected.Instance.HasValue, actual.Instance.HasValue);
        if (expected.Instance is { } instance && actual.Instance is { } actualInstance)
            CompareInstance(instance, actualInstance);
    }

    private static void CompareInstances(IReadOnlyList<Oracle.GroundCoverInstance> expected, IReadOnlyList<Terrain.GroundCoverInstance> actual)
    {
        Assert.NotEmpty(expected);
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
            CompareInstance(expected[i], actual[i]);
    }

    private static void CompareInstance(Oracle.GroundCoverInstance expected, Terrain.GroundCoverInstance actual)
    {
        Assert.Equal(expected.ModelId, actual.ModelId);
        Bits(expected.Position, actual.Position);
        Bits(expected.ThinningRank, actual.ThinningRank);
        for (int row = 0; row < 4; row++)
        for (int column = 0; column < 4; column++)
            Bits(expected.Transform[row, column], actual.Transform[row, column]);
    }

    private sealed class IndexedHosts<T>(int count, Func<int, T> read) : IReadOnlyList<T>
    {
        public int Count { get; } = count;

        public T this[int index] => read(index);

        public IEnumerator<T> GetEnumerator()
        {
            for (int i = 0; i < Count; i++)
                yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class CustomArea : Terrain.IArea2D
    {
        public bool Contains(float x, float z) => x + z < 0;
    }

    private sealed class OracleCustomArea : Oracle.IArea2D
    {
        public bool Contains(float x, float z) => x + z < 0;
    }
}
