using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class NativeMapTerrainOutlineTraceTests
{
    const string Fixture = "terrain-outlines.tsv";
    const long Large = 64 * 1024 * 1024;

    [Fact]
    [Trait("Issue", "2439")]
    public void OutlineRowsAndFirstRefusals()
    {
        var rows = new List<string>();
        for (int size = 0; size < 4; size++)
        for (int kind = 0; kind < (size == 0 ? 13 : 9); kind++)
        {
            var (view, partitions, seam) = Create(size, kind);
            string prefix = FormattableString.Invariant($"{size}\t{kind}");
            IReadOnlyList<MapDocumentFinding> findings = seam is null ? [] : MapSeamValidator.ValidateFindings(seam, view);
            string codes = string.Join('|', findings.Select(DescribeFinding));
            Write(rows, prefix, codes, view, partitions, Large);
            if (kind == 2)
                Write(rows, prefix, codes, view, partitions, 256);
        }
        var corners = new MapSurfaceSet();
        MapPatchKey dependent = new("a", 0, 0), owner = new("b", 1, 0), missing = new("b", 2, 0);
        var patch = Make(dependent, 63, 125);
        var other = Make(owner, 0, 225);
        patch.CornerDependencies.Add(new(0, 0, new(missing, MapLatticeAddress.Corner(128, 0))));
        patch.CornerDependencies.Add(new(1, 0, new(owner, MapLatticeAddress.Corner(65, 0))));
        corners.Refs.AddRange([Surface("a"), Surface("b")]);
        corners.Patches.Add(dependent, patch);
        corners.Patches.Add(owner, other);
        var cornerFindings = MapSeamValidator.ValidateCornerDependencyFindings(patch, MapScopedSurfaces.CompleteView(corners));
        rows.Add("Corners\t-\t-\t" + string.Join('|', cornerFindings.Select(DescribeFinding)) + "\t-\t-\t-\t-");
        string? renew = Environment.GetEnvironmentVariable("KE_MAP_TERRAIN_UPDATE");
        if (renew is not null)
            File.WriteAllText(Path.Combine(renew, Fixture), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", Fixture)), rows);
    }

    static (MapScopedSurfaces View, MapTerrainPartition[] Partitions, MapSurfaceSeam? Seam) Create(int size, int kind)
    {
        var set = new MapSurfaceSet();
        string other = kind < 2 || kind is 6 or 7 ? "a" : "b";
        MapPatchKey low = new("a", 0, 0), high = new(other, 1, 0);
        const int flat = 125;
        int rightHeight = kind == 4 ? 225 : flat;
        MapSurfacePatch left = Make(low, 63, flat), right = Make(high, 0, rightHeight);
        if (kind == 9)
        {
            left.EdgeSubdivisions.Add(new(0, 0, MapCellEdge.East, 2));
            right.EdgeSubdivisions.Add(new(0, 0, MapCellEdge.West, 2));
        }
        if (kind == 10)
            left.Cells[0] = left.Cells[0] with { Flags = MapCellFlags.NoDraw };
        set.Patches.Add(low, left);
        set.Patches.Add(high, right);
        set.Refs.Add(Surface("a"));
        if (other != "a") set.Refs.Add(Surface(other));
        MapSurfaceSeam? seam = null;
        if (kind is 2 or 3 or 4 or 8 or 9 or 10 or 11 or 12)
        {
            var first = new MapLatticeVertex("a", MapLatticeAddress.Corner(64, 0));
            var last = new MapLatticeVertex("a", MapLatticeAddress.Corner(64, 1));
            var firstOther = first with { SurfaceId = other };
            var lastOther = last with { SurfaceId = other };
            var middle = new MapLatticeVertex("a", MapLatticeAddress.Create(128, 1, 2));
            seam = new("join", new(low, kind == 11 ? middle : first, last), new(high, firstOther, lastOther), kind is 9 or 11 or 12
                ? [(first, firstOther), (middle, middle with { SurfaceId = other }), (last, lastOther)]
                : [(first, firstOther), kind == 3 ? (first, lastOther) : kind == 8 ? (last with { SurfaceId = "wrong" }, lastOther) : (last, lastOther)]);
            left.Records.Add(seam);
        }
        var view = MapScopedSurfaces.CompleteView(set);
        var firstKey = new MapFaceKey("a", low, 63, 0, 0, MapSide.Front);
        var nextKey = new MapFaceKey(other, high, 0, 0, 0, MapSide.Front);
        int start = 64 - size - 1, end = 65 + size;
        int offset = kind == 6 ? -1 : 0;
        MapExactPoint Point(int x, int z, int height) => new(new(x, 1), new(height, 100), new(z, 1));
        var a = new MapTerrainPartition(firstKey, null, new(firstKey, 10, 11, true, kind != 7),
            [Point(start, 0, flat), Point(64, 0, flat), Point(64, -1, flat), Point(start, -1, flat)]);
        ushort material = kind == 1 ? (ushort)12 : (ushort)11;
        var b = new MapTerrainPartition(nextKey, null, new(nextKey, material, 0, false, false),
            [Point(64, offset, rightHeight), Point(end, offset, rightHeight),
             Point(end, offset - 1, rightHeight), Point(64, offset - 1, rightHeight)]);
        return (view, [a, b], seam);
    }

    static MapSurfaceRef Surface(string id) => new(id, MapLatticeFrame.ImportedMetreCentimetre,
        MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, "");

    static MapSurfacePatch Make(MapPatchKey key, int x, int height) => new()
    {
        Key = key, CellMinX = x, Width = 1, Depth = 1, Heights = [height, height, height, height],
        Cells = [new(10, 0, MapOverlayCut.Full, 0, MapCellFlags.None, MapCellTopology.ForceSwNe)], Presence = [1],
    };

    static long Write(List<string> rows, string prefix, string codes, MapScopedSurfaces view, MapTerrainPartition[] partitions, long limit)
    {
        var admission = new MapSceneAdmission(new(MaxPreparedBytes: limit));
        using var entered = admission.Enter();
        using var preparation = admission.BeginPreparation();
        string start = prefix + FormattableString.Invariant($"\t{limit}\t{codes}");
        try
        {
            var outlines = MapTerrainPaint.Boundaries(partitions, view, admission);
            string edges = string.Join('|', outlines.Select(entry =>
                $"{entry.Key.Sheet.Owner}:{entry.Key.Material}:" +
                string.Join(';', entry.Value.Select(edge => $"{Xz(edge.A)}>{Xz(edge.B)}"))));
            rows.Add(start + FormattableString.Invariant($"\tOK\t{admission.PeakBytes}\t{admission.RetainedBytes}\t{(edges.Length == 0 ? "-" : edges)}"));
        }
        catch (MapSceneCapacityException failure)
        {
            rows.Add(start + FormattableString.Invariant($"\tLimit\t{failure.LimitName}\t{failure.Requested}\t{failure.Allowance}"));
        }
        return admission.PeakBytes;
    }

    static string DescribeFinding(MapDocumentFinding finding)
    {
        string Patch(MapPatchKey? key) => key is { } value
            ? FormattableString.Invariant($"{value.SurfaceId}/{value.SlotX}/{value.SlotZ}") : "-";
        string address = finding.Address is { } vertex
            ? FormattableString.Invariant($"{vertex.X}/{vertex.Z}/{vertex.Denominator}") : "-";
        return FormattableString.Invariant($"{(int)finding.Reason};{finding.SurfaceId ?? "-"};{finding.OtherSurfaceId ?? "-"};{Patch(finding.Patch)};{Patch(finding.ExpectedPatch)};{finding.RecordId ?? "-"};{finding.RelatedRecordId ?? "-"};{finding.SpaceId ?? "-"};{address};{finding.Index};{finding.FieldPath};{finding.ActualCount};{finding.ExpectedCount};{finding.CellX};{finding.CellZ}");
    }

    static string Xz(KhaozEngine.MapDoc.Water.MapWideXz point)
    {
        Assert.True(point.X.TryNarrow(out var x));
        Assert.True(point.Z.TryNarrow(out var z));
        return FormattableString.Invariant($"{x.Numerator}/{x.Denominator},{z.Numerator}/{z.Denominator}");
    }
}
