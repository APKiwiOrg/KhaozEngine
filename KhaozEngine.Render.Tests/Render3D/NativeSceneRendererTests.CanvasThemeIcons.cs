using System.Collections.Generic;
using System.IO;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeFact]
    public void VulkanThemeIconsUseTheirOutlineAndStatePaint() =>
        ThemeIconsUseTheirOutlineAndStatePaint(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalThemeIconsUseTheirOutlineAndStatePaint() =>
        ThemeIconsUseTheirOutlineAndStatePaint(new CppMetalProvider().CreateHeadless().Device);

    private static void ThemeIconsUseTheirOutlineAndStatePaint(IGpuDevice device)
    {
        using var owned = device;
        using var folder = new ThemeCanvasFolder();
        File.WriteAllBytes(folder.File("icons.ttf"), ThemeIconFontFixture.Build());
        const string fonts = """{"plain":{"file":"font.ttf"},"icons":{"file":"icons.ttf"}}""";
        folder.Write("""
            "styles":{"box":{"ink":"#ff8000","hover":{"content":{"tint":"#80ff40","grey":0.5,"bright":0.25,"opacity":0.5}}}},
            "icons":{"font":"icons","names":{"square":"e001","triangle":"e002","ring":"f0001"}}
            """, fonts);
        var notices = new List<ThemeNotice>();
        using var theme = new ThemeAssets(device, folder.Prepare(), notices.Add);
        using var rows = new CanvasRows();
        var drawing = new ThemeDrawing(rows);
        var icons = new ThemeIconDrawing(rows);
        drawing.BeginFrame(theme, 0, steady: true);
        var box = drawing.BeginBox(new(0, 0, 96, 64), theme.Styles.Style("box"), ThemeBlend.At(StyleState.Hover),
            focus: false, window: false, opacity: 1);
        icons.Icon(theme, box, theme.Styles.Icon("square"), new(8.062f, 7.777f), 24);
        icons.Icon(theme, box, theme.Styles.Icon("triangle"), new(38, 8), 16);
        icons.Icon(theme, box, theme.Styles.Icon("ring"), new(64, 8), 12);
        icons.Icon(theme, box, theme.Styles.Icon("missing"), new(8, 38), 24);
        icons.Icon(theme, box, theme.Styles.Icon("missing"), new(8, 38), 24);
        drawing.EndBox(box);
        Assert.Single(notices, notice => notice.Kind == ThemeNoticeKind.IconUnknown);

        byte[] pixels = ReadThemeRows(device, rows, 96, 64);
        var paint = new Vector4(77, 77, 37, 128);
        ThemePixel(pixels, 20, 20, paint, tolerance: 2, stride: 96);
        ThemePixel(pixels, 46, 16, paint, tolerance: 2, stride: 96);
        ThemePixel(pixels, 70, 14, Vector4.Zero, stride: 96);
        ThemePixel(pixels, 20, 50, Vector4.Zero, stride: 96);
        ThemePixel(pixels, 20, 13, Vector4.Zero, stride: 96);
        ThemePixel(pixels, 20, 14, paint * 0.52f, tolerance: 3, stride: 96);
        ThemePixel(pixels, 14, 20, Vector4.Zero, stride: 96);
        ThemePixel(pixels, 15, 20, paint * 0.86f, tolerance: 3, stride: 96);

        rows.Clear();
        rows.Box(new Vector4(1, 1, 4, 4), Vector4.One);
        icons.Icon(theme, box, theme.Styles.Icon("square"), new(40, 30), 0.001f);
        rows.BeginTransform(Matrix3x2.CreateScale(0.001f) * Matrix3x2.CreateTranslation(20, 25));
        new ThemeTextDrawing(rows).Label(theme, box, "Tiny", new(0, 0, 80, 40), new ThemeTextLayout());
        rows.EndTransform();
        byte[] reduced = ReadThemeRows(device, rows, 96, 64);
        ThemePixel(reduced, 2, 2, new Vector4(255), stride: 96);
        ThemePixel(reduced, 40, 30, Vector4.Zero, stride: 96);
        ThemePixel(reduced, 20, 25, Vector4.Zero, stride: 96);

        folder.Write("""
            "styles":{"box":{}},
            "icons":{"font":"icons","names":{"missing":"e006"}}
            """, fonts);
        var refused = Assert.Throws<ThemeRefusedException>(() => folder.Prepare());
        Assert.Equal((ThemeRefusal.IconGlyphMissing, "icons.ttf", "icons", "names", "missing"),
            (refused.Reason, refused.File, refused.Part, refused.Name, refused.Field));
    }
}
