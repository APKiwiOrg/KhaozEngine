using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>What the expansion of a window asks of its acquisition.</summary>
internal interface IMapWindowReader
{
    MapSurfaceRef Surface(string id);
    /// <summary>A surface that the window does not take in.</summary>
    MapSurfaceRef Look(string id);
    void Read(MapPatchKey key, bool recordAnchor);
    /// <summary>The records that touch a read patch, or null when the source does not know them.</summary>
    IReadOnlyList<MapRecordRef>? Incidents(MapPatchKey key);
    /// <summary>The records that may lie over the window and that no list of a patch names. Only a ring may be one that does not.</summary>
    IReadOnlyList<MapRecordRef> Over();
    /// <summary>True when the window lies over the patch, whatever its filters say.</summary>
    bool Meets(MapSurfacePatch patch);
    /// <summary>The slots that the footprints of the window need as floors and ceilings and that nobody has asked for. What was read <paramref name="forLines"/> alone counts as not asked for.</summary>
    IReadOnlyList<MapPatchKey> Bounds(IReadOnlySet<MapPatchKey> forLines);
    void CheckDepth(int depth);
}

/// <summary>Chooses the records of a window. A patch that the window meets brings all its records and asks what touches it.
/// Any other patch is read for a record, for heights or for a bound, and brings what the window needs of it and what lies over the window.</summary>
internal sealed class MapWindowExpansion(MapAcquiredFacts facts, MapSurfaceScope scope, MapEffectiveContext? context, IMapWindowReader reader)
{
    readonly SortedSet<Need> _pending = new();
    readonly HashSet<MapRecordRef> _scheduled = new();
    readonly SortedSet<(int Depth, MapPatchKey Key)> _heights = new();
    // No list names the ring of a room, so a ring waits for its room.
    readonly Dictionary<MapRecordRef, List<MapRecordRef>> _rings = new();
    // No list knows a wall by the real place of its lines. So each patch that is read for its own sake has them read too. A patch that was read only for such a line asks only for those near the window, so no row leads on.
    readonly Dictionary<MapPatchKey, OrderedDictionary<MapRecordRef, int>> _standing = new();
    readonly SortedSet<(int Depth, MapPatchKey Key)> _carriers = new();
    readonly HashSet<MapPatchKey> _readForCarriers = new();
    // The limit counts the changes of patch on the way to a patch. The depth of a need counts the names on its way, and orders the reads.
    readonly MapPatchWays _ways = new();
    // A shorter way can come after a longer one, so a patch that is too far waits until no other record leads on.
    readonly List<Need> _far = new();
    MapRecordShapes? _shapes;
    MapExactRect? _window;
    MapSurfaceRef? _looked;
    int _footprints;

    // Read inside the acquisition, which answers a window that no exact value can hold.
    MapExactRect Window => _window ??= scope.WorldRectangle();

    /// <summary>Takes in a patch that the search has found, or an empty slot that it has covered.</summary>
    internal void Found(MapPatchKey key)
    {
        _ways.Reach(key, 0);
        Whole(key, 0);
    }

    internal void Run()
    {
        if (!scope.GroundAlone)
            foreach (MapRecordRef reference in reader.Over()) Over(reference);
        (int Footprints, int Surfaces) bounded = (-1, 0);
        while (true)
        {
            if (_pending.Count != 0) Record();
            else if (_far.Count != 0) Nearer();
            else if (bounded != (_footprints, facts.SurfaceCount))
            {
                IReadOnlyList<MapPatchKey> bounds = reader.Bounds(_readForCarriers);
                bounded = (_footprints, facts.SurfaceCount);
                foreach (MapPatchKey key in bounds) Bound(key);
            }
            else if (_heights.Count != 0) Heights();
            else if (_carriers.Count != 0) Carriers();
            else return;
        }
    }

    void Over(MapRecordRef reference)
    {
        if (facts.HasRecord(reference) || _scheduled.Contains(reference)) return;
        if (!facts.HasRead(reference.Anchor)) Bound(reference.Anchor);
        // The patch of a ring has told whether it lies over the window.
        if (!facts.HasRecord(reference) && facts.Stored(reference) is not MapPrismDomain) Schedule(reference, 1, reference.Anchor);
    }

    void Bound(MapPatchKey key)
    {
        _ways.Reach(key, 0);
        if (facts.HasRead(key))
        {
            Ask(key, 0);
            return;
        }
        reader.Read(key, recordAnchor: false);
        Arrive(key, 0);
    }

    void Arrive(MapPatchKey key, int depth)
    {
        if (facts.OwnedPatch(key) is { } patch && reader.Meets(patch)) Whole(key, depth);
        else Beside(key, depth);
    }

