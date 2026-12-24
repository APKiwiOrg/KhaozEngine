using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.GroundChannelOracle;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays the Height and Ground channel steps by reading each corner and cell from the live document.</summary>
internal static class TileGroundChannelRows
{
    private static readonly string[] SampleNames =
        ["height_cm", "height_metres", "has_owner", "owner.rx", "owner.rz", "source_plane", "source_cm", "authored"];

    private static readonly string[] CornerNames =
    [
        .. SampleNames.Select(name => "legacy." + name), .. SampleNames.Select(name => "strict." + name), "availability",
        .. Enumerable.Range(0, 4).SelectMany(i => (string[])[$"inspected{i}.rx", $"inspected{i}.rz"]),
        "inspected_count", "blocking_owner.rx", "blocking_owner.rz",
    ];

    private static readonly string[] CellNames =
    [
        "underlay", "overlay", "settings", "authored_shape", "raw_rotation", "effective_cut", "split_sw_ne", "drawable",
        "triangle_offset", "triangle_count",
    ];

    private static readonly string[] TriangleNames =
    [
        .. "abc".SelectMany(vertex => (string[])[$"{vertex}.label", $"{vertex}.x", $"{vertex}.y", $"{vertex}.z"]),
        "overlay", "source.x", "source.z", "source.plane", "ordinal",
    ];

    private static readonly (int West, int South)[] Candidates = [(0, 0), (1, 0), (0, 1), (1, 1)];

    internal static TileRowFrame Replay(TileCommand command)
    {
        if (Environment.GetEnvironmentVariable("KETT_ROWS") is { Length: > 0 } folder) Write(folder, command.Step, GroundChannelOracle.Read(command));
        var rows = new List<TileRow>();
        foreach (var world in ReadWorlds(command, out int queries))
        {
            var live = Load(world);
            for (int at = queries; at < command.Payload.Length / sizeof(uint); at += QueryWords)
            {
                ReadQuery(command, at, out var key, out int plane);
                var region = new RegionCoord(key.Rx, key.Rz);
                rows.AddRange(Frame(command.Step, command.Word(0) == BuildHeight ? Heights(live, region, plane) : Ground(live, region, plane)));
            }
        }
        return TileOracleTests.AssertRows(command, [.. rows]);
    }

    private static TileWorldDocument Load(CellsOracle.Cells world)
    {
        var document = new TileWorldDocument();
        TileCellsParityTests.Apply(document, world);
        foreach (var key in world.Heights.Unloaded) document.UnloadedRegionHashes.Add(new(key.Rx, key.Rz), "AbC");
        return document;
    }

    private static Channel Heights(TileWorldDocument live, RegionCoord region, int plane) =>
        new(region.OriginX, region.OriginZ, live.TileSize, [.. Enumerable.Range(0, HeightStride * HeightStride).Select(i => Corner(live,
            new(region.OriginX + i % HeightStride - HeightHalo, region.OriginZ + i / HeightStride - HeightHalo, plane)))], null);

    private static TileRow[] Corner(TileWorldDocument live, TileCoord tile)
    {
        (int x, int z, int plane) = tile;
        var inspected = new RegionCoord[Candidates.Length];
        bool found = live.TryReadCornerHeight(x, z, plane, inspected, out int count, out var value, out var missing);
        bool authored = live.IsCornerHeightAuthored(x, z, plane);
        return
        [
            .. Sample(live, 10, live.CornerHeight(x, z, plane), Source(tile, key => live.GetRegion(key) is not null), authored ? plane : 0, authored),
            .. Sample(live, 20, value.Height, found ? Source(tile, key => key == value.Owner) : null, value.SourcePlane,
                found && live.GetRegion(value.Owner)!.Planes[plane].Heights is not null),
            new(30, TileFieldType.U8, found ? 2u : live.UnloadedRegionHashes.ContainsKey(missing) ? 1u : 0u),
            .. inspected.SelectMany((key, i) => Key(31, i < count ? key : default)),
            new(33, TileFieldType.U8, (uint)count),
            .. Key(34, found ? default : missing),
        ];
    }

    /// <summary>The corner that supplies a height. The live reads name the region at most, so this repeats their search order.</summary>
    private static TileCoord? Source(TileCoord tile, Func<RegionCoord, bool> supplies)
    {
        foreach (var (west, south) in Candidates)
        {
            var next = new TileCoord(tile.X - west, tile.Z - south, tile.Plane);
            if (supplies(next.Region)) return next;
        }
        return null;
    }

