using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld;

internal static class TileChangeParts
{
    internal static TilePartsChange? Record(TileWorldDocument world, TileWorldStart start)
    {
        var header = world.ChangedAt(TileWorldPart.Header) == start.Parts[(int)TileWorldPart.Header]
            ? start.Header
            : new(world.Id, world.DisplayName, world.TileSize, world.PlaneCount, world.PlaneHeight, world.CatalogPaths.ToArray());
        var foliage = world.ChangedAt(TileWorldPart.Foliage) == start.Parts[(int)TileWorldPart.Foliage]
            ? start.Foliage : world.FoliageLayers.ToArray();
        if (SameHeader(start.Header, header) && SameFoliage(start.Foliage, foliage) && SameClearance(start.Clearance, world.Clearance))
            return null;
        return new(start.Header, header, start.Foliage, foliage, start.Clearance, world.Clearance);
    }

    private static bool SameHeader(TileHeaderValues a, TileHeaderValues b) =>
        a.Id == b.Id && a.DisplayName == b.DisplayName && a.PlaneCount == b.PlaneCount &&
        TileValueEquality.SameBits(a.TileSize, b.TileSize) && TileValueEquality.SameBits(a.PlaneHeight, b.PlaneHeight) &&
        a.CatalogPaths.AsSpan().SequenceEqual(b.CatalogPaths);

    private static bool SameFoliage(TileFoliageLayer[] a, TileFoliageLayer[] b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (!SameFoliage(a[i], b[i])) return false;
        return true;
    }

