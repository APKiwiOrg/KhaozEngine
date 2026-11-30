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
        Assert.Equal(new[] { MipFormat }, device.Capabilities.MipmapGenerationFormats);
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
    [InlineData(GpuPixelFormat.B8G8R8A8UNorm, MipUsage, 7u, 1u, false)]
    [InlineData(MipFormat, GpuTextureUsage.GenerateMipmaps, 7u, 1u, false)]
    [InlineData(MipFormat, MipUsage | GpuTextureUsage.RenderTarget, 7u, 1u, false)]
    [InlineData(MipFormat, MipUsage, 6u, 1u, false)]
    [InlineData(MipFormat, MipUsage, 7u, 2u, true)]
    [InlineData(MipFormat, MipUsage, 7u, 1u, true)]
    public void UnsupportedMipCreationProfilesRefuseWithFeature(GpuPixelFormat format, GpuTextureUsage usage,
        uint levels, uint layers, bool array)
    {
        using var device = Open();
        AssertMipFeatureRefusal(() =>
            device.Factory.CreateTexture(new(64, 64, format, usage, levels, layers, isArray: array)));
        using var control = device.Factory.CreateTexture(new(64, 64, MipFormat, MipUsage, mipLevels: 7));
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
    public void MipCapabilityMatchesTheAdapterProfile(byte feature)
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke((CandidateFixture.Command)feature);
        using var device = Open();
        Assert.Null(new GpuCapabilities(true, true).MipmapGenerationFormats);
        Assert.Empty(Assert.IsAssignableFrom<System.Collections.Generic.IEnumerable<GpuPixelFormat>>(
            device.Capabilities.MipmapGenerationFormats));
        AssertMipFeatureRefusal(() =>
            device.Factory.CreateTexture(new(64, 64, MipFormat, MipUsage, mipLevels: 7)));
        using var control = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            64, 64, MipFormat, GpuTextureUsage.Sampled));
        AssertValidated(device);
    }

    [NativeFact]
    public void GenerateMipmapsChecksRecordingAndTheAdmittedProfile()
    {
        using var device = Open();
        using var texture = device.Factory.CreateTexture(new(4, 4, MipFormat, MipUsage, 3));
        using var plain = device.Factory.CreateTexture(new(4, 4, MipFormat, GpuTextureUsage.Sampled, 3));
        using var commands = device.Factory.CreateCommandList();
        var state = Assert.Throws<GpuRecordingStateException>(() => commands.GenerateMipmaps(texture));
        Assert.Equal(GpuRecordingStateRefusal.CommandOutsideRecording, state.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, state.Backend);
        Assert.Equal("This command", state.Command);

        commands.Begin();
        var error = Assert.Throws<VulkanFeatureException>(() => commands.GenerateMipmaps(plain));
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, error.Reason);
        Assert.Equal(nameof(IGpuCommandList.GenerateMipmaps), error.FeatureName);
        commands.GenerateMipmaps(texture);
        commands.End();
        AssertValidated(device);
    }

    static void AssertMipFeatureRefusal(System.Action create)
    {
        var refusal = Assert.Throws<VulkanFeatureException>(create);
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, refusal.Reason);
        Assert.Equal(nameof(IGpuResourceFactory.CreateTexture), refusal.FeatureName);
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
