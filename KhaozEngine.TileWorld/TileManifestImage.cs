using System;
using System.Linq;
using static KhaozEngine.TileWorld.TileLiveImage;

namespace KhaozEngine.TileWorld;

/// <summary>The header of one capture. It keeps the foliage layers themselves, because a layer never changes.</summary>
internal sealed class TileManifestImage
{
    private readonly TileFoliageLayer[]? _foliage;
    private byte[]? _rows;

    /// <summary>Everything but the foliage.</summary>
    internal TileManifestRows Frozen { get; }

    /// <summary>The whole header as a patch sends it.</summary>
    internal byte[] Rows => _rows ??= _foliage switch
    {
        null => Frozen.Encode(TileBlockAction.Keep, null),
        [] => Frozen.Encode(TileBlockAction.Clear, null),
        _ => Frozen.Encode(TileBlockAction.Replace, [.. _foliage.Select(layer => TileWorldFile.FoliageToDto(layer, layer.Density))]),
    };

    internal TileManifestImage(TileWorldDocument document, in TileReadScope scope)
    {
        Frozen = TileManifestRows.Decode(TileManifestRows.Stage(document, scope with { Foliage = false }).Encode());
        if (scope.Foliage) _foliage = [.. document.FoliageLayers];
    }

    internal bool Matches(TileWorldDocument doc, in TileReadScope scope)
    {
        var m = Frozen.Manifest;
        if (m.Id != doc.Id || m.DisplayName != doc.DisplayName || !SameBits(m.TileSize, doc.TileSize) ||
            !SameBits(m.PlaneHeight, doc.PlaneHeight) || m.PlaneCount != doc.PlaneCount ||
            m.NextObjectId != doc.NextObjectId || !TileRegionImage.SameTags(m.CatalogPaths, doc.CatalogPaths) ||
            m.Regions.Count != doc.UnloadedRegionHashes.Count) return false;
        int index = 0;
        foreach (var (coord, hash) in doc.UnloadedRegionHashes)
        {
            var row = m.Regions[index++];
            if (row.Rx != coord.Rx || row.Rz != coord.Rz || row.Hash != hash) return false;
        }
        if (doc.Source is { } source ? !source.MatchesIndex(m.Markers) : m.Markers.Count != 0) return false;
        if (scope.Foliage)
        {
            if (_foliage is null || _foliage.Length != doc.FoliageLayers.Count) return false;
            for (int i = 0; i < _foliage.Length; i++)
                if (!SameLayer(_foliage[i], doc.FoliageLayers[i])) return false;
        }
        if (!scope.Clearance) return true;
        if (Frozen.Clearance == TileBlockAction.Keep) return false;
        if (m.Clearance is not { } a || doc.Clearance is not { } b)
            return m.Clearance is null && doc.Clearance is null;
        if (a.MeshRoot != b.MeshRoot || !SameBits(a.CellSize, b.CellSize) || a.WaiverTag != b.WaiverTag ||
            a.Rules.Count != b.Rules.Count) return false;
        for (int i = 0; i < a.Rules.Count; i++)
        {
            var x = a.Rules[i];
            var y = b.Rules[i];
            if (x.Name != y.Name || !SameBits(x.Tolerance, y.Tolerance) ||
                !TileRegionImage.SameTags(x.SubjectTags, y.SubjectTags) ||
                !TileRegionImage.SameTags(x.ObstacleTags, y.ObstacleTags)) return false;
        }
        return true;
    }

    private static bool SameLayer(TileFoliageLayer a, TileFoliageLayer b)
    {
        if (a == b) return true;
        if (a.Id != b.Id || a.Plane != b.Plane || !SameBits(a.OriginX, b.OriginX) || !SameBits(a.OriginZ, b.OriginZ) ||
            !SameBits(a.CellSize, b.CellSize) || a.Width != b.Width || a.Height != b.Height || a.Seed != b.Seed ||
            !SameBits(a.Spacing, b.Spacing) || !SameBits(a.ScaleMin, b.ScaleMin) || !SameBits(a.ScaleMax, b.ScaleMax) ||
            !SameBits(a.RootOffset, b.RootOffset) || a.ExcludeIndoors != b.ExcludeIndoors ||
            a.ExcludeSolidObjects != b.ExcludeSolidObjects || !SameBits(a.DoorClearance, b.DoorClearance) ||
            !SameBits(a.EdgeFade, b.EdgeFade) || a.Archetypes.Count != b.Archetypes.Count ||
            a.AllowedUnderlays.Count != b.AllowedUnderlays.Count) return false;
        for (int i = 0; i < a.Archetypes.Count; i++)
            if (a.Archetypes[i].Id != b.Archetypes[i].Id || !SameBits(a.Archetypes[i].Weight, b.Archetypes[i].Weight))
                return false;
        for (int i = 0; i < a.AllowedUnderlays.Count; i++)
            if (a.AllowedUnderlays[i] != b.AllowedUnderlays[i]) return false;
        return a.Density.AsSpan().SequenceEqual(b.Density);
    }
}
