using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Tracks active child records and the separate allocation sequence of a command run.</summary>
sealed class TileEditFrame
{
    readonly IReadOnlyList<TileEditRecord> _toRevert;
    readonly TileEditReplay _replay;
    readonly List<TileEditRecord> _made = [];
    readonly List<TileEditApply> _applies = [];
    Dictionary<ITileCommand, List<TileEditRecord>>? _left;
    HashSet<TileEditRecord>? _taken;

    internal TileEditFrame(IReadOnlyList<TileEditRecord>? toRevert = null, IReadOnlyList<TileGivenIds>? before = null)
        : this(toRevert ?? [], new TileEditReplay(before is null
            ? [] : [.. before.Select(given => new TileEditApply(given.Command, given.Ids, null))]))
    {
    }

    TileEditFrame(IReadOnlyList<TileEditRecord> toRevert, TileEditReplay replay)
    {
        _toRevert = toRevert;
        _replay = replay;
    }

    internal IReadOnlyList<TileGivenIds> Given => _applies.Count == 0 ? [] :
        [.. _applies.Where(apply => apply.Ids is not null).Select(apply => new TileGivenIds(apply.Command, apply.Ids!))];
    internal IReadOnlyList<TileEditApply> Applies => _applies;
    internal IReadOnlyList<TileEditRecord> Made => _made;
    internal TileEditFrame Child() => new([], _replay);
    internal static TileEditFrame Replay(TileEditRecord record, bool replayChanges) =>
        new([], new TileEditReplay(record.Applies, replayChanges));
    internal bool ReplayChanges => _replay.ReplayChanges;
    internal bool IsBatch { get; private init; }
    internal static TileEditFrame ForBatch(IReadOnlyList<TileEditApply>? children) =>
        new([], new TileEditReplay(children ?? [], replayChanges: false)) { IsBatch = true };
    internal int ReplayPosition => _replay.Position;
    internal void Rewind(int position) => _replay.Rewind(position);

    internal long[]? NextIds(ITileCommand command) => _replay.Next(command)?.Ids;
    internal TileEditApply? NextApply(ITileCommand command) => _replay.Next(command);

    internal void Give(ITileCommand command, long id) => _applies.Add(new(command, [id], null));

    internal void Add(TileEditRecord record)
    {
        _made.EnsureCapacity(checked(_made.Count + 1));
        IReadOnlyList<TileEditApply> applies = record.Applies;
        _applies.EnsureCapacity(checked(_applies.Count + applies.Count));
        _made.Add(record);
        for (int i = 0; i < applies.Count; i++) _applies.Add(applies[i]);
    }

    internal TileEditRecord? Newest(ITileCommand command)
    {
        for (int i = _made.Count - 1; i >= 0; i--)
            if (ReferenceEquals(_made[i].Command, command)) return _made[i];
        if (_toRevert.Count == 0) return null;
        _left ??= GroupByCommand();
        if (!_left.TryGetValue(command, out List<TileEditRecord>? left)) return null;
        while (left.Count != 0 && _taken?.Contains(left[^1]) == true) left.RemoveAt(left.Count - 1);
        return left.Count == 0 ? null : left[^1];
    }

    Dictionary<ITileCommand, List<TileEditRecord>> GroupByCommand()
    {
        var byCommand = new Dictionary<ITileCommand, List<TileEditRecord>>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < _toRevert.Count; i++)
        {
            TileEditRecord record = _toRevert[i];
            if (byCommand.TryGetValue(record.Command, out List<TileEditRecord>? records)) records.Add(record);
            else byCommand.Add(record.Command, [record]);
        }
        return byCommand;
    }

    internal void Take(TileEditRecord record)
    {
        for (int i = _made.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(_made[i], record)) continue;
            _made.RemoveAt(i);
            return;
        }
        (_taken ??= new(ReferenceEqualityComparer.Instance)).Add(record);
    }

    internal void CheckAbsorbed(TileWorldDocument document, int from)
    {
        for (int i = from; i < _toRevert.Count; i++)
            if (_taken?.Contains(_toRevert[i]) != true) _toRevert[i].CheckStillApplied(document);
    }
}