    private static bool SameFoliage(TileFoliageLayer? a, TileFoliageLayer? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Id != b.Id) return false;
        static byte[] Encode(TileFoliageLayer layer) =>
            TileManifestRows.Stage(new() { FoliageLayers = [TileWorldFile.FoliageToDto(layer)] }, "").Encode();
        return Encode(a).AsSpan().SequenceEqual(Encode(b));
    }

    private static bool SameClearance(TileClearanceSettings? a, TileClearanceSettings? b) =>
        ReferenceEquals(a, b) || (a is not null && b is not null && a.MeshRoot == b.MeshRoot &&
            a.WaiverTag == b.WaiverTag && TileValueEquality.SameBits(a.CellSize, b.CellSize) && a.Rules.SequenceEqual(b.Rules));

    internal static void ValidateRecordedPlanes(TileWorldDocument world)
    {
        foreach (var region in world.LoadedRegions)
            if (region.Planes.Length != world.PlaneCount) throw PlaneRefusal(world, region.Coord, region.Planes.Length);
        foreach (var key in world.UnloadedRegionHashes.Keys) throw PlaneRefusal(world, key, null);
        foreach (var layer in world.FoliageLayers)
            if ((uint)layer.Plane >= (uint)world.PlaneCount)
                throw new TileWorldException(TileWorldRefusal.RegionPlaneCountMismatch,
                    $"Foliage layer '{layer.Id}' uses a plane outside the edited world.")
                { LayerId = layer.Id, Plane = layer.Plane, ExpectedPlaneCount = world.PlaneCount };
    }

    private static TileWorldException PlaneRefusal(TileWorldDocument world, RegionCoord key, int? actual) =>
        new(TileWorldRefusal.RegionPlaneCountMismatch, $"Region {key} does not have the edited world's plane count.")
        { Region = key, ActualPlaneCount = actual, ExpectedPlaneCount = world.PlaneCount };

    internal static void AddAreas(TileWorldDocument world, TilePartsChange parts, List<TileChangedArea> areas)
    {
        if (parts.Before.PlaneCount == parts.After.PlaneCount &&
            TileValueEquality.SameBits(parts.Before.TileSize, parts.After.TileSize) &&
            TileValueEquality.SameBits(parts.Before.PlaneHeight, parts.After.PlaneHeight) &&
            SameFoliage(parts.FoliageBefore, parts.FoliageAfter)) return;
        foreach (var region in world.LoadedRegions)
            for (int plane = 0; plane < region.Planes.Length; plane++)
                areas.Add(new(TileChangeRecorder.RegionArea(region.Coord), plane, false));
    }

    internal sealed class Replay
    {
        private readonly TileWorldDocument _world;
        private readonly Header _header;
        private readonly List<Foliage> _foliage;
        private readonly TileClearanceSettings? _clearance;
        private readonly bool _writeClearance;

        internal int PlaneCount => _header.Planes ? _header.Target.PlaneCount : _world.PlaneCount;
        internal bool ChangesPlaneCount => _header.Planes;

        private readonly record struct Foliage(string Id, int Index, TileFoliageLayer? Layer);

        internal Replay(TileWorldDocument world, TilePartsChange parts, bool forward, bool matchesOnly)
        {
            _world = world;
            _header = new(world, forward ? parts.Before : parts.After, forward ? parts.After : parts.Before);
            _foliage = FindFoliage(world, forward ? parts.FoliageBefore : parts.FoliageAfter,
                forward ? parts.FoliageAfter : parts.FoliageBefore);
            var before = forward ? parts.ClearanceBefore : parts.ClearanceAfter;
            var after = forward ? parts.ClearanceAfter : parts.ClearanceBefore;
            _writeClearance = !SameClearance(before, after);
            if (_writeClearance) _clearance = CheckClearance(world.Clearance, before, after, matchesOnly);
        }

        internal void CheckFoliagePlanes()
        {
            if (ChangesPlaneCount)
                foreach (var layer in _world.FoliageLayers)
                    if ((uint)layer.Plane >= (uint)PlaneCount && !_foliage.Exists(change => change.Id == layer.Id))
                        throw TileEditConflicts.Field(nameof(TileWorldDocument.PlaneCount), layerId: layer.Id);
            foreach (var change in _foliage)
                if (change.Layer is { } layer && (uint)layer.Plane >= (uint)PlaneCount)
                    throw ChangesPlaneCount
                        ? TileEditConflicts.Field(nameof(TileWorldDocument.PlaneCount), layerId: layer.Id)
                        : TileEditConflicts.Foliage(layer.Id);
        }

        internal void Apply()
        {
            _header.Apply(_world);
            foreach (var change in _foliage) _world.RemoveFoliageLayer(change.Id);
            foreach (var change in _foliage.OrderBy(change => change.Index))
                if (change.Layer is { } layer) _world.PlaceFoliageForReplay(layer, change.Index);
            if (_writeClearance) _world.SetClearance(_clearance);
        }

        private static List<Foliage> FindFoliage(TileWorldDocument world, TileFoliageLayer[] before, TileFoliageLayer[] after)
        {
            List<Foliage> changes = [];
            if (SameFoliage(before, after)) return changes;
            var sharedBefore = before.Where(layer => Array.Exists(after, other => other.Id == layer.Id)).Select(layer => layer.Id).ToArray();
            var sharedAfter = after.Where(layer => Array.Exists(before, other => other.Id == layer.Id)).Select(layer => layer.Id).ToArray();
            foreach (var old in before)
            {
                int index = Array.FindIndex(after, layer => layer.Id == old.Id);
                var layer = index < 0 ? null : after[index];
                if (SameFoliage(old, layer) && Array.IndexOf(sharedBefore, old.Id) == Array.IndexOf(sharedAfter, old.Id)) continue;
                if (!SameFoliage(old, world.GetFoliageLayer(old.Id))) throw TileEditConflicts.Foliage(old.Id);
                changes.Add(new(old.Id, index, layer));
            }
            for (int i = 0; i < after.Length; i++)
            {
                var layer = after[i];
                if (Array.Exists(before, old => old.Id == layer.Id)) continue;
                if (world.GetFoliageLayer(layer.Id) is not null) throw TileEditConflicts.Foliage(layer.Id);
                changes.Add(new(layer.Id, i, layer));
            }
            return changes;
        }
    }

    private static TileClearanceSettings? CheckClearance(TileClearanceSettings? now, TileClearanceSettings? before,
        TileClearanceSettings? after, bool matchesOnly)
    {
        if (now is null || before is null || after is null)
        {
            if (!SameClearance(now, before)) throw TileEditConflicts.Field(nameof(TileWorldDocument.Clearance));
            return after;
        }
        bool root = Check(before.MeshRoot, after.MeshRoot, now.MeshRoot, nameof(now.MeshRoot));
        bool waiver = Check(before.WaiverTag, after.WaiverTag, now.WaiverTag, nameof(now.WaiverTag));
        bool size = CheckBits(before.CellSize, after.CellSize, now.CellSize, nameof(now.CellSize));
        bool rules = !before.Rules.SequenceEqual(after.Rules);
        if (rules && !before.Rules.SequenceEqual(now.Rules)) throw TileEditConflicts.Field(nameof(now.Rules));
        if (matchesOnly) return now;
        try
        {
            return new(root ? after.MeshRoot : now.MeshRoot, size ? after.CellSize : now.CellSize,
                waiver ? after.WaiverTag : now.WaiverTag, rules ? after.Rules : now.Rules);
        }
        catch (TileClearanceArgumentException)
        {
            throw TileEditConflicts.Field(nameof(TileWorldDocument.Clearance));
        }
    }

    private readonly record struct Header
    {
        internal TileHeaderValues Target { get; }
        internal bool Planes { get; }
        private readonly bool _id, _name, _size, _height, _catalogs;

        internal Header(TileWorldDocument world, TileHeaderValues before, TileHeaderValues after)
        {
            Target = after;
            _id = Check(before.Id, after.Id, world.Id, nameof(world.Id));
            _name = Check(before.DisplayName, after.DisplayName, world.DisplayName, nameof(world.DisplayName));
            _size = CheckBits(before.TileSize, after.TileSize, world.TileSize, nameof(world.TileSize));
            Planes = Check(before.PlaneCount, after.PlaneCount, world.PlaneCount, nameof(world.PlaneCount));
            _height = CheckBits(before.PlaneHeight, after.PlaneHeight, world.PlaneHeight, nameof(world.PlaneHeight));
            _catalogs = !before.CatalogPaths.AsSpan().SequenceEqual(after.CatalogPaths);
            if (_catalogs && !world.CatalogPaths.Items.SequenceEqual(before.CatalogPaths))
                throw TileEditConflicts.Field(nameof(world.CatalogPaths));
        }

        internal void Apply(TileWorldDocument world)
        {
            if (_id) world.Id = Target.Id;
            if (_name) world.DisplayName = Target.DisplayName;
            if (_size) world.TileSize = Target.TileSize;
            if (Planes) world.PlaneCount = Target.PlaneCount;
            if (_height) world.PlaneHeight = Target.PlaneHeight;
            if (_catalogs)
            {
                world.CatalogPaths.Clear();
                world.CatalogPaths.AddItems(Target.CatalogPaths);
            }
        }
    }

    private static bool Check<T>(T before, T after, T now, string field)
    {
        var comparer = EqualityComparer<T>.Default;
        if (comparer.Equals(before, after)) return false;
        if (!comparer.Equals(before, now)) throw TileEditConflicts.Field(field);
        return true;
    }

    private static bool CheckBits(float before, float after, float now, string field)
    {
        if (TileValueEquality.SameBits(before, after)) return false;
        if (!TileValueEquality.SameBits(before, now)) throw TileEditConflicts.Field(field);
        return true;
    }
}
