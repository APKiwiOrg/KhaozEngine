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
        // Windows reports a minimized window without a size and far off every display.
        if (!size && displays.Count > 0 && !IsOnDisplay(snapshot.X, snapshot.Y, displays)) position = false;
        if (current == WindowMode.Windowed && snapshot.WindowMode == WindowMode.Windowed) return (size, position);

        // A size alone can be a windowed one that the player chose, so only the origin beside it makes it fullscreen's.
        var asked = (snapshot.X, snapshot.Y, snapshot.Width, snapshot.Height);
        foreach (var display in displays)
            if (asked == display) return (false, false);
        foreach (var bounds in covered)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            if (asked == bounds) return (false, false);
            position &= (snapshot.X, snapshot.Y) != (bounds.X, bounds.Y);
        }
        return (size, position);
    }

    /// <summary>The index of the monitor that holds a snapshot's place, or -1 when no connected one does.</summary>
    public static int MonitorFor(in DisplaySettings snapshot, int windowedWidth, int windowedHeight, IReadOnlyList<MonitorInfo> monitors)
    {
        if (!snapshot.HasPosition) return -1;
        var (width, height) = snapshot.Width > 0 && snapshot.Height > 0
            ? (snapshot.Width, snapshot.Height) : (windowedWidth, windowedHeight);
        return WindowPlacement.IsShown(snapshot.X, snapshot.Y, width, height, monitors)
            ? WindowPlacement.MonitorIndexFor(snapshot.X, snapshot.Y, width, height, monitors) : -1;
    }

    static bool IsOnDisplay(int x, int y, IReadOnlyList<(int X, int Y, int Width, int Height)> displays)
    {
        foreach (var display in displays)
            if (x >= display.X && x < display.X + display.Width && y >= display.Y && y < display.Y + display.Height) return true;
        return false;
    }
}
