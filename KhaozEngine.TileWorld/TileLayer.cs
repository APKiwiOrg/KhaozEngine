using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace KhaozEngine.TileWorld;

/// <summary>One dense layer of a plane, kept in native memory. Only short, ushort and byte count as elements, and one thread writes a layer.</summary>
[CollectionBuilder(typeof(TileLayer), nameof(TileLayer.Create))]
public sealed unsafe class TileLayer<T> : IReadOnlyList<T> where T : unmanaged, IEquatable<T>
{
    private TileLayerBuffer _buffer;
    // The address inside _buffer. A single read then needs no second object.
    private T* _data;

    /// <summary>Makes a layer of zeros.</summary>
    public TileLayer(int length) : this(Make(length, null)) { }

    /// <summary>Makes a layer from a copy of the values.</summary>
    public TileLayer(ReadOnlySpan<T> values) : this(Make(values)) { }

    private TileLayer(TileLayerBuffer buffer)
    {
        Length = buffer.Length;
        _buffer = buffer;
        _data = (T*)buffer.Data;
    }

    /// <summary>How many values the layer holds. It never changes.</summary>
    public int Length { get; }

    int IReadOnlyCollection<T>.Count => Length;

    /// <summary>One value. Writing it does not mark the region of the layer as changed.</summary>
    /// <exception cref="IndexOutOfRangeException">The index lies outside the layer.</exception>
    public T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Length) ThrowIndex();
            T value = _data[index];
            GC.KeepAlive(this);
            return value;
        }
        set
        {
            if ((uint)index >= (uint)Length) ThrowIndex();
            if (_buffer.Shared) Detach();
            _data[index] = value;
            GC.KeepAlive(this);
        }
    }

    /// <summary>Copies the values into a new array.</summary>
    public T[] ToArray()
    {
        using var read = Read();
        return read.Values.ToArray();
    }

    /// <summary>Copies the values to the start of the destination.</summary>
    /// <exception cref="ArgumentException">The destination is shorter than the layer.</exception>
    public void CopyTo(Span<T> destination)
    {
        using var read = Read();
        read.Values.CopyTo(destination);
    }

    /// <summary>Reads each value as its turn comes, so a write between two steps is seen.</summary>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Holds the current buffer for a bulk read.</summary>
    internal TileLayerSpan<T> Read() => new(_buffer);

    /// <summary>Hands the current buffer out. The next write to this layer goes into a buffer of its own.</summary>
    internal TileLayerBuffer Lend() => _buffer.MarkShared();

    /// <summary>A second layer over the current buffer, for a reader on another thread. Call it on the thread that writes this layer.</summary>
    internal TileLayer<T> Share() => new(Lend());

    private void Detach()
    {
        _buffer = _buffer.Copy();
        _data = (T*)_buffer.Data;
    }

    private static TileLayerBuffer Make(ReadOnlySpan<T> values)
    {
        fixed (T* data = values) return Make(values.Length, data);
    }

    private static TileLayerBuffer Make(int length, T* values)
    {
        if (typeof(T) != typeof(short) && typeof(T) != typeof(ushort) && typeof(T) != typeof(byte))
            throw new NotSupportedException($"A tile layer holds short, ushort or byte values, not {typeof(T)}.");
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        return new(sizeof(T), length, values);
    }

    private static void ThrowIndex() => throw new IndexOutOfRangeException();

    /// <summary>Walks the values of a layer. A <c>foreach</c> over the layer itself allocates nothing.</summary>
    public struct Enumerator : IEnumerator<T>
    {
        private readonly TileLayer<T> _layer;
        private int _next;

        internal Enumerator(TileLayer<T> layer) => _layer = layer;

        /// <summary>The value as it was when the last step read it.</summary>
        public T Current { get; private set; }

        readonly object IEnumerator.Current => Current;

        /// <summary>Reads the next value, or returns false behind the last one.</summary>
        public bool MoveNext()
        {
            if (_next >= _layer.Length) return false;
            Current = _layer[_next++];
            return true;
        }

        void IEnumerator.Reset() => _next = 0;

        /// <summary>Does nothing.</summary>
        public readonly void Dispose() { }
    }
}

/// <summary>Builds a layer from a collection expression.</summary>
public static class TileLayer
{
    /// <summary>Makes a layer from a copy of the values.</summary>
    public static TileLayer<T> Create<T>(ReadOnlySpan<T> values) where T : unmanaged, IEquatable<T> => new(values);
}
