using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Applies or takes back one invocation of an engine command.</summary>
sealed class TileEditRunner(ITileCommand command)
{
    readonly ConditionalWeakTable<TileWorldDocument, DirectHistory> _standalone = new();
    internal ITileCommand Command { get; } = command;

    internal void Apply(TileWorldDocument document, Action<TileWorldDocument> edit)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Step is { Context: TileEditFrame { IsBatch: true } batch } running)
        {
            if (Command is SnapshotRectCommand) EditSnapshot(document, running, edit, batch);
            else edit(document);
            return;
        }

        Run(document, (step, frame) =>
        {
            if (Command is SnapshotRectCommand)
            {
                TileWorldChange? saved = frame.ReplayChanges ? frame.NextApply(Command)?.Change : null;
                if (saved is not null)
                    saved.Redo(document);
                else
                {
                    EditSnapshot(document, step, edit, frame);
                    saved = step.Record();
                }
                return new(Command, saved, []) { Applies = [new(Command, null, saved)] };
            }

            edit(document);
            return new(Command, step.Record(), []) { Given = frame.Given, Applies = frame.Applies };
        });
    }

    static void EditSnapshot(TileWorldDocument document, TileWorldStep step, Action<TileWorldDocument> edit, TileEditFrame parent)
    {
        step.Context = new TileEditFrame();
        try { edit(document); }
        finally { step.Context = parent; }
    }

    internal void ApplyParts(TileWorldDocument document, IReadOnlyList<ITileCommand> parts)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Step?.Context is TileEditFrame { IsBatch: true })
        {
            ApplyInOrder(document, parts);
            return;
        }
        if (ContainsOnlyEngineCommands(parts))
        {
            Run(document, (step, frame) => Batch(document, step, frame, parts));
            return;
        }

        Run(document, (_, frame) =>
        {
            var records = new TileEditRecord[parts.Count];
            for (int i = 0; i < parts.Count; i++)
            {
                TileEditRecord part = TileEditRecord.Capture(document, parts[i], frame.Child());
                frame.Add(part);
                records[i] = part;
            }
            return new(Command, null, records) { Given = frame.Given, Applies = frame.Applies, IsGroup = true };
        });
    }

    TileEditRecord Batch(TileWorldDocument document, TileWorldStep step, TileEditFrame frame, IReadOnlyList<ITileCommand> parts)
    {
        TileEditApply? previous = frame.NextApply(Command);
        if (frame.ReplayChanges && previous is { Change: { } saved } applied)
        {
            saved.Redo(document);
            applied.ReportIds();
            return new(Command, saved, []) { Applies = [applied] };
        }

        var batch = TileEditFrame.ForBatch(previous?.Children);
        step.Context = batch;
        ApplyInOrder(document, parts);
        TileWorldChange change = step.Record();
        return new(Command, change, []) { Applies = [new(Command, null, change, batch.Applies)] };
    }

    static void ApplyInOrder(TileWorldDocument document, IReadOnlyList<ITileCommand> parts)
    {
        foreach (ITileCommand part in parts) part.Apply(document);
    }

    static bool ContainsOnlyEngineCommands(IReadOnlyList<ITileCommand> parts)
    {
        foreach (ITileCommand part in parts)
            if (part is not ITileEngineCommand &&
                (part is not CompositeCommand nested || !ContainsOnlyEngineCommands(nested.Commands))) return false;
        return true;
    }

    void Run(TileWorldDocument document, Func<TileWorldStep, TileEditFrame, TileEditRecord> capture)
    {
        ArgumentNullException.ThrowIfNull(document);
        var outer = FrameOf(document);
        DirectHistory? direct = outer is null ? _standalone.GetValue(document, static _ => new()) : null;
        int replayAt = outer?.ReplayPosition ?? 0;
        using var step = TileWorldStep.Begin(document);
        bool replay = direct is { Undone.Count: > 0 };
        TileEditFrame frame = outer?.Child() ??
            (replay ? TileEditFrame.Replay(direct!.Undone[^1], replayChanges: false) : new());
        step.Context = frame;
        try
        {
            TileEditRecord record = capture(step, frame);
            if (direct is not null)
            {
                direct.Applied.Add(record);
                if (replay) direct.Undone.RemoveAt(direct.Undone.Count - 1);
            }
            else
                outer!.Add(record);
            step.Keep();
        }
        catch
        {
            outer?.Rewind(replayAt);
            throw;
        }
    }

    internal void Revert(TileWorldDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var frame = FrameOf(document);
        DirectHistory? direct = null;
        if (frame is null) _standalone.TryGetValue(document, out direct);
        TileEditRecord? record = frame?.Newest(Command);
        if (direct?.Applied.Count > 0) record = direct.Applied[^1];
        if (record is null) throw new InvalidOperationException("The command has no apply to undo on this document.");

        using var step = TileWorldStep.Begin(document);
        record.Undo(document);
        if (direct is not null)
        {
            direct.Undone.Add(record);
            direct.Applied.RemoveAt(direct.Applied.Count - 1);
        }
        else
            frame!.Take(record);
        step.Keep();
    }

    static TileEditFrame? FrameOf(TileWorldDocument document)
    {
        if (document.Step is not { } step) return null;
        if (step.Context is TileEditFrame frame) return frame;
        step.Context = frame = new TileEditFrame();
        return frame;
    }

    sealed class DirectHistory
    {
        internal List<TileEditRecord> Applied { get; } = [];
        internal List<TileEditRecord> Undone { get; } = [];
    }
}
