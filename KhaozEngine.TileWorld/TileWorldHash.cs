using System;
using System.Collections.Generic;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_tiles_identity_kind;

namespace KhaozEngine.TileWorld;

/// <summary>Scheme 2 identity for tile world geometry, foliage and catalogs.</summary>
public static class TileWorldHash
{
    /// <summary>The canonical identity scheme number.</summary>
    public const int SchemeVersion = 2;

    /// <summary>Lower-hex SHA-256 of a region file's exact bytes.</summary>
    public static string OfRegionBytes(ReadOnlySpan<byte> bytes) => TileIdentityDigest.Bytes(bytes);

    /// <summary>Trims the region on its writing thread and hashes its canonical file bytes.</summary>
    public static string OfRegion(TileRegion region)
    {
        ArgumentNullException.ThrowIfNull(region);
        region.Trim();
        return TileNativeRegionHash.Of(region);
    }

    /// <summary>Trims the loaded regions on the writing thread and hashes them together with the stored region hashes.</summary>
    public static string OfWorld(TileWorldDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        return ReadWorld(doc, null, KHAOZ_TILES_IDENTITY_WORLD);
    }

    /// <summary>Hashes every authored material and archetype field in canonical order.</summary>
    public static string OfCatalogs(TileWorldCatalogs catalogs)
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        var store = TileNativeWorld.Of(new());
        try
        {
            using var hold = store.Ask(catalogs).Hold();
            ulong lease = hold.ProductLease(out var context);
            return TileIdentityDigest.Read(lease, context, KHAOZ_TILES_IDENTITY_CATALOGS, null, default);
        }
        finally { store.End(); }
    }

    /// <summary>Composes world and catalog identity into the digest used by a multiplayer connection gate.</summary>
    public static string OfWorldAndCatalogs(TileWorldDocument doc, TileWorldCatalogs catalogs)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (catalogs is null)
        {
            _ = OfWorld(doc);
            throw new ArgumentNullException(nameof(catalogs));
        }
        return ReadWorld(doc, catalogs, KHAOZ_TILES_IDENTITY_COMBINED);
    }

    /// <summary>Composes a terrain identity from a manifest's stored region hashes.</summary>
    public static string OfManifestRegions(float tileSize, int planeCount, float planeHeight,
        IEnumerable<(RegionCoord Coord, string Hash)> regions)
    {
        ArgumentNullException.ThrowIfNull(regions);
        return TileIdentityDigest.Manifest(new(tileSize, planeCount, planeHeight), regions);
    }

    internal static string OfSavedWorld(in TileVersionHold hold, TileWorldManifest manifest,
        IReadOnlyDictionary<RegionCoord, string> hashes)
    {
        ulong lease = hold.ProductLease(out var context);
        return TileIdentityDigest.Manifest(new(manifest.TileSize, manifest.PlaneCount, manifest.PlaneHeight),
            Enumerate(hashes), lease, context);
    }

    private static string ReadWorld(TileWorldDocument doc, TileWorldCatalogs? catalogs, khaoz_tiles_identity_kind kind)
    {
        foreach (TileRegion region in doc.Regions.Values) region.Trim();
        using var hold = TileNativeWorld.Of(doc).Ask(catalogs).Hold();
        ulong lease = hold.ProductLease(out var context);
        return doc.UnloadedRegionHashes.Count == 0
            ? TileIdentityDigest.Read(lease, context, kind, null, default)
            : TileIdentityDigest.Live(lease, context, kind, Enumerate(doc.UnloadedRegionHashes));
    }

    private static IEnumerable<(RegionCoord Coord, string Hash)> Enumerate(
        IEnumerable<KeyValuePair<RegionCoord, string>> hashes)
    {
        foreach (var pair in hashes) yield return (pair.Key, pair.Value);
    }
}
