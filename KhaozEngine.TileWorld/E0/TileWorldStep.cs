using System;

namespace KhaozEngine.TileWorld;

/// <summary>Work on a world that is kept as a whole or taken back as a whole. Ends on the thread that writes the world.</summary>
internal sealed class TileWorldStep : IDisposable
{
    /// <summary>Marks the world. The memory that putting it back needs is taken here, and nothing has changed when this throws.</summary>
    internal static TileWorldStep Begin(TileWorldDocument document) => throw null!;

    /// <summary>What the editing package keeps for the commands inside this step. It ends with the step.</summary>
    internal object? Context { get; set; }

    /// <summary>Whether nothing was written since the mark: the clock stands still, and so does the count of writes to
    /// <see cref="TileRegion.Dirty"/>, which move no clock.</summary>
    internal bool IsUntouched => throw null!;

    /// <summary>What the work has changed since the start, for taking it back later.</summary>
    /// <exception cref="TileWorldException"><see cref="TileWorldRefusal.RegionNotLoaded"/> when the work deleted a region that was not loaded.</exception>
    internal TileWorldChange Record() => throw null!;

    /// <summary>Keeps the work. It cannot fail, so everything that can comes before it.</summary>
    internal void Keep() => throw null!;

    /// <summary>Puts the world back unless the work was kept, and moves the clock. It runs no foreign code and cannot fail.</summary>
    public void Dispose() => throw null!;
}

public sealed partial class TileWorldDocument
{
    /// <summary>The innermost work that runs on this world, or null.</summary>
    internal TileWorldStep? Step { get; private set; }

    /// <summary>Marks a region that joins while a step runs, before it joins. If the step fails, it leaves again as it came.</summary>
    internal void NoteJoining(TileRegion region, TileArrival arrival) => throw null!;

    /// <summary>Makes the instance that takes the place of a thing which leaves while a step runs, before it leaves. It is needed only if the
    /// step fails and the thing stands in another world by then.</summary>
    internal void NoteLeaving(object thing) => throw null!;

    /// <summary>Refuses a save, a publication and every call of the history while a step runs.</summary>
    /// <exception cref="TileWorldException"><see cref="TileWorldRefusalAdded.StepRunning"/>.</exception>
    internal void ThrowIfStepRuns() => throw null!;
}
