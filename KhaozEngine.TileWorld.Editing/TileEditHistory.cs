using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Runs reversible tile edits and records a separate step for each apply or grouped gesture.</summary>
public sealed class TileEditHistory
{
    readonly List<TileEditEntry> _undo = [];
    readonly List<TileEditEntry> _redo = [];
    readonly TileEditingDocument? _owner;
    TileWorldDocument? _document;
    TileWorldDocument? _active;
    bool _mergeBarrier;

    /// <summary>Creates a history that can edit a world without derived editor state.</summary>
    public TileEditHistory() { }

    internal TileEditHistory(TileEditingDocument owner) => _owner = owner;

    internal object Position { get; private set; } = new();

    /// <summary>True when there is a step to undo.</summary>
    public bool CanUndo => _undo.Count != 0;

    /// <summary>True when there is a step to redo.</summary>
    public bool CanRedo => _redo.Count != 0;

    /// <summary>The label of the next undo step, or null when there is none.</summary>
    public string? UndoLabel => PeekUndo()?.Label;

    /// <summary>The label of the next redo step, or null when there is none.</summary>
    public string? RedoLabel => PeekRedo()?.Label;

    /// <summary>The number of committed undo steps.</summary>
    public int UndoDepth => _undo.Count;

    /// <summary>The number of steps available to redo.</summary>
    public int RedoDepth => _redo.Count;

    internal ITileCommand? PeekUndo() => CanUndo ? _undo[^1].Record.Command : null;
    internal ITileCommand? PeekRedo() => CanRedo ? _redo[^1].Record.Command : null;

    /// <summary>Ends the current gesture so the next edit starts its own undo step.</summary>
    public void SealGesture()
    {
        RefuseInsideStep(_active ?? _owner?.Document ?? _document);
        _mergeBarrier = true;
    }

    /// <summary>Forgets all undo and redo steps without changing the world or its saved position.</summary>
    public void Clear()
    {
        RefuseInsideStep(_active ?? _owner?.Document ?? _document);
        _undo.Clear();
        _redo.Clear();
        _mergeBarrier = true;
    }

    /// <summary>Applies and records a command, clearing redo on success.</summary>
    public void Execute(TileWorldDocument doc, ITileCommand command)
    {
        CheckDocument(doc);
        using var follower = _owner?.Follow();
        Execute(doc, command, follower);
    }

    internal void Execute(TileWorldDocument doc, ITileCommand command, ITileEditFollower? follower)
    {
        CheckDocument(doc);
        ArgumentNullException.ThrowIfNull(command);
        _active = doc;
        try
        {
            using var step = TileWorldStep.Begin(doc);
            var frame = new TileEditFrame();
            TileEditRecord record = TileEditRecord.Capture(doc, command, frame);
            TileDirtyRect[] named = command.DirtyRects.ToArray();
            long catalogWrites = TileCatalogWrites.Count;
            follower?.Prepare(named, record);

            _undo.EnsureCapacity(checked(_undo.Count + 1));
            TileEditEntry? top = !_mergeBarrier && CanUndo ? _undo[^1] : null;
            bool joinsMove = top?.Record.Command is MoveObjectCommand first &&
                command is MoveObjectCommand next && first.ObjectId == next.ObjectId;
            TileEditRecord? game = top is { Record.IsGame: true } ? MergeGame(top.Record, record) : null;
            if (game is not null && !TopMerges(doc, command)) game = null;
            if (catalogWrites != TileCatalogWrites.Count) follower?.Prepare(named, record);

            var entry = new TileEditEntry(record, follower?.PreparedAreas ?? named, Position, new());
            if (joinsMove) entry = JoinMove(top!, entry);
            else if (game is not null) entry = new(game, [.. top!.Areas, .. entry.Areas], top.Before, entry.After);

            step.Keep();
            if (joinsMove || game is not null) _undo[^1] = entry;
            else _undo.Add(entry);
            _redo.Clear();
            Position = entry.After;
            _document = doc;
            _mergeBarrier = false;
            follower?.Accept();
        }
        finally
        {
            _active = null;
        }
    }

