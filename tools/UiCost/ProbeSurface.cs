using System;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Tests.Render3D;

internal sealed class CanvasBatchSurface : IDisposable
{
    private readonly IGpuDevice _device;
    private readonly IGpuTexture _target;

    internal CanvasBatchSurface(IGpuDevice device, int width = 48, int height = 32)
    {
        _device = device;
        Width = width;
        Height = height;
        var factory = device.Factory;
        _target = factory.CreateTexture(GpuTextureDescription.Texture2D((uint)width, (uint)height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        Framebuffer = factory.CreateFramebuffer(null, _target);
        Boundary = factory.CreateFramebuffer(null, _target);
        Commands = factory.CreateCommandList();
        Core = new Render2DCore(device, Framebuffer.Outputs, ownsDevice: false);
        White = Core.CreateTexture([255, 255, 255, 255], 1, 1);
    }

    internal int Width { get; }
    internal int Height { get; }
    internal IGpuCommandList Commands { get; }
    internal IGpuFramebuffer Framebuffer { get; }
    internal IGpuFramebuffer Boundary { get; }
    internal Render2DCore Core { get; }
    internal SpriteBatch Batch => Core.Batch;
    internal Texture2D White { get; }

    internal void BeginFrame()
    {
        Commands.SetFramebuffer(Framebuffer);
        Commands.ClearColorTarget(0, Color.Black);
        Batch.NewFrame(Commands, Width, Height);
    }

    internal void Record(Action draw)
    {
        using (GpuRecording.Open(_device, Commands, nameof(CanvasBatchSurface)))
        {
            BeginFrame();
            draw();
        }
        _device.Submit(Commands);
    }

    internal byte[] Read() => GpuReadback.ToRgba(_device, _target, Width, Height);

    public void Dispose()
    {
        Core.Dispose();
        White.Dispose();
        Commands.Dispose();
        Boundary.Dispose();
        Framebuffer.Dispose();
        _target.Dispose();
    }
}
