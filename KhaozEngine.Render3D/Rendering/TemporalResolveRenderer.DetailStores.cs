using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Render3D.Internal.FragmentPassResources;

namespace KhaozEngine.Render3D.Rendering;

/// <summary>Where a Fine frame records its previous depth and visibility stores.</summary>
internal enum TemporalDetailStores
{
    /// <summary>The validity pass writes both at matching grids, else the depth draw also writes visibility.</summary>
    Folded,

    /// <summary>A separate depth draw and a visibility copy, kept only for the exactness oracle's frozen programs.</summary>
    SeparateForTests,
}

/// <summary>A Fine frame's previous depth and visibility stores, folded into draws the frame already records.</summary>
internal sealed partial class TemporalResolveRenderer
{
    readonly TemporalDetailStores _detailStores;
    readonly IGpuFramebuffer?[] _detailStoreTargets = new IGpuFramebuffer?[2];
    IGpuResourceLayout? _visibilityStoreLayout;
    IGpuShaderSet? _visibilityStoreShaders;
    IGpuPipeline? _visibilityStorePipeline;
    IGpuResourceSet? _visibilityStoreSet;
    Exception? _detailStoreFailure;

    /// <summary>Whether the last <see cref="Run"/> stored previous depth from the validity pass instead of a depth draw.</summary>
    internal bool LastRunFoldedDepthStore { get; private set; }

    bool FoldsDetailStores(TemporalHistory history) => history.DetailStore is not null
        && _detailStores == TemporalDetailStores.Folded;

    // The validity pass is display-sized and both stores internal-sized, so only matching grids can share its targets.
    bool ValidityWritesStores(TemporalHistory history) => FoldsDetailStores(history)
        && history.InternalWidth == history.DisplayWidth && history.InternalHeight == history.DisplayHeight;

    /// <summary>The optional store creation failure of the last BindInputs, cleared on read. The scene drops Fine for it.</summary>
    internal Exception? TakeDetailStoreFailure()
    {
        Exception? failure = _detailStoreFailure;
        _detailStoreFailure = null;
        return failure;
    }

    // The targets name the visibility history, which BindInputs allocates after the Fine seam, so a refusal is returned.
    Exception? TryBindDetailStores(in TemporalResolveInputs inputs, TemporalHistory history, IGpuTexture visibility,
        GpuRetireQueue? retired)
    {
        try
        {
            BindDetailStores(inputs, history, visibility);
            return null;
        }
        catch (Exception failure) when (TemporalDetailStore.CanFallbackFromCreationFailure(failure))
        {
            ReleaseDetailStoresOnFallback(retired);
            return failure;
        }
    }

    // Built with the resolve sets and freed with them, since the targets name the visibility history.
    void BindDetailStores(in TemporalResolveInputs inputs, TemporalHistory history, IGpuTexture visibility)
    {
        if (!FoldsDetailStores(history)) return;
        IGpuResourceFactory f = _gd.Factory;
        TemporalDetailStore detail = history.DetailStore!;
        if (!detail.WritesStores)
            _visibilityStoreSet = f.CreateResourceSet(new GpuResourceSetDescription(_visibilityStoreLayout!,
                inputs.SceneDepth, inputs.Motion, _clampSampler, _storeBuffer, visibility));
        for (int write = 0; write < 2; write++)
            _detailStoreTargets[write] = detail.WritesStores
                ? detail.CreateStoringTarget(history.PreviousDepth(write), VisibilityHistory.Texture(write))
                : f.CreateFramebuffer(null, history.PreviousDepth(write), VisibilityHistory.Texture(write));
    }

    void EnsureVisibilityStore()
    {
        if (_visibilityStorePipeline is not null) return;
        IGpuResourceFactory f = _gd.Factory;
        var layout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
            T("SceneDepth"), T("MotionTex"), S("Samp"), U("DepthStore"), T("KeyShadowVisibility")));
        IGpuShaderSet? shaders = null;
        try
        {
            shaders = f.CreateShadersFromSpirv(ShaderSources.FullscreenVert,
                FragmentSource(ShaderSources.TemporalDepthVisibilityStoreFrag));
            var pipeline = Fullscreen(f, shaders, layout,
                new GpuOutputDescription(null, TemporalFormats.PreviousDepth, ShadowVisibilityTargets.Format));
            _visibilityStoreLayout = layout;
            _visibilityStoreShaders = shaders;
            _visibilityStorePipeline = pipeline;
        }
        catch
        {
            shaders?.Dispose();
            layout.Dispose();
            throw;
        }
    }

    void RunFoldedDetail(IGpuCommandList cl, IGpuResourceSet set, TemporalHistory history, TemporalDetailStore detail)
    {
        int write = history.WriteIndex;
        IGpuFramebuffer target = _detailStoreTargets[write]
            ?? throw new InvalidOperationException("TemporalResolveRenderer.Run was called before BindInputs.");
        LastRunFoldedDepthStore = detail.WritesStores;
        detail.Resolve(cl, set, write, Profiling, detail.WritesStores ? target : null);
        using (Profiling?.Pass(cl, "temporal.depth-store", 0, executed: !detail.WritesStores) ?? default)
        {
            if (detail.WritesStores) return;
            cl.SetFramebuffer(target);
            cl.SetPipeline(_visibilityStorePipeline!);
            cl.SetGraphicsResourceSet(0, _visibilityStoreSet!);
            cl.Draw(3);
        }
    }

    string[] DetailEntryFragments(TemporalHistory history, TemporalResolvePrecision precision, string detailResolve)
    {
        string resolve = TemporalVisibilityGatherPolicy.ForBackend(detailResolve, _gd.Backend);
        if (ValidityWritesStores(history))
            return [TemporalVisibilityGatherPolicy.ForBackend(ShaderSources.TemporalDetailClassifyStoreFragment(precision),
                _gd.Backend), resolve];
        return [TemporalVisibilityGatherPolicy.ForBackend(ShaderSources.TemporalDetailClassifyFragment(precision), _gd.Backend),
            resolve, FoldsDetailStores(history) ? ShaderSources.TemporalDepthVisibilityStoreFrag : ShaderSources.TemporalDepthStoreFrag];
    }

    void FreeDetailStores(GpuRetireQueue? retired)
    {
        for (int i = 0; i < 2; i++) Free(ref _detailStoreTargets[i], retired);
        Free(ref _visibilityStoreSet, retired);
    }

    internal void ReleaseDetailStoresOnFallback(GpuRetireQueue? retired)
    {
        FreeDetailStores(retired);
        FreeVisibilityStoreProgram(retired);
    }

    void FreeVisibilityStoreProgram(GpuRetireQueue? retired)
    {
        Free(ref _visibilityStorePipeline, retired);
        Free(ref _visibilityStoreShaders, retired);
        Free(ref _visibilityStoreLayout, retired);
    }
}
