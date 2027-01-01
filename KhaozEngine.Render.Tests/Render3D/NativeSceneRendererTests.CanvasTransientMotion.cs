using System;
using System.IO;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [MetalCandidateFact]
    public void MetalCanvasPreservesKeyedNoticeEntrance() =>
        CanvasPreservesKeyedNoticeEntrance(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasPreservesKeyedNoticeEntrance() =>
        CanvasPreservesKeyedNoticeEntrance(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasRibbonsUseOnlyUpdateTime() =>
        CanvasRibbonsUseOnlyUpdateTime(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasRibbonsUseOnlyUpdateTime() =>
        CanvasRibbonsUseOnlyUpdateTime(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasTooltipRepeatsEntranceAfterMissingAFrame() =>
        CanvasTooltipRepeatsEntranceAfterMissingAFrame(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasTooltipRepeatsEntranceAfterMissingAFrame() =>
        CanvasTooltipRepeatsEntranceAfterMissingAFrame(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasMotionSettingsKeepControlTransitions() =>
        CanvasMotionSettingsKeepControlTransitions(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasMotionSettingsKeepControlTransitions() =>
        CanvasMotionSettingsKeepControlTransitions(new CppVulkanProvider().CreateHeadless().Device);

    private static void CanvasPreservesKeyedNoticeEntrance(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device, 96, 72);
        using var folder = new ThemeCanvasFolder();
        folder.Write("""
            "styles":{
                "box":{"rest":{"fill":"#ff0000","border":"none"}},
                "toast":{"steps":{"come":100,"go":100}},
                "toast.warning":{"rest":{"fill":"#0000ff","border":"none"}}
            }
            """);
        using var theme = WindowTheme.Attach(surface.Batch, folder.Library, "neutral");
        var font = theme.Font("text");
        var stack = new ToastStack();
        var view = new ToastView(stack, font, new ToastTheme { Width = 28, MinHeight = 18 })
            { Bounds = new(0, 0, 96, 72) };
        void Draw() => view.Draw(surface.Batch, surface.White, font);
        stack.ShowSticky(default, ToastKind.Warning);
        stack.ShowSticky(default, key: "notice");
        RenderMotionFrame(surface, theme, 0, Draw);
        byte[] halfway = RenderMotionFrame(surface, theme, 50, Draw);
        AssertCanvasRgb(surface, halfway, 70, 10, 128, 0, 0);
        var notice = stack.ShowSticky(default, key: "notice");
        Assert.Equal(halfway, RenderMotionFrame(surface, theme, 50, Draw));
        Assert.Same(notice, stack.Active[0]);
        AssertCanvasRgb(surface, RenderMotionFrame(surface, theme, 100, Draw), 70, 10, 255, 0, 0);
        stack.Dismiss(notice);
        AssertCanvasRgb(surface, RenderMotionFrame(surface, theme, 100, Draw), 70, 10, 0, 0, 255);
    }

    private static void CanvasRibbonsUseOnlyUpdateTime(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device);
        using var folder = new ThemeCanvasFolder();
        folder.Write("""
            "styles":{
                "box":{"rest":{"fill":"#ff0000","border":"none"}},
                "notice.first":{"steps":{"stay":100}},
                "notice.next":{"steps":{"stay":100},"rest":{"fill":"#0000ff"}},
                "notice.throw":{"steps":{"come":100}}
            }
            """);
        using var theme = WindowTheme.Attach(surface.Batch, folder.Library, "neutral");
        var font = theme.Font("text");
        var ribbon = new Ribbon { Bounds = new(4, 4, 28, 20) };
        void Draw() => ribbon.Draw(surface.Batch, surface.White, font);
        RenderMotionFrame(surface, theme, 0, Draw);
        ribbon.Show(default, default, styleName: "notice.first");
        ribbon.Update(.11f);
        Assert.Equal(0, ribbon.Count);
        ribbon.Show(default, default, styleName: "notice.first");
        ribbon.Show(default, default, styleName: "notice.next");
        byte[] first = RenderMotionFrame(surface, theme, 0, Draw);
        AssertCanvasRgb(surface, first, 8, 8, 255, 0, 0);
        Assert.Equal(first, RenderMotionFrame(surface, theme, 1000, Draw));
        ribbon.Update(.15f);
        AssertCanvasRgb(surface, RenderMotionFrame(surface, theme, 1000, Draw), 8, 8, 0, 0, 255);
        ribbon.Update(.06f);
        Assert.Equal(0, ribbon.Count);

        ribbon.Show(new StringId("unavailable"), default, styleName: "notice.throw");
        RenderMotionFrame(surface, theme, 1100, () =>
        {
            using var catalog = LocalizationContext.Use(new ThrowingMotionCatalog());
            Assert.Throws<IOException>(Draw);
            Assert.True(surface.Batch.BeginMotion(ribbon.Bounds, default, .5f));
            Assert.Throws<IOException>(Draw);
            Assert.True(surface.Batch.EndMotion());
        });
        ribbon.Update(5);
        ribbon.Show(default, default, styleName: "notice.first");
        theme.Dispose();
        ribbon.Update(4.3f);
        Assert.Equal(1, ribbon.Count);
        ribbon.Update(.11f);
        Assert.Equal(0, ribbon.Count);
    }

    private sealed class ThrowingMotionCatalog : IStringCatalog
    {
        public string Get(string key) => throw new IOException();
        public string Format(string key, params object?[] args) => Get(key);
        public bool TryGet(string key, out string value) { value = Get(key); return true; }
    }

    private static void CanvasTooltipRepeatsEntranceAfterMissingAFrame(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device, 96, 72);
        using var folder = new ThemeCanvasFolder();
        folder.Write(""" "styles":{"box":{"rest":{"fill":"#c04322"}},"tooltip":{"steps":{"come":100}}} """);
        using var theme = WindowTheme.Attach(surface.Batch, folder.Library, "neutral");
        var font = theme.Font("text");
        var tooltip = new Tooltip(font, font) { Viewport = new(96, 72) };
        tooltip.Show(LocalizedText.Raw("Tip"), [], new(48, 64));
        void Draw() => tooltip.Draw(surface.Batch, surface.White);
        byte[] blank = RenderMotionFrame(surface, theme, 0, Draw);
        byte[] visible = RenderMotionFrame(surface, theme, 100, Draw);
        Assert.NotEqual(blank, visible);
        RenderMotionFrame(surface, theme, 110, static () => { });
        Assert.Equal(blank, RenderMotionFrame(surface, theme, 120, Draw));
        Assert.Equal(visible, RenderMotionFrame(surface, theme, 220, Draw));
    }

    private static void CanvasMotionSettingsKeepControlTransitions(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device);
        using var folder = new ThemeCanvasFolder();
        folder.Write("""
            "styles":{
                "box":{"change":100,"rest":{"fill":"#ff0000","border":"none"},"hover":{"fill":"#0000ff"}},
                "window":{"steps":{"come":200,"from":[0,16],"go":200,"flare":40}}
            }
            """);
        using (var theme = WindowTheme.Attach(surface.Batch, folder.Library, "neutral"))
        {
            var pulse = new ThemePulse(.25f, .75f, 1000);
            theme.SteadyGlow = true;
            theme.BeginFrame(surface.Width, surface.Height, 0);
            var steps = theme.Steps("window");
            Assert.Equal(.75f, pulse.Strength(500, theme.Steady));
            Assert.Equal((200f, new Vector2(0, 16), 40f), (steps.Come, steps.From, steps.Flare));
            theme.SteadyGlow = false;
            theme.ReduceMotion = true;
            theme.BeginFrame(surface.Width, surface.Height, 1);
            steps = theme.Steps("window");
            ThemeMotion motion = default;
            motion.Advance(true, 1, steps);
            motion.Advance(true, 51, steps);
            Assert.Equal((.5f, Vector2.Zero), (motion.Share, theme.MotionOffset(motion)));
            Assert.Equal(0, steps.Flare);
            Assert.Equal(.75f, pulse.Strength(500, theme.Steady));
        }

        folder.Write(""" "styles":{"box":{"change":100,"rest":{"fill":"#ff0000","border":"none"},"hover":{"fill":"#0000ff"}}} """);
        using var staticTheme = WindowTheme.Attach(surface.Batch, folder.Library, "neutral");
        staticTheme.ReduceMotion = true;
        WidgetPart part = default;
        StyleState state = StyleState.Rest;
        void DrawControl()
        {
            Assert.True(WidgetPaint.TryOpen(surface.Batch, out var paint));
            var box = paint.Begin(new Rect(4, 4, 24, 16), "box", state, ref part);
            paint.End(box);
        }
        RenderMotionFrame(surface, staticTheme, 0, DrawControl);
        state = StyleState.Hover;
        RenderMotionFrame(surface, staticTheme, 1, DrawControl);
        AssertCanvasRgb(surface, RenderMotionFrame(surface, staticTheme, 51, DrawControl), 8, 8, 128, 0, 128);
        AssertCanvasRgb(surface, RenderMotionFrame(surface, staticTheme, 101, DrawControl), 8, 8, 0, 0, 255);
    }

    private static byte[] RenderMotionFrame(CanvasBatchSurface surface, WindowTheme theme, double clock, Action paint)
    {
        theme.BeginFrame(surface.Width, surface.Height, clock);
        surface.Record(() =>
        {
            surface.Batch.Begin();
            paint();
            surface.Batch.End();
        });
        return surface.Read();
    }
}
