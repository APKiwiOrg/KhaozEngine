using System;
using System.Linq;
using System.Text.Json;

namespace KhaozEngine.TileWorld;

/// <summary>Region file bytes: canonical write (compact, sorted content) and checked parse.</summary>
internal static class TileRegionFile
{
    public static byte[] WriteCanonical(TileRegion region)
    {
        region.Trim();
        return Write(region, omitZeros: false);
    }

    internal static byte[] PreviewCanonical(TileRegion region) => Write(region, omitZeros: true);

    private static byte[] Write(TileRegion region, bool omitZeros)
    {
        var dto = new TileRegionFileDto { Rx = region.Coord.Rx, Rz = region.Coord.Rz };
        for (int i = 0; i < region.Planes.Length; i++)
        {
            TilePlaneData p = region.Planes[i];
            if (p.IsEmpty)
            {
                dto.Planes.Add(null);
                continue;
            }
            var plane = new TileRegionPlaneDto
            {
                Heights = TileLayerCodec.Encode(Keep(p.Heights, omitZeros && i == 0)),
                Underlay = TileLayerCodec.Encode(Keep(p.Underlay, omitZeros)),
                Overlay = TileLayerCodec.Encode(Keep(p.Overlay, omitZeros)),
                OverlayShape = TileLayerCodec.Encode(Keep(p.OverlayShape, omitZeros)),
                OverlayRotation = TileLayerCodec.Encode(Keep(p.OverlayRotation, omitZeros)),
                Settings = TileLayerCodec.Encode(Keep(p.Settings, omitZeros)),
            };
            dto.Planes.Add(plane is { Heights: null, Underlay: null, Overlay: null, OverlayShape: null, OverlayRotation: null, Settings: null }
                ? null : plane);
        }
        dto.Objects = region.Objects
            .OrderBy(o => o.Plane).ThenBy(o => o.Z).ThenBy(o => o.X).ThenBy(o => o.Id)
            .Select(o => new TileObjectDto { Id = o.Id, ArchetypeId = o.ArchetypeId, X = o.X, Z = o.Z, Plane = o.Plane, Rotation = o.Rotation & 3, Tags = o.Tags is { Count: > 0 } tags ? tags.ToList() : null })
            .ToList();
        dto.Markers = region.Markers
            .OrderBy(m => m.Plane).ThenBy(m => m.Z).ThenBy(m => m.X).ThenBy(m => m.Name, StringComparer.Ordinal)
            .Select(m => new TileMarkerDto { Name = m.Name, X = m.X, Z = m.Z, Plane = m.Plane, Tags = m.Tags is { Count: > 0 } tags ? tags.ToList() : null })
            .ToList();
        return JsonSerializer.SerializeToUtf8Bytes(dto, TileWorldJson.Region);
    }

    private static TileLayer<T>? Keep<T>(TileLayer<T>? layer, bool omitZeros) where T : unmanaged, IEquatable<T> =>
        omitZeros && layer is not null && TilePlaneData.IsAllZero(layer) ? null : layer;

