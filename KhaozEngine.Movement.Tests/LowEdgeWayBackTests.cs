using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>Bodies near an edge that is little higher than a step, where the floor below is near too.</summary>
public sealed class LowEdgeWayBackTests
{
    private static readonly RouteApproachOptions Stalls = new() { Stall = new(15, 0.1f) };

    [Theory]
    [InlineData(0.25f, false)]
    [InlineData(0.25f, true)]
    [InlineData(0.5f, false)]
    [InlineData(0.5f, true)]
    [InlineData(1f, false)]
    [InlineData(1f, true)]
    public void WhereItsRunLeavesItABodyGoesBackToTheLowLedge(float cell, bool legacy)
    {
        int back = 0;
        foreach (float high in legacy ? new[] { 0.55f, 0.7f } : new[] { 0.42f, 0.5f, 0.7f })
        foreach (float within in new[] { 0f, 0.375f, 0.75f })
        {
            using var scene = new EdgeScene(LedgeShape.Straight, legacy, cell: cell, within: within, high: high, radius: 0.3f);
            Vector3 goal = new(scene.Whole.Footprint.Options.MinX + 1.5f * cell, high, cell / 2f);
            foreach (MoveState body in LastOfTheRun(scene, high, cell * 0.3f))
            foreach (GroundNavigation map in new[] { scene.Whole, scene.Pieces.Navigation })
            {
                if (map.AllowsSegment(scene.Feet(body), scene.Feet(body))) continue;
                back++;
                PiecesWalk walk = scene.Walk(map, body, goal, Stalls);
                RangeMoveStatus status = walk.Go(300)[^1].Status;
                Assert.True(status == RangeMoveStatus.InRange && MathF.Abs(walk.Feet.Y - high) < 0.01f,
                    FormattableString.Invariant($"From {scene.Feet(body)} on a ledge of {high} m the body ends {status} at {walk.Feet}."));
            }
        }
        Assert.InRange(back, 12, 54);
    }

    // The last three ticks on which a body that runs straight over the edge is still held by the ledge.
    private static List<MoveState> LastOfTheRun(EdgeScene scene, float high, float z)
    {
        var held = new List<MoveState>();
        var body = new MoveState
        {
            Position = new(-0.7f, high + scene.Tuning.CapsuleHalfHeight, z), Grounded = true, SpeedScale = 1f,
        };
        for (int tick = 0; tick < 60; tick++)
        {
            body = scene.Context.Step(body, Vector2.UnitX, true, PiecesWalk.Dt, scene.Tuning);
            // The legacy controller still counts a body as grounded when it glides down beyond its reach of the edge.
            if (!body.Grounded || body.Position.X > scene.Tuning.CapsuleRadius) break;
            held.Add(body);
        }
        return held[^3..];
    }

    [Theory]
    [InlineData(0.42f, 0)]
    [InlineData(0.7f, 24576)]
    public void ABodyCalledBackOnAnyTickOfItsRunReturnsToALowLedge(float height, int quota)
    {
        using var scene = new LowEdge(height);
        foreach (GroundNavigation map in new[] { scene.Whole, scene.Pieces.Navigation })
        {
            (int runs, int leaves) = scene.Run(map);
            for (int at = runs; at <= leaves; at++)
            {
                (RangeMoveStatus status, Vector3 feet, Vector3 asked) = scene.CalledBack(map, quota, at);
                Assert.True(status == RangeMoveStatus.InRange && MathF.Abs(feet.Y - height) < 0.01f,
                    FormattableString.Invariant($"Called back on tick {at - runs + 1} of {leaves - runs + 1} at {asked}, ends {status} at {feet}. The way back from there leads to {map.Map.WayBack(feet)}."));
            }
        }
    }

    /// <summary>A ledge with its edge at X zero over a floor, and a body of the radius that the fault needs.</summary>
    private sealed class LowEdge : IDisposable
    {
        private const float Dt = PiecesWalk.Dt;
        private readonly ContactDropFixture _scene;
        private readonly PathWorldLoader _pieces;
        private readonly MoveTuning _tuning = ContactDropFixture.Tuning with { CapsuleRadius = 0.3f, WalkSpeed = 2f, RunSpeed = 4f };
        private readonly float _height;

        internal LowEdge(float height)
        {
            _height = height;
            _scene = new(height, _tuning, new(-3f, -1f, 3f, 1f, 0.25f, 10, 14, _tuning.MaxSlopeRadians, 1024, 4096));
            Whole = _scene.Capture.BuildProfile(_tuning, default, new GroundProfileOptions { MaxDropMetres = 6 });
            _pieces = new PathWorldLoader(Whole).LoadAll();
        }

        internal GroundNavigation Whole { get; }
        internal PathWorldLoader Pieces => _pieces;

        /// <summary>The first tick of the run for the edge, and the one whose step leaves the ground.</summary>
        internal (int Runs, int Leaves) Run(GroundNavigation map)
        {
            PiecesWalk walk = Walk(map, 0, out PathPlanWorkspaces? pool);
            using (pool)
            {
                int runs = -1;
                for (int tick = 0; tick < 300; tick++)
                {
                    if (walk.Tick().Status == RangeMoveStatus.Dropping && runs < 0) runs = tick;
                    if (!walk.Body.Grounded) return (runs, tick);
                }
            }
            throw new InvalidOperationException("The body does not leave the ledge.");
        }

        internal (RangeMoveStatus Status, Vector3 Feet, Vector3 Asked) CalledBack(GroundNavigation map, int quota, int at)
        {
            PiecesWalk walk = Walk(map, quota, out PathPlanWorkspaces? pool);
            using (pool)
            {
                for (int tick = 0; tick < at; tick++) walk.Tick();
                Vector3 asked = walk.Feet;
                walk.Target = At(-1.625f, _height);
                RangeMoveStatus status = walk.Go(300)[^1].Status;
                Vector3 feet = walk.Feet;
                walk.Mover.Reset();
                return (status, feet, asked);
            }
        }

        private PiecesWalk Walk(GroundNavigation map, int quota, out PathPlanWorkspaces? pool)
        {
            pool = quota == 0 ? null : map.CreatePlanningWorkspaces(1, PathFollowConfig.Default.Budget);
            PathFollowConfig? follow = pool is null ? null : new() { Planning = new(new PathWorkBudget(quota), pool) };
            var body = new MoveState { Position = At(-1.625f, _height).Centre, Grounded = true, SpeedScale = 1f };
            for (int tick = 0; tick < 15; tick++) body = NpcGroundMovement.Hold(body, Dt, _tuning, _scene.Context);
            return new(new MoveToRange(map, follow, Stalls), body, _tuning, At(1.625f, 0f), 0.25f, run: false, _scene.Context);
        }

        private ReachTarget At(float x, float y) => ReachTarget.Point(new(x, y + _tuning.CapsuleHalfHeight, 0.125f));

        public void Dispose() { _pieces.Dispose(); _scene.Dispose(); }
    }
}
