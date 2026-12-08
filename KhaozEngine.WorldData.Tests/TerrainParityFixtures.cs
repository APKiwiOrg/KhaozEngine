using System;
using System.Linq;
using System.Numerics;
using Oracle = KhaozEngine.Tests.WorldData.TerrainOracle;
using Terrain = KhaozEngine.Terrain;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TerrainParityTests
{
    private static (Terrain.TerrainConfig, Oracle.TerrainConfig) FlatConfig(float height) =>
        (new() { GentleAmplitude = 0, Biomes = [new() { Start = float.NegativeInfinity, End = float.PositiveInfinity, BaseHeight = height }] },
         new() { GentleAmplitude = 0, Biomes = [new() { Start = float.NegativeInfinity, End = float.PositiveInfinity, BaseHeight = height }] });

    private static (Terrain.TerrainConfig, Oracle.TerrainConfig) LayeredConfig(int seed) =>
        (new()
        {
            Seed = seed, BiomeBlend = 1, GentleFrequency = 0.15f, GentleAmplitude = 1.75f,
            DetailFrequency = 0.28f, DetailOctaves = 3, WaterLevel = -2.75f,
            Biomes =
            [
                new() { Start = float.NegativeInfinity, End = 8, BaseHeight = 7, HillAmplitude = 1.25f, Biome = Terrain.BiomeId.Forest },
                new() { Start = -6, End = 8, BaseHeight = 11, HillAmplitude = 2.5f },
                new() { Start = 20, End = float.PositiveInfinity, BaseHeight = 23, HillAmplitude = 3, Biome = Terrain.BiomeId.Snow },
            ],
            Features =
            [
                new Terrain.LakeFeature(0.25f, -0.5f, 6, 4),
                new Terrain.RidgeFeature(Vector2.Zero, new(3, 4), 8, 2.2f, 1, 3.6f),
                new Terrain.FlattenFeature(0, 0, 8, 3.5f, 0.55f),
                new Terrain.RimFeature(new(-1, -1), 4, 9, 5, 0.4f, [new(0.45f, 0.3f, 2.5f)], -23, 0.2f),
            ],
        }, new()
        {
            Seed = seed, BiomeBlend = 1, GentleFrequency = 0.15f, GentleAmplitude = 1.75f,
            DetailFrequency = 0.28f, DetailOctaves = 3, WaterLevel = -2.75f,
            Biomes =
            [
                new() { Start = float.NegativeInfinity, End = 8, BaseHeight = 7, HillAmplitude = 1.25f, Biome = Oracle.BiomeId.Forest },
                new() { Start = -6, End = 8, BaseHeight = 11, HillAmplitude = 2.5f },
                new() { Start = 20, End = float.PositiveInfinity, BaseHeight = 23, HillAmplitude = 3, Biome = Oracle.BiomeId.Snow },
            ],
            Features =
            [
                new Oracle.LakeFeature(0.25f, -0.5f, 6, 4),
                new Oracle.RidgeFeature(Vector2.Zero, new(3, 4), 8, 2.2f, 1, 3.6f),
                new Oracle.FlattenFeature(0, 0, 8, 3.5f, 0.55f),
                new Oracle.RimFeature(new(-1, -1), 4, 9, 5, 0.4f, [new(0.45f, 0.3f, 2.5f)], -23, 0.2f),
            ],
        });

    private static (Terrain.TerrainSculpt, Oracle.TerrainSculpt) Sculpt(float size, params (int X, int Z, int Cell, float Delta)[] tiles)
    {
        var rows = tiles.GroupBy(tile => (tile.X, tile.Z)).Select(group =>
        {
            var deltas = new float[Terrain.TerrainSculpt.TileSize * Terrain.TerrainSculpt.TileSize];
            foreach (var tile in group)
                deltas[tile.Cell] = tile.Delta;
            return (group.Key.X, group.Key.Z, Deltas: deltas);
        }).ToArray();
        return (new(size, rows.Select(t => new Terrain.TerrainSculptTile(t.X, t.Z, t.Deltas))),
            new(size, rows.Select(t => new Oracle.TerrainSculptTile(t.X, t.Z, (float[])t.Deltas.Clone()))));
    }

    private static float[] TileDeltas(int index, float delta)
    {
        var values = new float[Terrain.TerrainSculpt.TileSize * Terrain.TerrainSculpt.TileSize];
        values[index] = delta;
        return values;
    }
}
