using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class AmbientOcclusionGpuTests(ITestOutputHelper output)
{
    const int Width = 17, Height = 13;

    [GpuFact]
    public void CompositeSubtractsOnlyFogTransmittedDiffuseAndPreservesDestinationAlpha()
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        var device = gpu.GpuDevice;
        using var targets = new RenderResources(device, Width, Height, hdrColor: true);
        Assert.Equal(GpuPixelFormat.R16G16B16A16Float, targets.ColorTex.Format);
        using var ao = new OpaqueAmbientOcclusion(device, targets);
        var projection = Matrix4x4.CreateOrthographicOffCenter(-1.2f, .8f, -.8f, .6f, 0f, 1f);
        var view = Matrix4x4.CreateRotationY(-MathF.PI / 2);
        var viewProjection = view * projection;
        var frame = new FrameView(view, projection, viewProjection, viewProjection, Vector3.Zero, Width, Height, 0, Vector2.Zero);
        var settings = new AmbientOcclusionSettings { RadiusMeters = .95f, Strength = .8f };
        var depths = new float[Width * Height];
        var normals = new byte[depths.Length * 4];
        for (int i = 0; i < depths.Length; i++)
        {
            depths[i] = i % Width < 8 ? .65f : .25f;
            normals[4 * i] = 255;
            normals[4 * i + 1] = normals[4 * i + 2] = 128;
        }
        device.UpdateTexture(targets.DepthColorTex, MemoryMarshal.AsBytes(depths.AsSpan()).ToArray(), 0, 0, Width, Height);
        device.UpdateTexture(targets.NormalTex, normals, 0, 0, Width, Height);

        Vector3 ambient = new(.75f, .5f, .25f), transmission = new(.4f, .25f, .6f);
        Vector3 transmitted = ambient * transmission;
        Color destination = new(1.5f, .3125f, .1875f, .375f);
        float[] baseline = Capture(Vector3.Zero, .75f, composite: false);
        float[] unattenuated = Capture(ambient, .75f);
        float[] fogged = Capture(transmitted, .75f);
        Assert.Equal(baseline, Capture(transmitted, .25f));
        Assert.Equal(baseline, Capture(Vector3.Zero, .75f));

        int sample = (6 * Width + 7) * 4;
        float[] foggedAtClearDepth = Capture(transmitted, .75f, backgroundDepth: depths[sample / 4]);
        Assert.Equal(new Vector3(destination.R, destination.G, destination.B), Rgb(baseline, sample));
        Vector3 fullLoss = Rgb(baseline, sample) - Rgb(unattenuated, sample);
        Vector3 foggedLoss = Rgb(baseline, sample) - Rgb(fogged, sample);
        output.WriteLine($"Receiver RGB loss before fog: {fullLoss}, fog-transmitted: {foggedLoss}, fogged alpha: {fogged[sample + 3]}");
        Assert.True(fullLoss.X > 0 && fullLoss.Y > 0 && fullLoss.Z > 0, $"Unattenuated RGB loss: {fullLoss}");
        Assert.True(foggedLoss.X > 0 && foggedLoss.Y > 0 && foggedLoss.Z > 0, $"Fogged RGB loss: {foggedLoss}");
        AssertLossNear("Unattenuated GLSL reference", fullLoss, new(.021484375f, .01416015625f, .007080078125f));
        AssertLossNear("Fog-transmitted GLSL reference", foggedLoss, new(.0087890625f, .003662109375f, .0042724609375f));
        AssertLossNear("Fog transmission", foggedLoss, fullLoss * transmission);
        AssertLossNear("Covered receiver at clear depth", Rgb(baseline, sample) - Rgb(foggedAtClearDepth, sample), foggedLoss);
        for (int i = 3; i < baseline.Length; i += 4)
        {
            Assert.Equal(destination.A, baseline[i]);
            Assert.Equal(baseline[i], fogged[i]);
            Assert.Equal(baseline[i], unattenuated[i]);
            Assert.Equal(baseline[i], foggedAtClearDepth[i]);
        }

        float[] Capture(Vector3 diffuse, float coverage, bool composite = true, float backgroundDepth = 1f)
        {
            using var commands = device.Factory.CreateCommandList();
            using (GpuRecording.Open(device, commands, nameof(AmbientOcclusionGpuTests)))
            {
                Assert.True(ao.Prepare(commands, frame, settings, backgroundDepth));
                commands.SetFramebuffer(ao.BlobFramebuffer);
                commands.ClearColorTarget(0, destination);
                commands.ClearColorTarget(1, new Color(diffuse.X, diffuse.Y, diffuse.Z, coverage));
                if (composite)
                {
                    ao.DrawHorizon(commands);
                    ao.DrawComposite(commands, targets.ColorDepthFB);
                }
            }
            device.Submit(commands);
            device.WaitForIdle();
            return TemporalTextureIo.Read(device, targets.ColorTex);
        }
    }

    [GpuFact]
    public void BlobAttenuatesAmbientRgbByItsEmittedAlphaAndPreservesCoverage()
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        var device = gpu.GpuDevice;
        using var targets = new RenderResources(device, Width, Height, hdrColor: true);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        using var decals = new GroundDecalRenderer(device, targets.ColorDepthFB.Outputs, retired);
        using var ao = new OpaqueAmbientOcclusion(device, targets);
        decals.EnsureAmbientBlobPipeline(ao.BlobFramebuffer.Outputs);
        targets.AmbientOcclusion = ao;
        try
        {
            var ambient = new Color(.75f, .5f, .25f, .625f);
            var decal = new GroundDecal
            {
                Center = new Vector3(0f, 0f, .5f),
                Shape = DecalShape.Circle,
                Size = new Vector4(.5f, 0f, 0f, 0f),
                FillColor = new Color(0f, 0f, 0f, .375f),
                FillFraction = 1f,
                InteriorDim = .5f,
                EdgeThickness = .05f,
                YTolerance = .125f,
                MaxStep = .25f,
            };
            var depth = new float[Width * Height];
            Array.Fill(depth, .5f);
            TemporalTextureIo.Upload(device, targets.DepthColorTex, depth);
            using var commands = device.Factory.CreateCommandList();
            var diffuse = ao.DiffuseTexture;
            var (clearColor, clearAmbient) = Capture(drawBlob: false);
            var (blobColor, blobAmbient) = Capture(drawBlob: true);
            int center = (Height / 2 * Width + Width / 2) * 4;
            Assert.Equal(new Vector3(ambient.R, ambient.G, ambient.B), Rgb(clearAmbient, center));
            Assert.Equal(ambient.A, clearAmbient[center + 3]);
            float transmittance = blobColor[center] / clearColor[center];
            Assert.Equal(1f - decal.FillColor.A * (1f - decal.InteriorDim), transmittance);
            Assert.Equal(Rgb(clearAmbient, center) * transmittance, Rgb(blobAmbient, center));
            Assert.Equal(clearAmbient[center + 3], blobAmbient[center + 3]);
            Assert.Equal(Rgb(clearAmbient, 0), Rgb(blobAmbient, 0));
            Assert.Equal(clearAmbient[3], blobAmbient[3]);

            (float[] Color, float[] Ambient) Capture(bool drawBlob)
            {
                using (GpuRecording.Open(device, commands, nameof(BlobAttenuatesAmbientRgbByItsEmittedAlphaAndPreservesCoverage)))
                {
                    commands.SetFramebuffer(ao.BlobFramebuffer);
                    commands.ClearDepthStencil(.5f);
                    commands.ClearColorTarget(0, new Color(1f, .5f, .25f, .75f));
                    commands.ClearColorTarget(1, ambient);
                    if (drawBlob)
                        decals.Draw(commands, targets, Matrix4x4.Identity, 0f, GroundDecalQuality.Full, true,
                            GroundDecalRenderer.FramePass.BlobShadow, Vector3.Zero, [decal]);
                }
                device.Submit(commands);
                device.WaitForIdle();
                return (TemporalTextureIo.Read(device, targets.ColorTex), TemporalTextureIo.Read(device, diffuse));
            }
        }
        finally
        {
            targets.AmbientOcclusion = null;
        }
    }

    static Vector3 Rgb(float[] pixels, int offset) => new(pixels[offset], pixels[offset + 1], pixels[offset + 2]);

    static void AssertLossNear(string comparison, Vector3 actual, Vector3 expected)
    {
        // Allow a few half-float steps at the three destination values.
        var tolerance = new Vector3(2f / 1024, 4f / 4096, 4f / 8192);
        Vector3 error = Vector3.Abs(actual - expected);
        Assert.True(error.X <= tolerance.X && error.Y <= tolerance.Y && error.Z <= tolerance.Z,
            $"{comparison} expected loss {expected}, read {actual}");
    }
}
