using System.Collections.Generic;

namespace KhaozEngine.Windowing;

/// <summary>Tells the windowed bounds a display snapshot asks for from the fullscreen bounds it was read with.</summary>
internal static class SnapshotBounds
{
    /// <summary>Whether size and position are requests, given the bounds fullscreen has for this window and on every display.</summary>
    public static (bool Size, bool Position) Asked(in DisplaySettings snapshot, WindowMode current,
        IReadOnlyList<(int X, int Y, int Width, int Height)> covered, IReadOnlyList<(int X, int Y, int Width, int Height)> displays)
    {
        bool size = snapshot.Width > 0 && snapshot.Height > 0, position = snapshot.HasPosition;
        if (current == WindowMode.Windowed && snapshot.WindowMode == WindowMode.Windowed) return (size, position);

        // Saved on a display that this window is not on, only both together say that it was fullscreen there.
        foreach (var display in displays)
            if ((snapshot.X, snapshot.Y, snapshot.Width, snapshot.Height) == display) return (false, false);
        foreach (var bounds in covered)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            size &= (snapshot.Width, snapshot.Height) != (bounds.Width, bounds.Height);
            position &= (snapshot.X, snapshot.Y) != (bounds.X, bounds.Y);
        }
        return (size, position);
    }
}
