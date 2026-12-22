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
using static KhaozEngine.Native.Interop.khaoz_tiles_corner_availability;
using static KhaozEngine.Native.Interop.khaoz_tiles_corner_mode;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares the native corner and bilinear reads with the live document, and replays the lattice steps.</summary>
public sealed unsafe class TileLatticeParityTests
{
    [NativeFact]
    public void StrictOwnerStopsAtKnownUnloaded()
    {
        RegionCoord owner = new(2, 1), last = RegionCoord.Of(int.MaxValue, 70);
        TileCoord seam = new(128, 70, 0), least = new(int.MinValue, 70, 0);
        var document = new TileWorldDocument();
        using var mirror = document.NativeMirror;
        document.GetOrCreateRegion(owner);
        Fill(document, new(1, 1), 500);
        Fill(document, last, 700);

        using var resident = Read(document, null);
        var control = Compare(resident, document, strict: true, seam);
        Assert.Equal((byte)KHAOZ_TILES_CORNER_AVAILABLE, control.availability);
        Assert.Equal([owner], Inspected(control));
        Assert.Equal(0, control.strict.height_cm);
        Assert.Equal(0, control.strict.authored);

        document.DetachRegion(owner);
        document.UnloadedRegionHashes.Add(owner, "AbC");
        using var unloaded = Read(document, null);
        var blocked = Compare(unloaded, document, strict: true, seam);
        Assert.Equal((byte)KHAOZ_TILES_CORNER_KNOWN_UNLOADED, blocked.availability);
        Assert.Equal([owner], Inspected(blocked));
        Assert.Equal(owner, Key(blocked.blocking_owner));
        Assert.Equal(500, Compare(unloaded, document, strict: false, seam).legacy.height_cm);

        var missing = Compare(unloaded, document, strict: true, least);
        Assert.Equal((byte)KHAOZ_TILES_CORNER_MISSING, missing.availability);
        Assert.Equal([least.Region], Inspected(missing));
        Assert.Equal(least.Region, Key(missing.blocking_owner));
        Assert.Equal(last, Key(Compare(unloaded, document, strict: false, least).legacy.owner));
    }

    [NativeFact]
    public void HeightsFollowTheLiveReadPastTheLattice()
    {
        var document = new TileWorldDocument { PlaneCount = 2, TileSize = 1.3f };
        using var mirror = document.NativeMirror;
        Fill(document, default, 40);
        Fill(document, RegionCoord.Of(int.MaxValue, 0), 700);
        Fill(document, RegionCoord.Of(int.MinValue, 0), 900);
        short[] heights = document.GetRegion(default)!.Planes[0].Heights!;
        for (int i = 0; i < heights.Length; i++) heights[i] = (short)(i * 37 % 991 - 400);

        using var read = Read(document, null);
        float[] positions = [float.NaN, float.PositiveInfinity, float.NegativeInfinity, 4e9f, -4e9f, -0.0f, -0.3f, 1.7f, 40.9f, 83.1f];
        foreach (float x in positions)
            foreach (float z in positions)
                for (int plane = 0; plane < 2; plane++)
                    Compare(read, document, x, z, plane);
        Compare(read, document, 0f, 0f, -1);
        Compare(read, document, float.NaN, 0f, 2);
    }

    /// <summary>Answers every query against the live document at once, then again on each world after the later ones are published.</summary>
    internal static TileRowFrame Replay(TileCommand command)
    {
        int queries = 1;
        var worlds = LatticeOracle.Worlds(command, ref queries);
        var rows = new List<TileRow>[worlds.Length];
        var document = new TileWorldDocument();
        using var mirror = document.NativeMirror;
        Publish(0);
        return TileOracleTests.AssertRows(command, [.. rows.SelectMany(world => world)]);

        void Publish(int world)
        {
            if (world == worlds.Length) return;
            Apply(document, worlds[world]);
            using var read = Read(document, null);
            Assert.NotEmpty(Answer(read, command, queries, document));
            Publish(world + 1);
            rows[world] = Answer(read, command, queries, live: null);
        }
    }

