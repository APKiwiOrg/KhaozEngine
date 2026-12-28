using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>The open tile world plus editing state: the command history, the saved-point dirty flag, the
/// derived collision map kept in step with every edit, and the rects a renderer still has to rebuild.
/// <see cref="Execute"/>, <see cref="Undo"/> and <see cref="Redo"/> are the only mutation paths the tool and
/// the editor use, so collision upkeep and the change events stay correct for every edit by construction.
/// </summary>
public sealed class TileEditingDocument
{
    /// <summary>Sentinel saved-point marker meaning "the saved state is no longer reachable" (its history
    /// branch was discarded by a later edit). Undo depth is always non-negative, so this never matches.</summary>
    const int Unreachable = -1;

    int _savedMarker;
    readonly bool _compareSavedContent;
    // An undo or redo that threw can leave a part of its step anywhere in the document. No depth names one state after that.
    bool _depthsLost;
    readonly List<TileDirtyRect> _pending = new();

    /// <summary>Opens a document for editing against the catalogs its content is authored with, baking the
    /// collision map once up front. <see cref="Collision"/> takes its plane count from
    /// <see cref="TileWorldDocument.PlaneCount"/> here and keeps it: a later change to the document's plane
    /// count is not tracked, and needs a fresh editing document.</summary>
    public TileEditingDocument(TileWorldDocument doc, TileWorldCatalogs catalogs)
        : this(doc, catalogs, TilePendingSave.Backend is not null ||
            doc?.SaveState.Home is not null || doc?.TracksSavedContent == true) { }

    internal TileEditingDocument(TileWorldDocument doc, TileWorldCatalogs catalogs, bool compareSavedContent)
    {
        Document = doc ?? throw new ArgumentNullException(nameof(doc));
        Catalogs = catalogs ?? throw new ArgumentNullException(nameof(catalogs));
        Collision = TileCollisionBaker.Bake(doc, catalogs);
        _compareSavedContent = compareSavedContent;
        if (compareSavedContent) doc.TrackSavedContent();
    }

    /// <summary>The world being edited.</summary>
    public TileWorldDocument Document { get; }

    /// <summary>The materials and archetypes the world's content resolves against.</summary>
    public TileWorldCatalogs Catalogs { get; }

    /// <summary>The undo/redo command stack backing this document.</summary>
    public TileEditHistory History { get; } = new();

    /// <summary>The derived collision map, baked at construction and rebaked over each command's dirty rects as
    /// it applies, reverts or reapplies. Never authored and never saved.</summary>
    public TileCollisionMap Collision { get; }

    /// <summary>True when the current history position is unsaved or the versioned writer has unacknowledged content.</summary>
    public bool IsDirty => History.UndoDepth != _savedMarker ||
        (_compareSavedContent &&
            (Document.SaveState.UnsettledHome is not null || Document.SavedContent?.Matches(Document) != true));

    /// <summary>The tile rects, per plane, that changed since the last <see cref="AcknowledgeRebuilds"/>, in the
    /// order the edits touched them. A renderer rebuilds the chunks they cover (its own seam margin is its
    /// business). Repeats are kept rather than merged, because a rebuild is idempotent and folding rects from
    /// unrelated edits into one bounding rect would cover the whole world after two edits at opposite corners.
    /// </summary>
    public IReadOnlyList<TileDirtyRect> PendingRebuilds => _pending;

    /// <summary>Fired after a command applies through <see cref="Execute"/>, carrying that command. Fires on
    /// EVERY execute, including one that coalesced into the current undo step (a merged command still applied
    /// its mutation), and only once the collision map is up to date.</summary>
    public event Action<ITileCommand>? CommandApplied;

    /// <summary>Fired after <see cref="Undo"/> reverts a command, carrying the reverted command, once the
    /// collision map is up to date.</summary>
    public event Action<ITileCommand>? CommandUndone;

    /// <summary>Fired after <see cref="Redo"/> reapplies a command, carrying that command, once the collision
    /// map is up to date.</summary>
    public event Action<ITileCommand>? CommandRedone;

