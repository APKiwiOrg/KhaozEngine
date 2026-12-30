using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;

namespace KhaozEngine.TileWorld;

/// <summary>One dense layer in native memory, written by one thread and placed in at most one plane at a time.</summary>
[CollectionBuilder(typeof(TileLayer), nameof(TileLayer.Create))]
public sealed unsafe class TileLayer<T> : IReadOnlyList<T> where T : unmanaged, IEquatable<T>
{
    private volatile TileNativeBlock _block;

    internal TilePlaneData? Plane { get; set; }

    /// <summary>Makes a layer of zeros.</summary>
    public TileLayer(int length) : this(Make(length, null)) { }

    /// <summary>Makes a layer from a copy of the values.</summary>
    public TileLayer(ReadOnlySpan<T> values) : this(Make(values)) { }

    private TileLayer(TileNativeBlock block) => _block = block;

    internal static TileLayer<T> FromShared(TileNativeBlock block)
    {
        if (block.Kind != BlockKind() || block.TextUnits != 0)
            throw new InvalidDataException("Invalid shared tile layer.");
        return new(block.MarkShared());
    }

    /// <summary>How many values the layer holds. It never changes.</summary>
    public int Length => _block.Slots;

    int IReadOnlyCollection<T>.Count => Length;

    /// <summary>One value, with an <see cref="IndexOutOfRangeException"/> for an invalid index. Writes leave <see cref="TileRegion.Dirty"/> alone.</summary>
    public T this[int index]
    {
        get
        {
            TileNativeBlock block = _block;
            if ((uint)index >= (uint)block.Slots) ThrowIndex();
            T value = ((T*)block.Data)[index];
            GC.KeepAlive(block);
            return value;
        }
        set
        {
            TileNativeBlock block = _block;
            if ((uint)index >= (uint)block.Slots) ThrowIndex();
            // A step, a hand-over and a dirty check share the block, so a write to one of its own has nothing new to note.
            if (block.Shared || Plane?.Region is { IsNoted: false }) block = Own();
            ((T*)block.Data)[index] = value;
            GC.KeepAlive(block);
        }
    }

    /// <summary>Notes the write that comes next, and gives the layer a block that nobody shares.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private TileNativeBlock Own()
    {
        var region = Plane?.Region;
        region?.BeforeWrite();
        TileNativeBlock block = _block;
        if (!block.Shared) return block;
        _block = block = block.Copy();
        region?.Touch();
        return block;
    }

    /// <summary>Writes one value to each of these places.</summary>
    internal void Write(ReadOnlySpan<ushort> places, ReadOnlySpan<ushort> values, Func<ushort, T> convert)
    {
        if (places.IsEmpty) return;
        this[places[0]] = convert(values[0]);
        // After the first write the block is this layer's own and the region is noted.
        TileNativeBlock block = _block;
        var slots = new Span<T>(block.Data, block.Slots);
        for (int i = 1; i < places.Length; i++) slots[places[i]] = convert(values[i]);
        GC.KeepAlive(block);
    }

    /// <summary>A free layer over the same memory until either layer is written. Call on the writing thread.</summary>
    public TileLayer<T> Copy() => new(Lend());

    /// <summary>Copies the values into a new array.</summary>
    public T[] ToArray()
    {
        using var read = Read();
        return read.Values.ToArray();
    }

    /// <summary>Copies the values to the start of a destination long enough to hold them.</summary>
    public void CopyTo(Span<T> destination)
    {
        using var read = Read();
        read.Values.CopyTo(destination);
    }

    /// <summary>Reads each value as its turn comes, so a write between two steps is seen.</summary>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Holds the current block for a bulk read.</summary>
    internal TileLayerSpan<T> Read() => new(_block);

    /// <summary>Marks and hands out the current block so the next write copies it first.</summary>
    internal TileNativeBlock Lend() => _block.MarkShared();

    internal void PutBack(TileNativeBlock block) => _block = block;

    private static TileNativeBlock Make(ReadOnlySpan<T> values)
    {
        fixed (T* data = values) return Make(values.Length, data);
    }

    private static TileNativeBlock Make(int length, T* values)
    {
        TileBlockKind kind = BlockKind();
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        return new(kind, length, values);
    }

    private static TileBlockKind BlockKind()
    {
        if (typeof(T) != typeof(short) && typeof(T) != typeof(ushort) && typeof(T) != typeof(byte))
            throw new NotSupportedException($"A tile layer holds short, ushort or byte values, not {typeof(T)}.");
        return typeof(T) == typeof(byte) ? TileBlockKind.Bytes : TileBlockKind.Shorts;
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
