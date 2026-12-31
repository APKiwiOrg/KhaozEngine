using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed class TileRegionChanges
{
    private readonly LinkedList<TileRegion> _order = [];
    private readonly TileEditNotes<Note> _notes = new();

    private readonly record struct Note(LinkedListNode<TileRegion> Node, LinkedListNode<TileRegion>? Previous, bool Loaded);

    internal int Mark => _notes.Count;
    internal void Begin() => _notes.Begin();
    internal void End() => _notes.End();

    internal void ReserveWrite(TileRegion region)
    {
        if (!ReferenceEquals(_order.Last, region.ChangeNode)) _notes.Reserve();
    }

    internal void ReserveMembership() => _notes.Reserve();

    internal void Add(LinkedListNode<TileRegion> node)
    {
        _notes.Add(new(node, null, false));
        node.Value.ChangeNode = node;
        _order.AddLast(node);
    }

    internal void Changed(TileRegion region)
    {
        var node = region.ChangeNode!;
        if (ReferenceEquals(node, _order.Last)) return;
        _notes.Add(new(node, node.Previous, true));
        _order.Remove(node);
        _order.AddLast(node);
    }

    internal void Remove(TileRegion region)
    {
        var node = region.ChangeNode!;
        _notes.Add(new(node, node.Previous, true));
        _order.Remove(node);
        region.ChangeNode = null;
    }

    internal void PutBack(int mark)
    {
        var notes = _notes.Since(mark);
        for (int i = notes.Length - 1; i >= 0; i--)
        {
            var (node, previous, loaded) = notes[i];
            if (node.List is not null) _order.Remove(node);
            if (!loaded)
            {
                if (ReferenceEquals(node.Value.ChangeNode, node)) node.Value.ChangeNode = null;
                continue;
            }
            if (previous is null) _order.AddFirst(node);
            else _order.AddAfter(previous, node);
            node.Value.ChangeNode = node;
        }
        _notes.Discard(mark);
    }

    internal TileRegion[] Since(ulong time)
    {
        int count = 0;
        for (var node = _order.Last; node is not null && node.Value.ChangedAt > time; node = node.Previous)
            count++;
        if (count == 0) return [];
        var changed = new TileRegion[count];
        var next = _order.Last!;
        for (int i = 0; i < count; i++)
        {
            changed[i] = next.Value;
            next = next.Previous!;
        }
        if (count > 1) Array.Sort(changed, static (a, b) => a.JoinedAt.CompareTo(b.JoinedAt));
        return changed;
    }
}
