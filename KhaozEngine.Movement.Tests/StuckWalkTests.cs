using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>A walk that comes no nearer to anything ends within its time, without <see cref="RouteApproachOptions.Stall"/>.</summary>
public sealed class StuckWalkTests(StuckWalkTests.Walls walls) : IClassFixture<StuckWalkTests.Walls>
{
    // The first tick gives the distance to beat. The time runs out once before the new plan and once after it.
    private static readonly int GivesUp = 1 + 2 * (int)Math.Round(WaypointProgress.PatienceSeconds / PiecesWalk.Dt);

    private static readonly MoveTuning Tuning = ContactDropFixture.Tuning with { CapsuleRadius = 0.3f, WalkSpeed = 2f, RunSpeed = 4f };
    private static readonly Vector3 Up = new(0f, Tuning.CapsuleHalfHeight, 0f);

    public enum Reason
    {
        LowCrate,
        Crate,
        HighCrate,
        CrateOnALedge,
        Ledge,
        Crease,
        FloorBelowAFrontLedge,
        FloorBelowAFrontLedgeNearer,
        BoardOverAFrontLedge,
        WedgedOnAFrontLedge,
        WallBeforeTheStand,
        WallOnTheFloor,
        WallMetAtASlant,
        PitInTheFloor,
    }

    // From its edge a body can come to the stand in the plane and still be far above it, or down to the front ledge, where
    // the higher one holds it fast. That takes one more plan. At a run it gets past there.
    [Theory]
    [InlineData(Reason.Crate, 0)]
    [InlineData(Reason.HighCrate, 0)]
    [InlineData(Reason.CrateOnALedge, 0)]
    [InlineData(Reason.FloorBelowAFrontLedge, 0)]
    [InlineData(Reason.FloorBelowAFrontLedgeNearer, 0)]
    [InlineData(Reason.BoardOverAFrontLedge, 1)]
    [InlineData(Reason.WedgedOnAFrontLedge, 1)]
    [InlineData(Reason.WallBeforeTheStand, 0)]
    public void ABodyWhoseWayBackLeadsNowhereHearsSoAtOnce(Reason reason, int plansMore)
    {
        using var scene = new Scene(reason);
        foreach (bool overPieces in new[] { false, true })
        foreach (bool run in reason == Reason.WedgedOnAFrontLedge ? new[] { false } : [false, true])
        foreach (bool goalMoves in new[] { false, true })
        {
            Walked walked = scene.Walk(overPieces, goalMoves, new(), RangeMoveStatus.Unreachable, run);
            string where = $"{reason}, pieces {overPieces}, run {run}, goal moves {goalMoves}: {walked}";
            Assert.True(walked.Ended > 0 && walked.Ended <= walked.Stands + plansMore, where);
            Assert.True(walked.Plans <= 1 + plansMore + (goalMoves ? MostRefreshes : 0), where);
        }
    }

    // Each of its goals lies so far from the last that it needs a route of its own, and waits for its turn.
    [Fact]
    public void ABodyWhoseWayBackLeadsNowhereHearsSoWhileItWaitsForItsTurnToo()
    {
        using var scene = new Scene(Reason.WallBeforeTheStand);
        using var server = new TurnServer();
        PiecesWalk walk = scene.Begin(overPieces: true, new(), run: false, server.Follow());
        int waited = 0;
        bool ended = false;
        for (int tick = 1; tick < 360; tick++)
        {
            if (tick % 40 == 0)
            {
                walk.Target = scene.Goal(aside: tick % 80 == 0 ? 0f : 1.6f);
                server.Join(20 * PlanningTurns.Places);
            }
            server.BeginTick();
            RangeMoveStatus status = walk.Tick().Status;
            ended |= status == RangeMoveStatus.Unreachable;
            Assert.Equal(ended ? RangeMoveStatus.Unreachable : RangeMoveStatus.Following, status);
            if (walk.Mover.PlanningWait == PlanningWait.Turn) waited++;
        }

        Assert.Equal(8 * 20, waited);
        Assert.Equal(0, server.AskedAgain);
        walk.Mover.Reset();
    }

