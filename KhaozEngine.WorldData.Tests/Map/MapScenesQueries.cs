using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Support;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.WorldData.MapScenes;

internal static class MapScenesQueries
{
    internal static (MapScenesWriter Space, MapScenesWriter Ground, MapScenesWriter Water) Measure(string name, MapScopedScene scene)
    {
        Vector3[] probes = Points(name).ToArray();
        var space = PointStream(probes.Length);
        var ground = PointStream(probes.Length);
        var liquid = PointStream(probes.Length);
        var membership = new MapSpaceMembership(scene.SurfaceView);
        var support = new MapSupportQuery(scene.SurfaceView);
        var water = new MapWaterQuery(scene.SurfaceView, scene.Water ?? new MapWaterSet());
        foreach (Vector3 position in probes)
        {
            var point = new MapFramePoint(WorldFrame.Origin, position);
            WriteSpace(space, point, membership.Query(point));
            WriteGround(ground, point, support.Select(new(point, null, null, null, 0, 60, null)));
            WriteWater(liquid, point, water.Sample(point));
        }
        return (space, ground, liquid);
    }

    static MapScenesWriter PointStream(int count)
    {
        var writer = new MapScenesWriter();
        writer.Add(count);
        writer.EndRow();
        return writer;
    }

    static IEnumerable<Vector3> Points(string name)
    {
        (float x0, float z0, float dx, float dz, float[] elevations, Vector3[] edges) = name switch
        {
            "cave" => (0f, 0f, 1f, 1f, new[] { -17f, 6f, 11.5f }, new Vector3[] { new(4, 8.5f, 3), new(2, 8.5f, 3), new(3, 0, 5) }),
            "river" => (-4f, -4f, 1f, 1f, new[] { -1f, -.25f, .5f }, new Vector3[] { new(1.75f, 0, 0), new(0, -.5f, 0) }),
            "rooms" => (-4f, -4f, 1f, 1f, new[] { .5f, 2f, 3.5f }, new Vector3[] { new(-.5f, 2, 0), new(2.5f, 2, 1) }),
            "ledge" or "shore" => (-4f, -4f, 1f, 1f, new[] { -.25f, 1.25f, 3.5f }, new Vector3[] { new(1.75f, 0, 0), new(2, 1, 2) }),
            "stacked" => (0f, -4f, 1.5f, .5f, new[] { -35f, -26f, -1f }, new Vector3[] { new(7, -25, -2), new(7, -35, -2), new(7, -1, -2) }),
            "yard" => (-4f, -32f, 5.5f, 4f, new[] { -6f, .5f, 3.5f }, new Vector3[] { new(-2, 0, -2), new(3, .5f, -4), new(37, -4, -21) }),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };

        foreach (float y in elevations)
            for (int z = 0; z <= 8; z++)
                for (int x = 0; x <= 8; x++)
                    yield return new(x0 + x * dx, y, z0 + z * dz);
        foreach (var point in edges)
            yield return point;
    }

    static void WriteSpace(MapScenesWriter writer, MapFramePoint point, MapMembershipResult result)
    {
        writer.Add(point.Local);
        writer.Add((int)result.Status);
        writer.Add(result.SpaceId);
        writer.Add(result.Fragment);
        writer.Add(result.ParentSpaceIds.Count);
        foreach (string parent in result.ParentSpaceIds) writer.Add(parent);
        writer.Add(result.DomainKeys.Count);
        foreach (string key in result.DomainKeys) writer.Add(key);
        WriteCompatibility(writer, result.LowerCompatibility);
        writer.EndRow();
    }

    static void WriteGround(MapScenesWriter writer, MapFramePoint point, MapSupportResult result)
    {
        writer.Add(point.Local);
        writer.Add((int)result.Status);
        writer.Add(result.WorldY);
        writer.Add(result.SpaceId);
        writer.Add(result.Face.HasValue);
        if (result.Face is { } face) writer.Add(face);
        writer.Add(result.Normal.HasValue);
        if (result.Normal is { } normal) writer.Add(normal);
        writer.Add(result.Via is not null);
        if (result.Via is { } via)
        {
            writer.Add(via.Id);
            writer.Add(via.Anchor);
        }
        WriteCompatibility(writer, result.Compatibility);
        writer.EndRow();
    }

    static void WriteWater(MapScenesWriter writer, MapFramePoint point, MapWaterSample result)
    {
        writer.Add(point.Local);
        writer.Add((int)result.Status);
        writer.Add(result.BodyId);
        writer.Add(result.SpaceId);
        writer.Add(result.Medium);
        writer.Add(result.LowerY);
        writer.Add(result.UpperY);
        writer.Add(result.NominalSurfaceY);
        writer.Add(result.UpperIsFreeSurface);
        writer.Add(result.LowerBoundaryId);
        writer.Add(result.UpperBoundaryId);
        writer.Add(result.Fragment);
        writer.EndRow();
    }

    static void WriteCompatibility(MapScenesWriter writer, MapLegacyCellTag? value)
    {
        writer.Add(value.HasValue);
        if (value is not { } tag) return;
        writer.Add(tag.Patch);
        writer.Add(tag.SlotCell);
        writer.Add(tag.Policy);
    }
}