    private static List<TileRow> Answer(in TileNativeRead read, TileCommand command, int at, TileWorldDocument? live)
    {
        var rows = new List<TileRow>();
        while (at < command.Payload.Length / sizeof(uint))
        {
            switch (command.Word(0))
            {
                case LatticeOracle.CornerOperation:
                    bool strict = LatticeOracle.Next(command, ref at) == LatticeOracle.Strict;
                    int x = LatticeOracle.Next(command, ref at), z = LatticeOracle.Next(command, ref at);
                    var corner = Compare(read, live, strict, new(x, z, LatticeOracle.Next(command, ref at)), out var missed);
                    rows.AddRange(Failure(missed) ?? CornerRows(corner, strict));
                    break;
                case LatticeOracle.HeightOperation:
                    float worldX = LatticeOracle.Real(command, ref at), worldZ = LatticeOracle.Real(command, ref at);
                    float? metres = Compare(read, live, worldX, worldZ, LatticeOracle.Next(command, ref at), out var failed);
                    rows.AddRange(Failure(failed) ?? [TileRow.Float(1, metres.GetValueOrDefault()) with { Present = metres.HasValue }]);
                    break;
                default:
                    throw new InvalidDataException($"Unknown lattice operation {command.Word(0)}.");
            }
        }
        return rows;
    }

    private static TileRow[]? Failure(khaoz_tiles_product_outcome outcome) =>
        TileProductOutcome.Read(outcome).ToException() is { } error ? TileOutcomeRows.Failure(error) : null;

    private static TileRow[] CornerRows(khaoz_tiles_corner_result corner, bool strict)
    {
        bool found = corner.availability == (byte)KHAOZ_TILES_CORNER_AVAILABLE;
        if (!strict) return Sample(corner.legacy, true);
        return
        [
            .. Sample(corner.strict, found),
            new(8, TileFieldType.U8, corner.availability), new(9, TileFieldType.U8, corner.inspected_count),
            .. Inspected(corner).SelectMany(key => (TileRow[])[Signed(10, key.Rx, true), Signed(11, key.Rz, true)]),
            Signed(12, corner.blocking_owner.rx, !found), Signed(13, corner.blocking_owner.rz, !found),
        ];
    }

    private static TileRow[] Sample(khaoz_tiles_corner_sample sample, bool available)
    {
        bool owned = sample.has_owner != 0;
        return
        [
            new(1, TileFieldType.I16, (ushort)sample.height_cm, Present: available),
            TileRow.Float(2, sample.height_metres) with { Present = available },
            Signed(3, sample.owner.rx, owned), Signed(4, sample.owner.rz, owned), Signed(5, sample.source_plane, owned),
            new(6, TileFieldType.I16, (ushort)sample.source_cm, Present: owned),
            new(7, TileFieldType.Bool, sample.authored, Present: owned),
        ];
    }

    private static TileRow Signed(uint id, int value, bool present) => new(id, TileFieldType.I32, (uint)value, Present: present);

    private static khaoz_tiles_corner_result Compare(in TileNativeRead read, TileWorldDocument live, bool strict, TileCoord tile)
    {
        var corner = Compare(read, live, strict, tile, out var outcome);
        Assert.Equal(0, outcome.kind);
        return corner;
    }

