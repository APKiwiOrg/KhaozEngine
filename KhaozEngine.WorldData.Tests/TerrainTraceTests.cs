using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Trace;
using Xunit;
using Oracle = KhaozEngine.Tests.WorldData.TerrainOracle;
using Terrain = KhaozEngine.Terrain;

namespace KhaozEngine.Tests.WorldData;

public sealed class TerrainTraceTests
{
    [NativeFact]
    public void TerrainTraceMatchesGolden()
    {
        string fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "terrain");
        var input = new TerrainTraceInput(File.ReadAllBytes(Path.Combine(fixtures, "terrain.trace")));
        var expected = new TerrainTraceRows();
        RunOracle(input, expected);
        string golden = Path.Combine(fixtures, "terrain.expected");
        Assert.True(File.Exists(golden), $"Missing terrain golden.{Environment.NewLine}{string.Join(Environment.NewLine, expected.FileRows())}");
        string[] rows = File.ReadAllLines(golden);
        CheckRows(rows, expected.FileRows(), "portable oracle");

        var actual = new TerrainTraceRows();
        RunPublic(input, actual);
        CheckRows(rows, actual.FileRows(), "public Terrain");
    }

    private static void CheckRows(string[] expected, string[] actual, string source)
    {
        for (int i = 1; i < Math.Min(expected.Length, actual.Length); i++)
            Assert.True(expected[i] == actual[i], $"{source}, row {i}: expected {expected[i]}, got {actual[i]}.");
        Assert.Equal(expected.Length, actual.Length);
        Assert.Equal(expected[0], actual[0]);
    }

    private static void RunPublic(TerrainTraceInput input, TerrainTraceRows trace)
    {
        var field = new Terrain.TerrainField(new Terrain.TerrainConfig
        {
            Seed = input.Seed, WaterLevel = -3, BiomeBlend = 1,
            Biomes =
            [
                new() { Start = float.NegativeInfinity, End = 0.5f, Biome = Terrain.BiomeId.Forest, BaseHeight = 3, HillAmplitude = 2 },
                new() { Start = -0.5f, End = float.PositiveInfinity, BaseHeight = 7, HillAmplitude = 1 },
            ],
            Features = [new Terrain.RidgeFeature(Vector2.Zero, new(3, 4), 3, 2, 0, 0)],
        });
        var sculpt = new Terrain.TerrainSculpt(0.5f,
            [new(-1, -1, TerrainTraceInput.Tile(1023, input.West)), new(0, 0, TerrainTraceInput.Tile(0, input.East))]);
        field.SetSculpt(sculpt);

        trace.Step("noise");
        trace.Add("value", Terrain.TerrainNoise.ValueNoise(input.X, input.Z, input.Seed));
        trace.Add("fbm", Terrain.TerrainNoise.Fbm(input.X, input.Z, input.Seed));
        trace.Add("nan", Terrain.TerrainNoise.SmoothStep(-float.MaxValue, float.MaxValue, float.MaxValue));

        SampleField("field");
        trace.Step("collision");
        var collision = new Terrain.TerrainCollision(field);
        trace.Add("height", collision.GroundHeight(input.X, input.Z));
        trace.Add("normal", collision.GroundNormal(input.X, input.Z));
        trace.Add("walkable", collision.IsWalkable(input.X, input.Z, input.Slope) ? 1 : 0);

        trace.Step("raycast");
        bool hit = Terrain.TerrainRaycast.Raycast(field, input.RayOrigin, input.RayDirection, input.RayDistance, out Vector3 position);
        trace.Add("hit", hit ? 1 : 0);
        trace.Add("position", position);

        trace.Step("scatter");
        var kinds = new Terrain.PropKind[] { new("fern", 3), new("grass", 1) };
        var placements = Terrain.PropScatter.Generate(field, new Terrain.ScatterConfig
        {
            Seed = input.Seed, CellSize = 2, Jitter = 0.25f, ClearingRadius = 0, MaxHeight = null,
            Biomes = [new() { Biome = Terrain.BiomeId.Forest, Density = 1, Kinds = kinds }, new() { Density = 1, Kinds = kinds }],
        }, new(-2, -1, 2, 1));
        trace.Add("count", placements.Count);
        foreach (var item in placements)
            trace.Placement(TerrainTraceInput.Model(item.Id), new(item.X, item.Y, item.Z), item.Scale, item.Yaw, item.Variant);

        trace.Step("cover");
        var cover = Terrain.GroundCoverDistribution.Prepare(new Terrain.GroundCoverSettings
        {
            Seed = input.Seed, Spacing = input.CoverSpacing, ScaleMin = 0.5f, ScaleMax = 2, RootOffset = 0.25f,
            Models = [new("fern", 3), new("grass", 1)],
        });
        var decision = cover.Evaluate(-2, 1, _ => new(new(2, TerrainTraceInput.CoverNormal, input.Density)));
        var candidate = decision.Candidate;
        trace.Candidate(candidate.WorldX, candidate.WorldZ, candidate.JitterX, candidate.JitterZ,
            candidate.DensityPick, candidate.ModelPick, candidate.ScalePick, candidate.YawPick, candidate.Rank);
        trace.Add("decision", (int)decision.Kind);
        if (decision.Instance is { } instance)
            trace.Placement(TerrainTraceInput.Model(instance.ModelId), instance.Position, decision.Scale, decision.YawRadians, 0);
        trace.Add("rank", decision.Instance?.ThinningRank ?? 0);

        field.SetSculpt(sculpt.With([new(0, 0, TerrainTraceInput.Tile(0, input.EditedEast))], [(-1, -1)]));
        SampleField("edited-seam");

        void SampleField(string step)
        {
            trace.Step(step);
            trace.Add("height", field.SampleHeight(input.X, input.Z));
            trace.Add("water", field.WaterLevel);
            trace.Add("normal", field.SampleNormal(input.X, input.Z));
            trace.Add("biome", (int)field.SampleBiome(input.X, input.Z));
            var weights = field.SampleBiomeWeights(input.X, input.Z);
            for (int i = 0; i < 6; i++)
                trace.Add($"share{i}", weights[(Terrain.BiomeId)i]);
        }
    }

    private static void RunOracle(TerrainTraceInput input, TerrainTraceRows trace)
    {
        var field = new Oracle.TerrainField(new Oracle.TerrainConfig
        {
            Seed = input.Seed, WaterLevel = -3, BiomeBlend = 1,
            Biomes =
            [
                new() { Start = float.NegativeInfinity, End = 0.5f, Biome = Oracle.BiomeId.Forest, BaseHeight = 3, HillAmplitude = 2 },
                new() { Start = -0.5f, End = float.PositiveInfinity, BaseHeight = 7, HillAmplitude = 1 },
            ],
            Features = [new Oracle.RidgeFeature(Vector2.Zero, new(3, 4), 3, 2, 0, 0)],
        });
        var sculpt = new Oracle.TerrainSculpt(0.5f,
            [new(-1, -1, TerrainTraceInput.Tile(1023, input.West)), new(0, 0, TerrainTraceInput.Tile(0, input.East))]);
        field.SetSculpt(sculpt);

        trace.Step("noise");
        trace.Add("value", Oracle.TerrainNoise.ValueNoise(input.X, input.Z, input.Seed));
        trace.Add("fbm", Oracle.TerrainNoise.Fbm(input.X, input.Z, input.Seed));
        trace.Add("nan", Oracle.TerrainNoise.SmoothStep(-float.MaxValue, float.MaxValue, float.MaxValue));

        SampleField("field");
        trace.Step("collision");
        var collision = new Oracle.TerrainCollision(field);
        trace.Add("height", collision.GroundHeight(input.X, input.Z));
        trace.Add("normal", collision.GroundNormal(input.X, input.Z));
        trace.Add("walkable", collision.IsWalkable(input.X, input.Z, input.Slope) ? 1 : 0);

        trace.Step("raycast");
        bool hit = Oracle.TerrainRaycast.Raycast(field, input.RayOrigin, input.RayDirection, input.RayDistance, out Vector3 position);
        trace.Add("hit", hit ? 1 : 0);
        trace.Add("position", position);

        trace.Step("scatter");
        var kinds = new Oracle.PropKind[] { new("fern", 3), new("grass", 1) };
        var placements = Oracle.PropScatter.Generate(field, new Oracle.ScatterConfig
        {
            Seed = input.Seed, CellSize = 2, Jitter = 0.25f, ClearingRadius = 0, MaxHeight = null,
            Biomes = [new() { Biome = Oracle.BiomeId.Forest, Density = 1, Kinds = kinds }, new() { Density = 1, Kinds = kinds }],
        }, new(-2, -1, 2, 1));
        trace.Add("count", placements.Count);
        foreach (var item in placements)
            trace.Placement(TerrainTraceInput.Model(item.Id), new(item.X, item.Y, item.Z), item.Scale, item.Yaw, item.Variant);

        trace.Step("cover");
        var cover = Oracle.GroundCoverDistribution.Prepare(new Oracle.GroundCoverSettings
        {
            Seed = input.Seed, Spacing = input.CoverSpacing, ScaleMin = 0.5f, ScaleMax = 2, RootOffset = 0.25f,
            Models = [new("fern", 3), new("grass", 1)],
        });
        var decision = cover.Evaluate(-2, 1, _ => new(new(2, TerrainTraceInput.CoverNormal, input.Density)));
        var candidate = decision.Candidate;
        trace.Candidate(candidate.WorldX, candidate.WorldZ, candidate.JitterX, candidate.JitterZ,
            candidate.DensityPick, candidate.ModelPick, candidate.ScalePick, candidate.YawPick, candidate.Rank);
        trace.Add("decision", (int)decision.Kind);
        if (decision.Instance is { } instance)
            trace.Placement(TerrainTraceInput.Model(instance.ModelId), instance.Position, decision.Scale, decision.YawRadians, 0);
        trace.Add("rank", decision.Instance?.ThinningRank ?? 0);

        field.SetSculpt(sculpt.With([new(0, 0, TerrainTraceInput.Tile(0, input.EditedEast))], [(-1, -1)]));
        SampleField("edited-seam");

        void SampleField(string step)
        {
            trace.Step(step);
            trace.Add("height", field.SampleHeight(input.X, input.Z));
            trace.Add("water", field.WaterLevel);
            trace.Add("normal", field.SampleNormal(input.X, input.Z));
            trace.Add("biome", (int)field.SampleBiome(input.X, input.Z));
            var weights = field.SampleBiomeWeights(input.X, input.Z);
            for (int i = 0; i < 6; i++)
                trace.Add($"share{i}", weights[(Oracle.BiomeId)i]);
        }
    }
}

