using System.Collections.Generic;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>The previous ids, captured change, or private part applies of one command invocation.</summary>
readonly record struct TileEditApply(ITileCommand Command, long[]? Ids, TileWorldChange? Change,
    IReadOnlyList<TileEditApply>? Children = null)
{
    internal void ReportIds()
    {
        if (Command is PlaceObjectCommand place && Ids is { Length: > 0 } ids)
            place.ReportObjectId(ids[0]);
        if (Children is not null)
            foreach (TileEditApply child in Children) child.ReportIds();
    }
}

/// <summary>Consumes previous applies per command instance, with checkpoints for nested steps.</summary>
sealed class TileEditReplay(IReadOnlyList<TileEditApply> prior, bool replayChanges = true)
{
    readonly List<CommandApplies> _used = [];
    Dictionary<ITileCommand, CommandApplies>? _byCommand;

    internal int Position => _used.Count;
    internal bool ReplayChanges { get; } = replayChanges;

    internal TileEditApply? Next(ITileCommand command)
    {
        if (prior.Count == 0) return null;
        _byCommand ??= GroupByCommand();
        if (!_byCommand.TryGetValue(command, out CommandApplies? entry) || entry.At == entry.Applies.Count)
            return null;
        _used.Add(entry);
        return entry.Applies[entry.At++];
    }

    Dictionary<ITileCommand, CommandApplies> GroupByCommand()
    {
        var byCommand = new Dictionary<ITileCommand, CommandApplies>(ReferenceEqualityComparer.Instance);
        foreach (TileEditApply apply in prior)
        {
            if (!byCommand.TryGetValue(apply.Command, out CommandApplies? entry))
            {
                entry = new();
                byCommand.Add(apply.Command, entry);
            }
            entry.Applies.Add(apply);
        }
        return byCommand;
    }

    internal void Rewind(int position)
    {
        for (int i = _used.Count - 1; i >= position; i--) _used[i].At--;
        _used.RemoveRange(position, _used.Count - position);
    }

    sealed class CommandApplies
    {
        internal readonly List<TileEditApply> Applies = [];
        internal int At;
    }
}
