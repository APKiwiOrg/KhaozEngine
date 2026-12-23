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
}