internal sealed class TerrainTraceInput
{
    private readonly byte[] _bytes;

    internal TerrainTraceInput(byte[] bytes)
    {
        if (bytes.Length != 48 || !bytes.AsSpan(0, 4).SequenceEqual("KET1"u8))
            throw new InvalidDataException("Invalid terrain trace fixture header or size.");
        _bytes = bytes;
    }

    internal int Seed => Word(0);
    internal float X => Float(1);
    internal float Z => Float(2);
    internal float West => Float(3);
    internal float East => Float(4);
    internal float EditedEast => Float(5);
    internal float Slope => Float(6);
    internal Vector3 RayOrigin => new(X, Float(7), Z);
    internal Vector3 RayDirection => new(0.125f, -1, 0.0625f);
    internal float RayDistance => Float(8);
    internal float CoverSpacing => Float(9);
    internal float Density => Float(10);
    internal static Vector3 CoverNormal => new(0.125f, 2, -0.25f);

    private int Word(int index) => BinaryPrimitives.ReadInt32LittleEndian(_bytes.AsSpan(4 + index * 4, 4));

    private float Float(int index) => BitConverter.Int32BitsToSingle(Word(index));

    internal static int Model(string id) => id switch
    {
        "fern" => 0,
        "grass" => 1,
        _ => throw new InvalidDataException($"Unknown trace model {id}."),
    };

