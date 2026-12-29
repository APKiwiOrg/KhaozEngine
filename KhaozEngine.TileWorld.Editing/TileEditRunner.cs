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
        Run(document, (step, frame) =>
        {
            if (Command is SnapshotRectCommand)
            {
                TileWorldChange? saved = frame.NextSnapshot(Command);
                if (saved is not null)
                    saved.Redo(document);
                else
                {
                    step.Context = new TileEditFrame();
                    edit(document);
                    saved = step.Record();
                }
                return new(Command, saved, []) { Applies = [new(Command, null, saved)] };
            }

            edit(document);
            return new(Command, step.Record(), []) { Given = frame.Given, Applies = frame.Applies };
        });
    }

    internal void ApplyParts(TileWorldDocument document, IReadOnlyList<ITileCommand> parts)
    {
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

    void Run(TileWorldDocument document, Func<TileWorldStep, TileEditFrame, TileEditRecord> capture)
    {
        ArgumentNullException.ThrowIfNull(document);
        var outer = FrameOf(document);
        DirectHistory? direct = outer is null ? _standalone.GetValue(document, static _ => new()) : null;
        int replayAt = outer?.ReplayPosition ?? 0;
        using var step = TileWorldStep.Begin(document);
        bool replay = direct is { Undone.Count: > 0 };
        TileEditFrame frame = outer?.Child() ??
            (replay ? TileEditFrame.Replay(direct!.Undone[^1], snapshots: false) : new());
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