    void Heights()
    {
        var (depth, key) = _heights.Min;
        _heights.Remove((depth, key));
        if (facts.HasRead(key))
        {
            Ask(key, depth);
            return;
        }
        reader.Read(key, recordAnchor: false);
        Beside(key, depth);
    }

    void Carriers()
    {
        var (depth, key) = _carriers.Min;
        _carriers.Remove((depth, key));
        if (facts.HasRead(key)) return;
        reader.Read(key, recordAnchor: false);
        _readForCarriers.Add(key);
        Arrive(key, depth);
    }

    /// <summary>A patch that was read only for the line of a wall is now needed for its own sake.</summary>
    void Ask(MapPatchKey key, int depth)
    {
        if (!_readForCarriers.Remove(key) || !facts.IsAside(key)) return;
        foreach (MapTopologyRecord record in InOrder(facts.OwnedPatch(key)!))
            if (record is MapWallStrip or MapVerticalLink && !facts.HasRecord(new(record.Id, key))) Follow(new(new(record.Id, key), depth + 1), record);
    }

    void Record()
    {
        Need need = _pending.Min;
        _pending.Remove(need);
        MapRecordRef reference = need.Reference;
        Ask(reference.Anchor, need.Depth);
        if (facts.HasRecord(reference)) return;
        bool fresh = !facts.HasRead(reference.Anchor);
        if (fresh)
        {
            if (_ways[reference.Anchor] > scope.Limits.MaxRecordDepth)
            {
                _far.Add(need);
                return;
            }
            reader.CheckDepth(_ways[reference.Anchor]);
            reader.Read(reference.Anchor, recordAnchor: true);
        }
        if ((fresh || facts.IsAside(reference.Anchor)) && facts.OwnedPatch(reference.Anchor) is { } patch)
        {
            if (reader.Meets(patch)) Whole(reference.Anchor, need.Depth);
            else if (fresh) Beside(reference.Anchor, need.Depth);
        }
        if (facts.HasRecord(reference) || Withheld(reference.Anchor)) return;
        if (facts.Stored(reference) is { } record) Give(reference, record, need.Depth);
        else
        {
            MapPatchStatus status = facts.Status(reference.Anchor);
            facts.AddUnavailable(reference.Id, reference.Anchor,
                status is MapPatchStatus.Present or MapPatchStatus.KnownEmpty ? MapPatchStatus.Missing : status);
        }
    }

    /// <summary>The only way by which a patch becomes one that the window meets, whoever has asked for it.</summary>
    void Whole(MapPatchKey key, int depth)
    {
        facts.SetAside(key, false);
        if (scope.GroundAlone) return;
        // A scene reads what its windows find before it opens them. Any other patch lacks what its records name, down to the floors.
        if (Withheld(key))
        {
            facts.AddUnavailable("patch", key, MapPatchStatus.Unloaded);
            return;
        }
        if (facts.OwnedPatch(key) is { } patch)
            foreach (MapTopologyRecord record in InOrder(patch)) Give(new(record.Id, key), record, depth);
        Settle(key);
        // Nothing touches an empty slot, and what touches a patch that is not here is not known.
        if (facts.Status(key) != MapPatchStatus.Present) return;
        foreach (MapRecordRef reference in reader.Incidents(key) ?? []) Schedule(reference, depth + 1, key);
    }

    /// <summary>True for a patch that the window meets and that its scene did not read whole.</summary>
    bool Withheld(MapPatchKey key) => facts.Status(key) == MapPatchStatus.Present && !facts.IsAside(key) && context?.HoldsWhole(key) == false;

    /// <summary>A patch that the window does not meet. It gives what lies over the window at its real place, and the rings of the rooms that the window holds.</summary>
    void Beside(MapPatchKey key, int depth)
    {
        if (facts.OwnedPatch(key) is not { } patch) return;
        facts.SetAside(key, true);
        if (scope.GroundAlone) return;
        foreach (MapTopologyRecord record in InOrder(patch))
            if (MapRecordShapes.CoversCellsOf(key, record)) continue;
            else if (LiesOver(record)) Give(new(record.Id, key), record, depth);
            else Follow(new(new(record.Id, key), depth + 1), record);
        Settle(key);
    }

