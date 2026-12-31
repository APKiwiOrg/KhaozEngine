using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld.Render3D;

/// <summary>The arrays of one object pick. Each thread keeps those of its last pick, so a repeated pick allocates nothing.</summary>
internal sealed class PickArrays
{
    [ThreadStatic] private static PickArrays? _kept;

    private string[] _keys = new string[16];
    private TileObjectArchetype?[] _archetypes = new TileObjectArchetype?[16];
    private khaoz_tiles_pick_box[] _boxes = new khaoz_tiles_pick_box[16];
    private khaoz_tiles_pick_object_hit[] _hits = new khaoz_tiles_pick_object_hit[64];
    private int _used;

    internal khaoz_tiles_pick_object_slot[] Candidates { get; set; } = new khaoz_tiles_pick_object_slot[64];
    internal ReadOnlySpan<khaoz_tiles_pick_box> Boxes => _boxes.AsSpan(0, _used);

    /// <summary>A pick inside of a bounds function finds none kept and gets arrays of its own.</summary>
    internal static PickArrays Take()
    {
        var arrays = _kept ?? new PickArrays();
        _kept = null;
        return arrays;
    }

    internal void Return()
    {
        Array.Clear(_keys, 0, _used);
        Array.Clear(_archetypes, 0, _used);
        _used = 0;
        _kept = this;
    }

    internal static int Grown(int count) => (int)Math.Min(BitOperations.RoundUpToPowerOf2((uint)count), (uint)Array.MaxLength);

    internal Span<khaoz_tiles_pick_object_hit> HitsFor(int candidates)
    {
        if (_hits.Length < candidates) _hits = new khaoz_tiles_pick_object_hit[Grown(candidates)];
        return _hits.AsSpan(0, candidates);
    }

    /// <summary>The key of an archetype as the objects of the search name it.</summary>
    internal string KeyOf(uint archetype) => _keys[archetype];

    /// <summary>Reads the archetypes of a search, each at its first candidate. Ids are not asked, because an edited one can lead to nothing or to another object.</summary>
    internal void ReadArchetypes(TileWorldDocument document, TileWorldCatalogs catalogs,
        ReadOnlySpan<khaoz_tiles_pick_object_slot> candidates, IReadOnlySet<string>? cut)
    {
        foreach (ref readonly var candidate in candidates)
        {
            if (candidate.archetype != _used) continue;
            if (_used == _boxes.Length)
            {
                Array.Resize(ref _keys, _used * 2);
                Array.Resize(ref _archetypes, _used * 2);
                Array.Resize(ref _boxes, _used * 2);
            }
            string key = document.GetRegion(new(candidate.region.rx, candidate.region.rz))!.Objects[(int)candidate.slot].ArchetypeId;
            _keys[_used] = key;
            _archetypes[_used] = catalogs.Archetype(key);
            _boxes[_used++].cut = cut?.Contains(key) == true ? (byte)1 : (byte)0;
        }
    }

    /// <summary>Asks for the box of each archetype once. False when none has one.</summary>
    internal bool AskBounds(TileObjectRaycast.BoundsSource bounds)
    {
        bool any = false;
        for (int i = 0; i < _used; i++)
        {
            Vector3 min = default, max = default;
            bool found = _archetypes[i] is { } archetype && bounds(archetype, out min, out max);
            ref var box = ref _boxes[i];
            box.found = found ? (byte)1 : (byte)0;
            box.low = new() { x = min.X, y = min.Y, z = min.Z };
            box.high = new() { x = max.X, y = max.Y, z = max.Z };
            any |= found;
        }
        return any;
    }
}
