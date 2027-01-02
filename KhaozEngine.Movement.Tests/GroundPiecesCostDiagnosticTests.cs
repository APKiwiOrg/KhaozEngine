using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Movement;

/// <summary>Reports what a tick costs over the blocks of a path world beside the whole map.</summary>
[Trait("Category", "Diagnostic")]
public sealed class GroundPiecesCostDiagnosticTests(ITestOutputHelper output)
{
    private const int Rounds = 150;

    [Fact]
    public void ATickOverPiecesBesideOneOverTheWholeMap()
    {
        using GroundMoveContext flat = PiecesField.Ground();
        Report("flat ground", PiecesField.Whole, new PathWorldLoader(PiecesField.Whole, PiecesField.InOneSquare),
            PiecesField.Tuning, PiecesField.At(55.5f, 20.5f), PiecesField.Target(150.5f, 50.5f), flat);
        using var scenes = new GroundPursuitFixture();
        GroundPursuitFixture.PursuitScene scene = scenes.Detour;
        Report("stairs with contacts", scene.Navigation, new PathWorldLoader(scene.Navigation), GroundPursuitFixture.Tuning,
            scene.Body(1.75f), scene.Target(-1.25f, 0.25f, 0.9f), scene.Context);
    }

    private void Report(string name, GroundNavigation whole, PathWorldLoader loader, MoveTuning tuning, MoveState body,
        ReachTarget target, GroundMoveContext context)
    {
        using PathWorldLoader pieces = loader.LoadAll();
        var options = new RouteApproachOptions { StraightenRoutes = true };
        var walk = new PiecesWalk(new MoveToRange(whole, null, options), body, tuning, target, 0.1f, run: true, context);
        var way = new List<MoveState>();
        walk.Go(1500, _ => way.Add(walk.Body));
        foreach (bool steps in new[] { false, true })
            foreach ((string kind, List<MoveState> bodies) in new[] { ("walking", way),
                ("standing", Enumerable.Repeat(walk.Body, way.Count).ToList()) })
            {
                double a = double.MaxValue, b = double.MaxValue;
                // The shortest round is the one that nothing else on the machine disturbed.
                for (int round = 0; round < Rounds; round++)
                {
                    a = Math.Min(a, Nanoseconds(whole, bodies, steps));
                    b = Math.Min(b, Nanoseconds(pieces.Navigation, bodies, steps));
                }
                output.WriteLine($"COST {name}, {kind}, {(steps ? "mover and step" : "mover alone")}: " +
                    $"whole {a:0} ns, pieces {b:0} ns, {100d * (b - a) / a:+0.0;-0.0} %");
            }

        double Nanoseconds(GroundNavigation map, List<MoveState> bodies, bool steps)
        {
            var mover = new MoveToRange(map, null, options);
            // The plan of the first tick is not what a tick costs.
            mover.Tick(bodies[0], tuning, target, 0.1f, true, PiecesWalk.Dt, context);
            long start = Stopwatch.GetTimestamp();
            for (int tick = 1; tick < bodies.Count; tick++)
            {
                RangeSteering steering = mover.Tick(bodies[tick], tuning, target, 0.1f, true, PiecesWalk.Dt, context);
                if (steps) NpcGroundMovement.Step(bodies[tick], steering, true, PiecesWalk.Dt, tuning, context);
            }
            double spent = Stopwatch.GetElapsedTime(start).TotalNanoseconds / (bodies.Count - 1);
            mover.Reset();
            return spent;
        }
    }
}
