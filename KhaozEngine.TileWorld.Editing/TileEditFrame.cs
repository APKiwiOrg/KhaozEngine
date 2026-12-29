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
        for (int i = _toRevert.Count - 1; i >= 0; i--)
            if (ReferenceEquals(_toRevert[i].Command, command) && _taken?.Contains(_toRevert[i]) != true)
                return _toRevert[i];
        return null;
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