    [Theory]
    [Trait("Issue", "2595")]
    [InlineData(false)]
    [InlineData(true)]
    public void WaitingForATurnPausesOnlyTheTimeForLostGround(bool opens)
    {
        using var scene = new Scene(opens ? Reason.WallBeforeTheStand : Reason.Ledge);
        using var server = new TurnServer();
        PathFollowConfig follow = server.Follow();
        PiecesWalk walk = scene.Begin(overPieces: true, new(), run: false, follow);
        MoveState held = walk.Body;
        const int first = 40, wait = 80, interval = wait + 20, waits = 3;
        int cooldown = 1 + (int)Math.Ceiling(follow.ReplanCooldownSeconds / PiecesWalk.Dt);
        int waited = 0;
        for (int tick = 1; tick <= GivesUp + waits * wait; tick++)
        {
            int since = tick - first;
            if (since >= 0 && since % interval == 0 && since / interval < waits)
            {
                walk.Target = scene.Goal(aside: since / interval % 2 == 0 ? 1.6f : 0f);
                server.Join(wait * PlanningTurns.Places);
            }
            server.BeginTick();
            if (!opens) walk.Body = held;
            WalkTick answer = walk.Tick();
            bool waiting = walk.Mover.PlanningWait == PlanningWait.Turn;
            if (waiting) waited++;

            if (opens)
            {
                if (since < 0) continue;
                Assert.True(waiting);
                if (since == 0)
                {
                    Assert.Equal(RangeMoveStatus.Unreachable, answer.Status);
                    walk = scene.WithoutTheUnknown(walk);
                }
                else if (answer.Direction != Vector2.Zero)
                {
                    Assert.Equal(RangeMoveStatus.Following, answer.Status);
                    Assert.InRange(since, 1, cooldown);
                    walk.Mover.Reset();
                    return;
                }
                else Assert.Equal(RangeMoveStatus.Unreachable, answer.Status);
            }
            else if (answer.Status == RangeMoveStatus.Blocked)
            {
                Assert.Equal(waits * wait, waited);
                Assert.Equal(GivesUp + waited, tick);
                walk.Mover.Reset();
                return;
            }
            else Assert.Equal(RangeMoveStatus.Following, answer.Status);
        }
        Assert.Fail($"The walk never reached its expected end after {waited} waiting ticks.");
    }

    // None of these is near an edge that the map knows. In the pit the live ground refuses each step.
    [Theory]
    [InlineData(Reason.WallOnTheFloor, false, false)]
    [InlineData(Reason.WallOnTheFloor, true, false)]
    [InlineData(Reason.WallOnTheFloor, false, true)]
    [InlineData(Reason.WallMetAtASlant, false, false)]
    [InlineData(Reason.WallMetAtASlant, false, true)]
    [InlineData(Reason.PitInTheFloor, false, false)]
    [InlineData(Reason.PitInTheFloor, false, true)]
    [Trait(WholeMapOnly.Reason, WholeMapOnly.NoTimeLimit)]
    public void AnyOtherStuckWalkEndsOverPiecesAndKeepsItsRouteOnAWholeMap(Reason reason, bool carries, bool straightens)
    {
        using var scene = new Scene(reason);
        var options = new RouteApproachOptions { CarryThroughStraightRuns = carries, StraightenRoutes = straightens };
        // A refused straight route brings one more plan, without straightening.
        int plans = reason == Reason.PitInTheFloor && straightens ? 2 : 1;
        foreach (bool goalMoves in new[] { false, true })
        {
            Walked pieces = scene.Walk(overPieces: true, goalMoves, options, RangeMoveStatus.Blocked);
            Assert.True(pieces.Ended > 0 && pieces.Ended <= pieces.Stands + GivesUp, $"goal moves {goalMoves}: {pieces}");
            Walked whole = scene.Walk(overPieces: false, goalMoves, options, RangeMoveStatus.Blocked);
            Assert.True(whole.Ended == 0 && whole.Plans <= plans * (1 + (goalMoves ? MostRefreshes : 0)), $"goal moves {goalMoves}: {whole}");
        }
    }

