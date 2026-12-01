using KhaozEngine.Render3D.Diagnostics;
using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class TargetOutlineRenderer : IDisposable
{
    internal RenderPassProfiling? Profiling { get; set; }

    const int DrawPayloadBytes = 192;
    const int DrawSlotBytes = 256;

    readonly IGpuDevice _gd;
    readonly GpuOutputDescription _targetOutputs;
    readonly IGpuShaderSet _fullShaders;
    readonly IGpuShaderSet _visibleShaders;
    readonly IGpuShaderSet _compositeShaders;
    readonly IGpuResourceLayout _drawLayout;
    readonly IGpuResourceLayout _materialLayout;
    readonly IGpuResourceLayout _compositeLayout;
    readonly List<IGpuBuffer> _compositeUbos = new();
    readonly List<IGpuResourceSet> _compositeSets = new();
    readonly IGpuTexture _white;
    readonly IGpuResourceSet _defaultMaterialSet;
    readonly List<QueuedDraw> _queue = new();
    readonly List<IDisposable> _retired = new();

    IGpuBuffer? _drawUbo;
    IGpuResourceSet? _drawSet;
    byte[] _drawImage = Array.Empty<byte>();
    int _capacity;
    Matrix4x4 _viewProj;

    readonly IGpuPipeline _compositePipeline;
    readonly GpuRetireQueue? _targetRetireQueue;
    MaskTargets? _targets;

    public TargetOutlineRenderer(IGpuDevice gd, GpuOutputDescription targetOutputs, GpuRetireQueue? retired = null)
    {
        _gd = gd;
        _targetOutputs = targetOutputs;
        _targetRetireQueue = retired;
        var f = gd.Factory;
        using var construction = new ResourceConstruction(gd.WaitForIdle, ConstructionRollback.ReleaseThrough(retired));
        _fullShaders = construction.Own(f.CreateShaders(Render3DShaderBundle.Get("outline.rigid-full")));
        _visibleShaders = construction.Own(f.CreateShaders(Render3DShaderBundle.Get("outline.rigid-visible")));
        (_skinnedFullShaders, _skinnedVisibleShaders) = CreateSkinnedMaskShaders(f, construction);
        _compositeShaders = construction.Own(f.CreateShaders(Render3DShaderBundle.Get("outline.composite")));
        _drawLayout = construction.Own(f.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("Draw", GpuResourceKind.UniformBuffer,
                GpuShaderStages.Vertex | GpuShaderStages.Fragment, dynamic: true))));
        _materialLayout = construction.Own(f.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("Albedo", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment))));
        _interiorCutLayout = construction.Own(f.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("InteriorCut", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("Samp", GpuResourceKind.Sampler, GpuShaderStages.Fragment))));
        _interiorCutBinding = construction.Own(new InteriorCutBinding(gd, _interiorCutLayout));
        _compositeLayout = construction.Own(f.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("FullCoverage", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("VisibleCoverage", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("VisibleDepth", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("SceneDepth", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("PointSamp", GpuResourceKind.Sampler, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("LinearSamp", GpuResourceKind.Sampler, GpuShaderStages.Fragment),
            new GpuResourceLayoutElement("Composite", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment))));
        _white = construction.Own(f.CreateTexture(GpuTextureDescription.Texture2D(1, 1, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.Sampled)));
        gd.UpdateTexture(_white, new byte[] { 255, 255, 255, 255 }, 0, 0, 1, 1);
        _defaultMaterialSet = construction.Own(CreateMaterialSet(_white));
        _skinning = construction.Own(new TargetOutlineSkinningStore(gd));
        _compositePipeline = construction.Own(BuildCompositePipeline(f));
        _fullShaders.EnsureCompilationReady();
        _visibleShaders.EnsureCompilationReady();
        _skinnedFullShaders.EnsureCompilationReady();
        _skinnedVisibleShaders.EnsureCompilationReady();
        construction.Commit();
    }

    public IGpuResourceSet CreateMaterialSet(IGpuTexture albedo) =>
        _gd.Factory.CreateResourceSet(new GpuResourceSetDescription(_materialLayout, albedo, _gd.LinearSampler));

    public void EnsureCapacity(int drawCount)
    {
        if (_drawUbo != null && _capacity >= drawCount) return;
        int freshCapacity = Math.Max(drawCount, _capacity == 0 ? 4 : _capacity * 2);
        var freshImage = new byte[freshCapacity * DrawSlotBytes];
        _drawImage.AsSpan().CopyTo(freshImage);
        IGpuBuffer freshUbo = _gd.Factory.CreateBuffer(new GpuBufferDescription(
            (uint)(freshCapacity * DrawSlotBytes), GpuBufferUsage.UniformBuffer));
        IGpuResourceSet freshSet;
        try
        {
            freshSet = _gd.Factory.CreateResourceSet(new GpuResourceSetDescription(_drawLayout,
                new GpuBufferRange(freshUbo, 0, DrawPayloadBytes)));
        }
        catch
        {
            freshUbo.Dispose();
            throw;
        }

        if (_drawUbo != null) _retired.Add(_drawUbo);
        if (_drawSet != null) _retired.Add(_drawSet);
        _capacity = freshCapacity;
        _drawUbo = freshUbo;
        _drawSet = freshSet;
        _drawImage = freshImage;
    }

    public void BeginFrame() => BeginSkinnedFrame();

    public void BeginGroup(Matrix4x4 clipViewProjection)
    {
        _viewProj = clipViewProjection;
        _queue.Clear();
        BeginSkinnedGroup();
    }

    public void EnqueueRigid(IGpuBuffer vertexBuffer, IGpuBuffer indexBuffer, int indexCount,
        GpuIndexFormat indexFormat, IGpuResourceSet? materialSet, int drawIndex, Matrix4x4 world,
        float alphaCutoff, float dissolve, bool dissolveComplement, Vector3 renderOrigin, bool cutInsideInteriors = false)
    {
        WriteDrawPayload(drawIndex, world, alphaCutoff, dissolve, dissolveComplement, renderOrigin, cutInsideInteriors);
        _queue.Add(new QueuedDraw(QueuedGeometry.Rigid, vertexBuffer, indexBuffer, indexCount, indexFormat,
            materialSet ?? _defaultMaterialSet, drawIndex, -1, 0, 0, 0));
    }

    public bool HasQueuedDraws => _queue.Count > 0;

    public void Render(IGpuCommandList cl, RenderResources resources, IGpuFramebuffer target,
        Color color, float widthPixels, float backgroundDepth, bool pixelated, int styleIndex, bool occluded)
    {
        if (_queue.Count == 0) return;
        using (Profiling?.Pass(cl, "outline.uploads", styleIndex) ?? default)
        {
            PrepareGpuPalette(cl);
            UploadCoverageMasks(cl);
            BindTargets(resources);
            cl.UpdateBuffer(_drawUbo!, 0, (ReadOnlySpan<byte>)_drawImage);
        }

        var targets = _targets!;
        using (Profiling?.Pass(cl, "outline.mask", styleIndex) ?? default)
        {
            cl.SetFramebuffer(targets.FullFramebuffer);
            cl.ClearColorTarget(0, Color.Transparent);
            cl.ClearDepthStencil(1f);
            DrawQueue(cl, targets, full: true);
        }
        using (Profiling?.Pass(cl, "outline.mask-resolve", styleIndex, executed: resources.Msaa) ?? default)
            if (resources.Msaa) cl.ResolveTexture(targets.MsFullCoverage!, targets.FullCoverage);
        using (Profiling?.Pass(cl, "outline.mask-mips", styleIndex, executed: targets.FullCoverage.MipLevels > 1) ?? default)
            if (targets.FullCoverage.MipLevels > 1) cl.GenerateMipmaps(targets.FullCoverage);

        // A border nothing hides reads only the full union, so the scene-depth visible pass is skipped.
        if (occluded)
        {
            using (Profiling?.Pass(cl, "outline.visible-mask", styleIndex) ?? default)
            {
                cl.SetFramebuffer(targets.VisibleFramebuffer);
                cl.ClearColorTarget(0, Color.Transparent);
                cl.ClearColorTarget(1, new Color(backgroundDepth, 0f, 0f, 0f));
                DrawQueue(cl, targets, full: false);
            }
            using (Profiling?.Pass(cl, "outline.visible-resolve", styleIndex, executed: resources.Msaa) ?? default)
                if (resources.Msaa)
                {
                    cl.ResolveTexture(targets.MsVisibleCoverage!, targets.VisibleCoverage);
                    cl.ResolveTexture(targets.MsVisibleDepth!, targets.VisibleDepth);
                }
            using (Profiling?.Pass(cl, "outline.visible-mips", styleIndex, executed: targets.VisibleCoverage.MipLevels > 1) ?? default)
                if (targets.VisibleCoverage.MipLevels > 1) cl.GenerateMipmaps(targets.VisibleCoverage);
        }
        else
        {
            Profiling?.Pass(cl, "outline.visible-mask", styleIndex, executed: false);
            Profiling?.Pass(cl, "outline.visible-resolve", styleIndex, executed: false);
            Profiling?.Pass(cl, "outline.visible-mips", styleIndex, executed: false);
        }

        var composite = new CompositeUbo
        {
            OutlineColor = color.ToVector4(),
            Params = new Vector4(1f / target.Width, 1f / target.Height, widthPixels, backgroundDepth),
            Mode = new Vector4(pixelated ? 1f : 0f,
                pixelated ? 0f : MathF.Max(0f, MathF.Max(target.Width / (float)resources.Width,
                    target.Height / (float)resources.Height) - 1f),
                targets.VisibleCoverage.MipLevels > 1
                    ? MathF.Max(0f, MathF.Log2(MathF.Max(resources.Width / (float)target.Width,
                        resources.Height / (float)target.Height))) : 0f,
                occluded ? 0f : 1f),
        };
        EnsureCompositeSlot(styleIndex, targets);
        using (Profiling?.Pass(cl, "outline.composite", styleIndex) ?? default)
        {
            cl.UpdateBuffer(_compositeUbos[styleIndex], 0, in composite);
            cl.SetFramebuffer(target);
            cl.SetPipeline(_compositePipeline);
            cl.SetGraphicsResourceSet(0, _compositeSets[styleIndex]);
            cl.Draw(3);
        }
    }

    void DrawQueue(IGpuCommandList cl, MaskTargets targets, bool full)
    {
        foreach (QueuedDraw draw in _queue)
        {
            if (draw.Geometry == QueuedGeometry.Coverage) { DrawCoverageMask(cl, draw, full); continue; }
            IGpuPipeline pipeline = draw.Geometry == QueuedGeometry.GpuSkinned
                ? full ? targets.SkinnedFullPipeline : targets.SkinnedVisiblePipeline
                : full ? targets.FullPipeline : targets.VisiblePipeline;
            cl.SetPipeline(pipeline);
            cl.SetGraphicsResourceSet(0, _drawSet!, (uint)(draw.DrawIndex * DrawSlotBytes));
            cl.SetGraphicsResourceSet(1, draw.MaterialSet);
            if (draw.Geometry == QueuedGeometry.GpuSkinned)
                cl.SetGraphicsResourceSet(2, _skinning.PaletteSet,
                    (uint)draw.PaletteSlot * TargetOutlineSkinningStore.PaletteSlotBytes);
            else cl.SetGraphicsResourceSet(2, _interiorCutBinding.Set!);
            cl.SetVertexBuffer(0, draw.VertexBuffer ?? throw new InvalidOperationException(
                "outline draw has no prepared vertex buffer."));
            cl.SetIndexBuffer(draw.IndexBuffer, draw.IndexFormat);
            cl.DrawIndexed((uint)draw.IndexCount, 1, 0, draw.BaseVertex, 0);
            if (draw.Geometry is QueuedGeometry.GpuSkinned or QueuedGeometry.CpuSkinned)
                OrdinarySkinnedDrawn?.Invoke(draw.Actor, draw.SkinnedMesh);
        }
    }

    void EnsureCompositeSlot(int styleIndex, MaskTargets targets)
    {
        while (_compositeUbos.Count <= styleIndex)
            _compositeUbos.Add(_gd.Factory.CreateBuffer(new GpuBufferDescription(48,
                GpuBufferUsage.UniformBuffer)));
        while (_compositeSets.Count <= styleIndex)
        {
            int index = _compositeSets.Count;
            _compositeSets.Add(_gd.Factory.CreateResourceSet(new GpuResourceSetDescription(_compositeLayout,
                targets.FullCoverage, targets.VisibleCoverage, targets.VisibleDepth, targets.BoundSceneDepth, _gd.PointSampler,
                _gd.LinearSampler,
                _compositeUbos[index])));
        }
    }

    IGpuPipeline BuildMaskPipeline(IGpuResourceFactory factory, IGpuShaderSet shaders,
        GpuOutputDescription outputs, bool full)
    {
        var vertexLayout = new GpuVertexLayoutDescription(
            new GpuVertexElement("Position", GpuVertexElementFormat.Float3),
            new GpuVertexElement("Normal", GpuVertexElementFormat.Float3),
            new GpuVertexElement("Color", GpuVertexElementFormat.Float4),
            new GpuVertexElement("TexCoord", GpuVertexElementFormat.Float2),
            new GpuVertexElement("Tangent", GpuVertexElementFormat.Float4));
        return factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            BlendFactor = Vector4.Zero,
            BlendAttachments = full
                ? new[] { GpuBlendAttachment.OverrideBlend }
                : new[] { GpuBlendAttachment.OverrideBlend, GpuBlendAttachment.OverrideBlend },
            DepthStencil = full ? GpuDepthStencilState.DepthOnlyLessEqual
                : GpuDepthStencilState.DepthTestLessEqualNoWrite,
            Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid,
                GpuFrontFace.Clockwise, depthClipEnabled: true, scissorTestEnabled: false),
            Topology = GpuPrimitiveTopology.TriangleList,
            ResourceLayouts = new[] { _drawLayout, _materialLayout, _interiorCutLayout },
            ShaderSet = shaders,
            VertexLayouts = new List<GpuVertexLayoutDescription> { vertexLayout },
            Outputs = outputs,
        });
    }

    IGpuPipeline BuildCompositePipeline(IGpuResourceFactory factory) =>
        factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            BlendFactor = Vector4.Zero,
            BlendAttachments = new[] { GpuBlendAttachment.AlphaBlend },
            DepthStencil = GpuDepthStencilState.Disabled,
            Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid,
                GpuFrontFace.Clockwise, depthClipEnabled: false, scissorTestEnabled: false),
            Topology = GpuPrimitiveTopology.TriangleList,
            ResourceLayouts = new[] { _compositeLayout },
            ShaderSet = _compositeShaders,
            VertexLayouts = new List<GpuVertexLayoutDescription>(),
            Outputs = _targetOutputs,
        });

    struct CompositeUbo
    {
        public Vector4 OutlineColor;
        public Vector4 Params;
        public Vector4 Mode;
    }

    enum QueuedGeometry
    {
        Rigid,
        GpuSkinned,
        CpuSkinned,
        Coverage,
    }

    readonly record struct QueuedDraw(
        QueuedGeometry Geometry,
        IGpuBuffer? VertexBuffer,
        IGpuBuffer IndexBuffer,
        int IndexCount,
        GpuIndexFormat IndexFormat,
        IGpuResourceSet MaterialSet,
        int DrawIndex,
        int PaletteSlot,
        int BaseVertex,
        int PoseStart,
        int PoseCount,
        CoveragePulledDraw Coverage = default,
        MotionKey Actor = default, SkinnedMeshHandle SkinnedMesh = default);

    public void Dispose()
    {
        if (_targets is not null) _gd.WaitForIdle();
        ReplaceTargets(null, (null, null), retired: null);
        DisposeCoveragePulling();
        _defaultMaterialSet.Dispose();
        _white.Dispose();
        _drawSet?.Dispose();
        _drawUbo?.Dispose();
        foreach (IDisposable resource in _retired) resource.Dispose();
        _compositePipeline.Dispose();
        _skinning.Dispose();
        foreach (IGpuBuffer buffer in _compositeUbos) buffer.Dispose();
        _drawLayout.Dispose();
        _materialLayout.Dispose();
        _interiorCutBinding.Dispose();
        _interiorCutLayout.Dispose();
        _compositeLayout.Dispose();
        _fullShaders.Dispose();
        _visibleShaders.Dispose();
        _skinnedFullShaders.Dispose();
        _skinnedVisibleShaders.Dispose();
        _compositeShaders.Dispose();
    }
}
