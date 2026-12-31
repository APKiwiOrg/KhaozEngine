using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// A device-free <see cref="IGpuDevice"/>: every resource is an inert handle that remembers only what a
    /// renderer can legitimately read back off it (a buffer's size, a texture's dimensions and format, a
    /// framebuffer's outputs), and every command is dropped. Nothing here touches a GPU, a driver, or a native
    /// library, so a renderer can be driven under a plain <c>dotnet test</c> on any machine and any OS.
    /// <para>
    /// This exists for ONE job: letting a test assert the SHAPE of what a renderer records (see
    /// <c>CommandTallyGpuCommandList</c>). It renders nothing, so it can never replace a
    /// <c>[GpuFact]</c> golden. It is the counting harness, not a software rasterizer.
    /// </para>
    /// <para>
    /// The capabilities are deliberately the LEAST capable device the engine still supports: no compute, no
    /// completion fences, no anisotropy, single-sample. That is what keeps the recorded command counts stable
    /// and backend-independent. A renderer path gated on a capability this fake reports false is simply not
    /// covered, and the test that uses it says so.
    /// </para>
    /// </summary>
    internal class FakeGpuDevice : IGpuDevice
    {
        readonly FakeGpuResourceFactory _factory;

        internal FakeGpuDevice(GpuBackendKind backend = GpuBackendKind.Vulkan, bool supportsShadowMaps = true,
            int maxColorAttachments = 8, int maxMsaaSampleCount = 1, GpuCapabilities? capabilityOverride = null,
            uint maxRenderTexture2DDimension = 16384)
        {
            Backend = backend;
            Capabilities = capabilityOverride ?? new GpuCapabilities(
                clipSpaceYInverted: false, depthRangeZeroToOne: true, deviceName: "FakeGpuDevice",
                samplerAnisotropy: false, samplerLodBias: false, maxMsaaSampleCount: maxMsaaSampleCount,
                supportsShadowMaps: supportsShadowMaps, supportsCompute: false, supportsCompletionFences: false)
            { MaxColorAttachments = maxColorAttachments, MaxRenderTexture2DDimension = maxRenderTexture2DDimension };
            _factory = new FakeGpuResourceFactory(maxColorAttachments);
            PointSampler = new FakeSampler();
            LinearSampler = new FakeSampler();
        }

        public GpuBackendKind Backend { get; }
        public GpuCapabilities Capabilities { get; }
        public IGpuResourceFactory Factory => _factory;
        public virtual IGpuFramebuffer? SwapchainFramebuffer
        {
            get
            {
                OnAcquireSwapchainFramebuffer?.Invoke();
                return null;
            }
        }
        public IGpuSampler PointSampler { get; }
        public IGpuSampler LinearSampler { get; }
        public bool SyncToVerticalBlank { get; set; }

        public void Submit(IGpuCommandList cl) { }
        public void Submit(IGpuCommandList cl, IGpuFence fence)
            => throw new NotSupportedException("FakeGpuDevice reports SupportsCompletionFences = false.");
        public void Submit(IGpuCommandList cl, ReadOnlySpan<IGpuFence> completions)
        {
            GpuCompletionFences.Validate(completions);
            if (!completions.IsEmpty) Submit(cl, completions[0]);
            else Submit(cl);
        }
        /// <summary>How many times <see cref="WaitForIdle"/> was called. A full GPU stall is the most expensive
        /// thing a resource transaction does, so a test asserting that a retry was skipped asserts on this.</summary>
        internal int WaitForIdleCalls { get; private set; }

        /// <summary>Runs inside every <see cref="WaitForIdle"/>, so a test can read what was already freed when a
        /// drain began and pin that the drain came first.</summary>
        internal Action? OnWaitForIdle { get; set; }

        public void WaitForIdle()
        {
            WaitForIdleCalls++;
            OnWaitForIdle?.Invoke();
        }

        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, ReadOnlySpan<T> data) where T : unmanaged
        {
            OnBufferUpdate?.Invoke(b);
            if (OnSpanWrite is { } observe) observe(b, offsetBytes, MemoryMarshal.AsBytes(data).ToArray());
        }

        internal Action<IGpuBuffer, uint, byte[]>? OnSpanWrite { get; set; }
        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, T[] data) where T : unmanaged =>
            OnBufferUpdate?.Invoke(b);
        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, in T data) where T : unmanaged
        {
            OnBufferUpdate?.Invoke(b);
            OnUniformWrite?.Invoke(b, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in data, 1)).ToArray());
        }
        internal Action<IGpuBuffer, byte[]>? OnUniformWrite { get; set; }
        /// <summary>Observes or refuses a device-level buffer write, as <see cref="OnTextureUpload"/> does for
        /// textures.</summary>
        internal Action<IGpuBuffer>? OnBufferUpdate { get; set; }
        /// <summary>Observes or refuses an upload at the device boundary without replacing resource ownership.</summary>
        internal Action<IGpuTexture, byte[]>? OnTextureUpload { get; set; }

        public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height)
            => OnTextureUpload?.Invoke(texture, data);
        public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height,
            uint mipLevel, uint arrayLayer)
            => OnTextureUpload?.Invoke(texture, data);

        // Readback is the one thing a fake genuinely cannot do: there are no pixels behind it. Throwing beats
        // handing back zeros, which would let a snapshot test "pass" against a black image.
        public MappedData Map(IGpuTexture staging, GpuMapMode mode)
            => throw new NotSupportedException("FakeGpuDevice has no pixels to map. Use a real device for readback.");
        public void Unmap(IGpuTexture staging) { }
        public MappedData Map(IGpuBuffer staging, GpuMapMode mode)
            => throw new NotSupportedException("FakeGpuDevice has no memory to map. Use a real device for readback.");
        public void Unmap(IGpuBuffer staging) { }

        internal Action<uint, uint>? OnResizeSwapchain { get; init; }
        internal Action? OnAcquireSwapchainFramebuffer { get; init; }
        public void ResizeSwapchain(uint w, uint h) => OnResizeSwapchain?.Invoke(w, h);
        internal Action? OnPresent { get; init; }
        public void Present() => OnPresent?.Invoke();
        internal Action? OnDispose { get; init; }
        public void Dispose() => OnDispose?.Invoke();
    }

    /// <summary>Hands out the inert resource handles <see cref="FakeGpuDevice"/> is built on.</summary>
    internal sealed class FakeGpuResourceFactory : IGpuResourceFactory
    {
        readonly int _maxColorAttachments;
        internal FakeGpuResourceFactory(int maxColorAttachments = 8) => _maxColorAttachments = maxColorAttachments;
        /// <summary>Every resource set this factory has handed out, in creation order, so a test can ask WHEN one
        /// was freed rather than only whether the count changed. That is the question deferred retirement raises:
        /// a set dropped from a cache and a set actually destroyed are no longer the same moment (#84).</summary>
        internal List<FakeResourceSet> ResourceSets { get; } = new();

        /// <summary>Every texture this factory has handed out, in creation order. Same job as
        /// <see cref="ResourceSets"/>: deferred retirement made "dropped by its owner" and "actually destroyed"
        /// two different moments, so a test asserting WHEN a mid-life unload frees something needs the object
        /// itself and not just a count (<see href="https://github.com/APKiwiOrg/KhaozEngine/issues/383">#383</see>).</summary>
        internal List<FakeTexture> Textures { get; } = new();

        /// <summary>Absolute 1-based texture creation to fail, or zero for no injected failure.</summary>
        internal int ThrowOnTextureCreate { get; set; }
        internal GpuPixelFormat? ThrowOnTextureFormat { get; set; }
        // A description-based fault returns null to let that creation proceed.
        internal Func<GpuTextureDescription, Exception?>? TextureCreationFailure { get; set; }
        internal Func<GpuResourceLayoutDescription, Exception?>? ResourceLayoutCreationFailure { get; set; }
        internal Func<string, Exception?>? FragmentShaderCreationFailure { get; set; }
        internal Func<GpuShaderProgram, Exception?>? CompiledShaderCreationFailure { get; set; }
        internal Func<GpuPipelineDescription, Exception?>? PipelineCreationFailure { get; set; }
        internal Func<GpuPipelineDescription, Exception?>? PipelineReadinessFailure { get; set; }
        internal Func<GpuResourceSetDescription, Exception?>? ResourceSetCreationFailure { get; set; }
        internal Func<IGpuTexture[], Exception?>? FramebufferCreationFailure { get; set; }
        internal int ThrowOnFramebufferCreate { get; set; }
        internal int ThrowOnResourceSetCreate { get; set; }
        /// <summary>Absolute 1-based buffer creation to fail, or zero for no injected failure.</summary>
        internal int ThrowOnBufferCreate { get; set; }
        internal int ThrowOnShaderCreate { get; set; }
        internal int ThrowOnPipelineCreate { get; set; }
        internal List<FakePipeline> Pipelines { get; } = new();

        internal void FailBufferCreationAfter(int successfulCreates) =>
            ThrowOnBufferCreate = Buffers.Count + successfulCreates + 1;
        internal void FailTextureCreationAfter(int successfulCreates) =>
            ThrowOnTextureCreate = Textures.Count + successfulCreates + 1;
        internal void FailResourceSetCreationAfter(int successfulCreates) =>
            ThrowOnResourceSetCreate = ResourceSets.Count + successfulCreates + 1;

        internal void FailSetUsingNextTexture()
        {
            int index = Textures.Count;
            ResourceSetCreationFailure = description =>
                Textures.ElementAtOrDefault(index) is { } texture && description.Resources.Contains(texture)
                    ? new InvalidOperationException() : null;
        }

        internal void FailBufferRangeSet() =>
            ResourceSetCreationFailure = description =>
                description.Resources is [GpuBufferRange] ? new InvalidOperationException() : null;

        bool _failNextEnd;

        /// <summary>The next End on any list this factory handed out throws, once, as a backend's failed End does.
        /// The recording is abandoned and the device's recording slot is free again.</summary>
        internal void FailNextEnd() => _failNextEnd = true;

        internal void EndRecording()
        {
            if (!_failNextEnd) return;
            _failNextEnd = false;
            throw new InvalidOperationException("planned command list End failure");
        }

        /// <summary>Every buffer this factory has handed out, in creation order. See <see cref="Textures"/>.</summary>
        internal List<FakeBuffer> Buffers { get; } = new();
        internal bool StrictBufferDisposal { get; set; }
        internal List<FakeFramebuffer> Framebuffers { get; } = new();

        /// <summary>Every graphics pipeline request with the identity carried by its shader-set handle.</summary>
        internal List<FakeGraphicsPipelineRequest> GraphicsPipelines { get; } = new();
        /// <summary>Every sampler this factory has handed out, in creation order. See <see cref="Textures"/>.</summary>
        internal List<FakeSampler> Samplers { get; } = new();
        internal int SamplerCreateCount => Samplers.Count;
        internal int ResourceLayoutCreateCount { get; private set; }

        /// <summary>How many of <see cref="ResourceSets"/> have been disposed.</summary>
        internal int DisposedResourceSetCount
        {
            get
            {
                int n = 0;
                foreach (FakeResourceSet s in ResourceSets) if (s.Disposed) n++;
                return n;
            }
        }

        /// <summary>How many LIVE sets name a texture that has since been freed. A resource set is immutable, so
        /// a texture swapped out from under one leaves the old handle in it for ever, and the only observable is
        /// the pairing: the set is still bound by its holder and the handle in it is gone. Zero is the only
        /// healthy answer, and a count no test can read is how a use-after-free ships.</summary>
        internal int LiveSetsNamingAFreedTexture
        {
            get
            {
                int n = 0;
                foreach (FakeResourceSet set in ResourceSets)
                {
                    if (set.Disposed) continue;
                    foreach (IGpuBindableResource resource in set.Resources)
                    {
                        if (resource is not FakeTexture { Disposed: true }) continue;
                        n++;
                        break;
                    }
                }
                return n;
            }
        }

        public IGpuBuffer CreateBuffer(in GpuBufferDescription d)
        {
            if (ThrowOnBufferCreate == Buffers.Count + 1)
                throw new InvalidOperationException("planned buffer creation failure");
            var b = new FakeBuffer(d.SizeInBytes, d.StructureByteStride, d.Usage)
            { StrictDisposal = StrictBufferDisposal };
            Buffers.Add(b);
            return b;
        }

        public IGpuTexture CreateTexture(in GpuTextureDescription d)
        {
            if (TextureCreationFailure?.Invoke(d) is { } failure) throw failure;
            if (ThrowOnTextureCreate == Textures.Count + 1 || ThrowOnTextureFormat == d.Format)
                throw new InvalidOperationException("planned texture creation failure");
            var t = new FakeTexture(d.Width, d.Height, d.MipLevels, d.SampleCount, d.Format, d.Usage, d.ArrayLayers,
                d.IsArray);
            Textures.Add(t);
            return t;
        }

        public IGpuFramebuffer CreateFramebuffer(IGpuTexture? depth, params IGpuTexture[] colour)
        {
            if (colour.Length > _maxColorAttachments) throw new InvalidOperationException("Framebuffer exceeds attachment capability.");
            if (ThrowOnFramebufferCreate == Framebuffers.Count + 1)
                throw new InvalidOperationException("the fake refused framebuffer creation");
            if (FramebufferCreationFailure?.Invoke(colour) is { } failure) throw failure;
            var formats = new GpuPixelFormat[colour.Length];
            for (int i = 0; i < colour.Length; i++) formats[i] = colour[i].Format;
            var outputs = new GpuOutputDescription(depth?.Format, formats);
            IGpuTexture? first = colour.Length > 0 ? colour[0] : depth;
            uint w = first?.Width ?? 1, h = first?.Height ?? 1;
            uint samples = first?.SampleCount ?? 1;
            var framebuffer = new FakeFramebuffer(samples > 1 ? outputs.WithSampleCount((int)samples) : outputs, w, h,
                (IGpuTexture[])colour.Clone());
            Framebuffers.Add(framebuffer);
            return framebuffer;
        }

        public IGpuSampler CreateSampler(in GpuSamplerDescription d)
        {
            var sampler = new FakeSampler(d);
            Samplers.Add(sampler);
            return sampler;
        }
        public IGpuResourceLayout CreateResourceLayout(in GpuResourceLayoutDescription d)
        {
            if (ResourceLayoutCreationFailure?.Invoke(d) is { } failure) throw failure;
            ResourceLayoutCreateCount++;
            return new FakeResourceLayout(d);
        }
        public IGpuResourceSet CreateResourceSet(in GpuResourceSetDescription d)
        {
            if (ThrowOnResourceSetCreate == ResourceSets.Count + 1)
                throw new InvalidOperationException("planned resource-set creation failure");
            if (ResourceSetCreationFailure?.Invoke(d) is { } failure) throw failure;
            var set = new FakeResourceSet(d.Resources, d.Layout);
            ResourceSets.Add(set);
            return set;
        }
        public IGpuShaderSet CreateShaders(GpuShaderProgram program)
        {
            if (CompiledShaderCreationFailure?.Invoke(program) is { } failure) throw failure;
            var request = new FakeShaderRequest(ProgramLabel(program, program.Vertex), ProgramLabel(program, program.Fragment), program);
            ShaderRequests.Add(request);
            if (ThrowOnShaderCreate == ShaderRequests.Count)
                throw new InvalidOperationException("planned shader creation failure");
            var shaders = new FakeShaderSet(request.VertexGlsl, request.FragmentGlsl) { Program = program };
            ShaderSets.Add(shaders);
            return shaders;
        }

        // Include the stage in the request label so graphics stages remain distinct.
        static string ProgramLabel(GpuShaderProgram program, GpuShaderStageCode stage) => $"program {program.Id} {stage.EntryPoint}";

        /// <summary>Every shader set handed out, in request order, so a test can ask whether its owner freed it.</summary>
        internal List<FakeShaderSet> ShaderSets { get; } = new();

        /// <summary>Every shader set requested, in request order, whether or not a pipeline was built from it, so a
        /// test can see a program compiled that no pipeline uses.</summary>
        internal List<FakeShaderRequest> ShaderRequests { get; } = new();

        public IGpuPipeline CreateGraphicsPipeline(in GpuPipelineDescription d)
        {
            if (PipelineCreationFailure?.Invoke(d) is { } failure) throw failure;
            if (d.Outputs.Colour.Length > _maxColorAttachments) throw new InvalidOperationException("Pipeline exceeds attachment capability.");
            if (d.ShaderSet is not FakeShaderSet shaders) return new FakePipeline();
            // Every backend refuses a compiled program whose bindings and layouts differ, so the fake does too.
            if (shaders.Program is { } program)
                GpuShaderBindingCheck.RequireMatches(program, d.ResourceLayouts.Select(l => l is IFakeDescribedLayout described
                    ? described.Description
                    : throw new InvalidOperationException("A compiled program's pipeline needs layouts that remember their description.")).ToArray());
            var request = new FakeGraphicsPipelineRequest(shaders.VertexGlsl, shaders.FragmentGlsl, d, shaders.Program);
            GraphicsPipelines.Add(request);
            if (ThrowOnPipelineCreate == GraphicsPipelines.Count)
                throw new InvalidOperationException("planned pipeline creation failure");
            var pipeline = new FakePipeline(request, PipelineReadinessFailure);
            Pipelines.Add(pipeline);
            return pipeline;
        }
        internal Action? OnCreateCommandList { get; set; }

        public IGpuCommandList CreateCommandList()
        {
            OnCreateCommandList?.Invoke();
            var cl = new NullGpuCommandList(this);
            CommandLists.Add(cl);
            return cl;
        }

        /// <summary>Every command list this factory handed out, so a test can walk their recorded mip
        /// generations.</summary>
        internal List<NullGpuCommandList> CommandLists { get; } = new();

        public IGpuComputePipeline CreateComputePipeline(in GpuComputePipelineDescription d)
            => throw new NotSupportedException("FakeGpuDevice reports SupportsCompute = false.");
        public IGpuFence CreateFence()
            => throw new NotSupportedException("FakeGpuDevice reports SupportsCompletionFences = false.");
    }

    internal sealed class FakeBuffer : IGpuBuffer
    {
        internal FakeBuffer(uint sizeInBytes, uint structureByteStride = 0, GpuBufferUsage usage = default)
        {
            SizeInBytes = sizeInBytes;
            StructureByteStride = structureByteStride;
            Usage = usage;
        }
        public uint SizeInBytes { get; }
        internal uint StructureByteStride { get; }
        internal GpuBufferUsage Usage { get; }

        /// <summary>Whether the owner freed this handle, the same one thing <see cref="FakeTexture"/> records and
        /// for the same reason: it is what pins the frame a retired buffer is actually destroyed on.</summary>
        internal bool Disposed => DisposeCalls != 0;

        /// <summary>Buffer destruction attempts, for ownership and retirement assertions.</summary>
        internal int DisposeCalls { get; private set; }

        internal bool StrictDisposal { get; init; }
        internal Action? OnDispose { get; set; }

        public void Dispose()
        {
            if (StrictDisposal && Disposed)
                throw new ObjectDisposedException(nameof(FakeBuffer), "The buffer was already destroyed.");
            OnDispose?.Invoke();
            DisposeCalls++;
        }
    }

    internal sealed class FakeTexture : IGpuTexture
    {
        internal FakeTexture(uint w, uint h, uint mips, uint samples, GpuPixelFormat format,
            GpuTextureUsage usage = GpuTextureUsage.Sampled, uint arrayLayers = 1, bool isArray = false)
        {
            Width = w; Height = h; MipLevels = mips < 1 ? 1 : mips; SampleCount = samples < 1 ? 1 : samples;
            Format = format; Usage = usage; ArrayLayers = arrayLayers < 1 ? 1 : arrayLayers;
            IsArray = isArray || ArrayLayers > 1;
        }

        /// <summary>The layer count the texture was created with, so a test can pin what actually reached the
        /// device rather than what the caller meant.</summary>
        internal uint ArrayLayers { get; }

        /// <summary>The description's <see cref="GpuTextureDescription.IsArray"/>, so a test can pin that a
        /// ONE-layer set reaches the device as a one-layer ARRAY rather than as a padded two-layer one or as a
        /// plain 2D texture (#666).</summary>
        internal bool IsArray { get; }

        /// <summary>The usage flags the texture was created with, so a test can pin that a single-level texture
        /// never declares GenerateMipmaps (the native Vulkan backend refuses generation with nothing to generate).</summary>
        internal GpuTextureUsage Usage { get; }

        public uint Width { get; }
        public uint Height { get; }
        public uint MipLevels { get; }
        public uint SampleCount { get; }
        public GpuPixelFormat Format { get; }

        /// <summary>Whether the owner freed this handle. The one thing the fake records about a texture, because
        /// an unfreed one is a real defect off this harness: the native Vulkan backend reports it at device
        /// teardown as a VUID-vkDestroyDevice-device-05137 object leak (#618).</summary>
        internal bool Disposed { get; private set; }

        internal Action? OnDispose { get; set; }

        /// <summary>How many times it was disposed, so a test can tell one retirement from two.</summary>
        internal int DisposeCalls { get; private set; }

        public void Dispose()
        {
            OnDispose?.Invoke();
            Disposed = true;
            DisposeCalls++;
        }
    }

    internal sealed class FakeFramebuffer : IGpuFramebuffer
    {
        internal FakeFramebuffer(GpuOutputDescription outputs, uint width, uint height, IGpuTexture[]? colour = null)
        {
            Outputs = outputs; Width = width; Height = height;
            Colour = colour ?? Array.Empty<IGpuTexture>();
        }

        public GpuOutputDescription Outputs { get; }
        public uint Width { get; }
        public uint Height { get; }

        /// <summary>The colour attachments the factory was handed, in order, so a test can tell one framebuffer from
        /// another by what it writes. Empty for one built directly.</summary>
        internal IGpuTexture[] Colour { get; }

        /// <summary>Whether the owner freed this framebuffer, to pin the frame a retired one is destroyed on, as
        /// <see cref="FakeResourceSet.Disposed"/> does for a set.</summary>
        internal bool Disposed { get; private set; }

        internal Action? OnDispose { get; set; }
        public void Dispose() { OnDispose?.Invoke(); Disposed = true; }
    }

    /// <summary>An inert sampler that remembers the description it was created from, so a test can tell which filter
    /// and addressing a binding samples through. The device's own point and linear pair carry the default one.</summary>
    internal sealed class FakeSampler(GpuSamplerDescription description = default) : IGpuSampler
    {
        internal GpuSamplerDescription Description { get; } = description;
        internal bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }
    /// <summary>A test layout that remembers the description it was created from.</summary>
    internal interface IFakeDescribedLayout
    {
        GpuResourceLayoutDescription Description { get; }
    }

    internal sealed class FakeResourceLayout(GpuResourceLayoutDescription description = default) : IGpuResourceLayout, IFakeDescribedLayout
    {
        public GpuResourceLayoutDescription Description { get; } = description;
        internal bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    internal sealed class FakeResourceSet : IGpuResourceSet
    {
        // Default empty for the tests that hand a set straight to a backend and never ask what is in it.
        internal FakeResourceSet(IGpuBindableResource[]? resources = null, IGpuResourceLayout? layout = null)
        {
            Resources = resources ?? Array.Empty<IGpuBindableResource>();
            Layout = layout;
        }

        internal IGpuResourceLayout? Layout { get; }

        /// <summary>What was bound into this set, in binding order. Kept because a set outlives the handles in
        /// it: see <see cref="FakeGpuResourceFactory.LiveSetsNamingAFreedTexture"/>.</summary>
        internal IGpuBindableResource[] Resources { get; }

        /// <summary>The resource bound at the layout element named <paramref name="name"/>.</summary>
        internal IGpuBindableResource Bound(string name)
        {
            GpuResourceLayoutElement[] elements = ((FakeResourceLayout)Layout!).Description.Elements;
            int index = Array.FindIndex(elements, element => element.Name == name);
            if (index < 0) throw new ArgumentException($"The layout has no {name} binding.", nameof(name));
            return Resources[index];
        }

        /// <summary>Whether the owner freed this binding. Paired with
        /// <see cref="FakeGpuResourceFactory.ResourceSets"/> to pin the frame a retired set is destroyed on.</summary>
        internal bool Disposed { get; private set; }

        internal int DisposeCount => DisposeCalls;

        internal Action? OnDispose { get; set; }
        internal int DisposeCalls { get; private set; }
        public void Dispose() { DisposeCalls++; OnDispose?.Invoke(); Disposed = true; }
    }

    internal sealed class FakeShaderSet : IGpuShaderSet
    {
        internal FakeShaderSet(string vertexGlsl, string fragmentGlsl)
        {
            VertexGlsl = vertexGlsl;
            FragmentGlsl = fragmentGlsl;
        }

        internal string VertexGlsl { get; }
        internal string FragmentGlsl { get; }
        internal GpuShaderProgram? Program { get; init; }

        /// <summary>Whether the owner freed this program.</summary>
        internal bool Disposed { get; private set; }

        internal Action? OnDispose { get; set; }
        internal int DisposeCount { get; private set; }
        public void Dispose() { OnDispose?.Invoke(); DisposeCount++; Disposed = true; }
    }

    internal readonly record struct FakeShaderRequest(string VertexGlsl, string FragmentGlsl, GpuShaderProgram? Program = null)
    {
        internal string? ProgramId => ProgramIdFor(Program);

        internal static string? ProgramIdFor(GpuShaderProgram? program) => program is { Variant.Length: > 0 }
            ? program.Id + "/" + program.Variant : program?.Id;
    }

    internal readonly record struct FakeGraphicsPipelineRequest(
        string VertexGlsl, string FragmentGlsl, GpuPipelineDescription Description, GpuShaderProgram? Program = null)
    {
        internal string? ProgramId => FakeShaderRequest.ProgramIdFor(Program);
    }
    internal sealed class FakePipeline : IGpuPipeline
    {
        readonly Func<GpuPipelineDescription, Exception?>? _readinessFailure;

        internal FakePipeline(FakeGraphicsPipelineRequest? request = null,
            Func<GpuPipelineDescription, Exception?>? readinessFailure = null)
        {
            Request = request;
            _readinessFailure = readinessFailure;
        }

        /// <summary>The request that built this pipeline, so a test reading which pipelines a pass BOUND can tell
        /// them apart by their shader sources. Null for a pipeline a test made directly.</summary>
        internal FakeGraphicsPipelineRequest? Request { get; }

        internal int DisposeCount { get; private set; }
        internal bool Disposed => DisposeCount != 0;
        internal bool DeviceReady { get; private set; }
        internal Action? OnDispose { get; set; }

        public void EnsureDeviceReady()
        {
            if (Request is { } request && _readinessFailure?.Invoke(request.Description) is { } failure)
                throw failure;
            DeviceReady = true;
        }

        public void Dispose()
        {
            OnDispose?.Invoke();
            DisposeCount++;
        }
    }

    /// <summary>Drops every recorded command. The terminal sink <c>CommandTallyGpuCommandList</c> forwards
    /// to when there is no real device behind it.</summary>
    internal sealed class NullGpuCommandList : IGpuCommandList
    {
        readonly FakeGpuResourceFactory? _factory;
        internal NullGpuCommandList(FakeGpuResourceFactory? factory = null) => _factory = factory;
        internal Action<IGpuPipeline>? PipelineBinding { get; set; }
        internal Action<IGpuBuffer>? BufferUpload { get; set; }
        internal Action<IGpuComputePipeline>? ComputePipelineBinding { get; set; }
        public void Begin() { }
        public void End() => _factory?.EndRecording();
        public void SetFramebuffer(IGpuFramebuffer fb) { }
        public void ClearColorTarget(uint index, Color rgba) { }
        public void ClearDepthStencil(float depth) { }
        public void SetPipeline(IGpuPipeline p) => PipelineBinding?.Invoke(p);
        public void SetGraphicsResourceSet(uint slot, IGpuResourceSet set) { }
        public void SetGraphicsResourceSet(uint slot, IGpuResourceSet set, uint dynamicOffset) { }
        public void SetVertexBuffer(uint slot, IGpuBuffer b) { }
        public void SetVertexBuffer(uint slot, IGpuBuffer b, uint offsetBytes) { }
        public void SetIndexBuffer(IGpuBuffer b, GpuIndexFormat fmt) { }
        public void SetScissorRect(uint index, uint x, uint y, uint w, uint h) { }
        public void SetFullScissorRects() { }
        public void Draw(uint vertexCount, uint instanceCount, uint vertexStart, uint instanceStart) { }
        public void Draw(uint vertexCount) { }
        public void DrawIndexed(uint indexCount, uint instanceCount, uint indexStart, int vertexOffset, uint instanceStart) { }
        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, in T data) where T : unmanaged { }
        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, ReadOnlySpan<T> data) where T : unmanaged => BufferUpload?.Invoke(b);
        public void CopyBuffer(IGpuBuffer src, uint srcOffsetBytes, IGpuBuffer dst, uint dstOffsetBytes, uint sizeInBytes) { }
        public void CopyTexture(IGpuTexture src, IGpuTexture dst) { }
        public void CopyTextureSubresource(IGpuTexture src, uint srcMipLevel, uint srcArrayLayer, IGpuTexture dst, uint width, uint height) { }
        public void CopyTextureSubresource(IGpuTexture src, uint srcMipLevel, uint srcArrayLayer,
            IGpuTexture dst, uint dstMipLevel, uint dstArrayLayer, uint width, uint height)
        { }
        public void GenerateMipmaps(IGpuTexture texture) => MipGenerations.Add(texture);

        /// <summary>Every texture a GenerateMipmaps call named, so a test can pin that a single-level upload
        /// never asks for a generation pass.</summary>
        internal List<IGpuTexture> MipGenerations { get; } = new();
        public void ResolveTexture(IGpuTexture src, IGpuTexture dst) { }
        public void ResolveTexture(IGpuTexture src, IGpuTexture dst, bool preserveSource) { }
        public void SetComputePipeline(IGpuComputePipeline p) => ComputePipelineBinding?.Invoke(p);
        public void SetComputeResourceSet(uint slot, IGpuResourceSet set) { }
        public void SetComputeResourceSet(uint slot, IGpuResourceSet set, uint dynamicOffset) { }
        public void Dispatch(uint groupCountX, uint groupCountY, uint groupCountZ) { }
        internal bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    /// <summary>Shared list of the command kinds <c>CommandTallyGpuCommandList</c> counts. Ordered the way
    /// a failure message reads best: uploads first (the historical regression), then binds, then draws.</summary>
    internal enum GpuCommandKind
    {
        UpdateBuffer,
        SetPipeline,
        SetGraphicsResourceSet,
        SetVertexBuffer,
        SetIndexBuffer,
        SetFramebuffer,
        ClearColorTarget,
        ClearDepthStencil,
        Draw,
        DrawIndexed,
        CopyTexture,
        ResolveTexture,
        Dispatch,
    }

    /// <summary>A tally of recorded commands by kind, with a stable printable form for assertion messages.</summary>
    internal sealed class GpuCommandTally
    {
        readonly Dictionary<GpuCommandKind, int> _counts = new();

        internal void Add(GpuCommandKind kind)
            => _counts[kind] = _counts.TryGetValue(kind, out int n) ? n + 1 : 1;

        internal void Clear() => _counts.Clear();

        internal int this[GpuCommandKind kind] => _counts.TryGetValue(kind, out int n) ? n : 0;

        public override string ToString()
        {
            var parts = new List<string>();
            foreach (GpuCommandKind kind in Enum.GetValues<GpuCommandKind>())
                if (this[kind] > 0) parts.Add($"{kind}={this[kind]}");
            return parts.Count == 0 ? "(nothing recorded)" : string.Join(", ", parts);
        }
    }
}