    internal static float[] Tile(int index, float delta)
    {
        var values = new float[1024];
        values[index] = delta;
        return values;
    }
}

internal sealed class TerrainTraceRows
{
    private readonly WorldTraceWriter _trace = new();
    private readonly List<string> _rows = [];
    private string _step = "";

    internal void Step(string name)
    {
        _step = name;
        _trace.Step(name);
    }

    internal void Add(string field, float value) =>
        Add(field, float.IsNaN(value) ? 0x7FC0_0000 : BitConverter.SingleToInt32Bits(value));

    internal void Add(string field, int value)
    {
        _rows.Add($"{_step} {field} {value:x8}");
        _trace.Add(value);
    }

    internal void Add(string field, Vector3 value)
    {
        Add($"{field}.x", value.X);
        Add($"{field}.y", value.Y);
        Add($"{field}.z", value.Z);
    }

    internal void Placement(int id, Vector3 position, float scale, float yaw, int variant)
    {
        Add("model", id);
        Add("position", position);
        Add("scale", scale);
        Add("yaw", yaw);
        Add("variant", variant);
    }

    internal void Candidate(float worldX, float worldZ, float jitterX, float jitterZ, float density, float model,
        float scale, float yaw, float rank)
    {
        Add("world.x", worldX);
        Add("world.z", worldZ);
        Add("jitter.x", jitterX);
        Add("jitter.z", jitterZ);
        Add("channel.density", density);
        Add("channel.model", model);
        Add("channel.scale", scale);
        Add("channel.yaw", yaw);
        Add("channel.rank", rank);
    }

    internal string[] FileRows() => [$"sha256 {WorldTraceDigest.Compute(_trace).Sha256.ToLowerInvariant()}", .. _rows];
}
