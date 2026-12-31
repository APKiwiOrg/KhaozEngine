using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

internal abstract record CorpusAnswer;

internal sealed record SegmentAnswer(bool Allowed) : CorpusAnswer;

internal readonly record struct WaypointBits(int X, int Z, int Layer, NavWaypointKind Kind)
{
    internal static WaypointBits[] Copy(NavPath path) => path.Waypoints.Select(w => new WaypointBits(
        BitConverter.SingleToInt32Bits(w.Position.X), BitConverter.SingleToInt32Bits(w.Position.Y),
        w.Layer, w.Kind)).ToArray();

    /// <summary>Whether two routes are one. A run over pieces has no layers to compare, only the changes of level.</summary>
    internal static bool Same(WaypointBits[] a, WaypointBits[] b) => CutGroundMap.CutsEveryMap
        ? Levels(a).SequenceEqual(Levels(b))
        : a.SequenceEqual(b);

    internal static WaypointBits[] Levels(WaypointBits[] route)
    {
        int level = 0;
        return [.. route.Select((at, i) => at with
        {
            Layer = i > 0 && (at.Layer != route[i - 1].Layer || at.Kind is NavWaypointKind.Hop or NavWaypointKind.Drop)
                ? ++level : level,
        })];
    }
}

internal sealed record SliceAnswer(int Quota, int ReadyCall, long[] Work);

internal sealed record RouteAnswer(NavPathStatus Status, long PriceBits, int Expanded, int Certificate,
    WaypointBits[] Raw, WaypointBits[] Final, SliceAnswer[] Slices) : CorpusAnswer;
