using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    // The load's own refusal is what propagates, so a release that fails beside it is dropped.
    void MirrorSplatMaterial(NativeSceneAssets assets, int slot, SplatMaterialEntry managed, in GroundSource source)
    {
        try { assets.LoadGround(new(slot, Splat: true), in source, _retired); }
        catch
        {
            managed.Dispose(new ResourceDisposal());
            throw;
        }
    }

    byte[] ReadNativeSplatAlbedo(NativeSceneAssets assets, int slot, int mipLevel, int arrayLayer, byte[] pixels)
    {
        // Native submits a list of its own, which the register of open recordings does not see.
        if (GpuRecording.OpenOwner(_gd) is { } owner)
            throw new GpuNestedRecordingException(GpuNestedRecordingRefusal.RecordingAlreadyOpen,
                GpuNestedRecordingException.BuildMessage(owner, "Scene3D.DebugReadSplatAlbedoMip"))
            { Owner = owner, Attempted = "Scene3D.DebugReadSplatAlbedoMip" };
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(arrayLayer, SplatMaterialConfig.LayerCount);
        assets.ReadGroundAlbedo(new(slot, Splat: true), mipLevel, arrayLayer, pixels);
        return pixels;
    }
}
