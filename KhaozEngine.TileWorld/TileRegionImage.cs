using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed class TileRegionImage
{
    internal sealed class Observation(TileRegion original, TileRegionRows rows)
    {
        private readonly WeakReference<TileRegion> _identity = new(original);

        internal bool Matches(TileRegion region) => _identity.TryGetTarget(out var target) && region == target &&
            TileRegionImage.Matches(rows, region, TileReadScope.Full);

        internal static Observation Freeze(TileRegion body)
        {
            var staged = TileRegionRows.Stage(body);
            for (int i = 0; i < body.Planes.Length; i++)
                if (body.Planes[i] is null) staged.LayerCoverage[i] = 0;
            return new(body, TileRegionRows.Decode(staged.Encode()));
        }
    }

    private readonly TileRegionRows? _frozen;
    private readonly byte[]? _rows;
    private readonly byte[]? _canonical;

    internal RegionCoord Coord { get; }
    internal Observation? Baseline { get; }
    internal bool Present => _frozen is not null;
    internal ReadOnlySpan<byte> Rows => _rows;
    internal bool Complete => _frozen is { ObjectsCovered: true, MarkersCovered: true } &&
        Array.TrueForAll(_frozen.LayerCoverage, static mask => mask == TileRegionRows.AllLayers);
    internal bool CanonicalValid => _canonical is not null;
    internal ReadOnlySpan<byte> Canonical => _canonical;

    internal TileRegionImage(RegionCoord coord, TileRegion? region, in TileReadScope scope)
    {
        Coord = coord;
        if (region is null) return;
        var layers = new byte[region.Planes.Length];
        for (int i = 0; i < layers.Length; i++) layers[i] = scope.LayerMask(i);
        _rows = new TileRegionRows(region, 0, layers, scope.Objects, scope.Markers).Encode();
        _frozen = TileRegionRows.Decode(_rows);
        if (Complete) Baseline = new(region, _frozen);
        if (_frozen.CanonicalWritable)
            _canonical = TileRegionFile.WriteCanonical(TileRegionRows.Decode(_rows).Region);
    }

    internal bool Matches(TileRegion? region, in TileReadScope scope)
    {
        if (_frozen is null || region is null) return _frozen is null && region is null;
        return Matches(_frozen, region, scope);
    }

    internal static bool Matches(TileRegionRows frozen, TileRegion region, in TileReadScope scope)
    {
        var old = frozen.Region;
        if (old.Coord != region.Coord || old.Planes.Length != region.Planes.Length) return false;
        for (int i = 0; i < region.Planes.Length; i++)
        {
            byte mask = scope.LayerMask(i);
            if (mask == 0) continue;
            if ((mask & frozen.LayerCoverage[i]) != mask || region.Planes[i] is not { } plane ||
                !SameLayers(old.Planes[i], plane, mask)) return false;
        }
        if (scope.Objects)
        {
            if (!frozen.ObjectsCovered || old.Objects.Count != region.Objects.Count) return false;
            for (int i = 0; i < old.Objects.Count; i++)
            {
                var a = old.Objects[i];
                var b = region.Objects[i];
                if (a is null || b is null) { if (a != b) return false; continue; }
                if (a.Id != b.Id || a.ArchetypeId != b.ArchetypeId || a.X != b.X || a.Z != b.Z ||
                    a.Plane != b.Plane || a.Rotation != b.Rotation || !SameTags(a.Tags, b.Tags)) return false;
            }
        }
        if (scope.Markers)
        {
            if (!frozen.MarkersCovered || old.Markers.Count != region.Markers.Count) return false;
            for (int i = 0; i < old.Markers.Count; i++)
            {
                var a = old.Markers[i];
                var b = region.Markers[i];
                if (a is null || b is null) { if (a != b) return false; continue; }
                if (a.Name != b.Name || a.X != b.X || a.Z != b.Z || a.Plane != b.Plane ||
                    !SameTags(a.Tags, b.Tags)) return false;
            }
        }
        return true;
    }

    private static bool SameLayers(TilePlaneData a, TilePlaneData b, byte mask) =>
        ((mask & 1) == 0 || Same(a.Heights, b.Heights)) &&
        ((mask & 2) == 0 || Same(a.Underlay, b.Underlay)) &&
        ((mask & 4) == 0 || Same(a.Overlay, b.Overlay)) &&
        ((mask & 8) == 0 || Same(a.OverlayShape, b.OverlayShape)) &&
        ((mask & 16) == 0 || Same(a.OverlayRotation, b.OverlayRotation)) &&
        ((mask & 32) == 0 || Same(a.Settings, b.Settings));

    private static bool Same<T>(TileLayer<T>? a, TileLayer<T>? b) where T : unmanaged, IEquatable<T>
    {
        if (a is null || b is null) return a == b;
        using var left = a.Read();
        using var right = b.Read();
        return left.Values.SequenceEqual(right.Values);
    }

    internal static bool SameTags(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
    {
        if (a is null || b is null) return a == b;
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i] != b[i]) return false;
        return true;
    }
}
