using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

/// <summary>Owns and replaces the caustic renderer's programs, atlases and buffers.</summary>
internal sealed partial class WaterCausticRenderer
{
    const uint FieldSide = WaterSurfaceWindow.Cells;
    const uint MapSide = (uint)(WaterSurfaceWindow.ExtentMetres / WaterSurfaceWindow.MapTexelMetres);
    const GpuPixelFormat AtlasFormat = GpuPixelFormat.R16G16B16A16Float;
    const GpuTextureUsage AtlasUsage = GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled;
    const uint QuadVertices = 6;
    // Six vertices per cell with no index buffer: each vertex lands its whole triangle to give it an exact area ratio.
    const uint PatchVertexCount = WaterCausticPlan.PatchCells * WaterCausticPlan.PatchCells * 6;
    const int InitialSlots = 4;

    // The sheets and subtract quad add exact values on all four channels. The stock additive preset scales by source
    // alpha, which would weight every slice by the deepest slice's value.
    static readonly GpuBlendAttachment PlusOne = new(true,
        GpuBlendFactor.One, GpuBlendFactor.One, GpuBlendFunction.Add,
        GpuBlendFactor.One, GpuBlendFactor.One, GpuBlendFunction.Add);

    readonly IGpuDevice _gd;
    readonly GpuRetireQueue _retired;
    readonly float _clipYSign;
    readonly WaterSettings _effective = new();

    IGpuShaderSet _fieldShaders = null!, _subtractShaders = null!, _sheetShaders = null!;
    IGpuResourceLayout _fieldLayout = null!, _subtractLayout = null!, _sheetLayout = null!;
    IGpuPipeline _fieldPipeline = null!, _subtractPipeline = null!, _sheetPipeline = null!;
    IGpuSampler _fieldSampler = null!;

    IGpuBuffer _uniformBuffer = null!;
    IGpuResourceSet _fieldSet = null!, _subtractSet = null!;
    IGpuResourceSet? _sheetSet;
    byte[] _image = Array.Empty<byte>();
    int[] _firstInstance = Array.Empty<int>(), _instanceCount = Array.Empty<int>();
    int _slots;

    IGpuBuffer? _instanceBuffer;
    Vector3[] _instances = Array.Empty<Vector3>();

    IGpuTexture? _field, _map;
    IGpuFramebuffer? _fieldFramebuffer, _mapFramebuffer;
    // The map the lit sets still name until the scene reports their replacement succeeded.
    IGpuTexture? _replacedMap;
    List<IDisposable>? _failedReplacementReleases;

    internal IGpuTexture? MapTexture => _map;
    internal IGpuTexture? FieldTexture => _field;
    internal int AtlasLayers { get; private set; }

    internal WaterCausticRenderer(IGpuDevice gd, GpuRetireQueue retired)
    {
        _gd = gd;
        _retired = retired;
        _clipYSign = GpuClip.Correct(Matrix4x4.Identity, gd.Capabilities).M22;
        try
        {
            CreatePrograms(gd.Factory);
            _fieldSampler = gd.Factory.CreateSampler(GpuSamplerDescription.Linear);
            EnsureSlots(InitialSlots);
        }
        catch
        {
            ResourceConstruction.TryRelease(Dispose);
            throw;
        }
    }

