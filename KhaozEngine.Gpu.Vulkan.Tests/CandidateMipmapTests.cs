using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    const GpuTextureUsage MipUsage = GpuTextureUsage.Sampled | GpuTextureUsage.GenerateMipmaps;
    const GpuPixelFormat MipFormat = GpuPixelFormat.R8G8B8A8UNorm;

    [NativeFact]
    public void CheckerMipChainCanBeReadBack()
    {
        using var device = Open();
        using var texture = device.Factory.CreateTexture(new(64, 64, MipFormat, MipUsage, mipLevels: 7));
        byte[] pixels = CheckerPixels(64, 0);
        device.UpdateTexture(texture, pixels, 0, 0, 64, 64, 0, 0);
        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(CheckerMipChainCanBeReadBack)))
            commands.GenerateMipmaps(texture);
        device.Submit(commands);

        Assert.Equal(pixels, GpuReadback.ToRgbaMip(device, texture, 0, 0, 64, 64));
        Assert.Equal(CheckerPixels(8, 3), GpuReadback.ToRgbaMip(device, texture, 3, 0, 8, 8));
        Assert.Equal(new byte[] { 128, 128, 128, 255 }, GpuReadback.ToRgbaMip(device, texture, 6, 0, 1, 1));
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData(MipUsage, 4u)]
    [InlineData(GpuTextureUsage.Sampled, 7u)]
    [InlineData(GpuTextureUsage.GenerateMipmaps, 7u)]
    [InlineData(MipUsage | GpuTextureUsage.RenderTarget, 7u)]
    public void MipGenerationAcceptsControlProfiles(GpuTextureUsage usage, uint levels)
    {
        using var device = Open();
        using var texture = device.Factory.CreateTexture(new(64, 64, MipFormat, usage, levels));
        device.UpdateTexture(texture, CheckerPixels(64, 0), 0, 0, 64, 64, 0, 0);
        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(MipGenerationAcceptsControlProfiles)))
            commands.GenerateMipmaps(texture);
        device.Submit(commands);

        Assert.Equal(CheckerPixels(8, 3), GpuReadback.ToRgbaMip(device, texture, 3, 0, 8, 8));
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData(MipUsage, 1u, true, 1u)]
    [InlineData(MipUsage, 2u, false, 2u)]
    [InlineData(MipUsage | GpuTextureUsage.Cubemap, 1u, false, 6u)]
    [InlineData(MipUsage | GpuTextureUsage.Cubemap, 2u, false, 12u)]
    public void MipGenerationKeepsEveryLayerDistinct(GpuTextureUsage usage, uint cubesOrLayers, bool array, uint layers)
    {
        using var device = Open();
        using var texture = device.Factory.CreateTexture(new(2, 2, MipFormat, usage, 2, cubesOrLayers, isArray: array));
        for (uint layer = 0; layer < layers; layer++)
        {
            byte red = (byte)(16 + 16 * layer);
            byte[] pixels = [red, 10, 20, 255, red, 10, 20, 255, red, 10, 20, 255, red, 10, 20, 255];
            device.UpdateTexture(texture, pixels, 0, 0, 2, 2, 0, layer);
        }
        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(MipGenerationKeepsEveryLayerDistinct)))
            commands.GenerateMipmaps(texture);
        device.Submit(commands);

        for (uint layer = 0; layer < layers; layer++)
            Assert.Equal(new byte[] { (byte)(16 + 16 * layer), 10, 20, 255 },
                GpuReadback.ToRgbaMip(device, texture, 1, layer, 1, 1));
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void MipCreationRefusesMultisampling()
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.AdvertiseFourSamples);
        using var device = Open();
        using var control = device.Factory.CreateTexture(new(2, 2, MipFormat, MipUsage));
        fixture.Invoke(CandidateFixture.Command.FailNextImageCreation);
        AssertTextureFeatureRefusal(() => device.Factory.CreateTexture(
            new(2, 2, MipFormat, MipUsage, sampleCount: 4)), MipFormat, MipUsage);
        Assert.Throws<VulkanResultException>(() => device.Factory.CreateTexture(new(2, 2, MipFormat, MipUsage)));
        AssertValidated(device);
    }

    [NativeFact]
    public void MipCreationRejectsCombinedStagingUsage()
    {
        using var device = Open();
        var error = Assert.Throws<System.ArgumentException>(() => device.Factory.CreateTexture(
            new(4, 4, MipFormat, MipUsage | GpuTextureUsage.Staging, 3)));
        Assert.Equal("usage", error.ParamName);
        using var control = device.Factory.CreateTexture(new(4, 4, MipFormat, GpuTextureUsage.Staging, 3));
        AssertValidated(device);
    }

    [NativeTheory]
    [InlineData(GpuTextureUsage.Sampled, 1u, false)]
    [InlineData(GpuTextureUsage.Staging, 3u, true)]
    public void GenerateMipmapsRequiresAnImageMipChain(GpuTextureUsage usage, uint levels, bool staging)
    {
        using var device = Open();
        using var texture = device.Factory.CreateTexture(new(4, 4, MipFormat, usage, levels));
        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(GenerateMipmapsRequiresAnImageMipChain)))
        {
            var error = Assert.Throws<GpuTextureTransferArgumentException>(() => commands.GenerateMipmaps(texture));
            Assert.Equal(GpuTextureTransferRefusal.MipChainRequired, error.Reason);
            Assert.Equal("texture", error.ParamName);
            Assert.Equal(levels, error.MipLevels);
            Assert.Equal(staging, error.IsStaging);
            Assert.Equal(staging, error.NativeHandleMissing);
        }
        AssertValidated(device);
    }

    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData((byte)CandidateFixture.Command.DenyLinearMipmapFilter)]
    [InlineData((byte)CandidateFixture.Command.DenyMipTransferChain)]
    [InlineData((byte)CandidateFixture.Command.DenyMipmapBlitSource)]
    [InlineData((byte)CandidateFixture.Command.DenyMipmapBlitDestination)]
    public void MipCreationRefusesUnavailableAdapterFeatures(byte feature)
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke((CandidateFixture.Command)feature);
        using var device = Open();
        AssertTextureFeatureRefusal(() =>
            device.Factory.CreateTexture(new(64, 64, MipFormat, MipUsage, mipLevels: 7)), MipFormat, MipUsage);
        using var control = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            64, 64, MipFormat, GpuTextureUsage.Sampled));
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void GenerateMipmapsRefusesPlainSampledImageWithoutLinearBlits()
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.DenyLinearMipmapFilter);
        using var device = Open();
        using var texture = device.Factory.CreateTexture(new(8, 8, MipFormat, GpuTextureUsage.Sampled, 3));
        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(GenerateMipmapsRefusesPlainSampledImageWithoutLinearBlits)))
        {
            var error = Assert.Throws<VulkanFeatureException>(() => commands.GenerateMipmaps(texture));
            Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, error.Reason);
            Assert.Equal(nameof(IGpuCommandList.GenerateMipmaps), error.FeatureName);
        }
        AssertValidated(device);
    }

    [NativeFact]
    public void GenerateMipmapsRequiresAnOpenRecording()
    {
        using var device = Open();
        using var texture = device.Factory.CreateTexture(new(4, 4, MipFormat, MipUsage, 3));
        using var commands = device.Factory.CreateCommandList();
        var state = Assert.Throws<GpuRecordingStateException>(() => commands.GenerateMipmaps(texture));
        Assert.Equal(GpuRecordingStateRefusal.CommandOutsideRecording, state.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, state.Backend);
        Assert.Equal("This command", state.Command);

        commands.Begin();
        commands.GenerateMipmaps(texture);
        commands.End();
        AssertValidated(device);
    }

    static void AssertTextureFeatureRefusal(System.Action create, GpuPixelFormat format, GpuTextureUsage usage)
    {
        var refusal = Assert.Throws<VulkanFeatureException>(create);
        Assert.Equal(VulkanFeatureRefusal.TextureFormatUsageUnsupported, refusal.Reason);
        Assert.Equal(nameof(IGpuResourceFactory.CreateTexture), refusal.FeatureName);
        Assert.Equal(format, refusal.Format);
        Assert.Equal(usage, refusal.Usage);
    }

    static byte[] CheckerPixels(int size, uint level)
    {
        byte[] bytes = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int offset = 4 * (y * size + x);
            bytes[offset] = level == 0 ? ((x + y) % 2 == 0 ? (byte)32 : (byte)224) : (byte)128;
            bytes[offset + 1] = x < size / 2 ? (byte)32 : (byte)224;
            bytes[offset + 2] = y < size / 2 ? (byte)48 : (byte)208;
            bytes[offset + 3] = 255;
        }
        return bytes;
    }
}
