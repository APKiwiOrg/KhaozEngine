using System.Collections.Generic;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>The ids or snapshot change to reuse for an apply of one command instance.</summary>
readonly record struct TileEditApply(ITileCommand Command, long[]? Ids, TileWorldChange? Snapshot);

/// <summary>Consumes previous applies per command instance, with checkpoints for nested steps.</summary>
sealed class TileEditReplay(IReadOnlyList<TileEditApply> prior, bool snapshots = true)
{
    readonly List<int> _used = [];

    internal int Position => _used.Count;

    internal TileEditApply? Next(ITileCommand command)
    {
        for (int i = 0; i < prior.Count; i++)
        {
            TileEditApply apply = prior[i];
            if (!ReferenceEquals(apply.Command, command) || (!snapshots && apply.Snapshot is not null) ||
                _used.Contains(i)) continue;
            _used.Add(i);
            return apply;
        }
        return null;
    }

    internal void Rewind(int position) => _used.RemoveRange(position, _used.Count - position);
}
