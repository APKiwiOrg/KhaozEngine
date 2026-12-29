using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.Native.Interop;
using KhaozEngine.TileWorld;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_selection;

namespace KhaozEngine.Tests.WorldData;

internal sealed unsafe class TileOriginalCatalogReader
{
    private sealed record Source(string Name, bool IsFile, byte[] Utf8);

    private readonly Source[] _sources;
    internal khaoz_tiles_publication_info Info { get; }

    private TileOriginalCatalogReader(ulong token, ulong lineage, int count, Action<Action<int, Source>> supply)
    {
        _sources = new Source[count];
        khaoz_tiles_publication_info info;
        khaoz_tiles_refusal error;
        int status = khaoz_tiles_begin_catalog(token, (uint)count, &info, &error);
        CheckBuilding(lineage, status, info, error);
        supply((ordinal, source) =>
        {
            Append(token, lineage, ordinal, source);
            _sources[ordinal] = source;
        });
        status = khaoz_tiles_finish_catalog(token, &info, &error);
        TileNativeRefusal.ThrowIfFileFailed(status, error);
        if (info.lineage != lineage || info.selection != (uint)KHAOZ_TILES_COMPLETE || info.binding == 0)
            throw new InvalidDataException();
        Info = info;
    }

    internal static TileWorldCatalogs Load(TileOriginalReader reader, IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var ordered = paths.ToArray();
        return reader.LoadCatalog((token, lineage) => new(token, lineage, ordered.Length, append =>
            TileOriginalReader.LoadSources(ordered, (ordinal, path, json) =>
                append(ordinal, new(path, true, Encoding.UTF8.GetBytes(json))))));
    }

    internal static TileWorldCatalogs LoadLabels(TileOriginalReader reader, params (string Name, byte[] Text)[] labels) =>
        reader.LoadCatalog((token, lineage) => new(token, lineage, labels.Length, append =>
        {
            for (int i = 0; i < labels.Length; i++)
                append(i, new(labels[i].Name, false, labels[i].Text.ToArray()));
        }));

    internal TileOriginalCatalogReader Replay(ulong token, ulong lineage) => new(token, lineage, _sources.Length, append =>
    {
        for (int i = 0; i < _sources.Length; i++) append(i, _sources[i]);
    });

    private static void CheckBuilding(ulong lineage, int status, khaoz_tiles_publication_info info, khaoz_tiles_refusal error)
    {
        TileNativeRefusal.ThrowIfFileFailed(status, error);
        if (info.lineage != lineage || info.binding != 0 || info.selection != (uint)KHAOZ_TILES_BUILDING)
            throw new InvalidDataException();
    }

    private static void Append(ulong token, ulong lineage, int ordinal, Source source)
    {
        byte[] name = Encoding.UTF8.GetBytes(source.Name);
        fixed (byte* path = name, data = source.Utf8)
        {
            var input = new khaoz_tiles_catalog_source
            {
                byte_size = (uint)sizeof(khaoz_tiles_catalog_source), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                name = path, name_bytes = (uint)name.Length, bytes = data, count = (uint)source.Utf8.Length,
                is_file = source.IsFile ? 1u : 0u,
            };
            khaoz_tiles_publication_info info;
            khaoz_tiles_refusal error;
            int status = khaoz_tiles_load_catalog_source(token, (uint)ordinal, &input, &info, &error);
            CheckBuilding(lineage, status, info, error);
        }
    }

    internal static khaoz_tiles_read_context Context(ulong lineage, TileOriginalCatalogReader? catalog) => new()
    {
        byte_size = (uint)sizeof(khaoz_tiles_read_context), abi_version = KHAOZ_NATIVE_ABI_VERSION,
        expected_lineage = lineage, expected_binding = catalog?.Info.binding ?? 0,
    };

    internal TileCatalogRows Copy(ulong lease)
    {
        var context = Context(Info.lineage, this);
        khaoz_tiles_catalog_buffers buffers = default;
        khaoz_tiles_catalog_counts counts;
        khaoz_tiles_refusal error;
        int status = khaoz_tiles_copy_catalog(lease, &context, &buffers, &counts, &error);
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY || error.present != 0)
        {
            TileNativeRefusal.ThrowIfFileFailed(status, error);
            throw new InvalidDataException();
        }
        if (counts.lineage != Info.lineage || counts.binding != Info.binding ||
            counts.materials_required == 0 || counts.archetypes_required == 0)
            throw new InvalidDataException();
        var data = new byte[checked(counts.materials_required + counts.archetypes_required)];
        fixed (byte* dst = data)
        {
            buffers = new()
            {
                materials = dst, archetypes = dst + counts.materials_required,
                material_capacity = counts.materials_required, archetype_capacity = counts.archetypes_required,
            };
            status = khaoz_tiles_copy_catalog(lease, &context, &buffers, &counts, &error);
            TileNativeRefusal.ThrowIfFileFailed(status, error);
        }
        if (counts.lineage != Info.lineage || counts.binding != Info.binding ||
            counts.materials_written != buffers.material_capacity || counts.archetypes_written != buffers.archetype_capacity)
            throw new InvalidDataException();
        return TileCatalogRows.Decode(data);
    }
}
