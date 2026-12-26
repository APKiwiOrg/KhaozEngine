using KhaozEngine.Windowing;
using Silk.NET.Maths;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

public sealed class WindowedBoundsTests
{
    static readonly (Vector2D<int> Size, Vector2D<int> Position) Boot = At(60, 40), Asked = At(200, 150), Moved = At(320, 90),
        Shifted = (Asked.Size, Asked.Position + new Vector2D<int>(4, 30)), Display = (new(1920, 1080), new(0, 0));

    readonly WindowedBounds _bounds = Opened(late: true, asksAgain: true);
    long _now;

    [Fact]
    public void Where_the_window_answers_in_the_call_its_own_bounds_count_at_once()
    {
        var bounds = Opened(late: false, asksAgain: true);
        bounds.Ask(Asked.Size, Asked.Position);
        bounds.Told(_now);
        // A size that does not fit is cut in the same call.
        var cut = Asked.Size - new Vector2D<int>(0, 65);
        bounds.Follow(cut, Asked.Position, _now);
        Assert.Equal((cut, Asked.Position, false), (bounds.Size, bounds.Position, bounds.Owes));

        bounds.Elsewhere();
        Assert.Equal((cut, Asked.Position), (bounds.Size, bounds.Position));
        bounds.Follow(Moved.Size, Moved.Position, _now);
        Assert.Equal(Moved, (bounds.Size, bounds.Position));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Nothing_counts_for_a_quarter_of_a_second_after_a_request_or_another_state(bool request)
    {
        var bounds = Opened(late: true, asksAgain: false);
        if (request)
        {
            bounds.Ask(Asked.Size, Asked.Position);
            bounds.Told(_now);
        }
        else bounds.Elsewhere();
        var kept = request ? Asked : Boot;
        bounds.Follow(Display.Size, Display.Position, _now);
        Turns(bounds, 9, 25, Display);
        Turns(bounds, 1, 24, Display);
        Assert.Equal((kept, true), ((bounds.Size, bounds.Position), bounds.Answers));
        Turns(bounds, 1, 1, Moved);
        Assert.Equal((Moved, false, false), ((bounds.Size, bounds.Position), bounds.Answers, bounds.Owes));
    }

    [Fact]
    public void A_stall_of_the_game_is_a_turn_of_25_milliseconds()
    {
        Request(Asked);
        Turns(9, 1000, Boot);
        Turns(1, 24, Boot);
        Assert.True(_bounds.Answers);
        Turns(1, 1, Asked);
        Assert.False(_bounds.Answers);
    }

    // A game that loads can read CurrentDisplay for seconds, and no event is read meanwhile.
    [Fact]
    public void Reading_the_window_between_two_turns_passes_no_time()
    {
        Request(Asked);
        for (int read = 0; read < 50; read++) _bounds.Follow(Boot.Size, Boot.Position, _now += 25);
        AssertAt(Asked);
        Assert.False(_bounds.Owes);
    }

    [Fact]
    public void Whoever_changed_the_bounds_last_wins()
    {
        Request(Asked);
        Request(Moved);
        foreach (var late in new[] { Boot, Asked, (Asked.Size, Moved.Position) })
        {
            Turns(1, 25, late);
            AssertAt(Moved);
        }
        Turns(10, 25, Moved);

        // Once the window has answered, the old bounds are ones the player can choose.
        foreach (var chosen in new[] { Asked, Boot, (new Vector2D<int>(500, 350), Boot.Position) })
        {
            Turns(1, 25, chosen);
            AssertAt(chosen);
        }
        Request(Asked);
        AssertAt(Asked);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_bound_the_window_missed_is_asked_for_once_more(bool size, bool position)
    {
        Request(Asked);
        var shown = (size ? Boot.Size : Asked.Size, position ? Boot.Position : Asked.Position);
        Turns(10, 25, shown);
        Assert.Equal((size ? Asked.Size : null, position ? Asked.Position : null), (_bounds.OwedSize, _bounds.OwedPosition));
        AssertAt(Asked);

        Tell();
        Turns(9, 25, shown);
        AssertAt(Asked);
        Turns(1, 25, shown);
        AssertAt(shown);
        Assert.False(_bounds.Owes);
        Turns(20, 25, shown);
        Assert.False(_bounds.Owes);
        Turns(1, 25, Moved);
        AssertAt(Moved);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_change_while_the_window_answers_the_second_time_is_asked_for_twice_as_well(bool request)
    {
        Request(Asked);
        Turns(10, 25, Shifted);
        Tell();
        Turns(3, 25, Shifted);
        var next = request ? Moved.Position : Asked.Position;
        if (request) _bounds.Ask(null, next);
        else
        {
            _bounds.OweUnanswered();
            _bounds.Elsewhere();
            _bounds.Return();
        }
        Tell();
        Turns(10, 25, (Asked.Size, next + new Vector2D<int>(4, 30)));
        Assert.Equal(next, _bounds.OwedPosition);
    }

    // SDL places a window by a frame it can miss, and a window manager that never tells it adds that frame every time.
    [Theory]
    [InlineData("nothing", true)]
    [InlineData("size", true)]
    [InlineData("move", false)]
    [InlineData("request", false)]
    public void A_place_missed_twice_is_the_real_one_but_the_next_return_asks_for_the_wanted_one(string next, bool wanted)
    {
        Request(Asked);
        for (int trip = 0; trip < 3; trip++)
        {
            Turns(10, 25, Shifted);
            Tell();
            Turns(10, 25, Shifted);
            AssertAt(Shifted);
            if (trip == 2) break;
            _bounds.Elsewhere();
            _bounds.Return();
            Assert.Equal(Asked.Position, _bounds.OwedPosition);
            Tell();
        }

        if (next == "size") Ask(Boot.Size, null);
        if (next == "request") Ask(null, Moved.Position);
        Turns(20, 25, (next == "size" ? Boot.Size : Shifted.Size, wanted ? Shifted.Position : Moved.Position));
        _bounds.Return();
        Assert.Equal(wanted ? Asked.Position : Moved.Position, _bounds.OwedPosition);

        void Ask(Vector2D<int>? size, Vector2D<int>? position)
        {
            _bounds.Ask(size, position);
            Tell();
        }
    }

    // Nothing tells the first drag from the window system's own answer.
    [Fact]
    public void A_drag_in_the_time_after_a_return_is_undone_once()
    {
        _bounds.Elsewhere();
        _bounds.Return();
        Tell();
        Turns(10, 25, (Boot.Size, Moved.Position));
        Assert.Equal((null, Boot.Position), (_bounds.OwedSize, _bounds.OwedPosition));
        Tell();
        Turns(10, 25, (Boot.Size, Asked.Position));
        _bounds.Return();
        Assert.Equal(Asked.Position, _bounds.OwedPosition);
    }

    // The place was never asked for, so where the window stands is no place it missed.
    [Fact]
    public void A_drag_beside_a_refused_size_is_the_place_to_return_to()
    {
        _bounds.Ask(Asked.Size, null);
        Tell();
        Turns(10, 25, (Boot.Size, Moved.Position));
        Assert.Equal((Asked.Size, null), (_bounds.OwedSize, _bounds.OwedPosition));
        Tell();
        Turns(10, 25, (Boot.Size, Moved.Position));
        _bounds.Return();
        Assert.Equal((Boot.Size, Moved.Position), (_bounds.OwedSize, _bounds.OwedPosition));
    }

    [Fact]
    public void A_window_that_was_asked_for_nothing_has_nothing_to_answer()
    {
        _bounds.Told(_now);
        _bounds.Follow(Moved.Size, Moved.Position, _now);
        AssertAt(Moved);
    }

    [Fact]
    public void Bounds_the_window_has_not_been_told_yet_are_not_answered()
    {
        _bounds.Ask(null, Asked.Position);
        Assert.Equal((null, Asked.Position), (_bounds.OwedSize, _bounds.OwedPosition));
        Turns(20, 25, Moved);
        Assert.Equal((Asked.Position, true), (_bounds.Position, _bounds.Owes));
    }

    [Fact]
    public void Only_a_request_without_an_answer_is_kept_for_the_exit()
    {
        _bounds.OweUnanswered();
        Assert.False(_bounds.Owes);

        _bounds.Ask(null, Asked.Position);
        Tell();
        _bounds.OweUnanswered();
        Assert.Equal((null, Asked.Position), (_bounds.OwedSize, _bounds.OwedPosition));
        Tell();
        Turns(10, 25, (Boot.Size, Asked.Position));
        _bounds.OweUnanswered();
        Assert.False(_bounds.Owes);
    }

    [Fact]
    public void A_window_on_its_way_back_is_owed_both_bounds_at_the_exit()
    {
        _bounds.Elsewhere();
        _bounds.Return();
        Tell();
        Turns(1, 25, Display);
        _bounds.OweUnanswered();
        Assert.Equal((Boot.Size, Boot.Position), (_bounds.OwedSize, _bounds.OwedPosition));
    }

    [Fact]
    public void Where_the_system_puts_the_window_back_only_a_request_is_owed_again()
    {
        _bounds.Elsewhere();
        _bounds.Ask(null, Asked.Position);
        _bounds.Return();
        Tell();
        _bounds.OweUnanswered(putBack: true);
        Assert.Equal((null, Asked.Position), (_bounds.OwedSize, _bounds.OwedPosition));
        Tell();
        Turns(10, 25, (Moved.Size, Asked.Position));
        Assert.Equal((Moved.Size, Asked.Position, false), (_bounds.Size, _bounds.Position, _bounds.Owes));
    }

    [Fact]
    public void A_window_the_system_puts_back_unasked_owes_no_return()
    {
        _bounds.Elsewhere();
        _bounds.Return(putBack: true);
        _bounds.Follow(Boot.Size, Boot.Position, _now);
        _bounds.OweUnanswered();
        Assert.False(_bounds.Owes);
    }

    // GLFW gives a maximized window the size it is asked for. The one it is restored to is the player's change.
    [Fact]
    public void A_request_can_arrive_in_another_state()
    {
        var bounds = Opened(late: true, asksAgain: false);
        bounds.Ask(Asked.Size, Asked.Position);
        bounds.Told(_now);
        bounds.Elsewhere();
        bounds.Follow(Asked.Size, Asked.Position, _now);
        Turns(bounds, 10, 25, Boot);
        Assert.Equal(Boot, (bounds.Size, bounds.Position));
    }

    // The hosts read the window right after they told it.
    void Tell()
    {
        _bounds.Told(_now);
        _bounds.Follow(Display.Size, Display.Position, _now);
    }

    static WindowedBounds Opened(bool late, bool asksAgain)
    {
        var bounds = new WindowedBounds { AnswersLate = late, AsksAgain = asksAgain };
        bounds.Follow(Boot.Size, Boot.Position, 0);
        return bounds;
    }

    static (Vector2D<int> Size, Vector2D<int> Position) At(int x, int y) => (new(400 + x, 300 + y), new(x, y));

    void Request((Vector2D<int> Size, Vector2D<int> Position) asked)
    {
        _bounds.Ask(asked.Size, asked.Position);
        Tell();
    }

    void Turns(int count, int milliseconds, (Vector2D<int> Size, Vector2D<int> Position) shown) =>
        Turns(_bounds, count, milliseconds, shown);

    void Turns(WindowedBounds bounds, int count, int milliseconds, (Vector2D<int> Size, Vector2D<int> Position) shown)
    {
        for (int turn = 0; turn < count; turn++)
        {
            bounds.Turn(_now += milliseconds);
            bounds.Follow(shown.Size, shown.Position, _now);
        }
    }

    void AssertAt((Vector2D<int> Size, Vector2D<int> Position) expected) =>
        Assert.Equal(expected, (_bounds.Size, _bounds.Position));
}