    // On every tick something throws the body to where another stand is the nearest.
    [Theory]
    [Trait("Issue", "2595")]
    [InlineData(false)]
    [InlineData(true)]
    public void ABodyThatIsThrownAlongAnEdgeOnEveryTickPlansNoMoreThanItsCooldownAllows(bool overPieces)
    {
        using var scene = new Scene(Reason.Ledge);
        PiecesWalk walk = scene.Begin(overPieces, new(), run: true);
        MoveState body = walk.Body;
        Vector3 first = Assert.NotNull(scene.WayBack(walk.Feet));
        Assert.NotEqual(first, Assert.NotNull(scene.WayBack(walk.Feet + Vector3.UnitZ)));
        int plans = 0;
        for (int tick = 1; tick <= 2 * GivesUp; tick++)
        {
            walk.Body = body with { Position = body.Position + new Vector3(0f, 0f, tick % 2) };
            plans += PlansIn(walk, out _);
        }

        Assert.InRange(plans, 1, 1 + MostRefreshes);
    }

    // Less than a centimetre lies between its two places, and each has another stand that is the nearest.
    [Theory]
    [Trait("Issue", "2595")]
    [InlineData(false)]
    [InlineData(true)]
    public void ABodyThatTremblesBetweenTwoStandsPlansNoMoreThanItsCooldownAllows(bool overPieces)
    {
        using var scene = new Scene(Reason.Crease);
        PiecesWalk walk = scene.Begin(overPieces, new(), run: false);
        MoveState here = walk.Body = walk.Body with { SpeedScale = 0.1f };
        Vector3? first = scene.WayBack(walk.Feet);
        int plans = PlansIn(walk, out _);
        MoveState there = walk.Body;
        Assert.InRange(Vector3.Distance(here.Position with { Y = 0f }, there.Position with { Y = 0f }), 0.001f, 0.009f);
        Assert.True(first is not null && scene.WayBack(walk.Feet) is { } second && second != first, "Both places have the same stand.");
        PiecesWalk slow = scene.Begin(overPieces, new(), run: false);
        slow.Body = here;
        Assert.Equal(RangeMoveStatus.InRange, slow.Go(1500)[^1].Status);
        for (int tick = 1; tick <= 2 * GivesUp; tick++)
        {
            walk.Body = tick % 2 == 0 ? here : there;
            plans += PlansIn(walk, out RangeMoveStatus status);
            Assert.True(status != RangeMoveStatus.Unreachable, $"It has a way back on tick {tick} and hears that it has none.");
        }

        Assert.InRange(plans, 1, 1 + MostRefreshes);
    }

    [Theory]
    [Trait("Issue", "2595")]
    [InlineData(false)]
    [InlineData(true)]
    [Trait(WholeMapOnly.Reason, WholeMapOnly.NoTimeLimit)]
    public void WhenEveryStepBackIsUndoneOnlyAWalkOverPiecesEnds(bool overPieces)
    {
        using var scene = new Scene(Reason.Ledge);
        PiecesWalk walk = scene.Begin(overPieces, new(), run: false);
        MoveState start = walk.Body;
        Assert.NotNull(scene.WayBack(walk.Feet));
        int plans = 0;
        for (int tick = 1; tick <= 2 * GivesUp; tick++)
        {
            walk.Body = start;
            plans += PlansIn(walk, out RangeMoveStatus status);
            if (overPieces && tick >= GivesUp) Assert.Equal(RangeMoveStatus.Blocked, status);
            else
            {
                Assert.Equal(RangeMoveStatus.Following, status);
                Assert.True(walk.Body.Position.X < start.Position.X);
            }
        }

        Assert.InRange(plans, 1, 2);
        if (overPieces) Assert.Equal(RangeMoveStatus.Blocked, walk.Tick().Status);
        else Assert.Equal(RangeMoveStatus.InRange, walk.Go(GivesUp)[^1].Status);
    }

    // The two sets of positions cover each first retry tick at the two floor heights.
    public static TheoryData<int, int, int, int> ShakenPlaces()
    {
        int[] low = [34, 11, 2, 14, 7, 1, 17, 6, 9, 18, 13, 10, 0, 45, 19];
        int[] high = [40, 3, 2, 1, 4, 29, 42, 28, 20, 6, 22, 17, 5, 0, 12];
        var rows = new TheoryData<int, int, int, int>();
        foreach (int cycle in new[] { 2, 3, 5 })
            for (int i = 0; i < low.Length; i++) rows.Add(cycle, i, low[i], high[i]);
        return rows;
    }