    void CreatePrograms(IGpuResourceFactory f)
    {
        _fieldLayout = f.CreateResourceLayout(new GpuResourceLayoutDescription(new GpuResourceLayoutElement(
            "CausticBody", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex | GpuShaderStages.Fragment, dynamic: true)));
        _subtractLayout = f.CreateResourceLayout(new GpuResourceLayoutDescription(new GpuResourceLayoutElement(
            "CausticBody", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex, dynamic: true)));
        _sheetLayout = f.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("CausticBody", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex, dynamic: true),
            new GpuResourceLayoutElement("SurfaceField", GpuResourceKind.TextureReadOnly, GpuShaderStages.Vertex),
            new GpuResourceLayoutElement("SurfaceFieldSampler", GpuResourceKind.Sampler, GpuShaderStages.Vertex)));

        _fieldShaders = f.CreateShaders(Render3DShaderBundle.Get("water.caustic-field"));
        _subtractShaders = f.CreateShaders(Render3DShaderBundle.Get("water.caustic-subtract"));
        _sheetShaders = f.CreateShaders(Render3DShaderBundle.Get("water.caustic-sheet"));

        _fieldPipeline = CreatePipeline(f, _fieldShaders, _fieldLayout, GpuBlendAttachment.OverrideBlend, []);
        _subtractPipeline = CreatePipeline(f, _subtractShaders, _subtractLayout, PlusOne, []);
        _sheetPipeline = CreatePipeline(f, _sheetShaders, _sheetLayout, PlusOne,
        [
            new GpuVertexLayoutDescription(stride: 12, instanceStepRate: 1,
                elements: [new GpuVertexElement("Instance", GpuVertexElementFormat.Float3)]),
        ]);
        _fieldPipeline.EnsureDeviceReady();
        _subtractPipeline.EnsureDeviceReady();
        _sheetPipeline.EnsureDeviceReady();
    }

    static IGpuPipeline CreatePipeline(IGpuResourceFactory f, IGpuShaderSet shaders, IGpuResourceLayout layout,
        GpuBlendAttachment blend, List<GpuVertexLayoutDescription> vertexLayouts) =>
        f.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            BlendFactor = Vector4.Zero,
            BlendAttachments = [blend],
            DepthStencil = GpuDepthStencilState.Disabled,
            Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise,
                depthClipEnabled: true, scissorTestEnabled: true),
            Topology = GpuPrimitiveTopology.TriangleList,
            ResourceLayouts = [layout],
            ShaderSet = shaders,
            VertexLayouts = vertexLayouts,
            Outputs = new GpuOutputDescription(null, AtlasFormat),
        });

    /// <summary>Grows both atlases to hold the requested layers and returns whether the map changed.</summary>
    internal bool EnsureLayers(int layers)
    {
        int capacity = layers <= 0 ? 0 : layers <= 2 ? layers : WaterCausticPlan.MaxLayers;
        if (capacity <= AtlasLayers) return false;

        IGpuResourceFactory f = _gd.Factory;
        IGpuTexture? field = null, map = null;
        IGpuFramebuffer? fieldFramebuffer = null, mapFramebuffer = null;
        IGpuResourceSet? sheetSet = null;
        try
        {
            field = f.CreateTexture(GpuTextureDescription.Texture2D(
                (uint)capacity * FieldSide, FieldSide, AtlasFormat, AtlasUsage));
            map = f.CreateTexture(GpuTextureDescription.Texture2D(
                (uint)capacity * MapSide, MapSide, AtlasFormat, AtlasUsage));
            fieldFramebuffer = f.CreateFramebuffer(null, field);
            mapFramebuffer = f.CreateFramebuffer(null, map);
            sheetSet = CreateSheetSet(_uniformBuffer, field);
        }
        catch
        {
            var release = new ResourceRelease();
            ReleaseRejectedChildren(ref release, sheetSet, mapFramebuffer, fieldFramebuffer);
            if (field is not null || map is not null)
            {
                // Vulkan queues initial texture transitions. If the drain fails, retire behind a later submission.
                GpuRetireQueue? retire = release.TryRun(_gd.WaitForIdle) ? null : _retired;
                release.FreeOrKeep(map, retire, ref _failedReplacementReleases);
                release.FreeOrKeep(field, retire, ref _failedReplacementReleases);
            }
            ResourceConstruction.TryRelease(release.ThrowIfFailed);
            throw;
        }

        _retired.Retire(_sheetSet, _fieldFramebuffer, _field);
        _retired.Retire(_mapFramebuffer);
        // A map whose replacement never reached the lit sets is named by nothing, so only the oldest needs holding.
        if (_replacedMap is null) _replacedMap = _map;
        else _retired.Retire(_map);

        _field = field;
        _map = map;
        _fieldFramebuffer = fieldFramebuffer;
        _mapFramebuffer = mapFramebuffer;
        _sheetSet = sheetSet;
        AtlasLayers = capacity;
        return true;
    }

    /// <summary>The lit sets name the current map now, so the one they named before can leave.</summary>
    internal void RetireReplacedMap()
    {
        _retired.Retire(_replacedMap);
        _replacedMap = null;
    }

    IGpuResourceSet CreateSheetSet(IGpuBuffer uniforms, IGpuTexture field) =>
        _gd.Factory.CreateResourceSet(new GpuResourceSetDescription(_sheetLayout,
            new GpuBufferRange(uniforms, 0, SlotBytes), field, _fieldSampler));

    void EnsureSlots(int bodies)
    {
        if (bodies <= _slots) return;
        int slots = Math.Max(bodies, _slots * 2);
        var image = new byte[slots * (int)SlotBytes];
        var firstInstance = new int[slots];
        var instanceCount = new int[slots];
        IGpuResourceFactory f = _gd.Factory;
        IGpuBuffer? buffer = null;
        IGpuResourceSet? fieldSet = null, subtractSet = null, sheetSet = null;
        try
        {
            buffer = f.CreateBuffer(new GpuBufferDescription((uint)slots * SlotBytes, GpuBufferUsage.UniformBuffer));
            var range = new GpuBufferRange(buffer, 0, SlotBytes);
            fieldSet = f.CreateResourceSet(new GpuResourceSetDescription(_fieldLayout, range));
            subtractSet = f.CreateResourceSet(new GpuResourceSetDescription(_subtractLayout, range));
            if (_field is not null) sheetSet = CreateSheetSet(buffer, _field);
        }
        catch
        {
            var release = new ResourceRelease();
            ReleaseRejectedChildren(ref release, sheetSet, subtractSet, fieldSet, buffer);
            ResourceConstruction.TryRelease(release.ThrowIfFailed);
            throw;
        }

        _retired.Retire(_fieldSet, _subtractSet, _sheetSet);
        _retired.Retire(_uniformBuffer);
        _uniformBuffer = buffer;
        _fieldSet = fieldSet;
        _subtractSet = subtractSet;
        _sheetSet = sheetSet;
        _image = image;
        _firstInstance = firstInstance;
        _instanceCount = instanceCount;
        _slots = slots;
    }

    void ReleaseRejectedChildren(ref ResourceRelease release, params ReadOnlySpan<IDisposable?> resources)
    {
        foreach (var resource in resources)
            release.FreeOrKeep(resource, null, ref _failedReplacementReleases);
    }

    // Keep what is already written: a body reserves its worst case before writing behind the earlier bodies.
    void ReserveInstances(int count)
    {
        if (count > _instances.Length)
            Array.Resize(ref _instances, Math.Max(count, _instances.Length * 2));
    }

    void EnsureInstanceBuffer(int instances)
    {
        uint bytes = (uint)instances * 12u;
        if (_instanceBuffer is not null && _instanceBuffer.SizeInBytes >= bytes) return;
        uint capacity = Math.Max(bytes, (_instanceBuffer?.SizeInBytes ?? 0u) * 2u);
        IGpuBuffer buffer = _gd.Factory.CreateBuffer(new GpuBufferDescription(capacity, GpuBufferUsage.VertexBuffer));
        _retired.Retire(_instanceBuffer);
        _instanceBuffer = buffer;
    }

    public void Dispose()
    {
        var release = new ResourceRelease();
        release.Free(ref _sheetSet);
        if (release.TryFree(_subtractSet)) _subtractSet = null!;
        if (release.TryFree(_fieldSet)) _fieldSet = null!;
        release.Free(ref _mapFramebuffer);
        release.Free(ref _fieldFramebuffer);
        release.Free(ref _map);
        release.Free(ref _replacedMap);
        release.Free(ref _field);
        release.Retry(_failedReplacementReleases);
        release.Free(ref _instanceBuffer);
        if (release.TryFree(_uniformBuffer)) _uniformBuffer = null!;
        if (release.TryFree(_fieldSampler)) _fieldSampler = null!;
        if (release.TryFree(_sheetPipeline)) _sheetPipeline = null!;
        if (release.TryFree(_subtractPipeline)) _subtractPipeline = null!;
        if (release.TryFree(_fieldPipeline)) _fieldPipeline = null!;
        if (release.TryFree(_sheetShaders)) _sheetShaders = null!;
        if (release.TryFree(_subtractShaders)) _subtractShaders = null!;
        if (release.TryFree(_fieldShaders)) _fieldShaders = null!;
        if (release.TryFree(_sheetLayout)) _sheetLayout = null!;
        if (release.TryFree(_subtractLayout)) _subtractLayout = null!;
        if (release.TryFree(_fieldLayout)) _fieldLayout = null!;
        release.ThrowIfFailed();
    }
}
