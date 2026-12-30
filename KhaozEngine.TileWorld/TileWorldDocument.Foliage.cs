using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

public sealed partial class TileWorldDocument
{
    readonly List<TileFoliageLayer> _foliageLayers = new();

    /// <summary>Optional cosmetic foliage layers. The layers are immutable and ordered by authoring order.</summary>
    public IReadOnlyList<TileFoliageLayer> FoliageLayers { get; }

    /// <summary>Finds a foliage layer by ordinal id, or null when absent.</summary>
    public TileFoliageLayer? GetFoliageLayer(string id)
    {
        if (id is null) return null;
        for (int i = 0; i < _foliageLayers.Count; i++)
            if (string.Equals(_foliageLayers[i].Id, id, StringComparison.Ordinal)) return _foliageLayers[i];
        return null;
    }

    /// <summary>Adds or replaces one validated foliage layer while preserving its list position.</summary>
    public void SetFoliageLayer(TileFoliageLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if ((uint)layer.Plane >= (uint)PlaneCount)
            throw new TileFoliageArgumentException(TileWorldRefusal.FoliagePlaneOutsideWorld,
                TileFoliageLayer.InvalidMessage($"layer '{layer.Id}' uses plane {layer.Plane}, the world has planes 0 through {PlaneCount - 1}"), null)
            { LayerId = layer.Id, Plane = layer.Plane, PlaneCount = PlaneCount };
        for (int i = 0; i < _foliageLayers.Count; i++)
        {
            if (!string.Equals(_foliageLayers[i].Id, layer.Id, StringComparison.Ordinal)) continue;
            _foliageLayers[i] = layer;
            Touch(TileWorldPart.Foliage);
            return;
        }
        _foliageLayers.Add(layer);
        Touch(TileWorldPart.Foliage);
    }

    /// <summary>Removes one foliage layer. Returns false when it was absent.</summary>
    public bool RemoveFoliageLayer(string id)
    {
        if (id is null) return false;
        for (int i = 0; i < _foliageLayers.Count; i++)
        {
            if (!string.Equals(_foliageLayers[i].Id, id, StringComparison.Ordinal)) continue;
            _foliageLayers.RemoveAt(i);
            Touch(TileWorldPart.Foliage);
            return true;
        }
        return false;
    }

    internal void PlaceFoliageForReplay(TileFoliageLayer layer, int index)
    {
        SetFoliageLayer(layer);
        int last = _foliageLayers.Count - 1;
        if (index >= last) return;
        _foliageLayers.RemoveAt(last);
        _foliageLayers.Insert(index, layer);
    }

    internal void ReplaceFoliageForReplay(TileFoliageLayer current, TileFoliageLayer replacement)
    {
        _foliageLayers[_foliageLayers.IndexOf(current)] = replacement;
        Touch(TileWorldPart.Foliage);
    }

    internal void MoveFoliageForReplay(HashSet<TileFoliageLayer> moves, TileFoliageLayer[] order)
    {
        int next = 0;
        for (int i = 0; i < _foliageLayers.Count; i++)
            if (moves.Contains(_foliageLayers[i])) _foliageLayers[i] = order[next++];
        Touch(TileWorldPart.Foliage);
    }

    internal void AttachFoliageRows(IReadOnlyList<TileFoliageLayerDto> layers)
    {
        if (layers.Count == 0) return;
        var staged = new TileFoliageLayer[layers.Count];
        for (int i = 0; i < staged.Length; i++) staged[i] = new(layers[i]);
        _foliageLayers.AddRange(staged);
        Touch(TileWorldPart.Foliage);
    }

    internal void ValidateFoliageLayers()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (TileFoliageLayer layer in _foliageLayers)
        {
            if (!ids.Add(layer.Id))
                throw new TileFoliageArgumentException(TileWorldRefusal.FoliageLayerDuplicate,
                    TileFoliageLayer.InvalidMessage($"layer '{layer.Id}' is listed twice"), null)
                { LayerId = layer.Id };
            if ((uint)layer.Plane >= (uint)PlaneCount)
                throw new TileFoliageArgumentException(TileWorldRefusal.FoliagePlaneOutsideWorld,
                    TileFoliageLayer.InvalidMessage($"layer '{layer.Id}' uses plane {layer.Plane}, the world has planes 0 through {PlaneCount - 1}"), null)
                { LayerId = layer.Id, Plane = layer.Plane, PlaneCount = PlaneCount };
        }
    }
}
