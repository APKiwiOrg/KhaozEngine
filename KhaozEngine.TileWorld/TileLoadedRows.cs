using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld;

internal static unsafe class TileLoadedRows
{
    internal static void Load(TileRegion region, TileNativeBlock? objects, TileNativeBlock? markers)
    {
        Dictionary<string, string>? strings = objects is null && markers is null ? null : new(StringComparer.Ordinal);
        region.ObjectRows.LoadMarked(objects, objects is null ? [] : ReadObjects(objects, strings!));
        region.MarkerRows.LoadMarked(markers, markers is null ? [] : ReadMarkers(markers, strings!));
    }

    private static TileObject[] ReadObjects(TileNativeBlock block, Dictionary<string, string> strings)
    {
        ObjectDisposedException.ThrowIf(block.HasEnded, block);
        if (block.Kind != TileBlockKind.Objects) throw new InvalidDataException("Invalid shared tile object block.");
        var rows = new ReadOnlySpan<khaoz_tiles_object_slot>(block.Data, block.Slots);
        var text = new TextReader(block, strings);
        var items = new TileObject[rows.Length];
        for (int i = 0; i < items.Length; i++)
        {
            ref readonly var row = ref rows[i];
            items[i] = new TileObject
            {
                Id = row.id, X = row.x, Z = row.z, Plane = row.plane, Rotation = row.rotation,
                ArchetypeId = text.Read(row.archetype)!,
                Tags = text.Tags(row.tags),
            };
        }
        GC.KeepAlive(block);
        return items;
    }

    private static TileMarker[] ReadMarkers(TileNativeBlock block, Dictionary<string, string> strings)
    {
        ObjectDisposedException.ThrowIf(block.HasEnded, block);
        if (block.Kind != TileBlockKind.Markers) throw new InvalidDataException("Invalid shared tile marker block.");
        var rows = new ReadOnlySpan<khaoz_tiles_marker_slot>(block.Data, block.Slots);
        var text = new TextReader(block, strings);
        var items = new TileMarker[rows.Length];
        for (int i = 0; i < items.Length; i++)
        {
            ref readonly var row = ref rows[i];
            items[i] = new TileMarker
            {
                Name = text.Read(row.name)!, X = row.x, Z = row.z, Plane = row.plane,
                Tags = text.Tags(row.tags),
            };
        }
        GC.KeepAlive(block);
        return items;
    }

    private readonly ref struct TextReader
    {
        private readonly ReadOnlySpan<char> _units;
        private readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _strings;

        internal TextReader(TileNativeBlock block, Dictionary<string, string> strings)
        {
            _units = new((byte*)block.Data + (long)block.Slots * TileNativeBlock.SlotSize(block.Kind), block.TextUnits);
            _strings = strings.GetAlternateLookup<ReadOnlySpan<char>>();
        }

        internal string? Read(khaoz_tiles_text_place place) =>
            place.length == uint.MaxValue ? null : Intern(_units.Slice((int)place.offset, (int)place.length));

        internal TileList<string>? Tags(khaoz_tiles_text_place place)
        {
            if (place.length == uint.MaxValue) return null;
            var run = _units.Slice((int)place.offset, (int)place.length);
            uint count = TakeNumber(ref run);
            if (count > (uint)run.Length / 2) throw new InvalidDataException("Invalid shared tile tag count.");
            var tags = new TileList<string>();
            for (uint i = 0; i < count; i++)
            {
                uint length = TakeNumber(ref run);
                if (length == uint.MaxValue)
                {
                    tags.Add(null!);
                    continue;
                }
                if (length > (uint)run.Length) throw new InvalidDataException("Invalid shared tile tag length.");
                tags.Add(Intern(run[..(int)length]));
                run = run[(int)length..];
            }
            if (!run.IsEmpty) throw new InvalidDataException("Invalid shared tile tag run.");
            return tags;
        }

        private static uint TakeNumber(ref ReadOnlySpan<char> run)
        {
            if (run.Length < 2) throw new InvalidDataException("Incomplete shared tile tag run.");
            uint value = run[0] | ((uint)run[1] << 16);
            run = run[2..];
            return value;
        }

        private string Intern(ReadOnlySpan<char> units)
        {
            if (_strings.TryGetValue(units, out string? text)) return text;
            text = new string(units);
            _strings.Dictionary.Add(text, text);
            return text;
        }
    }
}
