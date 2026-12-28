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
        if (prefab.PlaneCount > TileWriteBudget.Planes)
            throw TileWriteBudget.Limit(path, "planeCount", prefab.PlaneCount, TileWriteBudget.Planes);
        long corners = (prefab.Width + 1L) * (prefab.Height + 1L);
        if (prefab.Width > 0 && prefab.Height > 0 && corners > TileWriteBudget.PrefabSamples)
            throw new TileWorldException(TileWorldRefusal.PrefabFootprintTooLarge, $"{path}: prefab footprint exceeds the sample limit.")
            {
                SourceName = path, PrefabName = prefab.Name, Width = prefab.Width, Height = prefab.Height,
                Actual = corners, Limit = TileWriteBudget.PrefabSamples,
            };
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
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        TileWorldFile.WriteAtomic(path, bytes);
    }

    /// <summary>Reads a prefab back, throwing a <see cref="TileWorldException"/> with its
    /// <see cref="TileWorldException.Reason"/> and file path in <see cref="TileWorldException.SourceName"/>
    /// on malformed or inconsistent content. Shape refusals also carry the known
    /// <see cref="TileWorldException.PrefabName"/>. Dense-layer refusals retain their codec reason.</summary>
    public static TilePrefab Load(string path)
    {
        PrefabDto dto;
        try { dto = JsonSerializer.Deserialize<PrefabDto>(File.ReadAllBytes(path), TileWorldJson.Manifest) ?? throw new TileWorldException(TileWorldRefusal.PrefabEmpty, $"{path}: empty prefab") { SourceName = path }; }
        catch (JsonException ex) { throw new TileWorldException(TileWorldRefusal.PrefabJsonMalformed, $"{path}: {ex.Message}", ex) { SourceName = path, Field = ex.Path }; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new TileWorldException(TileWorldRefusal.PrefabReadFailed, $"{path}: cannot read prefab. {ex.Message}", ex) { SourceName = path }; }
        List<PlaneDto?> planes = dto.Planes ?? new();
        if (dto.Width < 1 || dto.Height < 1 || dto.PlaneCount < 1 || planes.Count != dto.PlaneCount)
        {
            TileWorldRefusal reason = dto.Width < 1 || dto.Height < 1 ? TileWorldRefusal.PrefabSizeNonPositive
                : dto.PlaneCount < 1 ? TileWorldRefusal.PrefabPlaneCountNonPositive
                : TileWorldRefusal.PrefabPlaneCountMismatch;
            throw new TileWorldException(reason, $"{path}: prefab dimensions are inconsistent")
            {
                SourceName = path,
                PrefabName = dto.Name,
                Width = reason == TileWorldRefusal.PrefabSizeNonPositive ? dto.Width : null,
                Height = reason == TileWorldRefusal.PrefabSizeNonPositive ? dto.Height : null,
                PlaneCount = reason == TileWorldRefusal.PrefabPlaneCountNonPositive ? dto.PlaneCount : null,
                ActualPlaneCount = reason == TileWorldRefusal.PrefabPlaneCountMismatch ? planes.Count : null,
                ExpectedPlaneCount = reason == TileWorldRefusal.PrefabPlaneCountMismatch ? dto.PlaneCount : null,
            };
        }
        int tiles = dto.Width * dto.Height, corners = (dto.Width + 1) * (dto.Height + 1);
        var prefab = new TilePrefab { Name = dto.Name, Width = dto.Width, Height = dto.Height, PlaneCount = dto.PlaneCount, Objects = dto.Objects ?? new(), Markers = dto.Markers ?? new() };
        // The plane is checked alongside the footprint, and for the same reason: a hand-written "plane": -1 is
        // as far outside the prefab as a hand-written x of -1, and catching it here names the FILE rather than
        // letting a stamp discover it after it has already written the layers.
        foreach (TilePrefabObject o in prefab.Objects)
        {
            if (!InFootprint(prefab, o.X, o.Z))
                throw new TileWorldException(TileWorldRefusal.PrefabObjectOutsideBounds, $"{path}: object '{o.ArchetypeId}' at ({o.X}, {o.Z}) is outside the {prefab.Width}x{prefab.Height} prefab")
                { SourceName = path, PrefabName = prefab.Name, ArchetypeId = o.ArchetypeId, Tile = new TileCoord(o.X, o.Z, o.Plane), Width = prefab.Width, Height = prefab.Height };
            if ((uint)o.Plane >= (uint)prefab.PlaneCount)
                throw new TileWorldException(TileWorldRefusal.PrefabObjectPlaneOutsideRange, $"{path}: object '{o.ArchetypeId}' at ({o.X}, {o.Z}) is on plane {o.Plane}, the prefab has {prefab.PlaneCount}")
                { SourceName = path, PrefabName = prefab.Name, ArchetypeId = o.ArchetypeId, Plane = o.Plane, PlaneCount = prefab.PlaneCount, Tile = new TileCoord(o.X, o.Z, o.Plane) };
        }
        foreach (TilePrefabMarker m in prefab.Markers)
        {
            if (!InFootprint(prefab, m.X, m.Z))
                throw new TileWorldException(TileWorldRefusal.PrefabMarkerOutsideBounds, $"{path}: marker '{m.Name}' at ({m.X}, {m.Z}) is outside the {prefab.Width}x{prefab.Height} prefab")
                { SourceName = path, PrefabName = prefab.Name, MarkerName = m.Name, Tile = new TileCoord(m.X, m.Z, m.Plane), Width = prefab.Width, Height = prefab.Height };
            if ((uint)m.Plane >= (uint)prefab.PlaneCount)
                throw new TileWorldException(TileWorldRefusal.PrefabMarkerPlaneOutsideRange, $"{path}: marker '{m.Name}' at ({m.X}, {m.Z}) is on plane {m.Plane}, the prefab has {prefab.PlaneCount}")
                { SourceName = path, PrefabName = prefab.Name, MarkerName = m.Name, Plane = m.Plane, PlaneCount = prefab.PlaneCount, Tile = new TileCoord(m.X, m.Z, m.Plane) };
        }
        for (int i = 0; i < planes.Count; i++)
        {
            PlaneDto? p = planes[i];
            prefab.Planes.Add(p is null ? null : new TilePrefabPlane
            {
                HeightsRelative = p.HeightsRelative is null ? null : TileLayerCodec.DecodeShorts(p.HeightsRelative, corners, "heights", path, i),
                Underlay = p.Underlay is null ? null : TileLayerCodec.DecodeUShorts(p.Underlay, tiles, "underlay", path, i),
                Overlay = p.Overlay is null ? null : TileLayerCodec.DecodeUShorts(p.Overlay, tiles, "overlay", path, i),
                OverlayShape = p.OverlayShape is null ? null : TileLayerCodec.DecodeBytes(p.OverlayShape, tiles, "overlayShape", path, i),
                OverlayRotation = p.OverlayRotation is null ? null : TileLayerCodec.DecodeBytes(p.OverlayRotation, tiles, "overlayRotation", path, i),
                Settings = p.Settings is null ? null : TileLayerCodec.DecodeBytes(p.Settings, tiles, "settings", path, i),
            });
        }
        return prefab;
    }

    static bool InFootprint(TilePrefab p, int x, int z) => x >= 0 && x < p.Width && z >= 0 && z < p.Height;
}
