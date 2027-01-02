using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeTheory]
    [InlineData("corners")]
    [InlineData("rounded-fractional-edges")]
    [InlineData("samplers")]
    [InlineData("frames")]
    [InlineData("arc")]
    [InlineData("triangle")]
    [InlineData("fills")]
    [InlineData("clips")]
    [InlineData("unsnapped-clip-edges")]
    [InlineData("transforms")]
    [InlineData("snapping")]
    [InlineData("snapped-shadow-clip")]
    [InlineData("arc-modes")]
    [InlineData("shadow-outer")]
    [InlineData("shadow-inset")]
    [InlineData("shadow-cutout")]
    [InlineData("shadow-solid")]
    [InlineData("layers")]
    [InlineData("mask")]
    [InlineData("inline-layer")]
    [InlineData("fill-modes")]
    [InlineData("picture-corners")]
    public void VulkanCanvasShapesMatchCpuReference(string shape)
    {
        using var device = new CppVulkanProvider().CreateHeadless().Device;
        CanvasShapesMatchCpuReference(device, shape);
    }

    [MetalCandidateTheory]
    [InlineData("corners")]
    [InlineData("rounded-fractional-edges")]
    [InlineData("samplers")]
    [InlineData("frames")]
    [InlineData("arc")]
    [InlineData("triangle")]
    [InlineData("fills")]
    [InlineData("clips")]
    [InlineData("unsnapped-clip-edges")]
    [InlineData("transforms")]
    [InlineData("snapping")]
    [InlineData("snapped-shadow-clip")]
    [InlineData("arc-modes")]
    [InlineData("shadow-outer")]
    [InlineData("shadow-inset")]
    [InlineData("shadow-cutout")]
    [InlineData("shadow-solid")]
    [InlineData("layers")]
    [InlineData("mask")]
    [InlineData("inline-layer")]
    [InlineData("fill-modes")]
    [InlineData("picture-corners")]
    public void MetalCanvasShapesMatchCpuReference(string shape)
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        CanvasShapesMatchCpuReference(device, shape);
    }

    static void CanvasShapesMatchCpuReference(IGpuDevice device, string shape)
    {
        var factory = device.Factory;
        using var target = factory.CreateTexture(GpuTextureDescription.Texture2D(CanvasWidth, CanvasHeight,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var framebuffer = factory.CreateFramebuffer(null, target);
        using var commands = factory.CreateCommandList();
        using var canvas = new NativeCanvas(device);
        using var picture = factory.CreateTexture(GpuTextureDescription.Texture2D(4, 4,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        device.UpdateTexture(picture, CanvasShapeReference.Texels(), 0, 0, 4, 4);

        using var rows = new CanvasRows();
        Func<int, int, Vector4> expected = CanvasShapeReference.Build(shape, rows, picture);
        using (GpuRecording.Open(device, commands, nameof(CanvasShapesMatchCpuReference)))
        {
            commands.SetFramebuffer(framebuffer);
            commands.ClearColorTarget(0, new Color(0, 0, 0, 0));
            uint layers = canvas.Record(commands, framebuffer, rows).layers;
            if (shape is "layers" or "mask" or "inline-layer")
                Assert.Equal(shape == "layers" ? 2u : shape == "mask" ? 1u : 0u, layers);
        }
        device.Submit(commands);
        var actual = GpuReadback.ToRgba(device, target, CanvasWidth, CanvasHeight);
        float maxDifference = 0;
        var worstExpected = Vector4.Zero;
        var worstActual = Vector4.Zero;
        int worstX = 0;
        int worstY = 0;
        for (int y = 0; y < CanvasHeight; y++)
        for (int x = 0; x < CanvasWidth; x++)
        {
            Vector4 sample = expected(x, y) * 255;
            int offset = (y * CanvasWidth + x) * 4;
            Vector4 pixel = new(actual[offset], actual[offset + 1], actual[offset + 2], actual[offset + 3]);
            // Allow a sampling row of edge coverage plus byte rounding against the denser CPU reference.
            float difference = Vector4.Abs(sample - pixel).MaxChannel();
            if (difference > maxDifference)
            {
                maxDifference = difference;
                worstExpected = sample;
                worstActual = pixel;
                worstX = x;
                worstY = y;
            }
        }

        // Leave headroom above the worst differences measured against the CPU sampling grid on M2 Max Metal.
        float tolerance = shape switch
        {
            "corners" or "rounded-fractional-edges" or "picture-corners" or "clips" => 7f,
            "arc" or "arc-modes" or "transforms" => 10f,
            "shadow-outer" => 4f,
            "shadow-cutout" => 8f,
            "shadow-inset" => 15f,
            _ => 2f,
        };
        Assert.True(maxDifference <= tolerance,
            $"{shape} at ({worstX}, {worstY}), expected {worstExpected}, got {worstActual}, difference {maxDifference}, tolerance {tolerance}.");
    }
}
