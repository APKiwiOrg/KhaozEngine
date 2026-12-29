using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>An open tile world with its edit history, saved position and derived collision map.</summary>
public sealed class TileEditingDocument
{
    object _savedPosition;
    readonly List<TileDirtyRect> _pending = [];

    /// <summary>Opens a world for editing and bakes collision for its current plane count.</summary>
    public TileEditingDocument(TileWorldDocument doc, TileWorldCatalogs catalogs)
    {
        Document = doc ?? throw new ArgumentNullException(nameof(doc));
        Catalogs = catalogs ?? throw new ArgumentNullException(nameof(catalogs));
        if (doc.Step is not null) doc.ThrowIfStepRuns();
        Collision = TileCollisionBaker.Bake(doc, catalogs);
        Collision.BindEditingWorld(doc);
        PendingRebuilds = _pending.AsReadOnly();
        History = new(this);
        _savedPosition = History.Position;
        doc.TrackSavedContent();
    }

    /// <summary>The world being edited.</summary>
    public TileWorldDocument Document { get; }

    /// <summary>The materials and archetypes used by the document.</summary>
    public TileWorldCatalogs Catalogs { get; }

    /// <summary>The world's undo and redo steps.</summary>
    public TileEditHistory History { get; }

    /// <summary>The collision map derived from the edited world.</summary>
    public TileCollisionMap Collision { get; }

    /// <summary>Whether the history or the versioned save has unacknowledged content.</summary>
    public bool IsDirty => !ReferenceEquals(History.Position, _savedPosition) ||
        Document.SaveState.UnsettledHome is not null || Document.SavedContent?.Matches(Document) != true;

    /// <summary>A read-only view of the regions of tiles still to rebuild, in edit order.</summary>
    public IReadOnlyList<TileDirtyRect> PendingRebuilds { get; }

    /// <summary>Fires after an apply has committed, including an apply grouped into the current gesture.</summary>
    public event Action<ITileCommand>? CommandApplied;

    /// <summary>Fires after an undo has committed.</summary>
    public event Action<ITileCommand>? CommandUndone;

    /// <summary>Fires after a redo has committed.</summary>
    public event Action<ITileCommand>? CommandRedone;

    /// <summary>Applies a command and updates collision and renderer work before notifying listeners.</summary>
    public void Execute(ITileCommand command)
    {
        History.Execute(Document, command);
        CommandApplied?.Invoke(command);
    }

    /// <summary>Undoes the most recent step, or returns false when there is none.</summary>
    public bool Undo()
    {
        if (History.UndoCommand(Document) is not { } command) return false;
        CommandUndone?.Invoke(command);
        return true;
    }

    /// <summary>Redoes the most recently undone step, or returns false when there is none.</summary>
    public bool Redo()
    {
        if (History.RedoCommand(Document) is not { } command) return false;
        CommandRedone?.Invoke(command);
        return true;
    }

    /// <summary>Ends the current input gesture.</summary>
    public void SealGesture() => History.SealGesture();

    /// <summary>Seals the gesture and records the saved history position.</summary>
    public void MarkSaved()
    {
        if (Document.Step is not null) Document.ThrowIfStepRuns();
        if (Document.SaveState.Home is null) Document.SavedContent = new(Document);
        History.SealGesture();
        _savedPosition = History.Position;
    }

    /// <summary>Clears pending renderer work after it has been consumed.</summary>
    public void AcknowledgeRebuilds()
    {
        if (Document.Step is not null) Document.ThrowIfStepRuns();
        _pending.Clear();
    }

    internal TileEditFollower Follow() => new(this, _pending);
}
