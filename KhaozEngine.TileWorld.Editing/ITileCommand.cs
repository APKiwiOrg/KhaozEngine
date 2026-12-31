using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>A rect of world tiles on one plane that an edit touched, the unit both collision rebaking and
/// renderer invalidation work in.</summary>
/// <param name="Rect">The world tile rect, far edges exclusive.</param>
/// <param name="Plane">The plane the rect applies to.</param>
public readonly record struct TileDirtyRect(TileRect Rect, int Plane)
{
    /// <summary>The foliage layer whose change this area reports, or null for ground and objects. Collision ignores foliage.</summary>
    public string? FoliageLayerId { get; init; }
}

/// <summary>One reversible edit to a <see cref="TileWorldDocument"/>.</summary>
public interface ITileCommand
{
    /// <summary>A short human-readable label for the undo/redo menu (developer-facing tooling text).</summary>
    string Label { get; }

    /// <summary>Applies the edit to the document.</summary>
    void Apply(TileWorldDocument doc);

    /// <summary>Reverses the edit, restoring the document to its pre-<see cref="Apply"/> state.</summary>
    void Revert(TileWorldDocument doc);

    /// <summary>Absorbs a newer game command into the same undo step without writing the world.</summary>
    bool TryMerge(ITileCommand next);

    /// <summary>The tile areas and planes changed by this edit, including removed footprints and height seams.</summary>
    IEnumerable<TileDirtyRect> DirtyRects { get; }
}

interface ITileEngineCommand : ITileCommand { }

/// <summary>A command whose declared areas belong to one foliage layer.</summary>
interface ITileFoliageCommand : ITileEngineCommand
{
    string LayerId { get; }
}

/// <summary>Shared base for the concrete tile commands: carries the label, the accumulated dirty rects, and a
/// no-merge default, so a command only writes the mutation itself.</summary>
public abstract class TileCommandBase : ITileCommand
{
    /// <summary>Creates a command with the label its undo step shows.</summary>
    protected TileCommandBase(string label) => Label = label ?? throw new ArgumentNullException(nameof(label));

    /// <inheritdoc/>
    public string Label { get; }

    /// <summary>The rects this command touched, built by the subclass (in its constructor when the reach is
    /// known up front, otherwise while applying) and handed out through <see cref="DirtyRects"/>.</summary>
    protected List<TileDirtyRect> Dirty { get; } = new();

    /// <inheritdoc/>
    public IEnumerable<TileDirtyRect> DirtyRects => Dirty;

    /// <inheritdoc/>
    public abstract void Apply(TileWorldDocument doc);

    /// <inheritdoc/>
    public abstract void Revert(TileWorldDocument doc);

    /// <inheritdoc/>
    public virtual bool TryMerge(ITileCommand next) => false;

    /// <summary>Adds another command's declared areas to this command's list.</summary>
    protected void AbsorbDirty(ITileCommand other)
    {
        ArgumentNullException.ThrowIfNull(other);
        Dirty.AddRange(other.DirtyRects);
    }
}
