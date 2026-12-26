using System;

namespace KhaozEngine.TileWorld;

/// <summary>A bulk read of one layer. Its buffer stays alive until this is disposed, also when the layer moves to another one meanwhile.</summary>
internal readonly unsafe ref struct TileLayerSpan<T> where T : unmanaged
{
    private readonly TileLayerBuffer _buffer;

    /// <summary>Valid until this read is disposed. Keep it on the stack and call nothing of a game while you hold it.</summary>
    internal ReadOnlySpan<T> Values { get; }

    internal TileLayerSpan(TileLayerBuffer buffer)
    {
        _buffer = buffer;
        Values = new(buffer.Data, buffer.Length);
    }

    /// <summary>Whether both reads look at one buffer. Equal values in two buffers do not count.</summary>
    internal bool SameBuffer(in TileLayerSpan<T> other) => _buffer == other._buffer;

    public void Dispose() => GC.KeepAlive(_buffer);
}
