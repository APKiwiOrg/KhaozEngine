using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeFact]
    public void VulkanCanvasKeepsTextBlendUnderARoundedClip() =>
        CanvasKeepsTextBlendUnderARoundedClip(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasKeepsTextBlendUnderARoundedClip() =>
        CanvasKeepsTextBlendUnderARoundedClip(new CppMetalProvider().CreateHeadless().Device);

    private static void CanvasKeepsTextBlendUnderARoundedClip(IGpuDevice device)
    {
        using var owned = device;
        using var font = new NativeFont(DefaultFont.Bytes);
        const int size = 32;
        byte[] normal = Draw(additive: false, radius: 12);
        byte[] additive = Draw(additive: true, radius: 12);
        byte[] rectangular = Draw(additive: false, radius: 0);
        bool hasText = false, clipsLetter = false;
        for (int index = 0; index < normal.Length; index += 4)
        {
            int red = normal[index];
            hasText |= red >= 110;
            clipsLetter |= rectangular[index] > red + 16;
            Assert.InRange(red, 0, 128);
            Assert.InRange((int)additive[index], red - 1, red + 1);
            Assert.InRange((int)additive[index + 1], 63, 65);
            int green = 64 - (red + 2) / 4;
            Assert.InRange((int)normal[index + 1], green - 1, green + 1);
        }
        Assert.True(hasText);
        Assert.True(clipsLetter, "The rounded clip intersects the letter.");

        byte[] Draw(bool additive, float radius)
        {
            using var rows = new CanvasRows();
            rows.Box(new Vector4(0, 0, size, size), new Vector4(0, 64f / 255, 0, 1));
            rows.BeginClip(new Vector4(0, 0, 24, 24), new Vector4(radius));
            rows.Text(font, "H", new Vector2(-1, -3), new khaoz_text_style { size = 22 },
                new Vector4(1, 0, 0, 0.5f), additive ? CanvasRows.Additive : 0);
            rows.EndClip();
            return RenderCanvasText(device, size, size, rows);
        }
    }
}
