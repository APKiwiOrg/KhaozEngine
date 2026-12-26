using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D
{
    public sealed partial class Scene3D
    {
        internal Scene3D(IGpuDevice gd, GpuOutputDescription targetOutput, ShadowSettings? initialShadows = null, KhaozEngine.Diagnostics.ILogger? shadowReconfigureLogger = null, bool requestLitVisibility = false, RendererKind? renderer = null, bool keepNativeUploads = false)
        {
            RendererKind selected = RendererSelection.Resolve(renderer);
            if (selected == RendererKind.Managed)
                LitReceiverRequirements.RequireSupportedDevice(gd);
            _gd = gd;
            _requestLitVisibility = requestLitVisibility;
            using var construction = new ResourceConstruction(gd.WaitForIdle);
            if (selected == RendererKind.Native)
            {
                _nativeRenderer = construction.Own(new NativeSceneRenderer(gd, targetOutput, keepNativeUploads));
                LitReceiverRequirements.RequireSupportedDevice(gd);
                _nativeRenderer.RegisterPrograms();
            }
            var postShaders = selected == RendererKind.Managed ? construction.Own(PreparedPostShaders.Create(gd.Factory)) : null;
            _alphaCutoffLookup = AlphaCutoffFor;
            _shadowReconfigureLogger = shadowReconfigureLogger ?? KhaozEngine.Diagnostics.Log.For<Scene3D>();
            int retireCap = GpuRetireQueue.SealedBatchCapFor(gd);
            _retired = construction.OwnPrivateQueue(selected == RendererKind.Native
                ? GpuRetireQueue.CreateDeferred(gd, retireCap)
                : GpuRetireQueue.Create(gd, maxSealedBatches: retireCap));
            _uploads = _nativeRenderer is { } native ? new NativeSceneUploads(this, gd, native.Assets, _retired) : new ManagedSceneUploads(this, gd);
            _targetOutput = targetOutput;
            if (initialShadows != null) Post.Quality.Shadows = initialShadows;
            ShadowSettings shadow0 = Post.Quality.Shadows;
            EffectiveMaterialAnisotropy = ModelRenderer.ClampMaterialAnisotropy(Post.Quality.MaterialAnisotropy);
            if (_nativeRenderer is { } rendererOwner)
            {
                _nativeShadowLayout = new(ShadowMapRenderer.NormalizeResolution(shadow0.ShadowMapResolution),
                    ShadowMapRenderer.NormalizeCascadeCount(shadow0.ResolvedCascadeCount));
                rendererOwner.Assets.ApplyAnisotropy(EffectiveMaterialAnisotropy, _retired);
                shadow0.CommitAtlas();
                construction.Commit();
                return;
            }

            _res = construction.Own(new RenderResources(gd, Post.RenderWidth, Post.RenderHeight, Post.Hdr.Enabled, retired: _retired));
            _atmosphere = construction.Own(new AtmosphereRenderer(gd));
            _model = construction.Own(new ModelRenderer(gd, _res.ModelFB.Outputs,
                shadow0.ShadowMapResolution, shadow0.ResolvedCascadeCount, _retired, _atmosphere.Bindings, Post.Quality.MaterialAnisotropy));
            _post = construction.Own(new PixelPostProcess(gd, _res.PingAFB.Outputs, targetOutput, postShaders!));
            _post.BindTargets(_res);
            _lines = construction.Own(new LineRenderer(gd, targetOutput));
            _fills = construction.Own(new FillRenderer(gd, targetOutput));
            _billboards = construction.Own(new BillboardRenderer(gd, targetOutput, _atmosphere.Bindings));
            _transitions = construction.Own(new TransitionRenderer(gd, targetOutput, postShaders!));
            _transitions.BindTargets(_res);
            _texBillboards = construction.Own(new TexturedBillboardRenderer(gd, _res.ModelFB.Outputs, _retired, _atmosphere.Bindings));
            _beams = construction.Own(new BeamRenderer(gd, _res.ModelFB.Outputs, _retired, _atmosphere.Bindings));
            _trails = construction.Own(new TrailRenderer(gd, _res.ModelFB.Outputs, _retired, _atmosphere.Bindings));
            _decalRenderer = construction.Own(new Rendering.GroundDecalRenderer(gd, _res.ColorDepthFB.Outputs, _retired, _atmosphere.Bindings));
            _particleRenderer = construction.Own(new Rendering.ParticleRenderer(gd, _res.ColorDepthFB.Outputs, _retired, _atmosphere.Bindings));
            _distortionRenderer = construction.Own(new Rendering.DistortionRenderer(gd, _retired));
            _sky = construction.Own(new Rendering.SkyRenderer(gd, _res.ColorDepthFB.Outputs, _atmosphere.Bindings));
            _starfield = construction.Own(new Rendering.StarfieldRenderer(gd, _res.ColorDepthFB.Outputs));
            _water = construction.Own(CreateWaterRenderer(gd, _res.ColorDepthFB.Outputs, _model));
            _depthLines = construction.Own(new Rendering.DepthLineRenderer(gd, _res.ColorDepthFB.Outputs));
            _overlayMeshes = construction.Own(new Rendering.OverlayMeshRenderer(gd, _res.ModelFB.Outputs, _retired));
            _silhouettes = construction.Own(new Rendering.SilhouetteRenderer(gd, _res.ModelFB.Outputs, _retired));
            _targetOutlines = construction.Own(new Rendering.TargetOutlineRenderer(gd, targetOutput, _retired));
            postShaders!.Dispose();
            shadow0.CommitAtlas();
            construction.Commit();
        }
    }
}