    /// <summary>Takes a record of a patch beside the window as soon as it lies over the window, and a ring as soon as the window holds its room.</summary>
    void Follow(Need need, MapTopologyRecord record)
    {
        if (record is MapPrismDomain { Space: var room })
        {
            if (facts.HasRecord(room)) Schedule(need.Reference, need.Depth, need.Reference.Anchor);
            else
            {
                Scene.MapSceneAdmission.Current?.ReserveBytes(96);
                if (_rings.TryGetValue(room, out var rings)) rings.Add(need.Reference);
                else _rings.Add(room, [need.Reference]);
            }
        }
        else if (LiesOver(record)) Schedule(need.Reference, need.Depth, need.Reference.Anchor);
        else
            foreach (MapPatchKey key in Shapes.Elsewhere(record))
            {
                _ways.Lead(need.Reference.Anchor, key, 1);
                if (!_readForCarriers.Contains(need.Reference.Anchor) || Shapes.IsNear(key, Window.Touches)) _carriers.Add((need.Depth, key));
                if (!_standing.TryGetValue(key, out var standing)) _standing.Add(key, standing = new());
                if (standing.ContainsKey(need.Reference)) continue;
                Scene.MapSceneAdmission.Current?.ReserveBytes(96);
                standing.Add(need.Reference, need.Depth);
            }
    }

    /// <summary>Asks again for what stands on records of a patch that is here now.</summary>
    void Settle(MapPatchKey key)
    {
        if (_standing.Remove(key, out var standing))
            foreach (var (reference, depth) in standing) Follow(new(reference, depth), facts.Stored(reference)!);
    }

    bool LiesOver(MapTopologyRecord record) => Shapes.LiesOver(record, Window.Touches);

    MapRecordShapes Shapes => _shapes ??= new(id => Look(id).Frame, (kind, id) => context?.Transform(kind, id), facts.Stored, facts.HasRead);
    MapSurfaceRef Look(string id) => facts.TrySurface(id, out MapSurfaceRef? held) ? held! : _looked?.Id == id ? _looked : _looked = reader.Look(id);

    void Give(MapRecordRef reference, MapTopologyRecord record, int depth)
    {
        if (!facts.Give(reference)) return;
        if (record is MapSpaceFootprint) _footprints++;
        foreach (string id in MapSurfaceReferences.Surfaces(record)) reader.Surface(id);
        foreach (MapRecordRef named in record is MapSpaceDoc space
            ? new[] { space.Parent, space.AliasOf }.OfType<MapRecordRef>() : MapSurfaceReferences.Records(record))
            Schedule(named, depth + 1, reference.Anchor);
        if (((record as MapBoundaryChain)?.SourcePatch ?? (record as MapHorizontalOpening)?.Patch) is { } heights &&
            (!facts.HasRead(heights) || _readForCarriers.Contains(heights)))
        {
            Scene.MapSceneAdmission.Current?.ReserveBytes(64);
            _heights.Add((depth, heights));
            _ways.Lead(reference.Anchor, heights, 0);
        }
        if (_rings.Remove(reference, out var rings))
            foreach (MapRecordRef ring in rings) Schedule(ring, depth + 1, reference.Anchor);
    }

    // A scene has read only what its counting records name, so its views give no other record.
    IOrderedEnumerable<MapTopologyRecord> InOrder(MapSurfacePatch patch) => (context?.RecordsOf(patch) ?? patch.Records).OrderBy(r => r.Id, StringComparer.Ordinal);

    /// <summary>Takes up what waits as soon as its patch has a way within the limit, and refuses the window when none has.</summary>
    void Nearer()
    {
        _ways.Shorten();
        reader.CheckDepth(_far.Min(need => _ways[need.Reference.Anchor]));
        _pending.UnionWith(_far.Where(need => _ways[need.Reference.Anchor] <= scope.Limits.MaxRecordDepth));
        _far.RemoveAll(_pending.Contains);
    }

    void Schedule(MapRecordRef reference, int depth, MapPatchKey from)
    {
        if (reference is null || string.IsNullOrWhiteSpace(reference.Id))
            throw new MapDocumentException(MapDocumentRefusal.SchemaValueRequired, "invalid acquired record reference")
            { Patch = reference?.Anchor, RecordId = reference?.Id, FieldPath = reference is null ? "reference" : nameof(reference.Id) };
        MapAcquiredFacts.ValidateKey(reference.Anchor);
        _ways.Lead(from, reference.Anchor, 1);
        if (_scheduled.Contains(reference)) return;
        Scene.MapSceneAdmission.Current?.ReserveBytes(96);
        _scheduled.Add(reference);
        _pending.Add(new(reference, depth));
    }

    readonly record struct Need(MapRecordRef Reference, int Depth) : IComparable<Need>
    {
        public int CompareTo(Need other)
        {
            int depth = Depth.CompareTo(other.Depth), anchor = Reference.Anchor.CompareTo(other.Reference.Anchor);
            return depth != 0 ? depth : anchor != 0 ? anchor : StringComparer.Ordinal.Compare(Reference.Id, other.Reference.Id);
        }
    }
}
