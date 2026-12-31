using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

internal abstract record CorpusAnswer;

internal sealed record SegmentAnswer(bool Allowed) : CorpusAnswer;

internal readonly record struct WaypointBits(int X, int Z, int Layer, NavWaypointKind Kind)
{
    internal static WaypointBits[] Copy(NavPath path) => path.Waypoints.Select(w => new WaypointBits(
        BitConverter.SingleToInt32Bits(w.Position.X), BitConverter.SingleToInt32Bits(w.Position.Y),
        w.Layer, w.Kind)).ToArray();

    /// <summary>The route with its changes of level counted from its first waypoint, which is all that a path world
    /// knows of the layers.</summary>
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