    static TileEditEntry JoinMove(TileEditEntry top, TileEditEntry next)
    {
        TileEditRecord first = top.Record;
        long id = ((MoveObjectCommand)first.Command).ObjectId;
        TileWorldChange? folded = TileMoveFold.TryFold(first.Change, next.Record.Change, id);
        List<TileEditRecord>? parts = folded is not null ? null
            : first.IsGroup ? first.Parts as List<TileEditRecord> ?? [.. first.Parts] : [first];
        parts?.EnsureCapacity(checked(parts.Count + 1));
        var areas = top.Areas as List<TileDirtyRect> ?? new(top.Areas);
        areas.EnsureCapacity(checked(areas.Count + next.Areas.Count));
        IReadOnlyList<TileEditRecord> recorded = parts is null ? [] : parts;
        var record = new TileEditRecord(first.Command, folded, recorded)
        {
            IsGroup = parts is not null,
        };
        var joined = new TileEditEntry(record, areas, top.Before, next.After);
        parts?.Add(next.Record);
        areas.AddRange(next.Areas);
        return joined;
    }

    static TileEditRecord MergeGame(TileEditRecord old, TileEditRecord added)
    {
        IReadOnlyList<TileEditRecord> parts = added.IsGame ? added.Parts : [added];
        return old with
        {
            Parts = [.. old.Parts, .. parts],
            Given = [.. old.Given, .. added.Given],
            Applies = [.. old.Applies, .. added.Applies],
            AbsorbedFrom = old.AbsorbedFrom ?? old.Parts.Count,
        };
    }

    bool TopMerges(TileWorldDocument document, ITileCommand next)
    {
        using var mark = TileWorldStep.Begin(document);
        mark.Context = new TileEditFrame();
        bool joined = _undo[^1].Record.Command.TryMerge(next);
        if (!mark.IsUntouched) throw new InvalidOperationException("A command cannot write to its world during TryMerge.");
        mark.Keep();
        return joined;
    }

    /// <summary>Undoes the most recent step, or returns false when there is none.</summary>
    public bool Undo(TileWorldDocument doc) => UndoCommand(doc) is not null;

    /// <summary>Redoes the most recently undone step, or returns false when there is none.</summary>
    public bool Redo(TileWorldDocument doc) => RedoCommand(doc) is not null;

    internal ITileCommand? UndoCommand(TileWorldDocument doc)
    {
        CheckDocument(doc);
        using var follower = _owner?.Follow();
        return Undo(doc, follower);
    }

    internal ITileCommand? RedoCommand(TileWorldDocument doc)
    {
        CheckDocument(doc);
        using var follower = _owner?.Follow();
        return Redo(doc, follower);
    }

    internal ITileCommand? Undo(TileWorldDocument doc, ITileEditFollower? follower) => Replay(doc, follower, undo: true);

    internal ITileCommand? Redo(TileWorldDocument doc, ITileEditFollower? follower) => Replay(doc, follower, undo: false);

    ITileCommand? Replay(TileWorldDocument doc, ITileEditFollower? follower, bool undo)
    {
        CheckDocument(doc);
        var from = undo ? _undo : _redo;
        var to = undo ? _redo : _undo;
        if (from.Count == 0) return null;
        _mergeBarrier = true;

        _active = doc;
        try
        {
            using var step = TileWorldStep.Begin(doc);
            TileEditEntry entry = from[^1];
            TileEditRecord record = entry.Record;
            if (undo) record.Undo(doc);
            else record = record.Redo(doc);
            IReadOnlyList<TileDirtyRect> named = HasGamePart(record)
                ? [.. entry.Areas.Concat(record.Command.DirtyRects).Distinct()]
                : entry.Areas;
            follower?.Prepare(named, record, undo ? null : entry.Record);
            IReadOnlyList<TileDirtyRect> areas = follower?.PreparedAreas ?? named;
            to.EnsureCapacity(checked(to.Count + 1));

            step.Keep();
            if (!undo) entry.Record = record;
            if (!undo || follower is not null) entry.Areas = areas;
            from.RemoveAt(from.Count - 1);
            to.Add(entry);
            Position = undo ? entry.Before : entry.After;
            _document = doc;
            follower?.Accept();
            return record.Command;
        }
        finally
        {
            _active = null;
        }
    }

    static bool HasGamePart(TileEditRecord record) => record.IsGame || record.Parts.Any(HasGamePart);

    void CheckDocument(TileWorldDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        RefuseInsideStep(_active ?? doc);
        if (_owner is not null && !ReferenceEquals(doc, _owner.Document))
            throw new ArgumentException("The history belongs to another editing document.", nameof(doc));
    }

    static void RefuseInsideStep(TileWorldDocument? document)
    {
        document?.ThrowIfStepRuns();
    }
}
