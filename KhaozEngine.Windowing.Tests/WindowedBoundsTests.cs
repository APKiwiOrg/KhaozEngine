using System;
using System.Collections.Generic;
using KhaozEngine.Windowing;
using Silk.NET.Maths;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

public sealed class WindowedBoundsTests
{
    static readonly (Vector2D<int> Size, Vector2D<int> Position) Boot = At(60, 40), Asked = At(200, 150), Moved = At(320, 90),
        Shifted = At(200, 180), Display = (new(1920, 1080), new(0, 0));

    readonly WindowedBounds _bounds = Opened();

    [Fact]
    public void Whoever_changed_the_bounds_last_wins()
    {
        Request(Asked, shown: Boot);
        Follow(Asked);
        AssertAt(Asked);
        Follow(Moved);
        AssertAt(Moved);
        _bounds.Follow(new(500, 350), Moved.Position);
        Assert.Equal((new(500, 350), Moved.Position), (_bounds.Size, _bounds.Position));

        Request(Asked, shown: Moved);
        AssertAt(Asked);
    }

    [Fact]
    public void Bounds_of_another_state_are_never_the_windowed_ones()
    {
        _bounds.Elsewhere(Display.Size, Display.Position);
        AssertAt(Boot);
        // X11 reports the end of a state before the window has left its bounds.
        Follow(Display);
        AssertAt(Boot);
        Assert.True(_bounds.Moves);
        Follow(Moved);
        AssertAt(Moved);
        Assert.False(_bounds.Moves);

        // The same bounds are the player's own once the window has been somewhere else.
        Follow(Display);
        AssertAt(Display);
    }

    [Fact]
    public void A_window_that_keeps_one_bound_of_the_state_it_left_is_back()
    {
        _bounds.Elsewhere(Display.Size, Display.Position);
        _bounds.Follow(Display.Size, Moved.Position);
        Assert.Equal((Display.Size, Moved.Position), (_bounds.Size, _bounds.Position));
    }

    [Fact]
    public void A_state_with_the_windowed_bounds_leaves_nothing_to_wait_for()
    {
        _bounds.Elsewhere(Boot.Size, Boot.Position);
        Follow(Boot);
        Assert.False(_bounds.Moves);
    }

    [Fact]
    public void A_late_answer_does_not_undo_the_request()
    {
        Request(Asked, shown: Boot);
        Follow(Boot);
        AssertAt(Asked);
        Assert.True(_bounds.Moves);
        Follow(Asked);
        Assert.False(_bounds.Moves);
        // Once it has arrived, the old place is one the player can choose.
        Follow(Boot);
        AssertAt(Boot);
    }

    [Fact]
    public void An_answer_to_an_older_request_does_not_undo_the_newer_one()
    {
        Request(Asked, shown: Boot);
        Request(Moved, shown: Boot);
        foreach (var late in new[] { Boot, Asked })
        {
            Follow(late);
            AssertAt(Moved);
        }
        Follow(Moved);
        Follow(Asked);
        AssertAt(Asked);
    }

    // The window still shows the first place, but the answer to the request in between is on its way.
    [Fact]
    public void A_request_taken_back_before_its_answer_holds()
    {
        Request(Asked, shown: Boot);
        Request(Boot, shown: Boot);
        Follow(Boot);
        Follow(Asked);
        AssertAt(Boot);
        Follow(Boot);
        Follow(Asked);
        AssertAt(Asked);
    }

    [Fact]
    public void Bounds_the_window_manager_grants_instead_end_the_request()
    {
        Request(Asked, shown: Boot);
        Follow(Shifted);
        AssertAt(Shifted);
        Assert.False(_bounds.Moves);
        Follow(Boot);
        AssertAt(Boot);
    }

    [Fact]
    public void A_request_nobody_answers_holds_until_the_window_next_moves()
    {
        Request(Asked, shown: Boot);
        for (int turn = 0; turn < 3; turn++) Follow(Boot);
        AssertAt(Asked);
        Follow(Moved);
        AssertAt(Moved);
    }

    // The size alone says that the player has the window, so its place is no late answer.
    [Fact]
    public void A_size_nobody_asked_for_ends_the_wait_for_a_position()
    {
        _bounds.Ask(null, Asked.Position);
        _bounds.Told(null, Boot.Position);
        _bounds.Follow(new(500, 350), Boot.Position);
        Assert.Equal((new(500, 350), Boot.Position), (_bounds.Size, _bounds.Position));
    }

    [Fact]
    public void A_place_nobody_asked_for_ends_the_wait_for_a_size()
    {
        _bounds.Ask(Asked.Size, null);
        _bounds.Told(Boot.Size, null);
        Follow(Boot);
        Assert.Equal(Asked.Size, _bounds.Size);
        _bounds.Follow(Boot.Size, Moved.Position);
        Assert.Equal((Boot.Size, Moved.Position), (_bounds.Size, _bounds.Position));
        Assert.False(_bounds.Moves);
    }

