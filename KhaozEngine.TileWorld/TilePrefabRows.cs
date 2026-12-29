using System;
using System.Collections.Generic;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_file_data_kind;

namespace KhaozEngine.TileWorld;

internal static class TilePrefabRows
{
    internal static unsafe TilePrefab Read(string path) =>
        Decode(TileDetachedFile.Read(path, khaoz_tiles_open_prefab, KHAOZ_TILES_FILE_PREFAB_ROWS));

    private static TilePrefab Decode(ReadOnlySpan<byte> bytes)
    {
        var row = new TileManifestRows.Reader(bytes);
        var prefab = new TilePrefab
        {
            Name = row.Text(180)!,
            Width = row.Int(181),
            Height = row.Int(182),
            PlaneCount = row.Int(183),
            Planes = List<TilePrefabPlane?>(184, ref row, static (ref TileManifestRows.Reader plane) => new TilePrefabPlane
            {
                HeightsRelative = plane.LayerArray<short>(187),
                Underlay = plane.LayerArray<ushort>(188),
                Overlay = plane.LayerArray<ushort>(189),
                OverlayShape = plane.LayerArray<byte>(190),
                OverlayRotation = plane.LayerArray<byte>(191),
                Settings = plane.LayerArray<byte>(192),
            }),
            Objects = List(193, ref row, static (ref TileManifestRows.Reader item) => new TilePrefabObject
            {
                ArchetypeId = item.Text(196)!,
                X = item.Int(197),
                Z = item.Int(198),
                Plane = item.Int(199),
                Rotation = item.Int(200),
                SizeX = item.Int(201),
                SizeZ = item.Int(202),
                Tags = item.Tags(203),
            }),
            Markers = List(205, ref row, static (ref TileManifestRows.Reader item) => new TilePrefabMarker
            {
                Name = item.Text(208)!,
                X = item.Int(209),
                Z = item.Int(210),
                Plane = item.Int(211),
                Tags = item.Tags(212),
            }),
        };
        row.End();
        return prefab;
    }

    private delegate T ReadRow<T>(ref TileManifestRows.Reader row) where T : class?;

    private static List<T> List<T>(uint field, ref TileManifestRows.Reader row, ReadRow<T> read) where T : class?
    {
        if (!row.Bool(field)) return [];
        int count = row.Count(field + 1);
        var items = new List<T>(count);
        for (int i = 0; i < count; i++)
            items.Add(row.Bool(field + 2) ? read(ref row) : default!);
        return items;
    }
}
