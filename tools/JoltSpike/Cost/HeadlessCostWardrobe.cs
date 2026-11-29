using System;
using System.Numerics;
using KhaozEngine.Attachments;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Physics.Jolt;

namespace JoltSpike.Cost;

internal sealed class HeadlessCostWardrobe(CapeFallback cape, ChainRig lower, ClothFixtureCase fixture)
{
    private readonly ChainSimulation _cape = new(cape.Rig, 2);
    private readonly ChainSimulation _lower = new(lower, 2);
    private readonly Matrix4x4[] _anchor = new Matrix4x4[1];
    private readonly ColliderCapsule[] _supports = new ColliderCapsule[2];
    private readonly Matrix4x4[] _guides = new Matrix4x4[cape.Rig.JointCount];
    private readonly Matrix4x4[] _palette = cape.Skin.CreatePalette();
    private readonly Vector3[] _fallback = new Vector3[cape.Skin.VertexCount];
    private readonly HeadlessSurfaceDraw _draw = new(fixture.Surface);

    internal ReadOnlyMemory<Vector3> Fallback => _fallback;

    internal (int LowerJoints, int PackedVertices) Prepare(in ClothPose pose, Vector3 position, float dt,
        MotionLevel level, bool garmentUsesCloth)
    {
        _supports[0] = PrepareCapsule(pose.Lip, position);
        _supports[1] = PrepareCapsule(pose.Recess, position);
        var wearer = pose.Wearer * Matrix4x4.CreateTranslation(position);
        var chest = cape.Skin.ChestBind * pose.Chest * wearer;
        var support = cape.Skin.SupportBind * Matrix4x4.CreateTranslation(-fixture.Motion.Ticks[0].Support.Translation) *
            pose.Support * wearer;
        using (ClothPhaseTrace.Enter(ClothPhase.Material))
        {
            _anchor[0] = support;
            _lower.Step(_anchor, _supports, wearer, dt, level);
            _anchor[0] = chest;
            _cape.Step(_anchor, _supports, wearer, dt, level);
        }
        _cape.ComposeJointWorlds(_anchor, _guides);
        cape.Skin.Skin(chest, support, _guides, _palette, _fallback);
        Verify(_lower);
        return (_lower.JointsFromAnchor.Length, garmentUsesCloth ? 0 : _draw.Prepare(_fallback));
    }

    internal static ChainRig BuildLowerRig()
    {
        const float length = .08f;
        var settings = new ChainSettings(8f, 5f, 1f, .2f, 1.2f, .01f);
        var segment = new ChainJointRest(-length * Vector3.UnitY, Quaternion.Identity, Vector3.One);
        var chains = new ChainRigChain[4];
        for (int i = 0; i < chains.Length; i++)
        {
            var root = new ChainJointRest(new(-.14f + i * .12f, -.17f, -.23f), Quaternion.Identity, Vector3.One);
            chains[i] = new(0, [root, segment, segment], segment.Translation, settings) { Layer = AttachmentLayer.Armour };
        }
        return new(1, chains, []);
    }

    private static ColliderCapsule PrepareCapsule(in ClothCapsule capsule, Vector3 offset) =>
        new(capsule.A + offset, capsule.B + offset, capsule.Radius);

    private static void Verify(ChainSimulation motion)
    {
        foreach (Matrix4x4 joint in motion.JointsFromAnchor)
            if (!float.IsFinite(joint.M13 + joint.M22 + joint.M41 + joint.M42 + joint.M43))
                throw new InvalidOperationException("The frozen wardrobe produced a nonfinite joint.");
    }
}
