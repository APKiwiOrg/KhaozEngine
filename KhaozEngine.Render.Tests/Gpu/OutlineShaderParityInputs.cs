using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Tests.Gpu;

internal static class OutlineShaderParityInputs
{
    internal const int Size = 64;
    internal const float SceneDepth = 0.5f;
    internal static readonly ushort[] QuadIndices = [0, 1, 2, 0, 2, 3];
    internal static readonly InteriorCutUniforms CutUniforms = new(new(-1f, 0f, 0.5f, 1f), new(-1f, 100f, 0f, 0f));

    internal static ModelVertex[] Quad() =>
    [
        new(new(-0.75f, -0.5f, 0.2f), Vector3.UnitY, Vector4.One, new(0f, 0f)),
        new(new(0.75f, -0.5f, 0.8f), Vector3.UnitY, Vector4.One, new(1f, 0f)),
        new(new(0.75f, 0.5f, 0.8f), Vector3.UnitY, Vector4.One, new(1f, 1f)),
        new(new(-0.75f, 0.5f, 0.2f), Vector3.UnitY, Vector4.One, new(0f, 1f)),
    ];

    internal static IGpuBuffer Upload<T>(IGpuDevice device, T[] data, uint stride, GpuBufferUsage usage) where T : unmanaged
    {
        var buffer = device.Factory.CreateBuffer(new GpuBufferDescription((uint)data.Length * stride, usage));
        device.UpdateBuffer(buffer, 0, data);
        return buffer;
    }

    internal static IGpuTexture CutMap(IGpuDevice device, byte ceiling = 75)
    {
        var cut = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            1, 1, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        device.UpdateTexture(cut, [0, 30, 0, ceiling], 0, 0, 1, 1);
        return cut;
    }

    internal static void Submit(IGpuDevice device, IGpuCommandList commands)
    {
        device.Submit(commands);
        device.WaitForIdle();
    }
}
