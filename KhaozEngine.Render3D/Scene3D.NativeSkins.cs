using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    readonly NativeMotionRowTracker _skinnedMotionRows = new();
    NativeSkinStream? _packetSkins;

    internal (int Drawn, int Culled)? PreparedNativeSkins => _nativeRenderer?.PreparedSkins;

    void NotePacketMotion(in SkinnedInstanceDraw draw)
    {
        if (!draw.Motion.IsNone && !draw.ShadowOnly && WritesPacket)
            _skinnedMotionRows.Note(_skinnedInstances.Items.Count - 1, SubmissionTemporalActive);
    }

    NativeSkinStream? CapturePacketSkins()
    {
        var items = _skinnedInstances.Items;
        if (items.Count == 0) return null;
        var skins = _packetSkins ??= new();
        skins.Begin(_boneMatrices, !UseGpuSkinning);
        FrustumPlanes frustum = FrustumCulling ? FrustumPlanes.Extract(_currentFrameView.AbsoluteViewProjection) : default;
        var inactive = TemporalActive || _skinnedMotionRows.HasActive ? _skinnedMotionRows.Inactive : default;
        for (int i = 0; i < items.Count; i++)
        {
            var draw = items[i];
            if (!_skinnedSlots.IsValid(draw.Mesh.Index, draw.Mesh.Generation) ||
                _skinnedMeshes[draw.Mesh.Index] is not { } mesh) continue;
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
