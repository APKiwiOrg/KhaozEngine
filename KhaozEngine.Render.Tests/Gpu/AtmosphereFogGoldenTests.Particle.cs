using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class AtmosphereFogGoldenTests
{
    [GpuFact]
    public void ParticleFogScalesHazeByFractionalCoverageAndAdditivity()
    {
        using var fixture = new AtmosphereGoldenScene { Renderer = RendererKind.Managed };
        fixture.CaptureEffects(FogControls, _ => { });
        var scene = fixture.Scene;
        var post = scene.Post;
        var model = post.ResolveAtmosphereModel();
        var atmosphereFrame = AtmosphereRenderer.ResolveFrame(post, model);
        var camera = scene.CameraOverride!;
        var lighting = model.EvaluateLighting(0, atmosphereFrame);
        var scattering = AtmosphereFogScattering.Evaluate(post.Atmosphere, model, atmosphereFrame, 0,
            lighting.SunTransmittance, lighting.MoonTransmittance);
        var atmosphere = AtmosphereRenderer.PackUbo(post.Atmosphere, atmosphereFrame, lighting, scattering,
            camera.Eye, Vector3.Zero, camera.View, camera.Projection, 1, 1, post.Hdr);
        var bindings = scene.AtmosphereForTests.Bindings;
        var device = fixture.GpuDevice;
        var factory = device.Factory;
        const GpuPixelFormat format = GpuPixelFormat.R16G16B16A16Float;
        using var color = factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1, format, GpuTextureUsage.RenderTarget));
        using var target = factory.CreateFramebuffer(null, color);
        using var depth = factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1, GpuPixelFormat.R32Float, GpuTextureUsage.Sampled));
        using var white = factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        device.UpdateTexture(depth, BitConverter.GetBytes(1f), 0, 0, 1, 1);
        device.UpdateTexture(white, new byte[] { 255, 255, 255, 255 }, 0, 0, 1, 1);

        using var shaders = factory.CreateShaders(Render3DShaderBundle.Get("effects.particle"));
        using var layout = factory.CreateResourceLayout(VulkanDescriptorLimitTests.ShippedLayouts["Particle"]);
        using var frameBuffer = factory.CreateBuffer(new GpuBufferDescription(192, GpuBufferUsage.UniformBuffer));
        using var instances = factory.CreateBuffer(new GpuBufferDescription(96, GpuBufferUsage.VertexBuffer));
        using var set = factory.CreateResourceSet(new GpuResourceSetDescription(layout,
            bindings.AppendResources(frameBuffer, depth, device.PointSampler,
                white, white, device.LinearSampler)));
        var attributes = new[] { "ICenterSize", "IVelocityRot", "IColor", "IShape", "IExtra", "IFlip" }
            .Select(name => new GpuVertexElement(name, GpuVertexElementFormat.Float4)).ToArray();
        using var pipeline = factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            DepthStencil = GpuDepthStencilState.Disabled,
            Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise,
                depthClipEnabled: true, scissorTestEnabled: false),
            Topology = GpuPrimitiveTopology.TriangleList,
            ResourceLayouts = [layout],
            ShaderSet = shaders,
            VertexLayouts = [new GpuVertexLayoutDescription(stride: 96, instanceStepRate: 1, elements: attributes)],
            Outputs = target.Outputs,
        });
        using var commands = factory.CreateCommandList();
        const float size = 100f;
        var frame = new ParticleRenderer.FrameUniforms
        {
            ViewProj = GpuClip.Correct(Matrix4x4.CreateScale(1 / size, 1 / size, 0)
                * Matrix4x4.CreateTranslation(0, 0, .5f), device.Capabilities),
            InvViewProj = Matrix4x4.Identity,
            CamRight = Vector4.UnitX,
            CamUp = Vector4.UnitY,
            Params = new Vector4(0, 1, 1, 1),
        };
        var source = new Vector3(.5f, .25f, .125f);
        Vector4 Draw(float coverage, float additivity, bool enabled = true)
        {
            frame.Params.W = enabled ? 1 : 0;
            var instance = new ParticleRenderer.ParticleInstance
            {
                CenterSize = new Vector4(0, 0, 20000, size),
                Color = new(source, coverage),
                Extra = new(0, additivity, 0, 1),
                Flip = new(0, 0, 0, ParticleRenderer.PackFlipGrid(1, 1, 0)),
            };
            using (GpuRecording.Open(device, commands, nameof(ParticleFogScalesHazeByFractionalCoverageAndAdditivity)))
            {
                commands.UpdateBuffer(bindings.Uniforms, 0, in atmosphere);
                commands.UpdateBuffer(frameBuffer, 0, in frame);
                commands.UpdateBuffer(instances, 0, in instance);
                commands.SetFramebuffer(target);
                commands.ClearColorTarget(0, new Color(1, 1, 1, 1));
                commands.SetPipeline(pipeline);
                commands.SetGraphicsResourceSet(0, set);
                commands.SetVertexBuffer(0, instances);
                commands.Draw(6, 1, 0, 0);
            }
            device.Submit(commands);
            return new Vector4(TemporalTextureIo.Read(device, color));
        }

        const float coverage = .5f, additivity = .25f;
        Vector4 opaque = Draw(1, 0);
        Vector4 additive = Draw(1, 1);
        Assert.True(Vector4.Distance(opaque with { W = 0 }, additive) > .01f);
        Vector4 expected = Vector4.Lerp(opaque, additive, additivity) * coverage;
        Vector4 partialAdditive = Draw(coverage, additivity);
        Assert.True(Vector4.Distance(expected, partialAdditive) <= .002f,
            $"Fractional coverage and additivity produced {partialAdditive}, expected {expected}.");

        var transmission = AtmosphereFog.Transmittance(fixture.Scene.Post.Atmosphere, 20000, 0, 0);
        Assert.InRange(Vector3.Distance(source * transmission, new(additive.X, additive.Y, additive.Z)), 0, .002f);
        Assert.Equal(0, additive.W);
        Assert.Equal(Vector4.Zero, Draw(0, additivity));
        Assert.Equal(new Vector4(source * coverage, coverage * (1 - additivity)), Draw(coverage, additivity, enabled: false));
    }
}
