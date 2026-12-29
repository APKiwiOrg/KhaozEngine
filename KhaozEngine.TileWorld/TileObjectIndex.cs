using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace KhaozEngine.TileWorld;

/// <summary>The region of each object id. It notes every write while a step runs.</summary>
internal sealed class TileObjectIndex
{
    internal readonly record struct Entry(TileRegion Region, TileObject Item);

    private Dictionary<long, Entry> _regions = new(TileFileKeyHash.Instance);
    private readonly HashSet<long> _possibleDuplicates = new(TileFileKeyHash.Instance);
    private readonly List<Note> _notes = [];
    private int _depth;

    private readonly record struct Note(long Id, Entry? Previous, Dictionary<long, Entry>? Table = null);

    internal Entry? Find(long id) => _regions.TryGetValue(id, out var entry) ? entry : null;
    internal bool MayHaveCopies(long id) => _possibleDuplicates.Contains(id);

    internal void Reserve(int more)
    {
        _regions.EnsureCapacity(checked(_regions.Count + more));
        _possibleDuplicates.EnsureCapacity(checked(_possibleDuplicates.Count + more));
        ReserveNotes(more);
    }

    internal void ReserveNotes(int more)
    {
        if (_depth != 0) _notes.EnsureCapacity(checked(_notes.Count + more));
    }

    internal void Set(TileObject item, TileRegion region, bool added)
    {
        long id = item.Id;
        ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(_regions, id, out bool present);
        if (_depth != 0) _notes.Add(new(id, present ? entry : null));
        if (added && present && !ReferenceEquals(entry.Item, item)) _possibleDuplicates.Add(id);
        entry = new(region, item);
    }

    internal void Remove(long id)
    {
        if (!_regions.TryGetValue(id, out var region)) return;
        if (_depth != 0) _notes.Add(new(id, region));
        _regions.Remove(id);
    }

    /// <summary>Builds the new index beside the old one and then changes them over.</summary>
    internal void Rebuild(TileRegionTable.Loop regions)
    {
        var table = new Dictionary<long, Entry>(Comparer);
        foreach (var region in regions)
            foreach (var item in region.Objects)
            {
                if (!table.TryAdd(item.Id, new(region, item)))
                {
                    _possibleDuplicates.Add(item.Id);
                    table[item.Id] = new(region, item);
                }
            }
        if (_depth != 0) _notes.Add(new(0, null, _regions));
        _regions = table;
    }

    /// <summary>The number of notes, which is the place to go back to.</summary>
    internal int BeginNotes()
    {
        _depth++;
        return _notes.Count;
    }

    internal void GoBack(int place)
    {
        for (int i = _notes.Count - 1; i >= place; i--)
        {
            var note = _notes[i];
            if (note.Table is not null) _regions = note.Table;
            else if (note.Previous is { } region) _regions[note.Id] = region;
            else _regions.Remove(note.Id);
        }
        _notes.RemoveRange(place, _notes.Count - place);
    }

    internal void EndNotes()
    {
        if (--_depth == 0) _notes.Clear();
    }

    internal IEqualityComparer<long> Comparer => _regions.Comparer;
}
