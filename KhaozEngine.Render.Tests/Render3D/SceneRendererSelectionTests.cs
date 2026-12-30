using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

[Collection("GraphicsBackendGlobalState")]
public sealed class SceneRendererSelectionTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("unknown", null)]
    [InlineData("MaNaGeD", null)]
    [InlineData("native", RendererArm.Managed)]
    [InlineData(null, RendererArm.Managed)]
    public void ADeviceWithoutANativeTokenRecordsAManagedFrame(string? environment, RendererArm? option)
    {
        WithRenderer(environment, () =>
        {
            using var device = new FakeGpuDevice();
            using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
                64, 48, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
            using var target = device.Factory.CreateFramebuffer(null, texture);
            using var commands = device.Factory.CreateCommandList();
            using var scene = new Scene3D(device, target.Outputs, renderer: (RendererKind?)option);
            Assert.Null(scene.LastFrameRenderer);

            scene.Begin();
            scene.PrepareFrame(64, 48);
            using (GpuRecording.Open(device, commands, nameof(ADeviceWithoutANativeTokenRecordsAManagedFrame)))
                scene.RenderInternal(commands, 64, 48, target);

            Assert.Equal(RendererKind.Managed, scene.LastFrameRenderer);
        });
    }

    [Theory]
    [InlineData("managed", RendererArm.Native)]
    [InlineData("NaTiVe", null)]
    public void NativeSelectionRefusesAManagedProvider(string environment, RendererArm? option)
    {
        WithRenderer(environment, () =>
        {
            using var device = new FakeGpuDevice();
            var refusal = Assert.Throws<NativeRendererException>(() =>
                new Scene3D(device, new(null, GpuPixelFormat.R8G8B8A8UNorm), renderer: (RendererKind?)option));
            Assert.Equal(NativeRendererRefusal.ProviderNotNative, refusal.Reason);
            Assert.Equal(device.Backend, refusal.Backend);
        });
    }

    [Theory]
    [InlineData(null, null, RendererArm.Native)]
    [InlineData("unknown", null, RendererArm.Native)]
    [InlineData("MaNaGeD", null, RendererArm.Managed)]
    [InlineData(null, RendererArm.Managed, RendererArm.Managed)]
    [InlineData("native", RendererArm.Managed, RendererArm.Managed)]
    public void ADeviceWithANativeTokenTakesTheNativeRendererUnlessAskedForManaged(
        string? environment, RendererArm? option, RendererArm expected)
    {
        WithRenderer(environment, () =>
        {
            using var device = new TokenDevice();
            Assert.Equal((RendererKind)expected, RendererSelection.Resolve(device, (RendererKind?)option));
        });
    }

    sealed class TokenDevice : FakeGpuDevice, INativeGpuToken
    {
        public ulong NativeToken => 1;
    }

    static void WithRenderer(string? value, Action test)
    {
        string? prior = Environment.GetEnvironmentVariable("KE_RENDERER");
        try
        {
            Environment.SetEnvironmentVariable("KE_RENDERER", value);
            test();
        }
        finally
        {
            Environment.SetEnvironmentVariable("KE_RENDERER", prior);
        }
    }
}
