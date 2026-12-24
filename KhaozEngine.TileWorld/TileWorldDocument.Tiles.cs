using System;

namespace KhaozEngine.TileWorld;

public sealed partial class TileWorldDocument
{
    TilePlaneData? PlaneAt(int x, int z, int plane)
    {
        RequirePlane(plane);
        return RegionAt(x, z)?.Plane(plane);
    }

    TileRegion WritableRegionAt(int x, int z, int plane)
    {
        RequirePlane(plane);
        return RequireRegion(x, z);
    }

    // The layer comes as an argument, so a first layer that cannot be made leaves the region unmarked.
    static void Write<T>(TileRegion region, TileLayer<T> layer, int x, int z, T value) where T : unmanaged, IEquatable<T>
    {
        region.Dirty = true;
        layer[LocalIndex(x, z)] = value;
    }

    static int LocalIndex(int x, int z) =>
        TilePlaneData.Index(RegionCoord.FloorMod(x, TileRegion.Size), RegionCoord.FloorMod(z, TileRegion.Size));

    /// <summary>Ground material id at this tile, 0 outside any loaded region.</summary>
    public ushort GetUnderlay(int x, int z, int plane) => PlaneAt(x, z, plane)?.Underlay?[LocalIndex(x, z)] ?? 0;
    /// <summary>Sets the ground material id, allocating the layer on first write.</summary>
    public void SetUnderlay(int x, int z, int plane, ushort id)
    {
        TileRegion r = WritableRegionAt(x, z, plane);
        Write(r, r.Plane(plane).UnderlayOrAlloc(), x, z, id);
    }

    /// <summary>Overlay material id at this tile, 0 for none.</summary>
    public ushort GetOverlay(int x, int z, int plane) => PlaneAt(x, z, plane)?.Overlay?[LocalIndex(x, z)] ?? 0;
    /// <summary>Sets the overlay material id, allocating the layer on first write.</summary>
    public void SetOverlay(int x, int z, int plane, ushort id)
    {
        TileRegion r = WritableRegionAt(x, z, plane);
        Write(r, r.Plane(plane).OverlayOrAlloc(), x, z, id);
    }

    /// <summary>How the overlay cuts this tile, Full outside any loaded region.</summary>
    public TileOverlayShape GetOverlayShape(int x, int z, int plane) =>
        (TileOverlayShape)(PlaneAt(x, z, plane)?.OverlayShape?[LocalIndex(x, z)] ?? 0);
    /// <summary>Sets the overlay cut shape, allocating the layer on first write.</summary>
    public void SetOverlayShape(int x, int z, int plane, TileOverlayShape shape)
    {
        TileRegion r = WritableRegionAt(x, z, plane);
        Write(r, r.Plane(plane).OverlayShapeOrAlloc(), x, z, (byte)shape);
    }

    /// <summary>Quarter turns applied to the overlay shape, 0..3.</summary>
    public int GetOverlayRotation(int x, int z, int plane) => PlaneAt(x, z, plane)?.OverlayRotation?[LocalIndex(x, z)] ?? 0;
    /// <summary>Sets the overlay quarter turns, masked into 0..3.</summary>
    public void SetOverlayRotation(int x, int z, int plane, int rotation)
    {
        TileRegion r = WritableRegionAt(x, z, plane);
        Write(r, r.Plane(plane).OverlayRotationOrAlloc(), x, z, (byte)(rotation & 3));
    }

    /// <summary>Authored flags on this tile, None outside any loaded region.</summary>
    public TileSettings GetSettings(int x, int z, int plane) => (TileSettings)(PlaneAt(x, z, plane)?.Settings?[LocalIndex(x, z)] ?? 0);
    /// <summary>Sets the authored flags, allocating the layer on first write.</summary>
    public void SetSettings(int x, int z, int plane, TileSettings settings)
    {
        TileRegion r = WritableRegionAt(x, z, plane);
        Write(r, r.Plane(plane).SettingsOrAlloc(), x, z, (byte)settings);
    }
}
