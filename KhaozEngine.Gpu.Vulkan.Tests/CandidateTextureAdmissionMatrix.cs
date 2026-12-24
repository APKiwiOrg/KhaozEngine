using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    enum Admission
    {
        SampleCount, Shape, MixedStaging, ImageFormat, StagingFormat, StagingSize, PaddedStagingSize, Overflow,
        ExcessMips, UnknownUsage, Feature, DriverAllocation, Accepted,
    }

    sealed record AdmissionRow(string Name, GpuTextureDescription Description, Admission Expected);

    static void VerifyTextureMatrix(IGpuDevice device, CandidateFixture fixture)
    {
        const GpuTextureUsage sampled = GpuTextureUsage.Sampled;
        const GpuTextureUsage cube = sampled | GpuTextureUsage.Cubemap;
        const GpuTextureUsage staging = GpuTextureUsage.Staging;
        const GpuTextureUsage denied = sampled | GpuTextureUsage.Storage;
        const GpuPixelFormat unknown = (GpuPixelFormat)int.MaxValue;
        var rows = new AdmissionRow[]
        {
            new("unsupported samples before shape", new(0, 1, MipFormat, sampled, sampleCount: 3), Admission.SampleCount),
            new("unknown image format", new(1, 1, unknown, sampled), Admission.ImageFormat),
            new("unknown staging format before mips", new(1, 1, unknown, staging, 2), Admission.StagingFormat),
            new("zero width", new(0, 1, MipFormat, sampled), Admission.Shape),
            new("zero height before format", new(1, 0, unknown, sampled), Admission.Shape),
            new("zero mip levels", new(1, 1, MipFormat, sampled, 0), Admission.Shape),
            new("zero layers", new(1, 1, MipFormat, sampled, arrayLayers: 0), Admission.Shape),
            new("zero layers before excess mips", new(1, 1, MipFormat, sampled, 2, 0), Admission.Shape),
            new("zero layers before mixed staging", new(1, 1, MipFormat, staging | sampled, arrayLayers: 0), Admission.Shape),
            new("mixed staging", new(1, 1, MipFormat, staging | sampled), Admission.MixedStaging),
            new("mixed staging before excess mips", new(1, 1, MipFormat, staging | sampled, 2), Admission.MixedStaging),
            new("mixed staging before unknown usage", new(1, 1, MipFormat, staging | (GpuTextureUsage)128), Admission.MixedStaging),
            new("mixed staging before format", new(1, 1, unknown, staging | sampled), Admission.MixedStaging),
            new("format before nonsquare cube", new(2, 1, unknown, cube), Admission.ImageFormat),
            new("format before unknown usage", new(1, 1, unknown, (GpuTextureUsage)128), Admission.ImageFormat),
            new("R109 corrected D32S8 depth stride (#2028)", new(1, 1, GpuPixelFormat.D32FloatS8UInt, staging, 2, 500_000_000),
                Admission.ExcessMips),
            new("padded staging limit", new(1, 1, GpuPixelFormat.R8UNorm, staging, arrayLayers: 1u << 30),
                Admission.PaddedStagingSize),
            new("aligned staging fits just below the mapping limit", new(4, 1, GpuPixelFormat.R8UNorm, staging, arrayLayers: (1u << 30) - 1),
                Admission.DriverAllocation),
            new("oversized staging mapping", new(1u << 30, 1, MipFormat, staging), Admission.StagingSize),
            new("staging size before excess mips", new(1, 1, MipFormat, staging, 2, 1u << 29), Admission.StagingSize),
            new("staging byte overflow", new(uint.MaxValue, uint.MaxValue, MipFormat, staging, 33), Admission.Overflow),
            new("oversized image", new(uint.MaxValue, 1, MipFormat, sampled), Admission.Feature),
            new("unknown usage", new(1, 1, MipFormat, (GpuTextureUsage)128), Admission.UnknownUsage),
            new("color and depth", new(1, 1, MipFormat, GpuTextureUsage.RenderTarget | GpuTextureUsage.DepthStencil), Admission.Feature),
            new("color format as depth", new(1, 1, MipFormat, GpuTextureUsage.DepthStencil), Admission.Feature),
            new("depth format as color", new(1, 1, GpuPixelFormat.D32FloatS8UInt, sampled), Admission.Feature),
            new("depth mip generation", new(2, 2, GpuPixelFormat.R32Float, GpuTextureUsage.DepthStencil | GpuTextureUsage.GenerateMipmaps), Admission.Feature),
            new("nonsquare cube", new(2, 1, MipFormat, cube), Admission.Feature),
            new("nonsquare cube before excess mips", new(2, 1, MipFormat, cube, 3), Admission.Feature),
            new("cube array feature", new(1, 1, MipFormat, cube, arrayLayers: 2), Admission.Feature),
            new("unrepresentable cube face count", new(1, 1, MipFormat, cube, arrayLayers: uint.MaxValue), Admission.Feature),
            new("multisampled mips", new(2, 2, MipFormat, sampled, 2, sampleCount: 4), Admission.Feature),
            new("multisampled cube", new(2, 2, MipFormat, cube, sampleCount: 4), Admission.Feature),
            new("multisampled storage", new(2, 2, MipFormat, GpuTextureUsage.Storage, sampleCount: 4), Admission.Feature),
            new("multisampled mip generation", new(2, 2, MipFormat, GpuTextureUsage.GenerateMipmaps, sampleCount: 4), Admission.Feature),
            new("excess mips", new(1, 1, MipFormat, sampled, 2), Admission.ExcessMips),
            new("multisampled staging buffer", new(1, 1, MipFormat, staging, sampleCount: 4), Admission.Accepted),
            new("staging excess mips", new(1, 1, MipFormat, staging, 2), Admission.ExcessMips),
            new("profile denial", new(1, 1, MipFormat, denied), Admission.Feature),
            new("format before profile denial", new(1, 1, unknown, denied), Admission.ImageFormat),
            new("extent mip limit before profile denial", new(1, 1, MipFormat, denied, 2), Admission.ExcessMips),
        };

        fixture.Invoke(CandidateFixture.Command.FailNextBufferCreation);
        AssertBufferRefused(() => device.Factory.CreateTexture(new(1, 1, MipFormat, staging)));

        Assert.All(rows, row =>
        {
            var d = row.Description;
            fixture.Invoke(CandidateFixture.Command.FailNextImageCreation);
            bool witnessBuffer = (d.Usage & staging) != 0 && row.Expected != Admission.Accepted;
            // The backend asks for own memory first and for a shared block after a refusal.
            if (witnessBuffer)
                fixture.Invoke(row.Expected == Admission.DriverAllocation ? CandidateFixture.Command.FailNextTwoBufferCreations
                    : CandidateFixture.Command.FailNextBufferCreation);
            void Create() { using var texture = device.Factory.CreateTexture(d); }

            switch (row.Expected)
            {
                case Admission.Shape:
                case Admission.ImageFormat:
                case Admission.StagingFormat:
                    var range = Assert.Throws<ArgumentOutOfRangeException>(Create);
                    Assert.Equal(row.Expected switch
                    {
                        Admission.Shape => "description",
                        Admission.ImageFormat => "value",
                        _ => "format",
                    }, range.ParamName);
                    Assert.Equal(row.Expected == Admission.Shape ? (object)d.Width : d.Format, range.ActualValue);
                    break;
                case Admission.UnknownUsage:
                    var usage = Assert.Throws<ArgumentOutOfRangeException>(Create);
                    Assert.Equal("usage", usage.ParamName);
                    Assert.Equal(d.Usage, usage.ActualValue);
                    break;
                case Admission.DriverAllocation:
                {
                    AssertBufferRefused(Create);
                    using var subsequent = device.Factory.CreateTexture(new(1, 1, MipFormat, staging));
                    witnessBuffer = false;
                    break;
                }
                case Admission.StagingSize:
                case Admission.PaddedStagingSize:
                    var size = Assert.Throws<VulkanStagingLayoutException>(Create);
                    Assert.Equal(VulkanStagingLayoutRefusal.MappingSizeExceeded, size.Reason);
                    Assert.Equal("shape", size.ParamName);
                    Assert.Equal(new VulkanStagingShape(d.Width, d.Height, d.MipLevels, d.ArrayLayers, d.Format), size.ActualValue);
                    Assert.Equal(d.Width, size.Width);
                    Assert.Equal(d.Height, size.Height);
                    Assert.Equal(d.MipLevels, size.MipLevels);
                    Assert.Equal(d.ArrayLayers, size.ArrayLayers);
                    Assert.Equal(d.Format, size.Format);
                    Assert.Equal(row.Expected == Admission.PaddedStagingSize ? "padded staging size" : "total size", size.Quantity);
                    Assert.Equal(1UL << 32, size.ComputedBytes);
                    Assert.Equal((ulong)uint.MaxValue, size.MaximumBytes);
                    break;
                case Admission.Overflow:
                    Assert.Throws<OverflowException>(Create);
                    break;
                case Admission.MixedStaging:
                    Assert.Equal("usage", Assert.Throws<ArgumentException>(Create).ParamName);
                    break;
                case Admission.SampleCount:
                case Admission.ExcessMips:
                    Assert.Equal("d", Assert.Throws<ArgumentException>(Create).ParamName);
                    break;
                case Admission.Accepted:
                    using (var texture = device.Factory.CreateTexture(d))
                        Assert.Equal(d.SampleCount, texture.SampleCount);
                    break;
                case Admission.Feature:
                    AssertTextureFeatureRefusal(Create, d.Format, d.Usage);
                    break;
            }
            if (witnessBuffer)
                AssertBufferRefused(() => device.Factory.CreateTexture(new(1, 1, MipFormat, staging)));
            Assert.Throws<VulkanResultException>(() => device.Factory.CreateTexture(new(1, 1, MipFormat, sampled)));
        });
        AssertValidated(device);

        static void AssertBufferRefused(Action create)
            => Assert.Equal("vmaCreateBuffer", Assert.Throws<VulkanResultException>(create).Call);
    }
}
