using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Tests.Gpu;

/// <summary>One GPU query result: whether the shipped triangle helper found a containing triangle, and the signed
/// rest depth it interpolated. Misses report status only, never a depth.</summary>
internal readonly record struct TileWaterGpuSample(bool Hit, float Depth);

/// <summary>Runs the shipped mode-2 triangle helper on the GPU over one field, at field-local XZ points. The field is
/// the immutable instance the adapter uploaded. The helper source is the one the water fragment compiles.</summary>
internal static class TileWorldWaterTopologyGpuProbe
{
    const int Batch = 128;

    internal static TileWaterGpuSample[] Query(IGpuDevice device, WaterOpticsTriangleField field, IReadOnlyList<Vector2> local)
    {
        IGpuResourceFactory f = device.Factory;
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 2);
        using var resources = new WaterOpticsResources(device, retired);
        WaterOpticsHandle handle = resources.LoadTriangles(field);
        using IGpuBuffer input = f.CreateBuffer(new GpuBufferDescription(130 * 16, GpuBufferUsage.UniformBuffer));
        var samples = new TileWaterGpuSample[local.Count];
        var uniforms = new Vector4[130];
        uniforms[1] = new(0, 2, field.TextureWidth, field.TextureHeight);
        for (int start = 0; start < local.Count; start += Batch)
        {
            int count = Math.Min(Batch, local.Count - start);
            uniforms[0] = new(0, 0, 1 / field.Size.X, 1 / field.Size.Y);
            Array.Clear(uniforms, 2, Batch);
            for (int i = 0; i < count; i++) uniforms[2 + i] = new(local[start + i], 0, 0);
            device.UpdateBuffer(input, 0, uniforms);
            uint[] values = WaterOpticsReadback.Read(device, "waterOptics.field", count * 8,
                input, resources.Resolve(handle).Texture);
            for (int i = 0; i < count; i++)
                samples[start + i] = new(values[8 * i] == 1, BitConverter.UInt32BitsToSingle(values[8 * i + 1]));
        }
        return samples;
    }
}