    private static khaoz_tiles_corner_result Compare(in TileNativeRead read, TileWorldDocument? live, bool strict, TileCoord tile,
        out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        khaoz_tiles_corner_result corner;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_read_corner(lease, &context, new() { x = tile.X, z = tile.Z, plane = tile.Plane },
            (byte)(strict ? KHAOZ_TILES_CORNER_STRICT : KHAOZ_TILES_CORNER_LEGACY), &corner, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        if (live is null) return corner;
        if (failure.kind != 0) AssertSameFailure(() => LiveCorner(live, strict, tile, default), failure);
        else LiveCorner(live, strict, tile, corner);
        return corner;
    }

    private static void LiveCorner(TileWorldDocument live, bool strict, TileCoord tile, khaoz_tiles_corner_result corner)
    {
        if (!strict)
        {
            Assert.Equal(live.CornerHeightCm(tile.X, tile.Z, tile.Plane), corner.legacy.height_cm);
            AssertBits(live.CornerHeight(tile.X, tile.Z, tile.Plane), corner.legacy.height_metres);
            Assert.Equal(live.IsCornerHeightAuthored(tile.X, tile.Z, tile.Plane), corner.legacy.authored != 0);
            return;
        }
        var inspected = new RegionCoord[4];
        bool found = live.TryReadCornerHeight(tile.X, tile.Z, tile.Plane, inspected, out int count, out var value, out var missing);
        Assert.Equal(inspected[..count], Inspected(corner));
        Assert.Equal(found, corner.availability == (byte)KHAOZ_TILES_CORNER_AVAILABLE);
        Assert.Equal(found, corner.strict.has_owner != 0);
        Assert.Equal(!found && live.UnloadedRegionHashes.ContainsKey(missing), corner.availability == (byte)KHAOZ_TILES_CORNER_KNOWN_UNLOADED);
        Assert.Equal(found ? default : missing, Key(corner.blocking_owner));
        AssertBits(value.Height, corner.strict.height_metres);
        Assert.Equal(value.Owner, Key(corner.strict.owner));
        Assert.Equal(value.SourcePlane, corner.strict.source_plane);
    }

    private static void Compare(in TileNativeRead read, TileWorldDocument live, float x, float z, int plane) =>
        Compare(read, live, x, z, plane, out _);

    private static float? Compare(in TileNativeRead read, TileWorldDocument? live, float x, float z, int plane,
        out khaoz_tiles_product_outcome outcome)
    {
        ulong lease = read.ProductLease(out var context);
        var request = new khaoz_tiles_height_request
        {
            byte_size = (uint)sizeof(khaoz_tiles_height_request), abi_version = KHAOZ_NATIVE_ABI_VERSION,
            world_x = x, world_z = z, plane = plane,
        };
        khaoz_tiles_height_result height;
        khaoz_tiles_product_outcome failure;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_sample_bilinear(lease, &context, &request, &height, &failure, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        outcome = failure;
        if (live is not null && failure.kind != 0) AssertSameFailure(() => live.HeightAt(x, z, plane), failure);
        else if (live is not null) AssertBits(live.HeightAt(x, z, plane), height.height_metres);
        return height.found != 0 ? height.height_metres : null;
    }

    private static void AssertBits(float expected, float actual) =>
        Assert.Equal(TileRow.Float(0, expected).Bits, TileRow.Float(0, actual).Bits);

    private static RegionCoord[] Inspected(khaoz_tiles_corner_result corner)
    {
        var keys = new RegionCoord[corner.inspected_count];
        for (int i = 0; i < keys.Length; i++) keys[i] = Key(corner.inspected[i]);
        return keys;
    }

    private static RegionCoord Key(khaoz_tiles_region_coord key) => new(key.rx, key.rz);

    private static void Fill(TileWorldDocument document, RegionCoord key, short cm) =>
        Array.Fill(document.GetOrCreateRegion(key).Planes[0].Heights = new short[TileRegion.TileCount], cm);

    private static void Apply(TileWorldDocument document, LatticeOracle.World world)
    {
        foreach (var key in document.Regions.Keys.Except(world.Regions.Select(region => Key(region.Coord))).ToArray())
            Assert.True(document.DetachRegion(key));
        document.UnloadedRegionHashes.Clear();
        foreach (var region in world.Regions)
        {
            document.PlaneCount = region.Planes.Length;
            var planes = document.GetOrCreateRegion(Key(region.Coord)).Planes;
            Assert.Equal(region.Planes.Length, planes.Length);
            for (int i = 0; i < planes.Length; i++)
            {
                planes[i].Heights = region.Planes[i].Heights;
                planes[i].OverlayShape = region.Planes[i].ShapeLength < 0 ? null : new byte[region.Planes[i].ShapeLength];
            }
        }
        foreach (var key in world.Unloaded) document.UnloadedRegionHashes.Add(Key(key), "AbC");
        document.PlaneCount = world.PlaneCount;
        document.PlaneHeight = world.PlaneHeight;
        document.TileSize = world.TileSize;
    }

    private static RegionCoord Key(LatticeOracle.Key key) => new(key.Rx, key.Rz);
}
