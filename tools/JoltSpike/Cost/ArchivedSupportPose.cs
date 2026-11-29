using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Physics.Jolt;

namespace JoltSpike.Cost;

internal sealed class ArchivedSupportPose(int count)
{
    private readonly Vector4[] _ends = new Vector4[count * 2];
    private Pose[] _previous = new Pose[count];
    private Pose[] _current = new Pose[count];
    private readonly ulong[] _tokens = new ulong[count];
    private bool _installed;

    internal void Capture(PinnedFallbackHost.Wearer wearer, JoltPhysicsWorld world)
    {
        (_current, _previous) = (_previous, _current);
        wearer.CopySupports(_ends);
        for (int i = 0; i < count; i++)
        {
            var start = _ends[2 * i];
            var end = _ends[2 * i + 1];
            var capsule = new ClothCapsule(new(start.X, start.Y, start.Z), new(end.X, end.Y, end.Z), start.W);
            var pose = CapeFixtureBinding.RigidPose(capsule);
            _current[i] = pose;
            if (_installed)
                continue;
            var shape = new CapsuleShape(capsule.Radius, Vector3.Distance(capsule.A, capsule.B));
            _tokens[i] = world.InstallClothSupport(shape, pose, (ulong)i + 1, .5f);
            _previous[i] = pose;
        }
        _installed = true;
    }

    internal void PoseSupports(JoltPhysicsWorld world, Span<WearableClothSupport> supports, float fraction)
    {
        for (int i = 0; i < count; i++)
        {
            var start = _previous[i];
            var end = _current[i];
            var pose = fraction == 1 ? end : new Pose(Vector3.Lerp(start.Position, end.Position, fraction),
                Quaternion.Slerp(start.Orientation, end.Orientation, fraction));
            supports[i] = world.ClothSupportAt(_tokens[i], pose);
        }
    }
}
