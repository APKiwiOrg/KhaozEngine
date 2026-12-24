using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>One region as a capture found it. It shares the covered layers with the document and copies everything else.</summary>
internal sealed class TileRegionImage
{
    internal sealed class Observation(TileRegion original, TileRegionRows rows)
    {
        private readonly WeakReference<TileRegion> _identity = new(original);

        internal bool Matches(TileRegion region) => _identity.TryGetTarget(out var target) && region == target &&
            TileRegionImage.Matches(rows, region, TileReadScope.Full);

        internal static Observation Freeze(TileRegion body)
        {
            var layers = new byte[body.Planes.Length];
            for (int i = 0; i < layers.Length; i++) layers[i] = body.Planes[i] is null ? (byte)0 : TileRegionRows.AllLayers;
            return new(body, Share(body, layers, objects: true, markers: true));
        }
    }

    internal RegionCoord Coord { get; }
    /// <summary>Null for a region that is not resident. Nobody writes to it.</summary>
    internal TileRegionRows? Frozen { get; }
    /// <summary>Null for a region that was not captured whole.</summary>
    internal Observation? Baseline { get; }
    internal bool Present => Frozen is not null;
    internal bool Complete => Frozen is { ObjectsCovered: true, MarkersCovered: true } &&
        Array.TrueForAll(Frozen.LayerCoverage, static mask => mask == TileRegionRows.AllLayers);

    internal TileRegionImage(RegionCoord coord, TileRegion? region, in TileReadScope scope)
    {
        Coord = coord;
        if (region is null) return;
        var layers = new byte[region.Planes.Length];
        for (int i = 0; i < layers.Length; i++) layers[i] = scope.LayerMask(i);
        Frozen = Share(region, layers, scope.Objects, scope.Markers);
        if (Complete) Baseline = new(region, Frozen);
    }

    /// <summary>The canonical text, or nothing when the region cannot be written. It is made from planes of its own, because writing trims them.</summary>
    internal byte[] WriteCanonical()
    {
        if (Frozen is not { CanonicalWritable: true, Region: var frozen }) return [];
        var shell = new TileRegion(frozen.Coord, frozen.Planes.Length);
        for (int i = 0; i < shell.Planes.Length; i++)
        {
            var plane = frozen.Planes[i];
            shell.Planes[i] = new()
            {
                Heights = plane.Heights, Underlay = plane.Underlay, Overlay = plane.Overlay,
                OverlayShape = plane.OverlayShape, OverlayRotation = plane.OverlayRotation, Settings = plane.Settings,
            };
        }
        shell.Objects.AddRange(frozen.Objects);
        shell.Markers.AddRange(frozen.Markers);
        return TileRegionFile.WriteCanonical(shell);
    }

    private static TileRegionRows Share(TileRegion region, byte[] layers, bool objects, bool markers)
    {
        var copy = new TileRegion(region.Coord, region.Planes.Length);
        for (int i = 0; i < layers.Length; i++)
        {
            byte mask = layers[i];
            if (mask == 0) continue;
            var plane = region.Planes[i];
            copy.Planes[i] = new()
            {
                Heights = (mask & 1) != 0 ? plane.Heights?.Share() : null,
                Underlay = (mask & 2) != 0 ? plane.Underlay?.Share() : null,
                Overlay = (mask & 4) != 0 ? plane.Overlay?.Share() : null,
                OverlayShape = (mask & 8) != 0 ? plane.OverlayShape?.Share() : null,
                OverlayRotation = (mask & 16) != 0 ? plane.OverlayRotation?.Share() : null,
                Settings = (mask & 32) != 0 ? plane.Settings?.Share() : null,
            };
        }
        if (objects)
        {
            copy.Objects.Capacity = region.Objects.Count;
            foreach (var placed in region.Objects)
                copy.Objects.Add(placed is null ? null! : new()
                {
                    Id = placed.Id, ArchetypeId = placed.ArchetypeId, X = placed.X, Z = placed.Z, Plane = placed.Plane,
                    Rotation = placed.Rotation, Tags = placed.Tags is { } tags ? [.. tags] : null,
                });
        }
        if (markers)
            foreach (var marker in region.Markers)
                copy.Markers.Add(marker is null ? null! : new()
                {
                    Name = marker.Name, X = marker.X, Z = marker.Z, Plane = marker.Plane,
                    Tags = marker.Tags is { } tags ? [.. tags] : null,
                });
        return new(copy, 0, layers, objects, markers);
    }

    internal bool Matches(TileRegion? region, in TileReadScope scope)
    {
        if (Frozen is null || region is null) return Frozen is null && region is null;
        return Matches(Frozen, region, scope);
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
        // The buffer of the frozen side carries the mark, so nobody has written it since.
        return left.SameBuffer(right) || left.Values.SequenceEqual(right.Values);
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
