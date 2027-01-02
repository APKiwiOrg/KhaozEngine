using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeFact]
    public void VulkanThemeTextClipsAtTheCssBaseline() =>
        ThemeTextClipsAtTheCssBaseline(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalThemeTextClipsAtTheCssBaseline() =>
        ThemeTextClipsAtTheCssBaseline(new CppMetalProvider().CreateHeadless().Device);

    private static void ThemeTextClipsAtTheCssBaseline(IGpuDevice device)
    {
        using var owned = device;
        using var folder = new ThemeCanvasFolder();
        folder.Write(""" "styles":{"box":{}} """);
        const string letters = "Hgy";
        var bounds = new Vector4(4, 5, 16, 16);
        foreach (float factor in new[] { 1f, 1.25f, 1.5f, 2f })
        {
            using var theme = new ThemeAssets(device, folder.Prepare(factor));
            using var actual = new CanvasRows();
            new ThemeTextDrawing(actual).Text(theme, theme.Styles.Text("text"), letters, bounds, new ThemeTextLayout());

            using var face = new NativeFont(KhaozEngine.Render2D.DefaultFont.Bytes);
            using var expected = new CanvasRows();
            var style = new khaoz_text_style { size = 16 * factor };
            expected.BeginClip(bounds * factor);
            float baseline = System.MathF.Round(18 * factor, System.MidpointRounding.AwayFromZero);
            expected.Text(face, letters, new(bounds.X * factor, baseline - face.Metrics(style.size).ascent), style, Vector4.One);
            expected.EndClip();

            byte[] pixels = ReadThemeRows(device, actual, 64, 64);
            Assert.Contains(pixels, channel => channel != 0);
            Assert.True(pixels.SequenceEqual(ReadThemeRows(device, expected, 64, 64)));
        }
    }
}
