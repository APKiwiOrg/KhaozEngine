using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPosedSurfaceTraceTests
{
    private const int Cases = 48;
    private static readonly (string Group, MapGroundTheme Theme, MapEffectiveTransform Pose)[] Groups =
    [
        ("identity", MapGroundTheme.Mixed, new(0, 0, 0, 0, 1)),
        ("quarter", MapGroundTheme.Divided, new(3.25, -7.125, 9.5, Math.PI / 2, 2)),
        ("shallow", MapGroundTheme.Mixed, new(-9.125, 3.75, 11.5, 1.0 / 1024, 0.25)),
        ("scaled", MapGroundTheme.Divided, new(50, 250_000, -13.25, -0.77, 1.7)),
        ("legacy", MapGroundTheme.Legacy, new(-4.5, 31.375, -12.25, 0.31, 1.2)),
    ];

    [Fact]
    public void SeededPosedGroundShapesAndQueriesMatchTheFixture()
    {
        var rows = new List<string> { "group\tcount\titems\tkinds\tsha256" };
        var words = new MapGroundWords();
        foreach (var (name, theme, pose) in Groups)
        {
            var group = new MapGroundGroup();
            int probes = 0;
            for (int i = 0; i < Cases; i++)
            {
                words.Clear();
                var shape = MapGroundTraceRow.Compile(MapGroundCase.Make(theme, i));
                try
                {
                    if (shape.Compiled is null) throw shape.Refusal!;
                    probes += Record(words, shape, pose, i);
                    group.Tally(0);
                }
                catch (MapDocumentException error)
                {
                    if (error.Reason is not { } reason) throw;
                    words.Add((int)reason);
                    words.Add(error.Operation ?? "");
                    group.Tally((int)reason);
                }
                catch (MapExactOverflowException) { words.Add(-1); group.Tally(-1); }
                catch (OverflowException) { words.Add(-2); group.Tally(-2); }
                group.Add(words.Digest());
            }
            Assert.True(probes >= Cases);
            rows.Add(group.Row(name, probes));
        }

        const string fixture = "posed-surface-groups.tsv";
        string? update = Environment.GetEnvironmentVariable("KE_MAP_POSE_UPDATE");
        if (!string.IsNullOrEmpty(update))
        {
            File.WriteAllText(Path.Combine(update, fixture), string.Join('\n', rows) + "\n");
            return;
        }
        Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", fixture)), rows);
    }

    private static int Record(MapGroundWords words, MapGroundShape shape, MapEffectiveTransform pose, int index)
    {
        var kernel = new MapResourceTransform(pose);
        var surface = shape.Surface;
        var patch = shape.Patch;
        var set = new MapSurfaceSet();
        set.Refs.Add(surface);
        var poses = new Dictionary<string, MapEffectiveTransform> { [MapEffectiveContext.Key(MapPrefabChildKind.Surface, surface.Id)] = pose };
        var view = MapScopedSurfaces.CompleteEffective(new MapEffectiveContext(set, poses, new string('0', 64)));
        var local = shape.Compiled!;
        var world = MapEffectiveGeometry.TransformPatch(view, local);
        RecordPatch(words, world);

        int start = patch.CellMinZ * 64 + patch.CellMinX;
        int end = (patch.CellMinZ + patch.Depth - 1) * 64 + patch.CellMinX + patch.Width - 1;
        set.Patches.Add(patch.Key, patch);
        var reads = MapScopedSurfaces.CompleteView(set);
        var validated = new MapValidatedSurfacePatch(surface, patch);
        foreach (bool first in new[] { true, false })
        {
            int slot = first ? start : end;
            var polygon = MapEffectiveGeometry.CellPolygon(view, patch.Key, slot);
            foreach (var corner in polygon) Add(words, corner);
            var point = Midpoint(polygon[0], polygon[2]);
            var (x, z) = MapEffectiveGeometry.TurnBack(surface.Frame, pose, point.X.ToDouble(), point.Z.ToDouble());
            words.Add(BitConverter.DoubleToInt64Bits(x));
            words.Add(BitConverter.DoubleToInt64Bits(z));
            words.Add(MapTurnedCellProof.Holds(surface.Frame, pose, x, z) ? 1 : 0);
            var distance = new MapExactValue(1, 8);
            var minimum = new MapExactXz(point.X.Subtract(distance), point.Z.Subtract(distance));
            var maximum = new MapExactXz(point.X.Add(distance), point.Z.Add(distance));
            var range = MapEffectiveGeometry.CellRange(surface.Frame, kernel, minimum, maximum);
            words.Add(range.MinX);
            words.Add(range.MinZ);
            words.Add(range.MaxXExclusive);
            words.Add(range.MaxZExclusive);
            Cells(words, MapEffectiveGeometry.TurnedCellCandidates(surface.Frame, kernel, surface.Id, point, null));
            Cells(words, MapEffectiveGeometry.TurnedCellCandidates(surface.Frame, kernel, surface.Id,
                Midpoint(polygon[1], polygon[2]), index % 2 == 0 ? reads : view));
            var sample = Midpoint(point, first ? polygon[1] : polygon[3]);
            RecordLegacy(words, view, validated, slot, sample);
            if (!first && surface.PresencePolicy == MapPresencePolicy.LegacyTileWorld)
                RecordLegacy(words, view, validated, slot, Midpoint(polygon[1], polygon[2]));
        }
        if (world.Faces.Count != 0)
            RecordSpan(words, set, poses, shape, world.Faces[0], world);
        return 4;
    }

    private static void RecordLegacy(MapGroundWords words, MapScopedSurfaces view, MapValidatedSurfacePatch patch,
        int slot, MapExactXz point)
    {
        try
        {
            var height = MapEffectiveGeometry.LegacyHeight(view, patch, slot, point);
            words.Add(0);
            words.Add(height);
        }
        catch (MapDocumentException error)
        {
            if (error.Reason is not { } reason) throw;
            words.Add((int)reason);
            words.Add(error.SurfaceId ?? "");
            words.Add(error.Patch == patch.Patch.Key ? 1 : 0);
            words.Add(error.SlotCell ?? -1);
        }
    }

    private static void RecordSpan(MapGroundWords words, MapSurfaceSet set, Dictionary<string, MapEffectiveTransform> poses,
        MapGroundShape shape, MapCompiledFace face, MapCompiledPatch world)
    {
        var context = MapScopedSurfaces.CompleteEffective(new MapEffectiveContext(set, poses, new string('0', 64)));
        var cell = new MapCellDemand(shape.Patch.Key, face.Key.Primitive);
        var bound = MapBoundFaceContext.PrepareBounds(context, [new(cell, null)], 1, 65536, null, out _, compile: (_, _) => shape.Compiled!);
        Assert.NotNull(bound);
        var triangle = world.ExactTriangle(face);
        var point = Midpoint(new(triangle.A.X, triangle.A.Z), new(triangle.B.X, triangle.B.Z));
        var height = MapEffectiveGeometry.SpanHeight(bound!, cell, point, 7);
        words.Add(height.HasValue ? 1 : 0);
        if (height is { } result) words.Add(result);
    }

    private static void RecordPatch(MapGroundWords words, MapCompiledPatch patch)
    {
        words.Add(patch.Anchor.X);
        words.Add(patch.Anchor.Y);
        words.Add(patch.Anchor.Z);
        words.Add(patch.ExactVertices.Count);
        for (int i = 0; i < patch.ExactVertices.Count; i++)
        {
            var vertex = patch.ExactVertices[i];
            words.Add(vertex.X);
            words.Add(vertex.Y);
            words.Add(vertex.Z);
            words.Add(patch.Offsets[i]);
        }
        words.Add(patch.Faces.Count);
        foreach (var face in patch.Faces) words.Add(face.Normal);
    }

    private static MapExactXz Midpoint(MapExactXz a, MapExactXz b) => new(
        a.X.Add(b.X).Divide(new(2, 1)), a.Z.Add(b.Z).Divide(new(2, 1)));

    private static void Add(MapGroundWords words, MapExactXz point)
    {
        words.Add(point.X);
        words.Add(point.Z);
    }

    private static void Cells(MapGroundWords words, IReadOnlyList<(long X, long Z)> cells)
    {
        words.Add(cells.Count);
        foreach (var (x, z) in cells) { words.Add(x); words.Add(z); }
    }
}