    private static TileRow[] Sample(TileWorldDocument live, uint first, float metres, TileCoord? source, int sourcePlane, bool authored)
    {
        short stored = source is { } at
            ? live.GetRegion(at.Region)!.Planes[sourcePlane].Heights?[TilePlaneData.Index(at.LocalX, at.LocalZ)] ?? 0 : (short)0;
        return
        [
            new(first, TileFieldType.I16, (ushort)(short)MathF.Round(metres * 100f)), TileRow.Float(first + 1, metres),
            Flag(first + 2, source is not null), .. Key(first + 3, source?.Region ?? default),
            new(first + 5, TileFieldType.I32, (uint)sourcePlane), new(first + 6, TileFieldType.I16, (ushort)stored), Flag(first + 7, authored),
        ];
    }

    private static TileRow[] Key(uint first, RegionCoord key) =>
        [new(first, TileFieldType.I32, (uint)key.Rx), new(first + 1, TileFieldType.I32, (uint)key.Rz)];

    private static TileRow Flag(uint id, bool value) => new(id, TileFieldType.Bool, value ? 1u : 0u);

    private static Channel Ground(TileWorldDocument live, RegionCoord region, int plane)
    {
        var grid = new TileRow[GroundStride * GroundStride][];
        var triangles = new List<TileRow[]>();
        var cut = new TileLatticeTriangle[TileTriangulation.MaxTriangles];
        for (int i = 0; i < grid.Length; i++)
        {
            long east = (long)region.OriginX + i % GroundStride - GroundHalo, north = (long)region.OriginZ + i / GroundStride - GroundHalo;
            int x = (int)east, z = (int)north;
            if (x != east || z != north)
            {
                grid[i] = CellRow(0, 0, default, false, 0);
                continue;
            }
            bool drawn = TileGroundTriangles.TryDescribe(live, x, z, plane, out var cell, cut);
            grid[i] = CellRow(live.GetUnderlay(x, z, plane), (int)live.GetSettings(x, z, plane),
                new((int)live.GetOverlayShape(x, z, plane), live.GetOverlayRotation(x, z, plane), live.GetOverlay(x, z, plane),
                    (int)cell.Cut, cell.SplitSwNe, cell.TriangleCount), drawn, triangles.Count);
            for (int ordinal = 0; ordinal < cell.TriangleCount; ordinal++)
            {
                var triangle = cut[ordinal];
                triangles.Add(TriangleRow(new((CellsOracle.Point)triangle.A, (CellsOracle.Point)triangle.B, (CellsOracle.Point)triangle.C, triangle.Overlay),
                    At(triangle.A), At(triangle.B), At(triangle.C), x, z, plane, ordinal));
            }

            CellsOracle.Position At(TileLatticePoint point)
            {
                Vector3 at = TileGroundTriangles.LatticePosition(live, x, z, plane, point, region.OriginX, region.OriginZ);
                return new(at.X, at.Y, at.Z);
            }
        }
        return new(region.OriginX, region.OriginZ, live.TileSize, grid, [.. triangles]);
    }

    /// <summary>Every row of a step as text, one table for each kind of row, for compare-tile-rows.py.</summary>
    private static void Write(string folder, uint step, Channel[] answers)
    {
        if (answers[0].Triangles is null)
        {
            Table("corners", CornerNames, (HeightStride, HeightHalo), answer => answer.Grid.Select((row, place) => (place, row)));
            return;
        }
        Table("cells", CellNames, (GroundStride, GroundHalo), answer => answer.Grid.Select((row, place) => (place, row)));
        Table("triangles", TriangleNames, (GroundStride, GroundHalo), answer => answer.Grid.SelectMany((cell, place) =>
            answer.Triangles!.Skip((int)cell[Offset].Bits).Take((int)cell[Count].Bits).Select(row => (place, row))));

        void Table(string name, string[] columns, (int Stride, int Halo) grid, Func<Channel, IEnumerable<(int Place, TileRow[] Row)>> rows)
        {
            using var file = new StreamWriter(Path.Combine(folder, $"{step}-{name}.managed.tsv")) { NewLine = "\n" };
            file.WriteLine(string.Join('\t', (string[])["answer", "x", "z", .. columns]));
            for (int answer = 0; answer < answers.Length; answer++)
                foreach (var (place, row) in rows(answers[answer]))
                    file.WriteLine(string.Join('\t', (string[])[Text(answer), Text(place % grid.Stride - grid.Halo), Text(place / grid.Stride - grid.Halo), .. row.Select(Spelled)]));
        }

        static string Spelled(TileRow field) => field.Type switch
        {
            TileFieldType.F32 => $"0x{field.Bits:x8}",
            TileFieldType.I16 => Text((short)field.Bits),
            TileFieldType.I32 => Text((int)field.Bits),
            _ => Text((long)field.Bits),
        };

        static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
