using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.TileWorld;

internal sealed unsafe class TileLiveCollisionMap
{
    readonly TileNativeShare _share;
    readonly void* _view;

    internal ulong Token => _share.Token;

    internal TileLiveCollisionMap(int planeCount)
    {
        _share = new(this, ReleaseToken);
        ulong token;
        void* view;
        Check(khaoz_tiles_map_create(planeCount, &token, &view));
        _share.Own(token, 0);
        _view = view;
    }

    internal void SetRegion(RegionCoord region, TileNativeBlock? flags)
    {
        var row = Row(region, flags);
        SetRegions(new ReadOnlySpan<khaoz_tiles_map_region_block>(&row, 1));
        GC.KeepAlive(flags);
    }

    internal void SetRegions(TileCollisionChange[] changes)
    {
        if (changes.Length == 0) return;
        Span<khaoz_tiles_map_region_block> rows = changes.Length <= 32
            ? stackalloc khaoz_tiles_map_region_block[changes.Length]
            : new khaoz_tiles_map_region_block[changes.Length];
        for (int i = 0; i < rows.Length; i++)
            rows[i] = Row(changes[i].Region, changes[i].Flags);
        SetRegions(rows);
        GC.KeepAlive(changes);
    }

    void SetRegions(ReadOnlySpan<khaoz_tiles_map_region_block> rows)
    {
        int status;
        fixed (khaoz_tiles_map_region_block* address = rows)
            status = khaoz_tiles_map_set_regions(_share.Token, address, (uint)rows.Length);
        GC.KeepAlive(this);
        if (status != (int)KHAOZ_OK) Check(status);
    }

    internal bool CanMove(TileCoord tile, int size, byte kind, TileDirection direction)
    {
        var row = new khaoz_tiles_move_question { tile = TileMapRead.Coord(tile), size = size, kind = kind, direction = (byte)direction };
        byte answer;
        int status = khaoz_tiles_map_can_move(_view, &row, 1, &answer);
        GC.KeepAlive(this);
        if (status != (int)KHAOZ_OK) Check(status);
        return answer != 0;
    }

    internal void CanMove(ReadOnlySpan<khaoz_tiles_move_question> questions, Span<byte> answers)
    {
        if (answers.Length < questions.Length) throw new ArgumentException("Too few move answers.", nameof(answers));
        int status;
        fixed (khaoz_tiles_move_question* input = questions)
        fixed (byte* output = answers)
            status = khaoz_tiles_map_can_move(_view, input, (uint)questions.Length, output);
        GC.KeepAlive(this);
        if (status != (int)KHAOZ_OK) Check(status);
    }

    internal int FindPaths(khaoz_tiles_path_batch* batch, khaoz_tiles_path_needs* needs)
    {
        int status = khaoz_tiles_find_paths(_view, batch, needs);
        GC.KeepAlive(this);
        return status;
    }

    internal int FindReach(khaoz_tiles_reach_call* call, khaoz_tiles_reach_answer* answer, khaoz_tiles_path_needs* needs)
    {
        int status = khaoz_tiles_find_reach(_view, call, answer, needs);
        GC.KeepAlive(this);
        return status;
    }

    static khaoz_tiles_map_region_block Row(RegionCoord region, TileNativeBlock? flags) =>
        new() { key = new() { rx = region.Rx, rz = region.Rz }, block = flags?.Token ?? 0 };

    internal static void Check(int status)
    {
        if (status == (int)KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();
        TileNativeRefusal.ThrowIfFailed(status, default);
    }

    static void ReleaseToken(ulong token) => _ = khaoz_tiles_map_release(token);
}
