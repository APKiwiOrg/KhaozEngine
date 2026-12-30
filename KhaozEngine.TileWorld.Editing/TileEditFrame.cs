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
    Dictionary<ITileCommand, List<TileEditRecord>>? _byCommand;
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
    internal IReadOnlyList<TileEditRecord> Made => _taken is null ? _made : [.. _made.Where(record => !_taken.Contains(record))];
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
        if (_byCommand is not null) Index(_byCommand, record);
        _made.Add(record);
        for (int i = 0; i < applies.Count; i++) _applies.Add(applies[i]);
    }

    /// <summary>The record that a finished engine command left for itself, or null for a game command.</summary>
    internal TileEditRecord? Own(ITileCommand command)
    {
        for (int i = _made.Count - 1; i >= 0; i--)
            if (ReferenceEquals(_made[i].Command, command) && _taken?.Contains(_made[i]) != true) return _made[i];
        return null;
    }

    /// <summary>The newest standing apply of a command, with the applies of this frame before the earlier ones.</summary>
    internal TileEditRecord? Newest(ITileCommand command)
    {
        _byCommand ??= GroupByCommand();
        if (!_byCommand.TryGetValue(command, out List<TileEditRecord>? records)) return null;
        while (records.Count != 0 && _taken?.Contains(records[^1]) == true) records.RemoveAt(records.Count - 1);
        return records.Count == 0 ? null : records[^1];
    }

    Dictionary<ITileCommand, List<TileEditRecord>> GroupByCommand()
    {
        var byCommand = new Dictionary<ITileCommand, List<TileEditRecord>>(ReferenceEqualityComparer.Instance);
        foreach (TileEditRecord record in _toRevert) Index(byCommand, record);
        foreach (TileEditRecord record in _made) Index(byCommand, record);
        return byCommand;
    }

    static void Index(Dictionary<ITileCommand, List<TileEditRecord>> byCommand, TileEditRecord record)
    {
        if (byCommand.TryGetValue(record.Command, out List<TileEditRecord>? records)) records.Add(record);
        else byCommand.Add(record.Command, [record]);
    }

    internal void Take(TileEditRecord record) => (_taken ??= new(ReferenceEqualityComparer.Instance)).Add(record);

    internal void CheckAbsorbed(TileWorldDocument document, int from)
    {
        for (int i = from; i < _toRevert.Count; i++)
            if (_taken?.Contains(_toRevert[i]) != true) _toRevert[i].CheckStillApplied(document);
    }
}
