using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    readonly NativeMotionRowTracker _skinnedMotionRows = new();
    // The bone count of each row that leaves a pose, for a mesh that is unloaded after its draw.
    readonly List<int> _keyedSkinBones = new();
    NativeSkinStream? _packetSkins, _missedSkins, _missedSkinStream;
    List<Matrix4x4>? _missedBones;
    int _packetSkinCount, _deliveredSkinCount;

    internal (int Drawn, int Culled)? PreparedNativeSkins => _nativeRenderer?.PreparedSkins;

    void NotePacketMotion(in SkinnedInstanceDraw draw)
    {
        if (draw.Motion.IsNone || draw.ShadowOnly || !WritesPacket) return;
        int row = _skinnedInstances.Items.Count - 1;
        bool active = SubmissionTemporalActive;
        _skinnedMotionRows.Note(row, active);
        if (!active) return;
        CollectionsMarshal.SetCount(_keyedSkinBones, row + 1);
        _keyedSkinBones[row] = _skinnedMeshes[draw.Mesh.Index]!.InverseBind.Length;
    }

    // Copies the bones, because the scene drops them in the same Begin.
    void BeginPacketSkinMotion()
    {
        _missedSkins = null;
        using var queue = _skinnedInstances.Read();
        var rows = queue.Rows;
        if (_motionAtBegin && _skinnedMotionRows.HasActive && rows.Length != _deliveredSkinCount)
        {
            var bones = _missedBones ??= new();
            bones.Clear();
            var missed = _missedSkinStream ??= new();
            missed.Begin(bones);
            for (int i = _skinnedMotionRows.FirstActive; i < rows.Length; i++)
            {
                ref readonly var draw = ref rows[i];
                if (!LeavesSkinPose(i, in draw)) continue;
                var pose = CollectionsMarshal.AsSpan(_boneMatrices).Slice(i * SkinningMath.MaxBonesPerDraw, _keyedSkinBones[i]);
                missed.Add(in draw, bones.Count, pose.Length, mainPassCulled: false, skipMotionWrite: false);
                bones.AddRange(pose);
            }
            _missedSkins = missed;
        }
        _skinnedMotionRows.Clear();
        _keyedSkinBones.Clear();
        _packetSkinCount = _deliveredSkinCount = 0;
    }

    bool LeavesSkinPose(int row, in SkinnedSceneInstances.Instance draw) =>
        !draw.Motion.IsNone && !draw.ShadowOnly && _skinnedMotionRows.HasActive && !_skinnedMotionRows.Inactive.Contains(row);

    NativeSkinStream? CapturePacketSkins()
    {
        using var queue = _skinnedInstances.Read();
        var rows = queue.Rows;
        if (rows.IsEmpty) return null;
        var skins = _packetSkins ??= new();
        skins.Begin(_boneMatrices);
        FrustumPlanes frustum = FrustumCulling ? FrustumPlanes.Extract(_currentFrameView.AbsoluteViewProjection) : default;
        var inactive = TemporalActive || _skinnedMotionRows.HasActive ? _skinnedMotionRows.Inactive : default;
        for (int i = 0; i < rows.Length; i++)
        {
            ref readonly var draw = ref rows[i];
            if (!_skinnedSlots.IsValid(draw.Mesh.Index, draw.Mesh.Generation) ||
                _skinnedMeshes[draw.Mesh.Index] is not { } mesh)
            {
                // The next frame reads the pose of a keyed draw whether its mesh is still loaded or not.
                if (LeavesSkinPose(i, in draw))
                    skins.Add(in draw, i * SkinningMath.MaxBonesPerDraw, _keyedSkinBones[i], mainPassCulled: false,
                        skipMotionWrite: false);
                continue;
            }
            _nativeRenderer?.Assets.SyncSkinBounds(draw.Mesh, in mesh.Bounds);
            var (visible, _) = ClassifySkinnedVisibility(in mesh.Bounds, in draw.World, FrustumCulling, in frustum,
                shadowActive: false, default);
            skins.Add(in draw, i * SkinningMath.MaxBonesPerDraw, mesh.InverseBind.Length,
                mainPassCulled: !visible && !draw.ShadowOnly,
                skipMotionWrite: !draw.Motion.IsNone && !draw.ShadowOnly && inactive.Contains(i));
        }
        return skins.RowCount == 0 ? null : skins;
    }
}
