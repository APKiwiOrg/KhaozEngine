using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.NetWorld;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using KhaozEngine.Tests.WaterPrismCensus;
using KhaozEngine.TileWorld.Physics;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Physics.Fixtures;

internal sealed class ContactQueryCostPlatformProbe : IDisposable
{
    private const float PlatformTop = 0.125f;
    private readonly IPhysicsWorld _world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
    private readonly TileColliderRegistration _installed;
    private readonly PlayerMoveSimulator _simulator;

    internal ContactQueryCostPlatformProbe(WaterPrismScenario dry)
    {
        TileColliderRegistration? installed = null;
        try
        {
            var colliders = dry.Colliders;
            installed = colliders.AddTo(_world);
            string worldId = colliders.MovementWorldId;
            var builder = installed.CreateMovementRegistrationBuilder(worldId,
                new(new(63, -120, -321), new(129, 20, -191), -101, 10));
            for (int i = 0; i < 12; i++)
                foreach (float side in new[] { -1f, 1f })
                    _world.AddStatic(new BoxShape(new(0.2f, 0.5f, 0.2f)),
                        Pose.At(new(108 + i * 0.6f, 0.5f, -234.5f + side * 0.75f)));

            Vector3 half = new(4, 0.125f, 1);
            Vector3 center = new(111, PlatformTop - half.Y, -234.5f);
            var support = _world.AddStatic(new BoxShape(half), Pose.At(center));
            builder.Add(support, 0, int.MaxValue, new(worldId, "cost-platform"), center - half, center + half);

            OrdinaryMovementRegistration registration;
            using (var lease = ((IPhysicsQueryLeaseSource)_world).AcquireQueryReadLease()) registration = builder.Build(lease);
            _simulator = new(colliders.MovementGroundHeight, WaterPrismScenario.Tuning, colliders.MovementGroundNormal,
                null, _world, colliders.Medium.MediumDelegate, SamplerSpace.World, null, dry.Field, registration,
                MovementBoundary.Rectangle(65, -319, 127, -193));
            _installed = installed;
            PlayerMoveState basis = dry.Basis;
            basis.Move.Position.Y = PlatformTop + WaterPrismScenario.Tuning.CapsuleHalfHeight;
            Basis = basis;
        }
        catch
        {
            try { installed?.Dispose(); }
            finally { _world.Dispose(); }
            throw;
        }
    }

    internal PlayerMoveState Basis { get; }

    internal PlayerMoveState Step(PlayerMoveState state, MoveCommand command)
    {
        using var read = _simulator.BeginExplicitRead(state);
        var next = _simulator.Step(state, command, WaterPrismScenario.Dt);
        Assert.Equal(MovementStepOutcome.Advanced, _simulator.LastExplicitOutcome);
        return next;
    }

    public void Dispose()
    {
        _simulator.Dispose();
        _installed.Dispose();
        _world.Dispose();
    }
}
