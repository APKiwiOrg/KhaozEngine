using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class AtmosphereFogHorizonGpuTests : IClassFixture<AtmosphereGoldenScene>
{
    readonly AtmosphereGoldenScene _fixture;

    public AtmosphereFogHorizonGpuTests(AtmosphereGoldenScene fixture) => _fixture = fixture;

    [GpuFact]
    public void FogColour_ApproachesTheDownwardColourWithZeroSlope()
    {
        using var fixture = new AtmosphereGoldenScene { Renderer = RendererKind.Managed };
        fixture.CaptureEffects(scene =>
        {
            fixture.TimeOfDay = .747f;
            ((FlyCamera3D)scene.CameraOverride!).Position = Vector3.Zero;
        }, _ => { });
        var device = fixture.GpuDevice;
        var factory = device.Factory;
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D(4, 1,
            GpuPixelFormat.R16G16B16A16Float, GpuTextureUsage.RenderTarget));
        using var staging = factory.CreateTexture(GpuTextureDescription.Texture2D(4, 1,
            GpuPixelFormat.R16G16B16A16Float, GpuTextureUsage.Staging));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        var program = GpuShaderBundle.FromAssembly(typeof(AtmosphereFogHorizonGpuTests).Assembly)
            .Get("atmosphere-fog-horizon");
        using var shaders = factory.CreateShaders(program);
        using var layout = factory.CreateResourceLayout(new GpuResourceLayoutDescription(AtmosphereBindings.AppendLayout()));
        using var set = factory.CreateResourceSet(new GpuResourceSetDescription(layout,
            fixture.Scene.AtmosphereForTests.Bindings.AppendResources()));
        using var pipeline = factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            BlendAttachments = new[] { GpuBlendAttachment.OverrideBlend },
            DepthStencil = GpuDepthStencilState.Disabled,
            Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise,
                depthClipEnabled: false, scissorTestEnabled: false),
            Topology = GpuPrimitiveTopology.TriangleList,
            ResourceLayouts = new[] { layout },
            ShaderSet = shaders,
            VertexLayouts = new List<GpuVertexLayoutDescription>(),
            Outputs = framebuffer.Outputs,
        });
        using var commands = factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(AtmosphereFogHorizonGpuTests)))
        {
            var scene = fixture.Scene;
            var post = scene.Post;
            var model = post.ResolveAtmosphereModel();
            var frame = AtmosphereRenderer.ResolveFrame(post, model);
            var camera = scene.CameraOverride!;
            var lighting = model.EvaluateLighting(0, frame);
            var scattering = AtmosphereFogScattering.Evaluate(post.Atmosphere, model, frame, 0,
                lighting.SunTransmittance, lighting.MoonTransmittance);
            var uniforms = AtmosphereRenderer.PackUbo(post.Atmosphere, frame, lighting, scattering,
                camera.Eye, Vector3.Zero, camera.View, camera.Projection, 1, 1, post.Hdr);
            commands.UpdateBuffer(scene.AtmosphereForTests.Bindings.Uniforms, 0, in uniforms);
            commands.SetFramebuffer(framebuffer);
            commands.SetPipeline(pipeline);
            commands.SetGraphicsResourceSet(0, set);
            commands.Draw(3);
            commands.CopyTexture(target, staging);
        }
        device.Submit(commands);
        device.WaitForIdle();
        var mapping = device.Map(staging, GpuMapMode.Read);
        var bytes = new byte[32];
        try { Marshal.Copy(mapping.Data, bytes, 0, bytes.Length); }
        finally { device.Unmap(staging); }
        float Channel(int pixel, int channel) => (float)BitConverter.ToHalf(bytes, 8 * pixel + 2 * channel);
        Vector3 Rgb(int pixel) => new(Channel(pixel, 0), Channel(pixel, 1), Channel(pixel, 2));
        var slope = Rgb(0);
        Console.WriteLine($"FOG_HORIZON_GPU_SLOPE relativeSlopePerRadian={slope}");
        Assert.True(slope.Length() < .01f, $"The upward GPU fog colour slope {slope} must meet the downward colour.");
        var sceneAfterDraw = fixture.Scene;
        float height = sceneAfterDraw.CameraOverride!.Eye.Y;
        var expectedTransmission = AtmosphereFog.Transmittance(sceneAfterDraw.Post.Atmosphere, 100000, height, height);
        Assert.NotEqual(Vector3.One, expectedTransmission);
        Assert.InRange(Vector3.Distance(expectedTransmission, Rgb(1)), 0, .001f);
        Assert.Equal(Vector3.One, Rgb(2));
        Assert.Equal(Vector3.One, Rgb(3));
        Assert.Equal((1f, 1f, 1f), (Channel(1, 3), Channel(2, 3), Channel(3, 3)));
    }

    [GpuFact]
    public void FoggedReceiver_HasContinuousColourAcrossEyeLevel()
    {
        foreach (float height in new[] { 1f, 2f, 16f })
            foreach (float time in new[] { .747f, .625f })
            {
                byte[] pixels = _fixture.CaptureEffects(scene =>
                {
                    _fixture.TimeOfDay = time;
                    var camera = (FlyCamera3D)scene.CameraOverride!;
                    camera.Position = new Vector3(0, height, 0);
                    camera.Yaw = -MathF.PI / 2;
                    camera.Pitch = 0;
                    camera.FieldOfView = MathF.PI / 180;
                    camera.FarPlane = 100000;
                    scene.Post.Atmosphere.HazeDensityPerKm = 100;
                }, scene => scene.DrawBillboard(new Vector3(-20000, height, 0), 4000,
                    KhaozEngine.Primitives.Color.Black));
                AtmosphereGoldenScene.WriteCapture($"scene3d_atmosphere_fog_horizon_{height}_{time}", pixels);
                int largestStep = 0;
                for (int y = 1; y < AtmosphereGoldenScene.Height; y++)
                    for (int channel = 0; channel < 3; channel++)
                    {
                        int index = (y * AtmosphereGoldenScene.Width + AtmosphereGoldenScene.Width / 2) * 4 + channel;
                        largestStep = Math.Max(largestStep, Math.Abs(pixels[index] - pixels[index - AtmosphereGoldenScene.Width * 4]));
                    }
                Console.WriteLine($"FOG_HORIZON_GPU height={height} time={time} maxAdjacentByteStep={largestStep}");
                Assert.True(largestStep <= 2, $"Fog colour changes by {largestStep} display levels over 1/320 degree.");
            }
    }

    [GpuFact]
    public void SharedFixture_HorizonCaptureMatchesFreshScene()
    {
        _fixture.CaptureEffects(scene => scene.Post.Atmosphere.Enabled = false, _ => { });
        _fixture.CaptureEffects(scene => scene.Post.Hdr.Exposure = 3, _ => { });
        static void Configure(AtmosphereGoldenScene fixture, Scene3D scene)
        {
            fixture.TimeOfDay = .747f;
            var camera = (FlyCamera3D)scene.CameraOverride!;
            camera.Position = new Vector3(0, 16, 0);
            camera.Yaw = -MathF.PI / 2;
            camera.Pitch = 0;
            camera.FieldOfView = MathF.PI / 180;
            camera.FarPlane = 100000;
            scene.Post.Atmosphere.HazeDensityPerKm = 100;
        }
        static void Draw(Scene3D scene) => scene.DrawBillboard(new Vector3(-20000, 16, 0), 4000,
            KhaozEngine.Primitives.Color.Black);
        using var fresh = new AtmosphereGoldenScene();
        var expected = GoldenCompare.Downsample(fresh.CaptureEffects(scene => Configure(fresh, scene), Draw),
            AtmosphereGoldenScene.Width, AtmosphereGoldenScene.Height);
        var actual = GoldenCompare.Downsample(_fixture.CaptureEffects(scene => Configure(_fixture, scene), Draw),
            AtmosphereGoldenScene.Width, AtmosphereGoldenScene.Height);
        Assert.NotEmpty(expected);
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
            Assert.InRange(MathF.Abs(expected[i] - actual[i]), 0, GoldenCompare.InSessionTolerance);
    }
}
