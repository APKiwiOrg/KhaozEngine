using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

[Collection("NativeDeviceLifecycle")]
public sealed class AtmosphereUboLayoutTests
{
    [GpuFact]
    public void AtmosphereUbo_All24HostSlotsReachTheCompiledShader()
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        var device = gpu.GpuDevice;
        var factory = device.Factory;
        var uniforms = new AtmosphereRenderer.AtmosphereUbo
        {
            Planet = Lane(0), Rayleigh = Lane(1), Mie = Lane(2), Ozone = Lane(3),
            GroundHaze = Lane(4), Sun = Lane(5), Moon = Lane(6), Tint = Lane(7),
            Floors = Lane(8), Camera = Lane(9), Origin = Lane(10), SunT = Lane(11),
            MoonT = Lane(12), Right = Lane(13), Up = Lane(14), Back = Lane(15),
            Ray = Lane(16), Res = Lane(17), Tone = Lane(18), NightTint = Lane(19),
            FogScatter = Lane(20), FogSource = Lane(21), FogHorizon = Lane(22), FogShadow = Lane(23),
        };
        using var buffer = factory.CreateBuffer(new GpuBufferDescription(AtmosphereRenderer.UboBytes, GpuBufferUsage.UniformBuffer));
        using var layout = factory.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("Atmosphere", GpuResourceKind.UniformBuffer, GpuShaderStages.Fragment)));
        using var set = factory.CreateResourceSet(new GpuResourceSetDescription(layout, buffer));
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D(24, 1,
            GpuPixelFormat.R16G16B16A16Float, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        var program = GpuShaderBundle.FromAssembly(typeof(AtmosphereUboLayoutTests).Assembly).Get("atmosphere-ubo-layout");
        using var shaders = factory.CreateShaders(program);
        using var pipeline = factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            BlendAttachments = [GpuBlendAttachment.OverrideBlend],
            DepthStencil = GpuDepthStencilState.Disabled,
            Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, false, false),
            Topology = GpuPrimitiveTopology.TriangleList,
            ResourceLayouts = [layout],
            ShaderSet = shaders,
            VertexLayouts = [],
            Outputs = framebuffer.Outputs,
        });
        using var commands = factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(AtmosphereUboLayoutTests)))
        {
            commands.UpdateBuffer(buffer, 0, in uniforms);
            commands.SetFramebuffer(framebuffer);
            commands.ClearColorTarget(0, Color.Transparent);
            commands.SetPipeline(pipeline);
            commands.SetGraphicsResourceSet(0, set);
            commands.Draw(3);
        }
        device.Submit(commands);
        device.WaitForIdle();

        var pixels = TemporalTextureIo.Read(device, target);
        Assert.Equal(Enumerable.Range(0, 24).Select(Lane),
            Enumerable.Range(0, pixels.Length / 4).Select(i => new Vector4(pixels.AsSpan(i * 4, 4))));
    }

    static Vector4 Lane(int slot) => new(slot + .125f, -slot - .25f, slot + .5f, -slot - .75f);
}
