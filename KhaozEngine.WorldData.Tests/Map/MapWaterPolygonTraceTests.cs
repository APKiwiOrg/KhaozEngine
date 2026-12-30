using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapWaterPolygonTraceTests
{
    const string FileName = "water-polygons.tsv";

    [Fact]
    public void Water_polygons_keep_exact_clips_and_half_open_ownership()
    {
        var result = new StringBuilder();
        MapWideXz[] square = { Xz(0, 0), Xz(4, 0), Xz(4, 4), Xz(0, 4) };
        MapWideXz[] elbow = { Xz(0, 0), Xz(4, 0), Xz(4, 2), Xz(2, 2), Xz(2, 4), Xz(0, 4) };
        MapWideXz[] diagonal = { Xz(-1, 0), Xz(7, 1), Xz(3, 5) };
        MapWideXz[] probes = { Xz(0, 0), Xz(4, 0), Xz(0, 4), Xz(4, 4), Xz(2, 2), Xz(3, 2), Xz(2, 3), Xz(3, 3), Xz(1, 3) };
        Row("elbow-ownership", string.Concat(probes.Select(point => MapWaterPolygons.RingContains(elbow, point) ? "1" : "0")));
        Row("square-ownership", string.Concat(probes.Select(point => MapWaterPolygons.RingContains(square, point) ? "1" : "0")));
        Row("edge-directions", string.Concat(square.Select((point, i) =>
            MapWaterPolygons.EdgeOwns(point, square[(i + 1) % square.Length]) ? "1" : "0")));
        Row("collinearity", MapWaterPolygons.IsCollinear(new[] { Xz(1, 2), Xz(1, 2), Xz(2, 4), Xz(-1, -2) }) ? "1" : "0");
        Row("area", Fraction(MapWaterPolygons.SignedArea(diagonal)));
        Row("area-reversed", Fraction(MapWaterPolygons.SignedArea(diagonal.Reverse().ToArray())));
        Row("clip-rational", Ring(MapWaterPolygons.ClipToRect(diagonal, Xz(0, 0), Xz(4, 4))));
        Row("clip-touch", Ring(MapWaterPolygons.ClipToRect(square, Xz(4, 0), Xz(5, 4))));
        Row("clip-edge", Ring(MapWaterPolygons.ClipToRect(square, Xz(0, 0), Xz(4, 4))));
        Row("clip-reversed", Ring(MapWaterPolygons.ClipToRect(diagonal.Reverse().ToArray(), Xz(0, 0), Xz(4, 4))));
        MapWideXz[] hole = { Xz(1, 1), Xz(1, 3), Xz(3, 3), Xz(3, 1) };
        MapWideXz[] touch = { Xz(4, 1), Xz(6, 1), Xz(6, 3), Xz(4, 3) };
        MapWideXz[] longRing = Enumerable.Range(0, 40).Select(x => Xz(x, 1)).Concat(new[] { Xz(39, 4), Xz(0, 4) }).ToArray();
        Row("area-long-ring", Fraction(MapWaterPolygons.SignedArea(longRing)));
        Row("clip-convex-ordered", Ring(MapWaterPolygons.ClipConvex(diagonal, square)));
        Row("clip-convex-contact", Ring(MapWaterPolygons.ClipConvex(square, touch)));
        Row("clip-convex-reoriented", Parts(MapWaterPolygons.ClipToConvex(diagonal, hole)));
        Row("clip-convex-positive-area", Parts(MapWaterPolygons.ClipToConvex(square, touch)));
        Row("subtract-hole", Parts(MapWaterPolygons.Subtract(square, hole)));
        Row("subtract-touch", Parts(MapWaterPolygons.Subtract(square, touch)));
        Row("chord-rational", Chord(diagonal, 2));
        Row("chord-vertex", Chord(diagonal, 5));
        Row("chord-outside", Chord(diagonal, 6));

        MapWidePoint[] slope = { Point(0, -2, 0), Point(4, 0, 0), Point(4, 3, 4), Point(0, 1, 4) };
        Row("split-crossing", Split(slope, 0));
        Row("split-touch", Split(slope, 3));
        Row("split-only-above", Split(slope, -2));
        Row("split-level", Split(slope.Select(p => p with { Y = default }).ToArray(), 0));
        Row("split-empty", Split(Array.Empty<MapWidePoint>(), 0));

        var tiny = MapWideRational.FromDouble(Math.ScaleB(1, -125));
        MapWideXz[] thin = { new(default, default), new(tiny, default), new(tiny, W(2)), new(default, W(2)) };
        var thinClip = MapWaterPolygons.ClipToRect(thin, new(tiny.Divide(W(2)), default), new(tiny, W(3)));
        Row("wide-retained", Ring(thinClip));
        WriteDrawing(result, new(W(1).Divide(W(3)), tiny.Negate()));
        WriteDrawing(result, Xz(-2, 3));

        string actual = result.ToString();
        if (Environment.GetEnvironmentVariable("KE_WATER_POLYGON_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, FileName), actual);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", FileName)), actual);

        void Row(string key, string value) => result.Append(key).Append('\t').Append(value.Length == 0 ? "-" : value).Append('\n');
    }

    static MapWideRational W(long value) => MapWideRational.From(value);
    static MapWideXz Xz(long x, long z) => new(W(x), W(z));
    static MapWidePoint Point(long x, long y, long z) => new(W(x), W(y), W(z));
    static string Ring(IEnumerable<MapWideXz> points) => string.Join("|", points.Select(p => $"{Fraction(p.X)},{Fraction(p.Z)}"));
    static string Parts(IEnumerable<IReadOnlyList<MapWideXz>> polygons) => string.Join(":", polygons.Select(Ring));
    static string Chord(MapWideXz[] ring, long z) =>
        MapWaterPolygons.ChordAt(ring, W(z)) is { } span ? $"{Fraction(span.Min)},{Fraction(span.Max)}" : "-";

    static string Split(MapWidePoint[] polygon, long level)
    {
        var (above, below) = MapWaterPolygons.SplitAtHeight(polygon, W(level));
        return Part(above) + "/" + Part(below);

        static string Part(IReadOnlyList<IReadOnlyList<MapWidePoint>> rows) => rows.Count == 0
            ? "-" : string.Join("|", rows[0].Select(p => $"{Fraction(p.X)},{Fraction(p.Y)},{Fraction(p.Z)}"));
    }

    static string Fraction(MapWideRational value)
    {
        var parts = value.ToString().Split('/');
        var numerator = BigInteger.Parse(parts[0], CultureInfo.InvariantCulture);
        var denominator = parts.Length == 1 ? BigInteger.One : BigInteger.Parse(parts[1], CultureInfo.InvariantCulture);
        string sign = numerator.Sign < 0 ? "-" : "";
        return sign + Hex(BigInteger.Abs(numerator)) + "/" + Hex(denominator);

        static string Hex(BigInteger number) =>
            Convert.ToHexStringLower(number.ToByteArray(isUnsigned: true, isBigEndian: true));
    }

    static void WriteDrawing(StringBuilder trace, MapWideXz point)
    {
        var drawing = MapWaterRegionGeometry.Drawing(point);
        trace.Append("drawing\t").Append(drawing.X).Append(',').Append(drawing.Z).Append('\t')
            .Append(BitConverter.SingleToUInt32Bits(drawing.X.ToSingle()).ToString("x8", CultureInfo.InvariantCulture)).Append(',')
            .Append(BitConverter.SingleToUInt32Bits(drawing.Z.ToSingle()).ToString("x8", CultureInfo.InvariantCulture)).Append('\n');
    }
}
