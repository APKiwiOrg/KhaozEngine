using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.Native.Interop;
using KhaozEngine.TileWorld;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Tests.WorldData;

internal sealed unsafe class TileOriginalReader : IDisposable
{
    private sealed record Resident(TileRegionRows Rows, string Hash, byte[] Bytes);

    private sealed class Publication(TileStoreHandle document, TileStoreHandle lease, ulong lineage) : IDisposable
    {
        internal ulong Lineage { get; } = lineage;
        internal TileStoreHandle Lease { get; private set; } = lease;
        internal Dictionary<RegionCoord, Resident> Residents { get; } = [];

        internal TileOriginalCatalogReader? Catalog { get; private set; }
        internal TileWorldCatalogs? Selection { get; private set; }

        internal void Select(Func<ulong, ulong, TileOriginalCatalogReader> load, TileWorldCatalogs? retained)
        {
            var catalog = document.Borrow(token => load(token, Lineage));
            var next = document.Borrow(token => Retain(token, catalog.Info));
            Lease.Dispose();
            Lease = next;
            var rows = next.Borrow(catalog.Copy);
            Catalog = catalog;
            Selection = retained ?? TileWorldCatalogs.FromRows(rows);
        }

        internal void Append(RegionCoord key, byte[] path, byte[] bytes)
        {
            var next = document.Borrow(token => PublishRegion(token, Lineage, key, path, bytes));
            Lease.Dispose();
            Lease = next;
        }

        public void Dispose()
        {
            Lease.Dispose();
            document.Dispose();
        }
    }

    private readonly string _root;
    private readonly ManifestInput _source;
    private readonly Dictionary<RegionCoord, string?> _known;
    private Publication _current;
    internal TileWorldManifest Header { get; }
    internal IReadOnlyCollection<RegionCoord> KnownRegions => _known.Keys;

    private TileOriginalReader(string root, ManifestInput source)
    {
        _root = root;
        _source = source;
        _current = Create(source);
        try
        {
            Header = CopyManifest().Rows.Manifest;
            _known = Header.Regions.ToDictionary(row => new RegionCoord(row.Rx, row.Rz), row => (string?)row.Hash);
        }
        catch
        {
            _current.Dispose();
            throw;
        }
    }

    internal static TileOriginalReader Read(string root, TileWorldLoadOptions? options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var source = TileMigrationAdapter.Prepare(TileWorldFile.ManifestPath(root), options ?? new());
        return new(root, source);
    }

