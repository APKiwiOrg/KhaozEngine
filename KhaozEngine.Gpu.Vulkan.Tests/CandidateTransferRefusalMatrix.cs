using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    // Base is the pre-S4 control at a5bd9d17d, which only the frozen-provider probe replays.
    internal enum TransferProvider { Base, Control, Candidate }

    enum TransferOutcome { Refuses, Accepts, Faults, Undefined }

    enum TransferWhy
    {
        None,
        RecordingStateFirst,
        SingleSampleTransfer,
        ImageSubresource,
        CorrectedDepthStride,
        CandidateOnlyCheck,
        OperandDisposal,
        LockFreeMapState,
    }

    enum ListState { Open, Unbegun, Sealed, Disposed }

    sealed record TransferExpect(TransferOutcome Outcome, Action<Action> Verify);

    sealed record TransferRow(string Name, Func<TransferStage, Action> Arrange, TransferExpect Base,
        TransferExpect? Control = null, TransferWhy Change = TransferWhy.None, TransferExpect? Candidate = null,
        TransferWhy Difference = TransferWhy.None);

    sealed class ForeignTexture : IGpuTexture
    {
        public uint Width => 2;
        public uint Height => 2;
        public uint MipLevels => 1;
        public uint SampleCount => 1;
        public GpuPixelFormat Format => MipFormat;
        public void Dispose() { }
    }

    sealed class ForeignFence : IGpuFence
    {
        public bool Signaled => true;
        public void Reset() { }
        public void Dispose() { }
    }

    sealed class TransferStage(IGpuDevice device) : IDisposable
    {
        readonly List<IDisposable> _owned = [];
        readonly List<IGpuTexture> _mapped = [];
        IGpuCommandList? _list;
        bool _recording;

        internal IGpuDevice Device => device;

        internal IGpuTexture Texture(GpuTextureUsage usage, uint width = 2, uint height = 2, uint mips = 1,
            uint layers = 1, uint samples = 1, GpuPixelFormat format = MipFormat)
        {
            var texture = device.Factory.CreateTexture(new(width, height, format, usage, mips, layers, samples));
            _owned.Add(texture);
            return texture;
        }

        internal IGpuTexture Released(GpuTextureUsage usage, uint samples = 1)
        {
            var texture = device.Factory.CreateTexture(new(2, 2, MipFormat, usage, sampleCount: samples));
            texture.Dispose();
            return texture;
        }

        internal IGpuTexture Mapped(GpuMapMode mode = GpuMapMode.Write, uint samples = 1)
        {
            var texture = Texture(GpuTextureUsage.Staging, samples: samples);
            device.Map(texture, mode);
            _mapped.Add(texture);
            return texture;
        }

        internal IGpuFence Fence(bool released = false)
        {
            var fence = device.Factory.CreateFence();
            if (released) fence.Dispose();
            else _owned.Add(fence);
            return fence;
        }

        internal IGpuBuffer Buffer(GpuBufferUsage usage)
        {
            var buffer = device.Factory.CreateBuffer(new(16, usage));
            _owned.Add(buffer);
            return buffer;
        }

        // An open list carries a pending clear, so a refusal that ended the pass would record it.
        internal IGpuCommandList List(ListState state = ListState.Open)
        {
            var list = device.Factory.CreateCommandList();
            if (state == ListState.Disposed)
            {
                list.Dispose();
                return list;
            }
            _list = list;
            if (state == ListState.Unbegun) return list;
            list.Begin();
            if (state == ListState.Sealed)
            {
                list.End();
                return list;
            }
            var framebuffer = device.Factory.CreateFramebuffer(null, Texture(GpuTextureUsage.RenderTarget));
            _owned.Add(framebuffer);
            list.SetFramebuffer(framebuffer);
            list.ClearColorTarget(0, Color.FromBytes(1, 2, 3));
            _recording = true;
            return list;
        }

        // A list whose commands the witness withheld is discarded unsealed.
        internal void Finish(bool seal)
        {
            if (_recording && seal) _list!.End();
            _list?.Dispose();
            _list = null;
        }

        public void Dispose()
        {
            foreach (var texture in _mapped) device.Unmap(texture);
            foreach (var owned in _owned) owned.Dispose();
        }
    }

    static readonly TransferExpect Accepts = new(TransferOutcome.Accepts, act => act());
    static readonly TransferExpect Faults = new(TransferOutcome.Faults, act => Assert.Throws<IndexOutOfRangeException>(act));
    static readonly TransferExpect Undefined = new(TransferOutcome.Undefined, _ => { });
    static readonly TransferExpect NotRecording = Refuses(act => Assert.Equal(
        GpuRecordingStateRefusal.CommandOutsideRecording, Assert.Throws<GpuRecordingStateException>(act).Reason));
    static readonly TransferExpect ListReleased = Refuses(act => Assert.ThrowsAny<ObjectDisposedException>(act));
    static readonly TransferExpect Missing = Operand(GpuResourceOwnershipRefusal.MissingResource);
    static readonly TransferExpect Foreign = Operand(GpuResourceOwnershipRefusal.ForeignBackend);
    static readonly TransferExpect OperandReleased = Refuses(act => Assert.Equal(
        GpuResourceOwnershipRefusal.NativeHandleReleased, Assert.Throws<GpuResourceOwnershipDisposedException>(act).Reason));
    static readonly TransferExpect Unavailable = Refuses(act => Assert.Equal(
        VulkanFeatureRefusal.CandidateFeatureUnavailable, Assert.Throws<VulkanFeatureException>(act).Reason));
    static readonly TransferExpect StagingRequired = Refuses(act =>
    {
        var refusal = Assert.Throws<GpuStagingMapArgumentException>(act);
        Assert.Equal(GpuStagingMapRefusal.StagingUsageRequired, refusal.Reason);
        Assert.Equal("staging", refusal.ParamName);
        Assert.Equal(GpuTextureUsage.Staging, refusal.RequiredTextureUsage);
    });

    static TransferExpect Refuses(Action<Action> verify) => new(TransferOutcome.Refuses, verify);

    static TransferExpect Operand(GpuResourceOwnershipRefusal reason, string parameter = "texture") => Refuses(act =>
    {
        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(act);
        Assert.Equal(reason, refusal.Reason);
        Assert.Equal(parameter, refusal.ParamName);
    });

    static TransferExpect Null(string parameter)
        => Refuses(act => Assert.Equal(parameter, Assert.Throws<ArgumentNullException>(act).ParamName));

    static TransferExpect Argument(string parameter)
        => Refuses(act => Assert.Equal(parameter, Assert.Throws<ArgumentException>(act).ParamName));

    static TransferExpect Region(string parameter, uint origin) => Refuses(act =>
    {
        var refusal = Assert.Throws<ArgumentOutOfRangeException>(act);
        Assert.Equal(parameter, refusal.ParamName);
        Assert.Equal(origin, refusal.ActualValue);
    });

    static TransferExpect Plane(uint mip, uint layer, uint mips = 1, uint layers = 1) => Refuses(act =>
    {
        var refusal = Assert.Throws<GpuTextureTransferRangeException>(act);
        Assert.Equal(GpuTextureTransferRefusal.SubresourceOutOfRange, refusal.Reason);
        Assert.Equal(mip >= mips ? "mipLevel" : "arrayLayer", refusal.ParamName);
        Assert.Equal((mip, layer, mips, layers),
            (refusal.MipLevel, refusal.ArrayLayer, refusal.MipLevels, refusal.ArrayLayers));
    });

    // An upload names only the axis it refuses.
    static TransferExpect UploadPlane(string parameter, uint index, uint count) => Refuses(act =>
    {
        var refusal = Assert.Throws<GpuTextureTransferRangeException>(act);
        Assert.Equal(GpuTextureTransferRefusal.SubresourceOutOfRange, refusal.Reason);
        Assert.Equal(parameter, refusal.ParamName);
        Assert.Equal((index, count), parameter == "mipLevel" ? (refusal.MipLevel, refusal.MipLevels)
            : (refusal.ArrayLayer, refusal.ArrayLayers));
    });

    static TransferExpect Transfer(GpuTextureTransferRefusal reason, string parameter,
        Func<GpuTextureTransferArgumentException, object> identifiers, object expected) => Refuses(act =>
    {
        var refusal = Assert.Throws<GpuTextureTransferArgumentException>(act);
        Assert.Equal(reason, refusal.Reason);
        Assert.Equal(parameter, refusal.ParamName);
        Assert.Equal(expected, identifiers(refusal));
    });

    static TransferExpect Multisampled(string parameter, uint source, uint destination)
        => Transfer(GpuTextureTransferRefusal.MultisampledTransferImage, parameter,
            e => (e.SourceSampleCount, e.DestinationSampleCount), ((uint?)source, (uint?)destination));

    static TransferExpect ShapeMismatch(uint destinationWidth = 2, uint sourceMips = 1, uint sourceLayers = 1,
        GpuPixelFormat destinationFormat = MipFormat)
        => Transfer(GpuTextureTransferRefusal.TextureShapeMismatch, "destination",
            e => (e.SourceWidth, e.DestinationWidth, e.SourceMipLevels, e.SourceArrayLayers, e.SourceFormat, e.DestinationFormat),
            ((uint?)2, (uint?)destinationWidth, (uint?)sourceMips, (uint?)sourceLayers, (GpuPixelFormat?)MipFormat,
                (GpuPixelFormat?)destinationFormat));

    static TransferExpect ResolveMismatch(uint source, uint destination, bool sourceStaging = false,
        bool destinationStaging = false, uint destinationWidth = 2, GpuPixelFormat destinationFormat = MipFormat)
        => Transfer(GpuTextureTransferRefusal.ResolveShapeMismatch, "destination",
            e => (e.SourceSampleCount, e.DestinationSampleCount, e.SourceIsStaging, e.DestinationIsStaging,
                e.DestinationWidth, e.DestinationFormat),
            ((uint?)source, (uint?)destination, (bool?)sourceStaging, (bool?)destinationStaging,
                (uint?)destinationWidth, (GpuPixelFormat?)destinationFormat));

    static TransferExpect MipChain(uint mips, bool staging)
        => Transfer(GpuTextureTransferRefusal.MipChainRequired, "texture", e => (e.MipLevels, e.IsStaging),
            ((uint?)mips, (bool?)staging));

    static TransferExpect MapState(GpuStagingMapRefusal reason, GpuMapMode? existing = null,
        GpuMapMode? requested = null) => Refuses(act =>
    {
        var refusal = Assert.Throws<GpuStagingMapStateException>(act);
        Assert.Equal(reason, refusal.Reason);
        if (existing is not null) Assert.Equal(existing, refusal.ExistingMode);
        if (requested is not null) Assert.Equal(requested, refusal.RequestedMode);
    });

    static void VerifyTransferMatrix(IGpuDevice device, CandidateFixture fixture, TransferProvider provider)
    {
        var rows = TransferRows(device);
        Assert.NotEmpty(rows);
        Assert.All(rows, row =>
        {
            // A changed control row reached the driver or faulted before S4, or falls under R109.
            Assert.True(row.Control is null ? row.Change == TransferWhy.None : row.Change switch
            {
                TransferWhy.CorrectedDepthStride => true,
                TransferWhy.RecordingStateFirst => row.Base.Outcome == TransferOutcome.Faults,
                TransferWhy.SingleSampleTransfer or TransferWhy.ImageSubresource => row.Base.Outcome == TransferOutcome.Accepts,
                _ => false,
            }, row.Name);
            var control = row.Control ?? row.Base;
            Assert.True(row.Candidate is null ? row.Difference == TransferWhy.None : row.Difference switch
            {
                TransferWhy.OperandDisposal or TransferWhy.LockFreeMapState => true,
                TransferWhy.CandidateOnlyCheck => control.Outcome == TransferOutcome.Accepts,
                _ => false,
            }, row.Name);

            var expected = provider switch
            {
                TransferProvider.Base => row.Base,
                TransferProvider.Control => control,
                _ => row.Candidate ?? control,
            };
            if (expected.Outcome == TransferOutcome.Undefined) return;

            using var stage = new TransferStage(device);
            var act = row.Arrange(stage);
            // The control accepts misuse the witness must withhold, while every transfer the candidate accepts is valid.
            if (provider != TransferProvider.Candidate || expected.Outcome == TransferOutcome.Refuses)
                fixture.Invoke(CandidateFixture.Command.WitnessRecordedCommands);
            uint recorded;
            try
            {
                expected.Verify(act);
            }
            catch (Exception failure)
            {
                throw new InvalidOperationException($"Transfer row '{row.Name}' on {provider}.", failure);
            }
            finally
            {
                recorded = fixture.RecordedCommands();
                stage.Finish(recorded == 0);
            }
            if (expected.Outcome == TransferOutcome.Refuses && provider != TransferProvider.Base)
                Assert.True(recorded == 0, $"Transfer row '{row.Name}' recorded {recorded} commands before refusing.");
        });
        if (provider != TransferProvider.Base) AssertTextureParityValidated(device);
    }
}
