using System.Collections.Generic;
using Silk.NET.Maths;

namespace KhaozEngine.Windowing;

/// <summary>The size and position windowed mode has and returns to. They are the window's own, until something else is asked of it.</summary>
internal sealed class WindowedBounds
{
    // A frame pushes the place of its window, and can take its room from the size.
    readonly Bound _size = new(shrinks: true), _position = new(shrinks: false);
    (Vector2D<int> Size, Vector2D<int> Position)? _left;
    bool _returning;

    public Vector2D<int> Size => _size.Value;
    public Vector2D<int> Position => _position.Value;

    /// <summary>What the host still has to ask of the window, or null.</summary>
    public Vector2D<int>? OwedSize => _size.Owed ? _size.ToAsk : null;
    public Vector2D<int>? OwedPosition => _position.Owed ? _position.ToAsk : null;
    public bool Owes => _size.Owed || _position.Owed;
    public bool OwesReturn => _position.Owed && _position.Returns;

    /// <summary>Whether the window still has to show the bounds it was last asked for, or the ones it returns to.</summary>
    public bool Moves => _returning || _size.Waits || _position.Waits;

    /// <summary>Takes a request, which the host owes the window until it calls <see cref="Told"/>.</summary>
    public void Ask(Vector2D<int>? size, Vector2D<int>? position)
    {
        if (size is { } newSize) _size.Ask(newSize);
        if (position is { } newPosition) _position.Ask(newPosition);
    }

    /// <summary>Owes the window both bounds, because it leaves fullscreen for them, or only what was asked for when the system puts it back.</summary>
    public void Return(bool putBack = false)
    {
        _size.Return(putBack);
        _position.Return(putBack);
    }

    /// <summary>Takes the place a window returns to onto a monitor that is there now, unless one shows it.</summary>
    public void KeepVisible(IReadOnlyList<MonitorInfo> monitors)
    {
        var (place, size) = (_position.ToAsk, Size);
        if (WindowPlacement.IsShown(place.X, place.Y, size.X, size.Y, monitors)) return;
        var (x, y) = WindowPlacement.ClampVisible(place.X, place.Y, size.X, size.Y, monitors);
        if (place != new Vector2D<int>(x, y)) _position.Redirect(new(x, y));
    }

    /// <summary>Owes the window again what it has not shown yet, or only what was asked for when the system puts it back.</summary>
    public void OweUnanswered(bool putBack = false)
    {
        _size.OweUnanswered(_returning, putBack);
        _position.OweUnanswered(_returning, putBack);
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
        // A window that has a size nobody asked for is in someone else's hands, wherever it is. So is one that moves by itself.
        bool open = _position.Owed || _position.Returns || _position.Waits;
        bool resized = _size.Follow(size, answered: false);
        bool moved = _position.Follow(position, answered: resized);
        if (moved && !open && !_size.Returns) _size.Follow(size, answered: true);
    }

    sealed class Bound(bool shrinks)
    {
        // X11 counts pixels, so a frame of 40 points at 400 percent is 160.
        const int MostPassing = 4, LargestFrame = 160;

        // What the window can still show on its way to the value, oldest first.
        readonly List<Vector2D<int>> _passing = [];
        Vector2D<int>? _askedFor;
        // How far the frame moved a window on its way back.
        Vector2D<int>? _push;

        public Vector2D<int> Value { get; private set; }
        public bool Owed { get; private set; }
        public bool Requested { get; private set; }
        public bool Returns { get; private set; }
        public bool Waits => _passing.Count > 0;
        public Vector2D<int> ToAsk => _askedFor ?? Value;

        public void Ask(Vector2D<int> value)
        {
            Redirect(value);
            Returns = false;
        }

        public void Redirect(Vector2D<int> value)
        {
            if (value != Value) Passes(Value);
            (Value, _askedFor, _push, Owed, Requested) = (value, null, null, true, true);
        }

        public void Return(bool putBack)
        {
            Owed |= !putBack;
            (_push, Returns) = (null, Owed);
        }

        public void OweUnanswered(bool returning, bool putBack)
        {
            Owed |= putBack ? Requested : returning || Waits;
            // Put back by the system, the window can be anywhere, also a frame away from here.
            if (putBack && !Owed) Returns = false;
        }

        public void Told(Vector2D<int> shown)
        {
            Owed = false;
            if (shown != Value) Passes(shown);
        }

        public void Arrives(Vector2D<int> shown)
        {
            // A window that has not left the value yet for an older request will show it once more.
            if (Owed || shown != Value || _passing.Contains(shown) || !(Returns || Waits || Requested)) return;
            // The frame alone can bring the window here, before it is moved.
            _push = Returns ? PushOnTheWay(shown) : null;
            Settle();
        }

        void Passes(Vector2D<int> shown)
        {
            if (_passing.Contains(shown)) return;
            // A window manager that never answers would let this grow.
            if (_passing.Count == MostPassing) _passing.RemoveAt(0);
            _passing.Add(shown);
        }

        /// <summary>Takes over what the window shows unless it can still answer, and returns whether nobody asked for it.</summary>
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
            if (!answered && Returns && _push is null && PushOnTheWay(shown) is { } push)
            {
                // The frame is back around the place the window left, and no request has moved it yet.
                _push = push;
                Passes(shown);
                Owed = true;
                return false;
            }

            // SDL places an X11 window by the frame it knows, which is none right after the border came back. Asked again
            // it knows. A window that still lands beside its place is asked for the same place at the next return.
            bool pushed = shown - ToAsk == _push || (Returns && Push(ToAsk, shown) is not null);
            _askedFor = pushed ? ToAsk : null;
            Value = shown;
            _push = null;
            Settle();
            Owed = pushed;
            return !pushed;
        }

        Vector2D<int>? PushOnTheWay(Vector2D<int> shown)
        {
            foreach (var from in _passing)
                if (Push(from, shown) is { } push) return push;
            return null;
        }

        Vector2D<int>? Push(Vector2D<int> from, Vector2D<int> to)
        {
            var push = to - from;
            return IsFrame(push) || (shrinks && IsFrame(-push)) ? push : null;
        }

        static bool IsFrame(Vector2D<int> room) =>
            room != default && room is { X: >= 0 and <= LargestFrame, Y: >= 0 and <= LargestFrame };

        void Settle()
        {
            _passing.Clear();
            (Returns, Requested) = (false, false);
        }
    }
}
