using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D
{
    public sealed partial class Scene3D
    {
        internal Scene3D(IGpuDevice gd, GpuOutputDescription targetOutput, ShadowSettings? initialShadows = null, KhaozEngine.Diagnostics.ILogger? shadowReconfigureLogger = null, bool requestLitVisibility = false)
        {
            _gd = LitReceiverRequirements.RequireSupportedDevice(gd); _requestLitVisibility = requestLitVisibility;
            using var postShaders = PreparedPostShaders.Create(gd.Factory);
            try
            {
                _alphaCutoffLookup = AlphaCutoffFor;
                _shadowReconfigureLogger = shadowReconfigureLogger ?? KhaozEngine.Diagnostics.Log.For<Scene3D>();
                _retired = GpuRetireQueue.Create(gd, maxSealedBatches: GpuRetireQueue.SealedBatchCapFor(gd));
                _targetOutput = targetOutput;
                if (initialShadows != null) Post.Quality.Shadows = initialShadows;
                _res = new RenderResources(gd, Post.RenderWidth, Post.RenderHeight, Post.Hdr.Enabled, retired: _retired);
                _atmosphere = new AtmosphereRenderer(gd);
                ShadowSettings shadow0 = Post.Quality.Shadows;
                _model = new ModelRenderer(gd, _res.ModelFB.Outputs,
                    shadow0.ShadowMapResolution, shadow0.ResolvedCascadeCount, _retired, _atmosphere.Bindings, Post.Quality.MaterialAnisotropy);
                _post = new PixelPostProcess(gd, _res.PingAFB.Outputs, targetOutput, postShaders);
                _post.BindTargets(_res);
                _lines = new LineRenderer(gd, targetOutput);
                _fills = new FillRenderer(gd, targetOutput);
                _billboards = new BillboardRenderer(gd, targetOutput, _atmosphere.Bindings);
                _transitions = new TransitionRenderer(gd, targetOutput, postShaders);
                _transitions.BindTargets(_res);
                _texBillboards = new TexturedBillboardRenderer(gd, _res.ModelFB.Outputs, _atmosphere.Bindings);
                _beams = new BeamRenderer(gd, _res.ModelFB.Outputs, _atmosphere.Bindings);
                _trails = new TrailRenderer(gd, _res.ModelFB.Outputs, _atmosphere.Bindings);
                _decalRenderer = new Rendering.GroundDecalRenderer(gd, _res.ColorDepthFB.Outputs, _retired, _atmosphere.Bindings);
                _particleRenderer = new Rendering.ParticleRenderer(gd, _res.ColorDepthFB.Outputs, _retired, _atmosphere.Bindings);
                _distortionRenderer = new Rendering.DistortionRenderer(gd, _retired);
                _sky = new Rendering.SkyRenderer(gd, _res.ColorDepthFB.Outputs, _atmosphere.Bindings);
                _starfield = new Rendering.StarfieldRenderer(gd, _res.ColorDepthFB.Outputs);
                _water = CreateWaterRenderer(gd);
                _depthLines = new Rendering.DepthLineRenderer(gd, _res.ColorDepthFB.Outputs);
                _overlayMeshes = new Rendering.OverlayMeshRenderer(gd, _res.ModelFB.Outputs, _retired);
                _silhouettes = new Rendering.SilhouetteRenderer(gd, _res.ModelFB.Outputs);
                _targetOutlines = new Rendering.TargetOutlineRenderer(gd, targetOutput);
                shadow0.CommitAtlas();
            }
            catch (GpuCompiledShaderUnsupportedException)
            {
                ReleaseIncompleteConstruction();
                throw;
            }
        }

        void ReleaseIncompleteConstruction()
        {
            _gd.WaitForIdle();
            IDisposable?[] owned =
            [
                _targetOutlines, _silhouettes, _overlayMeshes, _depthLines, _water,
                _starfield, _sky, _distortionRenderer, _particleRenderer, _decalRenderer,
                _trails, _beams, _texBillboards, _transitions, _billboards, _fills, _lines,
                _post, _model, _atmosphere, _res, _retired,
            ];
            foreach (var resource in owned) resource?.Dispose();
        }
    }
}
