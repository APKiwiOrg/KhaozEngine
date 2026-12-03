using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;

namespace KhaozEngine.Tools.PhysicsTrace;

internal static class FixtureRunner
{
    internal static TraceFile Run(IReadOnlyList<PhysicsFixtureOp> operations, JoltWorkerMode workers,
        ulong? restoreTick = null, Func<byte[], JoltPhysicsWorld>? restoreCheckpoint = null)
    {
        if (restoreTick == 0)
            throw new ArgumentOutOfRangeException(nameof(restoreTick));

        JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { WorkerMode = workers });
        var statics = new Dictionary<uint, StaticHandle>();
        var dynamics = new Dictionary<uint, DynamicBodyHandle>();
        var joints = new Dictionary<uint, ConstraintHandle>();
        var queries = new List<khaoz_query_result>();
        var ticks = new List<PhysicsTickRecord>();
        bool restored = false;
        try
        {
            foreach (var operation in operations)
            {
                switch (operation)
                {
                    case InstallBody body:
                        Install(body);
                        break;
                    case InstallHull hull:
                        statics.Add(hull.Id, world.AddStatic(new ConvexHullShape(hull.Vertices), Pose.At(hull.Position)));
                        break;
                    case EvictStatic evict:
                        world.RemoveStatic(statics[evict.Id]);
                        statics.Remove(evict.Id);
                        break;
                    case RemoveDynamic remove:
                        world.RemoveDynamic(dynamics[remove.Id]);
                        dynamics.Remove(remove.Id);
                        break;
                    case SetVelocity command:
                        world.SetDynamicVelocity(dynamics[command.Id], command.Velocity, Vector3.Zero);
                        break;
                    case InstallHinge hinge:
                        var desc = ConstraintDescription.HingeJoint(ConstraintAttachment.OnBody(dynamics[hinge.Body]),
                            ConstraintAttachment.AtWorld(hinge.Anchor), Vector3.Zero, Vector3.Zero,
                            Vector3.UnitZ, Vector3.UnitZ).WithHingeMotor(hinge.Target);
                        joints.Add(hinge.Id, world.AddConstraint(desc));
                        break;
                    case Retarget target:
                        world.SetConstraintTarget(joints[target.Id], target.Target);
                        break;
                    case ReplaceMaterial change:
                        var material = new PhysicsMaterial(change.Friction, change.Restitution);
                        if (statics.TryGetValue(change.Id, out var stationary))
                            world.SetBodyMaterial(stationary, material);
                        else
                            world.SetBodyMaterial(dynamics[change.Id], material);
                        break;
                    case Rebase rebase:
                        world.Rebase(rebase.Origin);
                        break;
                    case Ray ray:
                        queries.Add(world.ReadFixtureQuery(Query(khaoz_query_kind.KHAOZ_QUERY_RAY, ray.Start, ray.Axis, ray.Range)));
                        break;
                    case Sweep sweep:
                        var request = Query(khaoz_query_kind.KHAOZ_QUERY_CAPSULE_SWEEP, sweep.Start, sweep.Axis, sweep.Range);
                        request.radius = sweep.Radius;
                        request.length = sweep.Length;
                        queries.Add(world.ReadFixtureQuery(request));
                        break;
                    case Advance advance:
                        world.Step(advance.Dt);
                        break;
                    case Sample:
                        if (world.CompletedTick != (ulong)ticks.Count + 1)
                            throw new InvalidDataException("Each fixture step requires a single sample.");
                        if (world.CompletedTick == restoreTick)
                        {
                            var checkpoint = world.ReadCheckpoint();
                            var fresh = restoreCheckpoint is null ? JoltPhysicsWorld.Restore(checkpoint) : restoreCheckpoint(checkpoint);
                            world.Dispose();
                            world = fresh;
                            restored = true;
                        }
                        ticks.Add(CanonicalTickFields.Capture(world, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(queries)));
                        queries.Clear();
                        break;
                    default:
                        throw new InvalidDataException("The fixture operation is unsupported.");
                }
            }

            if (restoreTick is { } tick && (!restored || ticks[^1].Tick == tick))
                throw new InvalidDataException("The restore point must precede a later tick in the fixture.");
            return new TraceFile(ticks.ToArray(), restored ? restoreTick : null);
        }
        finally
        {
            world.Dispose();
        }

        void Install(InstallBody body)
        {
            PhysicsShape shape = body.Geometry switch
            {
                1 => new BoxShape(body.Dimensions * 0.5f),
                _ => throw new InvalidDataException("Unknown fixture geometry identity."),
            };
            var pose = Pose.At(body.Position);
            if (body.Mass < 0)
                statics.Add(body.Id, world.AddStatic(shape, pose));
            else
                dynamics.Add(body.Id, world.AddDynamic(shape, pose, new DynamicBodyDescription(body.Mass)
                {
                    SleepThreshold = body.SleepThreshold,
                }));
        }
    }

    private static khaoz_query Query(khaoz_query_kind kind, Vector3 start, Vector3 axis, float range) => new()
    {
        kind = (uint)kind,
        pose = PhysicsBatch.Pose(Pose.At(start)),
        direction = PhysicsBatch.Vector(axis),
        max_distance = range,
    };
}
