using System;
using System.Buffers;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Spaces;

internal ref struct MapMembershipPreparationRecords
{
    const int Missing = -1;
    const int Visiting = -2;

    struct Row
    {
        internal MapTopologyRecord? Record;
        internal int Next, Owner, Group, GroupSize;
    }

    readonly MapScopedSurfaces _view;
    readonly Row[] _rows;
    readonly int _count;

    internal MapMembershipPreparationRecords(MapScopedSurfaces view)
    {
        _view = view;
        _count = view.Witness.Records.Count;
        _rows = _count == 0 ? [] : ArrayPool<Row>.Shared.Rent(_count);
        Array.Clear(_rows, 0, _count);
    }

    public void Dispose()
    {
        if (_count != 0) ArrayPool<Row>.Shared.Return(_rows, clearArray: true);
    }

    internal MapTopologyRecord? this[int index] => _rows[index].Record;

    internal void Read()
    {
        for (int i = 0; i < _view.Witness.Present.Count; i++)
        {
            var key = _view.Witness.Present[i].Key;
            if (!_view.TryAcquiredPatch(key, out var patch, out _) || patch is null) continue;
            for (int j = 0; j < patch.Records.Count; j++)
            {
                var record = patch.Records[j];
                int row = Find(key, record.Id);
                if (row >= 0) _rows[row].Record ??= record;
            }
        }
    }

    internal bool HasPortal()
    {
        for (int i = 0; i < _count; i++)
            if (_rows[i].Record is MapCavePortal) return true;
        return false;
    }

    internal string? ScaleParts(ref long parts)
    {
        for (int i = 0; i < _count; i++)
        {
            if (_rows[i].Record is not MapPrismDomain prism) continue;
            var reference = prism.Space;
            int group = Owner(Find(reference.Anchor, reference.Id));
            _rows[i].Group = group;
            if (group >= 0) _rows[group].GroupSize++;
        }
        for (int i = 0; i < _count; i++)
        {
            if (_rows[i].Record is not MapPrismDomain prism) continue;
            if (prism.PayloadVersion != 1 || !float.IsFinite(prism.LowerY) || !float.IsFinite(prism.UpperY) ||
                prism.LowerY >= prism.UpperY) return "Invalid prepared prism payload.";
            int group = _rows[i].Group;
            if (group < 0) return "Invalid prepared prism owner.";
            int ways = _rows[group].GroupSize;
            // Aliased prisms multiply the possible parent paths once for each distinct owner.
            if (ways > 1) parts = Math.Min(parts * ways, MapMembershipWorkLimit.Parts);
            _rows[group].GroupSize = 1;
        }
        return null;
    }

    int Owner(int row)
    {
        int current = row;
        while (current >= 0 && _rows[current].Owner == 0)
        {
            ref var entry = ref _rows[current];
            if (entry.Record is not MapSpaceDoc space)
            { entry.Owner = Missing; break; }
            if (space.AliasOf is not { } next)
            { entry.Owner = current + 1; break; }
            entry.Owner = Visiting;
            entry.Next = Find(next.Anchor, next.Id);
            current = entry.Next;
        }
        int owner = current >= 0 && _rows[current].Owner > 0 ? _rows[current].Owner : Missing;
        while (row >= 0 && _rows[row].Owner == Visiting)
        {
            _rows[row].Owner = owner;
            row = _rows[row].Next;
        }
        return owner > 0 ? owner - 1 : Missing;
    }

    int Find(MapPatchKey key, string id)
    {
        int first = 0, end = _count;
        while (first < end)
        {
            int mid = first + (end - first) / 2;
            var candidate = _view.Witness.Records[mid];
            MapMembershipPreparation.CountParentProbe();
            int order = candidate.Anchor.CompareTo(key);
            if (order == 0) order = StringComparer.Ordinal.Compare(candidate.Id, id);
            if (order == 0) return mid;
            if (order < 0) first = mid + 1; else end = mid;
        }
        return Missing;
    }
}
