using System;
using System.Collections;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Terrain;

namespace KhaozEngine.TileWorld;

public sealed partial class TileWorldPropClusters
{
    readonly Dictionary<PropClusterKey, SortedDictionary<long, TilePropLayerSnapshot>> _presentationSnapshots = new();
    readonly SinglePlacementList _outlinePlacement = new();
    MeshHandle? _outlineHlodMesh;
    PropClusterKey _outlineHlodKey;
    long _outlineHlodGeneration = -1;
    long _outlineHlodObject;
    bool _outlineHlodCached;

    internal bool DrawOutline(TileRegionProps regionProps, long objectId, Vector3 focus, Color color,
        float widthPixels, MeshOutlineOcclusion occlusion)
    {
        foreach (KeyValuePair<string, TilePropLayerSnapshot> item in regionProps.Layers)
        {
            int placementIndex = IndexOf(item.Value.ObjectIds, objectId);
            if (placementIndex < 0) continue;
            PropClusterKey key = Key(item.Key, regionProps.Region, regionProps.Plane);
            if (_clusterOwner is null || !_clusterOwner.TryGetDrawState(key, focus, out PropClusterDrawState state))
                return true;
            if (!_presentationSnapshots.TryGetValue(key,
                out SortedDictionary<long, TilePropLayerSnapshot>? generations)) return true;

            PropClusterVisibilityDecision decision = PropClusterVisibilityDecision.Resolve(key, state, _visibility);
            state = decision.State;
            MeshOutlineGroup group = _scene.BeginMeshOutline(color, widthPixels, occlusion);
            if (state.DrawsIndividuals
                && generations.TryGetValue(state.IndividualSourceGeneration, out TilePropLayerSnapshot? individual))
            {
                int individualIndex = IndexOf(individual.ObjectIds, objectId);
                // An outline around an object whose colour is fading out would float where the object was.
                if (individualIndex >= 0 && decision.DrawsIndividualColour(key, individualIndex, _visibility)
                    && decision.IndividualColourFade(key, individualIndex, _visibility) <= 0f)
                    DrawIndividualOutline(group, individual, individualIndex, focus,
                        state.IndividualDissolveFloor);
            }
            if (decision.DrawsMergedColour)
                DrawMergedOutline(group, key, objectId, state, generations);
            return true;
        }
        return false;
    }

    void DrawIndividualOutline(MeshOutlineGroup group, TilePropLayerSnapshot snapshot, int placementIndex,
        Vector3 focus, float dissolveFloor)
    {
        PropLayer layer = snapshot.Layer;
        if (layer.PartMeshes is null) return;
        _outlinePlacement.Value = snapshot.Placements[placementIndex];
        PropRenderer.EmitParts(_outlinePlacement, layer.PartMeshes, layer.LodPartMeshes, layer.LodDistance,
            focus, layer.DrawRadius, layer.FadeBandWidth, dissolveFloor,
            new OutlineSink(_scene, group, layer.CutsInsideInteriors), SubmitOutlinePart, lodCrossfadeWidth: layer.LodCrossfadeWidth);
    }

    static void SubmitOutlinePart(OutlineSink sink, MeshHandle mesh, Matrix4x4 world, float dissolve,
        float complement) => sink.Scene.DrawMeshOutlineDissolved(sink.Group, mesh, world, dissolve,
            complement > 0.5f, sink.CutInsideInteriors);

    void DrawMergedOutline(MeshOutlineGroup group, PropClusterKey key, long objectId,
        in PropClusterDrawState state, SortedDictionary<long, TilePropLayerSnapshot> generations)
    {
        if (!generations.TryGetValue(state.MergedSourceGeneration, out TilePropLayerSnapshot? accepted)) return;
        int placementIndex = IndexOf(accepted.ObjectIds, objectId);
        if (placementIndex < 0 || accepted.Layer.HlodSourceMeshes is null) return;

        if (!_outlineHlodCached || _outlineHlodKey != key
            || _outlineHlodGeneration != state.MergedSourceGeneration || _outlineHlodObject != objectId)
        {
            ClearOutlineSelection();
            GltfMesh mesh = PropHlod.BuildPlacementMesh(accepted.Placements, placementIndex,
                accepted.Layer.HlodSourceMeshes, accepted.Layer.HlodWeldCell);
            _outlineHlodMesh = mesh.TriangleCount > 0 ? _scene.LoadMesh(mesh) : null;
            _outlineHlodKey = key;
            _outlineHlodGeneration = state.MergedSourceGeneration;
            _outlineHlodObject = objectId;
            _outlineHlodCached = true;
        }

        if (_outlineHlodMesh is { } handle)
            _scene.DrawMeshOutlineDissolved(group, handle, Matrix4x4.Identity, state.MergedDissolve,
                state.MergedComplement, false);
    }

