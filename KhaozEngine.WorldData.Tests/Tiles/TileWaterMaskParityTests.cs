using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_mask_mode;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares native mask cuts with the live TileWaterBodies, and replays the mask steps.</summary>
public sealed unsafe class TileWaterMaskParityTests
{
    private readonly record struct Cut(TileRect[] Rectangles, (uint Offset, uint Count)[] Bodies);

    [NativeFact]
    public void DiagonalOnlyContactLeavesTwoBodies()
    {
        var mask = new bool[4, 5];
        (mask[1, 0], mask[1, 1], mask[2, 2], mask[3, 2]) = (true, true, true, true);
        Cut apart = Compare(mask, KHAOZ_TILES_MASK_COMPONENTS);
        Assert.Equal((TileRect[])[new(1, 0, 1, 2), new(2, 2, 2, 1)], apart.Rectangles);
        Assert.Equal([(0u, 1u), (1u, 1u)], apart.Bodies);

        (mask[1, 2], mask[2, 2], mask[3, 2]) = (true, false, false);
        Cut joined = Compare(mask, KHAOZ_TILES_MASK_COMPONENTS);
        Assert.Equal((TileRect[])[new(1, 0, 1, 3)], joined.Rectangles);
        Assert.Equal([(0u, 1u)], joined.Bodies);
    }

    [NativeFact]
    public void MasksFollowTheLiveCutsAtEveryShapeAndDensity()
    {
        // Every mask of up to four by three cells, then seeded ones up to a whole region.
        for (int width = 0; width <= 4; width++)
            for (int height = 0; height <= 3; height++)
                for (int bits = 0; bits < 1 << (width * height); bits++)
                    CompareBoth(width, height, cell => (bits >> cell & 1) != 0);

        var random = new Random(20260819);
        foreach ((int width, int height) in ((int, int)[])[(64, 64), (9, 40), (40, 9), (1, 64), (64, 1)])
            foreach (double density in (double[])[0.1, 0.35, 0.5, 0.6, 0.75, 0.95])
            {
                Cut bodies = CompareBoth(width, height, _ => random.NextDouble() < density);
                if (width == height) Assert.InRange(bodies.Bodies.Length, 1, bodies.Rectangles.Length - 1);
            }
    }

    private static Cut CompareBoth(int width, int height, Func<int, bool> covered)
    {
        var mask = new bool[width, height];
        for (int cell = 0; cell < width * height; cell++) mask[cell % width, cell / width] = covered(cell);
        Compare(mask, KHAOZ_TILES_MASK_RECTANGLES);
        return Compare(mask, KHAOZ_TILES_MASK_COMPONENTS);
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        using var payload = new BinaryReader(new MemoryStream(command.Payload));
        Assert.Equal(WaterMaskOracle.CoverOperation, payload.ReadInt32());
        TileRow[][] masks = TileMapParityTests.Many(payload, () =>
        {
            var mask = new bool[payload.ReadInt32(), payload.ReadInt32()];
            for (int z = 0; z < mask.GetLength(1); z++)
                for (int x = 0; x < mask.GetLength(0); x++) mask[x, z] = payload.ReadUInt32() != 0;
            return (TileRow[])[.. Rows(Compare(mask, KHAOZ_TILES_MASK_RECTANGLES)), .. Rows(Compare(mask, KHAOZ_TILES_MASK_COMPONENTS))];
        });
        Assert.Equal(payload.BaseStream.Length, payload.BaseStream.Position);
        return TileOracleTests.AssertRows(command, [.. masks.SelectMany(rows => rows)]);
    }

    private static IEnumerable<TileRow> Rows(Cut cut) =>
    [
        new(1, TileFieldType.U32, (uint)cut.Rectangles.Length),
        .. cut.Rectangles.SelectMany(rect => (TileRow[])
        [
            new(2, TileFieldType.I32, (uint)rect.X), new(3, TileFieldType.I32, (uint)rect.Z),
            new(4, TileFieldType.I32, (uint)rect.Width), new(5, TileFieldType.I32, (uint)rect.Height),
        ]),
        new(6, TileFieldType.U32, (uint)cut.Bodies.Length),
        .. cut.Bodies.SelectMany(body => (TileRow[])[new(7, TileFieldType.U32, body.Offset), new(8, TileFieldType.U32, body.Count)]),
    ];

    /// <summary>Sizes and fills through the export, and compares the result with the live cut.</summary>
    private static Cut Compare(bool[,] mask, khaoz_tiles_mask_mode mode)
    {
        int status = Fill(mask, mode, [], [], out var sizes);
        Assert.Equal((int)(sizes.rectangles_required == 0 ? KHAOZ_OK : KHAOZ_ERROR_INSUFFICIENT_CAPACITY), status);
        var bodies = new khaoz_tiles_water_body[sizes.bodies_required];
        var rectangles = new khaoz_tiles_water_rectangle[sizes.rectangles_required];
        Assert.Equal((int)KHAOZ_OK, Fill(mask, mode, bodies, rectangles, out var counts));
        Assert.Equal((bodies.Length, rectangles.Length), ((int)counts.bodies_written, (int)counts.rectangles_written));
        Assert.All(bodies, body => Assert.Equal((0f, 0), (body.surface_y_metres, body.has_surface)));

        var cut = new Cut([.. rectangles.Select(rect => new TileRect(rect.x, rect.z, rect.width, rect.height))],
            [.. bodies.Select(body => (body.rectangle_offset, body.rectangle_count))]);
        bool grouped = mode == KHAOZ_TILES_MASK_COMPONENTS;
        var live = grouped ? TileWaterBodies.Components(mask) : [TileWaterBodies.Rectangles(mask)];
        Assert.Equal(live.SelectMany(body => body), cut.Rectangles);
        var spans = new List<(uint, uint)>();
        uint offset = 0;
        foreach (var body in live)
        {
            if (grouped) spans.Add((offset, (uint)body.Count));
            offset += (uint)body.Count;
        }
        Assert.Equal(spans, cut.Bodies);
        return cut;
    }

    private static int Fill(bool[,] mask, khaoz_tiles_mask_mode mode, khaoz_tiles_water_body[] bodies,
        khaoz_tiles_water_rectangle[] rectangles, out khaoz_tiles_water_counts counts)
    {
        int width = mask.GetLength(0), height = mask.GetLength(1);
        var cells = new byte[width * height];
        for (int cell = 0; cell < cells.Length; cell++) cells[cell] = mask[cell % width, cell / width] ? (byte)1 : (byte)0;
        fixed (byte* cellRows = cells)
        fixed (khaoz_tiles_water_body* bodyRows = bodies)
        fixed (khaoz_tiles_water_rectangle* rectangleRows = rectangles)
        fixed (khaoz_tiles_water_counts* sizes = &counts)
        {
            var desc = new khaoz_tiles_mask_desc
            {
                byte_size = (uint)sizeof(khaoz_tiles_mask_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                cells = cellRows, cell_count = (uint)cells.Length, width = width, height = height,
            };
            var buffers = new khaoz_tiles_water_buffers
            {
                bodies = bodyRows, body_capacity = (uint)bodies.Length,
                rectangles = rectangleRows, rectangle_capacity = (uint)rectangles.Length,
            };
            khaoz_tiles_refusal refusal;
            int status = khaoz_tiles_water_mask_rectangles(&desc, (byte)mode, &buffers, sizes, &refusal);
            Assert.Equal(0, refusal.present);
            return status;
        }
    }
}
