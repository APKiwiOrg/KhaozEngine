using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    // Base is the pre-S4 control at a5bd9d17d, which only the frozen-provider probe replays.
    internal enum TransferProvider { Base, Control, Candidate }

    // Records means the witness saw a copy, blit or resolve. Returns means the call came back without one.
    enum TransferOutcome { Refuses, Records, Returns, Faults, Undefined }

    enum TransferWhy
    {
        None,
        RecordingStateFirst,
        SingleSampleTransfer,
        ImageSubresource,
        CorrectedDepthStride,
        OpenMapAdmission,
        CandidateOnlyCheck,
        OperandDisposal,
    }

    enum ListState { Open, Unbegun, Sealed, Disposed }

    sealed record TransferExpect(TransferOutcome Outcome, Action<Action, TransferProvider> Verify);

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

        internal IGpuTexture Texture(GpuTextureUsage usage, uint width = 2, uint height = 2, uint mips = 1,
            uint layers = 1, uint samples = 1, GpuPixelFormat format = MipFormat)
            => Own(device.Factory.CreateTexture(new(width, height, format, usage, mips, layers, samples)));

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

        internal IGpuBuffer Buffer(GpuBufferUsage usage) => Own(device.Factory.CreateBuffer(new(16, usage)));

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
            var framebuffer = Own(device.Factory.CreateFramebuffer(null, Texture(GpuTextureUsage.RenderTarget)));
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

        T Own<T>(T resource) where T : IDisposable
        {
            _owned.Add(resource);
            return resource;
        }
    }

    const string CopyContext = "a native Vulkan texture copy";
    const string SubresourceContext = "a native Vulkan subresource copy";
    const string ResolveContext = "a native Vulkan multisample resolve";
    const string MipContext = "a native Vulkan mip generation";
    const string AccessContext = "texture access";

    static readonly TransferExpect Records = new(TransferOutcome.Records, (act, _) => act());
    static readonly TransferExpect Returns = new(TransferOutcome.Returns, (act, _) => act());
    static readonly TransferExpect Faults = new(TransferOutcome.Faults, (act, _) => Assert.Throws<IndexOutOfRangeException>(act));
    static readonly TransferExpect Undefined = new(TransferOutcome.Undefined, (_, _) => { });
    static readonly TransferExpect NotRecording = Refuses((act, _) =>
    {
        var refusal = Assert.Throws<GpuRecordingStateException>(act);
        Assert.Equal(GpuRecordingStateRefusal.CommandOutsideRecording, refusal.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
        Assert.Equal("This command", refusal.Command);
    });
    static readonly TransferExpect ListReleased = Refuses((act, provider) =>
    {
        var refusal = Assert.ThrowsAny<ObjectDisposedException>(act);
        if (provider == TransferProvider.Candidate) AssertReleased(refusal, "command list");
        else Assert.IsType<ObjectDisposedException>(refusal);
    });
    static readonly TransferExpect Unavailable = Refuses((act, _) =>
    {
        var refusal = Assert.Throws<VulkanFeatureException>(act);
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, refusal.Reason);
        Assert.Equal(nameof(IGpuCommandList.GenerateMipmaps), refusal.FeatureName);
    });
    static readonly TransferExpect StagingRequired = Refuses((act, _) =>
    {
        var refusal = Assert.Throws<GpuStagingMapArgumentException>(act);
        Assert.Equal(GpuStagingMapRefusal.StagingUsageRequired, refusal.Reason);
        Assert.Equal("staging", refusal.ParamName);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
        Assert.Equal("texture", refusal.ResourceKind);
        Assert.Equal(GpuTextureUsage.Staging, refusal.RequiredTextureUsage);
    });

    static TransferExpect Refuses(Action<Action, TransferProvider> verify) => new(TransferOutcome.Refuses, verify);

    static void AssertReleased(ObjectDisposedException thrown, string kind)
    {
        var refusal = Assert.IsType<GpuResourceOwnershipDisposedException>(thrown);
        Assert.Equal(GpuResourceOwnershipRefusal.NativeHandleReleased, refusal.Reason);
        Assert.Equal((kind, kind), (refusal.NativeHandleKind, refusal.ResourceKind));
        Assert.False(string.IsNullOrEmpty(refusal.Context));
        Assert.False(string.IsNullOrEmpty(refusal.ObjectName));
    }

    static TransferExpect OperandReleased(string kind = "texture")
        => Refuses((act, _) => AssertReleased(Assert.ThrowsAny<ObjectDisposedException>(act), kind));

    // The expected type is each provider's own class, and the control names none for a fence.
    static TransferExpect Operand(GpuResourceOwnershipRefusal reason, string context, Type? actual,
        string parameter = "texture", string kind = "texture") => Refuses((act, provider) =>
    {
        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(act);
        Assert.Equal(reason, refusal.Reason);
        Assert.Equal(parameter, refusal.ParamName);
        Assert.Equal(kind, refusal.ResourceKind);
        Assert.Equal(context, refusal.Context);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.ExpectedBackend);
        Assert.Equal(actual, refusal.ActualType);
        bool candidate = provider == TransferProvider.Candidate;
        Assert.Equal(kind == "fence" ? (candidate ? typeof(CppGpuFence) : null)
            : candidate ? typeof(CppGpuTexture) : typeof(VulkanTexture), refusal.ExpectedType);
    });

    static TransferExpect Missing(string context) => Operand(GpuResourceOwnershipRefusal.MissingResource, context, null);

    static TransferExpect Foreign(string context)
        => Operand(GpuResourceOwnershipRefusal.ForeignBackend, context, typeof(ForeignTexture));

    static TransferExpect Null(string parameter)
        => Refuses((act, _) => Assert.Equal(parameter, Assert.Throws<ArgumentNullException>(act).ParamName));

    static TransferExpect Argument(string parameter)
        => Refuses((act, _) => Assert.Equal(parameter, Assert.Throws<ArgumentException>(act).ParamName));

    static TransferExpect Region(string parameter, uint origin) => Refuses((act, _) =>
    {
        var refusal = Assert.Throws<ArgumentOutOfRangeException>(act);
        Assert.Equal(parameter, refusal.ParamName);
        Assert.Equal(origin, refusal.ActualValue);
    });

    // The pre-S4 control left the side unset, and only refused a staging side.
    static TransferExpect Plane(string side, uint mip, uint layer, uint mips = 1, uint layers = 1) => Refuses((act, provider) =>
    {
        var refusal = Assert.Throws<GpuTextureTransferRangeException>(act);
        Assert.Equal(GpuTextureTransferRefusal.SubresourceOutOfRange, refusal.Reason);
        Assert.Equal(mip >= mips ? "mipLevel" : "arrayLayer", refusal.ParamName);
        Assert.Equal(mip >= mips ? mip : layer, refusal.ActualValue);
        Assert.Equal((mip, layer, mips, layers),
            (refusal.MipLevel, refusal.ArrayLayer, refusal.MipLevels, refusal.ArrayLayers));
        Assert.Equal(provider == TransferProvider.Base ? null : side, refusal.Side);
    });

    // An upload names only the axis it refuses.
    static TransferExpect UploadPlane(string parameter, uint index, uint count) => Refuses((act, _) =>
    {
        var refusal = Assert.Throws<GpuTextureTransferRangeException>(act);
        Assert.Equal(GpuTextureTransferRefusal.SubresourceOutOfRange, refusal.Reason);
        Assert.Equal(parameter, refusal.ParamName);
        Assert.Equal(index, refusal.ActualValue);
        bool mip = parameter == "mipLevel";
        Assert.Equal((mip ? index : null, mip ? count : null, mip ? null : index, mip ? null : count),
            (refusal.MipLevel, refusal.MipLevels, refusal.ArrayLayer, refusal.ArrayLayers));
        Assert.Null(refusal.Side);
    });

    static TransferExpect Transfer(GpuTextureTransferRefusal reason, string parameter,
        Func<GpuTextureTransferArgumentException, object> identifiers, object expected) => Refuses((act, _) =>
    {
        var refusal = Assert.Throws<GpuTextureTransferArgumentException>(act);
        Assert.Equal(reason, refusal.Reason);
        Assert.Equal(parameter, refusal.ParamName);
        Assert.Equal(expected, identifiers(refusal));
    });

    static TransferExpect Multisampled(string parameter, uint source, uint destination)
        => Transfer(GpuTextureTransferRefusal.MultisampledTransferImage, parameter,
            e => (e.SourceSampleCount, e.DestinationSampleCount), ((uint?)source, (uint?)destination));

    // Every row copies from a 2x2 texture, and a destination differs from it in one property at most.
    static TransferExpect ShapeMismatch(uint destinationWidth = 2, uint sourceMips = 1, uint sourceLayers = 1,
        GpuPixelFormat destinationFormat = MipFormat)
        => Transfer(GpuTextureTransferRefusal.TextureShapeMismatch, "destination",
            e => (e.SourceWidth, e.SourceHeight, e.SourceFormat, e.SourceMipLevels, e.SourceArrayLayers,
                e.DestinationWidth, e.DestinationHeight, e.DestinationFormat, e.DestinationMipLevels, e.DestinationArrayLayers),
            ((uint?)2, (uint?)2, (GpuPixelFormat?)MipFormat, (uint?)sourceMips, (uint?)sourceLayers,
                (uint?)destinationWidth, (uint?)2, (GpuPixelFormat?)destinationFormat, (uint?)1, (uint?)1));

    // Every row resolves from a 2x2 texture into a square one.
    static TransferExpect ResolveMismatch(uint source, uint destination, bool sourceStaging = false,
        bool destinationStaging = false, uint destinationSize = 2, GpuPixelFormat sourceFormat = MipFormat,
        GpuPixelFormat? destinationFormat = null)
        => Transfer(GpuTextureTransferRefusal.ResolveShapeMismatch, "destination",
            e => (e.SourceSampleCount, e.DestinationSampleCount, e.SourceWidth, e.SourceHeight, e.DestinationWidth,
                e.DestinationHeight, e.SourceFormat, e.DestinationFormat, e.SourceIsStaging, e.DestinationIsStaging),
            ((uint?)source, (uint?)destination, (uint?)2, (uint?)2, (uint?)destinationSize, (uint?)destinationSize,
                (GpuPixelFormat?)sourceFormat, (GpuPixelFormat?)(destinationFormat ?? sourceFormat),
                (bool?)sourceStaging, (bool?)destinationStaging));

    static TransferExpect MipChain(uint mips, bool staging)
        => Transfer(GpuTextureTransferRefusal.MipChainRequired, "texture",
            e => (e.MipLevels, e.IsStaging, e.NativeHandleMissing), ((uint?)mips, (bool?)staging, (bool?)staging));

    static TransferExpect MapState(GpuStagingMapRefusal reason, GpuMapMode? existing = null,
        GpuMapMode? requested = null, string? command = null) => Refuses((act, _) =>
    {
        var refusal = Assert.Throws<GpuStagingMapStateException>(act);
        Assert.Equal(reason, refusal.Reason);
        if (reason == GpuStagingMapRefusal.CompletionNotSignaled)
        {
            Assert.Equal(nameof(IGpuFencedReadback.MapForRead), refusal.Command);
            return;
        }
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
        if (reason == GpuStagingMapRefusal.NotMapped) return;
        Assert.Equal(existing, refusal.ExistingMode);
        if (reason == GpuStagingMapRefusal.AlreadyMapped) Assert.Equal(requested, refusal.RequestedMode);
        else Assert.Equal(command, refusal.Command);
    });

    static void VerifyTransferMatrix(IGpuDevice device, CandidateFixture fixture, TransferProvider provider)
    {
        var rows = TransferRows(device);
        Assert.NotEmpty(rows);
        Assert.All(rows, row =>
        {
            Assert.True(row.Control is null ? row.Change == TransferWhy.None : row.Change switch
            {
                TransferWhy.CorrectedDepthStride => true,
                TransferWhy.OpenMapAdmission => row.Base.Outcome == TransferOutcome.Refuses &&
                    row.Control.Outcome == TransferOutcome.Refuses,
                TransferWhy.RecordingStateFirst => row.Base.Outcome == TransferOutcome.Faults,
                TransferWhy.SingleSampleTransfer or TransferWhy.ImageSubresource => row.Base.Outcome == TransferOutcome.Records,
                _ => false,
            }, row.Name);
            var control = row.Control ?? row.Base;
            Assert.True(row.Candidate is null ? row.Difference == TransferWhy.None : row.Difference switch
            {
                TransferWhy.OperandDisposal => true,
                TransferWhy.CandidateOnlyCheck => control.Outcome is TransferOutcome.Records or TransferOutcome.Returns,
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
            bool withheld = provider != TransferProvider.Candidate || expected.Outcome == TransferOutcome.Refuses;
            fixture.Invoke(withheld ? CandidateFixture.Command.WitnessRecordedCommands
                : CandidateFixture.Command.ObserveRecordedCommands);
            (uint Commands, uint Transfers) recorded;
            try
            {
                expected.Verify(act, provider);
            }
            catch (Exception failure)
            {
                throw new InvalidOperationException($"Transfer row '{row.Name}' on {provider}.", failure);
            }
            finally
            {
                recorded = fixture.RecordedCommands();
                stage.Finish(!withheld || recorded.Commands == 0);
            }
            string seen = $"Transfer row '{row.Name}' on {provider} recorded {recorded.Commands} commands and {recorded.Transfers} transfers.";
            if (expected.Outcome == TransferOutcome.Refuses && provider != TransferProvider.Base)
                Assert.True(recorded.Commands == 0, seen);
            if (expected.Outcome == TransferOutcome.Records) Assert.True(recorded.Transfers > 0, seen);
            if (expected.Outcome == TransferOutcome.Returns) Assert.True(recorded.Transfers == 0, seen);
        });
        if (provider != TransferProvider.Base) AssertTextureParityValidated(device);
    }
}
