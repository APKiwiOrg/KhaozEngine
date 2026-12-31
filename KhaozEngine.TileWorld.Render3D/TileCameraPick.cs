using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld.Render3D;

/// <summary>Which object stops a camera boom, on the observer's plane or the one above. Both planes and their hidden roofs are read before a function of the game runs, so one call answers for one world.</summary>
internal sealed class TileCameraPick(TileWorldView view)
{
    private readonly PlaneHits _lower = new(), _upper = new();

    /// <summary>The entry distance of the nearest object that blocks and is no hidden roof, or the length.</summary>
    internal float Nearest(int plane, Vector3 origin, Vector3 direction, float length,
        TileObjectRaycast.BoundsSource bounds, Func<TileObjectArchetype, bool> blocks)
    {
        if (!TileNativePicker.CanMeet(direction, length)) return length;
        try
        {
            Pick(plane, origin, direction, length, bounds);
            while (true)
            {
                var nearer = _upper.Distance < _lower.Distance ? _upper : _lower;
                if (nearer.Distance == float.PositiveInfinity) return length;
                float distance = nearer.Distance;
                var (archetype, hidden) = nearer.Take();
                if (blocks(archetype) && !hidden) return distance;
            }
        }
        finally
        {
            _lower.Clear();
            _upper.Clear();
        }
    }

    private void Pick(int plane, Vector3 origin, Vector3 direction, float length, TileObjectRaycast.BoundsSource bounds)
    {
        bool hidesLower = view.HidesRoofsOn(plane), hidesUpper = view.HidesRoofsOn(plane + 1);
        bool hasUpper = plane + 1 < view.Document.PlaneCount;
        var world = TileNativeWorld.Of(view.Document).AcquireQueries(view.Catalogs);
        try
        {
            _lower.Read(view, world, TileLiveHeightQueries.RayRequest(plane, origin, direction, length), hidesLower);
            if (hasUpper)
                _upper.Read(view, world, TileLiveHeightQueries.RayRequest(plane + 1, origin, direction, length), hidesUpper);
            var cut = view.PickCut;
            _lower.Meet(view, world, cut, bounds);
            if (hasUpper) _upper.Meet(view, world, cut, bounds);
        }
        finally { world.Return(); }
        _lower.KeepObstacles(view);
        _upper.KeepObstacles(view);
    }

    private sealed class PlaneHits
    {
        private readonly PickArrays _arrays = new();
        private khaoz_tiles_ray_request _request;
        private bool[] _hidden = new bool[64];
        private int _count, _next;

        internal float Distance => _next < _count ? _arrays.Hits[_next].distance : float.PositiveInfinity;

        internal (TileObjectArchetype Archetype, bool Hidden) Take()
        {
            uint candidate = _arrays.Hits[_next++].candidate;
            return (_arrays.ArchetypeOf(candidate)!, _hidden[candidate]);
        }

        internal void Read(TileWorldView view, TileQueryView world, khaoz_tiles_ray_request request, bool hidesRoofs)
        {
            _request = request;
            TileNativePicker.Search(world, view.Document, view.Catalogs, request, _arrays);
            var candidates = _arrays.Candidates;
            if (_hidden.Length < candidates.Length) _hidden = new bool[candidates.Length * 2];
            Array.Clear(_hidden, 0, candidates.Length);
            if (!hidesRoofs) return;
            for (int i = 0; i < candidates.Length; i++)
            {
                if (_arrays.ArchetypeOf((uint)i) is not { IsRoof: true } archetype) continue;
                var roof = PickArrays.ObjectOf(view.Document, candidates[i]);
                _hidden[i] = view.IsRoofHidden(TileFootprint.Of(archetype, roof.X, roof.Z, roof.Rotation), roof.Plane);
            }
        }

        internal void Meet(TileWorldView view, TileQueryView world, TileNativePicker.Cut cut, TileObjectRaycast.BoundsSource bounds) =>
            _count = TileNativePicker.Meet(world, _request, cut, view.CutArchetypeIds, bounds, _arrays).Length;

        /// <summary>Drops the boxes that hold the start of the boom. A cut can move their entry away from zero.</summary>
        internal void KeepObstacles(TileWorldView view)
        {
            var hits = _arrays.Hits[.._count];
            _count = 0;
            foreach (var hit in hits)
                if (!(hit.distance <= 0f) && hit.starts_inside == 0 && view.IsGameplayRegion(new(hit.region.rx, hit.region.rz)))
                    hits[_count++] = hit;
        }

        internal void Clear()
        {
            _arrays.Clear();
            _count = _next = 0;
        }
    }
}
