using System;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Adds or replaces one immutable cosmetic foliage layer as one reversible edit.</summary>
public sealed class SetFoliageLayerCommand : TileCommandBase, ITileFoliageCommand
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

    string ITileFoliageCommand.LayerId => _layer.Id;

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
        Dirty.AddRange(TileFoliageAreas.Extents(doc.GetFoliageLayer(_layer.Id), _layer, doc.TileSize));
    }
}

/// <summary>Removes one cosmetic foliage layer as one reversible edit.</summary>
public sealed class RemoveFoliageLayerCommand : TileCommandBase, ITileFoliageCommand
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
        Dirty.AddRange(TileFoliageAreas.Extents(RequireLayer(doc), null, doc.TileSize));
    }

    string ITileFoliageCommand.LayerId => _id;

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, Remove);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    void Remove(TileWorldDocument doc)
    {
        Dirty.Clear();
        Dirty.AddRange(TileFoliageAreas.Extents(RequireLayer(doc), null, doc.TileSize));
        doc.RemoveFoliageLayer(_id);
    }

    TileFoliageLayer RequireLayer(TileWorldDocument doc) =>
        doc.GetFoliageLayer(_id) ?? throw new TileWorldException(TileWorldRefusal.FoliageLayerMissing,
            $"Foliage layer '{_id}' does not exist.") { LayerId = _id };
}
