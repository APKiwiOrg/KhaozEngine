using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_identity_kind;

namespace KhaozEngine.Tests.WorldData;

internal static unsafe class TileNativeWorldReadback
{
    internal static (TileWorldManifest Manifest, byte[] Loaded) Manifest(TileVersion version)
    {
        using var hold = version.Hold();
        return Manifest(in hold);
    }

    internal static (TileWorldManifest Manifest, byte[] Loaded) Manifest(in TileVersionHold hold)
    {
        ulong lease = hold.ProductLease(out _);
        khaoz_tiles_manifest_buffers buffers = default;
        khaoz_tiles_manifest_counts counts;
        khaoz_tiles_refusal refusal;
        Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY, khaoz_tiles_copy_manifest(lease, &buffers, &counts, &refusal));
        var rows = new byte[counts.rows_required];
        var loaded = new byte[counts.loaded_required];
        fixed (byte* destination = rows, flags = loaded)
        {
            buffers = new() { rows = destination, row_capacity = (uint)rows.Length, loaded = flags, loaded_capacity = (uint)loaded.Length };
            TileNativeRefusal.ThrowIfFailed(khaoz_tiles_copy_manifest(lease, &buffers, &counts, &refusal), refusal);
        }
        Assert.Equal(hold.Version.Lineage, counts.lineage);
        Assert.Equal((uint)rows.Length, counts.rows_written);
        Assert.Equal((uint)loaded.Length, counts.loaded_written);
        var manifest = TileManifestRows.Decode(rows).Manifest;
        Assert.Equal(loaded.Length, manifest.Regions.Count);
        Assert.DoesNotContain(loaded, flag => flag > 1);
        return (manifest, loaded);
    }

    internal static TileRegionRows Region(in TileVersionHold hold, RegionCoord key) =>
        TileVersionReads.ReadRows(hold.ProductLease(out _), key);

    internal static TileRegion ReadRegion(TileVersion version, RegionCoord key)
    {
        using var hold = version.Hold();
        return Region(in hold, key).Region;
    }

    internal static string PreparedRegionHash(in TileVersionHold hold, RegionCoord key)
    {
        string directory = Directory.CreateTempSubdirectory("tile-held-plan-").FullName;
        try
        {
            using var lease = TileSaveLock.Acquire(directory, create: false);
            return PreparedRegionHashes(in hold, lease)[key];
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    internal static IReadOnlyDictionary<RegionCoord, string> PreparedRegionHashes(in TileVersionHold hold, TileSaveLock lease)
    {
        var destination = TileSaveState.Empty.Destination(lease.Directory, lease.AbsoluteDirectory, lease.Folder,
            force: true, replace: false);
        using var plan = TileNativeVersionSave.Instance.Prepare(lease, destination, hold, [], create: false);
        var regions = plan.Next.Rows!.Manifest.Regions;
        return regions.ToDictionary(row => new RegionCoord(row.Rx, row.Rz), row => row.Hash);
    }

    internal static TileCatalogRows Catalog(TileVersion version)
    {
        using var hold = version.Hold();
        return Catalog(in hold);
    }

    internal static TileCatalogRows Catalog(in TileVersionHold hold)
    {
        ulong lease = hold.ProductLease(out var context);
        khaoz_tiles_catalog_buffers buffers = default;
        khaoz_tiles_catalog_counts counts;
        khaoz_tiles_refusal refusal;
        Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY, khaoz_tiles_copy_catalog(lease, &context, &buffers, &counts, &refusal));
        int materialBytes = checked((int)counts.materials_required);
        var rows = new byte[checked(materialBytes + (int)counts.archetypes_required)];
        fixed (byte* destination = rows)
        {
            buffers = new()
            {
                materials = destination, material_capacity = (uint)materialBytes,
                archetypes = destination + materialBytes, archetype_capacity = (uint)(rows.Length - materialBytes),
            };
            TileNativeRefusal.ThrowIfFailed(khaoz_tiles_copy_catalog(lease, &context, &buffers, &counts, &refusal), refusal);
        }
        Assert.Equal(hold.Version.Binding, counts.binding);
        Assert.Equal((uint)materialBytes, counts.materials_written);
        Assert.Equal((uint)(rows.Length - materialBytes), counts.archetypes_written);
        return TileCatalogRows.Decode(rows);
    }

    internal static string WorldIdentity(in TileVersionHold hold, TileWorldManifest manifest, byte[] loaded) =>
        TileVersionReads.ReadIdentity(in hold, KHAOZ_TILES_IDENTITY_WORLD, manifest, loaded);
}
