using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>The frame, table and float functions of the ground over seeded operands.</summary>
internal static class MapGroundFrameTrace
{
    private const ulong Seed = 0x6672616d65UL;

    internal static string Frames(int count, MapGroundWords words)
    {
        var group = new MapGroundGroup();
        for (int i = 0; i < count; i++)
        {
            var random = new MapGroundRandom(Seed, i);
            words.Clear();
            Frame(ref random, words);
            group.Add(words.Digest());
        }
        return group.Row("frames", count);
    }

    private static MapExactValue Value(ref MapGroundRandom random) => random.Below(5) switch
    {
        0 => new(random.Below(2001) - 1000, random.Below(64) + 1),
        1 => new(unchecked((long)random.Next()), (long)(random.Next() >> 1) | 1),
        2 => new(unchecked((long)random.Next()), 1),
        3 => new(random.Below(2001) - 1000, 1),
        _ => new(random.Below(3) == 0 ? long.MinValue : long.MaxValue, random.Below(2) + 1),
    };

    private static void Result(MapGroundWords words, Action write)
    {
        try { write(); }
        catch (MapDocumentException error) { words.Add(MapGroundTraceRow.Refused(error)); }
        catch (ArithmeticException) { words.Add("overflow"); }
    }

    private static void Frame(ref MapGroundRandom random, MapGroundWords words)
    {
        (int, int)[] units = [(1, 1), (1, 100), (2, 1), (13, 17), (int.MaxValue, 1), (1, int.MaxValue), (64, 1), (0, 0)];
        var (cellTop, cellBottom) = units[random.Below(random.Chance(10) ? units.Length : units.Length - 1)];
        var (heightTop, heightBottom) = units[random.Below(random.Chance(10) ? units.Length : units.Length - 1)];
        int rows = random.Chance(10) ? 2 : random.Below(2), datum = random.Chance(12) ? 1 : 0;
        var frame = new MapLatticeFrame(MapGroundCase.Unit(cellTop, cellBottom),
            MapGroundCase.Unit(heightTop, heightBottom), (MapRowDirection)rows, (MapHeightDatum)datum);
        var first = new MapExactXz(Value(ref random), Value(ref random));
        var second = new MapExactXz(Value(ref random), Value(ref random));
        long slotX = random.Chance(5) ? unchecked((long)random.Next()) : random.Below(7) - 3;
        long slotZ = random.Chance(5) ? unchecked((long)random.Next()) : random.Below(7) - 3;
        int cell = random.Below(4100) - 2;
        string id = random.Chance(16) ? "  " : "ground";
        if (random.Chance(16)) second = second with { X = first.X };
        if (random.Chance(16)) second = second with { Z = first.Z };
        Result(words, () =>
        {
            MapLatticeAddress address = frame.AddressOf(first.X, first.Z);
            words.Add(address.X);
            words.Add(address.Z);
            words.Add(address.Denominator);
        });
        Result(words, () =>
        {
            foreach (MapExactXz corner in MapLatticeRanges.CellRect(frame, new(id, slotX, slotZ), cell))
            {
                words.Add(corner.X);
                words.Add(corner.Z);
            }
        });
        Result(words, () =>
        {
            var range = MapLatticeRanges.CellRange(frame, first, second);
            words.Add(range.MinX);
            words.Add(range.MinZ);
            words.Add(range.MaxXExclusive);
            words.Add(range.MaxZExclusive);
        });
        bool valid = cellTop != 0 && heightTop != 0 && rows < 2 && datum == 0;
        if (!valid) return;
        Result(words, () =>
        {
            var (x, z) = MapSpaceGeometry.Cell(frame, first);
            words.Add(x);
            words.Add(z);
        });
        var grid = new MapFoliageSupportGrid(new("ground", frame, MapSurfaceRole.SupportFloor,
            MapPresencePolicy.Native, null, null, ""), null);
        float worldX = Single(ref random), worldZ = Single(ref random);
        var (column, row, localX, localZ) = grid.Locate(worldX, worldZ);
        words.Add(column);
        words.Add(row);
        Canonical(words, localX);
        Canonical(words, localZ);
        var (inX, inZ) = grid.LocalIn(worldX, worldZ, unchecked((long)random.Next()), random.Below(9) - 4);
        Canonical(words, inX);
        Canonical(words, inZ);
    }

    private static float Single(ref MapGroundRandom random)
    {
        uint bits = (uint)random.Next();
        return random.Below(3) == 0 ? BitConverter.UInt32BitsToSingle(bits) : (random.Below(200001) - 100000) / 64f;
    }

