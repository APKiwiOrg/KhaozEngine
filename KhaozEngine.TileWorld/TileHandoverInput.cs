using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_region_state;
using static KhaozEngine.Native.Interop.khaoz_worldstore_change_cause;

namespace KhaozEngine.TileWorld;

/// <summary>Stages the native descriptors and pins their storage for one handover call.</summary>
internal sealed unsafe class TileHandoverInput
{
    private readonly TileVersion? _basis;
    private readonly khaoz_tiles_region_blocks[] _regions;
    private readonly khaoz_tiles_plane_blocks[] _planes;
    private readonly string?[] _hashes;
    private readonly char[] _text;
    private readonly uint _loadedCount;
    private readonly khaoz_tiles_world_header? _header;
    private readonly string?[]? _headerText;
    private readonly khaoz_tiles_text_view[] _paths;
    private readonly byte[]? _foliage, _clearance, _index;
    private readonly TileCatalogImage? _catalog;

    internal TileHandoverInput(TileWorldDocument document, TileHandover handover, TileVersion? shown, TileCatalogImage? catalog)
    {
        _basis = handover.Base;
        _catalog = catalog;
        _loadedCount = (uint)document.Regions.Count;
        int loaded = handover.Loaded.Count;
        _regions = new khaoz_tiles_region_blocks[checked(loaded + handover.Departed.Count)];
        _hashes = new string?[handover.Departed.Count];
        int planeCount = 0;
        foreach (var row in handover.Loaded)
            planeCount = checked(planeCount + row.Layers.Length / TilePlaneData.LayerCount);
        _planes = new khaoz_tiles_plane_blocks[planeCount];

        int plane = 0;
        for (int i = 0; i < loaded; i++)
        {
            var row = handover.Loaded[i];
            var key = row.Region.Coord;
            var layers = row.Layers.Span;
            _regions[i] = new()
            {
                rx = key.Rx, rz = key.Rz, state = (byte)KHAOZ_TILES_REGION_LOADED,
                cause = Cause(row.Edited), arrived = (byte)(row.Arrived ? 1 : 0),
                plane_count = (uint)(layers.Length / TilePlaneData.LayerCount),
                objects = row.Objects?.Token ?? 0, markers = row.Markers?.Token ?? 0,
            };
            for (int start = 0; start < layers.Length; start += TilePlaneData.LayerCount)
            {
                khaoz_tiles_plane_blocks block = default;
                for (int slot = 0; slot < TilePlaneData.LayerCount; slot++) block.layers[slot] = layers[start + slot]?.Token ?? 0;
                _planes[plane++] = block;
            }
        }

        int textUnits = 0;
        int index = 0;
        foreach (var (key, row) in handover.Departed)
        {
            _regions[loaded + index] = new()
            {
                rx = key.Rx, rz = key.Rz, state = (byte)(row.Known ? KHAOZ_TILES_REGION_KNOWN : KHAOZ_TILES_REGION_GONE),
                cause = Cause(document.UnloadedRegionHashes.EditedSince(key, shown?.At ?? 0)),
            };
            _hashes[index++] = row.FileHash;
            textUnits = checked(textUnits + (row.FileHash?.Length ?? 0));
        }

        if (Includes(TileWorldPart.Header))
        {
            _header = new()
            {
                plane_count = document.PlaneCount, next_object_id = document.NextObjectId,
                tile_size = document.TileSize, plane_height = document.PlaneHeight,
                catalog_path_count = (uint)document.CatalogPaths.Count,
            };
            _paths = new khaoz_tiles_text_view[document.CatalogPaths.Count];
            _headerText = [document.Id, document.DisplayName, .. document.CatalogPaths];
            foreach (string? value in _headerText) textUnits = checked(textUnits + (value?.Length ?? 0));
        }
        else _paths = [];
        _text = new char[textUnits];
        _foliage = Part(TileWorldPart.Foliage);
        _clearance = Part(TileWorldPart.Clearance);
        _index = Part(TileWorldPart.Index);

        bool Includes(TileWorldPart part) => (handover.Parts & (1 << (int)part)) != 0;
        byte[]? Part(TileWorldPart part) => Includes(part) ? TileManifestRows.EncodeHandoverPart(document, part) : null;
    }

    internal int Prepare(ulong document, khaoz_tiles_publication_info* info, khaoz_worldstore_lease_info* lease,
        khaoz_tiles_refusal* refusal, ref bool invoked)
    {
        ReadOnlySpan<byte> catalog = _catalog is null ? default : _catalog.Rows;
        fixed (khaoz_tiles_region_blocks* regions = _regions)
        fixed (khaoz_tiles_plane_blocks* planes = _planes)
        fixed (khaoz_tiles_text_view* paths = _paths)
        fixed (char* text = _text)
        fixed (byte* foliage = _foliage, clearance = _clearance, index = _index, catalogs = catalog)
        {
            char* into = text;
            int loaded = _regions.Length - _hashes.Length;
            int plane = 0;
            for (int i = 0; i < loaded; i++)
            {
                ref var row = ref regions[i];
                row.planes = row.plane_count == 0 ? null : planes + plane;
                plane += (int)row.plane_count;
            }
            for (int i = 0; i < _hashes.Length; i++) regions[loaded + i].hash = Text(_hashes[i], ref into);

            khaoz_tiles_world_header header = _header.GetValueOrDefault();
            if (_headerText is not null)
            {
                header.id = Text(_headerText[0], ref into);
                header.display_name = Text(_headerText[1], ref into);
                header.catalog_paths = paths;
                for (int i = 0; i < _paths.Length; i++) paths[i] = Text(_headerText[i + 2], ref into);
            }
            var foliageView = Bytes(foliage, _foliage?.Length ?? 0);
            var clearanceView = Bytes(clearance, _clearance?.Length ?? 0);
            var indexView = Bytes(index, _index?.Length ?? 0);
            var catalogView = Bytes(catalogs, catalog.Length);
            var desc = new khaoz_tiles_handover
            {
                byte_size = (uint)sizeof(khaoz_tiles_handover), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                lineage = _basis?.Lineage ?? 0, @base = _basis?.Generation ?? 0,
                header = _header.HasValue ? &header : null,
                foliage = _foliage is null ? null : &foliageView,
                clearance = _clearance is null ? null : &clearanceView,
                index = _index is null ? null : &indexView,
                catalogs = _catalog is null ? null : &catalogView,
                regions = regions, region_count = (uint)_regions.Length, loaded_count = _loadedCount,
            };
            invoked = true;
            return khaoz_tiles_prepare_version(document, &desc, info, lease, refusal);
        }
    }

    private static byte Cause(bool edited) => (byte)(edited ? KHAOZ_WORLDSTORE_EDIT : KHAOZ_WORLDSTORE_RESIDENCY);

    private static khaoz_tiles_text_view Text(string? value, ref char* into)
    {
        if (value is null) return default;
        var view = new khaoz_tiles_text_view { count = (uint)value.Length, present = 1 };
        if (value.Length == 0) return view;
        value.AsSpan().CopyTo(new Span<char>(into, value.Length));
        view.units = (ushort*)into;
        into += value.Length;
        return view;
    }

    private static khaoz_tiles_byte_view Bytes(byte* bytes, int size) => new()
    {
        byte_size = (uint)sizeof(khaoz_tiles_byte_view), abi_version = KHAOZ_NATIVE_ABI_VERSION, bytes = bytes, count = (uint)size,
    };
}
