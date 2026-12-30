using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace KhaozEngine.TileWorld.Physics;

/// <summary>One array for each distinct list of one water capture, never written after it is shared.</summary>
internal sealed class TileWaterSharedLists
{
    // Each capture owns its table and drops it when built, so builds share no state and nothing outlives its shapes.
    internal Table<TileWaterConvexShape.Basis> ShapeSets { get; } = new();
    internal Table<int> ProjectionMaps { get; } = new();
    internal Table<TileWaterWitness.Basis> WitnessSets { get; } = new();

    /// <summary>Finds an equal array by content, so a repeated list is never allocated.</summary>
    internal sealed class Table<T> where T : unmanaged
    {
        readonly HashSet<T[]> _arrays = new(new Content<T>());

        internal T[] Share(ReadOnlySpan<T> list)
        {
            if (_arrays.GetAlternateLookup<ReadOnlySpan<T>>().TryGetValue(list, out T[]? shared)) return shared;
            shared = list.ToArray();
            _arrays.Add(shared);
            return shared;
        }
    }

    // Entries are compared by their bytes, which is exact for element types made of integers without padding.
    sealed class Content<T> : IEqualityComparer<T[]>, IAlternateEqualityComparer<ReadOnlySpan<T>, T[]>
        where T : unmanaged
    {
        public bool Equals(T[]? x, T[]? y) => ReferenceEquals(x, y) || x is not null && y is not null && Equals(x.AsSpan(), y);
        public bool Equals(ReadOnlySpan<T> alternate, T[] other) =>
            MemoryMarshal.AsBytes(alternate).SequenceEqual(MemoryMarshal.AsBytes(other.AsSpan()));
        public int GetHashCode(T[] array) => GetHashCode(array.AsSpan());
        public int GetHashCode(ReadOnlySpan<T> alternate)
        {
            var hash = new HashCode();
            hash.AddBytes(MemoryMarshal.AsBytes(alternate));
            return hash.ToHashCode();
        }
        public T[] Create(ReadOnlySpan<T> alternate) => alternate.ToArray();
    }
}
