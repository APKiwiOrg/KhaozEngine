using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

internal static class CorpusMap
{
    internal static void Write(BinaryWriter writer, GroundNavigation navigation, MoveTuning tuning,
        List<CorpusPrecision.MathField>? mathFields = null)
    {
        var footprint = navigation.Footprint;
        writer.Write(footprint.Radius);
        writer.Write((double)navigation.AgentHeight);
        MarkMath(writer, mathFields, sizeof(double));
        writer.Write(footprint.SurfaceReach);
        writer.Write((double)tuning.StepHeight);
        writer.Write(footprint.Areas.Required);
        writer.Write(footprint.Areas.Excluded | footprint.ExcludedAreas);
        writer.Write(tuning.Controller != MovementControllerKind.Contact);
        writer.Write(PlannerWalkingPrices.Cost(1f, diagonal: true));

        uint areas = WriteColumns(writer, footprint.Columns);
        writer.Write(navigation.Graph.Layers.Count);
        for (int i = 0; i < navigation.Graph.Layers.Count; i++)
            WriteLayer(writer, navigation.Space.Layers[i], navigation.Graph.Layers[i], mathFields);

        writer.Write(navigation.Graph.Links.Count);
        var prices = navigation.SupportsPlanningRequests ? navigation.RequestGrid
            : new GridPathPlanner(navigation.Space, navigation.Graph);
        if (navigation.Terrain is { } terrainSource)
            areas |= EvidenceAreas(terrainSource.Evidence);
        var views = new GroundNavigation?[32];
        foreach (NavLink link in navigation.Graph.Links)
        {
            bool terrain = navigation.Terrain?.Route(link) == ContactDropRoute.Terrain;
            writer.Write(link.FromLayer);
            writer.Write(link.FromX);
            writer.Write(link.FromZ);
            writer.Write(link.ToLayer);
            writer.Write(link.ToX);
            writer.Write(link.ToZ);
            writer.Write(prices.LinkCostMetersForTests(link));
            writer.Write(terrain ? TerrainAreas(navigation, link, areas, views) : 0u);
            writer.Write((byte)link.Kind);
            writer.Write(terrain);
        }
    }

    private static uint WriteColumns(BinaryWriter writer, PhysicsNavColumns columns)
    {
        var options = columns.Options;
        writer.Write(columns.Width);
        writer.Write(columns.Height);
        writer.Write(options.MinX);
        writer.Write(options.MinZ);
        writer.Write(options.MaxX);
        writer.Write(options.MaxZ);
        writer.Write(options.CellSize);
        uint areas = 0;
        for (int z = 0; z < columns.Height; z++)
            for (int x = 0; x < columns.Width; x++)
            {
                var surfaces = columns.GetColumn(x, z);
                writer.Write(surfaces.Length);
                foreach (var surface in surfaces)
                {
                    writer.Write(surface.Height);
                    writer.Write(surface.Headroom);
                    writer.Write(surface.Areas);
                    areas |= surface.Areas;
                }
            }
        return areas;
    }

    private static void WriteLayer(BinaryWriter writer, NavGrid grid, NavTraversalLayer traversal,
        List<CorpusPrecision.MathField>? mathFields)
    {
        writer.Write(grid.Width);
        writer.Write(grid.Height);
        writer.Write(grid.CellSize);
        writer.Write(grid.OriginX);
        writer.Write(grid.OriginZ);
        writer.Write(grid.YawRadians);
        writer.Write(grid.YMin);
        writer.Write(grid.YMax);
        (float sin, float cos) = grid.YawRadians == 0f ? (grid.YawRadians, 1f) : MathF.SinCos(grid.YawRadians);
        MarkMath(writer, mathFields, sizeof(float));
        writer.Write(cos);
        MarkMath(writer, mathFields, sizeof(float));
        writer.Write(sin);
        MarkMath(writer, mathFields, sizeof(double));
        writer.Write(Math.Cos(grid.YawRadians));
        MarkMath(writer, mathFields, sizeof(double));
        writer.Write(Math.Sin(grid.YawRadians));
        writer.Write(grid.HasSurfaceHeights);
        writer.Write(grid.HasRestingHeights);
        for (int z = 0; z < grid.Height; z++)
            for (int x = 0; x < grid.Width; x++)
            {
                writer.Write((ushort)grid.ClearanceAt(x, z));
                if (grid.HasSurfaceHeights) writer.Write(grid.SurfaceHeightAt(x, z) ?? float.NaN);
                if (grid.HasRestingHeights) writer.Write(grid.RestingHeightAt(x, z) ?? float.NaN);
                writer.Write(traversal.IsAccepted(x, z));
                writer.Write(traversal.ExitMask(x, z));
            }
    }

    private static void MarkMath(BinaryWriter writer, List<CorpusPrecision.MathField>? mathFields, int width)
        => mathFields?.Add(new(checked((int)writer.BaseStream.Position), width));

    private static uint EvidenceAreas(PhysicsNavDescentEvidence evidence)
    {
        uint areas = 0;
        for (int z = 0; z < evidence.Height; z++)
            for (int x = 0; x < evidence.Width; x++)
            {
                if (evidence.StoredCoverage(x, z) == DescentCoverage.Excluded) continue;
                foreach (var entry in evidence.Column(x, z)) areas |= entry.Areas;
            }
        return areas;
    }

    private static uint TerrainAreas(GroundNavigation navigation, NavLink link, uint areas, GroundNavigation?[] views)
    {
        uint denied = 0;
        for (int i = 0; i < views.Length; i++)
        {
            uint bit = 1u << i;
            if ((areas & bit) == 0) continue;
            views[i] ??= navigation.ExcludingAreas(bit);
            if (!ContactTerrainAreaExclusions.Allows(views[i]!, link)) denied |= bit;
        }
        return denied;
    }
}
