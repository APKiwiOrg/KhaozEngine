using System;

namespace KhaozEngine.TileWorld;

/// <summary>Authored per-tile flags. Bits 5-7 are free. Collision is DERIVED from these plus objects, never
/// authored here (see the collision baker).</summary>
[Flags]
public enum TileSettings : byte
{
    None = 0,
    /// <summary>Impassable ground (water, cliff face).</summary>
    Blocked = 1,
    /// <summary>Standing here hides roofs on the planes above (the OSRS global roof-hide trigger).</summary>
    Indoors = 2,
    /// <summary>Reserved for the over/under bridge plane trick. No semantics in this program.</summary>
    Bridge = 4,
    /// <summary>Skip the ground quad but keep the tile walkable (a plane whose floor is an object).</summary>
    NoDraw = 8,
    /// <summary>Fade exposed overlay edges inward into the authored underlay. Rendering only.</summary>
    FeatherOverlay = 16,
}

/// <summary>How an overlay material cuts a tile. Values are stable on disk, add new shapes by value.</summary>
public enum TileOverlayShape : byte
{
    Full = 0,
    /// <summary>One triangle of the tile. This overlay's rotation FORCES the tile's diagonal split rather
    /// than following it (even rotation SW to NE, odd NW to SE), see TileTriangulation.</summary>
    DiagonalHalf = 1,
    CornerQuarter = 2,
    CornerThreeQuarter = 3,
}

/// <summary>The six dense layers of one plane, which belongs to at most one region at a time.</summary>
public sealed partial class TilePlaneData
{
    internal const int LayerCount = 6;

    private TileLayer<short>? _heights;
    private TileLayer<ushort>? _underlay, _overlay;
    private TileLayer<byte>? _overlayShape, _overlayRotation, _settings;

    internal TileRegion? Region { get; set; }

    /// <summary>Height of each tile's SW corner in centimetres. Null means zero on plane 0 and derived from plane 0 above it.</summary>
    public TileLayer<short>? Heights { get => _heights; set => Set(ref _heights, value); }
    /// <summary>Ground material id, 0 = void (no ground drawn, tile blocked).</summary>
    public TileLayer<ushort>? Underlay { get => _underlay; set => Set(ref _underlay, value); }
    /// <summary>Overlay material id, 0 = none.</summary>
    public TileLayer<ushort>? Overlay { get => _overlay; set => Set(ref _overlay, value); }
    /// <summary><see cref="TileOverlayShape"/> per tile.</summary>
    public TileLayer<byte>? OverlayShape { get => _overlayShape; set => Set(ref _overlayShape, value); }
    /// <summary>Quarter turns 0..3 per tile.</summary>
    public TileLayer<byte>? OverlayRotation { get => _overlayRotation; set => Set(ref _overlayRotation, value); }
    /// <summary><see cref="TileSettings"/> per tile.</summary>
    public TileLayer<byte>? Settings { get => _settings; set => Set(ref _settings, value); }

    /// <summary>Whether every layer is absent.</summary>
    public bool IsEmpty =>
        Heights is null && Underlay is null && Overlay is null && OverlayShape is null && OverlayRotation is null && Settings is null;

    /// <summary>Converts local coordinates to a layer index in row-major order, z then x.</summary>
    public static int Index(int lx, int lz) => lz * TileRegion.Size + lx;

    /// <summary>A free plane with layers that share memory with these until written. Call on the writing thread.</summary>
    public TilePlaneData Copy() => new()
    {
        Heights = Heights?.Copy(),
        Underlay = Underlay?.Copy(),
        Overlay = Overlay?.Copy(),
        OverlayShape = OverlayShape?.Copy(),
        OverlayRotation = OverlayRotation?.Copy(),
        Settings = Settings?.Copy(),
    };

    /// <summary>Drops all-zero layers but keeps heights above plane 0. The index counts for a free plane only, a placed one knows its own.</summary>
    public void Trim(int planeIndex)
    {
        bool ground = Region is { } region ? ReferenceEquals(region.Planes[0], this) : planeIndex == 0;
        bool removed = ground && DropZero(ref _heights);
        removed |= DropZero(ref _underlay);
        removed |= DropZero(ref _overlay);
        removed |= DropZero(ref _overlayShape);
        removed |= DropZero(ref _overlayRotation);
        removed |= DropZero(ref _settings);
        if (removed) Region?.TouchKeepingFile();
    }

    private bool DropZero<T>(ref TileLayer<T>? slot) where T : unmanaged, IEquatable<T>
    {
        if (slot is not { } layer || !IsAllZero(layer)) return false;
        Region?.World?.NoteLeaving(layer);
        layer.Plane = null;
        slot = null;
        return true;
    }

    internal static bool IsAllZero<T>(TileLayer<T> layer) where T : unmanaged, IEquatable<T>
    {
        using var read = layer.Read();
        return !read.Values.ContainsAnyExcept(default(T));
    }

    private void Set<T>(ref TileLayer<T>? slot, TileLayer<T>? value) where T : unmanaged, IEquatable<T>
    {
        if (ReferenceEquals(slot, value)) return;
        if (value is not null)
        {
            if (value.Length != TileRegion.TileCount)
                throw new ArgumentException($"A plane layer must have {TileRegion.TileCount} values.", nameof(value));
            if (value.Plane is { } owner)
                throw new TileWorldException(TileWorldRefusal.LayerAlreadyPlaced, "The layer already belongs to a plane. Use Copy() for a second placement.")
                {
                    LayerName = owner.NameOf(value),
                    Region = owner.Region?.Coord,
                    Plane = owner.Region?.Planes.IndexOf(owner),
                };
        }
        if (slot is not null) Region?.World?.NoteLeaving(slot);
        if (value is not null) value.Plane = this;
        if (slot is not null) slot.Plane = null;
        slot = value;
        Region?.Touch();
    }

    private string NameOf<T>(TileLayer<T> layer) where T : unmanaged, IEquatable<T>
    {
        if (ReferenceEquals(layer, _heights)) return "heights";
        if (ReferenceEquals(layer, _underlay)) return "underlay";
        if (ReferenceEquals(layer, _overlay)) return "overlay";
        if (ReferenceEquals(layer, _overlayShape)) return "overlayShape";
        if (ReferenceEquals(layer, _overlayRotation)) return "overlayRotation";
        return "settings";
    }

    internal void MarkLayers(Span<TileNativeBlock?> blocks = default)
    {
        var heights = _heights?.Lend();
        var underlay = _underlay?.Lend();
        var overlay = _overlay?.Lend();
        var shape = _overlayShape?.Lend();
        var rotation = _overlayRotation?.Lend();
        var settings = _settings?.Lend();
        if (blocks.IsEmpty) return;
        blocks[0] = heights;
        blocks[1] = underlay;
        blocks[2] = overlay;
        blocks[3] = shape;
        blocks[4] = rotation;
        blocks[5] = settings;
    }

    internal TileLayer<short> HeightsOrAlloc() => Heights ??= new(TileRegion.TileCount);
    internal TileLayer<ushort> UnderlayOrAlloc() => Underlay ??= new(TileRegion.TileCount);
    internal TileLayer<ushort> OverlayOrAlloc() => Overlay ??= new(TileRegion.TileCount);
    internal TileLayer<byte> OverlayShapeOrAlloc() => OverlayShape ??= new(TileRegion.TileCount);
    internal TileLayer<byte> OverlayRotationOrAlloc() => OverlayRotation ??= new(TileRegion.TileCount);
    internal TileLayer<byte> SettingsOrAlloc() => Settings ??= new(TileRegion.TileCount);
}
