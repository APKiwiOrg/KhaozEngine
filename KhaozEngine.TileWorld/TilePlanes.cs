using System;
using System.Collections;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>The fixed number of non-null planes of a region, lowest first.</summary>
public sealed class TilePlanes : IReadOnlyList<TilePlaneData>
{
    private readonly TileRegion _region;
    private readonly TilePlaneData[] _planes;

    internal TilePlanes(TileRegion region, TilePlaneData[] planes) => (_region, _planes) = (region, planes);

    /// <summary>How many planes the region has.</summary>
    public int Length => _planes.Length;

    int IReadOnlyCollection<TilePlaneData>.Count => Length;

    /// <summary>One plane. Replacing it takes a free plane and releases the previous one.</summary>
    public TilePlaneData this[int index]
    {
        get => _planes[index];
        set
        {
            TilePlaneData old = _planes[index];
            if (ReferenceEquals(old, value)) return;
            ArgumentNullException.ThrowIfNull(value);
            if (value.Region is { } owner)
                throw new TileWorldException(TileWorldRefusal.PlaneAlreadyPlaced, "The plane already belongs to a region. Use Copy() for a second placement.")
                { Region = owner.Coord, Plane = owner.Planes.IndexOf(value) };
            _region.BeforeWrite();
            _region.World?.NoteLeaving(old);
            old.Region = null;
            value.Region = _region;
            _planes[index] = value;
            _region.Touch();
        }
    }

    /// <summary>The index of the first plane that matches, or -1.</summary>
    public int FindIndex(Predicate<TilePlaneData> match) => Array.FindIndex(_planes, match);

    internal int IndexOf(TilePlaneData plane) => Array.IndexOf(_planes, plane);

    /// <summary>Walks the planes without allocating an enumerator on the heap.</summary>
    public Enumerator GetEnumerator() => new(_planes);

    IEnumerator<TilePlaneData> IEnumerable<TilePlaneData>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Walks the planes as each step reaches them.</summary>
    public struct Enumerator : IEnumerator<TilePlaneData>
    {
        private readonly TilePlaneData[] _planes;
        private int _next;
        private TilePlaneData? _current;

        internal Enumerator(TilePlaneData[] planes) => _planes = planes;

        /// <summary>The plane read on the last successful step.</summary>
        public readonly TilePlaneData Current => _current ?? throw new InvalidOperationException();

        readonly object IEnumerator.Current => Current;

        /// <summary>Reads the next plane, or returns false behind the last one.</summary>
        public bool MoveNext()
        {
            _current = _next < _planes.Length ? _planes[_next++] : null;
            return _current is not null;
        }

        void IEnumerator.Reset()
        {
            _next = 0;
            _current = null;
        }

        /// <summary>Does nothing.</summary>
        public readonly void Dispose() { }
    }
}