    /// <summary>Applies a command through the history stack, rebakes collision over its dirty rects, then
    /// raises <see cref="CommandApplied"/>. This is the one mutation entry point. A command reporting a rect on
    /// a plane the collision map does not have is rejected here, before it applies.</summary>
    public void Execute(ITileCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        RequireKnownPlanes(command);
        int depthBefore = History.UndoDepth;
        History.Execute(Document, command);
        // If this edit discarded a redo branch that held the saved point, the saved state is gone for good.
        if (_savedMarker != Unreachable && _savedMarker > depthBefore)
            _savedMarker = Unreachable;
        RefreshCollision(command);
        CommandApplied?.Invoke(command);
    }

    /// <summary>Undoes the top command, rebaking collision over the same rects (what an apply touches, a revert
    /// touches). Returns false when there is nothing to undo.</summary>
    public bool Undo()
    {
        ITileCommand? command = History.PeekUndo();
        if (command is not null) RequireKnownPlanes(command);
        try
        {
            if (!History.Undo(Document)) return false;
        }
        catch when (command is not null)
        {
            StoppedHalfWay(command);
            throw;
        }
        if (command is not null)
        {
            // Every way back to a depth that was left goes through an undo, so this one place is enough.
            if (_depthsLost) _savedMarker = Unreachable;
            RefreshCollision(command);
            CommandUndone?.Invoke(command);
        }
        return true;
    }

    /// <summary>Redoes the last undone command, rebaking collision over its rects. Returns false when there is
    /// nothing to redo.</summary>
    public bool Redo()
    {
        ITileCommand? command = History.PeekRedo();
        if (command is not null) RequireKnownPlanes(command);
        try
        {
            if (!History.Redo(Document)) return false;
        }
        catch when (command is not null)
        {
            StoppedHalfWay(command);
            throw;
        }
        if (command is not null)
        {
            RefreshCollision(command);
            CommandRedone?.Invoke(command);
        }
        return true;
    }

    /// <summary>Marks the end of the current input gesture (drag release, focus loss): the next
    /// <see cref="Execute"/> starts a new undo step instead of coalescing into the current one. Idempotent.</summary>
    public void SealGesture() => History.SealGesture();

    /// <summary>Seals the gesture and marks the current history position, capturing tracked content only for a document without a save home.</summary>
    public void MarkSaved()
    {
        if (_compareSavedContent && Document.SaveState.Home is null)
            Document.SavedContent = new(Document);
        History.SealGesture();
        _savedMarker = History.UndoDepth;
    }

    /// <summary>Clears the accumulated <see cref="PendingRebuilds"/> once the renderer has consumed them.</summary>
    public void AcknowledgeRebuilds() => _pending.Clear();

    void StoppedHalfWay(ITileCommand command)
    {
        _depthsLost = true;
        _savedMarker = Unreachable;
        try
        {
            RefreshCollision(command);
        }
        catch (Exception)
        {
            // The caller gets the failure of the step, which explains this one too.
        }
    }

    // Rebakes one rect per plane the command reports and records the same rects for the renderer. Called AFTER
    // the history call, so the document already holds the post-edit state the rebake re-derives from. The plane
    // check runs again first, in its own pass: the mutation entry points check before anything applies, which
    // is the guarantee that matters, but a command that builds its rects WHILE applying has nothing to check
    // until here, and a bad plane halfway through this loop would leave the map partly rebaked.
    void RefreshCollision(ITileCommand command)
    {
        RequireKnownPlanes(command);
        foreach (TileDirtyRect d in command.DirtyRects)
        {
            if (d.Rect.IsEmpty) continue;
            TileCollisionBaker.Rebake(Collision, Document, Catalogs, d.Rect, d.Plane);
            _pending.Add(d);
        }
    }

    // Every rect's plane, checked in one pass before any of them is rebaked, so a bad plane is a clean throw
    // rather than a half-applied edit. TileCollisionMap would throw on the write anyway, from deep inside the
    // baker and only once earlier rects had already landed.
    void RequireKnownPlanes(ITileCommand command)
    {
        foreach (TileDirtyRect d in command.DirtyRects)
            if ((uint)d.Plane >= (uint)Collision.PlaneCount)
                throw new ArgumentOutOfRangeException(
                    "plane", d.Plane,
                    $"command '{command.Label}' reports a dirty rect on plane {d.Plane}, the collision map has planes 0 to {Collision.PlaneCount - 1}.");
    }
}
