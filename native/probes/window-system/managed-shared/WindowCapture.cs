using System;
using System.Security.Cryptography;
using KhaozEngine.Gpu;
using KhaozEngine.Windowing;

namespace KhaozEngine.Probes.WindowSystem;

record CapturedPixels(string Phase, uint Width, uint Height, bool Vsync, uint RowPitch, string Order,
    string Rgba, string Digest, bool Uniform);

sealed class WindowCapture : IFrameCaptureTap
{
    IGpuTexture? _staging;
    IGpuFence? _fence;

    internal string? Phase { get; set; }
    internal bool Vsync { get; set; }
    internal CapturedPixels? Frame { get; set; }

    public void Record(FrameCaptureContext context)
    {
        if (Phase is null) return;
        var image = context.AcquireSwapchainImage()
            ?? throw new InvalidOperationException("The acquisition did not supply a swapchain capture.");
        _staging = context.Device.Factory.CreateTexture(GpuTextureDescription.Texture2D(image.Width, image.Height,
            image.Format, GpuTextureUsage.Staging));
        _fence = context.Device.Factory.CreateFence();
        context.Commands.CopyTexture(image, _staging);
        context.SignalOnSubmit(_fence);
    }

    public void AfterSubmit(FrameCaptureContext context)
    {
        if (_staging is not { } staging || _fence is not { } fence) return;
        Frame = ReadAfterSubmit(context.Device, staging, fence, Phase!, Vsync);
        context.Retire(staging);
        context.Retire(fence);
        _staging = null;
        _fence = null;
        Phase = null;
    }

    internal static CapturedPixels ReadAfterSubmit(IGpuDevice device, IGpuTexture staging, IGpuFence fence, string phase,
        bool vsync)
    {
        device.WaitForIdle();
        var map = ((IGpuFencedReadback)device).MapForRead(staging, fence);
        try { return Read(phase, vsync, staging, map); }
        finally { device.Unmap(staging); }
    }

    static unsafe CapturedPixels Read(string phase, bool vsync, IGpuTexture staging, MappedData map)
    {
        int widthBytes = checked((int)staging.Width * 4);
        if (map.RowPitch < widthBytes || (ulong)(staging.Height - 1) * map.RowPitch + (uint)widthBytes > map.SizeInBytes)
            throw new InvalidOperationException("The mapped staging bytes do not cover the drawable.");
        bool bgra = staging.Format switch
        {
            GpuPixelFormat.B8G8R8A8UNorm => true,
            GpuPixelFormat.R8G8B8A8UNorm => false,
            _ => throw new InvalidOperationException("The smoke requires a four-byte RGBA or BGRA swapchain."),
        };

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var rgba = new byte[widthBytes];
        byte[]? first = null;
        bool uniform = true;
        for (uint y = 0; y < staging.Height; ++y)
        {
            var row = new ReadOnlySpan<byte>((byte*)map.Data + (nuint)y * map.RowPitch, widthBytes);
            row.CopyTo(rgba);
            for (int x = 0; x < widthBytes; x += 4)
            {
                if (bgra) (rgba[x], rgba[x + 2]) = (rgba[x + 2], rgba[x]);
                var pixel = rgba.AsSpan(x, 4);
                first ??= pixel.ToArray();
                uniform &= pixel.SequenceEqual(first);
            }
            hash.AppendData(rgba);
        }
        return new(phase, staging.Width, staging.Height, vsync, map.RowPitch, bgra ? "BGRA" : "RGBA",
            Convert.ToHexStringLower(first!), Convert.ToHexStringLower(hash.GetHashAndReset()), uniform);
    }

    public void Detach(Action<IDisposable> retire)
    {
        if (_staging is not null) retire(_staging);
        if (_fence is not null) retire(_fence);
    }
}
