using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using KhaozEngine.Content;
using KhaozEngine.Native.Interop;
using KhaozEngine.TileWorld;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_refusal_field;
using static KhaozEngine.Native.Interop.khaoz_tiles_refusal_family;
using static KhaozEngine.Native.Interop.khaoz_tiles_scalar_presence;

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

        internal void BindResidents()
        {
            if (Residents.Count == 0) return;
            var next = document.Borrow(owner => Lease.Borrow(lease =>
            {
                foreach (var key in Residents.Keys)
                {
                    var rows = CopyBody(lease, Lineage, key, false, bound: false).Rows;
                    new TileCanonicalImage(lease, Lineage, rows).Attach(owner);
                }
                khaoz_worldstore_lease_info held;
                OriginalRefusal.Check(khaoz_worldstore_lease_current(owner, &held), default);
                return TileStoreHandle.AdoptLease(held.lease);
            }));
            Lease.Dispose();
            Lease = next;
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
        OriginalRefusal.Check(khaoz_worldstore_create_document(&desc, &token), default);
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
            OriginalRefusal.Check(status, error);
            if (info.lineage == 0 || info.lineage == token || info.binding != 0 || info.selection != 0)
                throw new InvalidDataException();
            return info;
        }
    }

    private static TileStoreHandle Retain(ulong token, khaoz_tiles_publication_info info)
    {
        khaoz_worldstore_lease_info current;
        OriginalRefusal.Check(khaoz_worldstore_lease_current(token, &current), default);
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
            OriginalRefusal.Check(status, error);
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
            OriginalRefusal.Check(status, error);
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
                byte[] bytes = TileWorldFile.ReadRegionBytes(_root, key);
                staged.Append(key, RegionPath(key), bytes);
                var (rows, hash) = staged.Lease.Borrow(token => CopyBody(token, staged.Lineage, key, shortRead, bound: false));
                staged.Residents.Add(key, new(rows, hash, bytes));
            }
            staged.BindResidents();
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
            OriginalRefusal.Check(status, error);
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

    private static (TileRegionRows Rows, string Hash) CopyBody(ulong token, ulong lineage, RegionCoord key, bool shortRead, bool bound = true)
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
            OriginalRefusal.Check(status, error);
        }
        var decoded = TileRegionRows.Decode(rows);
        if (counts.lineage != lineage || counts.key.rx != key.Rx || counts.key.rz != key.Rz ||
            decoded.Region.Coord != key || counts.revision == 0 || counts.revision != decoded.Revision ||
            counts.rows_written != rows.Length || counts.hash_written != hash.Length || hash.Length != 64 ||
            counts.canonical_valid != (bound ? 1u : 0u) || counts.verified_original != 1)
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

internal sealed class OriginalOperationFailure(int status, khaoz_tiles_refusal error) : InvalidOperationException
{
    internal khaoz_status_code Status { get; } = (khaoz_status_code)status;
    internal khaoz_tiles_refusal_family? Family { get; } = error.present == 1 ? (khaoz_tiles_refusal_family)error.family : null;
    internal khaoz_tiles_input_failure? Reason { get; } =
        error.has_reason == 1 ? (khaoz_tiles_input_failure)error.reason : null;
}

