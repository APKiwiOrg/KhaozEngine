using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Render3D.Internal.FragmentPassResources;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class TemporalResolveRenderer
{
    /// <summary>Try creating the optional Fine pass before binding ordinary resolve inputs.</summary>
    internal Exception? TryBindDetail(TemporalHistory history, GpuRetireQueue? retired)
    {
        try { BindDetail(history, retired); return null; }
        catch (Exception failure) when (TemporalDetailStore.CanFallbackFromCreationFailure(failure))
        {
            return failure;
        }
    }

    void BindDetail(TemporalHistory history, GpuRetireQueue? retired)
    {
        if (history.DetailStore is not { } detail) return;
        IGpuResourceLayout? candidate = null;
        try
        {
            var layout = _detailLayout ?? (candidate = _gd.Factory.CreateResourceLayout(
                new GpuResourceLayoutDescription(T("DetailColor"), T("DetailClassification"))));
            detail.BindResolve(history, _resolveLayout, layout, _programs, retired, ValidityWritesStores(history));
            _detailLayout = layout;
        }
        catch
        {
            ResourceRetirement.Free(candidate, retired);
            throw;
        }
        if (FoldsDetailStores(history) && !detail.WritesStores) EnsureVisibilityStore();
    }
}
