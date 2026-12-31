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
        TileFileText.Same(a.Id, b.Id) && TileFileText.Same(a.DisplayName, b.DisplayName) && a.PlaneCount == b.PlaneCount &&
        TileValueEquality.SameBits(a.TileSize, b.TileSize) && TileValueEquality.SameBits(a.PlaneHeight, b.PlaneHeight) &&
        TileFileText.SameSequence(a.CatalogPaths, b.CatalogPaths);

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
        if (a is null || b is null || !TileFileText.Same(a.Id, b.Id)) return false;
        static byte[] Encode(TileFoliageLayer layer)
        {
            var row = TileWorldFile.FoliageToDto(layer);
            row.Id = TileFileText.Spelling(row.Id);
            foreach (var archetype in row.Archetypes) archetype.Id = TileFileText.Spelling(archetype.Id);
            return TileManifestRows.Stage(new() { FoliageLayers = [row] }, "").Encode();
        }
        return Encode(a).AsSpan().SequenceEqual(Encode(b));
    }

    private static bool SameClearance(TileClearanceSettings? a, TileClearanceSettings? b) =>
        ReferenceEquals(a, b) || (a is not null && b is not null && TileFileText.Same(a.MeshRoot, b.MeshRoot) &&
            TileFileText.Same(a.WaiverTag, b.WaiverTag) && TileValueEquality.SameBits(a.CellSize, b.CellSize) && SameRules(a.Rules, b.Rules));

    private static bool SameRules(IReadOnlyList<TileClearanceRule> before, IReadOnlyList<TileClearanceRule> after)
    {
        if (ReferenceEquals(before, after)) return true;
        if (before.Count != after.Count) return false;
        for (int i = 0; i < before.Count; i++)
        {
            var a = before[i];
            var b = after[i];
            if (!TileFileText.Same(a.Name, b.Name) || a.Tolerance != b.Tolerance ||
                !TileFileText.SameSequence(a.SubjectTags, b.SubjectTags) ||
                !TileFileText.SameSequence(a.ObstacleTags, b.ObstacleTags)) return false;
        }
        return true;
    }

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
        if (!AffectsAreas(parts)) return;
        foreach (var region in world.LoadedRegions)
            for (int plane = 0; plane < region.Planes.Length; plane++)
                areas.Add(new(TileChangeRecorder.RegionArea(region.Coord), plane, false));
    }

    internal static bool AffectsAreas(TilePartsChange parts) =>
        parts.Before.PlaneCount != parts.After.PlaneCount ||
        !TileValueEquality.SameBits(parts.Before.TileSize, parts.After.TileSize) ||
        !TileValueEquality.SameBits(parts.Before.PlaneHeight, parts.After.PlaneHeight);

    internal readonly record struct FoliageChange(TileFoliageLayer? Before, TileFoliageLayer? After, int Index, bool Moved);

    /// <summary>The layers that went, changed or took another place among the others, and then the ones that came.</summary>
    internal static List<FoliageChange> ChangedFoliage(TileFoliageLayer[] before, TileFoliageLayer[] after)
    {
        List<FoliageChange> changes = [];
        if (SameFoliage(before, after)) return changes;
        string[] sharedBefore = SharedIds(before, after), sharedAfter = SharedIds(after, before);
        foreach (var old in before)
        {
            int index = Array.FindIndex(after, layer => TileFileText.Same(layer.Id, old.Id));
            var layer = index < 0 ? null : after[index];
            string id = TileFileText.Spelling(old.Id);
            bool moved = layer is not null && Array.IndexOf(sharedBefore, id) != Array.IndexOf(sharedAfter, id);
            if (moved || !SameFoliage(old, layer)) changes.Add(new(old, layer, index, moved));
        }
        for (int i = 0; i < after.Length; i++)
            if (!Array.Exists(before, old => TileFileText.Same(old.Id, after[i].Id))) changes.Add(new(null, after[i], i, false));
        return changes;
    }

    private static string[] SharedIds(TileFoliageLayer[] first, TileFoliageLayer[] second) =>
        first.Where(layer => Array.Exists(second, other => TileFileText.Same(other.Id, layer.Id)))
            .Select(layer => TileFileText.Spelling(layer.Id)).ToArray();

    internal sealed class Replay
    {
        private readonly TileWorldDocument _world;
        private readonly Header _header;
        private readonly List<Foliage> _foliage;
        private readonly TileClearanceSettings? _clearance;
        private readonly bool _writeClearance;

        internal int PlaneCount => _header.Planes ? _header.Target.PlaneCount : _world.PlaneCount;
        internal bool ChangesPlaneCount => _header.Planes;

        private readonly record struct Foliage(TileFoliageLayer? Current, int Index, TileFoliageLayer? Layer, bool Moved = false);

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
                    if ((uint)layer.Plane >= (uint)PlaneCount && !_foliage.Exists(change => ReferenceEquals(change.Current, layer)))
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
            HashSet<TileFoliageLayer>? moves = null;
            foreach (var change in _foliage)
            {
                if (change.Current is not { } current) continue;
                if (change.Layer is null) _world.RemoveFoliageLayer(current.Id);
                else if (change.Moved) (moves ??= new(ReferenceEqualityComparer.Instance)).Add(current);
                else _world.ReplaceFoliageForReplay(current, change.Layer);
            }
            if (moves is not null)
                _world.MoveFoliageForReplay(moves, _foliage.Where(change => change.Moved)
                    .OrderBy(change => change.Index).Select(change => change.Layer!).ToArray());
            foreach (var change in _foliage.OrderBy(change => change.Index))
                if (change.Current is null && change.Layer is { } layer) _world.PlaceFoliageForReplay(layer, change.Index);
            if (_writeClearance) _world.SetClearance(_clearance);
        }

        private static List<Foliage> FindFoliage(TileWorldDocument world, TileFoliageLayer[] before, TileFoliageLayer[] after)
        {
            List<Foliage> changes = [];
            if (SameFoliage(before, after)) return changes;
            var sharedBefore = SharedIds(before, after);
            if (!sharedBefore.AsSpan().SequenceEqual(SharedIds(after, before))) CheckFoliageOrder(world, sharedBefore);
            foreach (var change in ChangedFoliage(before, after))
            {
                string id = (change.Before ?? change.After)!.Id;
                var current = FindFoliage(world, id);
                if (!SameFoliage(change.Before, current)) throw TileEditConflicts.Foliage(id);
                changes.Add(new(current, change.Index, change.After, change.Moved));
            }
            return changes;
        }

        private static TileFoliageLayer? FindFoliage(TileWorldDocument world, string id) =>
            world.FoliageLayers.FirstOrDefault(layer => TileFileText.Same(layer.Id, id));

        private static void CheckFoliageOrder(TileWorldDocument world, string[] shared)
        {
            var current = world.FoliageLayers.Select(layer => TileFileText.Spelling(layer.Id))
                .Where(id => Array.IndexOf(shared, id) >= 0).ToArray();
            var expected = shared.Where(id => Array.IndexOf(current, id) >= 0).ToArray();
            for (int i = 0; i < expected.Length; i++)
                if (current[i] != expected[i]) throw TileEditConflicts.Foliage(expected[i]);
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
        bool rules = !SameRules(before.Rules, after.Rules);
        if (rules && !SameRules(before.Rules, now.Rules)) throw TileEditConflicts.Field(nameof(now.Rules));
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
            _catalogs = !TileFileText.SameSequence(before.CatalogPaths, after.CatalogPaths);
            if (_catalogs && !TileFileText.SameSequence(world.CatalogPaths, before.CatalogPaths))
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

    private static bool Check(string? before, string? after, string? now, string field)
    {
        if (TileFileText.Same(before, after)) return false;
        if (!TileFileText.Same(before, now)) throw TileEditConflicts.Field(field);
        return true;
    }

    private static bool CheckBits(float before, float after, float now, string field)
    {
        if (TileValueEquality.SameBits(before, after)) return false;
        if (!TileValueEquality.SameBits(before, now)) throw TileEditConflicts.Field(field);
        return true;
    }
}
