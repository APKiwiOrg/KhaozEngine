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

    public void Dispose() => GC.KeepAlive(_buffer);
}
