using System;
using System.IO;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.TileWorld;

/// <summary>One borrowed native copy of a collision map. Later edits of the live map do not reach it.</summary>
internal readonly unsafe ref struct TileMapRead
{
    private readonly TileMapPublication? _publication;
    private readonly TileBorrow _borrow;

    internal TileMapRead(TileMapPublication publication, TileBorrow borrow)
    {
        _publication = publication;
        _borrow = borrow;
    }

    private TileMapPublication Current
    {
        get
        {
            if (_publication is null) throw new InvalidOperationException("No active map borrow.");
            ObjectDisposedException.ThrowIf(!_borrow.Active, typeof(TileMapRead));
            return _publication;
        }
    }

    internal ulong Generation => Current.Info.generation;
    /// <summary>The revision of the live map that this copy holds.</summary>
    internal ulong Revision => Current.Revision;
    internal bool SharesPublicationForTests(in TileMapRead other) => Current == other.Current;

    /// <summary>The raw lease and context for one native map call. Both are valid only while this borrow lasts.</summary>
    internal ulong Borrow(out khaoz_tiles_read_context context)
    {
        context = Current.Context;
        return _borrow.Token;
    }

    /// <summary>The native answer to <see cref="TileCollision.CanStand"/>, with the same exceptions.</summary>
    internal bool CanStand(TileCoord tile, int size)
    {
        ulong lease = Borrow(out var context);
        byte result;
        khaoz_tiles_product_outcome outcome;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_can_stand(lease, &context, Coord(tile), size, &result, &outcome, &refusal);
        return Answer(status, result, outcome, refusal);
    }

    /// <summary>The native answer to <see cref="TileCollision.CanStep"/>, with the same exceptions.</summary>
    internal bool CanStep(TileCoord tile, TileDirection direction, int size)
    {
        ulong lease = Borrow(out var context);
        byte result;
        khaoz_tiles_product_outcome outcome;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_can_step(lease, &context, Coord(tile), (byte)direction, size, &result, &outcome, &refusal);
        return Answer(status, result, outcome, refusal);
    }

    /// <summary>A detached managed map with the same planes, key order and flags.</summary>
    internal TileCollisionMap Copy()
    {
        ulong lease = Borrow(out var context);
        khaoz_tiles_map_buffers buffers = default;
        khaoz_tiles_map_counts counts;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_read_map(lease, &context, &buffers, &counts, &refusal);
        // An empty map has nothing to size, so its first call already succeeds.
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) TileNativeRefusal.ThrowIfFailed(status, refusal);
        var keys = new khaoz_tiles_region_coord[counts.keys_required];
        var flags = new ushort[counts.flags_required];
        fixed (khaoz_tiles_region_coord* keyRows = keys)
        fixed (ushort* flagRows = flags)
        {
            buffers = new()
            {
                keys = keyRows, key_capacity = (uint)keys.Length, flags = flagRows, flag_capacity = (uint)flags.Length,
            };
            status = khaoz_tiles_read_map(lease, &context, &buffers, &counts, &refusal);
            TileNativeRefusal.ThrowIfFailed(status, refusal);
        }
        if (counts.keys_written != keys.Length || counts.flags_written != flags.Length ||
            flags.Length != (long)keys.Length * counts.plane_count * TileRegion.TileCount)
            throw new InvalidDataException();

        var copy = new TileCollisionMap(counts.plane_count);
        int at = 0;
        foreach (var key in keys)
        {
            RegionCoord region = new(key.rx, key.rz);
            copy.EnsureRegion(region);
            using var held = new TileCollisionFlagsView(copy.Block(region));
            var values = held.Values;
            flags.AsSpan(at, values.Length).CopyTo(values);
            at += values.Length;
        }
        return copy;
    }

    internal static khaoz_tiles_tile_coord Coord(TileCoord tile) => new() { x = tile.X, z = tile.Z, plane = tile.Plane };

    private static bool Answer(int status, byte result, in khaoz_tiles_product_outcome outcome, in khaoz_tiles_refusal refusal)
    {
        TileProductOutcome.ThrowIfFailed(status, outcome, refusal);
        return result <= 1 ? result == 1 : throw new InvalidDataException();
    }

    public void Dispose() => _borrow.Release();
}
