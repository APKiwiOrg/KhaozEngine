using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using Xunit;

namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>One tick of a walk, with the bits of its place.</summary>
internal readonly record struct WalkTick(RangeMoveStatus Status, Vector2 Direction, Vector3 Position, Vector2 Velocity);

/// <summary>Walks one body with one mover, tick by tick.</summary>
internal sealed class PiecesWalk(MoveToRange mover, MoveState body, MoveTuning tuning, ReachTarget target, float range,
    bool run, GroundMoveContext context)
{
    internal const float Dt = 1f / 30f;

    internal MoveToRange Mover => mover;

    internal MoveState Body { get; set; } = body;

    internal ReachTarget Target { get; set; } = target;

    internal Vector3 Feet => Body.Position - new Vector3(0f, tuning.CapsuleHalfHeight, 0f);

    internal WalkTick Tick()
    {
        RangeSteering steering = Steer();
        Body = steering.Status is RangeMoveStatus.Following or RangeMoveStatus.Dropping
            ? NpcGroundMovement.Step(Body, steering, run, Dt, tuning, context)
            : NpcGroundMovement.Hold(Body, Dt, tuning, context);
        return new(steering.Status, steering.WorldDirection, Body.Position, Body.HorizontalVelocity);
    }

    /// <summary>What the mover says of the next tick, before the body moves.</summary>
    internal RangeSteering Steer() => mover.Tick(Body, tuning, Target, range, run, Dt, context);

    /// <summary>Walks until the mover is in range, or for a number of ticks.</summary>
    internal List<WalkTick> Go(int ticks, Action<int>? before = null)
    {
        var walked = new List<WalkTick>();
        for (int tick = 0; tick < ticks; tick++)
        {
            before?.Invoke(tick);
            walked.Add(Tick());
            if (walked[^1].Status == RangeMoveStatus.InRange) break;
        }
        return walked;
    }

    /// <summary>Checks the status and preserves both signs of zero when comparing movement.</summary>
    internal static void Same(List<WalkTick> expected, List<WalkTick> actual)
    {
        for (int tick = 0; tick < Math.Min(expected.Count, actual.Count); tick++)
        {
            WalkTick a = expected[tick], b = actual[tick];
            Assert.True(a.Status == b.Status
                && Bits(a.Direction) == Bits(b.Direction)
                && Bits(a.Velocity) == Bits(b.Velocity)
                && Bits(new(a.Position.X, a.Position.Z)) == Bits(new(b.Position.X, b.Position.Z))
                && BitConverter.SingleToInt32Bits(a.Position.Y) == BitConverter.SingleToInt32Bits(b.Position.Y),
                $"Tick {tick}: {a} against {b}");
        }
        Assert.Equal(expected.Count, actual.Count);

        static (int X, int Y) Bits(Vector2 v)
            => (BitConverter.SingleToInt32Bits(v.X), BitConverter.SingleToInt32Bits(v.Y));
    }
}
