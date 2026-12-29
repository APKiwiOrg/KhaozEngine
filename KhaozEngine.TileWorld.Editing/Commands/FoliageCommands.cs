using System;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Adds or replaces one immutable cosmetic foliage layer as one reversible edit.</summary>
public sealed class SetFoliageLayerCommand : TileCommandBase, ITileEngineCommand
{
    readonly TileEditRunner _runner;
    readonly TileFoliageLayer _layer;

    /// <summary>Creates a foliage layer replacement.</summary>
    public SetFoliageLayerCommand(TileWorldDocument doc, TileFoliageLayer layer)
        : base("Set foliage layer")
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(layer);
        if ((uint)layer.Plane >= (uint)doc.PlaneCount)
            throw new ArgumentOutOfRangeException(nameof(layer), layer.Plane,
                $"layer plane {layer.Plane} is outside 0..{doc.PlaneCount - 1}.");
        _runner = new(this);
        _layer = layer;
        SetExtents(doc);
    }

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, Set);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    void Set(TileWorldDocument doc)
    {
        SetExtents(doc);
        doc.SetFoliageLayer(_layer);
    }

    void SetExtents(TileWorldDocument doc)
    {
        Dirty.Clear();
        TileDirtyRect current = Extent(_layer, doc.TileSize);
        if (doc.GetFoliageLayer(_layer.Id) is not { } old)
        {
            Dirty.Add(current);
        }
        else
        {
            TileDirtyRect previous = Extent(old, doc.TileSize);
            if (previous.Plane == current.Plane)
                Dirty.Add(new TileDirtyRect(previous.Rect.Union(current.Rect), current.Plane));
            else
            {
                Dirty.Add(previous);
                Dirty.Add(current);
            }
        }
    }

    internal static TileDirtyRect Extent(TileFoliageLayer layer, float tileSize)
    {
        float x1 = layer.OriginX + ((layer.Width - 1) * layer.CellSize);
        float z1 = layer.OriginZ + ((layer.Height - 1) * layer.CellSize);
        int minX = (int)MathF.Floor(MathF.Min(TileWorldSpace.TileX(layer.OriginX, tileSize),
            TileWorldSpace.TileX(x1, tileSize)));
        int maxX = (int)MathF.Floor(MathF.Max(TileWorldSpace.TileX(layer.OriginX, tileSize),
            TileWorldSpace.TileX(x1, tileSize)));
        int minZ = (int)MathF.Floor(MathF.Min(TileWorldSpace.TileZ(layer.OriginZ, tileSize),
            TileWorldSpace.TileZ(z1, tileSize)));
        int maxZ = (int)MathF.Floor(MathF.Max(TileWorldSpace.TileZ(layer.OriginZ, tileSize),
            TileWorldSpace.TileZ(z1, tileSize)));
        return new TileDirtyRect(TileRect.FromCorners(minX, minZ, maxX, maxZ), layer.Plane);
    }
}

/// <summary>Removes one cosmetic foliage layer as one reversible edit.</summary>
public sealed class RemoveFoliageLayerCommand : TileCommandBase, ITileEngineCommand
{
    readonly TileEditRunner _runner;
    readonly string _id;

    /// <summary>Creates a removal of a foliage layer.</summary>
    public RemoveFoliageLayerCommand(TileWorldDocument doc, string id)
        : base("Remove foliage layer")
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        _runner = new(this);
        _id = id;
        Dirty.Add(SetFoliageLayerCommand.Extent(RequireLayer(doc), doc.TileSize));
    }

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, Remove);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    void Remove(TileWorldDocument doc)
    {
        Dirty.Clear();
        Dirty.Add(SetFoliageLayerCommand.Extent(RequireLayer(doc), doc.TileSize));
        doc.RemoveFoliageLayer(_id);
    }

    TileFoliageLayer RequireLayer(TileWorldDocument doc) =>
        doc.GetFoliageLayer(_id) ?? throw new TileWorldException(TileWorldRefusal.FoliageLayerMissing,
            $"Foliage layer '{_id}' does not exist.") { LayerId = _id };
}
