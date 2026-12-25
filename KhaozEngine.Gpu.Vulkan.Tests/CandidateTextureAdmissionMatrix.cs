using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    // Image and Buffer mark the allocation reached by the pre-S4 control at a5bd9d17d.
    enum BaseAdmission { SampleCount, Shape, MixedStaging, ImageFormat, StagingFormat, StagingSize, Overflow, Image, Buffer }

    enum AdmissionChange { None, ExcessMips, CorrectedDepthStride, UnknownUsage, PaddedBuffer, BufferRequest }

    sealed record AdmissionRow(string Name, GpuTextureDescription Description, BaseAdmission Prior, AdmissionChange Change = AdmissionChange.None);

    static void VerifyTextureMatrix(IGpuDevice device, CandidateFixture fixture, bool managed)
    {
        const GpuTextureUsage sampled = GpuTextureUsage.Sampled;
        const GpuTextureUsage cube = sampled | GpuTextureUsage.Cubemap;
        const GpuTextureUsage staging = GpuTextureUsage.Staging;
        const GpuTextureUsage denied = sampled | GpuTextureUsage.Storage;
        const GpuPixelFormat unknown = (GpuPixelFormat)int.MaxValue;
        var rows = new AdmissionRow[]
        {
            new("unsupported samples before shape", new(0, 1, MipFormat, sampled, sampleCount: 3), BaseAdmission.SampleCount),
            new("unknown image format", new(1, 1, unknown, sampled), BaseAdmission.ImageFormat),
            new("unknown staging format before mips", new(1, 1, unknown, staging, 2), BaseAdmission.StagingFormat),
            new("zero width", new(0, 1, MipFormat, sampled), BaseAdmission.Shape),
            new("zero height before format", new(1, 0, unknown, sampled), BaseAdmission.Shape),
            new("zero mip levels", new(1, 1, MipFormat, sampled, 0), BaseAdmission.Shape),
            new("zero layers", new(1, 1, MipFormat, sampled, arrayLayers: 0), BaseAdmission.Shape),
            new("zero layers before excess mips", new(1, 1, MipFormat, sampled, 2, 0), BaseAdmission.Shape),
            new("zero layers before mixed staging", new(1, 1, MipFormat, staging | sampled, arrayLayers: 0), BaseAdmission.Shape),
            new("mixed staging", new(1, 1, MipFormat, staging | sampled), BaseAdmission.MixedStaging),
            new("mixed staging before excess mips", new(1, 1, MipFormat, staging | sampled, 2), BaseAdmission.MixedStaging),
            new("mixed staging before unknown usage", new(1, 1, MipFormat, staging | (GpuTextureUsage)128), BaseAdmission.MixedStaging),
            new("mixed staging before format", new(1, 1, unknown, staging | sampled), BaseAdmission.MixedStaging),
            new("format before nonsquare cube", new(2, 1, unknown, cube), BaseAdmission.ImageFormat),
            new("format before unknown usage", new(1, 1, unknown, (GpuTextureUsage)128), BaseAdmission.ImageFormat),
            new("R109 corrected D32S8 depth stride (#2028)", new(1, 1, GpuPixelFormat.D32FloatS8UInt, staging, 2, 500_000_000),
                BaseAdmission.StagingSize, AdmissionChange.CorrectedDepthStride),
            new("candidate padded staging limit", new(1, 1, GpuPixelFormat.R8UNorm, staging, arrayLayers: 1u << 30),
                BaseAdmission.Buffer, AdmissionChange.PaddedBuffer),
            new("aligned staging fits just below the mapping limit", new(4, 1, GpuPixelFormat.R8UNorm, staging, arrayLayers: (1u << 30) - 1),
                BaseAdmission.Buffer, AdmissionChange.BufferRequest),
            new("oversized staging mapping", new(1u << 30, 1, MipFormat, staging), BaseAdmission.StagingSize),
            new("staging size before excess mips", new(1, 1, MipFormat, staging, 2, 1u << 29), BaseAdmission.StagingSize),
            new("staging byte overflow", new(uint.MaxValue, uint.MaxValue, MipFormat, staging, 33), BaseAdmission.Overflow),
            new("oversized image", new(uint.MaxValue, 1, MipFormat, sampled), BaseAdmission.Image),
            new("unknown usage", new(1, 1, MipFormat, (GpuTextureUsage)128), BaseAdmission.Image, AdmissionChange.UnknownUsage),
            new("color and depth", new(1, 1, MipFormat, GpuTextureUsage.RenderTarget | GpuTextureUsage.DepthStencil), BaseAdmission.Image),
            new("color format as depth", new(1, 1, MipFormat, GpuTextureUsage.DepthStencil), BaseAdmission.Image),
            new("depth format as color", new(1, 1, GpuPixelFormat.D32FloatS8UInt, sampled), BaseAdmission.Image),
            new("depth mip generation", new(2, 2, GpuPixelFormat.R32Float, GpuTextureUsage.DepthStencil | GpuTextureUsage.GenerateMipmaps), BaseAdmission.Image),
            new("nonsquare cube", new(2, 1, MipFormat, cube), BaseAdmission.Image),
            new("nonsquare cube before excess mips", new(2, 1, MipFormat, cube, 3), BaseAdmission.Image),
            new("cube array feature", new(1, 1, MipFormat, cube, arrayLayers: 2), BaseAdmission.Image),
            new("unrepresentable cube face count", new(1, 1, MipFormat, cube, arrayLayers: uint.MaxValue), BaseAdmission.Image),
            new("multisampled mips", new(2, 2, MipFormat, sampled, 2, sampleCount: 4), BaseAdmission.Image),
            new("multisampled cube", new(2, 2, MipFormat, cube, sampleCount: 4), BaseAdmission.Image),
            new("multisampled storage", new(2, 2, MipFormat, GpuTextureUsage.Storage, sampleCount: 4), BaseAdmission.Image),
            new("multisampled mip generation", new(2, 2, MipFormat, GpuTextureUsage.GenerateMipmaps, sampleCount: 4), BaseAdmission.Image),
            new("excess mips", new(1, 1, MipFormat, sampled, 2), BaseAdmission.Image, AdmissionChange.ExcessMips),
            new("multisampled staging buffer", new(1, 1, MipFormat, staging, sampleCount: 4), BaseAdmission.Buffer),
            new("staging excess mips", new(1, 1, MipFormat, staging, 2), BaseAdmission.Buffer, AdmissionChange.ExcessMips),
            new("profile denial", new(1, 1, MipFormat, denied), BaseAdmission.Image),
            new("format before profile denial", new(1, 1, unknown, denied), BaseAdmission.ImageFormat),
            new("extent mip limit before profile denial", new(1, 1, MipFormat, denied, 2), BaseAdmission.Image, AdmissionChange.ExcessMips),
        };

        fixture.Invoke(CandidateFixture.Command.FailNextBufferCreation);
        Assert.Equal(managed ? "vkCreateBuffer" : "vmaCreateBuffer", Assert.Throws<VulkanResultException>(() =>
            device.Factory.CreateTexture(new(1, 1, MipFormat, staging))).Call);

        Assert.All(rows, row =>
        {
            var d = row.Description;
            fixture.Invoke(CandidateFixture.Command.FailNextImageCreation);
            bool witnessBuffer = (d.Usage & staging) != 0 && (row.Prior != BaseAdmission.Buffer || row.Change != AdmissionChange.None);
            // The C++ backend asks for own memory first and for a shared block after a refusal.
            bool asksTwice = !managed && row.Change == AdmissionChange.BufferRequest;
            if (witnessBuffer)
                fixture.Invoke(asksTwice ? CandidateFixture.Command.FailNextTwoBufferCreations : CandidateFixture.Command.FailNextBufferCreation);
            void Create() { using var texture = device.Factory.CreateTexture(d); }

            switch (row.Prior)
            {
                case BaseAdmission.Shape:
                case BaseAdmission.ImageFormat:
                case BaseAdmission.StagingFormat:
                    var range = Assert.Throws<ArgumentOutOfRangeException>(Create);
                    Assert.Equal(row.Prior switch
                    {
                        BaseAdmission.Shape => "description",
                        BaseAdmission.ImageFormat => "value",
                        _ => "format",
                    }, range.ParamName);
                    Assert.Equal(row.Prior == BaseAdmission.Shape ? (object)d.Width : d.Format, range.ActualValue);
                    break;
                case BaseAdmission.Image when row.Change == AdmissionChange.UnknownUsage:
                    var usage = Assert.Throws<ArgumentOutOfRangeException>(Create);
                    Assert.Equal("usage", usage.ParamName);
                    Assert.Equal(d.Usage, usage.ActualValue);
                    break;
                case BaseAdmission.Buffer when row.Change == AdmissionChange.BufferRequest:
                case BaseAdmission.Buffer when row.Change == AdmissionChange.PaddedBuffer && managed:
                {
                    Assert.Equal(managed ? "vkCreateBuffer" : "vmaCreateBuffer", Assert.Throws<VulkanResultException>(Create).Call);
                    using var subsequent = device.Factory.CreateTexture(new(1, 1, MipFormat, staging));
                    witnessBuffer = false;
                    break;
                }
                case BaseAdmission.StagingSize when row.Change != AdmissionChange.CorrectedDepthStride:
                case BaseAdmission.Buffer when row.Change == AdmissionChange.PaddedBuffer:
                    var size = Assert.Throws<VulkanStagingLayoutException>(Create);
                    Assert.Equal(VulkanStagingLayoutRefusal.MappingSizeExceeded, size.Reason);
                    Assert.Equal("shape", size.ParamName);
                    Assert.Equal(new VulkanStagingShape(d.Width, d.Height, d.MipLevels, d.ArrayLayers, d.Format), size.ActualValue);
                    Assert.Equal(d.Width, size.Width);
                    Assert.Equal(d.Height, size.Height);
                    Assert.Equal(d.MipLevels, size.MipLevels);
                    Assert.Equal(d.ArrayLayers, size.ArrayLayers);
                    Assert.Equal(d.Format, size.Format);
                    Assert.Equal(row.Change == AdmissionChange.PaddedBuffer ? "padded staging size" : "total size", size.Quantity);
                    Assert.Equal(1UL << 32, size.ComputedBytes);
                    Assert.Equal((ulong)uint.MaxValue, size.MaximumBytes);
                    break;
                case BaseAdmission.Overflow:
                    Assert.Throws<OverflowException>(Create);
                    break;
                case BaseAdmission.MixedStaging:
                    Assert.Equal("usage", Assert.Throws<ArgumentException>(Create).ParamName);
                    break;
                case BaseAdmission.SampleCount:
                case BaseAdmission.StagingSize when row.Change == AdmissionChange.CorrectedDepthStride:
                case BaseAdmission.Image or BaseAdmission.Buffer when row.Change == AdmissionChange.ExcessMips:
                    Assert.Equal("d", Assert.Throws<ArgumentException>(Create).ParamName);
                    break;
                case BaseAdmission.Buffer:
                    using (var texture = device.Factory.CreateTexture(d))
                        Assert.Equal(d.SampleCount, texture.SampleCount);
                    break;
                case BaseAdmission.Image:
                    AssertTextureFeatureRefusal(Create, d.Format, d.Usage);
                    break;
            }
            if (witnessBuffer)
                Assert.Equal(managed ? "vkCreateBuffer" : "vmaCreateBuffer", Assert.Throws<VulkanResultException>(() =>
                    device.Factory.CreateTexture(new(1, 1, MipFormat, staging))).Call);
            Assert.Throws<VulkanResultException>(() => device.Factory.CreateTexture(new(1, 1, MipFormat, sampled)));
        });
        AssertTextureParityValidated(device);
    }
}