internal sealed class OriginalRefusal
{
    private readonly Dictionary<khaoz_tiles_refusal_field, byte[]> _values = [];
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static void Check(int status, khaoz_tiles_refusal error)
    {
        if (status != (int)KHAOZ_OK)
        {
            using var discarded = error.detail == 0 ? null : TileStoreHandle.AdoptRefusalDetail(error.detail);
            throw new OriginalOperationFailure(status, error);
        }
        if (error.present == 0 || error.family == (byte)KHAOZ_TILES_FAMILY_ADMISSION)
        {
            TileNativeRefusal.ThrowIfFailed(status, error);
            return;
        }
        using var owner = error.detail == 0 ? null : TileStoreHandle.AdoptRefusalDetail(error.detail);
        var detail = owner?.Borrow(Read) ?? new OriginalRefusal();
        if (error.has_reason != 1) throw new InvalidDataException();
        if (error.family == (byte)KHAOZ_TILES_FAMILY_INPUT_CONTRACT)
            throw (khaoz_tiles_input_failure)error.reason switch
            {
                khaoz_tiles_input_failure.KHAOZ_TILES_DUPLICATE_ROOT => new ArgumentException(),
                khaoz_tiles_input_failure.KHAOZ_TILES_ARGUMENT_NULL => new ArgumentNullException(detail.Text(KHAOZ_TILES_FIELD_FIELD)),
                khaoz_tiles_input_failure.KHAOZ_TILES_NULL_REFERENCE or
                khaoz_tiles_input_failure.KHAOZ_TILES_UNICODE_DECODE or
                    khaoz_tiles_input_failure.KHAOZ_TILES_INVALID_OPERATION => new OriginalOperationFailure(status, error),
                _ => new InvalidDataException(),
            };
        if (error.family != (byte)KHAOZ_TILES_FAMILY_WORLD || !Enum.IsDefined((TileWorldRefusal)error.reason))
            throw new InvalidDataException();
        throw detail.World(error);
    }

