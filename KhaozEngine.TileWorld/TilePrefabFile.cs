using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace KhaozEngine.TileWorld;

/// <summary>Prefab JSON: dense arrays as base64 like region files, indented for git.</summary>
public static class TilePrefabFile
{
    sealed class PlaneDto
    {
        public string? HeightsRelative { get; set; }
        public string? Underlay { get; set; }
        public string? Overlay { get; set; }
        public string? OverlayShape { get; set; }
        public string? OverlayRotation { get; set; }
        public string? Settings { get; set; }
    }

    sealed class PrefabDto
    {
        public string Name { get; set; } = "";
        public int Width { get; set; }
        public int Height { get; set; }
        public int PlaneCount { get; set; }
        // Nullable on purpose: a hand-written prefab may omit an array or spell it "null", and that must land as
        // an empty list rather than a null field on a non-nullable property that blows up two calls later.
        public List<PlaneDto?>? Planes { get; set; }
        public List<TilePrefabObject>? Objects { get; set; }
        public List<TilePrefabMarker>? Markers { get; set; }
    }

    /// <summary>Writes the prefab to <paramref name="path"/>, creating the directory and replacing atomically.</summary>
    public static void Save(TilePrefab prefab, string path)
    {
        ArgumentNullException.ThrowIfNull(prefab);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string destination = Path.GetFullPath(path);
        if (TilePendingSave.Backend is not null)
        {
            TileNativePrefabSave.Save(prefab, path, destination);
            return;
        }
        CheckWriteLimits(prefab, path);
        bool check = TileWriteBudget.Prefab(prefab).NeedsExact(TileWriteBudget.PrefabBytes);
        var dto = new PrefabDto
        {
            Name = prefab.Name,
            Width = prefab.Width,
            Height = prefab.Height,
            PlaneCount = prefab.PlaneCount,
            Objects = prefab.Objects,
            Markers = prefab.Markers,
            Planes = prefab.Planes.Select(p => p is null ? null : new PlaneDto
            {
                HeightsRelative = p.HeightsRelative is null ? null : TileLayerCodec.Encode(p.HeightsRelative),
                Underlay = p.Underlay is null ? null : TileLayerCodec.Encode(p.Underlay),
                Overlay = p.Overlay is null ? null : TileLayerCodec.Encode(p.Overlay),
                OverlayShape = p.OverlayShape is null ? null : TileLayerCodec.Encode(p.OverlayShape),
                OverlayRotation = p.OverlayRotation is null ? null : TileLayerCodec.Encode(p.OverlayRotation),
                Settings = p.Settings is null ? null : TileLayerCodec.Encode(p.Settings),
            }).ToList(),
        };
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(dto, TileWorldJson.Manifest);
        if (check) TileWriteBudget.Check(bytes, TileWriteBudget.PrefabBytes, path);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        TileWorldFile.WriteAtomic(destination, bytes, shortScratchName: true);
    }

    internal static void CheckWriteLimits(TilePrefab prefab, string path)
    {
        if (prefab.PlaneCount > TileWriteBudget.Planes)
            throw TileWriteBudget.Limit(path, "planeCount", prefab.PlaneCount, TileWriteBudget.Planes);
        long corners = (prefab.Width + 1L) * (prefab.Height + 1L);
        if (prefab.Width > 0 && prefab.Height > 0 && corners > TileWriteBudget.PrefabSamples)
            throw new TileWorldException(TileWorldRefusal.PrefabFootprintTooLarge, $"{TileRefusalDetails.Location(path)}: prefab footprint exceeds the sample limit.")
            {
                SourceName = path, PrefabName = prefab.Name, Width = prefab.Width, Height = prefab.Height,
                Actual = corners, Limit = TileWriteBudget.PrefabSamples,
            };
    }

    /// <summary>Reads an editable prefab from a file through the native worlddata reader.</summary>
    public static TilePrefab Load(string path) => TilePrefabRows.Read(path);

    internal static void ReadJsonForDiagnosis(byte[] bytes) =>
        _ = JsonSerializer.Deserialize<PrefabDto>(bytes, TileWorldJson.Manifest);
}
