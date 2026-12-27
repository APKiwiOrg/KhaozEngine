using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares the native water reads with the live TileWaterBodies, and replays the water steps.</summary>
public sealed unsafe class TileWaterParityTests
{
    internal readonly record struct Water(TileRect[] Rectangles, khaoz_tiles_water_body[] Bodies);

    [NativeFact]
    public void BodiesFollowTheLiveCollectionAcrossSeamsAndPlanes()
    {
        var random = new Random(20261223);
        var catalogs = Edited(new(), [new(4, 4, 1), new(5, 9, 1), new(6, 4, 0), new(9, 9, 0), new(8, 8, 65537)]);
        var document = new TileWorldDocument { PlaneCount = 2, PlaneHeight = 2.55f, TileSize = 1.3f };
        using var lifetime = TileVersionReads.Open(document);
        RegionCoord[] keys = [new(-1, -1), new(0, -1), new(-1, 0), new(0, 0)];
        foreach (var key in keys)
            for (int plane = 0; plane < 2; plane++)
            {
                var ground = document.GetOrCreateRegion(key).Planes[plane];
                ground.Underlay = Layer(() => (ushort)(random.Next(2) == 0 ? 4 : random.Next(10)));
                ground.Overlay = Layer(() => (ushort)random.Next(6));
                ground.Settings = Layer(() => (byte)(random.Next(8) == 0 ? TileSettings.NoDraw : TileSettings.Blocked));
                if (plane == 0 || key.Rx != key.Rz) ground.Heights = Layer(() => (short)random.Next(short.MinValue, short.MaxValue + 1));
            }

        using var read = Read(document, catalogs);
        foreach (var key in (RegionCoord[])[.. keys, new(1, 0)])
            for (int plane = 0; plane < 2; plane++)
            {
                var water = Collect(read, document, catalogs, key, plane, out _);
                if (keys.Contains(key)) Assert.InRange(water.Bodies.Length, 100, water.Rectangles.Length - 1);
                else Assert.Empty(water.Bodies);
            }
        for (int z = -TileRegion.Size - 1; z <= 1; z++)
            for (int x = -TileRegion.Size - 1; x <= 1; x++) IsWater(read, document, catalogs, new(x, z, 0), out _);

        static TileLayer<T> Layer<T>(Func<T> next) where T : unmanaged, IEquatable<T> => [.. Enumerable.Range(0, TileRegion.TileCount).Select(_ => next())];
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        int queries = 1;
        var scenes = WaterOracle.Scenes(command, ref queries);
        var catalogs = new TileWorldCatalogs();
        return TileWorldReplay.Run(command, scenes, Apply, Answer, () => catalogs);

        void Apply(TileWorldDocument document, WaterOracle.Scene scene)
        {
            document.UnloadedRegionHashes.Clear();
            TileCellsParityTests.Apply(document, scene.World);
            foreach (var key in scene.Unloaded) document.UnloadedRegionHashes.Add(new(key.Rx, key.Rz), "AbC");
            catalogs = Edited(catalogs, scene.Materials);
        }

        List<TileRow[]> Answer(in TileVersionHold read, TileWorldDocument? live)
        {
            var rows = new List<TileRow[]>();
            for (int at = queries; at < command.Payload.Length / sizeof(uint);)
            {
                int x = LatticeOracle.Next(command, ref at), z = LatticeOracle.Next(command, ref at), plane = LatticeOracle.Next(command, ref at);
                TileRow[] answer;
                khaoz_tiles_product_outcome outcome;
                if (command.Word(0) == WaterOracle.TileOperation)
                    answer = [new(1, TileFieldType.Bool, IsWater(read, live, catalogs, new(x, z, plane), out outcome) ? 1u : 0u)];
                else
                    answer = [.. Rows(Collect(read, live, catalogs, new(x, z), plane, out outcome))];
                rows.Add(TileProductOutcome.Read(outcome).ToException() is { } error ? TileOutcomeRows.Failure(error) : answer);
            }
            return rows;
        }
    }

    internal static IEnumerable<TileRow> Rows(Water water) =>
    [
        new(1, TileFieldType.U32, (uint)water.Rectangles.Length),
        .. water.Rectangles.SelectMany(rect => (TileRow[])
        [
            new(2, TileFieldType.I32, (uint)rect.X), new(3, TileFieldType.I32, (uint)rect.Z),
            new(4, TileFieldType.I32, (uint)rect.Width), new(5, TileFieldType.I32, (uint)rect.Height),
        ]),
        new(6, TileFieldType.U32, (uint)water.Bodies.Length),
        .. water.Bodies.SelectMany(body => (TileRow[])
        [
            new(7, TileFieldType.U32, body.rectangle_offset), new(8, TileFieldType.U32, body.rectangle_count),
            TileRow.Float(9, body.surface_y_metres),
        ]),
    ];