    private static unsafe OriginalRefusal Read(ulong token)
    {
        uint size;
        if (khaoz_tiles_read_refusal(token, null, 0, &size) != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
            throw new InvalidDataException();
        var bytes = new byte[size];
        uint written;
        fixed (byte* dst = bytes)
            if (khaoz_tiles_read_refusal(token, dst, size, &written) != 0 || written != size)
                throw new InvalidDataException();
        using var reader = new BinaryReader(new MemoryStream(bytes));
        var detail = new OriginalRefusal();
        for (uint remaining = reader.ReadUInt32(); remaining != 0; remaining--)
        {
            var tag = (khaoz_tiles_refusal_field)reader.ReadUInt16();
            var type = (khaoz_tiles_wire_type)reader.ReadByte();
            if (!Enum.IsDefined(tag) || !Enum.IsDefined(type) || reader.ReadByte() != 1) throw new InvalidDataException();
            int length = checked((int)reader.ReadUInt32());
            var value = reader.ReadBytes(length);
            if (value.Length != length) throw new InvalidDataException();
            detail._values.Add(tag, value);
        }
        if (reader.BaseStream.Position != size) throw new InvalidDataException();
        return detail;
    }

    private string? Text(khaoz_tiles_refusal_field tag) => _values.TryGetValue(tag, out var data) ? Utf8.GetString(data) : null;
    private int? Int(khaoz_tiles_refusal_field tag) => _values.TryGetValue(tag, out var data) ? BinaryPrimitives.ReadInt32LittleEndian(data) : null;
    private float? Float(khaoz_tiles_refusal_field tag) => _values.TryGetValue(tag, out var data) ? BinaryPrimitives.ReadSingleLittleEndian(data) : null;
    private long? Long(khaoz_tiles_refusal_field tag) => _values.TryGetValue(tag, out var data) ? BinaryPrimitives.ReadInt64LittleEndian(data) : null;
    private ushort? Material(khaoz_tiles_refusal_field tag) => _values.TryGetValue(tag, out var data) ? BinaryPrimitives.ReadUInt16LittleEndian(data) : null;

    private bool? Flag(khaoz_tiles_refusal_field tag) => _values.TryGetValue(tag, out var data) ? data[0] != 0 : null;

    private delegate T Decode<T>(ref TileManifestRows.Reader row);

    private T[]? Rows<T>(khaoz_tiles_refusal_field tag, Decode<T> decode)
    {
        if (!_values.TryGetValue(tag, out var data)) return null;
        using var reader = new BinaryReader(new MemoryStream(data));
        var rows = new T[reader.ReadUInt32()];
        for (int i = 0; i < rows.Length; i++)
        {
            var row = new TileManifestRows.Reader(reader.ReadBytes(reader.ReadInt32()));
            rows[i] = decode(ref row);
            row.End();
        }
        if (reader.BaseStream.Position != data.Length) throw new InvalidDataException();
        return rows;
    }

    private Exception? Cause(int? plane)
    {
        if (!_values.TryGetValue(KHAOZ_TILES_FIELD_INNER_CAUSE, out var cause)) return null;
        if (cause.Length != 13 || BinaryPrimitives.ReadUInt32LittleEndian(cause) != 1 ||
            BinaryPrimitives.ReadUInt32LittleEndian(cause.AsSpan(4)) != 5) throw new InvalidDataException();
        var reason = (TileWorldRefusal)BinaryPrimitives.ReadInt32LittleEndian(cause.AsSpan(9));
        return cause[8] switch
        {
            1 => new JsonException("Invalid tile JSON.", Text(KHAOZ_TILES_FIELD_FIELD), null, null),
            2 => new TileFoliageArgumentException(reason, "Invalid foliage.", Text(KHAOZ_TILES_FIELD_PARAM_NAME))
            {
                Plane = plane,
                ExpectedCount = Long(KHAOZ_TILES_FIELD_FOLIAGE_EXPECTED_COUNT),
                LayerId = Text(KHAOZ_TILES_FIELD_LAYER_ID),
                LayerIndex = Int(KHAOZ_TILES_FIELD_LAYER_INDEX),
                PlaneCount = Int(KHAOZ_TILES_FIELD_PLANE_COUNT),
                OriginX = Float(KHAOZ_TILES_FIELD_ORIGIN_X),
                OriginZ = Float(KHAOZ_TILES_FIELD_ORIGIN_Z),
                CellSize = Float(KHAOZ_TILES_FIELD_CELL_SIZE),
                Width = Int(KHAOZ_TILES_FIELD_WIDTH),
                Height = Int(KHAOZ_TILES_FIELD_HEIGHT),
                SampleCount = Long(KHAOZ_TILES_FIELD_SAMPLE_COUNT),
                MaximumSampleCount = Int(KHAOZ_TILES_FIELD_MAXIMUM_SAMPLE_COUNT),
                ActualCount = Int(KHAOZ_TILES_FIELD_ACTUAL_COUNT),
                Spacing = Float(KHAOZ_TILES_FIELD_SPACING),
                ScaleMin = Float(KHAOZ_TILES_FIELD_SCALE_MIN),
                ScaleMax = Float(KHAOZ_TILES_FIELD_SCALE_MAX),
                RootOffset = Float(KHAOZ_TILES_FIELD_ROOT_OFFSET),
                DoorClearance = Float(KHAOZ_TILES_FIELD_DOOR_CLEARANCE),
                EdgeFade = Float(KHAOZ_TILES_FIELD_EDGE_FADE),
                ArchetypeCount = Int(KHAOZ_TILES_FIELD_ARCHETYPE_COUNT),
                ArchetypeId = Text(KHAOZ_TILES_FIELD_ARCHETYPE_ID),
                ArchetypeIndex = Int(KHAOZ_TILES_FIELD_ARCHETYPE_INDEX),
                Weight = Float(KHAOZ_TILES_FIELD_WEIGHT),
                TotalWeight = Float(KHAOZ_TILES_FIELD_TOTAL_WEIGHT),
                MaterialId = Material(KHAOZ_TILES_FIELD_MATERIAL_ID),
            },
            3 => new TileClearanceArgumentException(reason, "Invalid clearance.", Text(KHAOZ_TILES_FIELD_PARAM_NAME))
            {
                MeshRoot = Text(KHAOZ_TILES_FIELD_MESH_ROOT),
                CellSize = Float(KHAOZ_TILES_FIELD_CELL_SIZE),
                Minimum = Float(KHAOZ_TILES_FIELD_MINIMUM),
                Maximum = Float(KHAOZ_TILES_FIELD_MAXIMUM),
                WaiverTag = Text(KHAOZ_TILES_FIELD_WAIVER_TAG),
                RuleName = Text(KHAOZ_TILES_FIELD_RULE_NAME),
                RuleCount = Int(KHAOZ_TILES_FIELD_RULE_COUNT),
                RuleIndex = Int(KHAOZ_TILES_FIELD_RULE_INDEX),
                Field = Text(KHAOZ_TILES_FIELD_FIELD),
                Tolerance = Float(KHAOZ_TILES_FIELD_TOLERANCE),
                TagCount = Int(KHAOZ_TILES_FIELD_TAG_COUNT),
                TagIndex = Int(KHAOZ_TILES_FIELD_TAG_INDEX),
                Tag = Text(KHAOZ_TILES_FIELD_TAG),
            },
            4 => new ArgumentNullException(Text(KHAOZ_TILES_FIELD_PARAM_NAME)),
            5 => new FormatException(),
            _ => throw new InvalidDataException(),
        };
    }

    private TileWorldException World(khaoz_tiles_refusal error)
    {
        bool Has(khaoz_tiles_scalar_presence bit) => (error.scalar_presence & (ulong)bit) != 0;
        var reason = (TileWorldRefusal)error.reason;
        int? plane = Has(KHAOZ_TILES_HAS_PLANE) ? error.plane : null;
        static int Word(byte[] data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));
        return new TileWorldException(reason, $"Original TileWorld input refused ({reason}).", Cause(plane)!)
        {
            Region = Has(KHAOZ_TILES_HAS_REGION) ? new(error.rx, error.rz) : null,
            Plane = plane,
            ObjectId = Has(KHAOZ_TILES_HAS_OBJECT_ID) ? error.object_id : null,
            ActualRegion = _values.TryGetValue(KHAOZ_TILES_FIELD_ACTUAL_REGION, out var key)
                ? new(Word(key, 0), Word(key, 4)) : null,
            Tile = _values.TryGetValue(KHAOZ_TILES_FIELD_TILE, out var tile)
                ? new(Word(tile, 0), Word(tile, 4), Word(tile, 8)) : null,
            SourceName = Text(KHAOZ_TILES_FIELD_SOURCE),
            FirstSourceName = Text(KHAOZ_TILES_FIELD_FIRST_SOURCE),
            MaterialName = Text(KHAOZ_TILES_FIELD_MATERIAL_NAME),
            CollisionKind = (TileCollisionKind?)Int(KHAOZ_TILES_FIELD_COLLISION_KIND),
            SurfaceIndex = Int(KHAOZ_TILES_FIELD_SURFACE_INDEX),
            CollisionBoxIndex = Int(KHAOZ_TILES_FIELD_COLLISION_BOX_INDEX),
            Value = Float(KHAOZ_TILES_FIELD_VALUE),
            MinField = Text(KHAOZ_TILES_FIELD_MIN_FIELD),
            MaxField = Text(KHAOZ_TILES_FIELD_MAX_FIELD),
            CompanionMaterialId = Material(KHAOZ_TILES_FIELD_COMPANION_MATERIAL_ID),
            CompanionMaterialName = Text(KHAOZ_TILES_FIELD_COMPANION_MATERIAL_NAME),
            FromDegrees = Float(KHAOZ_TILES_FIELD_FROM_DEGREES),
            ToDegrees = Float(KHAOZ_TILES_FIELD_TO_DEGREES),
            FromIsDefault = Flag(KHAOZ_TILES_FIELD_FROM_IS_DEFAULT),
            ToIsDefault = Flag(KHAOZ_TILES_FIELD_TO_IS_DEFAULT),
            SchemaFields = Rows(KHAOZ_TILES_FIELD_SCHEMA_FIELDS, (ref TileManifestRows.Reader row) => row.RequiredText(171)),
            SchemaFindings = Rows(KHAOZ_TILES_FIELD_SCHEMA_FINDINGS, (ref TileManifestRows.Reader row) =>
                new JsonSchemaFinding(row.RequiredText(173), row.RequiredText(174), row.Text(175))),
            Field = Text(KHAOZ_TILES_FIELD_FIELD),
            ExpectedHash = Text(KHAOZ_TILES_FIELD_EXPECTED_HASH),
            ActualHash = Text(KHAOZ_TILES_FIELD_ACTUAL_HASH),
            FormatVersion = Int(KHAOZ_TILES_FIELD_FORMAT_VERSION),
            SupportedFormatVersion = Int(KHAOZ_TILES_FIELD_SUPPORTED_FORMAT_VERSION),
            PlaneCount = Int(KHAOZ_TILES_FIELD_PLANE_COUNT),
            TileSize = Float(KHAOZ_TILES_FIELD_TILE_SIZE),
            LayerId = Text(KHAOZ_TILES_FIELD_LAYER_ID),
            ArchetypeId = Text(KHAOZ_TILES_FIELD_ARCHETYPE_ID),
            LayerIndex = Int(KHAOZ_TILES_FIELD_LAYER_INDEX),
            Width = Int(KHAOZ_TILES_FIELD_WIDTH),
            Height = Int(KHAOZ_TILES_FIELD_HEIGHT),
            MaximumSampleCount = Int(KHAOZ_TILES_FIELD_MAXIMUM_SAMPLE_COUNT),
            ActualCount = Int(KHAOZ_TILES_FIELD_ACTUAL_COUNT),
            ExpectedCount = Int(KHAOZ_TILES_FIELD_EXPECTED_COUNT),
            SampleCount = Long(KHAOZ_TILES_FIELD_SAMPLE_COUNT),
            OriginX = Float(KHAOZ_TILES_FIELD_ORIGIN_X),
            OriginZ = Float(KHAOZ_TILES_FIELD_ORIGIN_Z),
            CellSize = Float(KHAOZ_TILES_FIELD_CELL_SIZE),
            Spacing = Float(KHAOZ_TILES_FIELD_SPACING),
            ScaleMin = Float(KHAOZ_TILES_FIELD_SCALE_MIN),
            ScaleMax = Float(KHAOZ_TILES_FIELD_SCALE_MAX),
            RootOffset = Float(KHAOZ_TILES_FIELD_ROOT_OFFSET),
            DoorClearance = Float(KHAOZ_TILES_FIELD_DOOR_CLEARANCE),
            EdgeFade = Float(KHAOZ_TILES_FIELD_EDGE_FADE),
            ArchetypeCount = Int(KHAOZ_TILES_FIELD_ARCHETYPE_COUNT),
            ArchetypeIndex = Int(KHAOZ_TILES_FIELD_ARCHETYPE_INDEX),
            Weight = Float(KHAOZ_TILES_FIELD_WEIGHT),
            TotalWeight = Float(KHAOZ_TILES_FIELD_TOTAL_WEIGHT),
            MaterialId = Material(KHAOZ_TILES_FIELD_MATERIAL_ID),
            MeshRoot = Text(KHAOZ_TILES_FIELD_MESH_ROOT),
            WaiverTag = Text(KHAOZ_TILES_FIELD_WAIVER_TAG),
            RuleName = Text(KHAOZ_TILES_FIELD_RULE_NAME),
            Tag = Text(KHAOZ_TILES_FIELD_TAG),
            Minimum = Float(KHAOZ_TILES_FIELD_MINIMUM),
            Maximum = Float(KHAOZ_TILES_FIELD_MAXIMUM),
            Tolerance = Float(KHAOZ_TILES_FIELD_TOLERANCE),
            RuleCount = Int(KHAOZ_TILES_FIELD_RULE_COUNT),
            RuleIndex = Int(KHAOZ_TILES_FIELD_RULE_INDEX),
            TagCount = Int(KHAOZ_TILES_FIELD_TAG_COUNT),
            TagIndex = Int(KHAOZ_TILES_FIELD_TAG_INDEX),
            MarkerName = Text(KHAOZ_TILES_FIELD_MARKER_NAME),
            LayerName = Text(KHAOZ_TILES_FIELD_LAYER_NAME),
            ActualPlaneCount = Int(KHAOZ_TILES_FIELD_ACTUAL_PLANE_COUNT),
            ExpectedPlaneCount = Int(KHAOZ_TILES_FIELD_EXPECTED_PLANE_COUNT),
            ActualByteCount = Int(KHAOZ_TILES_FIELD_ACTUAL_BYTE_COUNT),
            ExpectedByteCount = Int(KHAOZ_TILES_FIELD_EXPECTED_BYTE_COUNT),
        };
    }
}
