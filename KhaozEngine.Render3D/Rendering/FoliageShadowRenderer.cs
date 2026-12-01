using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

/// <summary>Displaced foliage depth pipelines sharing the cascade atlas and retained foliage stream.</summary>
internal sealed partial class FoliageShadowRenderer : IDisposable
{
    internal const int CascadePayloadBytes = 144;
    internal const uint CascadeSlotBytes = 256;
    readonly IGpuDevice _device;
    readonly ShadowMapRenderer _shadows;
    readonly IGpuResourceLayout _foliageLayout;
    readonly GpuRetireQueue _retired;
    readonly IGpuResourceLayout _layout;
    readonly IGpuBuffer _buffer;
    readonly IGpuResourceSet _set;
    readonly byte[] _image = new byte[ShadowSettings.MaxCascades * CascadeSlotBytes];
    CascadePipelines? _ordinary, _prepared;
    IGpuResourceLayout? _preparedAnchorLayout, _emptyMaterialLayout;

    internal FoliageShadowRenderer(IGpuDevice device, ShadowMapRenderer shadows,
        IGpuResourceLayout foliageLayout, GpuRetireQueue retired)
    {
        _device = device;
        _shadows = shadows;
        _foliageLayout = foliageLayout;
        _retired = retired;
        using var construction = new ResourceConstruction(_device.WaitForIdle, RollbackResource);
        _layout = construction.Own(device.Factory.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("U", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex, dynamic: true))));
        _buffer = construction.Own(device.Factory.CreateBuffer(
            new GpuBufferDescription((uint)_image.Length, GpuBufferUsage.UniformBuffer)));
        _set = construction.Own(device.Factory.CreateResourceSet(new GpuResourceSetDescription(_layout,
            new GpuBufferRange(_buffer, 0, CascadeSlotBytes))));
        construction.Commit();
    }

    internal FoliageShadowPreparation? UploadCascades(IGpuCommandList cl,
        ReadOnlySpan<Matrix4x4> lightViewProjections, in Matrix4x4 cameraViewProjection, Vector3 renderOrigin,
        bool ordinary = true, IGpuResourceLayout? preparedAnchorLayout = null)
    {
        if (lightViewProjections.Length > ShadowSettings.MaxCascades)
            throw new ArgumentOutOfRangeException(nameof(lightViewProjections));
        var preparation = StageReplacements(ordinary, preparedAnchorLayout);
        try
        {
            var origin = new Vector4(renderOrigin, 0f);
            for (int i = 0; i < lightViewProjections.Length; i++)
            {
                Span<byte> slot = _image.AsSpan(i * (int)CascadeSlotBytes, (int)CascadeSlotBytes);
                MemoryMarshal.Write(slot, in lightViewProjections[i]);
                MemoryMarshal.Write(slot.Slice(64), in cameraViewProjection);
                MemoryMarshal.Write(slot.Slice(128), in origin);
            }
            // Whole-buffer upload keeps the native D3D11 uniform path off partial-write staging.
            cl.UpdateBuffer<byte>(_buffer, 0, _image);
            return preparation;
        }
        catch
        {
            preparation?.Dispose();
            throw;
        }
    }

    internal void Draw(IGpuCommandList cl, int cascade, IGpuBuffer vb, IGpuBuffer ib, int indexCount,
        GpuIndexFormat indexFormat, IGpuBuffer instances, uint start, uint count,
        IGpuResourceSet foliageSet, uint foliageSlot, IGpuResourceSet? cutoutMaterial,
        FoliageShadowPreparation? preparation)
    {
        preparation?.Publish();
        cl.SetPipeline(cutoutMaterial is null ? _ordinary!.Opaque : _ordinary!.Cutout);
        _shadows.SetCascadeScissor(cl, cascade);
        cl.SetGraphicsResourceSet(0, _set, (uint)cascade * CascadeSlotBytes);
        cl.SetGraphicsResourceSet(1, foliageSet, foliageSlot * ModelRenderer.FoliageUniforms.SlotBytes);
        if (cutoutMaterial is not null) cl.SetGraphicsResourceSet(2, cutoutMaterial);
        cl.SetVertexBuffer(0, vb);
        cl.SetVertexBuffer(1, instances);
        cl.SetIndexBuffer(ib, indexFormat);
        cl.DrawIndexed((uint)indexCount, count, 0, 0, start);
    }

    FoliageShadowPreparation? StageReplacements(bool ordinary, IGpuResourceLayout? anchorLayout)
    {
        var outputs = _shadows.Outputs;
        bool replaceOrdinary = ordinary && !MatchesOutputs(_ordinary, outputs);
        bool replacePrepared = anchorLayout is not null
            && (!MatchesOutputs(_prepared, outputs) || !ReferenceEquals(_preparedAnchorLayout, anchorLayout));
        return replaceOrdinary || replacePrepared
            ? CreatePreparation(outputs, replaceOrdinary, replacePrepared, anchorLayout) : null;
    }

    FoliageShadowPreparation CreatePreparation(GpuOutputDescription outputs, bool replaceOrdinary,
        bool replacePrepared, IGpuResourceLayout? anchorLayout)
    {
        var construction = new ResourceConstruction(_device.WaitForIdle, RollbackResource);
        try
        {
            var emptyMaterial = _emptyMaterialLayout;
            if (replacePrepared)
                emptyMaterial ??= construction.Own(_device.Factory.CreateResourceLayout(new([])));

            var ordinaryCandidate = replaceOrdinary
                ? StagePipelines(construction, _ordinary, outputs, null, null) : null;
            var preparedCandidate = replacePrepared
                ? StagePipelines(construction, _prepared, outputs, anchorLayout, emptyMaterial) : null;
            return new(construction, () =>
            {
                if (ordinaryCandidate is not null)
                {
                    _retired.Retire(_ordinary?.Opaque, _ordinary?.Cutout, null);
                    _ordinary = ordinaryCandidate;
                }
                if (preparedCandidate is not null)
                {
                    _retired.Retire(_prepared?.Opaque, _prepared?.Cutout, null);
                    _prepared = preparedCandidate;
                    _preparedAnchorLayout = anchorLayout;
                    _emptyMaterialLayout = emptyMaterial;
                }
            });
        }
        catch
        {
            construction.Dispose();
            throw;
        }
    }

    CascadePipelines StagePipelines(ResourceConstruction construction, CascadePipelines? live,
        GpuOutputDescription outputs, IGpuResourceLayout? anchor, IGpuResourceLayout? emptyMaterial)
    {
        bool prepared = anchor is not null;
        var opaqueShaders = live?.OpaqueShaders ?? construction.Own(_device.Factory.CreateShaders(
            Render3DShaderBundle.Get(prepared ? "foliage.prepared-cascade" : "foliage.cascade")));
        var cutoutShaders = live?.CutoutShaders ?? construction.Own(_device.Factory.CreateShaders(
            Render3DShaderBundle.Get(prepared ? "foliage.prepared-cascade-cutout" : "foliage.cascade-cutout")));
        IGpuResourceLayout[] opaqueLayouts = prepared
            ? [_layout, _foliageLayout, emptyMaterial!, anchor!] : [_layout, _foliageLayout];
        IGpuResourceLayout[] cutoutLayouts = prepared
            ? [_layout, _foliageLayout, _shadows.CutoutMaterialLayout, anchor!]
            : [_layout, _foliageLayout, _shadows.CutoutMaterialLayout];
        var opaque = construction.Own(Pipeline(opaqueShaders, opaqueLayouts, cutout: false, outputs));
        var cutout = construction.Own(Pipeline(cutoutShaders, cutoutLayouts, cutout: true, outputs));
        return new(opaque, cutout, opaqueShaders, cutoutShaders, outputs);
    }

    static bool MatchesOutputs(CascadePipelines? pipelines, GpuOutputDescription outputs) =>
        pipelines is { Outputs: var live } && live.Depth == outputs.Depth && live.SampleCount == outputs.SampleCount
        && live.Colour.AsSpan().SequenceEqual(outputs.Colour);

    void RollbackResource(IDisposable resource, bool canReleaseInline)
    {
        if (canReleaseInline) resource.Dispose();
        else _retired.Retire(resource);
    }

    IGpuPipeline Pipeline(IGpuShaderSet shaders, IGpuResourceLayout[] layouts, bool cutout,
        GpuOutputDescription outputs) =>
        _device.Factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            BlendFactor = Vector4.Zero,
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            DepthStencil = GpuDepthStencilState.DepthOnlyLessEqual,
            Rasterizer = new GpuRasterizerState(cutout ? GpuFaceCull.None : GpuFaceCull.Front,
                GpuPolygonFill.Solid, GpuFrontFace.Clockwise, depthClipEnabled: true, scissorTestEnabled: true),
            Topology = GpuPrimitiveTopology.TriangleList,
            ResourceLayouts = layouts,
            ShaderSet = shaders,
            VertexLayouts = new(FoliageVertexLayouts.Create()),
            Outputs = outputs,
        });

    public void Dispose() => ResourceRelease.DisposeAll(
        _prepared?.Cutout, _prepared?.Opaque, _ordinary?.Cutout, _ordinary?.Opaque,
        _prepared?.CutoutShaders, _prepared?.OpaqueShaders, _ordinary?.CutoutShaders, _ordinary?.OpaqueShaders,
        _emptyMaterialLayout, _set, _buffer, _layout);

    sealed record CascadePipelines(IGpuPipeline Opaque, IGpuPipeline Cutout, IGpuShaderSet OpaqueShaders,
        IGpuShaderSet CutoutShaders, GpuOutputDescription Outputs);
}
