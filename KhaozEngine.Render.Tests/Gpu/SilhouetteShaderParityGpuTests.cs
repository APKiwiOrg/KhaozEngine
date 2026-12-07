using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using static KhaozEngine.Tests.Gpu.OutlineShaderParityInputs;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class SilhouetteShaderParityGpuTests
{
    [GpuTheory]
    [InlineData(false, false, "outline.silhouette", "landing12Graphics.outline-silhouette", "")]
    [InlineData(false, true, "outline.silhouette", "landing12Graphics.outline-silhouette", "visibility3")]
    [InlineData(true, false, "outline.silhouette-motion", "landing12Graphics.outline-silhouette-motion", "")]
    [InlineData(true, true, "outline.silhouette-motion", "landing12Graphics.outline-silhouette-motion", "visibility4")]
    public void HullColorAndPreservedAttachmentsMatchTheIndependentReference(bool motion, bool visibility,
        string productionId, string referenceId, string expectedVariant)
    {
        using var context = GpuDeviceContext.CreateHeadless();
        var reference = Capture(context.GpuDevice, useProduction: false, motion, visibility, (referenceId, expectedVariant));
        var compiled = Capture(context.GpuDevice, useProduction: true, motion, visibility, (productionId, expectedVariant));
        Assert.Contains((byte)0, reference.Color);
        Assert.Contains((byte)255, reference.Color);
        Assert.Equal(reference.Color, compiled.Color);
        Assert.All(compiled.Normal, value => Assert.Equal((byte)255, value));
        Assert.All(compiled.Depth, value => Assert.Equal(0.25f, value));
        if (motion) Assert.All(compiled.Motion, value => Assert.Equal(0.5f, value));
        if (visibility) Assert.All(compiled.Visibility, value => Assert.Equal((byte)255, value));
    }

    static Frame Capture(IGpuDevice native, bool useProduction, bool motion, bool visibility,
        (string Id, string Variant) expected)
    {
        using var device = new OutlineShaderFixtureDevice(native, useProduction);
        using var resources = new RenderResources(device, Size, Size, hdrColor: false);
        resources.Resize(Size, Size, mipped: false, sampleCount: 1, bloomEnabled: false, hdrColor: false,
            motion: motion, pings: false, visibility: visibility);
        using var cut = CutMap(device);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        using var silhouette = new SilhouetteRenderer(device, resources.ModelFB.Outputs, retired);
        silhouette.SetInteriorCut(cut, CutUniforms);
        ModelVertex[] quad = Quad();
        using var positions = Upload(device, quad, ModelVertex.SizeInBytes, GpuBufferUsage.VertexBuffer);
        using var normals = Upload(device, quad.Select(vertex => vertex.Normal).ToArray(), 3 * sizeof(float),
            GpuBufferUsage.VertexBuffer);
        ushort[] bothWindings = [.. QuadIndices, .. QuadIndices.Reverse()];
        using var indices = Upload(device, bothWindings, sizeof(ushort), GpuBufferUsage.IndexBuffer);
        silhouette.EnsureCapacity(1);
        silhouette.BeginFrame(Matrix4x4.Identity);
        silhouette.Enqueue(positions, normals, indices, bothWindings.Length, GpuIndexFormat.UInt16, 0,
            Matrix4x4.CreateTranslation(0.0625f, 0f, 0f), new Color(1f, 0f, 0f, 1f), 0.125f, cutInsideInteriors: true);

        using var commands = new RecordingGpuCommandList(device.Factory.CreateCommandList()) { Steps = [] };
        using (GpuRecording.Open(device, commands, nameof(SilhouetteShaderParityGpuTests)))
        {
            commands.SetFramebuffer(resources.ModelFB);
            commands.ClearDepthStencil(1f);
            commands.ClearColorTarget(0, Color.Transparent);
            commands.ClearColorTarget(1, Color.White);
            commands.ClearColorTarget(2, new Color(0.25f, 0f, 0f, 0f));
            if (motion) commands.ClearColorTarget((uint)MotionMath.Attachment, new Color(0.5f, 0.5f, 0f, 0f));
            if (visibility) commands.ClearColorTarget((uint)ShadowVisibilityTargets.Attachment(motion), Color.White);
            silhouette.Flush(commands);
        }
        Submit(device, commands.Inner);

        Assert.Equal(expected, Assert.Single(device.DrawPrograms(commands.Steps!).Select(draw => draw.Program).Distinct()));

        return new(
            GpuReadback.ToRgba(device, resources.ColorTex, Size, Size),
            GpuReadback.ToRgba(device, resources.NormalTex, Size, Size),
            TemporalTextureIo.Read(device, resources.DepthColorTex),
            motion ? TemporalTextureIo.Read(device, resources.MotionTex!) : [],
            visibility ? OutlineShaderParityReadback.Read(device, resources.LitVisibilityTex!, 1) : []);
    }

    sealed record Frame(byte[] Color, byte[] Normal, float[] Depth, float[] Motion, byte[] Visibility);
}
