using System;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_identity_kind;

namespace KhaozEngine.Tests.WorldData;

internal static unsafe class TileVersionReads
{
    internal static TileVersionHold Read(TileWorldDocument document, TileWorldCatalogs? catalogs) =>
        TileNativeWorld.Of(document).Ask(catalogs).Hold();

    internal static Lifetime Open(TileWorldDocument document) => new(TileNativeWorld.Of(document));

    internal readonly struct Lifetime(TileNativeWorld world) : IDisposable
    {
        public void Dispose() => world.End();
    }

    internal static TileRegion CopyRegion(this in TileVersionHold hold, RegionCoord key) =>
        TileNativeWorldReadback.Region(in hold, key).Region;

    internal static TileManifestRows StageManifest(TileWorldDocument document)
    {
        var manifest = new TileWorldManifest
        {
            FormatVersion = TileWorldFile.CurrentFormatVersion, Id = document.Id, DisplayName = document.DisplayName,
            TileSize = document.TileSize, PlaneHeight = document.PlaneHeight, PlaneCount = document.PlaneCount,
            NextObjectId = document.NextObjectId, CatalogPaths = [.. document.CatalogPaths],
            Regions = [.. document.UnloadedRegionHashes.Select(pair => new TileWorldManifestRegion
                { Rx = pair.Key.Rx, Rz = pair.Key.Rz, Hash = pair.Value })],
            FoliageLayers = document.FoliageLayers.Count == 0 ? null : [.. document.FoliageLayers.Select(TileWorldFile.FoliageToDto)],
            Clearance = document.Clearance is { } clearance ? TileWorldFile.ClearanceToDto(clearance) : null,
        };
        if (document.Source is { } source)
            foreach (var marker in source.MarkerEntries)
                manifest.Markers.Add(new() { Name = marker.Name, X = marker.X, Z = marker.Z, Plane = marker.Plane, Tags = marker.Tags is { } tags ? [.. tags] : null });
        return TileManifestRows.Stage(manifest, "");
    }

    internal static string ReadIdentity(this in TileVersionHold hold, khaoz_tiles_identity_kind kind)
    {
        ulong lease = hold.ProductLease(out var context);
        if (kind == KHAOZ_TILES_IDENTITY_CATALOGS)
            return TileIdentityDigest.Read(lease, context, kind, null, default);
        var (manifest, loaded) = TileNativeWorldReadback.Manifest(in hold);
        return ReadIdentity(in hold, kind, manifest, loaded);
    }

    internal static string ReadIdentity(in TileVersionHold hold, khaoz_tiles_identity_kind kind,
        TileWorldManifest manifest, byte[] loaded)
    {
        ulong lease = hold.ProductLease(out var context);
        return TileIdentityDigest.Read(lease, context, kind, TileManifestRows.Stage(manifest, ""),
            Array.ConvertAll(loaded, flag => flag == 1));
    }

    internal static khaoz_tiles_admission_result Admit(this in TileVersionHold hold, khaoz_tiles_operation operation, RegionCoord key = default)
    {
        ulong lease = hold.ProductLease(out var context);
        var request = Request(context, operation) with { rx = key.Rx, rz = key.Rz };
        return Check(lease, request);
    }

    internal static khaoz_tiles_requirement Request(khaoz_tiles_read_context context, khaoz_tiles_operation operation) => new()
    {
        byte_size = (uint)sizeof(khaoz_tiles_requirement), abi_version = KHAOZ_NATIVE_ABI_VERSION,
        operation = (byte)operation, context = context,
    };

    internal static khaoz_tiles_admission_result Check(ulong lease, khaoz_tiles_requirement request)
    {
        khaoz_tiles_admission_result result;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_check_admission(lease, &request, &result, &refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        Assert.Equal(1, result.admitted);
        return result;
    }

    internal static khaoz_worldstore_change[] Changes(ulong from, ulong to)
    {
        khaoz_worldstore_change_counts counts;
        int status = khaoz_worldstore_read_changes(from, to, null, 0, &counts);
        if (status == (int)KHAOZ_OK && counts.required == 0) return [];
        Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY, status);
        var changes = new khaoz_worldstore_change[counts.required];
        fixed (khaoz_worldstore_change* rows = changes)
            Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_read_changes(from, to, rows, (uint)changes.Length, &counts));
        Assert.Equal((uint)changes.Length, counts.written);
        return changes;
    }

    internal static TileStoreHandle Create(out ulong token)
    {
        var desc = new khaoz_worldstore_document_desc
        {
            byte_size = (uint)sizeof(khaoz_worldstore_document_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION,
        };
        ulong id;
        Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_create_document(&desc, &id));
        token = id;
        return TileStoreHandle.AdoptDocument(id);
    }

    internal static TileStoreHandle Lease(ulong token, out khaoz_worldstore_lease_info info)
    {
        khaoz_worldstore_lease_info current;
        Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_lease_current(token, &current));
        info = current;
        return TileStoreHandle.AdoptLease(current.lease);
    }

    internal static TileRegionRows ReadRows(ulong lease, RegionCoord key)
    {
        var coord = new khaoz_tiles_region_coord { rx = key.Rx, rz = key.Rz };
        khaoz_tiles_region_buffers buffers = default;
        khaoz_tiles_region_counts counts;
        khaoz_tiles_refusal refusal;
        Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY, khaoz_tiles_read_region(lease, coord, &buffers, &counts, &refusal));
        var rows = new byte[counts.rows_required];
        fixed (byte* destination = rows)
        {
            buffers = new() { rows = destination, row_capacity = (uint)rows.Length };
            Assert.Equal((int)KHAOZ_OK, khaoz_tiles_read_region(lease, coord, &buffers, &counts, &refusal));
        }
        var body = TileRegionRows.Decode(rows);
        Assert.Equal((uint)rows.Length, counts.rows_written);
        Assert.Equal(key, new RegionCoord(counts.key.rx, counts.key.rz));
        Assert.Equal(key, body.Region.Coord);
        Assert.Equal(counts.revision, body.Revision);
        Assert.NotEqual(0UL, body.Revision);
        return body;
    }
}
