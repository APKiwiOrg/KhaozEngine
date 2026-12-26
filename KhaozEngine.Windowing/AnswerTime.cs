using System;

namespace KhaozEngine.Windowing;

/// <summary>The time a window system gets to answer a request, counted in turns of the game's loop.</summary>
internal struct AnswerTime
{
    // SDL itself waits 100 ms for an X11 window manager.
    const int Limit = 250;
    // Nothing is read while a game stalls, so a stall is one turn.
    const int LongestTurn = 25;

    long _left, _readAt;

    public readonly bool Runs => _left > 0;

    public void Start(long now) => (_left, _readAt) = (Limit, now);

    public void Stop() => _left = 0;

    public void Turn(long now)
    {
        if (!Runs) return;
        _left -= Math.Min(now - _readAt, LongestTurn);
        _readAt = now;
    }
}
