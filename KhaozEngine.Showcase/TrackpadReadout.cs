using System;
using KhaozEngine.Windowing;

namespace KhaozEngine.Showcase;

internal sealed class TrackpadReadout
{
    float _scroll;
    float _scale = 1f;
    bool _momentum;

    internal string Value => $"Scroll {_scroll:0.0}  Pinch {_scale:0.00}x  Momentum {(_momentum ? "yes" : "no")}";

    internal void Update(PointerGestureFrame frame)
    {
        foreach (var sample in frame.Samples)
        {
            if (sample.Kind == PointerGestureKind.Magnify)
                _scale = Math.Clamp(_scale * sample.ScaleFactor, 0.1f, 10f);
            else
                _scroll += sample.ScrollDelta.Y;
            _momentum |= sample.IsMomentum;
        }
    }
}
