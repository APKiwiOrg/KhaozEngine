using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    // A refused publication takes the slot back, so the failed load leaves nothing.
    SkinnedMeshHandle PublishNativeSkin(int previousSlotCount, SkinnedMeshHandle handle, in SurfaceMaps maps)
    {
        if (_nativeRenderer is not { } native) return handle;
        SkinnedMeshEntry entry = _skinnedMeshes[handle.Index]!;
        try
        {
            native.Assets.PublishSkin(handle, entry.Source, in entry.Bounds, in maps, entry.AlphaCutoff, _retired);
            return handle;
        }
        catch { ForgetSkinnedSlot(handle, previousSlotCount); throw; }
    }

    SkinnedMeshHandle PublishNativeSkinView(int previousSlotCount, SkinnedMeshHandle handle, SkinnedMeshHandle source)
    {
        if (_nativeRenderer is not { } native) return handle;
        SkinnedMeshEntry view = _skinnedMeshes[handle.Index]!;
        try
        {
            native.Assets.PublishSkinView(handle, source, view.Source, in view.Bounds, view.ViewDisplacement.HasValue);
            return handle;
        }
        catch { ForgetSkinnedSlot(handle, previousSlotCount); throw; }
    }

    void ForgetSkinnedSlot(SkinnedMeshHandle handle, int previousSlotCount)
    {
        _skinnedMeshes[handle.Index] = null;
        _skinnedCpuVerts[handle.Index] = null;
        _skinnedSlots.CancelUnpublished(handle.Index, previousSlotCount);
    }
}
