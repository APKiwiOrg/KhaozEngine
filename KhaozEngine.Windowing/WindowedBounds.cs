using System.Collections.Generic;
using Silk.NET.Maths;

namespace KhaozEngine.Windowing;

/// <summary>The size and position windowed mode has and returns to. They are the window's own, once the window system has had its time to answer.</summary>
internal sealed class WindowedBounds
{
    readonly Bound _size = new(), _position = new();
    AnswerTime _answer;
    bool _elsewhere, _askedAgain;
    // Where the window was when it was asked for its place again.
    Vector2D<int>? _missedAt;
    // A window manager that never tells its frame puts the window beside every place it is asked for.
    Vector2D<int>? _wantedPlace;

    /// <summary>Whether the window system answers after the call, as X11 and Wayland do.</summary>
    public bool AnswersLate { get; set; }

    /// <summary>Whether the host asks again, once, for a bound that the window has missed.</summary>
    public bool AsksAgain { get; set; }

    public Vector2D<int> Size => _size.Value;
    public Vector2D<int> Position => _position.Value;

    /// <summary>What the host still has to ask of the window, or null.</summary>
    public Vector2D<int>? OwedSize => _size.Owed ? Size : null;
    public Vector2D<int>? OwedPosition => _position.Owed ? PlaceToAsk : null;
    public bool Owes => _size.Owed || _position.Owed;
    public bool OwesReturn => _position.Owed && _position.Returns;

    /// <summary>Whether the window system still has time to answer.</summary>
    public bool Answers => _answer.Runs;

    Vector2D<int> PlaceToAsk => _wantedPlace ?? Position;

    /// <summary>Whether the window is to have these bounds, as far as they are given.</summary>
    public bool Wants(Vector2D<int>? size, Vector2D<int>? position) =>
        (size ?? Size, position ?? PlaceToAsk) == (Size, PlaceToAsk);

    /// <summary>Takes a request, which the host owes the window until it calls <see cref="Told"/>.</summary>
    public void Ask(Vector2D<int>? size, Vector2D<int>? position)
    {
        (_askedAgain, _missedAt) = (false, null);
        if (size is { } newSize) _size.Ask(newSize);
        if (position is not { } newPosition) return;
        _position.Ask(newPosition);
        _wantedPlace = null;
    }

    /// <summary>Owes the window both bounds, because it leaves fullscreen for them, or only what was asked for when the system puts it back.</summary>
    public void Return(bool putBack = false)
    {
        OweUnanswered(putBack);
        _size.Return(putBack);
        _position.Return(putBack);
    }

    /// <summary>Owes the window its place again, because it is about to be moved off it for fullscreen.</summary>
    public void LeavePlace() => _position.Return(putBack: false);

    /// <summary>Takes the place a window returns to onto a monitor that is there now, unless one shows it.</summary>
    public void KeepVisible(IReadOnlyList<MonitorInfo> monitors)
    {
        var (place, size) = (PlaceToAsk, Size);
        if (WindowPlacement.IsShown(place.X, place.Y, size.X, size.Y, monitors)) return;
        var (x, y) = WindowPlacement.ClampVisible(place.X, place.Y, size.X, size.Y, monitors);
        if (place != new Vector2D<int>(x, y)) Ask(null, new(x, y));
    }

    /// <summary>Owes the window again what it still has time to answer, or only what was asked for when the system puts it back.</summary>
    public void OweUnanswered(bool putBack = false)
    {
        (_askedAgain, _missedAt) = (false, null);
        _size.OweUnanswered(putBack);
        _position.OweUnanswered(putBack);
    }

    /// <summary>Notes that the window was asked for what it was owed.</summary>
    public void Told(long now)
    {
        if (!Owes) return;
        _size.Tell();
        _position.Tell();
        Wait(now);
    }

    /// <summary>Notes that the window is minimized, maximized or in a fullscreen mode, so its bounds are not the windowed ones.</summary>
    public void Elsewhere()
    {
        _elsewhere = true;
        _answer.Stop();
    }

    /// <summary>Passes one turn of the game's loop.</summary>
    public void Turn(long now) => _answer.Turn(now);

    /// <summary>Reads a window in its normal state.</summary>
    public void Follow(Vector2D<int> size, Vector2D<int> position, long now)
    {
        if (_elsewhere)
        {
            _elsewhere = false;
            Wait(now);
        }
        if (Owes || Answers) return;
        // SDL places an X11 window by the frame it knows, which is none right after the border came back.
        if (AnswersLate && AsksAgain && !_askedAgain && (_size.Misses(size, Size) | _position.Misses(position, PlaceToAsk)))
        {
            (_askedAgain, _missedAt) = (true, _position.Owed ? position : null);
            return;
        }

        if (position == _missedAt) _wantedPlace = PlaceToAsk;
        else if (position != Position) _wantedPlace = null;
        _size.Take(size);
        _position.Take(position);
        (_askedAgain, _missedAt) = (false, null);
    }

    void Wait(long now)
    {
        if (AnswersLate) _answer.Start(now);
    }

    sealed class Bound
    {
        bool _requested, _told;

        public Vector2D<int> Value { get; private set; }
        public bool Owed { get; private set; }
        public bool Returns { get; private set; }

        public void Ask(Vector2D<int> value) => (Value, Owed, Returns, _requested, _told) = (value, true, false, true, false);

        public void Return(bool putBack)
        {
            Owed |= !putBack;
            Returns = Owed;
        }

        public void OweUnanswered(bool putBack)
        {
            // The system has its own bounds for a window it puts back.
            if (putBack && !_requested) (Returns, _told) = (false, false);
            Owed |= _requested || Returns;
        }

        public void Tell() => (_told, Owed) = (_told || Owed, false);

        /// <summary>Owes the bound again when the window was asked for it and shows another one.</summary>
        public bool Misses(Vector2D<int> shown, Vector2D<int> asked) => Owed = _told && shown != asked;

        public void Take(Vector2D<int> shown) => (Value, Returns, _requested, _told) = (shown, false, false, false);
    }
}
