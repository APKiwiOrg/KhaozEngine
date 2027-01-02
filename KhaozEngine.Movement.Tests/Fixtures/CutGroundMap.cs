using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using Xunit;

namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>Cuts a whole profile into the blocks of a path world at its first question, and asks those instead.
/// KHAOZ_GROUND_PIECES names a file for the counts and does this to every profile of the test run.</summary>
internal sealed class CutGroundMap : GroundMap
{
    private static int s_cut, s_otherFrame, s_refused, s_low;

    private readonly Lazy<GroundMap> _map;

    /// <summary>Whether this run cuts every profile that a path world can hold.</summary>
    internal static bool CutsEveryMap { get; private set; }

    private CutGroundMap(Func<GroundMap> cut) => _map = new(cut, LazyThreadSafetyMode.ExecutionAndPublication);

    internal static GroundMap Of(GroundNavigation whole) => new CutGroundMap(() => Cut(whole));

    /// <summary>Fails when this run cuts every map and that of the profile stayed whole, which its test would not
    /// notice.</summary>
    internal static void ExpectPieces(GroundNavigation navigation)
    {
        if (CutsEveryMap) Assert.IsNotType<WholeGroundMap>(Assert.IsType<CutGroundMap>(navigation.Map)._map.Value);
    }

    private static GroundMap Cut(GroundNavigation whole)
    {
        if (!PathWorldPlace.CanBeCut(whole)) return StaysWhole(ref s_otherFrame);
        var body = GroundNativeMapBuilder.Body(whole);
        if (body.height < body.step) return StaysWhole(ref s_low);
        // The path world of the loader lives on, because the profile has no end of its own.
        var loader = new PathWorldLoader(whole);
        if (loader.CanLoad())
        {
            Interlocked.Increment(ref s_cut);
            return loader.LoadAll().Navigation.Map;
        }
        loader.Dispose();
        return StaysWhole(ref s_refused);

        WholeGroundMap StaysWhole(ref int count)
        {
            Interlocked.Increment(ref count);
            return new(whole);
        }
    }

#pragma warning disable CA2255 // The switch has to be on before the first profile of the run.
    [ModuleInitializer]
    internal static void Listen()
#pragma warning restore CA2255
    {
        if (Environment.GetEnvironmentVariable("KHAOZ_GROUND_PIECES") is not { Length: > 0 } counts) return;
        CutsEveryMap = true;
        GroundNavigation.MapForTests = Of;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            File.AppendAllText(counts, $"{s_cut} profiles cut, {s_otherFrame} without heights in one frame, " +
                $"{s_refused} beyond the limits of a square, {s_low} with a body lower than its step{Environment.NewLine}");
    }

    internal override NavRouteMap Routes => _map.Value.Routes;

    internal override bool SupportsRequests => _map.Value.SupportsRequests;

    internal override bool CanWait => _map.Value.CanWait;

    internal override void Prepare() => _map.Value.Prepare();

    internal override bool AllowsSegment(Vector3 from, Vector3 to) => _map.Value.AllowsSegment(from, to);

    internal override Vector3? WayBack(Vector3 feet) => _map.Value.WayBack(feet);

    internal override bool AllowsStepBack(Vector3 from, Vector3 to) => _map.Value.AllowsStepBack(from, to);

    internal override bool SharesStart(Vector3 first, Vector3 second) => _map.Value.SharesStart(first, second);

    internal override bool WaitsFor(Vector3 from, Vector3 to) => _map.Value.WaitsFor(from, to);

    internal override NavNativeRoute FindPath(in GroundQuestion question, MissingBlocks missing)
        => _map.Value.FindPath(question, missing);

    internal override PathPlanRequest Request(GroundPlanner planner, in GroundQuestion question)
        => _map.Value.Request(planner, question);

    internal override LeasedPathRequest Request(GroundPlanningWorkspaces pool, GroundPlanner planner,
        in GroundQuestion question) => _map.Value.Request(pool, planner, question);

    internal override GroundMap For(GroundNavigation view) => new CutGroundMap(() => _map.Value.For(view));

    internal override GroundMapCoverage FindStands(Vector3 centre, float halfExtent, List<Vector3> feet)
        => _map.Value.FindStands(centre, halfExtent, feet);
}
