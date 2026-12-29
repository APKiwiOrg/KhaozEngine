using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>One apply of an engine or game command, or the ordered parts of a group.</summary>
sealed record TileEditRecord(ITileCommand Command, TileWorldChange? Change, IReadOnlyList<TileEditRecord> Parts)
{
    internal IReadOnlyList<TileGivenIds> Given { get; init; } = [];
    internal IReadOnlyList<TileEditApply> Applies { get; init; } = [];
    internal int? AbsorbedFrom { get; init; }
    internal bool IsGroup { get; init; }
    internal bool IsGame => Change is null && !IsGroup;

    internal IEnumerable<TileChangedArea> Areas(TileWorldDocument document) =>
        Change is { } change ? change.Areas(document) : Parts.SelectMany(part => part.Areas(document));

    internal static TileEditRecord Capture(TileWorldDocument document, ITileCommand command, TileEditFrame frame)
    {
        TileWorldStep step = document.Step!;
        object? prior = step.Context;
        step.Context = frame;
        try
        {
            command.Apply(document);
            return frame.Newest(command) ?? new(command, null, frame.Made)
            {
                Given = frame.Given,
                Applies = frame.Applies,
            };
        }
        finally
        {
            step.Context = prior;
        }
    }

    internal void Undo(TileWorldDocument document)
    {
        if (Change is { } change)
        {
            change.Undo(document);
            return;
        }
        if (IsGroup)
        {
            for (int i = Parts.Count - 1; i >= 0; i--) Parts[i].Undo(document);
            return;
        }

        TileWorldStep step = document.Step!;
        object? prior = step.Context;
        var frame = new TileEditFrame(toRevert: Parts);
        step.Context = frame;
        try
        {
            Command.Revert(document);
            if (AbsorbedFrom is int from) frame.CheckAbsorbed(document, from);
        }
        finally
        {
            step.Context = prior;
        }
    }

    internal TileEditRecord Redo(TileWorldDocument document)
    {
        if (Change is { } change)
        {
            change.Redo(document);
            foreach (TileEditApply apply in Applies) apply.ReportIds();
            return this;
        }
        if (!IsGroup)
        {
            TileEditRecord run = Capture(document, Command, TileEditFrame.Replay(this, replayChanges: AbsorbedFrom is null));
            return run with { AbsorbedFrom = AbsorbedFrom };
        }

        var redone = new TileEditRecord[Parts.Count];
        for (int i = 0; i < Parts.Count; i++) redone[i] = Parts[i].Redo(document);
        return this with { Parts = redone, Given = [.. redone.SelectMany(part => part.Given)], Applies = [.. redone.SelectMany(part => part.Applies)] };
    }

    internal void CheckStillApplied(TileWorldDocument document)
    {
        if (Change is { HasChanges: true } change && change.MatchesAfter(document))
            throw new InvalidOperationException($"The merged command did not undo '{Command.Label}'.");
        foreach (TileEditRecord part in Parts) part.CheckStillApplied(document);
    }
}

/// <summary>The ids given by one apply.</summary>
readonly record struct TileGivenIds(ITileCommand Command, long[] Ids);
