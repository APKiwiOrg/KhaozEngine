using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.MapDoc.Surfaces;

/// <summary>Compact boundary vertices with ranges along either lattice axis.</summary>
internal sealed class MapBoundaryVertexIndex : IReadOnlyDictionary<MapLatticeAddress, MapExactPoint>
{
    readonly KeyValuePair<MapLatticeAddress, MapExactPoint>[] _rows;
    readonly bool _negativeZ;
    int[]? _byX;

    internal MapBoundaryVertexIndex(Dictionary<MapLatticeAddress, MapExactPoint> vertices, MapRowDirection rows)
    {
        _rows = vertices.ToArray();
        Array.Sort(_rows, static (a, b) => a.Key.CompareTo(b.Key));
        _negativeZ = rows == MapRowDirection.NegativeZ;
    }

    public int Count => _rows.Length;
    public IEnumerable<MapLatticeAddress> Keys => _rows.Select(row => row.Key);
    public IEnumerable<MapExactPoint> Values => _rows.Select(row => row.Value);
    public MapExactPoint this[MapLatticeAddress key] =>
        TryGetValue(key, out MapExactPoint point) ? point : throw new KeyNotFoundException();

    public bool ContainsKey(MapLatticeAddress key) => TryGetValue(key, out _);

    public bool TryGetValue(MapLatticeAddress key, out MapExactPoint point)
    {
        if (key.Denominator is >= 1 and <= MapLatticeAddress.MaxDenominator)
        {
            int index = LowerBound(row => _rows[row].Key.CompareTo(key));
            if (index < _rows.Length && _rows[index].Key == key)
            {
                point = _rows[index].Value;
                return true;
            }
        }
        point = default;
        return false;
    }

    internal IEnumerable<KeyValuePair<MapLatticeAddress, MapExactPoint>> Along(MapExactXz first, MapExactXz last)
    {
        int[]? columns = first.X == last.X ? _byX ??= IndexColumns() : null;
        if (Compare(first, last, columns is not null) > 0) (first, last) = (last, first);
        int start = LowerBound(i => Compare(Position(Row(i).Value), first, columns is not null));
        for (int i = start; i < _rows.Length; i++)
        {
            var row = Row(i);
            if (Compare(Position(row.Value), last, columns is not null) > 0) yield break;
            yield return row;
        }

        KeyValuePair<MapLatticeAddress, MapExactPoint> Row(int index) => _rows[columns is null ? index : columns[index]];
    }

    public IEnumerator<KeyValuePair<MapLatticeAddress, MapExactPoint>> GetEnumerator() =>
        ((IEnumerable<KeyValuePair<MapLatticeAddress, MapExactPoint>>)_rows).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    int[] IndexColumns()
    {
        int[] columns = Enumerable.Range(0, _rows.Length).ToArray();
        Array.Sort(columns, (a, b) => Compare(Position(_rows[a].Value), Position(_rows[b].Value), byX: true));
        return columns;
    }

    int LowerBound(Func<int, int> compare)
    {
        int low = 0, high = _rows.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (compare(middle) < 0) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    int Compare(MapExactXz a, MapExactXz b, bool byX)
    {
        int z = _negativeZ ? b.Z.CompareTo(a.Z) : a.Z.CompareTo(b.Z);
        int x = a.X.CompareTo(b.X);
        return byX ? (x != 0 ? x : z) : (z != 0 ? z : x);
    }

    static MapExactXz Position(MapExactPoint point) => new(point.X, point.Z);
}
