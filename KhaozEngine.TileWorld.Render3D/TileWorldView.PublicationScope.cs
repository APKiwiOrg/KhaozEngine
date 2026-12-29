using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

public sealed partial class TileWorldView
{
    int _publicationDepth;
    WaterSettle? _waterSettle;

    internal void RequireOutsidePublication()
    {
        if (_publicationDepth != 0)
            throw new InvalidOperationException("A TileWorld publication is already being applied.");
    }

    PublicationScope EnterPublication() => new(this);

    readonly struct PublicationScope : IDisposable
    {
        readonly TileWorldView _view;

        internal PublicationScope(TileWorldView view)
        {
            _view = view;
            _view._publicationDepth++;
        }

        public void Dispose() => _view._publicationDepth--;
    }

    sealed class WaterSettle(IReadOnlySet<RegionCoord>? regions, bool selectedPrime = true, TileWorldBuildKey? forced = null)
    {
        const int MaxRejections = 4;
        readonly Dictionary<(RegionCoord Region, int Plane), int> _rejections = new();

        internal bool IsPrime => selectedPrime;
        internal bool Selects(TileWorldBuildKey key) => IsPrime && SelectedForWaterSettle(key, regions);
        internal bool Forces(TileWorldBuildKey key) => forced == key;

        internal void Reject(TileWorldBuildKey key)
        {
            var regionPlane = (key.Region, key.Plane);
            int attempts = _rejections.GetValueOrDefault(regionPlane) + 1;
            _rejections[regionPlane] = attempts;
            if (attempts >= MaxRejections)
                throw new InvalidOperationException($"TileWorld region {key.Region}, plane {key.Plane}, could not settle because its sources changed during publication.");
        }
    }
}
