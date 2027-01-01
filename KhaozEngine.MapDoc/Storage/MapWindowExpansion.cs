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
    void Read(MapPatchKey key, bool recordAnchor);
    /// <summary>The records that touch a read patch, or null when the source does not know them.</summary>
    IReadOnlyList<MapRecordRef>? Incidents(MapPatchKey key);
    /// <summary>True when the window lies over the patch, whatever its filters say.</summary>
    bool Meets(MapSurfacePatch patch);
    /// <summary>The slots that the footprints of the window need as floors and ceilings and that nobody has asked for.</summary>
    IReadOnlyList<MapPatchKey> Bounds();
    void CheckDepth(int depth);
}

/// <summary>Chooses the records of a window. A patch that the window meets brings all its records and asks what touches it.
/// Any other patch is read for a record, for heights or for a bound, and brings only what the window needs of it.</summary>
internal sealed class MapWindowExpansion(MapAcquiredFacts facts, MapSurfaceScope scope, MapEffectiveContext? context, IMapWindowReader reader)
{
    readonly SortedSet<Need> _pending = new();
    readonly HashSet<MapRecordRef> _scheduled = new();
    readonly SortedSet<(int Depth, MapPatchKey Key)> _heights = new();
    // No list names the ring of a room, or the strips and links of a placed building. So a ring waits for its room, a strip for its
    // chains, and a link for its openings and portals.
    readonly Dictionary<MapRecordRef, List<MapRecordRef>> _waiting = new();
    MapExactRect? _window;
    int _footprints;

    // Read inside the acquisition, which answers a window that no exact value can hold.
    MapExactRect Window => _window ??= scope.WorldRectangle();

    /// <summary>Takes in a patch that the search has found, or an empty slot that it has covered.</summary>
    internal void Found(MapPatchKey key) => Whole(key, 0);

    internal void Run()
    {
        (int Footprints, int Surfaces) bounded = (-1, 0);
        while (true)
        {
            if (_pending.Count != 0) Record();
            else if (bounded != (_footprints, facts.SurfaceCount))
            {
                IReadOnlyList<MapPatchKey> bounds = reader.Bounds();
                bounded = (_footprints, facts.SurfaceCount);
                foreach (MapPatchKey key in bounds) Bound(key);
            }
            else if (_heights.Count != 0) Heights();
            else return;
        }
    }

    void Bound(MapPatchKey key)
    {
        reader.Read(key, recordAnchor: false);
        if (facts.OwnedPatch(key) is { } patch && reader.Meets(patch)) Whole(key, 0);
        else Beside(key, 0);
    }

    void Heights()
    {
        var (depth, key) = _heights.Min;
        _heights.Remove((depth, key));
        if (facts.HasRead(key)) return;
        reader.Read(key, recordAnchor: false);
        Beside(key, depth);
    }

    void Record()
    {
        Need need = _pending.Min;
        _pending.Remove(need);
        MapRecordRef reference = need.Reference;
        if (facts.HasRecord(reference)) return;
        bool fresh = !facts.HasRead(reference.Anchor);
        if (fresh)
        {
            reader.CheckDepth(need.Depth);
            reader.Read(reference.Anchor, recordAnchor: true);
        }
        if ((fresh || facts.IsAside(reference.Anchor)) && facts.OwnedPatch(reference.Anchor) is { } patch)
        {
            if (reader.Meets(patch)) Whole(reference.Anchor, need.Depth);
            else if (fresh) Beside(reference.Anchor, need.Depth);
        }
        if (facts.HasRecord(reference)) return;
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
        if (facts.Status(key) == MapPatchStatus.Present && context?.HoldsWhole(key) == false)
        {
            facts.AddUnavailable("patch", key, MapPatchStatus.Unloaded);
            return;
        }
        if (facts.OwnedPatch(key) is { } patch)
            foreach (MapTopologyRecord record in InOrder(patch)) Give(new(record.Id, key), record, depth);
        // Nothing touches an empty slot, and what touches a patch that is not here is not known.
        if (facts.Status(key) != MapPatchStatus.Present) return;
        foreach (MapRecordRef reference in reader.Incidents(key) ?? []) Schedule(reference, depth + 1);
    }

    /// <summary>A patch that the window does not meet. It gives the rings that touch the window, and what belongs to a record of the window without a list that says so.</summary>
    void Beside(MapPatchKey key, int depth)
    {
        if (facts.OwnedPatch(key) is not { } patch) return;
        facts.SetAside(key, true);
        foreach (MapTopologyRecord record in InOrder(patch))
        {
            var reference = new MapRecordRef(record.Id, key);
            if (record is MapPrismDomain prism && MapEffectiveGeometry.Outline(context, prism).ToArray() is { Length: > 0 } ring
                && Window.Touches(MapEffectiveGeometry.Bounds(ring)))
                Give(reference, record, depth);
            else
                foreach (MapRecordRef named in WaitsFor(record))
                    if (facts.HasRecord(named)) Schedule(reference, depth + 1);
                    else Wait(named, reference);
        }
    }

    void Wait(MapRecordRef named, MapRecordRef follower)
    {
        Scene.MapSceneAdmission.Current?.ReserveBytes(96);
        if (_waiting.TryGetValue(named, out var waiting)) waiting.Add(follower);
        else _waiting.Add(named, [follower]);
    }

    static IEnumerable<MapRecordRef> WaitsFor(MapTopologyRecord record) => record switch
    {
        MapPrismDomain prism => [prism.Space],
        MapWallStrip strip => [strip.LowerChain, strip.UpperChain],
        MapVerticalLink link => link.Openings.Concat(link.Portals),
        _ => [],
    };

    void Give(MapRecordRef reference, MapTopologyRecord record, int depth)
    {
        if (!facts.Give(reference)) return;
        if (record is MapSpaceFootprint) _footprints++;
        foreach (string id in MapSurfaceReferences.Surfaces(record)) reader.Surface(id);
        foreach (MapRecordRef named in record is MapSpaceDoc space
            ? new[] { space.Parent, space.AliasOf }.OfType<MapRecordRef>() : MapSurfaceReferences.Records(record))
            Schedule(named, depth + 1);
        if (((record as MapBoundaryChain)?.SourcePatch ?? (record as MapHorizontalOpening)?.Patch) is { } heights && !facts.HasRead(heights))
        {
            Scene.MapSceneAdmission.Current?.ReserveBytes(64);
            _heights.Add((depth, heights));
        }
        if (_waiting.Remove(reference, out var waiting))
            foreach (MapRecordRef follower in waiting) Schedule(follower, depth + 1);
    }

    // A scene has read only what its counting records name, so its views give no other record.
    IOrderedEnumerable<MapTopologyRecord> InOrder(MapSurfacePatch patch) => (context?.RecordsOf(patch) ?? patch.Records).OrderBy(r => r.Id, StringComparer.Ordinal);

    void Schedule(MapRecordRef reference, int depth)
    {
        if (reference is null || string.IsNullOrWhiteSpace(reference.Id))
            throw new MapDocumentException(MapDocumentRefusal.SchemaValueRequired, "invalid acquired record reference")
            { Patch = reference?.Anchor, RecordId = reference?.Id, FieldPath = reference is null ? "reference" : nameof(reference.Id) };
        MapAcquiredFacts.ValidateKey(reference.Anchor);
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
