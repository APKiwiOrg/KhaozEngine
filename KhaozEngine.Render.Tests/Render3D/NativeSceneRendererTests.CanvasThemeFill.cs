using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeFact]
    public void VulkanThemeFillsMixBeforeApplyingCoverage() =>
        ThemeFillsMixBeforeApplyingCoverage(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalThemeFillsMixBeforeApplyingCoverage() =>
        ThemeFillsMixBeforeApplyingCoverage(new CppMetalProvider().CreateHeadless().Device);

    private static void ThemeFillsMixBeforeApplyingCoverage(IGpuDevice device)
    {
        using var owned = device;
        using var folder = new ThemeCanvasFolder();
        folder.Write("""
            "styles":{
              "box":{"change":1000},
              "solid":{"rest":{"fill":"#ff000080"},"hover":{"fill":"#0000ff40"}},
              "fade":{"rest":{"fill":{"from":"left","stops":[[0,"#ffffff00"],[1,"#ffffffff"]]}},"hover":{"fill":"none"}},
              "corner":{"radius":8,
                "rest":{"fill":{"from":"left","stops":[[0,"#ff000080"],[0.125,"#ff000080"],[0.375,"#ff000080"],[0.625,"#ff000080"],[1,"#ff000080"]]}},
                "hover":{"fill":{"from":"left","stops":[[0,"#0000ff40"],[0.25,"#0000ff40"],[0.5,"#0000ff40"],[0.75,"#0000ff40"],[0.875,"#0000ff40"],[1,"#0000ff40"]]}}},
              "directions":{"radius":8,
                "rest":{"fill":{"from":"left","stops":[[0,"#ff000080"],[1,"#00ff0080"]]}},
                "hover":{"fill":{"from":"top","stops":[[0,"#0000ff40"],[1,"#00000040"]]}}}
            }
            """);
        using var theme = new ThemeAssets(device, folder.Prepare());
        using var rows = new CanvasRows();
        var drawing = new ThemeDrawing(rows);
        var size = new Vector4(0, 0, 24, 24);
        var clip = new Vector4(1.5f, 0, 21.5f, 24);
        rows.BeginClip(clip);
        rows.Box(size, Vector4.One, new Vector4(8), flags: CanvasRows.Snap);
        rows.EndClip();
        byte[] coverage = ReadThemeRows(device, rows, 24, 24);

        foreach (double share in new[] { 0, 0.0001, 0.25, 0.5, 0.75, 0.999, 1 })
        {
            double milliseconds = share * 1000;
            float mix = (float)share;
            byte[] fade = Paint("fade", milliseconds, clipped: false);
            float white = 255 * (8.5f / 24) * (1 - mix);
            ThemePixel(fade, 8, 8, new Vector4(white), stride: 24);

            byte[] solid = Paint("solid", milliseconds, clipped: false);
            ThemePixel(solid, 8, 8, Vector4.Lerp(new(128, 0, 0, 128), new(0, 0, 64, 64), mix), 2, 24);

            byte[] corner = Paint("corner", milliseconds, clipped: true);
            byte[] directions = Paint("directions", milliseconds, clipped: true);
            foreach ((int x, int y) in new[] { (5, 0), (1, 12), (8, 8) })
            {
                float mask = coverage[(y * 24 + x) * 4 + 3] / 255f;
                var oldCorner = new Vector4(128, 0, 0, 128);
                var newCorner = new Vector4(0, 0, 64, 64);
                ThemePixel(corner, x, y, Vector4.Lerp(oldCorner, newCorner, mix) * mask, 2, 24);
                float across = (x + 0.5f) / 24, down = (y + 0.5f) / 24;
                var oldDirection = new Vector4(128 * (1 - across), 128 * across, 0, 128);
                var newDirection = new Vector4(0, 0, 64 * (1 - down), 64);
                ThemePixel(directions, x, y, Vector4.Lerp(oldDirection, newDirection, mix) * mask, 2, 24);
            }
        }

        byte[] Paint(string styleName, double time, bool clipped)
        {
            rows.Clear();
            var transition = new ThemeTransition();
            transition.Advance(StyleState.Rest, 1000, 0);
            transition.Advance(StyleState.Hover, 1000, 0);
            drawing.BeginFrame(theme, time, steady: true);
            if (clipped) rows.BeginClip(clip);
            drawing.EndBox(drawing.BeginBox(size, theme.Styles.Style(styleName), StyleState.Hover, ref transition));
            if (clipped) rows.EndClip();
            return ReadThemeRows(device, rows, 24, 24);
        }
    }
}
