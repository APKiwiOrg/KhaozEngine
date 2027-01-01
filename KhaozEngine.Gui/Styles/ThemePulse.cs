using System;
using KhaozEngine.Native;

namespace KhaozEngine.Gui.Styles;

internal readonly record struct ThemePulse(float Low, float High, float Time)
{
    internal float Strength(double milliseconds, bool steady)
    {
        if (Time == 0) return 1;
        if (steady) return High;
        double phase = milliseconds % Time / Time;
        return (float)(Low + (High - Low) * (0.5 + 0.5 * PortableMath.Cos(phase * Math.Tau)));
    }
}

internal sealed record RawPulse(float Low, float High, RawNumber? Time)
{
    private static readonly RawPulse None = new(0, 0, null);

    internal static RawPulse Read(ThemeNode node)
    {
        if (node.Is("none")) return None;
        float? low = null, high = null;
        RawNumber? time = null;
        foreach (ThemeNode field in node.Fields())
        {
            switch (field.Key)
            {
                case "low":
                    low = field.Number(ThemeBounds.Share);
                    break;
                case "high":
                    high = field.Number(ThemeBounds.Share);
                    break;
                case "time":
                    time = field.Size(ThemeBounds.PulseTime);
                    break;
                default:
                    throw field.Unknown();
            }
        }

        float floor = low ?? throw node.Missing("low");
        float ceiling = high ?? throw node.Missing("high");
        if (floor > ceiling)
            throw ThemeRefusedException.At(node.Place.Under("low"), ThemeRefusal.PulseOrder,
                "the low strength must not exceed the high strength.");
        return new RawPulse(floor, ceiling, time ?? throw node.Missing("time"));
    }

    internal ThemePulse Resolve(ThemeValues values) => Time is null ? default : new(Low, High, values.Number(Time));
}
