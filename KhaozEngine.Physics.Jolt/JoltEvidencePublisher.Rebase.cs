using System;
using System.Diagnostics.CodeAnalysis;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

public sealed partial class JoltPhysicsWorld
{
    private sealed partial class JoltEvidencePublisher
    {
        private bool TryStageReusedRows(ReadOnlySpan<khaoz_leaf_evidence> rows, ReadOnlySpan<ExpectedLeaf> inventory,
            ReadOnlySpan<int> order, long generation, ref JoltRebaseProfile profile,
            [NotNullWhen(true)] out PhysicsEvidenceSnapshot? snapshot, out JoltRebaseWork work)
        {
            snapshot = null;
            work = default;
            int fullPlacements = 0;
            float maximumDrift = 0;
            var leaves = _staging.Stage(generation, rows.Length);
            for (int i = 0; i < rows.Length; i++)
            {
                if (!TryPlace(inventory[i], rows[order[i]], out leaves[i], ref fullPlacements, rebasing: true))
                    return false;
                maximumDrift = MathF.Max(maximumDrift, leaves[i].AuthoredDriftMetres);
            }
            profile.PlacedEvidence = profile.Timestamp();
            _staging.Index.Prepare(_liveSnapshot.Index);
            _stagedStaticDriftMetres = maximumDrift;
            work = new(fullPlacements, 0);
            snapshot = _staging;
            return true;
        }

        private sealed class RebaseInventory
        {
            private ExpectedLeaf[] _published = [], _pending = [];
            private int[] _rowOrder = [];
            private int _publishedCount = -1, _pendingCount = -1;
            private static readonly Comparison<ExpectedLeaf> Compare = static (a, b) =>
                a.Key.LogicalBodyId == b.Key.LogicalBodyId
                    ? a.Key.LeafId.CompareTo(b.Key.LeafId)
                    : a.Key.LogicalBodyId.CompareTo(b.Key.LogicalBodyId);

            internal Span<ExpectedLeaf> Stage(int count)
            {
                if (_pending.Length < count) Array.Resize(ref _pending, count);
                if (_published.Length < count) Array.Resize(ref _published, count);
                if (_rowOrder.Length < count) Array.Resize(ref _rowOrder, count);
                if (count < _pendingCount) _pending.AsSpan(count, _pendingCount - count).Clear();
                _pendingCount = count;
                return _pending.AsSpan(0, count);
            }

            internal bool TryReuse(ReadOnlySpan<khaoz_leaf_evidence> rows, long generation,
                out ReadOnlySpan<ExpectedLeaf> inventory, out ReadOnlySpan<int> order)
            {
                inventory = default;
                order = default;
                if (_publishedCount != rows.Length) return false;
                var published = _published.AsSpan(0, rows.Length);
                var mapping = _rowOrder.AsSpan(0, rows.Length);
                mapping.Fill(-1);
                for (int i = 0; i < rows.Length; i++)
                {
                    ref readonly var row = ref rows[i].bounds;
                    int ordinal = At(published, row, i);
                    if (ordinal < 0 || mapping[ordinal] >= 0) return false;
                    ref readonly var expected = ref published[ordinal];
                    if (row.generation != (ulong)generation || row.shape != expected.Token || row.mobility != expected.Mobility)
                        return false;
                    mapping[ordinal] = i;
                }
                var pending = Stage(rows.Length);
                published.CopyTo(pending);
                inventory = pending;
                order = mapping;
                return true;
            }

            private static int At(ReadOnlySpan<ExpectedLeaf> inventory, in khaoz_leaf_bounds row, int guess)
            {
                if (CompareKey(inventory[guess], row) == 0) return guess;
                int low = 0, high = inventory.Length - 1;
                while (low <= high)
                {
                    int midpoint = low + (high - low) / 2;
                    int order = CompareKey(inventory[midpoint], row);
                    if (order == 0) return midpoint;
                    if (order < 0) low = midpoint + 1;
                    else high = midpoint - 1;
                }
                return -1;
            }

            private static int CompareKey(in ExpectedLeaf expected, in khaoz_leaf_bounds row) =>
                (ulong)expected.Key.LogicalBodyId == row.logical_id
                    ? ((uint)expected.Key.LeafId).CompareTo(row.leaf_id)
                    : ((ulong)expected.Key.LogicalBodyId).CompareTo(row.logical_id);

            internal void SortPending() => _pending.AsSpan(0, _pendingCount).Sort(Compare);

            internal void Publish()
            {
                (_published, _pending) = (_pending, _published);
                (_publishedCount, _pendingCount) = (_pendingCount, _publishedCount);
            }

            internal void DiscardPending()
            {
                if (_pendingCount >= 0) _pending.AsSpan(0, _pendingCount).Clear();
                _pendingCount = -1;
            }

            internal void Invalidate()
            {
                DiscardPending();
                if (_publishedCount >= 0) _published.AsSpan(0, _publishedCount).Clear();
                _publishedCount = -1;
            }

            internal void Release()
            {
                _published = _pending = [];
                _rowOrder = [];
                _publishedCount = _pendingCount = -1;
            }
        }
    }
}
