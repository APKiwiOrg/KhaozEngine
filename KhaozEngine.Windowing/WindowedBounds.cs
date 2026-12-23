using System.Collections.Generic;
using Silk.NET.Maths;

namespace KhaozEngine.Windowing;

/// <summary>The size and position windowed mode has and returns to. They are the window's own, until something else is asked of it.</summary>
internal sealed class WindowedBounds
{
    readonly Bound _size = new(), _position = new();
    (Vector2D<int> Size, Vector2D<int> Position)? _left;
    bool _returning;

    public Vector2D<int> Size => _size.Value;
    public Vector2D<int> Position => _position.Value;

    /// <summary>What the host still has to ask of the window, or null.</summary>
    public Vector2D<int>? OwedSize => _size.Owed ? _size.ToAsk : null;
    public Vector2D<int>? OwedPosition => _position.Owed ? _position.ToAsk : null;
    public bool Owes => _size.Owed || _position.Owed;

    /// <summary>Whether the window still has to show the bounds it was last asked for, or the ones it returns to.</summary>
    public bool Moves => _returning || _size.Waits || _position.Waits;

    /// <summary>Takes a request, which the host owes the window until it calls <see cref="Told"/>.</summary>
    public void Ask(Vector2D<int>? size, Vector2D<int>? position)
    {
        if (size is { } newSize) _size.Ask(newSize);
        if (position is { } newPosition) _position.Ask(newPosition);
    }

    /// <summary>Owes the window both bounds, because it leaves fullscreen for them.</summary>
    public void Return()
    {
        _size.Return();
        _position.Return();
    }

    /// <summary>Owes the window again what it has not shown yet, or only what was asked for when the system puts it back.</summary>
    public void OweUnanswered(bool putBack = false)
    {
        _size.Owed |= putBack ? _size.Requested : _returning || _size.Waits;
        _position.Owed |= putBack ? _position.Requested : _returning || _position.Waits;
    }

    /// <summary>Notes that the window was asked for a bound, and what it showed before that.</summary>
    public void Told(Vector2D<int>? shownSize, Vector2D<int>? shownPosition)
    {
        if (shownSize is { } size) _size.Told(size);
        if (shownPosition is { } position) _position.Told(position);
    }

    /// <summary>Reads a window that is minimized, maximized or in a fullscreen mode, so its bounds are not the windowed ones.</summary>
    public void Elsewhere(Vector2D<int> size, Vector2D<int> position)
    {
        _left = (size, position);
        _returning = false;
        // A maximized GLFW window takes what it is asked for.
        _size.Arrives(size);
        _position.Arrives(position);
    }

    /// <summary>Reads a window in its normal state.</summary>
    public void Follow(Vector2D<int> size, Vector2D<int> position)
    {
        if (_left is { } left)
        {
            // X11 reports the new state before the new bounds.
            _returning = (size, position) == left && left != (Size, Position);
            if (_returning) return;
            _left = null;
        }
        // A window that has a size nobody asked for is in someone else's hands, wherever it is.
        bool resized = _size.Follow(size, answered: false);
        _position.Follow(position, answered: resized);
    }

    sealed class Bound
    {
        const int MostPassing = 4, LargestFrame = 96;

        // What the window can still show on its way to the value, oldest first.
        readonly List<Vector2D<int>> _passing = [];
        Vector2D<int>? _askedFor;
        bool _returns;

        public Vector2D<int> Value { get; private set; }
        public bool Owed { get; set; }
        public bool Requested { get; private set; }
        public bool Waits => _passing.Count > 0;
        public Vector2D<int> ToAsk => _askedFor ?? Value;

        public void Ask(Vector2D<int> value)
        {
            if (value != Value) Passes(Value);
            (Value, _askedFor, _returns, Owed, Requested) = (value, null, false, true, true);
        }

        public void Return() => (_returns, Owed) = (true, true);

        public void Told(Vector2D<int> shown)
        {
            Owed = false;
            if (shown != Value) Passes(shown);
        }

        public void Arrives(Vector2D<int> shown)
        {
            // A window that has not left the value yet for an older request will show it once more.
            if (!Owed && shown == Value && !_passing.Contains(shown)) Settle();
        }

        void Passes(Vector2D<int> shown)
        {
            if (_passing.Contains(shown)) return;
            // A window manager that never answers would let this grow.
            if (_passing.Count == MostPassing) _passing.RemoveAt(0);
            _passing.Add(shown);
        }

        /// <summary>Takes over what the window shows unless it can still answer, and returns whether it did.</summary>
        public bool Follow(Vector2D<int> shown, bool answered)
        {
            if (Owed) return false;
            if (shown == Value)
            {
                Arrives(shown);
                return false;
            }
            _passing.Remove(Value);
            if (!answered && _passing.Contains(shown)) return false;

            // SDL places an X11 window by the frame it knows, which is none right after the border came back. Asked for
            // the place where that put the window, the next return would move it by the frame again.
            var shift = shown - ToAsk;
            bool framed = shift is { X: >= 0 and <= LargestFrame, Y: >= 0 and <= LargestFrame };
            _askedFor = _returns && framed ? ToAsk : null;
            Value = shown;
            Settle();
            return true;
        }

        void Settle()
        {
            _passing.Clear();
            (_returns, Requested) = (false, false);
        }
    }
}
