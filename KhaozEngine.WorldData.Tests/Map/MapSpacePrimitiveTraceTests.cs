using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapSpacePrimitiveTraceTests
{
    private const int Cases = 192;
    private const ulong Seed = 0x7370616365UL;

    [Fact]
    public void ExactCoordinatesOwnershipAndLowerCellsMatchTheNativeTrace()
    {
        string[] names = ["observer", "polygon", "triangle", "lower"];
        Func<int, string[]>[] trace = [Observer, Polygon, Triangle, Lower];
        var groups = new List<string> { "group\tcount\titems\tkinds\tsha256" };
        var readable = new List<string> { "group\tcase\tplace\tanswer" };
        string? dump = Environment.GetEnvironmentVariable("KE_MAP_SPACES_DUMP");
        for (int kind = 0; kind < names.Length; kind++)
        {
            var digest = new MapGroundGroup();
            var words = new MapGroundWords();
            var compared = new List<string>();
            for (int i = 0; i < Cases; i++)
            {
                var answers = trace[kind](i);
                foreach (string answer in answers)
                {
                    var row = FormattableString.Invariant($"{names[kind]}\t{i}\t{digest.Count % answers.Length}\t{answer}");
                    words.Clear();
                    words.Add(row);
                    digest.Add(words.Digest());
                    if (i < 4) readable.Add(row);
                    if (dump is not null) compared.Add(row);
                }
            }
            groups.Add(digest.Row(names[kind], Cases));
            if (dump is not null) File.WriteAllLines(Path.Combine(dump, names[kind] + ".managed.tsv"), compared);
        }
        Fixture("space-primitive-groups.tsv", groups);
        Fixture("space-primitive-cases.tsv", readable);
    }

    private static void Fixture(string name, List<string> rows)
    {
        string? update = Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE");
        if (!string.IsNullOrEmpty(update))
            File.WriteAllText(Path.Combine(update, name), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name)), rows);
    }

    private static string Ratio(MapExactValue value) => FormattableString.Invariant($"{value.Numerator}/{value.Denominator}");
    private static string Bit(bool value) => value ? "1" : "0";

    private static string[] Observer(int index)
    {
        var random = new MapGroundRandom(Seed, index);
        var frame = new WorldFrame((short)(random.Below(4097) - 2048), (short)(random.Below(4097) - 2048));
        float x = MathF.ScaleB(random.Below(2049) - 1024, random.Below(100) - 64);
        float y = MathF.ScaleB(random.Below(1025) - 512, random.Below(16) - 8);
        float z = MathF.ScaleB(random.Below(2049) - 1024, random.Below(100) - 64);
        return new[] { x, MathF.BitDecrement(x), MathF.BitIncrement(x), -0f, float.PositiveInfinity,
            MathF.ScaleB(1, -62), MathF.ScaleB(1, -63), MathF.ScaleB(-1, 63) }.Select((local, i) =>
        {
            var point = new MapFramePoint(i >= 3 ? WorldFrame.Origin : frame, new(local, y, z));
            return MapMembershipCoordinates.Observer(point, out var world)
                ? string.Join(',', Ratio(world.X), Ratio(world.Y), Ratio(world.Z)) : "refused";
        }).ToArray();
    }

    private static string[] Polygon(int index)
    {
        var random = new MapGroundRandom(Seed, index);
        int x = random.Below(4097) - 2048, z = random.Below(4097) - 2048, unit = random.Below(7) + 1;
        if (Math.Abs(x) <= 4) x += 16;
        if (Math.Abs(z) <= 4) z += 16;
        int flip = index % 2 == 0 ? 1 : -1;
        MapExactXz Place(int u, int v) => new(new(x * 8L + u * unit, 8), new(z * 8L + v * unit * flip, 8));
        MapExactXz[] quad = [Place(0, 0), Place(4, 0), Place(4, 4), Place(0, 4)];
        MapExactXz[] ring = [quad[0], Place(2, 0), quad[1], quad[2], Place(2, 2), quad[3]];
        if (flip < 0) Array.Reverse(ring);
        var cell = new MapMembershipPolygon(quad, cell: true);
        var polygon = new MapMembershipPolygon(ring);
        var exact = new MapMembershipExact();
        var answers = new List<string>();
        foreach (var p in ring)
        {
            Emit(p);
            Emit(p with { X = MapExactValue.FromSingle(MathF.BitIncrement(p.X.ToSingle())) });
            Emit(p with { X = MapExactValue.FromSingle(MathF.BitDecrement(p.X.ToSingle())) });
            Emit(p with { Z = MapExactValue.FromSingle(MathF.BitIncrement(p.Z.ToSingle())) });
            Emit(p with { Z = MapExactValue.FromSingle(MathF.BitDecrement(p.Z.ToSingle())) });
        }
        foreach (var (u, v) in new[] { (0, 1), (4, 1), (1, 0), (1, 4), (1, 1), (2, 1), (2, 3), (3, 2) })
            Emit(Place(u, v));
        return answers.ToArray();

        void Emit(MapExactXz point) => answers.Add(Bit(cell.Contains(point, exact)) + Bit(polygon.Contains(point, exact)));
    }

    private static string[] Triangle(int index)
    {
        var random = new MapGroundRandom(Seed, index);
        int x = random.Below(257) - 128, z = random.Below(257) - 128, unit = random.Below(7) + 1;
        if (Math.Abs(x) <= 4) x += 16;
        int h = random.Below(201) - 100;
        MapExactXz Place(int u, int v) => new(new(x * 8L + u * unit, 8), new(z * 8L + v * unit, 8));
        MapExactPoint Vertex(int u, int v, int y) {
            var p = Place(u, v);
            return new(p.X, new(y, 3), p.Z);
        }
        var a = Vertex(0, 0, h);
        var b = Vertex(4, 0, h + 4);
        var c = Vertex(4, 4, h + 1);
        var d = Vertex(0, 4, h + 3);
        var first = new MapMembershipTriangle(index % 2 == 0 ? new(a, b, c) : new(c, b, a));
        var second = new MapMembershipTriangle(new(a, c, d));
        var exact = new MapMembershipExact();
        var answers = new List<string>();
        foreach (var (u, v) in new[] { (0, 0), (4, 0), (4, 4), (0, 4), (1, 1), (3, 3), (3, 1), (1, 3), (2, 4), (4, 2), (-1, 0) })
        {
            var point = Place(u, v);
            Emit(point);
            Emit(point with { X = MapExactValue.FromSingle(MathF.BitIncrement(point.X.ToSingle())) });
            Emit(point with { X = MapExactValue.FromSingle(MathF.BitDecrement(point.X.ToSingle())) });
        }
        return answers.ToArray();

        void Emit(MapExactXz point)
        {
            var height = first.Height(point, exact) ?? second.Height(point, exact);
            bool openFirst = first.Contains(point, exact, halfOpen: true), openSecond = second.Contains(point, exact, halfOpen: true);
            int direction = openFirst ? first.Direction : openSecond ? second.Direction :
                first.Contains(point, exact) ? first.Direction : second.Contains(point, exact) ? second.Direction : 0;
            answers.Add(string.Join(',', Bit(openFirst), Bit(openSecond), direction.ToString(CultureInfo.InvariantCulture),
                height is { } y ? Ratio(y) : "-"));
        }
    }

    private static string[] Lower(int index)
    {
        var random = new MapGroundRandom(Seed, index);
        var key = new MapPatchKey("ground", random.Below(4097) - 2048, random.Below(4097) - 2048);
        var patch = new MapSurfacePatch {
            Key = key, CellMinX = random.Below(61) + 1, CellMinZ = random.Below(61) + 1, Width = 2, Depth = 2,
            Heights = Enumerable.Range(0, 9).Select(_ => random.Below(65536) - 32768).ToArray(),
            Cells = [new(1, 0, default, 0, default, default), default,
                new(1, 0, default, 0, MapCellFlags.NoDraw, default), default],
            Presence = [7],
        };
        var surface = new MapSurfaceRef("ground", MapLatticeFrame.ImportedMetreCentimetre, MapSurfaceRole.SupportFloor,
            MapPresencePolicy.LegacyTileWorld, null, null, "");
        var footprint = new MapSpaceFootprint("footprint", new("space", key), key, [],
            new(MapBoundKind.LegacyExteriorV1, "ground", null), new(MapBoundKind.OpenTop, null, null));
        int slot = patch.CellMinZ * 64 + patch.CellMinX;
        string Cell(int cell, MapSpaceFootprint shape)
        {
            var lower = MapLowerCellClassifier.ClassifyPatchWithFaultForTests(shape, surface, patch, cell);
            var finding = lower.Finding;
            return FormattableString.Invariant($"{(int)lower.Class},{lower.Patch.SlotX},{lower.Patch.SlotZ},{lower.SlotCell},{lower.Legacy?.Policy ?? "-"},{(int?)finding?.Reason ?? -1},{finding?.FieldPath ?? "-"},{finding?.ActualInteger ?? 0},{finding?.RecordId ?? "-"},{finding?.SurfaceId ?? "-"},{finding?.SpaceId ?? "-"}");
        }
        var rows = new List<string> {
            Cell(slot, footprint), Cell(slot + 1, footprint), Cell(slot + 64, footprint),
            Cell(slot + 65, footprint), Cell(slot - 1, footprint),
            Cell(slot + 1, footprint with { Lower = new(MapBoundKind.SupportFloor, "ground", null) }),
        };
        foreach (int corner in new[] { 1, 2, 4, 5 })
            patch.Heights[corner] = 32768 + random.Below(1000);
        foreach (int corner in new[] { 1, 2, 4, 5 })
        {
            rows.Add(Cell(slot + 1, footprint));
            patch.Heights[corner] = 0;
        }
        return rows.ToArray();
    }
}
