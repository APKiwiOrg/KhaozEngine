using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using static KhaozEngine.Tests.Gpu.OutlineShaderParityInputs;

namespace KhaozEngine.Tests.Gpu;

public sealed class TargetOutlineShaderParityGpuTests
{
    [GpuTheory]
    [InlineData(false, false, 0f)]
    [InlineData(false, true, 0f)]
    [InlineData(true, false, 0f)]
    [InlineData(true, false, 0.25f)]
    public void MasksAndCompositeMatchGlsl(bool skinned, bool pixelatedThroughGeometry, float dissolve)
    {
        using var context = GpuDeviceContext.CreateHeadless();
        bool occluded = !pixelatedThroughGeometry;
        // Isolate dissolve from slope bias because GLSL leaves derivatives after nonuniform discard undefined.
        float sceneDepth = dissolve > 0f ? 1f : SceneDepth;
        Frame legacy = Capture(context.GpuDevice, bundled: false, skinned, occluded, dissolve, sceneDepth);
        Frame compiled = Capture(context.GpuDevice, bundled: true, skinned, occluded, dissolve, sceneDepth);
        Assert.Contains((byte)255, legacy.Full);
        Assert.Contains((byte)0, legacy.Full);
        Assert.Equal(legacy.Full, compiled.Full);
        if (occluded)
        {
            if (dissolve > 0f)
                Assert.InRange(legacy.Depth.Count(depth => depth < 1f), 1, legacy.Full.Count(value => value == 255) - 1);
            else
            {
                Assert.Contains(legacy.Depth, depth => depth > SceneDepth && depth < 1f);
                Assert.Contains(legacy.Depth, depth => depth < SceneDepth);
            }
            Assert.Equal(legacy.Visible, compiled.Visible);
            Assert.Equal(legacy.Depth, compiled.Depth);
        }
        Assert.Contains(legacy.Color, value => value != 0);
        Assert.Equal(legacy.Color, compiled.Color);
    }

    static Frame Capture(IGpuDevice native, bool bundled, bool skinned, bool occluded, float dissolve, float sceneDepth)
    {
        using var device = new OutlineShaderFixtureDevice(native, bundled);
        const int outputSize = Size / 2;
        var factory = device.Factory;
        using var resources = new RenderResources(device, Size, Size, hdrColor: false);
        resources.Resize(Size, Size, mipped: occluded, sampleCount: 1, bloomEnabled: false, hdrColor: false, pings: false);
        using var color = factory.CreateTexture(GpuTextureDescription.Texture2D(
            outputSize, outputSize, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = factory.CreateFramebuffer(null, color);
        using var cut = CutMap(device);
        using var outline = new TargetOutlineRenderer(device, target.Outputs);
        outline.SetInteriorCut(cut, CutUniforms);
        using var albedo = factory.CreateTexture(GpuTextureDescription.Texture2D(
            2, 2, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        device.UpdateTexture(albedo, [255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 0, 255, 255, 255, 255], 0, 0, 2, 2);
        using var material = outline.CreateMaterialSet(albedo);
        using var indices = Upload(device, QuadIndices, sizeof(ushort), GpuBufferUsage.IndexBuffer);
        using var vertices = skinned
            ? Upload(device, Quad().Select(Skinned).ToArray(), SkinnedVertex.SizeInBytes, GpuBufferUsage.VertexBuffer)
            : Upload(device, Quad(), ModelVertex.SizeInBytes, GpuBufferUsage.VertexBuffer);

        outline.EnsureCapacity(1);
        outline.BeginGroup(Matrix4x4.Identity);
        var origin = new Vector3(0.125f, -0.25f, 0.5f);
        if (skinned)
            outline.EnqueueSkinnedGpu(vertices, indices, QuadIndices.Length, GpuIndexFormat.UInt16, material,
                [Matrix4x4.Identity, Matrix4x4.CreateTranslation(0.125f, 0.125f, 0f)], 0, Matrix4x4.Identity,
                alphaCutoff: 0.5f, dissolve: dissolve, dissolveComplement: false, renderOrigin: origin);
        else
            outline.EnqueueRigid(vertices, indices, QuadIndices.Length, GpuIndexFormat.UInt16, material, 0,
                Matrix4x4.Identity, alphaCutoff: 0.5f, dissolve: 0f, dissolveComplement: false, renderOrigin: origin,
                cutInsideInteriors: true);
        using var commands = factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(TargetOutlineShaderParityGpuTests)))
        {
            commands.SetFramebuffer(resources.ModelFB);
            commands.ClearDepthStencil(sceneDepth);
            commands.ClearColorTarget(2, new Color(sceneDepth, 0f, 0f, 0f));
            commands.SetFramebuffer(target);
            commands.ClearColorTarget(0, Color.Transparent);
            outline.Render(commands, resources, target, Color.White, 1.25f, 1f, pixelated: !occluded,
                styleIndex: 0, occluded);
        }
        Submit(device, commands);

        if (bundled)
        {
            string prefix = skinned ? "outline.skinned" : "outline.rigid";
            Assert.Contains((prefix + "-full", ""), device.CompiledPipelines);
            Assert.Contains((prefix + "-visible", ""), device.CompiledPipelines);
            Assert.Contains(("outline.composite", ""), device.CompiledPipelines);
        }

        var full = OutlineShaderParityReadback.Read(device, outline.CoverageForTests(visible: false)!, 1);
        var visible = occluded ? OutlineShaderParityReadback.Read(device, outline.CoverageForTests(visible: true)!, 4) : [];
        var depth = occluded
            ? MemoryMarshal.Cast<byte, float>(OutlineShaderParityReadback.Read(device, device.VisibleDepth!, 4)).ToArray()
            : [];
        return new(GpuReadback.ToRgba(device, color, outputSize, outputSize), full, visible, depth);
    }

    static SkinnedVertex Skinned(ModelVertex v) => new()
    {
        Position = v.Position,
        Normal = v.Normal,
        Color = v.Color,
        Uv = v.Uv,
        BoneIndices = Vector4.UnitY,
        BoneWeights = v.Uv.Y > 0.5f ? new(0.25f, 0.75f, 0f, 0f) : Vector4.Zero,
        Tangent = Vector4.UnitX,
    };

    sealed record Frame(byte[] Color, byte[] Full, byte[] Visible, float[] Depth);
}
