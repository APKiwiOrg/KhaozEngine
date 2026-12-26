using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D;

/// <summary>Applies <see cref="RenderQuality.MaterialAnisotropy"/> at the frame boundary.</summary>
public sealed partial class Scene3D
{
    /// <summary>The material sampler setting in use after the last frame boundary.</summary>
    public int EffectiveMaterialAnisotropy { get; private set; }

    /// <summary>The current sampler replacement refusal, cleared when the request changes.</summary>
    public Exception? MaterialAnisotropyFailure { get; private set; }

    int _failedMaterialAnisotropy;

    void ApplyMaterialAnisotropy()
    {
        int requested = ModelRenderer.ClampMaterialAnisotropy(Post.Quality.MaterialAnisotropy);
        if (requested == _failedMaterialAnisotropy) return;
        _failedMaterialAnisotropy = 0;
        MaterialAnisotropyFailure = null;
        if (requested == EffectiveMaterialAnisotropy) return;

        try
        {
            if (_model is { } model)
            {
                var liveSets = new List<IGpuResourceSet>();
                CollectLiveMaterialSets(liveSets);
                MaterialAnisotropyFailure = model.ReplaceMaterialSampler(requested, liveSets, CommitMaterialSets,
                    PublishMaterialSampler);
            }
            else PublishMaterialSampler(requested);
        }
        catch (NativeRendererException failure) when (CanRetainSampler(failure))
        {
            MaterialAnisotropyFailure = failure;
        }
        if (MaterialAnisotropyFailure is null)
        {
            EffectiveMaterialAnisotropy = requested;
            return;
        }

        _failedMaterialAnisotropy = requested;
        _shadowReconfigureLogger.Error(
            $"Material anisotropy {requested} could not be applied. Retaining {EffectiveMaterialAnisotropy}.",
            MaterialAnisotropyFailure);
    }

    void PublishMaterialSampler(int requested) => _nativeRenderer?.Assets.ApplyAnisotropy(requested, _retired);

    static bool CanRetainSampler(NativeRendererException failure) =>
        failure.Reason is NativeRendererRefusal.AssetHostAllocation or NativeRendererRefusal.OutOfMemory ||
        failure.Reason == NativeRendererRefusal.AssetGpuFailure && failure.AssetGpuReason is
            (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_NONE or
            (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DRIVER or
            (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DESCRIPTOR_POOL or
            (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DESCRIPTOR_ALLOCATE;
}
