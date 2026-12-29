using System;

namespace KhaozEngine.TileWorld;

public sealed partial class TilePlaneData
{
    internal TileNativeBlock? Block(int layer) => layer switch
    {
        0 => Heights?.Lend(),
        1 => Underlay?.Lend(),
        2 => Overlay?.Lend(),
        3 => OverlayShape?.Lend(),
        4 => OverlayRotation?.Lend(),
        5 => Settings?.Lend(),
        _ => throw new ArgumentOutOfRangeException(nameof(layer)),
    };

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

    internal void Install(int layer, TileNativeBlock? block)
    {
        switch (layer)
        {
            case 0: Heights = Share<short>(block); break;
            case 1: Underlay = Share<ushort>(block); break;
            case 2: Overlay = Share<ushort>(block); break;
            case 3: OverlayShape = Share<byte>(block); break;
            case 4: OverlayRotation = Share<byte>(block); break;
            case 5: Settings = Share<byte>(block); break;
            default: throw new ArgumentOutOfRangeException(nameof(layer));
        }
    }

    internal void Write(int layer, ReadOnlySpan<ushort> tiles, ReadOnlySpan<ushort> values)
    {
        if (tiles.IsEmpty) return;
        switch (layer)
        {
            case 0: Write(HeightsOrAlloc(), tiles, values, static value => unchecked((short)value)); break;
            case 1: Write(UnderlayOrAlloc(), tiles, values, static value => value); break;
            case 2: Write(OverlayOrAlloc(), tiles, values, static value => value); break;
            case 3: Write(OverlayShapeOrAlloc(), tiles, values, static value => (byte)value); break;
            case 4: Write(OverlayRotationOrAlloc(), tiles, values, static value => (byte)value); break;
            case 5: Write(SettingsOrAlloc(), tiles, values, static value => (byte)value); break;
            default: throw new ArgumentOutOfRangeException(nameof(layer));
        }
    }

    internal static string LayerName(int layer) => layer switch
    {
        0 => "heights",
        1 => "underlay",
        2 => "overlay",
        3 => "overlayShape",
        4 => "overlayRotation",
        5 => "settings",
        _ => throw new ArgumentOutOfRangeException(nameof(layer)),
    };

    private static TileLayer<T>? Share<T>(TileNativeBlock? block) where T : unmanaged, IEquatable<T> =>
        block is null ? null : TileLayer<T>.FromShared(block);

    private static void Write<T>(TileLayer<T> layer, ReadOnlySpan<ushort> tiles, ReadOnlySpan<ushort> values, Func<ushort, T> convert)
        where T : unmanaged, IEquatable<T>
    {
        for (int i = 0; i < tiles.Length; i++) layer[tiles[i]] = convert(values[i]);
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
