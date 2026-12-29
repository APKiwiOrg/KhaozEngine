using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

public sealed partial class TileWorldView
{
    bool SubmitDirtyPrimeRebuilds(IReadOnlySet<RegionCoord>? regions)
    {
        if (_dirtyOrder.Count == 0) return false;
        if (regions is null)
        {
            Flush(int.MaxValue);
            return true;
        }

        var selected = new List<(RegionCoord Region, int Plane)>();
        foreach (var mark in _dirtyOrder)
            if (regions.Contains(mark.Region) && _loaded.TryGetValue(mark.Region, out RegionHandles? handles) &&
                handles.ProfileManaged && handles.Residency == TileRegionResidencyState.Gameplay)
                selected.Add(mark);
        if (selected.Count == 0) return false;

        try
        {
            foreach (var mark in selected)
            {
                _dirty.Remove(mark);
                _dirtyOrder.Remove(mark);
                SubmitProfileRebuild(mark.Region, _loaded[mark.Region], mark.Plane);
            }
        }
        finally
        {
            _flushCover.Clear();
            _flushSnapshots.Clear();
            _flushMaterials = null;
        }
        return true;
    }
}
