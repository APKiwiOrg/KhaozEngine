using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal static class FrozenSavedWorldEncoder
{
    internal static byte[] Manifest(TileWorldDocument doc, IReadOnlyDictionary<RegionCoord, string> retained, bool includeAllocator = true)
    {
        var markers = new SortedDictionary<string, TileWorldManifestMarker>(StringComparer.Ordinal);
        var regions = new List<TileWorldManifestRegion>();
        foreach (TileRegion region in doc.Regions.Values.OrderBy(r => r.Coord.Rz).ThenBy(r => r.Coord.Rx))
        {
            var key = region.Coord;
            string hash = retained.TryGetValue(key, out string? raw)
                ? raw : TileWorldHash.OfRegionBytes(TileRegionFile.PreviewCanonical(region));
            regions.Add(new() { Rx = key.Rx, Rz = key.Rz, Hash = hash });
            foreach (TileMarker marker in region.Markers)
                markers[marker.Name] = new()
                {
                    Name = marker.Name, X = marker.X, Z = marker.Z, Plane = marker.Plane,
                    Tags = marker.Tags?.ToList(),
                };
        }
        var manifest = new TileWorldManifest
        {
            Schema = TileWorldFile.SchemaUri,
            FormatVersion = TileWorldFile.CurrentFormatVersion,
            Id = doc.Id,
            DisplayName = doc.DisplayName,
            TileSize = doc.TileSize,
            PlaneCount = doc.PlaneCount,
            PlaneHeight = doc.PlaneHeight,
            CatalogPaths = doc.CatalogPaths.ToList(),
            NextObjectId = includeAllocator ? doc.NextObjectId : 0,
            Regions = regions,
            Markers = markers.Values.ToList(),
            FoliageLayers = doc.FoliageLayers.Count == 0 ? null : doc.FoliageLayers.Select(TileWorldFile.FoliageToDto).ToList(),
            Clearance = doc.Clearance is null ? null : TileWorldFile.ClearanceToDto(doc.Clearance),
        };
        return JsonSerializer.SerializeToUtf8Bytes(manifest, TileWorldJson.Manifest);
    }
}