    void RememberPresentationSnapshot(PropClusterKey key, long generation, TilePropLayerSnapshot snapshot)
    {
        if (!_presentationSnapshots.TryGetValue(key, out SortedDictionary<long, TilePropLayerSnapshot>? generations))
        {
            generations = new SortedDictionary<long, TilePropLayerSnapshot>();
            _presentationSnapshots.Add(key, generations);
        }
        generations[generation] = snapshot;
    }

    void PrunePresentationSnapshots(Vector3 focus)
    {
        foreach (KeyValuePair<PropClusterKey, SortedDictionary<long, TilePropLayerSnapshot>> item in _presentationSnapshots)
        {
            if (item.Value.Count <= 2) continue;
            long latest = LastKey(item.Value);
            long accepted = -1;
            long individual = -1;
            if (_clusterOwner is not null
                && _clusterOwner.TryGetDrawState(item.Key, focus, out PropClusterDrawState state))
            {
                accepted = state.MergedSourceGeneration;
                individual = state.IndividualSourceGeneration;
            }
            var remove = new List<long>();
            foreach (long generation in item.Value.Keys)
                if (generation != latest && generation != accepted && generation != individual)
                    remove.Add(generation);
            foreach (long generation in remove) item.Value.Remove(generation);
        }
    }

    void ForgetPresentationSnapshots(RegionCoord region, int plane)
    {
        var remove = new List<PropClusterKey>();
        foreach (PropClusterKey key in _presentationSnapshots.Keys)
            if (key.X == region.Rx && key.Z == region.Rz && key.Plane == plane) remove.Add(key);
        foreach (PropClusterKey key in remove) _presentationSnapshots.Remove(key);
        if (_outlineHlodCached && _outlineHlodKey.X == region.Rx
            && _outlineHlodKey.Z == region.Rz && _outlineHlodKey.Plane == plane)
            ClearOutlineHlodMesh();
    }

    void ClearOutlineState()
    {
        ClearOutlineHlodMesh();
        _presentationSnapshots.Clear();
    }

    internal void ClearOutlineSelection()
    {
        using var releases = _release.Enter();
        ClearOutlineHlodMesh();
    }

    void ClearOutlineHlodMesh()
    {
        if (_outlineHlodMesh is { } handle) _release.Add(_scene.UnloadMesh, handle);
        _outlineHlodMesh = null;
        _outlineHlodCached = false;
        _outlineHlodGeneration = -1;
        _outlineHlodObject = 0;
    }

    static int IndexOf(IReadOnlyList<long> ids, long objectId)
    {
        int lo = 0;
        int hi = ids.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            long value = ids[mid];
            if (value == objectId) return mid;
            if (value < objectId) lo = mid + 1;
            else hi = mid - 1;
        }
        return -1;
    }

    static long LastKey(SortedDictionary<long, TilePropLayerSnapshot> values)
    {
        long last = -1;
        foreach (long key in values.Keys) last = key;
        return last;
    }

    readonly record struct OutlineSink(ITileWorldScene Scene, MeshOutlineGroup Group, bool CutInsideInteriors);

    sealed class SinglePlacementList : IReadOnlyList<PropPlacement>
    {
        public PropPlacement Value;
        public int Count => 1;
        public PropPlacement this[int index] => index == 0 ? Value : throw new ArgumentOutOfRangeException(nameof(index));
        public IEnumerator<PropPlacement> GetEnumerator()
        {
            yield return Value;
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
