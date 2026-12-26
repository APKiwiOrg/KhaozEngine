using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Terrain;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CoverBatchOracle;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.CoverChannelOracle;
using Channel = KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterChannelOracle.Channel;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays the foliage batches with the live distribution over the frozen sample, and holds its matrices against the frozen ones.</summary>
internal static class TileCoverChannelRows
{
    private static readonly string[] InstanceNames =
    [
        "layer", "model", "position.x", "position.y", "position.z", "normal.x", "normal.y", "normal.z", "scale", "yaw_radians", "thinning_rank", "drawn",
    ];

    private static readonly string[] LayerNames = ["model_offset", "model_count", "instance_offset", "instance_count"];
    private static readonly string[] LatticeNames = ["state", "first_x", "last_x", "first_z", "last_z"];
    private static readonly string[] MatrixNames = [.. Enumerable.Range(0, MatrixSide * MatrixSide).Select(i => $"m{i / MatrixSide + 1}{i % MatrixSide + 1}")];

    internal static TileRowFrame Replay(TileCommand command)
    {
        if (TileChannelTables.Folder is { } folder) Write(folder, command, Read(command));
        var answers = command.Word(0) switch
        {
            BuildCover => Batches(command),
            LayLattice => ReadSpans(command).Select(Scanned),
            _ => ReadTurned(command).Select(row => CoverChannelOracle.Matrix(row, Elements(Transform(row.Plant)))),
        };
        return TileOracleTests.AssertRows(command, [.. answers.SelectMany(WaterChannelOracle.Frame)]);
    }

    private static IEnumerable<Channel> Batches(TileCommand command)
    {
        var live = new TileWorldDocument();
        foreach (var field in ReadFields(command, out var requests))
        {
            var catalogs = TileCoverRows.Apply(live, field.Scene);
            foreach (var request in requests)
                yield return Tables(field.Sowings, [.. field.Scene.Layers.Zip(field.Sowings, (layer, sowing) =>
                    Planted(live, catalogs, Authored(layer, sowing), new(request.Region.Rx, request.Region.Rz), request.Smooth))], request.Quality);
        }
    }

    private static TileFoliageLayer Authored(CoverSampleOracle.Layer layer, Sowing sowing)
    {
        var planting = sowing.Planting;
        return new("cover", layer.Plane, layer.OriginX, layer.OriginZ, layer.CellSize, layer.Width, layer.Height, layer.Density, planting.Seed,
            planting.Spacing, planting.ScaleMin, planting.ScaleMax, planting.RootOffset,
            sowing.Keys.Zip(planting.Weights, (key, weight) => new TileFoliageArchetype(key, weight)), layer.AllowedUnderlays.Select(key => (ushort)key),
            layer.ExcludeIndoors, layer.ExcludeSolidObjects, layer.DoorClearance, layer.EdgeFade);
    }

    private static Plant[] Planted(TileWorldDocument live, TileWorldCatalogs catalogs, TileFoliageLayer layer, RegionCoord region, bool smooth)
    {
        var ground = TileCoverRows.Around(live, catalogs, region.OriginX - Margin, region.OriginZ - Margin, RegionSide + 2 * Margin, layer.Plane);
        var surface = new CoverSampleOracle.Surface(ground, TileCoverRows.Values(layer), TileCoverRows.Objects(live, catalogs), smooth);
        string[] keys = [.. layer.Archetypes.Select(model => model.Id)];
        var settings = new GroundCoverSettings
        {
            Seed = layer.Seed, Spacing = layer.Spacing, ScaleMin = layer.ScaleMin, ScaleMax = layer.ScaleMax, RootOffset = layer.RootOffset,
            Models = [.. layer.Archetypes.Select(model => new GroundCoverModel(model.Id, model.Weight))],
        };
        var plants = new List<Plant>();
        GroundCoverDistribution.GenerateTraced(Area(region, live.TileSize), settings, candidate =>
        {
            var sample = CoverSampleOracle.SampleDetailed(surface, candidate.WorldX, candidate.WorldZ);
            return new(new GroundCoverSample(sample.Height, sample.Normal, sample.Density));
        }, decision =>
        {
            if (decision.Instance is not { } instance || decision.Sample is not { } sample) return;
            var plant = new Plant(instance.Position, Vector3.Normalize(sample.Normal), decision.Scale, decision.YawRadians, instance.ThinningRank,
                Array.IndexOf(keys, instance.ModelId));
            Assert.Equal(Bits(instance.Transform), Bits(Transform(plant)));
            plants.Add(plant);
        });
        return [.. plants];
    }

    private static RectArea Area(RegionCoord region, float tileSize) => new(TileWorldSpace.WorldX(region.OriginX, tileSize),
        TileWorldSpace.WorldZ(region.OriginZ + TileRegion.Size, tileSize), TileWorldSpace.WorldX(region.OriginX + TileRegion.Size, tileSize),
        TileWorldSpace.WorldZ(region.OriginZ, tileSize));

    /// <summary>The first and the last address that the distribution reports, over a surface without a sample.</summary>
    private static Channel Scanned(Span span)
    {
        var settings = new GroundCoverSettings { Spacing = span.Spacing, Models = [new("grass", 1f)] };
        Lattice? scanned = null;
        try
        {
            GroundCoverDistribution.GenerateTraced(Area(new(span.Region.Rx, span.Region.Rz), span.TileSize), settings, _ => default, decision =>
            {
                int x = decision.Candidate.X, z = decision.Candidate.Z;
                var known = scanned ?? new(x, x, z, z);
                scanned = new(Math.Min(known.FirstX, x), Math.Max(known.LastX, x), Math.Min(known.FirstZ, z), Math.Max(known.LastZ, z));
            });
        }
        catch (ArgumentException)
        {
            return Unlaid();
        }
        return Laid(scanned ?? new(0, -1, 0, -1));
    }

    private static float[] Elements(Matrix4x4 matrix) => [.. Enumerable.Range(0, MatrixSide * MatrixSide).Select(i => matrix[i / MatrixSide, i % MatrixSide])];

    private static uint[] Bits(Matrix4x4 matrix) => [.. Elements(matrix).Select(BitConverter.SingleToUInt32Bits)];

    private static void Write(string folder, TileCommand command, Channel[] answers)
    {
        switch (command.Word(0))
        {
            case BuildCover:
                Table("instances", InstanceNames, answer => answer.Tables[0]);
                Table("layers", LayerNames, answer => answer.Tables[1]);
                Table("models", ["key"], answer => answer.Tables[2]);
                break;
            case LayLattice:
                Table("lattices", LatticeNames, answer => [answer.Origin]);
                break;
            default:
                Table("matrices", MatrixNames, answer => [answer.Origin]);
                break;
        }

        void Table(string name, string[] columns, Func<Channel, TileRow[][]> rows) => TileChannelTables.Write(folder, command.Step, name,
            ["answer", .. columns], answers.SelectMany((channel, answer) => rows(channel).Select(row => ((int[])[answer], row))));
    }
}