    /// <summary>Catalogs that already list these keys in this order stay, so that their edit is a live one.</summary>
    private static TileWorldCatalogs Edited(TileWorldCatalogs catalogs, WaterOracle.Material[] rows)
    {
        if (!catalogs.Materials.Keys.SequenceEqual(rows.Select(row => (ushort)row.Key)))
            catalogs = TileWorldCatalogs.LoadJson(JsonSerializer.Serialize(new
            {
                materials = rows.Select(row => new { id = row.Key, name = "water", color = "#ffffff" }),
                archetypes = Array.Empty<object>(),
            }), "water");
        foreach (var (key, id, kind) in rows)
            (catalogs.Materials[(ushort)key].Id, catalogs.Materials[(ushort)key].Kind) = ((ushort)id, (GroundMaterialKind)kind);
        return catalogs;
    }

    internal static bool IsWater(in TileVersionHold read, TileWorldDocument? live, TileWorldCatalogs catalogs, TileCoord tile,
        out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        byte water;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_is_water(lease, &context, new() { x = tile.X, z = tile.Z, plane = tile.Plane }, &water, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        bool wet = water != 0;
        if (live is not null)
            TileCellsParityTests.AssertLive(
                () => Assert.Equal(TileWaterBodies.IsWater(live, catalogs, tile.X, tile.Z, tile.Plane), wet), failure);
        return wet;
    }

    /// <summary>Sizes and fills on one lease, and compares with the live collection unless there is no document.</summary>
    internal static Water Collect(in TileVersionHold read, TileWorldDocument? live, TileWorldCatalogs catalogs, RegionCoord region, int plane,
        out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        int status = Fill(lease, context, region, plane, [], [], out var sizes, out _, out var refusal);
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) TileNativeRefusal.ThrowIfFailed(status, refusal);
        var bodies = new khaoz_tiles_water_body[sizes.bodies_required];
        var rectangles = new khaoz_tiles_water_rectangle[sizes.rectangles_required];
        status = Fill(lease, context, region, plane, bodies, rectangles, out var counts, out var failure, out refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        Assert.Equal((bodies.Length, rectangles.Length), ((int)counts.bodies_written, (int)counts.rectangles_written));
        Assert.All(bodies, body => Assert.Equal(1, body.has_surface));
        outcome = failure;
        var water = new Water([.. rectangles.Select(rect => new TileRect(rect.x, rect.z, rect.width, rect.height))], bodies);
        if (live is not null)
            TileCellsParityTests.AssertLive(() => AssertBodies(TileWaterBodies.Collect(live, catalogs, region, plane), water), failure);
        return water;
    }

    private static void AssertBodies(IReadOnlyList<TileWaterBody> live, Water water)
    {
        Assert.Equal(live.SelectMany(body => body.Rects), water.Rectangles);
        Assert.Equal(live.Count, water.Bodies.Length);
        uint offset = 0;
        foreach (var (expected, body) in live.Zip(water.Bodies))
        {
            Assert.Equal((offset, (uint)expected.Rects.Count), (body.rectangle_offset, body.rectangle_count));
            Assert.Equal(BitConverter.SingleToUInt32Bits(expected.SurfaceY), BitConverter.SingleToUInt32Bits(body.surface_y_metres));
            offset += body.rectangle_count;
        }
    }

    internal static int Fill(ulong lease, khaoz_tiles_read_context context, RegionCoord region, int plane, khaoz_tiles_water_body[] bodies,
        khaoz_tiles_water_rectangle[] rectangles, out khaoz_tiles_water_counts counts, out khaoz_tiles_product_outcome outcome,
        out khaoz_tiles_refusal refusal)
    {
        fixed (khaoz_tiles_water_body* bodyRows = bodies)
        fixed (khaoz_tiles_water_rectangle* rectangleRows = rectangles)
        fixed (khaoz_tiles_water_counts* sizes = &counts)
        fixed (khaoz_tiles_product_outcome* failure = &outcome)
        fixed (khaoz_tiles_refusal* denial = &refusal)
        {
            var buffers = new khaoz_tiles_water_buffers
            {
                bodies = bodyRows, body_capacity = (uint)bodies.Length,
                rectangles = rectangleRows, rectangle_capacity = (uint)rectangles.Length,
            };
            return khaoz_tiles_read_water(lease, &context, new() { rx = region.Rx, rz = region.Rz }, plane, &buffers, sizes, failure, denial);
        }
    }
}