    // The window manager can give the window its place first, also another one than the game asked for.
    [Theory]
    [InlineData(200, 150)]
    [InlineData(200, 180)]
    public void A_place_that_answers_a_request_leaves_the_size_to_come(int x, int y)
    {
        Request(Asked, shown: Boot);
        _bounds.Follow(Boot.Size, new(x, y));
        Assert.Equal((Asked.Size, new Vector2D<int>(x, y)), (_bounds.Size, _bounds.Position));
        Assert.True(_bounds.Moves);
    }

    [Fact]
    public void Bounds_the_window_has_not_been_told_yet_are_not_answered()
    {
        _bounds.Ask(null, Asked.Position);
        Assert.Equal((null, Asked.Position), (_bounds.OwedSize, _bounds.OwedPosition));
        _bounds.Follow(new(500, 350), Moved.Position);
        Assert.Equal((new(500, 350), Asked.Position), (_bounds.Size, _bounds.Position));
        Assert.True(_bounds.Owes);

        _bounds.Told(null, Moved.Position);
        Assert.False(_bounds.Owes);
        _bounds.Follow(new(500, 350), Asked.Position);
        Assert.False(_bounds.Moves);
    }

    // X11 can move the window to its place a turn before it takes its size.
    [Fact]
    public void A_return_can_be_answered_one_bound_at_a_time()
    {
        _bounds.Elsewhere(Display.Size, Display.Position);
        _bounds.Return();
        _bounds.Told(Display.Size, Display.Position);
        _bounds.Follow(Display.Size, Boot.Position);
        AssertAt(Boot);
        Assert.True(_bounds.Moves);
        Follow(Boot);
        Assert.False(_bounds.Moves);
    }

    [Fact]
    public void Asked_for_the_bounds_it_has_the_window_owes_no_answer()
    {
        Request(Boot, shown: Boot);
        Assert.False(_bounds.Moves);
        Follow(Moved);
        AssertAt(Moved);
    }

    [Fact]
    public void Only_a_request_without_an_answer_is_kept_for_the_exit()
    {
        _bounds.OweUnanswered();
        Assert.False(_bounds.Owes);

        _bounds.Ask(null, Asked.Position);
        _bounds.Told(null, Boot.Position);
        _bounds.OweUnanswered();
        Assert.Equal((null, Asked.Position), (_bounds.OwedSize, _bounds.OwedPosition));
    }

    [Fact]
    public void A_window_on_its_way_back_is_owed_both_bounds_at_the_exit()
    {
        _bounds.Elsewhere(Display.Size, Display.Position);
        Follow(Display);
        _bounds.OweUnanswered();
        Assert.Equal((Boot.Size, Boot.Position), (_bounds.OwedSize, _bounds.OwedPosition));
    }

    [Fact]
    public void Where_the_system_puts_the_window_back_only_a_request_is_owed_again()
    {
        _bounds.Elsewhere(Display.Size, Display.Position);
        _bounds.Ask(null, Asked.Position);
        _bounds.Return();
        _bounds.Told(Display.Size, Display.Position);
        _bounds.OweUnanswered(putBack: true);
        Assert.Equal((null, Asked.Position), (_bounds.OwedSize, _bounds.OwedPosition));
        Follow(Moved);
        Assert.Equal((Moved.Size, Asked.Position), (_bounds.Size, _bounds.Position));
    }

    // SDL places an X11 window by a frame it does not know yet, so asking for the shifted place would shift it again.
    [Fact]
    public void A_return_asks_for_the_same_place_every_time_until_the_window_moves()
    {
        Request(Asked, shown: Boot);
        Follow(Asked);
        for (int trip = 0; trip < 2; trip++)
        {
            Return();
            AssertAt(Shifted);
        }
        Follow(Moved);
        _bounds.Return();
        Assert.Equal(Moved.Position, _bounds.OwedPosition);

        void Return()
        {
            _bounds.Elsewhere(Display.Size, Display.Position);
            _bounds.Return();
            Assert.Equal((Asked.Size, Asked.Position), (_bounds.OwedSize, _bounds.OwedPosition));
            _bounds.Told(Display.Size, Display.Position);
            Follow(Display);
            Follow(Shifted);
        }
    }

