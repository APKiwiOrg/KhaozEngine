using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;

namespace KhaozEngine.MapDoc.Spaces;

/// <summary>Resolves each peer owner's parent chain once in first-use order.</summary>
internal sealed class MapPrismPeerAncestors(MapScopedSurfaces view, MapSceneAdmission? admission) : IDisposable
{
    const int TableBytes = 512, ChainBytes = 256, NodeBytes = 128;

    readonly MapPreparationReservation? _workspace = admission?.Workspace();
    Dictionary<string, Chain>? _chains;

    internal bool Related(string first, string second) =>
        first == second || HasAncestor(second, first) || HasAncestor(first, second);

    bool HasAncestor(string owner, string ancestor)
    {
        if (_chains is null || !_chains.TryGetValue(owner, out var chain))
        {
            var space = MapOccupiedPartitions.OccupiedSpace(view, owner);
            _workspace?.Reserve(ChainBytes + (_chains is null ? TableBytes : 0));
            var path = MapSpaceGeometry.Ancestors(view, space, admitNext: _workspace is null ? null : ReserveNode);
            chain = new(path);
            (_chains ??= new(StringComparer.Ordinal)).Add(owner, chain);
        }
        return chain.Contains(view, ancestor);
    }

    void ReserveNode() => _workspace?.Reserve(NodeBytes);

    public void Dispose()
    {
        _chains?.Clear();
        _workspace?.Dispose();
    }

    sealed class Chain(IReadOnlyList<MapSpaceDoc> path)
    {
        readonly HashSet<string> _resolved = new(StringComparer.Ordinal);
        int _next = 1;

        internal bool Contains(MapScopedSurfaces view, string ancestor)
        {
            if (_resolved.Contains(ancestor)) return true;
            // Resolving past the first match could report an alias refusal that the original walk never reached.
            while (_next < path.Count)
            {
                var owner = MapSpaceGeometry.Owner(view, path[_next]);
                _resolved.Add(owner);
                _next++;
                if (owner == ancestor) return true;
            }
            return false;
        }
    }
}
