using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>Bodies at the upper end of a ramp, in columns so wide that their middle lies more than a step below the rim.</summary>
public sealed class RampWayBackTests
{
    private static readonly MoveTuning Tuning = ContactDropFixture.Tuning;
    private static readonly Vector3 Up = new(0f, Tuning.CapsuleHalfHeight, 0f);

    // Columns of a metre join no two stands of this ramp, so that body only goes to the first one.
    [Theory]
    [InlineData(30f, 2f, 1f, 0.3f, -0.09f, -0.5f, -0.8f)]
    [InlineData(40f, 0.7f, 0.5f, 0.46875f, -0.06f, -0.11f, -0.42f)]
    public void ABodyAtTheRimOfARampGoesBackDownIt(float degrees, float high, float cell, float within, float x, float z, float goal)
    {
        using var scene = new Scene(degrees, high, cell, within, null);
        MoveState body = scene.Held(new(x, high + x * scene.Slope + 0.05f, z));
        foreach (GroundNavigation map in scene.Maps)
        {
            Vector3 start = body.Position - Up;
            Vector3 stand = Assert.NotNull(map.Map.WayBack(start));
            Assert.True(start.Y - stand.Y > Tuning.StepHeight, "The stand lies no more than a step below.");
            PiecesWalk walk = scene.Walk(map, body, goal);
            RangeMoveStatus status = walk.Go(300)[^1].Status;
            Assert.True(status == RangeMoveStatus.InRange, FormattableString.Invariant($"From {start} it ends {status} at {walk.Feet}."));
        }
    }

    [Fact]
    public void ABodyOnACrateOnARampHearsThatItHasNoWayBack()
    {
        using var scene = new Scene(30f, 2f, 1f, 0.3f, (new(-2.1f, 0f, -0.5f), new(-1.1f, 1.9f, 0.5f)));
        MoveState body = scene.Held(new(-1.6f, 1.95f, 0f));
        foreach (GroundNavigation map in scene.Maps)
        {
            PiecesWalk walk = scene.Walk(map, body, -0.9f * scene.Length);
            int plans = 0;
            NavPath? last = null;
            var status = RangeMoveStatus.Following;
            for (int tick = 0; tick < 300 && status == RangeMoveStatus.Following; tick++)
            {
                status = walk.Tick().Status;
                if (walk.Mover.ActivePathForTests is not { } path || ReferenceEquals(path, last)) continue;
                last = path;
                plans++;
            }

            Assert.True(status == RangeMoveStatus.Unreachable && plans <= 2, FormattableString.Invariant($"It ends {status} at {walk.Feet} with {plans} plans."));
        }
    }

    private sealed class Scene : IDisposable
    {
        private readonly OrdinaryContactScene _known, _live;
        private readonly GroundMoveContext _knownContext, _context;
        private readonly PhysicsNavBake _capture;
        private readonly PathWorldLoader _pieces;

        internal Scene(float degrees, float high, float cell, float within, (Vector3 From, Vector3 To)? crate)
        {
            float angle = degrees * MathF.PI / 180f, half = cell * MathF.Max(4f, MathF.Ceiling(2.5f / cell)), from = -half - within * cell;
            Slope = MathF.Tan(angle);
            Length = high / Slope;
            _known = Ramp(angle, high, null);
            _live = Ramp(angle, high, crate);
            _knownContext = ContactNavigationFixture.Context(_known);
            _context = ContactNavigationFixture.Context(_live);
            _capture = PhysicsNavBake.Capture(_knownContext, new(from, from, from + 2f * half, from + 2f * half, cell, 9, 12, Tuning.MaxSlopeRadians, 1024, 4096), _ => 0);
            GroundNavigation whole = _capture.BuildProfile(Tuning, default, new GroundProfileOptions());
            _pieces = new PathWorldLoader(whole).LoadAll();
            Maps = [whole, _pieces.Navigation];
        }

        internal float Slope { get; }

        internal float Length { get; }

        internal GroundNavigation[] Maps { get; }

        internal MoveState Held(Vector3 feet)
        {
            var body = new MoveState { Position = feet + Up, Grounded = true, SpeedScale = 1f };
            for (int tick = 0; tick < 20; tick++) body = NpcGroundMovement.Hold(body, PiecesWalk.Dt, Tuning, _context);
            Assert.True(body.Grounded && MathF.Abs(body.Position.Y - Up.Y - feet.Y) < 0.1f, "The controller does not hold the body there.");
            return body;
        }

        internal PiecesWalk Walk(GroundNavigation map, MoveState body, float x)
        {
            var stands = new List<Vector3>();
            map.FindStands(new(x, (Length + x) * Slope, -0.5f), 1f, stands);
            Vector3 goal = stands.Where(stand => MathF.Abs(stand.Y - (Length + stand.X) * Slope) < 0.35f).MinBy(stand => Vector2.Distance(new(stand.X, stand.Z), new(x, -0.5f)));
            return new(new MoveToRange(map), body, Tuning, ReachTarget.Point(goal + Up), 0.3f, run: false, _context);
        }

        private OrdinaryContactScene Ramp(float angle, float high, (Vector3 From, Vector3 To)? crate)
            => new(Tuning, (x, _) => x <= 0f && x >= -Length ? high + x * Slope : 0f, extent: new(new(-20, -10, -20), new(20, 12, 20), 0, 10), install: (world, builder) =>
            {
                const float thick = 0.05f;
                ContactNavigationFixture.Box(world, builder, "floor", new(-12, -1, -12), new(12, 0, 12));
                if (crate is { } box) ContactNavigationFixture.Box(world, builder, "crate", box.From, box.To);
                Quaternion turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle);
                Vector3 middle = new Vector3(-Length / 2f, high / 2f, 0f) - Vector3.Transform(new Vector3(0f, thick, 0f), turn), reach = new(Length, high + 1f, 8.5f);
                StaticHandle handle = world.AddStatic(new BoxShape(new Vector3(Length / MathF.Cos(angle) / 2f, thick, 8f)), new Pose(middle, turn));
                builder.Add(handle, 0, int.MaxValue, new("world", "ramp"), middle - reach, middle + reach);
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