    // Each word is a turn, and "+" joins what one turn shows. Near the corner a place can be the frame's push or the return.
    [Theory]
    [InlineData("frame+size+move", 200, 150)]
    [InlineData("frame size+move", 200, 150)]
    [InlineData("frame size move", 200, 150)]
    [InlineData("frame move size", 200, 150)]
    [InlineData("size frame move", 200, 150)]
    [InlineData("frame+room size move", 200, 150)]
    [InlineData("frame+size+move", 60, 40)]
    [InlineData("frame size move", 60, 40)]
    [InlineData("frame move size", 60, 40)]
    [InlineData("frame size move", 4, 30)]
    [InlineData("frame move size", 0, 10)]
    public void A_window_whose_frame_comes_back_ends_where_the_player_left_it(string turns, int x, int y)
    {
        var left = (new Vector2D<int>(500, 350), new Vector2D<int>(x, y));
        Follow(left);
        var window = new FramedWindow(_bounds, knowsFrame: true);
        for (int trip = 0; trip < 4; trip++)
        {
            window.Return(turns);
            Assert.Equal(left, window.Shown);
            AssertAt(left);
        }

        // From here on it is the player's again.
        foreach (var step in new[] { new Vector2D<int>(50, 30), FramedWindow.Frame })
        {
            left.Item2 += step;
            Follow(left);
            Assert.False(_bounds.Owes);
            AssertAt(left);
        }
    }