    [Theory]
    [Trait("Issue", "2595")]
    [MemberData(nameof(ShakenPlaces))]
    public void SmallPushesAlongAWallDoNotRestoreARefusedWayBack(int cycle, int slot, int low, int high)
    {
        Scene scene = walls.Low, raised = walls.High;
        int cooldown = (int)Math.Ceiling(PathFollowConfig.Default.ReplanCooldownSeconds / PiecesWalk.Dt);
        var prior = SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true));
        try
        {
            foreach (bool overPieces in new[] { false, true })
            foreach (bool higher in new[] { false, true })
            foreach (float speed in new[] { 2f, 0.3f, 0.05f })
            {
                PiecesWalk walk = (higher ? raised : scene).Begin(overPieces, new(), run: false);
                int first = cooldown + 1 + slot;
                float z = (higher ? high : low) / 65536f;
                var feet = new Vector3(0.101f, higher ? 4f + Walls.Lift : 4f, z);
                MoveState held = walk.Body = walk.Body with { Position = feet + Up, SpeedScale = speed / Tuning.WalkSpeed };
                Assert.Equal(RangeMoveStatus.Unreachable, walk.Steer().Status);
                walk = scene.AtTheWall(walk);
                int attempts = 0, last = 0;
                for (int tick = 1; tick <= 4 * cooldown; tick++)
                {
                    bool opposite = (tick - first) % cycle == 0;
                    Vector3 offset = opposite ? new(0f, higher ? -Walls.Lift : Walls.Lift, 0.0005f) : default;
                    walk.Body = held with { Position = held.Position + offset };
                    SupportQueryDiagnostics.Reset();
                    RangeMoveStatus status = walk.Steer().Status;
                    Assert.True(status == RangeMoveStatus.Unreachable,
                        $"At {speed} m/s from {feet} with a push every {cycle} ticks the answer on tick {tick} was {status}.");
                    if (SupportQueryDiagnostics.Snapshot().GroundSubsteps == 0) continue;
                    if (last == 0) Assert.Equal(first, tick);
                    else Assert.InRange(tick - last, cooldown, cooldown + 1);
                    attempts++;
                    last = tick;
                }
                Assert.InRange(attempts, 2, 4);
                walk.Body = held with { SpeedScale = 1f };
                Assert.Contains(scene.WithoutTheUnknown(walk).Go(cooldown + 1), step => step.Direction != Vector2.Zero);
            }
        }
        finally { SupportQueryDiagnostics.Exchange(prior); }
    }

    [Fact]
    [Trait("Issue", "2595")]
    public void RefusalsBetweenUndoneStepsDoNotGiveAWalkOverPiecesMoreTime()
    {
        using var scene = new Scene(Reason.WallBeforeTheStand);
        PiecesWalk wall = scene.Begin(true, new(), run: false, new() { ReplanCooldownSeconds = 0f });
        Assert.Contains(wall.Go(GivesUp), tick => tick.Status == RangeMoveStatus.Unreachable);
        PiecesWalk free = scene.WithoutTheUnknown(wall);
        MoveState held = wall.Body;
        int undone = 0;
        for (int tick = 0; tick < GivesUp; tick++)
        {
            free.Body = wall.Body = held;
            RangeMoveStatus move = free.Tick().Status;
            if (move == RangeMoveStatus.Blocked) break;
            Assert.Equal(RangeMoveStatus.Following, move);
            Assert.True(free.Body.Position.X < held.Position.X);
            undone++;
            RangeMoveStatus wait = wall.Tick().Status;
            if (wait == RangeMoveStatus.Blocked) break;
            Assert.Equal(RangeMoveStatus.Unreachable, wait);
        }
        Assert.InRange(undone, GivesUp - 1, GivesUp);
        Assert.Equal(RangeMoveStatus.Blocked, free.Tick().Status);
    }

    // It sinks back each time. A way back that only ever leads up and down again is none.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABodyThatIsLiftedOnEveryTickStillHearsThatItHasNoWayBack(bool overPieces)
    {
        using var scene = new Scene(Reason.WallBeforeTheStand);
        PiecesWalk walk = scene.Begin(overPieces, new(), run: false);
        Assert.Contains(walk.Go(GivesUp), tick => tick.Status == RangeMoveStatus.Unreachable);
        Vector3 lifted = walk.Body.Position + new Vector3(0f, 0.03f, 0f);
        walk.Go(GivesUp / 2, _ => walk.Body = walk.Body with { Position = lifted });
        walk.Body = walk.Body with { Position = lifted };
        Assert.Equal(RangeMoveStatus.Unreachable, walk.Steer().Status);
    }

    [Theory]
    [Trait("Issue", "2595")]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void ABodyGoesBackWithoutANewOrderWhenWhatStoodInItsWayIsGone(bool overPieces, bool firstWait, bool pushed)
    {
        using var scene = new Scene(Reason.WallBeforeTheStand);
        PiecesWalk walk = scene.Begin(overPieces, new(), run: false);
        int tick = 0;
        while (walk.Tick().Status != RangeMoveStatus.Unreachable) Assert.InRange(++tick, 1, 2 * GivesUp);
        int cooldown = (int)Math.Ceiling(PathFollowConfig.Default.ReplanCooldownSeconds / PiecesWalk.Dt);
        if (!firstWait)
        {
            MoveState held = walk.Body;
            for (int t = 0; t < 2 * GivesUp; t++)
            {
                walk.Body = held with { Position = held.Position + new Vector3(0f, Walls.Lift, 0.0005f) * (t % 2) };
                Assert.Equal(RangeMoveStatus.Unreachable, walk.Tick().Status);
            }
        }

        if (pushed)
        {
            walk.Body = walk.Body with { Position = walk.Body.Position - 0.5f * Vector3.UnitX };
            Assert.Null(scene.WayBack(walk.Feet));
        }
        PiecesWalk control = scene.WithoutTheUnknown(scene.Begin(overPieces, new(), run: false));
        control.Body = walk.Body;
        var unimpeded = control.Go(GivesUp);
        Assert.Equal(RangeMoveStatus.InRange, unimpeded[^1].Status);

        PiecesWalk free = scene.WithoutTheUnknown(walk);
        int allowance = firstWait ? 2 * cooldown : cooldown;
        var after = free.Go(allowance + unimpeded.Count);
        if (firstWait) Assert.Equal(RangeMoveStatus.Unreachable, after[0].Status);
        if (pushed) Assert.InRange(after.FindIndex(step => step.Direction != Vector2.Zero) + 1, 1, allowance);
        Assert.Equal(RangeMoveStatus.InRange, after[^1].Status);
    }

    [Fact]
    public void ABodyStepsDownFromACrateNoHigherThanAStep()
    {
        using var scene = new Scene(Reason.LowCrate);
        foreach (bool overPieces in new[] { false, true })
            Assert.True(scene.Walk(overPieces, goalMoves: false, new(), RangeMoveStatus.InRange).Ended > 0);
    }

    [Fact]
    [Trait("Issue", "2595")]
    public void BodiesThatMeetOneWallTogetherSpreadTheirRetries()
    {
        using var scene = new Scene(Reason.WallBeforeTheStand);
        PiecesWalk probe = scene.Begin(false, new(), run: false);
        int tick = 0;
        while (probe.Tick().Status != RangeMoveStatus.Unreachable) Assert.InRange(++tick, 1, GivesUp);
        const int count = 100;
        int period = 1 + (int)Math.Ceiling(PathFollowConfig.Default.ReplanCooldownSeconds / PiecesWalk.Dt);
        int[] retries = new int[3 * period];
        int busiest = 0;
        var prior = SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true));
        try
        {
            for (int i = 0; i < count; i++)
            {
                PiecesWalk walk = scene.Begin(false, new(), run: false);
                walk.Body = probe.Body with { Position = probe.Body.Position + Vector3.UnitZ * ((i - count / 2) / 8192f) };
                Assert.Equal(RangeMoveStatus.Unreachable, walk.Steer().Status);
                int last = 0, attempts = 0;
                for (int t = 1; t <= retries.Length; t++)
                {
                    SupportQueryDiagnostics.Reset();
                    Assert.Equal(RangeMoveStatus.Unreachable, walk.Steer().Status);
                    if (SupportQueryDiagnostics.Snapshot().GroundSubsteps == 0) continue;
                    busiest = Math.Max(busiest, ++retries[t - 1]);
                    attempts++;
                    Assert.InRange(t - last, period - 1, last == 0 ? 2 * period : period);
                    last = t;
                }
                Assert.InRange(attempts, 2, 3);
            }
        }
        finally { SupportQueryDiagnostics.Exchange(prior); }
        Assert.InRange(busiest, 1, count / 4);
    }

    [Theory]
    [Trait("Issue", "2595")]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefusedWayBackStillTracksAGoalThatMoves(bool overPieces)
    {
        using var scene = new Scene(Reason.WallBeforeTheStand);
        var follow = new PathFollowConfig { GoalRetargetTolerance = 0.1f };
        PiecesWalk walk = scene.Begin(overPieces, new(), run: false, follow);
        int tick = 0;
        while (walk.Tick().Status != RangeMoveStatus.Unreachable) Assert.InRange(++tick, 1, GivesUp);
        NavPath first = Assert.IsType<NavPath>(walk.Mover.ActivePathForTests);
        walk.Target = ReachTarget.Point(new Vector3(-1.5f, 4f, 1.5f) + Up);
        int retry = 1 + (int)Math.Ceiling(follow.ReplanCooldownSeconds / PiecesWalk.Dt);
        for (int i = 0; i < retry; i++)
            Assert.Equal(RangeMoveStatus.Unreachable, walk.Tick().Status);

        NavPath next = Assert.IsType<NavPath>(walk.Mover.ActivePathForTests);
        Assert.NotSame(first, next);
        Assert.True(next.Waypoints[^1].Position.Y > first.Waypoints[^1].Position.Y);
        walk.Target = ReachTarget.Point(walk.Body.Position);
        Assert.Equal(RangeMoveStatus.InRange, walk.Tick().Status);
    }

    [Theory]
    [InlineData(0f, true)]
    [InlineData(0.02f, false)]
    public void AWaypointThatIsPassedWithoutAStepGivesNoTimeBack(float step, bool givesUp)
    {
        using PathWorldLoader pieces = new PathWorldLoader(SegmentAdmissionFixture.Flat(128, 64, PiecesField.Tuning.CapsuleRadius), PiecesField.InOneSquare).LoadAll();
        using GroundMoveContext context = PiecesField.Ground();
        var mover = new MoveToRange(pieces.Navigation);
        mover.Tick(PiecesField.At(5.5f, 5.5f), PiecesField.Tuning, PiecesField.Target(20.5f, 5.5f), 0.5f, false, PiecesWalk.Dt, context);
        NavPath route = Assert.IsType<NavPath>(mover.ActivePathForTests);
        NavPathStands stands = Assert.IsType<NavPathStands>(route.Stands);
        var progress = new WaypointProgress();
        bool gaveUp = false;
        for (int tick = 1; tick <= GivesUp; tick++)
        {
            // It swings around its place, so only the waypoints that it passes can give it time.
            var at = new Vector2(5.5f - tick % 2 * step, 5.5f);
            gaveUp |= progress.Observe(route, stands, 0, passed: tick, at, NavRouteAnswer.Yes, PiecesWalk.Dt, new(step, 0f)) == WaypointAdvice.GiveUp;
        }

        Assert.Equal(givesUp, gaveUp);
    }

    // A goal that moves brings a new plan after each cooldown.
    private static int MostRefreshes => 1 + (int)(2 * GivesUp * PiecesWalk.Dt / PathFollowConfig.Default.ReplanCooldownSeconds);

    // A tick that begins without a route makes one, also when it gives that one up at once. Only after an answer that no
    // route leads there the follower waits for its cooldown.
    private static int PlansIn(PiecesWalk walk, out RangeMoveStatus status)
    {
        NavPath? before = walk.Mover.ActivePathForTests;
        status = walk.Tick().Status;
        return before is null && status != RangeMoveStatus.Unreachable || walk.Mover.ActivePathForTests is { } after && !ReferenceEquals(before, after) ? 1 : 0;
    }

    internal readonly record struct Walked(int Ended, int Stands, int Plans, Vector3 At)
    {
        public override string ToString()
            => FormattableString.Invariant($"ends on tick {Ended}, stands since {Stands}, {Plans} plans, at {At}");
    }

    public sealed class Walls : IDisposable
    {
        internal const float Lift = 0.0002f;
        private Scene? _low, _high;
        internal Scene Low => _low ??= new(Reason.WallBeforeTheStand);
        internal Scene High => _high ??= new(Reason.WallBeforeTheStand, Lift);

        public void Dispose()
        {
            _high?.Dispose();
            _low?.Dispose();
        }
    }

    /// <summary>A map, and live shapes that it does not know: crates, boards, walls and a pit.</summary>
    internal sealed class Scene : IDisposable
    {
        private readonly OrdinaryContactScene _known, _live;
        private readonly GroundMoveContext _knownContext, _context;
        private readonly PhysicsNavBake _capture;
        private readonly GroundNavigation _whole;
        private readonly PathWorldLoader _pieces;
        private readonly MoveState _body;
        private readonly Vector3 _goal;

        internal Scene(Reason reason, float lift = 0f)
        {
            (Vector3, Vector3)[] front = [(new(-8, 0, 0), new(0, 0.3f, 8)), (new(-8, 0, -8), new(0, 0.6f, 0))];
            (Vector3, Vector3)[] ledge = [(new(-8, 0, -8), new(0, 4 + lift, 8))];
            Vector3 acrossTheFront = new(-1.5f, 0.3f, 0.75f), onTheLedge = new(-1.5f, 4, 0), onTheFloor = new(1.5f, 0, 0.875f);
            (Vector3 feet, _goal, (Vector3, Vector3)[] known, (Vector3, Vector3)? unknown) = reason switch
            {
                Reason.LowCrate => (new(0.03f, 0.3f, 0.02f), onTheFloor, [], Crate(0, 0.3f)),
                Reason.Crate => (new(0.03f, 0.45f, 0.02f), onTheFloor, [], Crate(0, 0.45f)),
                Reason.HighCrate => (new(0.03f, 0.6f, 0.02f), onTheFloor, [], Crate(0, 0.6f)),
                Reason.CrateOnALedge => (new(0.15f, 4.45f, 0f), onTheLedge, ledge, Crate(4, 4.45f)),
                Reason.Ledge => (new(0.15f, 4, 0f), onTheLedge, ledge, null),
                Reason.Crease => (new(0.05f, 0.48f, 0.21f), new(-1.4f, 0.46f, 0.8f),
                    [(new(-8, 0, 0), new(0, 0.46f, 8)), (new(-8, 0, -8), new(0, 0.48f, 0)), (new(0, 0, -8), new(8, 0.1f, 0))], null),
                Reason.FloorBelowAFrontLedge => (new(0.15f, 0.6f, 0.25f), acrossTheFront, front, null),
                Reason.FloorBelowAFrontLedgeNearer => (new(0.14f, 0.6f, 0.21f), acrossTheFront, front, null),
                Reason.BoardOverAFrontLedge => (new(0.15f, 0.95f, 0.25f), acrossTheFront, front, (new(-1, 0.6f, -1), new(1, 0.95f, 1))),
                Reason.WedgedOnAFrontLedge => (new(0.03f, 0.55f, 0.01f), acrossTheFront, [(new(-8, 0, 0), new(0, 0.3f, 8)), (new(-8, 0, -8), new(0, 0.55f, 0))], null),
                Reason.WallBeforeTheStand => (new(0.15f, 4 + lift, 0f), onTheLedge, ledge, (new(-0.4f, 4, -3), new(-0.2f, 7, 3))),
                Reason.WallOnTheFloor => (new Vector3(-1, 0, 0), new Vector3(1.5f, 0, 0), Array.Empty<(Vector3, Vector3)>(),
                    ((Vector3, Vector3)?)(new(0, 0, -3), new(0.2f, 3, 3))),
                Reason.WallMetAtASlant => (new(-1, 0, 0.1f), new(1.5f, 0, 0.1f), [], (new(0, 0, -3), new(0.2f, 3, 3))),
                Reason.PitInTheFloor => (new(-1, 0, 0), new(1.5f, 0, 0), [], null),
                _ => throw new ArgumentOutOfRangeException(nameof(reason)),
            };
            _known = Boxes(known);
            _live = Boxes(unknown is { } more ? [.. known, more] : known, reason == Reason.PitInTheFloor ? 0 : 8);
            _knownContext = ContactNavigationFixture.Context(_known);
            _context = ContactNavigationFixture.Context(_live);
            _capture = PhysicsNavBake.Capture(_knownContext, Columns(reason), _ => 0);
            _whole = _capture.BuildProfile(Tuning, default, new GroundProfileOptions { MaxDropMetres = 6 });
            _pieces = new PathWorldLoader(_whole).LoadAll();
            _body = new MoveState { Position = feet + Up, Grounded = true, SpeedScale = 1f };
            for (int tick = 0; tick < 15; tick++) _body = NpcGroundMovement.Hold(_body, PiecesWalk.Dt, Tuning, _context);
            Assert.Equal(feet.Y, _body.Position.Y - Up.Y, 2);

            static (Vector3, Vector3)? Crate(float from, float to) => (new(-0.5f, from, -0.5f), new(0.5f, to, 0.5f));
        }

        internal PiecesWalk Begin(bool overPieces, RouteApproachOptions options, bool run, PathFollowConfig? follow = null)
            => new(new MoveToRange(overPieces ? _pieces.Navigation : _whole, follow, options), _body, Tuning, Goal(aside: 0f), 0.25f, run, _context);

        internal ReachTarget Goal(float aside) => ReachTarget.Point(_goal + Up + new Vector3(0f, 0f, aside));

        internal PiecesWalk AtTheWall(PiecesWalk walk)
            => new(walk.Mover, walk.Body, Tuning, walk.Target, 0.25f, run: false, _context);

        internal PiecesWalk WithoutTheUnknown(PiecesWalk walk)
            => new(walk.Mover, walk.Body, Tuning, walk.Target, 0.25f, run: false, _knownContext);

        internal Vector3? WayBack(Vector3 feet) => _whole.Map.WayBack(feet);

        private static PhysicsNavBakeOptions Columns(Reason reason) => reason switch
        {
            Reason.WedgedOnAFrontLedge => new(-2f, -2f, 2f, 2f, 0.5f, 10, 14, Tuning.MaxSlopeRadians, 4096, 16384),
            Reason.Crease => new(-2f, -2f, 2f, 2f, 0.25f, 10, 14, Tuning.MaxSlopeRadians, 4096, 16384),
            _ => new(-2.125f, -2.125f, 1.875f, 1.875f, 0.25f, 10, 14, Tuning.MaxSlopeRadians, 4096, 16384),
        };

        /// <summary>Goes on for a while after the end, as a caller does that does not listen.</summary>
        internal Walked Walk(bool overPieces, bool goalMoves, RouteApproachOptions options, RangeMoveStatus end, bool run = false)
        {
            PiecesWalk walk = Begin(overPieces, options, run);
            int stands = 1, ended = 0, plans = 0;
            for (int tick = 1; tick <= 2 * GivesUp && ended == 0 || tick <= GivesUp; tick++)
            {
                if (goalMoves) walk.Target = ReachTarget.Point(_goal + Up - new Vector3(tick % 2 * 0.3f, 0f, 0f));
                Vector3 before = walk.Feet;
                plans += PlansIn(walk, out RangeMoveStatus status);
                if (Vector3.Distance(walk.Feet, before) > 0.001f) stands = tick + 1;
                if (status == end && ended == 0) ended = tick;
                Assert.True(status == end || status == RangeMoveStatus.Following, $"{status} on tick {tick} at {walk.Feet}.");
                if (end == RangeMoveStatus.InRange && ended > 0) break;
            }

            return new(ended, stands, plans, walk.Feet);
        }

        private static OrdinaryContactScene Boxes((Vector3 From, Vector3 To)[] boxes, float floorEnd = 8)
            => new(Tuning, (x, _) => x < floorEnd ? 0f : -5f, extent: new(new(-20, -10, -20), new(20, 12, 20), -5, 10), install: (world, builder) =>
            {
                ContactNavigationFixture.Box(world, builder, "floor", new(-8, -1, -8), new(floorEnd, 0, 8));
                for (int i = 0; i < boxes.Length; i++) ContactNavigationFixture.Box(world, builder, $"box{i}", boxes[i].From, boxes[i].To);
            });

        public void Dispose()
        {
            _pieces.Dispose();
            _capture.Dispose();
            _context.Dispose();
            _knownContext.Dispose();
            _live.Dispose();
            _known.Dispose();
        }
    }
}
