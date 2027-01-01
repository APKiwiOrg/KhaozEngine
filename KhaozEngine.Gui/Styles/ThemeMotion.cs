using System;
using System.Numerics;

namespace KhaozEngine.Gui.Styles;

internal readonly record struct ThemeSteps(bool Enabled, float Come, Vector2 From, float Go, float Stay, float Flare)
{
    internal float Exit => Come + Flare + Stay;
}

internal sealed record RawSteps(RawNumber? Come, RawPair? From, RawNumber? Go, RawNumber? Stay, RawNumber? Flare)
{
    internal static RawSteps Read(ThemeNode node)
    {
        RawNumber? come = null, go = null, stay = null, flare = null;
        RawPair? from = null;
        foreach (ThemeNode field in node.Fields())
        {
            switch (field.Key)
            {
                case "come": come = field.Size(new(0, 1_000)); break;
                case "from": from = field.Pair(new(-1_024, 1_024, Whole: true)); break;
                case "go": go = field.Size(new(0, 1_000)); break;
                case "stay": stay = field.Size(new(0, 60_000)); break;
                case "flare": flare = field.Size(new(0, 1_000)); break;
                default: throw field.Unknown();
            }
        }
        return new(come, from, go, stay, flare);
    }

    internal ThemeSteps Resolve(ThemeValues values) =>
        new(true, values.Number(Come, 0), values.Pair(From), values.Number(Go, 0), values.Number(Stay, 4_000), values.Number(Flare, 0));
}

internal struct ThemeMotion
{
    private double _clock;
    private float _start;
    private Vector2 _origin;
    private bool _open;

    internal float Share { get; private set; }
    internal Vector2 Offset { get; private set; }

    internal void Snap(bool open, double clock)
    {
        this = default;
        _open = open;
        Share = open ? 1 : 0;
        _clock = clock;
    }

    internal void Advance(bool open, double clock, ThemeSteps steps)
    {
        double elapsed = Math.Max(0, clock - _clock);
        _clock = clock;
        if (!steps.Enabled) { Snap(open, clock); return; }
        if (_open)
        {
            Share = steps.Come == 0 ? 1 : Math.Min(1, Share + (float)(elapsed / steps.Come));
            float remaining = _start < 1 ? (1 - Share) / (1 - _start) : 0;
            Offset = _origin * (remaining * remaining);
        }
        else Share = steps.Go == 0 ? 0 : Math.Max(0, Share - (float)(elapsed / steps.Go));

        if (open == _open) return;
        _open = open;
        if (open)
        {
            _origin = Share == 0 ? steps.From : Offset;
            _start = Share;
            Offset = steps.Come == 0 ? Vector2.Zero : _origin;
            if (steps.Come == 0) Share = 1;
        }
        else if (steps.Go == 0) Share = 0;
    }
}
