using System;

namespace KhaozEngine.TileWorld;

public sealed partial class TilePlaneData
{
    internal TilePlaneMark Mark()
    {
        var blocks = new TileNativeBlock?[LayerCount];
        MarkLayers(blocks);
        return new(this, [_heights, _underlay, _overlay, _overlayShape, _overlayRotation, _settings], blocks);
    }

    internal void PutBack(TilePlaneMark mark, TileRollbackItems items)
    {
        Release(ref _heights);
        Release(ref _underlay);
        Release(ref _overlay);
        Release(ref _overlayShape);
        Release(ref _overlayRotation);
        Release(ref _settings);

        _heights = Restore<short>(mark, 0, items);
        _underlay = Restore<ushort>(mark, 1, items);
        _overlay = Restore<ushort>(mark, 2, items);
        _overlayShape = Restore<byte>(mark, 3, items);
        _overlayRotation = Restore<byte>(mark, 4, items);
        _settings = Restore<byte>(mark, 5, items);
    }

    private TileLayer<T>? Restore<T>(TilePlaneMark mark, int slot, TileRollbackItems items) where T : unmanaged, IEquatable<T>
    {
        if (mark.Layers[slot] is not TileLayer<T> original) return null;
        var layer = items.Get(original);
        layer.Plane?.Unlink(layer);
        layer.PutBack(mark.Blocks[slot]!);
        layer.Plane = this;
        return layer;
    }

    private void Unlink<T>(TileLayer<T> layer) where T : unmanaged, IEquatable<T>
    {
        if (ReferenceEquals(layer, _heights)) Release(ref _heights);
        else if (ReferenceEquals(layer, _underlay)) Release(ref _underlay);
        else if (ReferenceEquals(layer, _overlay)) Release(ref _overlay);
        else if (ReferenceEquals(layer, _overlayShape)) Release(ref _overlayShape);
        else if (ReferenceEquals(layer, _overlayRotation)) Release(ref _overlayRotation);
        else if (ReferenceEquals(layer, _settings)) Release(ref _settings);
    }

    private static void Release<T>(ref TileLayer<T>? slot) where T : unmanaged, IEquatable<T>
    {
        if (slot is not null) slot.Plane = null;
        slot = null;
    }
}
