using System.Collections.Generic;

namespace KhaozEngine.Render3D.Internal;

/// <summary>Notes which keyed rows of one draw queue were submitted while motion was off.</summary>
internal sealed class NativeMotionRowTracker
{
    HashSet<int>? _lateInactive;

    internal int FirstActive { get; private set; } = -1;
    internal bool HasActive => FirstActive >= 0;

    internal NativeInactiveMotionRows Inactive => new(HasActive ? FirstActive : int.MaxValue, _lateInactive);

    internal void Note(int row, bool active)
    {
        if (!active)
        {
            if (HasActive) (_lateInactive ??= new()).Add(row);
        }
        else if (!HasActive) FirstActive = row;
    }

    internal void Clear()
    {
        _lateInactive?.Clear();
        FirstActive = -1;
    }
}
