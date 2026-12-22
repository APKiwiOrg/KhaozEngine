#if PACKED_GPU_SMOKE
using System;
using System.Buffers.Binary;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Primitives;

namespace KhaozEngine.Smoke.GpuStartup;

internal static class PackedGpuOperations
{
    internal static PackedGpuWork Run(IGpuDevice device)
    {
        var draw = Draw(device);
        var compute = Compute(device);
        var unsupported = CheckUnavailableTimestamps(device);
        if (device.Diagnostics.DeviceLossReason is not null)
            throw new InvalidOperationException("The device reported loss during packed qualification.");
        return new(draw, compute, unsupported, (device as CppMetalDevice)?.ObservedIdentity.AppleFamily);
    }

    static PackedDraw Draw(IGpuDevice device)
    {
        const uint size = 4;
        const GpuPixelFormat format = GpuPixelFormat.R8G8B8A8UNorm;
        byte[] green = [0, 255, 0, 255];
        var factory = device.Factory;
        using var source = factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1, format, GpuTextureUsage.Sampled));
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D(size, size, format, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var copy = new GpuScaledCopy(device);
        using var commands = factory.CreateCommandList();
        using var completion = factory.CreateFence();
        device.UpdateTexture(source, green, 0, 0, 1, 1);
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, Color.Black);
        copy.Record(commands, source, framebuffer);
        commands.End();
        Submit(device, commands, completion);

        byte[] pixels = GpuReadback.ToRgba(device, target, (int)size, (int)size);
        if (pixels.Length != size * size * green.Length)
            throw new InvalidOperationException("The packed draw returned an unexpected pixel count.");
        for (int offset = 0; offset < pixels.Length; offset += green.Length)
            if (!pixels.AsSpan(offset, green.Length).SequenceEqual(green))
                throw new InvalidOperationException($"The packed draw returned the wrong pixel at byte {offset}.");

        return new("scaledCopy", completion.Signaled, pixels.Length / green.Length, [pixels[0], pixels[1], pixels[2], pixels[3]]);
    }

    static PackedCompute Compute(IGpuDevice device)
    {
        const string program = "packed-compute";
        var factory = device.Factory;
        using var data = factory.CreateBuffer(new(sizeof(uint), GpuBufferUsage.StructuredBufferReadWrite, sizeof(uint)));
        using var staging = factory.CreateBuffer(new(sizeof(uint), GpuBufferUsage.Staging));
        using var layout = factory.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("Witness", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute)));
        using var set = factory.CreateResourceSet(new GpuResourceSetDescription(layout, data));
        using var shader = factory.CreateComputeShader(GpuShaderBundle.FromAssembly(typeof(PackedGpuOperations).Assembly).GetCompute(program));
        using var pipeline = factory.CreateComputePipeline(new(shader, layout));
        using var commands = factory.CreateCommandList();
        using var completion = factory.CreateFence();
        commands.Begin();
        commands.UpdateBuffer(data, 0, 0u);
        commands.SetComputePipeline(pipeline);
        commands.SetComputeResourceSet(0, set);
        commands.Dispatch(1, 1, 1);
        commands.CopyBuffer(data, 0, staging, 0, sizeof(uint));
        commands.End();
        Submit(device, commands, completion);

        Span<byte> bytes = stackalloc byte[sizeof(uint)];
        if (!device.TryReadBuffer(staging, completion, 0, bytes))
            throw new InvalidOperationException("The packed compute readback was unavailable after completion.");
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        if (value != 17)
            throw new InvalidOperationException($"The packed compute dispatch returned {value}.");
        return new(program, completion.Signaled, value);
    }

    static void Submit(IGpuDevice device, IGpuCommandList commands, IGpuFence completion)
    {
        device.Submit(commands, completion);
        device.WaitForIdle();
        if (!completion.Signaled)
            throw new InvalidOperationException("The packed submission did not signal its completion fence.");
    }

    static PackedUnsupported? CheckUnavailableTimestamps(IGpuDevice device)
    {
        if (device.Capabilities.SupportsTimestamps) return null;
        try
        {
            using var pool = device.Factory.CreateTimestampPool(1);
        }
        catch (GpuTimestampUnsupportedException error) when (error.Reason == GpuTimestampRefusal.TimestampUnsupported)
        {
            return new(nameof(GpuTimestampUnsupportedException), error.Reason, error.Backend, error.Command);
        }
        throw new InvalidOperationException("The device created a timestamp pool after reporting no timestamp support.");
    }
}

internal sealed record PackedGpuWork(PackedDraw Draw, PackedCompute Compute, PackedUnsupported? Unsupported, int? MetalAppleFamily);
internal sealed record PackedDraw(string Program, bool Completed, int Pixels, int[] Rgba8);
internal sealed record PackedCompute(string Program, bool Completed, uint Value);
internal sealed record PackedUnsupported(string Family, GpuTimestampRefusal Reason, GpuBackendKind? Backend, string? Command);
#endif
