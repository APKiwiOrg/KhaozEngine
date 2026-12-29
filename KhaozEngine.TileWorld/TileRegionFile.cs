using System;
using System.Linq;
using System.Text.Json;

namespace KhaozEngine.TileWorld;

/// <summary>Encodes canonical region bytes for saved-content comparison.</summary>
internal static class TileRegionFile
{
    internal static byte[] PreviewCanonical(TileRegion region)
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
                Heights = TileLayerCodec.Encode(Keep(p.Heights, i == 0)),
                Underlay = TileLayerCodec.Encode(Keep(p.Underlay)),
                Overlay = TileLayerCodec.Encode(Keep(p.Overlay)),
                OverlayShape = TileLayerCodec.Encode(Keep(p.OverlayShape)),
                OverlayRotation = TileLayerCodec.Encode(Keep(p.OverlayRotation)),
                Settings = TileLayerCodec.Encode(Keep(p.Settings)),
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

    private static TileLayer<T>? Keep<T>(TileLayer<T>? layer, bool omitZeros = true) where T : unmanaged, IEquatable<T> =>
        omitZeros && layer is not null && TilePlaneData.IsAllZero(layer) ? null : layer;
}
