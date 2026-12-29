using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class NativeMapTerrainPartitionTraceTests
{
    private const string Fixture = "terrain-partitions.tsv";

    [Fact]
    public void PaintPartitionsMatchTheNativeTerrainRows()
    {
        var rows = new List<string> { "case\tlimit\tprepared\tstatus\tpeak-or-requested\tretained\tpartitions" };
        for (int index = 0; index < 16; index++) Trace(rows, index, new MapSceneLimits().MaxPreparedBytes);
        Trace(rows, 2, 31);
        Trace(rows, 2, 32);
        Trace(rows, 2, 2048);
        Trace(rows, 3, Trace([], 3, new MapSceneLimits().MaxPreparedBytes));
        Trace(rows, 2, 1088, 1024);
        Trace(rows, 5, 1_000_000, 512);

        for (int index = 16; index <= 18; index++) Trace(rows, index, new MapSceneLimits().MaxPreparedBytes);

        if (Environment.GetEnvironmentVariable("KE_MAP_TERRAIN_UPDATE") is { } update)
            File.WriteAllText(Path.Combine(update, Fixture), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", Fixture)), rows);
    }

    private static long Trace(List<string> rows, int index, long limit, long prepared = 0)
    {
        const long far = 1L << 43;
        long origin = index % 2 == 0 ? -far + index * 17 : far - index * 23;
        int size = 12 + 4 * (index / 4);
        var shape = index % 4 == 3 ? MapFaceRole.Wall : index >= 8 ? MapFaceRole.Ceiling : MapFaceRole.SupportFloor;
        var key = new MapFaceKey("floor", new MapPatchKey("floor", -1, 2), index, 1, 2, MapSide.Front);
        MapExactPoint At(int x, int z) => new(new(2 * origin + x, 2), new(3 * x - z, 4), new(-origin + z, 1));
        var triangle = shape == MapFaceRole.Wall
            ? new MapExactTriangle(At(0, 0), At(size, 0), At(size, 0) with { Y = new(10, 1) })
            : new MapExactTriangle(At(0, 0), At(size, 0), At(0, size));
        if ((index & 4) != 0) triangle = new(triangle.C, triangle.B, triangle.A);
        var originPoint = new MapExactPoint(new(0, 1), new(0, 1), new(0, 1));
        var turnedX = new MapExactPoint(new(454987294411, 1048576), new(0, 1), new(-260508358029, 1048576));
        var turnedZ = new MapExactPoint(new(260508358029, 1048576), new(0, 1), new(454987294411, 1048576));
        if (index >= 16) triangle = new(turnedZ, turnedX, index == 18 ? turnedZ : originPoint);
        var face = new MapTerrainCanonicalFace(new(key, shape, 0, 1, 2, Vector3.UnitY), triangle,
            new(key, 5, 6, true, false), default);
        MapPaintRegion Strip(string id, int low, int high, MapPaintCoverage paint) =>
            new(key, id, 0, paint, [At(high, size - high), At(high, 0), At(low, 0), At(low, size - low)]);
        var inner = Strip("inner", 2, 4, new(key, 10, 11, true, true));
        var outer = Strip("outer", 6, 8, new(key, 10, 12, false, true));
        MapPaintRegion[] regions = (index % 4) switch { 0 => [], 1 => [inner], _ => [outer, inner] };
        if (index == 17)
            regions = [new(key, "turned", 7, new(key, 12, 0, false, false),
                [originPoint, turnedX, new(new(260508358029, 2097152), new(0, 1), new(454987294411, 2097152))])];
        if (index == 18) regions = [];
        var admission = new MapSceneAdmission(new(MaxPreparedBytes: limit));
        using var entered = admission.Enter();
        using var product = admission.BeginPreparation();
        using var scratch = admission.Workspace();
        admission.ReserveBytes(prepared);
        try
        {
            var parts = new List<string>();
            foreach (var part in MapTerrainPaint.Partition(face, regions, admission, scratch))
                parts.Add(Describe(part));
            rows.Add(FormattableString.Invariant(
                $"{index}\t{limit}\t{prepared}\tok\t{admission.PeakBytes}\t{product.Bytes - prepared}\t{string.Join('|', parts)}"));
            Assert.Equal(0, scratch.Bytes);
            return admission.PeakBytes;
        }
        catch (DivideByZeroException)
        {
            rows.Add(FormattableString.Invariant($"{index}\t{limit}\t{prepared}\tInvalid\t0\t0\t-"));
            Assert.Equal(0, scratch.Bytes);
            return 0;
        }
        catch (MapSceneCapacityException error)
        {
            rows.Add(FormattableString.Invariant(
                $"{index}\t{limit}\t{prepared}\t{error.LimitName}\t{error.Requested}\t0\t-"));
            Assert.Equal(limit, error.Allowance);
            Assert.Equal(0, scratch.Bytes);
            return 0;
        }
    }

    private static string Describe(MapTerrainPartition row)
    {
        var paint = row.Paint;
        return FormattableString.Invariant(
            $"{row.PaintId ?? "-"}:{paint.Underlay},{paint.Overlay},{(paint.OverlayCovers ? 1 : 0)},{(paint.Feather ? 1 : 0)}:{string.Join(';', Points(row.Polygon))}");
    }

    private static IEnumerable<string> Points(IReadOnlyList<MapExactPoint> polygon)
    {
        foreach (var point in polygon)
            yield return FormattableString.Invariant(
                $"{point.X.Numerator}/{point.X.Denominator},{point.Y.Numerator}/{point.Y.Denominator},{point.Z.Numerator}/{point.Z.Denominator}");
    }
}
