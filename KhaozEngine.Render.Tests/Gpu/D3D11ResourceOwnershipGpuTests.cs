using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class D3D11ResourceOwnershipGpuTests
{
    [GpuTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void FramebufferFactoryRefusesForeignOrMissingAttachments(bool depth, bool missing)
    {
        if (!OperatingSystem.IsWindows()) return;
        using GpuDeviceContext context = GpuDeviceContext.CreateHeadless(GpuBackendKind.Direct3D11Native);
        IGpuResourceFactory factory = context.GpuDevice.Factory;
        GpuPixelFormat format = depth ? GpuPixelFormat.D32FloatS8UInt : GpuPixelFormat.R8G8B8A8UNorm;
        GpuTextureUsage usage = depth ? GpuTextureUsage.DepthStencil : GpuTextureUsage.RenderTarget;
        using var foreign = new FakeTexture(4, 4, 1, 1, format, usage);
        using IGpuTexture own = factory.CreateTexture(new GpuTextureDescription(4, 4, format, usage));

        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(() =>
            factory.CreateFramebuffer(depth ? foreign : null, depth ? [] : [missing ? null! : foreign]));
        Assert.Equal(missing ? GpuResourceOwnershipRefusal.MissingResource : GpuResourceOwnershipRefusal.ForeignBackend,
            refusal.Reason);
        Assert.Equal("texture", refusal.ParamName);
        Assert.Equal(GpuBackendKind.Direct3D11Native, refusal.ExpectedBackend);
        Assert.Equal(missing ? null : typeof(FakeTexture), refusal.ActualType);
        Assert.Equal("texture", refusal.ResourceKind);
        Assert.Equal(depth ? "depth attachment" : "colour attachment", refusal.Context);
        using IGpuFramebuffer valid = factory.CreateFramebuffer(depth ? own : null, depth ? [] : [own]);
        Assert.Equal(4u, valid.Width);
        Assert.Equal(4u, valid.Height);
    }

    /// <summary>DXGI refuses a resize while any reference to a backbuffer is alive, so this fails on one leaked by the attachments.</summary>
    [GpuFact]
    public void AWindowedDeviceResizesBecauseItReleasedItsBackbuffer()
    {
        if (OperatingSystem.IsWindows()) ResizeWindowed();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [SupportedOSPlatform("windows")]
    static void ResizeWindowed()
    {
        IntPtr window = CreateWindowExW(0, "STATIC", null, 0, 0, 0, 96, 64, 0, 0, 0, 0);
        Assert.NotEqual(IntPtr.Zero, window);
        try
        {
            using IGpuDevice device = new D3D11BackendProvider().CreateForWindow(
                new GpuWindowedDeviceRequest(new GpuWindowHandle(GpuWindowKind.Win32, window), 96, 64, SyncToVerticalBlank: false)).Device;
            IGpuFramebuffer framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
            Assert.Equal((96u, 64u), (framebuffer.Width, framebuffer.Height));

            device.ResizeSwapchain(48, 32);
            device.Present();
            Assert.Equal((48u, 32u), (framebuffer.Width, framebuffer.Height));
        }
        finally
        {
            DestroyWindow(window);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowExW(uint extendedStyle, string className, string? title, uint style, int x, int y,
        int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern int DestroyWindow(IntPtr window);
}
