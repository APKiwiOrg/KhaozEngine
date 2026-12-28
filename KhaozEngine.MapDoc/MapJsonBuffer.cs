using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace KhaozEngine.MapDoc;

/// <summary>Holds an indented JSON body up to a limit, and beyond it only the length.</summary>
internal sealed class MapJsonBuffer : IBufferWriter<byte>
{
    // Pieces below the size of the large object heap, so a map of any size is built without one large array.
    const int PieceBytes = 64 * 1024;

    readonly long _limit;
    readonly List<ArraySegment<byte>> _full = new();
    byte[] _piece = new byte[PieceBytes];
    int _used;
    MapJsonContainers _containers;

    MapJsonBuffer(long limit) => _limit = limit;

    internal long Length { get; private set; }

    /// <summary>The objects and lists of the body, beyond the limit too.</summary>
    internal long Containers => _containers.Count;

    internal static MapJsonBuffer Of(Action<Utf8JsonWriter> body, long limit)
    {
        var buffer = new MapJsonBuffer(limit);
        using var writer = new Utf8JsonWriter(buffer, MapJsonTextOptions.IndentedWriter);
        body(writer);
        writer.Flush();
        return buffer;
    }

    internal static long Measure(Action<Utf8JsonWriter> body) => Of(body, limit: 0).Length;

    internal void CopyTo(Stream stream)
    {
        if (Length > _limit) throw new InvalidOperationException("A body beyond its limit was not kept.");
        foreach (ArraySegment<byte> piece in _full) stream.Write(piece);
        stream.Write(_piece, 0, _used);
    }

    public void Advance(int count)
    {
        _containers.Add<byte>(_piece.AsSpan(_used, count));
        Length += count;
        _used += count;
        if (Length <= _limit) return;
        _full.Clear();
        _used = 0;
    }

    public Memory<byte> GetMemory(int sizeHint = 0) => Room(sizeHint).AsMemory(_used);

    public Span<byte> GetSpan(int sizeHint = 0) => Room(sizeHint).AsSpan(_used);

    byte[] Room(int sizeHint)
    {
        int wanted = Math.Max(sizeHint, 1);
        if (_piece.Length - _used >= wanted) return _piece;
        if (_used > 0) _full.Add(new(_piece, 0, _used));
        _piece = new byte[Math.Max(PieceBytes, wanted)];
        _used = 0;
        return _piece;
    }
}