    // NaN payloads are not part of the contract.
    private static void Canonical(MapGroundWords words, float value) =>
        words.Add(float.IsNaN(value) ? 0x7fc00000L : BitConverter.SingleToUInt32Bits(value));

    internal static string Legacy(int count, MapGroundWords words)
    {
        var group = new MapGroundGroup();
        for (int i = 0; i < count; i++)
        {
            var random = new MapGroundRandom(Seed + 1, i);
            words.Clear();
            int Corner(ref MapGroundRandom choose) => choose.Below(4) == 0
                ? unchecked((int)choose.Next()) : choose.Below(65536) - 32768;
            int h00 = Corner(ref random), h10 = Corner(ref random), h01 = Corner(ref random), h11 = Corner(ref random);
            float fx = Single(ref random), fz = Single(ref random);
            Canonical(words, MapLegacyBilinear.Evaluate(h00, h10, h01, h11, fx, fz));
            var input = MapGroundCase.Make(MapGroundTheme.Legacy, i % 2000);
            LegacyRecipe(input, ref random);
            MapSurfacePatch patch = MapSurfacePatchCodec.Decode(input.Wire(), input.Key);
            long x = input.SlotX * 64 + input.MinX + random.Below(input.Width + 2) - 1;
            long z = input.SlotZ * 64 + input.MinZ + random.Below(input.Depth + 2) - 1;
            var world = new MapExactXz(new(x * 256 + random.Below(257), 256), new MapExactValue(z * 256 + random.Below(257), 256).Negate());
            MapSurfaceRef surface = random.Chance(20) ? input.Surface with { Id = "other" } : input.Surface;
            try { Canonical(words, MapLegacyBilinear.HeightMetres(surface, patch, world)); }
            catch (ArgumentException) { words.Add("argument"); }
            catch (ArithmeticException) { words.Add("overflow"); }
            group.Add(words.Digest());
        }
        return group.Row("legacy", count);
    }

    // Heights at the ends of the 16 bit range, and a surface that is not quite the old tile one.
    private static void LegacyRecipe(MapGroundCase input, ref MapGroundRandom random)
    {
        if (random.Chance(4))
            for (int i = 0; i < input.Heights.Length; i++)
                input.Heights[i] = random.Below(16) switch
                {
                    0 => short.MinValue,
                    1 => short.MaxValue,
                    2 => short.MinValue - 1,
                    3 => short.MaxValue + 1,
                    _ => random.Below(65536) - 32768,
                };
        if (!random.Chance(8)) return;
        switch (random.Below(5))
        {
            case 0: input.Policy = 0; break;
            case 1: input.Rows = 0; break;
            case 2: input.CellTop = 2; break;
            case 3: input.HeightBottom = 1; break;
            default: input.Datum = 1; break;
        }
    }

    internal static string Tables(int count, MapGroundWords words)
    {
        var group = new MapGroundGroup();
        Span<MapLatticeTriangle> triangles = stackalloc MapLatticeTriangle[4];
        Span<int> segments = stackalloc int[4];
        for (int i = 0; i < count; i++)
        {
            var random = new MapGroundRandom(Seed + 2, i);
            words.Clear();
            var cut = (MapOverlayCut)(i % 5);
            byte rotation = (byte)(i / 5 % 5);
            var topology = (MapCellTopology)(i / 25 % 4);
            int Corner(ref MapGroundRandom choose) => choose.Below(4) == 0
                ? unchecked((int)choose.Next()) : choose.Below(3);
            int sw = Corner(ref random), se = Corner(ref random), nw = Corner(ref random), ne = Corner(ref random);
            triangles.Clear();
            MapDocumentException? refused = null;
            bool split = false;
            try { split = MapSurfaceTopology.SplitSwNe(sw, se, nw, ne, cut, rotation, topology); }
            catch (MapDocumentException error) { refused = error; }
            if (refused is null) words.Add(split ? 1 : 0);
            else words.Add(MapGroundTraceRow.Refused(refused));
            int made = MapSurfaceTopology.Triangulate(cut, rotation, split, triangles);
            words.Add(made);
            for (int edge = 0; edge < 4; edge++) segments[edge] = random.Below(2) == 0 ? 0 : random.Below(65);
            foreach (MapLatticeTriangle triangle in triangles[..made])
            {
                words.Add((long)triangle.A);
                words.Add((long)triangle.B);
                words.Add((long)triangle.C);
                words.Add(triangle.Overlay ? 1 : 0);
                words.Add(MapSubdividedTriangle.CountChildren(triangle, segments));
            }
            group.Add(words.Digest(), refused?.Reason);
        }
        return group.Row("tables", count);
    }
}
