using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering
{
    /// <summary>
    /// The History, Disocclusion, Reactive and Shimmer debug views (<see cref="ShaderSources.TemporalDebugFrag"/>): one
    /// fullscreen pass over the final target, bound to the set the resolve used this frame plus an immutable mode
    /// block per view. The mode blocks are written once at construction through the device-level
    /// <c>IGpuDevice.UpdateBuffer</c>, which reaches every copy of a ring-backed uniform buffer, so drawing a view
    /// uploads nothing and needs no pass closed for it. The only other uniform buffer it reads is the resolve's own, written earlier in the same
    /// recording.
    /// </summary>
    internal sealed class TemporalDebugViewPass : IDisposable
    {
        internal struct DebugViewUbo { public Vector4 Mode; }   // .x = the SceneDebugView value
        internal const uint DebugViewBufferBytes = 16;

        static readonly SceneDebugView[] Views =
        {
            SceneDebugView.History, SceneDebugView.Disocclusion, SceneDebugView.Reactive, SceneDebugView.Shimmer,
        };

        readonly IGpuResourceLayout _modeLayout;
        readonly IGpuBuffer[] _modeBuffers = new IGpuBuffer[Views.Length];
        readonly IGpuResourceSet[] _modeSets = new IGpuResourceSet[Views.Length];
        readonly TemporalVisibilityPipelinePair? _programs;
        readonly IGpuShaderSet? _detailShaders;
        readonly IGpuPipeline? _detailPipeline;

        public TemporalDebugViewPass(IGpuDevice gd, IGpuResourceLayout resolveLayout,
            IGpuResourceLayout fullyLitLayout, GpuOutputDescription targetOutput, Func<string, string>? rewrite = null,
            IGpuResourceLayout? detailLayout = null, TemporalProgramResolver? programResolver = null,
            GpuRetireQueue? retired = null)
        {
            IGpuResourceFactory f = gd.Factory;
            using var construction = new ResourceConstruction(gd.WaitForIdle,
                (resource, canRelease) => ResourceRetirement.Free(resource, canRelease ? null : retired));
            _modeLayout = construction.Own(f.CreateResourceLayout(new GpuResourceLayoutDescription(
                new GpuResourceLayoutElement("DebugView", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment))));
            if (detailLayout is null)
                _programs = construction.Own(new TemporalPrograms(gd, rewrite, programResolver).CreatePair(
                    TemporalProgramRole.Debug, ShaderSources.TemporalDebugFragment,
                    [resolveLayout, _modeLayout], [fullyLitLayout, _modeLayout], targetOutput));
            else
            {
                string source = ShaderSources.TemporalDetailDebugFragment(TemporalResolvePrecisionPolicy.For(gd));
                _detailShaders = construction.Own(f.CreateShadersFromSpirv(ShaderSources.FullscreenVert,
                    TemporalVisibilityGatherPolicy.ForBackend(rewrite?.Invoke(source) ?? source, gd.Backend)));
                _detailPipeline = construction.Own(TemporalResolveRenderer.Fullscreen(f, _detailShaders,
                    [resolveLayout, _modeLayout, detailLayout], targetOutput));
            }
            for (int i = 0; i < Views.Length; i++)
            {
                _modeBuffers[i] = construction.Own(f.CreateBuffer(new GpuBufferDescription(DebugViewBufferBytes,
                    GpuBufferUsage.UniformBuffer)));
                _modeSets[i] = construction.Own(f.CreateResourceSet(new GpuResourceSetDescription(_modeLayout, _modeBuffers[i])));
                gd.UpdateBuffer(_modeBuffers[i], 0, new DebugViewUbo { Mode = new Vector4((int)Views[i], 0f, 0f, 0f) });
            }
            construction.Commit();
        }

        internal bool UsesVisibility(bool certified) => _programs?.Select(certified).UsesVisibility ?? true;

        /// <summary>Replace <paramref name="target"/>'s image with <paramref name="view"/>. Any other view draws
        /// nothing.</summary>
        public void Draw(IGpuCommandList cl, SceneDebugView view, IGpuResourceSet resolveSet, IGpuFramebuffer target,
            bool withoutVisibility = false, IGpuResourceSet? detailSet = null)
        {
            int slot = view switch
            {
                SceneDebugView.History => 0,
                SceneDebugView.Disocclusion => 1,
                SceneDebugView.Reactive => 2,
                SceneDebugView.Shimmer => 3,
                _ => -1,
            };
            if (slot < 0) return;
            cl.SetFramebuffer(target);
            cl.SetPipeline(_detailPipeline ?? _programs!.Select(withoutVisibility).Pipeline);
            cl.SetGraphicsResourceSet(0, resolveSet);
            cl.SetGraphicsResourceSet(1, _modeSets[slot]);
            if (detailSet is not null) cl.SetGraphicsResourceSet(2, detailSet);
            cl.Draw(3);
        }

        public void Dispose()
        {
            _programs?.Dispose();
            _detailPipeline?.Dispose();
            _detailShaders?.Dispose();
            for (int i = 0; i < _modeSets.Length; i++) { _modeSets[i].Dispose(); _modeBuffers[i].Dispose(); }
            _modeLayout.Dispose();
        }
    }
}
