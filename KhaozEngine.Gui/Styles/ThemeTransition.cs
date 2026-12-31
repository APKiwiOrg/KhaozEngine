using System;

namespace KhaozEngine.Gui.Styles;

internal readonly record struct ThemeBlend(StyleState From, StyleState To, StyleState Current, float Share)
{
    internal static ThemeBlend At(StyleState state) => new(state, state, state, 1);

}

internal struct ThemeTransition
{
    private StyleState _from, _to, _current;
    private double _lastTime, _share;
    private float _duration;
    private bool _initialized;

    internal ThemeBlend Advance(StyleState state, float duration, double now)
    {
        if (!_initialized || duration == 0 && state != _current)
        {
            _initialized = true;
            _from = _to = _current = state;
            _lastTime = now;
            _share = 1;
            return ThemeBlend.At(state);
        }

        if (_from != _to && _duration > 0)
        {
            double elapsed = Math.Max(0, now - _lastTime) / _duration;
            _share = Math.Clamp(_share + (_current == _to ? elapsed : -elapsed), 0, 1);
        }
        _lastTime = now;
        if (state != _current)
        {
            if (state != _from && state != _to || Settled())
            {
                _from = _share < 0.5 ? _from : _to;
                _to = state;
                _share = 0;
            }
            _current = state;
            _duration = duration;
        }

        return Settled() ? ThemeBlend.At(state) : new(_from, _to, _current, (float)_share);
    }

    private bool Settled() => _from == _to || (_current == _to ? _share >= 1 : _share <= 0);
}
