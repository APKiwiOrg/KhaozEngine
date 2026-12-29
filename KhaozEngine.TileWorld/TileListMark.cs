using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed class TileListMark<TItem, TValue> where TItem : class where TValue : class
{
    private const int ChunkSize = 32;
    internal readonly record struct Row(TItem Item, TValue Value);

    private readonly Row[][] _chunks;
    internal int Count { get; }
    internal TileNativeBlock? Rows { get; init; }
    internal ref readonly Row this[int index] => ref _chunks[index / ChunkSize][index % ChunkSize];

    internal IEnumerable<TValue> Values
    {
        get
        {
            for (int i = 0; i < Count; i++) yield return this[i].Value;
        }
    }

    internal TileListMark(ReadOnlySpan<TItem> items, Func<TItem, TValue> capture, TileListMark<TItem, TValue>? previous,
        int first, int end)
    {
        Count = items.Length;
        if (items.IsEmpty)
        {
            _chunks = [];
            return;
        }
        _chunks = new Row[(Count - 1) / ChunkSize + 1][];
        for (int chunk = 0; chunk < _chunks.Length; chunk++)
        {
            int start = chunk * ChunkSize;
            int size = Math.Min(Count - start, ChunkSize);
            if (previous is not null && start + size <= previous.Count && (start + size <= first || start >= end))
            {
                _chunks[chunk] = previous._chunks[chunk];
                continue;
            }
            var rows = new Row[size];
            for (int i = 0; i < size; i++)
            {
                var item = items[start + i];
                rows[i] = new(item, capture(item));
            }
            _chunks[chunk] = rows;
        }
    }

    internal TileListMark(TItem[] items, TValue[] values)
    {
        Count = items.Length;
        _chunks = Count == 0 ? [] : new Row[(Count - 1) / ChunkSize + 1][];
        for (int start = 0; start < Count; start += ChunkSize)
        {
            var rows = new Row[Math.Min(Count - start, ChunkSize)];
            for (int i = 0; i < rows.Length; i++) rows[i] = new(items[start + i], values[start + i]);
            _chunks[start / ChunkSize] = rows;
        }
    }

    internal (int First, int BeforeEnd, int AfterEnd) Difference(TileListMark<TItem, TValue> after)
    {
        int first = 0, common = Math.Min(Count, after.Count);
        while (first < common)
        {
            if (first % ChunkSize == 0 && ReferenceEquals(_chunks[first / ChunkSize], after._chunks[first / ChunkSize]))
                first += Math.Min(common - first, ChunkSize);
            else if (Same(first, after, first)) first++;
            else break;
        }
        int beforeEnd = Count, afterEnd = after.Count;
        while (beforeEnd > first && afterEnd > first)
        {
            if (beforeEnd == afterEnd && beforeEnd % ChunkSize == 0 && beforeEnd - first >= ChunkSize &&
                ReferenceEquals(_chunks[(beforeEnd - 1) / ChunkSize], after._chunks[(afterEnd - 1) / ChunkSize]))
            {
                beforeEnd -= ChunkSize;
                afterEnd -= ChunkSize;
            }
            else if (Same(beforeEnd - 1, after, afterEnd - 1))
            {
                beforeEnd--;
                afterEnd--;
            }
            else break;
        }
        return (first, beforeEnd, afterEnd);
    }

    private bool Same(int index, TileListMark<TItem, TValue> after, int afterIndex) =>
        ReferenceEquals(this[index].Item, after[afterIndex].Item) && ReferenceEquals(this[index].Value, after[afterIndex].Value);
}
