using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld;

/// <summary>A list exceeds the capacity of its native block or managed staging array.</summary>
internal sealed class TileRowSizeException() : InvalidOperationException("The list does not fit in a tile row block.");

/// <summary>Packs one list into a native block, reusing scratch space on the writing thread.</summary>
internal sealed unsafe class TileRowWriter
{
    private static readonly khaoz_tiles_text_place NoText = new() { length = uint.MaxValue };
    private byte[] _rows = [];
    private char[] _texts = [];
    private TextEntry[] _table = new TextEntry[256];
    private int _used;
    private int _entries;
    private int _maxTextUnits;
    private uint _stamp;

    internal TileNativeBlock Write(ReadOnlySpan<TileObject> objects)
    {
        Begin(TileBlockKind.Objects, objects.Length);
        var rows = MemoryMarshal.Cast<byte, khaoz_tiles_object_slot>(_rows.AsSpan())[..objects.Length];
        for (int i = 0; i < objects.Length; i++)
        {
            TileObject item = objects[i];
            rows[i] = new khaoz_tiles_object_slot
            {
                id = item.Id,
                x = item.X,
                z = item.Z,
                plane = item.Plane,
                rotation = item.Rotation,
                archetype = Place(item.ArchetypeId),
                tags = Place(item.Tags),
            };
        }
        return Finish(TileBlockKind.Objects, objects.Length);
    }

    internal TileNativeBlock Write(ReadOnlySpan<TileMarker> markers)
    {
        Begin(TileBlockKind.Markers, markers.Length);
        var rows = MemoryMarshal.Cast<byte, khaoz_tiles_marker_slot>(_rows.AsSpan())[..markers.Length];
        for (int i = 0; i < markers.Length; i++)
        {
            TileMarker item = markers[i];
            rows[i] = new khaoz_tiles_marker_slot
            {
                x = item.X,
                z = item.Z,
                plane = item.Plane,
                name = Place(item.Name),
                tags = Place(item.Tags),
            };
        }
        return Finish(TileBlockKind.Markers, markers.Length);
    }

    private void Begin(TileBlockKind kind, int count)
    {
        long rowBytes = (long)count * TileNativeBlock.SlotSize(kind);
        EnsureRoom(ref _rows, rowBytes);
        _maxTextUnits = (int)((uint.MaxValue - rowBytes) / sizeof(char));
        _used = 0;
        _entries = 0;
        if (++_stamp != 0) return;
        Array.Clear(_table);
        _stamp = 1;
    }

    private TileNativeBlock Finish(TileBlockKind kind, int count)
    {
        fixed (byte* rows = _rows)
            return new TileNativeBlock(kind, count, rows, _texts.AsSpan(0, _used));
    }

    private khaoz_tiles_text_place Place(string? text)
    {
        if (text is null) return NoText;
        EnsureRoom(ref _texts, (long)_used + text.Length);
        text.AsSpan().CopyTo(_texts.AsSpan(_used));
        return Keep(text.Length);
    }

    private khaoz_tiles_text_place Place(TileList<string>? tags)
    {
        if (tags is null) return NoText;
        ReadOnlySpan<string> items = tags.Items;
        long units = 2;
        foreach (string? tag in items) units += 2L + (tag?.Length ?? 0);
        EnsureRoom(ref _texts, _used + units);

        int at = _used;
        PutNumber(ref at, (uint)items.Length);
        foreach (string? tag in items)
        {
            PutNumber(ref at, tag is null ? uint.MaxValue : (uint)tag.Length);
            if (tag is null) continue;
            tag.AsSpan().CopyTo(_texts.AsSpan(at));
            at += tag.Length;
        }
        return Keep((int)units);
    }

    private void PutNumber(ref int at, uint value)
    {
        _texts[at++] = (char)value;
        _texts[at++] = (char)(value >> 16);
    }

    private khaoz_tiles_text_place Keep(int length)
    {
        ReadOnlySpan<char> units = _texts.AsSpan(_used, length);
        uint hash = HashUnits(units);
        uint mask = (uint)_table.Length - 1;
        for (uint i = hash; ; i++)
        {
            ref TextEntry entry = ref _table[i & mask];
            if (entry.Stamp != _stamp)
            {
                if (length > _maxTextUnits - _used) throw new TileRowSizeException();
                var place = new khaoz_tiles_text_place { offset = (uint)_used, length = (uint)length };
                entry = new TextEntry(hash, _stamp, place);
                _used += length;
                if (++_entries > _table.Length / 2) Widen();
                return place;
            }
            if (entry.Hash == hash && entry.Place.length == length &&
                units.SequenceEqual(_texts.AsSpan((int)entry.Place.offset, length)))
                return entry.Place;
        }
    }

    private void Widen()
    {
        if (_table.Length > Array.MaxLength / 2) throw new TileRowSizeException();
        var wider = new TextEntry[_table.Length * 2];
        uint mask = (uint)wider.Length - 1;
        foreach (TextEntry entry in _table)
        {
            if (entry.Stamp != _stamp) continue;
            uint i = entry.Hash;
            while (wider[i & mask].Stamp == _stamp) i++;
            wider[i & mask] = entry;
        }
        _table = wider;
    }

    private static void EnsureRoom<T>(ref T[] array, long required)
    {
        if (required <= array.Length) return;
        if (required > Array.MaxLength) throw new TileRowSizeException();
        int capacity = (int)Math.Min(Array.MaxLength, Math.Max(required, Math.Max(256L, 2L * array.Length)));
        Array.Resize(ref array, capacity);
    }

    private static uint HashUnits(ReadOnlySpan<char> units)
    {
        const ulong multiplier = 0x9E3779B97F4A7C15UL;
        ulong hash = (uint)units.Length * multiplier;
        if (units.Length < 4)
        {
            foreach (char unit in units) hash = (hash ^ unit) * multiplier;
            return (uint)(hash >> 32);
        }

        ref byte start = ref Unsafe.As<char, byte>(ref MemoryMarshal.GetReference(units));
        int last = units.Length - 4;
        for (int i = 0; i < last; i += 4)
        {
            hash = (hash ^ Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref start, (nint)i * sizeof(char)))) * multiplier;
            hash ^= hash >> 32;
        }
        hash = (hash ^ Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref start, (nint)last * sizeof(char)))) * multiplier;
        return (uint)(hash >> 32);
    }

    private readonly record struct TextEntry(uint Hash, uint Stamp, khaoz_tiles_text_place Place);
}
