using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>A context built over a plain <see cref="IGpuDevice"/>, device-free.</summary>
    public sealed class GpuDeviceContextAdoptionTests
    {
        static GpuBackendSelection Selection(GpuBackendKind kind = GpuBackendKind.Direct3D11)
            => new(kind, GpuBackendSource.UserPreference, null);

        public static TheoryData<GpuBackendKind> EveryBackendKind()
        {
            var data = new TheoryData<GpuBackendKind>();
            foreach (GpuBackendKind kind in Enum.GetValues<GpuBackendKind>()) data.Add(kind);
            return data;
        }

        [Fact]
        public void AdoptedDevice_IsHandedBackAsIs_WithItsSelection()
        {
            var device = new RecordingGpuDevice();
            using var ctx = new GpuDeviceContext(device, Selection(), ownsDevice: true);

            Assert.Same(device, ctx.GpuDevice);
            Assert.Equal(GpuBackendKind.Direct3D11, ctx.Backend);
            Assert.Equal(GpuBackendSource.UserPreference, ctx.Selection.Source);
        }

        /// <summary>
        /// The device and the selection arrive independently here, unlike the Veldrid path, where the wrapper was
        /// built FROM the selection, so the invariant that path gets by construction has to be enforced. A
        /// mismatched pair does not fail the run, it misattributes it: different readers downstream take the kind
        /// from different halves of the pair, so the golden image would be filed under one backend while the
        /// session header names the other.
        /// </summary>
        [Theory]
        [InlineData(GpuBackendKind.Direct3D11, GpuBackendKind.Vulkan)]
        [InlineData(GpuBackendKind.Vulkan, GpuBackendKind.Direct3D11)]
        [InlineData(GpuBackendKind.Metal, GpuBackendKind.OpenGL)]
        public void AdoptedDevice_MustAgreeWithTheSelectionAboutTheBackend(
            GpuBackendKind deviceBackend, GpuBackendKind selectionBackend)
        {
            var device = new RecordingGpuDevice(deviceBackend);

            ArgumentException ex = Assert.Throws<ArgumentException>(
                () => new GpuDeviceContext(device, Selection(selectionBackend), ownsDevice: true));

            Assert.Equal("selection", ex.ParamName);
        }

        /// <summary>
        /// Every member, enumerated rather than listed, because "an adopted device is accepted" is true of every
        /// backend by construction and stays true of one appended later. (Contrast
        /// <c>GpuBackendProvidersTests.RequiresProvider_IsFalse_ForEveryBackendTheEngineBuildsItself</c>, which
        /// spells its members out on purpose: an appended kind is correctly NOT in that set, so enumerating there
        /// would turn a right answer into a red build.)
        /// </summary>
        [Theory]
        [MemberData(nameof(EveryBackendKind))]
        public void AdoptedDevice_IsAcceptedOnEveryBackend_WhenThePairAgrees(GpuBackendKind backend)
        {
            using var ctx = new GpuDeviceContext(new RecordingGpuDevice(backend), Selection(backend), ownsDevice: true);

            Assert.Equal(backend, ctx.Backend);
            Assert.Equal(backend, ctx.GpuDevice.Backend);
        }

        /// <summary>
        /// The context's capabilities ARE the device's, not a second derivation that can drift from them. The two
        /// copies drifted once already (the device name and the sampler feature flags were populated on one and
        /// dropped on the other), and a device the engine built itself has no shared reader to point a second
        /// derivation at, so reading the device is the only form of that rule that survives the move off Veldrid.
        /// </summary>
        [Fact]
        public void Capabilities_AreReadFromTheDevice_FieldForField()
        {
            // Six colour attachments, neither the default nor the guaranteed least, so a copy that drops it shows.
            var device = new RecordingGpuDevice(maxColorAttachments: 6);
            using var ctx = new GpuDeviceContext(device, Selection(), ownsDevice: true);

            GpuCapabilities expected = device.Capabilities;
            GpuCapabilities actual = ctx.Capabilities;

            Assert.Equal(expected.ClipSpaceYInverted, actual.ClipSpaceYInverted);
            Assert.Equal(expected.DepthRangeZeroToOne, actual.DepthRangeZeroToOne);
            Assert.Equal(expected.DeviceName, actual.DeviceName);
            Assert.Equal(expected.SamplerAnisotropy, actual.SamplerAnisotropy);
            Assert.Equal(expected.SamplerLodBias, actual.SamplerLodBias);
            Assert.Equal(expected.MaxMsaaSampleCount, actual.MaxMsaaSampleCount);
            Assert.Equal(expected.SupportedMsaaSampleCounts, actual.SupportedMsaaSampleCounts);
            Assert.Equal(expected.SupportsShadowMaps, actual.SupportsShadowMaps);
            Assert.Equal(expected.SupportsCompute, actual.SupportsCompute);
            Assert.Equal(expected.SupportsCompletionFences, actual.SupportsCompletionFences);
            Assert.Equal(6, expected.MaxColorAttachments);
            Assert.Equal(expected.MaxColorAttachments, actual.MaxColorAttachments);

            // The adapter line a bug report gets read off the same single source.
            Assert.Equal(expected.DeviceName, ctx.AdapterDescription);
        }

        [Fact]
        public void Dispose_DisposesAnOwnedDevice()
        {
            var device = new RecordingGpuDevice();
            var ctx = new GpuDeviceContext(device, Selection(), ownsDevice: true);

            ctx.Dispose();

            Assert.Equal(new[] { nameof(IDisposable.Dispose) }, device.Calls);
        }

        [Fact]
        public void Dispose_TouchesNothingWhenTheContextDoesNotOwnTheDevice()
        {
            var device = new RecordingGpuDevice();
            var ctx = new GpuDeviceContext(device, Selection(), ownsDevice: false);

            ctx.Dispose();

            Assert.Empty(device.Calls);
        }
    }

    /// <summary>
    /// A <see cref="FakeGpuDevice"/> that also records, in order, the teardown calls
    /// <see cref="GpuDeviceContext.Dispose"/> makes on it. Everything else delegates, so it stays exactly as inert
    /// as the fake it wraps and touches no driver.
    /// </summary>
    internal sealed class RecordingGpuDevice : IGpuDevice
    {
        readonly FakeGpuDevice _inner;
        readonly List<string> _calls = new();

        internal RecordingGpuDevice(GpuBackendKind backend = GpuBackendKind.Direct3D11, int maxColorAttachments = 8)
            => _inner = new FakeGpuDevice(backend, maxColorAttachments: maxColorAttachments);

        internal IReadOnlyList<string> Calls => _calls;

        public void Dispose()
        {
            _calls.Add(nameof(Dispose));
            _inner.Dispose();
        }

        public GpuBackendKind Backend => _inner.Backend;
        public GpuCapabilities Capabilities => _inner.Capabilities;
        public IGpuResourceFactory Factory => _inner.Factory;
        public IGpuFramebuffer? SwapchainFramebuffer => _inner.SwapchainFramebuffer;
        public IGpuSampler PointSampler => _inner.PointSampler;
        public IGpuSampler LinearSampler => _inner.LinearSampler;

        public bool SyncToVerticalBlank
        {
            get => _inner.SyncToVerticalBlank;
            set => _inner.SyncToVerticalBlank = value;
        }

        public void Submit(IGpuCommandList cl) => _inner.Submit(cl);
        public void Submit(IGpuCommandList cl, IGpuFence fence) => _inner.Submit(cl, fence);
        public void Submit(IGpuCommandList cl, ReadOnlySpan<IGpuFence> completions) => _inner.Submit(cl, completions);
        public void WaitForIdle() => _inner.WaitForIdle();

        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, ReadOnlySpan<T> data) where T : unmanaged
            => _inner.UpdateBuffer(b, offsetBytes, data);
        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, T[] data) where T : unmanaged
            => _inner.UpdateBuffer(b, offsetBytes, data);
        public void UpdateBuffer<T>(IGpuBuffer b, uint offsetBytes, in T data) where T : unmanaged
            => _inner.UpdateBuffer(b, offsetBytes, in data);

        public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height)
            => _inner.UpdateTexture(texture, data, x, y, width, height);
        public void UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height,
            uint mipLevel, uint arrayLayer)
            => _inner.UpdateTexture(texture, data, x, y, width, height, mipLevel, arrayLayer);

        public MappedData Map(IGpuTexture staging, GpuMapMode mode) => _inner.Map(staging, mode);
        public void Unmap(IGpuTexture staging) => _inner.Unmap(staging);
        public MappedData Map(IGpuBuffer staging, GpuMapMode mode) => _inner.Map(staging, mode);
        public void Unmap(IGpuBuffer staging) => _inner.Unmap(staging);

        public void ResizeSwapchain(uint w, uint h) => _inner.ResizeSwapchain(w, h);
        public void Present() => _inner.Present();
    }
}
