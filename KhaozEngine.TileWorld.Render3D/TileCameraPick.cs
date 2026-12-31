using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld.Render3D;

/// <summary>One call of the camera probe. It reads the ground, both planes and the hidden roofs from one version of the document, before the bounds source and the filter of the game run.</summary>
internal sealed class TileCameraPick
{
    // A surface hit this near the pivot is a start contact, the ground the pivot stands on, not an obstruction.
    private const float StartContact = 1e-3f;
    // How far above a touching pivot the second surface pick starts, clear of the ground under it.
    private const float StartLift = 0.01f;

    private readonly TileWorldView _view;
    private readonly TileObjectRaycast.BoundsSource _bounds, _grown;
    private readonly Func<TileObjectArchetype, bool> _blocks;
    private readonly PlaneHits _lower = new(), _upper = new();
    private float _radius;

    internal TileCameraPick(TileWorldView view, TileObjectRaycast.BoundsSource bounds, Func<TileObjectArchetype, bool> blocks)
    {
        (_view, _bounds, _blocks) = (view, bounds, blocks);
        _grown = Grown;
    }

    internal float Reach(Vector3 origin, Vector3 direction, float length, float radius)
    {
        int plane = _view.Observer.Plane;
        bool hasSurface = _view.CanPickSurface(plane, origin, direction, length);
        bool hasObjects = TileNativePicker.CanMeet(direction, length);
        if (!hasSurface && !hasObjects) return length;
        _radius = radius;
        try
        {
            float reach = Pick(plane, origin, direction, length, hasSurface, hasObjects);
            _lower.KeepObstacles(_view);
            _upper.KeepObstacles(_view);
            return MathF.Min(reach, NearestObject(length));
        }
        finally
        {
            _lower.Clear();
            _upper.Clear();
        }
    }

    private float Pick(int plane, Vector3 origin, Vector3 direction, float length, bool hasSurface, bool hasObjects)
    {
        // The scene belongs to the game too, so it is asked before the version is taken.
        var scene = hasSurface ? _view.PickScene(plane) : default;
        var cut = hasSurface ? scene.Cut : _view.PickCut;
        float reach = length;
        var world = TileNativeWorld.Of(_view.Document).AcquireQueries(_view.Catalogs);
        try
        {
            var request = TileLiveHeightQueries.RayRequest(plane, origin, direction, length);
            if (hasSurface && SurfaceDistance(world, request, scene, origin, direction) is { } surface)
                reach = MathF.Min(reach, MathF.Max(0f, surface - _radius));
            if (!hasObjects) return reach;

            bool hasUpper = plane + 1 < _view.Document.PlaneCount;
            _lower.Read(_view, world, request);
            if (hasUpper) _upper.Read(_view, world, TileLiveHeightQueries.RayRequest(plane + 1, origin, direction, length));
            _lower.Meet(_view, world, cut, _grown);
            if (hasUpper) _upper.Meet(_view, world, cut, _grown);
            return reach;
        }
        finally { world.Return(); }
    }

    private static float? SurfaceDistance(TileQueryView world, khaoz_tiles_ray_request request, TileNativePicker.Scene scene,
        Vector3 origin, Vector3 direction)
    {
        if (TileNativePicker.Surface(world, request, scene) is not { } hit) return null;
        if (hit.Distance > StartContact) return hit.Distance;
        var lifted = TileLiveHeightQueries.RayRequest(request.plane, origin + new Vector3(0f, StartLift, 0f), direction, request.max_metres);
        return TileNativePicker.Surface(world, lifted, scene)?.Distance;
    }

    /// <summary>The entry distance of the nearest object that blocks and is no hidden roof, or the length.</summary>
    private float NearestObject(float length)
    {
        while (true)
        {
            var nearer = _upper.Distance < _lower.Distance ? _upper : _lower;
            float distance = nearer.Distance;
            if (distance == float.PositiveInfinity) return length;
            var (archetype, hidden) = nearer.Take();
            if (_blocks(archetype) && !hidden) return distance;
        }
    }

    private bool Grown(TileObjectArchetype archetype, out Vector3 min, out Vector3 max)
    {
        if (!_bounds(archetype, out min, out max)) return false;
        var grow = new Vector3(_radius);
        min -= grow;
        max += grow;
        return true;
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

        internal void Read(TileWorldView view, TileQueryView world, khaoz_tiles_ray_request request)
        {
            _request = request;
            TileNativePicker.Search(world, view.Document, view.Catalogs, request, _arrays);
            var candidates = _arrays.Candidates;
            if (_hidden.Length < candidates.Length) _hidden = new bool[candidates.Length * 2];
            Array.Clear(_hidden, 0, candidates.Length);
            TileRoofVisibilityRule? rule = null;
            for (int i = 0; i < candidates.Length; i++)
            {
                if (_arrays.ArchetypeOf((uint)i) is not { IsRoof: true } archetype) continue;
                var roof = PickArrays.ObjectOf(view.Document, candidates[i]);
                rule ??= view.ReadRoofRule();
                _hidden[i] = rule.Value.IsHidden(TileFootprint.Of(archetype, roof.X, roof.Z, roof.Rotation), roof.Plane);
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
