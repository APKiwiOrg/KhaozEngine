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

    [GpuTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void CombinedDissolveAndRestrictiveDepthUseTheUndiscardedPlaneSlope(bool skinned)
    {
        using var context = GpuDeviceContext.CreateHeadless();
        var input = new MaskInput(skinned, Occluded: true, Dissolve: 0.25f, SceneDepth: 1f)
        {
            Albedo = AlbedoKind.Opaque,
            Cut = false,
            Planar = true,
        };
        Frame dissolved = Capture(context.GpuDevice, bundled: true, input);
        var restrictedInput = input with { SceneDepth = SceneDepth };
        Frame restricted = Capture(context.GpuDevice, bundled: true, restrictedInput);
        Frame legacy = Capture(context.GpuDevice, bundled: false, restrictedInput);

        // The fixture plane rises from 0.2 to 0.8 across 48 raster columns and is flat along Y.
        const float slope = (0.8f - 0.2f) / (0.75f * Size);
        int biasOnly = 0, rejected = 0, dissolvedPixels = 0, comparedSurvivors = 0;
        for (int i = 0; i < dissolved.Depth.Length; i++)
        {
            float z = dissolved.Depth[i];
            bool keptByDissolve = z < 1f;
            bool expected = keptByDissolve && z - (2.5e-7f + slope) <= SceneDepth;
            Assert.Equal(expected ? z : 1f, restricted.Depth[i]);
            Assert.Equal(expected, restricted.Covered(i));
            if (expected && z > SceneDepth) biasOnly++;
            if (keptByDissolve && !expected) rejected++;
            if (!keptByDissolve && dissolved.Full[i] != 0) dissolvedPixels++;
            if (HasUniformNeighborhood(dissolved, i))
            {
                Assert.Equal(restricted.Depth[i], legacy.Depth[i]);
                Assert.Equal(restricted.Covered(i), legacy.Covered(i));
                if (expected) comparedSurvivors++;
            }
        }
        Assert.True(comparedSurvivors > 0);
        Assert.True(biasOnly > 0 && rejected > 0 && dissolvedPixels > 0,
            $"biased survivors {biasOnly}, depth rejections {rejected}, dissolve rejections {dissolvedPixels}");
        RequireDerivativeOrder(skinned ? "outline.skinned-visible" : "outline.rigid-visible");
    }

    [GpuFact]
    public void RigidMasksKeepTheMaterialMipAcrossAPartialInteriorCut()
    {
        using var context = GpuDeviceContext.CreateHeadless();
        var input = new MaskInput(Skinned: false, Occluded: true, Dissolve: 0f, SceneDepth: 1f)
        {
            SplitQuadCut = true,
            Albedo = AlbedoKind.MipProbe,
        };
        Frame mipped = Capture(context.GpuDevice, bundled: true, input);
        Frame legacy = Capture(context.GpuDevice, bundled: false, input);
        Frame opaque = Capture(context.GpuDevice, bundled: true, input with { Albedo = AlbedoKind.Opaque });
        Frame uncut = Capture(context.GpuDevice, bundled: true, input with { Cut = false });
        Assert.InRange(mipped.Full.Count(value => value == 255), 1, uncut.Full.Count(value => value == 255) - 1);
        Assert.Equal(opaque.Full, mipped.Full);
        Assert.Equal(opaque.Visible, mipped.Visible);
        int comparedSurvivors = 0;
        for (int i = 0; i < mipped.Full.Length; i++)
        {
            if (!HasUniformNeighborhood(opaque, i)) continue;
            Assert.Equal(mipped.Full[i], legacy.Full[i]);
            Assert.Equal(mipped.Covered(i), legacy.Covered(i));
            if (mipped.Covered(i)) comparedSurvivors++;
        }
        Assert.True(comparedSurvivors > 0);
        RequireDerivativeOrder("outline.rigid-full");
        RequireDerivativeOrder("outline.rigid-visible");
    }

    [GpuFact]
    public void CutEnabledRigidDissolveUsesAbsolutePosition()
    {
        using var context = GpuDeviceContext.CreateHeadless();
        var input = new MaskInput(Skinned: false, Occluded: true, Dissolve: 0.25f, SceneDepth: 1f);
        Frame legacy = Capture(context.GpuDevice, bundled: false, input);
        Frame compiled = Capture(context.GpuDevice, bundled: true, input);
        Frame solid = Capture(context.GpuDevice, bundled: true, input with { Dissolve = 0f });
        Frame uncut = Capture(context.GpuDevice, bundled: true, input with { Cut = false });
        Frame zeroOrigin = Capture(context.GpuDevice, bundled: true, input with { Origin = Vector3.Zero });

        Assert.Equal(solid.Full, compiled.Full);
        Assert.Equal(legacy.Visible, compiled.Visible);
        Assert.Equal(legacy.Depth, compiled.Depth);
        Assert.Equal(legacy.Color, compiled.Color);
        Assert.InRange(compiled.Depth.Count(depth => depth < 1f), 1, solid.Depth.Count(depth => depth < 1f) - 1);
        Assert.False(compiled.Visible.AsSpan().SequenceEqual(zeroOrigin.Visible));
        for (int i = 0; i < compiled.Depth.Length; i++)
            Assert.Equal(solid.Covered(i) && uncut.Covered(i), compiled.Covered(i));
        RequireDerivativeOrder("outline.rigid-visible");
    }

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(Size - 1, Size - 1, -1)]
    public void BackgroundCornersAreComparableUntilNearbyCoverageSplitsTheNeighborhood(int x, int y, int inward)
    {
        var control = new Frame([], [], new byte[Size * Size * 4], []);
        int corner = y * Size + x;
        Assert.True(HasUniformNeighborhood(control, corner));

        int neighbor = corner + inward * (Size + 1);
        MemoryMarshal.Cast<byte, Half>(control.Visible.AsSpan())[2 * neighbor] = (Half)1;
        Assert.False(HasUniformNeighborhood(control, corner));
    }

    // A coverage transition in the surrounding pixels can split a legacy derivative quad.
    static bool HasUniformNeighborhood(Frame control, int pixel)
    {
        var (y, x) = Math.DivRem(pixel, Size);
        bool covered = control.Covered(pixel);
        for (int row = Math.Max(0, y - 1); row <= Math.Min(Size - 1, y + 1); row++)
            for (int col = Math.Max(0, x - 1); col <= Math.Min(Size - 1, x + 1); col++)
                if (control.Covered(row * Size + col) != covered) return false;
        return true;
    }

    static void RequireDerivativeOrder(string id) =>
        SpirvFragmentDerivativeOrder.RequireBeforeDiscardOrReturn(OutlineShaderFixtures.Bundle.Get(id));

    static Frame Capture(IGpuDevice native, bool bundled, bool skinned, bool occluded, float dissolve, float sceneDepth) =>
        Capture(native, bundled, new MaskInput(skinned, occluded, dissolve, sceneDepth));

    static Frame Capture(IGpuDevice native, bool bundled, MaskInput input)
    {
        var (skinned, occluded, dissolve, sceneDepth) = input;
        using var device = new OutlineShaderFixtureDevice(native, bundled);
        const int outputSize = Size / 2;
        var factory = device.Factory;
        using var resources = new RenderResources(device, Size, Size, hdrColor: false);
        resources.Resize(Size, Size, mipped: occluded, sampleCount: 1, bloomEnabled: false, hdrColor: false, pings: false);
        using var color = factory.CreateTexture(GpuTextureDescription.Texture2D(
            outputSize, outputSize, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = factory.CreateFramebuffer(null, color);
        using var cut = CutMap(device, input.SplitQuadCut ? (byte)78 : (byte)75);
        using var outline = new TargetOutlineRenderer(device, target.Outputs);
        outline.SetInteriorCut(cut, CutUniforms);
        using var albedo = CreateAlbedo(device, input.Albedo);
        using var material = outline.CreateMaterialSet(albedo);
        using var indices = Upload(device, QuadIndices, sizeof(ushort), GpuBufferUsage.IndexBuffer);
        using var vertices = skinned
            ? Upload(device, Quad().Select(Skinned).ToArray(), SkinnedVertex.SizeInBytes, GpuBufferUsage.VertexBuffer)
            : Upload(device, Quad(), ModelVertex.SizeInBytes, GpuBufferUsage.VertexBuffer);

        outline.EnsureCapacity(1);
        outline.BeginGroup(Matrix4x4.Identity);
        var origin = input.Origin;
        if (skinned)
            outline.EnqueueSkinnedGpu(vertices, indices, QuadIndices.Length, GpuIndexFormat.UInt16, material,
                [Matrix4x4.Identity, input.Planar ? Matrix4x4.Identity : Matrix4x4.CreateTranslation(0.125f, 0.125f, 0f)], 0, Matrix4x4.Identity,
                alphaCutoff: 0.5f, dissolve: dissolve, dissolveComplement: false, renderOrigin: origin);
        else
            outline.EnqueueRigid(vertices, indices, QuadIndices.Length, GpuIndexFormat.UInt16, material, 0,
                Matrix4x4.Identity, alphaCutoff: 0.5f, dissolve: dissolve, dissolveComplement: false, renderOrigin: origin,
                cutInsideInteriors: input.Cut);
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

    static IGpuTexture CreateAlbedo(IGpuDevice device, AlbedoKind kind)
    {
        if (kind == AlbedoKind.MipProbe)
        {
            const uint baseSize = 128, levels = 3;
            var texture = device.Factory.CreateTexture(new GpuTextureDescription(
                baseSize, baseSize, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled, levels, 1, 1));
            for (uint level = 0; level < levels; level++)
            {
                uint size = baseSize >> (int)level;
                byte[] texels = new byte[size * size * 4];
                if (level == levels - 1) Array.Fill(texels, (byte)255);
                device.UpdateTexture(texture, texels, 0, 0, size, size, level, 0);
            }
            return texture;
        }

        var albedo = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            2, 2, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        byte[] pixels = Enumerable.Repeat((byte)255, 16).ToArray();
        if (kind == AlbedoKind.Cutout) pixels[11] = 0;
        device.UpdateTexture(albedo, pixels, 0, 0, 2, 2);
        return albedo;
    }

    enum AlbedoKind { Cutout, Opaque, MipProbe }

    readonly record struct MaskInput(bool Skinned, bool Occluded, float Dissolve, float SceneDepth)
    {
        public AlbedoKind Albedo { get; init; }
        public bool Cut { get; init; } = true;
        public bool SplitQuadCut { get; init; }
        public bool Planar { get; init; }
        public Vector3 Origin { get; init; } = new(0.125f, -0.25f, 0.5f);
    }

    sealed record Frame(byte[] Color, byte[] Full, byte[] Visible, float[] Depth)
    {
        internal bool Covered(int pixel) => MemoryMarshal.Cast<byte, Half>(Visible)[2 * pixel] > (Half)0;
    }
}
