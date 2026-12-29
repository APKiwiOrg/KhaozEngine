using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_file_data_kind;

namespace KhaozEngine.TileWorld;

internal readonly record struct TileRegionFileRead(TileRegion Region, bool UsedStaged);

internal static class TileRegionDiskReader
{
    internal static unsafe TileRegionFileRead Load(string directory, string absoluteDirectory,
        RegionCoord coord, string? expectedHash, int planes)
    {
        string source = TileWorldFile.RegionPath(directory, coord);
        using var file = new TileFileHandle();
        uint usedStaged;
        fixed (char* path = absoluteDirectory, hash = expectedHash)
        {
            var input = TileFileHandle.PathView(path, absoluteDirectory.Length);
            var expected = expectedHash is null ? default : TileFileHandle.TextView(hash, expectedHash.Length);
            ulong token;
            khaoz_tiles_refusal refusal;
            int status = khaoz_tiles_load_file_region(&input, Key(coord), &expected, planes, &token, &usedStaged, &refusal);
            file.Own(token);
            TileNativeRefusal.ThrowIfFileFailed(status, refusal, source, coord);
        }

        var shares = new TileRegionShares(planes);
        try { file.Borrow(token => Share(token, shares, planes, source, coord)); }
        catch
        {
            shares.Dispose();
            throw;
        }
        return new(TileFileMaterializer.TakeRegion(shares, coord, planes), usedStaged != 0);
    }

    internal static unsafe (byte[] Bytes, bool UsedStaged) ReadBytes(string directory, string absoluteDirectory,
        RegionCoord coord, string? expectedHash)
    {
        string source = TileWorldFile.RegionPath(directory, coord);
        using var file = new TileFileHandle();
        uint usedStaged;
        fixed (char* path = absoluteDirectory, hash = expectedHash)
        {
            var input = TileFileHandle.PathView(path, absoluteDirectory.Length);
            var expected = expectedHash is null ? default : TileFileHandle.TextView(hash, expectedHash.Length);
            ulong token;
            khaoz_tiles_refusal refusal;
            int status = khaoz_tiles_read_region_file(&input, Key(coord), &expected, &token, &usedStaged, &refusal);
            file.Own(token);
            TileNativeRefusal.ThrowIfFileFailed(status, refusal, source, coord);
        }
        return (file.Read(KHAOZ_TILES_FILE_REGION_BYTES), usedStaged != 0);
    }

    private static unsafe int Share(ulong token, TileRegionShares shares, int planes, string source, RegionCoord coord)
    {
        fixed (TileSharedBlock* layers = shares.Layers)
        fixed (TileSharedRegion* region = &shares.Region)
        {
            khaoz_tiles_refusal refusal;
            int status = khaoz_tiles_share_region(token, (khaoz_tiles_shared_plane*)layers,
                (uint)planes, (khaoz_tiles_shared_region*)region, &refusal);
            TileNativeRefusal.ThrowIfFileFailed(status, refusal, source, coord);
            return status;
        }
    }

    private static khaoz_tiles_region_coord Key(RegionCoord coord) => new() { rx = coord.Rx, rz = coord.Rz };
}
