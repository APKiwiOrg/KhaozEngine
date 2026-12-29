using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Diagnostics;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using static KhaozEngine.MapDoc.Foliage.MapFoliageGenerationContext;

namespace KhaozEngine.MapDoc.Foliage;

internal sealed partial class MapFoliageWindowMetadata
{
    internal sealed class OwnerQueries(MapFoliageWindowMetadata metadata, MapPreparationReservation workspace, int limit)
    {
        internal const int MaxCandidates = 1_048_576;
        int[]? _placements, _owners;
        int _layer;
        bool _bindingsReady;
        Action<int>? _visit;
        Dictionary<MapSceneResourceKey, Bindings>? _bindings;
        long _bindingBytes;

        internal int Candidates { get; private set; }

        internal void BeginLayer()
        {
            _layer++;
            _bindings = null;
            _bindingsReady = false;
            workspace.Release(_bindingBytes);
            _bindingBytes = 0;
        }

        void Visit(int steps)
        {
            if (CapacityDemandDiagnostics.Check(this, "MapFoliageWindowMetadata.MaxFoliageOwnerWork.1",
                "MaxFoliageOwnerWork", Candidates, steps, limit, steps > limit - Candidates, CapacityDemandLifetime.Cumulative))
                throw new MapSceneCapacityException("MaxFoliageOwnerWork", (long)limit + 1, limit);
            Candidates += steps;
        }

        void Prepare(MapFoliageLayer layer)
        {
            if (_placements is null)
            {
                int ownerRows = metadata._owners.Values.Select(rows => rows.Count).DefaultIfEmpty().Max();
                int placements = metadata._placementKeys.Length;
                workspace.Reserve(ArrayBytes(placements) + ArrayBytes(ownerRows));
                _placements = placements == 0 ? [] : new int[placements];
                _owners = ownerRows == 0 ? [] : new int[ownerRows];
            }
            if (_bindingsReady) return;
            _bindingsReady = true;
            int entries = checked(layer.OwnerSupports.Count + layer.ExceptionMasks.Count);
            if (entries == 0) return;
            _bindingBytes = 128L + 256L * entries;
            workspace.Reserve(_bindingBytes);
            _bindings = new();
            foreach (var owner in layer.OwnerSupports)
            {
                var row = Entry(owner.Owner.Kind, owner.Owner.Id);
                row.HasSeat = true;
                row.Supports.Add(owner.Support);
            }
            foreach (var mask in layer.ExceptionMasks)
                Entry(mask.Owner.Kind, mask.Owner.Id).Supports.Add(mask.Support);

            Bindings Entry(MapPrefabChildKind kind, string id)
            {
                var key = new MapSceneResourceKey(kind.ToString(), id);
                if (!_bindings.TryGetValue(key, out var row)) _bindings.Add(key, row = new());
                return row;
            }
        }

        static long ArrayBytes(int rows) => rows == 0 ? 0 : 24L + 4L * rows;

        internal IEnumerable<MapSceneResourceKey> OwnersFor(MapFoliageLayer layer, MapExactRect bounds)
        {
            Prepare(layer);
            var rect = Bounds.Of(bounds);
            var visit = _visit ??= Visit;
            foreach (int row in metadata._placementIndex.Query(rect, out _, _placements, _layer, visit))
            {
                yield return metadata._placementKeys[row];
            }
            if (!metadata._ownerIndices.TryGetValue(layer.Id, out var index)) yield break;
            foreach (int row in index.Query(rect, out _, _owners, _layer, visit))
            {
                var key = metadata._owners[layer.Id][row].Key;
                yield return key;
                if (_bindings is not null && _bindings.TryGetValue(key, out var found))
                    foreach (var binding in found.Supports)
                    {
                        if (binding.SurfaceId is { } id) yield return new("Surface", id);
                        if (binding.SpaceId is { } space) yield return new("Record", space);
                    }
            }
        }

        internal MapSurfaceScope? SeatFor(MapSceneResourceKey owner)
        {
            if (_bindings is null || !_bindings.TryGetValue(owner, out var binding) || !binding.HasSeat ||
                !metadata._exceptionalPoses.TryGetValue(owner, out var pose)) return null;
            return MapFoliageOwners.SeatScope(new MapResourceTransform(pose).Point(new(default, default, default)));
        }

        sealed class Bindings
        {
            internal bool HasSeat;
            internal List<MapSupportBinding> Supports { get; } = new();
        }
    }
}