    public static TileRegion Parse(ReadOnlySpan<byte> bytes, RegionCoord expected, int planeCount, string sourceName)
    {
        TileRegionFileDto dto;
        try
        {
            dto = JsonSerializer.Deserialize<TileRegionFileDto>(bytes, TileWorldJson.Region)
                ?? throw new TileWorldException(TileWorldRefusal.RegionFileEmpty, $"{sourceName}: empty region file")
                { SourceName = sourceName };
        }
        catch (JsonException ex)
        {
            throw new TileWorldException(TileWorldRefusal.RegionJsonMalformed, $"{sourceName}: {ex.Message}", ex)
            { SourceName = sourceName, Field = ex.Path };
        }
        if (dto.Rx != expected.Rx || dto.Rz != expected.Rz)
            throw new TileWorldException(TileWorldRefusal.RegionCoordinateMismatch, $"{sourceName}: file says region ({dto.Rx}, {dto.Rz}), manifest says {expected}")
            { SourceName = sourceName, Region = expected, ActualRegion = new RegionCoord(dto.Rx, dto.Rz) };
        if (dto.Planes.Count != planeCount)
            throw new TileWorldException(TileWorldRefusal.RegionPlaneCountMismatch, $"{sourceName}: {dto.Planes.Count} planes, the world has {planeCount}")
            { SourceName = sourceName, Region = expected, ActualPlaneCount = dto.Planes.Count, ExpectedPlaneCount = planeCount };

        var region = new TileRegion(expected, planeCount);
        for (int i = 0; i < planeCount; i++)
        {
            TileRegionPlaneDto? pd = dto.Planes[i];
            if (pd is null) continue;
            TilePlaneData p = region.Planes[i];
            const int n = TileRegion.TileCount;
            if (pd.Heights is not null) p.Heights = TileLayerCodec.Decode<short>(pd.Heights, n, "heights", sourceName, i);
            if (pd.Underlay is not null) p.Underlay = TileLayerCodec.Decode<ushort>(pd.Underlay, n, "underlay", sourceName, i);
            if (pd.Overlay is not null) p.Overlay = TileLayerCodec.Decode<ushort>(pd.Overlay, n, "overlay", sourceName, i);
            if (pd.OverlayShape is not null) p.OverlayShape = TileLayerCodec.Decode<byte>(pd.OverlayShape, n, "overlayShape", sourceName, i);
            if (pd.OverlayRotation is not null) p.OverlayRotation = TileLayerCodec.Decode<byte>(pd.OverlayRotation, n, "overlayRotation", sourceName, i);
            if (pd.Settings is not null) p.Settings = TileLayerCodec.Decode<byte>(pd.Settings, n, "settings", sourceName, i);
        }
        TileRect rect = expected.Rect;
        foreach (TileObjectDto o in dto.Objects)
        {
            if (!rect.Contains(o.X, o.Z))
                throw new TileWorldException(TileWorldRefusal.RegionObjectOutsideBounds, $"{sourceName}: object {o.Id} at ({o.X}, {o.Z}) is outside region {expected}")
                { SourceName = sourceName, Region = expected, ObjectId = o.Id, ArchetypeId = o.ArchetypeId, Tile = new TileCoord(o.X, o.Z, o.Plane) };
            if ((uint)o.Plane >= (uint)planeCount)
                throw new TileWorldException(TileWorldRefusal.RegionObjectPlaneOutsideRange, $"{sourceName}: object {o.Id} is on plane {o.Plane}, the world has {planeCount}")
                { SourceName = sourceName, Region = expected, ObjectId = o.Id, ArchetypeId = o.ArchetypeId, Plane = o.Plane, PlaneCount = planeCount };
            region.Objects.Add(new TileObject { Id = o.Id, ArchetypeId = o.ArchetypeId, X = o.X, Z = o.Z, Plane = o.Plane, Rotation = o.Rotation & 3, Tags = o.Tags });
        }
        foreach (TileMarkerDto m in dto.Markers)
        {
            if (!rect.Contains(m.X, m.Z))
                throw new TileWorldException(TileWorldRefusal.RegionMarkerOutsideBounds, $"{sourceName}: marker '{m.Name}' at ({m.X}, {m.Z}) is outside region {expected}")
                { SourceName = sourceName, Region = expected, MarkerName = m.Name, Tile = new TileCoord(m.X, m.Z, m.Plane) };
            if ((uint)m.Plane >= (uint)planeCount)
                throw new TileWorldException(TileWorldRefusal.RegionMarkerPlaneOutsideRange, $"{sourceName}: marker '{m.Name}' is on plane {m.Plane}, the world has {planeCount}")
                { SourceName = sourceName, Region = expected, MarkerName = m.Name, Plane = m.Plane, PlaneCount = planeCount };
            region.Markers.Add(new TileMarker { Name = m.Name, X = m.X, Z = m.Z, Plane = m.Plane, Tags = m.Tags });
        }
        return region;
    }
}
