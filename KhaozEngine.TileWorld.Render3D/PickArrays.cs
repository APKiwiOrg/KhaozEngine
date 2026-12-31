using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld.Render3D;

/// <summary>The arrays of one object pick. Each thread keeps those of its last pick, so a repeated pick allocates nothing.</summary>
internal sealed class PickArrays
{
    [ThreadStatic] private static PickArrays? _kept;

    private khaoz_tiles_pick_object_slot[] _candidates = new khaoz_tiles_pick_object_slot[64];
    private string[] _keys = new string[16];
    private TileObjectArchetype?[] _archetypes = new TileObjectArchetype?[16];
    private khaoz_tiles_pick_box[] _boxes = new khaoz_tiles_pick_box[16];
    private khaoz_tiles_pick_object_hit[] _hits = new khaoz_tiles_pick_object_hit[64];
    private int _found, _used;

    internal ReadOnlySpan<khaoz_tiles_pick_object_slot> Candidates => _candidates.AsSpan(0, _found);
    internal ReadOnlySpan<khaoz_tiles_pick_box> Boxes => _boxes.AsSpan(0, _used);

    /// <summary>Room for one hit of each candidate.</summary>
    internal Span<khaoz_tiles_pick_object_hit> Hits
    {
        get
        {
            if (_hits.Length < _found) _hits = new khaoz_tiles_pick_object_hit[Grown(_found)];
            return _hits.AsSpan(0, _found);
        }
    }

    /// <summary>A pick inside of a bounds function finds none kept and gets arrays of its own.</summary>
    internal static PickArrays Take()
    {
        var arrays = _kept ?? new PickArrays();
        _kept = null;
        return arrays;
    }

    internal void Return()
    {
        Clear();
        _kept = this;
    }

    internal void Clear()
    {
        Array.Clear(_keys, 0, _used);
        Array.Clear(_archetypes, 0, _used);
        _found = _used = 0;
    }

    /// <summary>The key and the archetype of a candidate, as they were when the search ran.</summary>
    internal string KeyOf(uint candidate) => _keys[_candidates[candidate].archetype];
    internal TileObjectArchetype? ArchetypeOf(uint candidate) => _archetypes[_candidates[candidate].archetype];

    /// <summary>All the room there is, for the search to fill.</summary>
    internal khaoz_tiles_pick_object_slot[] RoomFor(int candidates)
    {
        if (_candidates.Length < candidates) _candidates = new khaoz_tiles_pick_object_slot[Grown(candidates)];
        return _candidates;
    }

    /// <summary>Takes over a search and reads its archetypes, each at its first candidate. Ids are not asked, because an edited one can lead to nothing or to another object.</summary>
    internal void Read(int found, TileWorldDocument document, TileWorldCatalogs catalogs)
    {
        Clear();
        _found = found;
        foreach (ref readonly var candidate in Candidates)
        {
            if (candidate.archetype != _used) continue;
            if (_used == _boxes.Length)
            {
                Array.Resize(ref _keys, _used * 2);
                Array.Resize(ref _archetypes, _used * 2);
                Array.Resize(ref _boxes, _used * 2);
            }
            string key = ObjectOf(document, candidate).ArchetypeId;
            _keys[_used] = key;
            _archetypes[_used++] = catalogs.Archetype(key);
        }
    }

    /// <summary>Right only until a function of the game runs, because it reads the live document.</summary>
    internal static TileObject ObjectOf(TileWorldDocument document, in khaoz_tiles_pick_object_slot candidate) =>
        document.GetRegion(new(candidate.region.rx, candidate.region.rz))!.Objects[(int)candidate.slot];

    /// <summary>Asks once for each archetype whether the cut counts for it and which box it has. False when none has one.</summary>
    internal bool AskBounds(IReadOnlySet<string>? cut, TileObjectRaycast.BoundsSource bounds)
    {
        bool any = false;
        for (int i = 0; i < _used; i++)
        {
            Vector3 min = default, max = default;
            bool found = _archetypes[i] is { } archetype && bounds(archetype, out min, out max);
            _boxes[i] = new khaoz_tiles_pick_box
            {
                low = new() { x = min.X, y = min.Y, z = min.Z },
                high = new() { x = max.X, y = max.Y, z = max.Z },
                found = found ? (byte)1 : (byte)0,
                cut = found && cut?.Contains(_keys[i]) == true ? (byte)1 : (byte)0,
            };
            any |= found;
        }
        return any;
    }

    private static int Grown(int count) => (int)Math.Min(BitOperations.RoundUpToPowerOf2((uint)count), (uint)Array.MaxLength);
}