    // Then every request lands beside its place, but never farther with each trip.
    [Theory]
    [InlineData("frame+size+move", 200, 150)]
    [InlineData("frame size move", 200, 150)]
    [InlineData("frame+size+move", 60, 40)]
    [InlineData("frame size move", 60, 40)]
    public void A_window_manager_that_keeps_its_frame_to_itself_moves_the_window_once(string turns, int x, int y)
    {
        var left = (new Vector2D<int>(500, 350), new Vector2D<int>(x, y));
        Follow(left);
        var window = new FramedWindow(_bounds, knowsFrame: false);
        for (int trip = 0; trip < 4; trip++)
        {
            window.Return(turns);
            Assert.Equal((left.Item1, left.Item2 + FramedWindow.Frame), window.Shown);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_window_manager_that_fits_the_frame_into_the_size_makes_the_window_smaller_once(bool knowsFrame)
    {
        Follow(Asked);
        var window = new FramedWindow(_bounds, knowsFrame) { FitsFrame = true };
        for (int trip = 0; trip < 4; trip++)
        {
            window.Return("frame size move");
            Assert.Equal((Asked.Size - FramedWindow.Frame, Asked.Position + (knowsFrame ? default : FramedWindow.Frame)), window.Shown);
            AssertAt(window.Shown);
        }
    }

    [Fact]
    public void A_window_that_keeps_the_display_size_can_be_dragged()
    {
        Follow(Asked);
        var window = new FramedWindow(_bounds, knowsFrame: true) { TakesSize = false };
        window.Return("frame size move");
        Assert.Equal((Display.Size, Asked.Position), window.Shown);
        foreach (var dragged in new[] { Asked.Position + new Vector2D<int>(20, 10), Moved.Position })
        {
            _bounds.Follow(Display.Size, dragged);
            Assert.Equal((false, dragged), (_bounds.Owes, _bounds.Position));
        }
        // The next return still asks for the size it had.
        Assert.Equal(Asked.Size, _bounds.Size);
    }

    // The frame comes back once, so the next step in the corner is the player's.
    [Fact]
    public void A_window_that_takes_nothing_it_is_asked_for_can_be_dragged()
    {
        Follow(Asked);
        _bounds.Elsewhere(Display.Size, Display.Position);
        _bounds.Return();
        _bounds.Told(Display.Size, Display.Position);
        _bounds.Follow(Display.Size, FramedWindow.Frame);
        Assert.Equal((Asked.Position, true), (_bounds.Position, _bounds.Owes));
        _bounds.Told(null, FramedWindow.Frame);
        _bounds.Follow(Display.Size, FramedWindow.Frame);
        _bounds.Follow(Display.Size, new(24, 40));
        Assert.Equal((new Vector2D<int>(24, 40), false), (_bounds.Position, _bounds.Owes));
    }

    // Farther than a frame can shift it, the window was moved by the player before a turn saw it at its place.
    [Fact]
    public void A_window_dragged_on_its_way_back_returns_to_where_it_was_dragged()
    {
        _bounds.Elsewhere(Display.Size, Display.Position);
        _bounds.Return();
        _bounds.Told(Display.Size, Display.Position);
        Follow(Moved);
        _bounds.Return();
        Assert.Equal(Moved.Position, _bounds.OwedPosition);
    }

    [Theory]
    [InlineData(0, 160, true)]
    [InlineData(0, 161, false)]
    [InlineData(160, 0, true)]
    [InlineData(161, 0, false)]
    [InlineData(-4, -30, false)]
    public void Only_a_step_as_long_as_a_frame_can_be_is_taken_for_one(int x, int y, bool frame)
    {
        Follow(Asked);
        _bounds.Elsewhere(Display.Size, Display.Position);
        _bounds.Return();
        _bounds.Told(Display.Size, Display.Position);
        var shown = Asked.Position + new Vector2D<int>(x, y);
        _bounds.Follow(Asked.Size, shown);
        _bounds.Return();
        Assert.Equal(frame ? Asked.Position : shown, _bounds.OwedPosition);
    }

    // A window manager that never answers cannot make the list of late answers grow.
    [Theory]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public void Of_five_requests_the_first_is_no_late_answer_any_more(int answered, bool late)
    {
        for (int request = 1; request <= 5; request++) Request(At(100 * request, 200), shown: Boot);
        Follow(At(100 * answered, 200));
        AssertAt(At(late ? 500 : 100 * answered, 200));
    }

    // The game asked for a place in windowed mode, and the window manager chose another one for good.
    [Fact]
    public void A_place_granted_in_windowed_mode_is_the_one_to_return_to()
    {
        Request(Asked, shown: Boot);
        Follow(Shifted);
        _bounds.Return();
        Assert.Equal(Shifted.Position, _bounds.OwedPosition);
    }

    // GLFW gives a maximized window the size it is asked for. The one it is restored to is the player's change.
    [Fact]
    public void A_request_can_arrive_in_another_state()
    {
        Request(Asked, shown: Display);
        _bounds.Elsewhere(Asked.Size, Asked.Position);
        Follow(Boot);
        AssertAt(Boot);
    }

    static WindowedBounds Opened()
    {
        var bounds = new WindowedBounds();
        bounds.Follow(Boot.Size, Boot.Position);
        return bounds;
    }

    static (Vector2D<int> Size, Vector2D<int> Position) At(int x, int y) => (new(400 + x, 300 + y), new(x, y));

    void Request((Vector2D<int> Size, Vector2D<int> Position) asked, (Vector2D<int> Size, Vector2D<int> Position) shown)
    {
        _bounds.Ask(asked.Size, asked.Position);
        _bounds.Told(shown.Size, shown.Position);
    }

    void Follow((Vector2D<int> Size, Vector2D<int> Position) shown) => _bounds.Follow(shown.Size, shown.Position);

    void AssertAt((Vector2D<int> Size, Vector2D<int> Position) expected) =>
        Assert.Equal(expected, (_bounds.Size, _bounds.Position));

    /// <summary>An X11 window on its way back from borderless. SDL places it by the frame it knows, which is none until the frame is back.</summary>
    sealed class FramedWindow(WindowedBounds bounds, bool knowsFrame)
    {
        internal static readonly Vector2D<int> Frame = new(4, 30);

        readonly List<(string Name, Action Answer)> _answers = [];
        Vector2D<int> _known;
        bool _framed;

        internal (Vector2D<int> Size, Vector2D<int> Position) Shown { get; private set; }
        internal bool TakesSize { get; init; } = true;
        internal bool FitsFrame { get; init; }

        internal void Return(string turns)
        {
            (Shown, _framed, _known) = (Display, false, default);
            bounds.Elsewhere(Shown.Size, Shown.Position);
            bounds.Return();
            _answers.Add(("frame", () =>
            {
                Shown = (Shown.Size, Shown.Position + Frame);
                (_framed, _known) = (true, knowsFrame ? Frame : default);
            }));
            _answers.Add(("room", () => Shown = (Shown.Size - Frame, Shown.Position)));
            Tell();
            foreach (string turn in turns.Split(' '))
            {
                foreach (string name in turn.Split('+')) Answer(_answers.FindIndex(answer => answer.Name == name));
                Read();
            }
            _answers.RemoveAll(answer => answer.Name == "room");
            while (_answers.Count > 0)
            {
                Answer(0);
                Read();
            }
        }

        void Answer(int index)
        {
            var answer = _answers[index].Answer;
            _answers.RemoveAt(index);
            answer();
        }

        void Read()
        {
            bounds.Follow(Shown.Size, Shown.Position);
            Tell();
        }

        void Tell()
        {
            var (size, position) = (bounds.OwedSize, bounds.OwedPosition);
            if (size is { } asked)
            {
                var taken = FitsFrame ? asked - Frame : asked;
                _answers.Add(("size", () => Shown = (TakesSize ? taken : Shown.Size, Shown.Position)));
            }
            if (position is { } place)
            {
                var corner = place - _known;
                _answers.Add(("move", () => Shown = (Shown.Size, _framed ? corner + Frame : corner)));
            }
            bounds.Told(size.HasValue ? Shown.Size : null, position.HasValue ? Shown.Position : null);
        }
    }
}