    private static Publication Create(ManifestInput source)
    {
        var desc = new khaoz_worldstore_document_desc
        {
            byte_size = (uint)sizeof(khaoz_worldstore_document_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION,
        };
        ulong token;
        TileNativeRefusal.ThrowIfFileFailed(khaoz_worldstore_create_document(&desc, &token), default);
        var owner = TileStoreHandle.AdoptDocument(token);
        TileStoreHandle? lease = null;
        try
        {
            var info = owner.Borrow(id => PublishManifest(id, source));
            lease = owner.Borrow(id => Retain(id, info));
            return new(owner, lease, info.lineage);
        }
        catch
        {
            lease?.Dispose();
            owner.Dispose();
            throw;
        }
    }

    private static khaoz_tiles_publication_info PublishManifest(ulong token, ManifestInput source)
    {
        var name = Encoding.UTF8.GetBytes(source.SourceName);
        fixed (byte* path = name, data = source.Utf8)
        {
            var desc = new khaoz_tiles_manifest_desc
            {
                byte_size = (uint)sizeof(khaoz_tiles_manifest_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                path = path, path_bytes = (uint)name.Length, bytes = data, count = (uint)source.Utf8.Length, tag = (uint)source.Tag,
            };
            khaoz_tiles_publication_info info;
            khaoz_tiles_refusal error;
            int status = khaoz_tiles_read_manifest(token, &desc, &info, &error);
            TileNativeRefusal.ThrowIfFileFailed(status, error);
            if (info.lineage == 0 || info.lineage == token || info.binding != 0 || info.selection != 0)
                throw new InvalidDataException();
            return info;
        }
    }

    private static TileStoreHandle Retain(ulong token, khaoz_tiles_publication_info info)
    {
        khaoz_worldstore_lease_info current;
        TileNativeRefusal.ThrowIfFileFailed(khaoz_worldstore_lease_current(token, &current), default);
        var lease = TileStoreHandle.AdoptLease(current.lease);
        if (info.generation == current.generation) return lease;
        lease.Dispose();
        throw new InvalidDataException();
    }

    internal (TileManifestRows Rows, bool[] Loaded) CopyManifest()
    {
        var current = _current;
        return current.Lease.Borrow(lease => CopyManifest(lease, current.Lineage));
    }

    internal static (TileManifestRows Rows, bool[] Loaded) CopyManifest(ulong lease, ulong lineage)
    {
        khaoz_tiles_manifest_buffers buffers = default;
        khaoz_tiles_manifest_counts counts;
        khaoz_tiles_refusal error;
        int status = khaoz_tiles_copy_manifest(lease, &buffers, &counts, &error);
        RequireSizing(status, error, lineage, counts.lineage, counts.rows_required);
        var rows = new byte[counts.rows_required];
        var loaded = new byte[counts.loaded_required];
        fixed (byte* dst = rows, flags = loaded)
        {
            buffers = new() { rows = dst, row_capacity = (uint)rows.Length, loaded = flags, loaded_capacity = (uint)loaded.Length };
            status = khaoz_tiles_copy_manifest(lease, &buffers, &counts, &error);
            TileNativeRefusal.ThrowIfFileFailed(status, error);
        }
        var decoded = TileManifestRows.Decode(rows);
        if (counts.lineage != lineage || counts.rows_written != rows.Length || counts.loaded_written != loaded.Length ||
            decoded.Manifest.Regions.Count != loaded.Length || loaded.Any(flag => flag > 1))
            throw new InvalidDataException();
        return (decoded, Array.ConvertAll(loaded, flag => flag != 0));
    }

    private static void RequireSizing(int status, khaoz_tiles_refusal error, ulong lineage, ulong actual, uint required)
    {
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY || error.present != 0)
        {
            TileNativeRefusal.ThrowIfFileFailed(status, error);
            throw new InvalidDataException();
        }
        if (actual != lineage || required == 0) throw new InvalidDataException();
    }

    internal TileRegion? EnsureLoaded(RegionCoord key)
    {
        if (_current.Residents.TryGetValue(key, out var resident)) return resident.Rows.Region;
        if (!_known.ContainsKey(key)) return null;
        Load([key]);
        return _current.Residents[key].Rows.Region;
    }

    internal void LoadWithShortReadbackForTests(RegionCoord key) => Load([key], shortRead: true);

    internal void LoadAll()
    {
        if (_current.Residents.Count != _known.Count) Load(KnownRegions);
    }

    internal string Identity(khaoz_tiles_identity_kind kind)
    {
        var current = _current;
        return current.Lease.Borrow(lease =>
        {
            var context = TileOriginalCatalogReader.Context(current.Lineage, current.Catalog);
            if (kind == khaoz_tiles_identity_kind.KHAOZ_TILES_IDENTITY_CATALOGS)
                return TileIdentityDigest.Read(lease, context, kind, null, default);
            var (header, loaded) = CopyManifest(lease, current.Lineage);
            return TileIdentityDigest.Read(lease, context, kind, header, loaded);
        });
    }

    internal TileWorldCatalogs? Catalog => _current.Selection;

    internal TileCatalogRows? CopyCatalog()
    {
        var current = _current;
        return current.Catalog is null ? null : current.Lease.Borrow(current.Catalog.Copy);
    }

    internal TileWorldCatalogs LoadCatalog(Func<ulong, ulong, TileOriginalCatalogReader> load)
    {
        Load([], catalog: load);
        return _current.Selection!;
    }

    internal (TileWorldSource Source, TileWorldCatalogs? Catalog) Materialize(string destination)
    {
        var current = _current;
        return current.Lease.Borrow(token =>
        {
            var (header, loaded) = CopyManifest(token, current.Lineage);
            var bodies = new List<TileRegionRows>();
            for (int i = 0; i < loaded.Length; i++)
            {
                if (!loaded[i]) continue;
                var row = header.Manifest.Regions[i];
                bodies.Add(CopyBody(token, current.Lineage, new(row.Rx, row.Rz), false).Rows);
            }
            bodies.Sort((left, right) => left.Revision.CompareTo(right.Revision));
            var source = TileWorldSource.FromRows(destination, header, bodies);
            var selection = current.Catalog is null ? null : TileWorldCatalogs.FromRows(current.Catalog.Copy(token));
            return (source, selection);
        });
    }

    private void Load(IEnumerable<RegionCoord> requested, bool shortRead = false,
        Func<ulong, ulong, TileOriginalCatalogReader>? catalog = null)
    {
        var previous = _current;
        ObjectDisposedException.ThrowIf(previous.Lease.IsClosed, this);
        var staged = Create(_source);
        try
        {
            // Replay the original bytes in publication order so detached edits and file removal cannot alter earlier bodies.
            foreach (var (key, resident) in previous.Residents.OrderBy(entry => entry.Value.Rows.Revision))
            {
                staged.Append(key, RegionPath(key), resident.Bytes);
                staged.Residents.Add(key, resident);
            }
            foreach (var key in requested)
            {
                if (staged.Residents.ContainsKey(key)) continue;
                byte[] bytes = TileLegacyFileReader.ReadRegionBytes(_root, key);
                staged.Append(key, RegionPath(key), bytes);
                var (rows, hash) = staged.Lease.Borrow(token => CopyBody(token, staged.Lineage, key, shortRead));
                staged.Residents.Add(key, new(rows, hash, bytes));
            }
            if (catalog is not null) staged.Select(catalog, null);
            else if (previous.Catalog is { } accepted) staged.Select(accepted.Replay, previous.Selection);
        }
        catch
        {
            staged.Dispose();
            throw;
        }
        _current = staged;
        previous.Dispose();
    }

    private byte[] RegionPath(RegionCoord key) => Encoding.UTF8.GetBytes(TileWorldFile.RegionPath(_root, key));

    private static TileStoreHandle PublishRegion(ulong token, ulong lineage, RegionCoord key, byte[] name, byte[] bytes)
    {
        fixed (byte* path = name, data = bytes)
        {
            var input = new khaoz_tiles_region_input
            {
                byte_size = (uint)sizeof(khaoz_tiles_region_input), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                path = path, path_bytes = (uint)name.Length, bytes = data, count = (uint)bytes.Length,
                requested = new() { rx = key.Rx, rz = key.Rz },
            };
            khaoz_tiles_publication_info info;
            khaoz_tiles_refusal error;
            int status = khaoz_tiles_read_original_region(token, &input, &info, &error);
            TileNativeRefusal.ThrowIfFileFailed(status, error);
            if (info.lineage != lineage || info.binding != 0 || info.selection != 0) throw new InvalidDataException();
            return Retain(token, info);
        }
    }

    internal TileRegionRows CopyRegion(RegionCoord key)
    {
        var current = _current;
        return current.Lease.Borrow(token => CopyBody(token, current.Lineage, key, false).Rows);
    }

    internal string VerifiedHash(RegionCoord key) => _current.Residents[key].Hash;

    private static (TileRegionRows Rows, string Hash) CopyBody(ulong token, ulong lineage, RegionCoord key, bool shortRead)
    {
        var coord = new khaoz_tiles_region_coord { rx = key.Rx, rz = key.Rz };
        khaoz_tiles_region_buffers buffers = default;
        khaoz_tiles_region_counts counts;
        khaoz_tiles_refusal error;
        int status = khaoz_tiles_read_region(token, coord, &buffers, &counts, &error);
        RequireSizing(status, error, lineage, counts.lineage, counts.rows_required);
        var rows = new byte[counts.rows_required];
        var hash = new byte[counts.hash_required];
        fixed (byte* dst = rows, text = hash)
        {
            buffers = new() { rows = dst, row_capacity = (uint)rows.Length, hash = text, hash_capacity = (uint)hash.Length };
            if (shortRead) buffers.row_capacity--;
            status = khaoz_tiles_read_region(token, coord, &buffers, &counts, &error);
            if (shortRead && (error.present != 0 || error.has_reason != 0)) throw new InvalidDataException();
            TileNativeRefusal.ThrowIfFileFailed(status, error);
        }
        var decoded = TileRegionRows.Decode(rows);
        if (counts.lineage != lineage || counts.key.rx != key.Rx || counts.key.rz != key.Rz ||
            decoded.Region.Coord != key || counts.revision == 0 || counts.revision != decoded.Revision ||
            counts.rows_written != rows.Length || counts.hash_written != hash.Length || hash.Length != 64 ||
            counts.canonical_valid != 1 || counts.verified_original != 1)
            throw new InvalidDataException();
        return (decoded, Encoding.ASCII.GetString(hash));
    }

    internal static void LoadSources(IReadOnlyList<string> paths, Action<int, string, string> append)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(append);
        for (int index = 0; index < paths.Count; index++)
        {
            string path = paths[index];
            string json = TileMigrationAdapter.ReadText(path, TileWorldRefusal.CatalogReadFailed);
            append(index, path, json);
        }
    }

    public void Dispose() => _current.Dispose();
}
