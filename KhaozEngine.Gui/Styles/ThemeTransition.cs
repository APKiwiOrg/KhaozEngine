using System;

namespace KhaozEngine.Gui.Styles;

internal readonly record struct ThemeBlend(StyleState From, StyleState To, StyleState Current, float Share)
{
    internal static ThemeBlend At(StyleState state) => new(state, state, state, 1);

}

internal struct ThemeTransition
{
    private StyleState _from, _to, _current;
    private double _start;
    private float _initial, _duration;
    private bool _initialized;

    internal ThemeBlend Advance(StyleState state, float duration, double now)
    {
        if (!_initialized || duration == 0 && state != _current)
        {
            _initialized = true;
            _from = _to = _current = state;
            return ThemeBlend.At(state);
        }

        float share = Share(now);
        if (state != _current)
        {
            if (state != _from && state != _to || Settled(share))
            {
                _from = share < 0.5f ? _from : _to;
                _to = state;
                share = 0;
            }
            _current = state;
            _initial = share;
            _duration = duration;
            _start = now;
        }

        if (_from == _to) return ThemeBlend.At(state);
        if (_current == _to && share >= 1 || _current == _from && share <= 0) return ThemeBlend.At(state);
        return new(_from, _to, _current, share);
    }

    private bool Settled(float share) => _from == _to || (_current == _to ? share >= 1 : share <= 0);

    private float Share(double now)
    {
        if (_from == _to || _duration == 0) return 1;
        double elapsed = Math.Max(0, now - _start) / _duration;
        return (float)Math.Clamp(_initial + (_current == _to ? elapsed : -elapsed), 0, 1);
    }
}
