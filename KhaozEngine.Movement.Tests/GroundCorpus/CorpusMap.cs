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
        var body = GroundNativeMapBuilder.Body(navigation);
        writer.Write(body.radius);
        writer.Write(body.height);
        MarkMath(writer, mathFields, sizeof(double));
        writer.Write(body.surface_reach);
        writer.Write(body.step);
        writer.Write(body.required_areas);
        writer.Write(body.excluded_areas);
        writer.Write(body.checks_headroom != 0);
        writer.Write(PlannerWalkingPrices.Cost(1f, diagonal: true));

        WriteColumns(writer, navigation.Footprint.Columns);
        writer.Write(navigation.Graph.Layers.Count);
        for (int i = 0; i < navigation.Graph.Layers.Count; i++)
            WriteLayer(writer, navigation.Space.Layers[i], navigation.Graph.Layers[i], mathFields);

        // The links are the product's own, so the recorded sets judge what the native map is given.
        var links = GroundNativeMapBuilder.Links(navigation);
        writer.Write(links.Length);
        foreach (var link in links)
        {
            writer.Write(link.from_layer);
            writer.Write(link.from_x);
            writer.Write(link.from_z);
            writer.Write(link.to_layer);
            writer.Write(link.to_x);
            writer.Write(link.to_z);
            writer.Write(link.cost);
            writer.Write(link.areas);
            writer.Write(link.kind);
            writer.Write(link.terrain != 0);
        }
    }

    private static void WriteColumns(BinaryWriter writer, PhysicsNavColumns columns)
    {
        var options = columns.Options;
        writer.Write(columns.Width);
        writer.Write(columns.Height);
        writer.Write(options.MinX);
        writer.Write(options.MinZ);
        writer.Write(options.MaxX);
        writer.Write(options.MaxZ);
        writer.Write(options.CellSize);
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
                }
            }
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
}
