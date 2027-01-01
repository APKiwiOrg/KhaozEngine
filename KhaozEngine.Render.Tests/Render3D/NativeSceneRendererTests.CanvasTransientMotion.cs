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

    [MetalCandidateFact]
    public void MetalCanvasRibbonsUseAuthoredCrestsAndText() =>
        CanvasRibbonsUseAuthoredCrestsAndText(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasRibbonsUseAuthoredCrestsAndText() =>
        CanvasRibbonsUseAuthoredCrestsAndText(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasToastIconsShareTheWrapLayout() =>
        CanvasToastIconsShareTheWrapLayout(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasToastIconsShareTheWrapLayout() =>
        CanvasToastIconsShareTheWrapLayout(new CppVulkanProvider().CreateHeadless().Device);

    private static void CanvasRibbonsUseAuthoredCrestsAndText(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device, 236, 90);
        using var folder = new ThemeCanvasFolder();
        File.WriteAllBytes(folder.File("font.ttf"), KhaozEngine.Render2D.DefaultFont.Bytes);
        File.WriteAllText(folder.File("theme.json"), """
            {"format":1,"fonts":{"plain":{"file":"font.ttf"}},
              "texts":{"text":{"font":"plain","size":16,"line":1,"color":"#ffffff"},
                       "ribbon.title":{"size":24},"ribbon.text":{"size":24},
                       "ribbon.alert.title":{"size":32},"ribbon.alert.text":{"size":32}},
              "styles":{"box":{"rest":{"fill":"#000000"}},
                        "ribbon":{"gap":8,"pad":0},
                        "ribbon.crest":{"pad":8,"rest":{"fill":"#008000"}},
                        "ribbon.alert.crest":{"pad":8,"rest":{"fill":"#400000"}}}}
            """);
        using var theme = WindowTheme.Attach(surface.Batch, folder.Library, "neutral");
        var ribbon = new Ribbon { Bounds = new(8, 10, 220, 68) };
        ribbon.Show(LocalizedText.Raw("Title"), LocalizedText.Raw("Body"), surface.White, "ribbon.alert.extra");
        ribbon.Show(LocalizedText.Raw("Parent"), LocalizedText.Raw("Foot"), surface.White, "ribbon.other");
        ribbon.Update(.3f);
        void Draw()
        {
            ribbon.Draw(surface.Batch, surface.White, theme.Font("text"));
            var rows = surface.Batch.OpenCanvas(out _)!;
            string value = ribbon.Count == 2 ? "Title" : "Parent";
            string detail = ribbon.Count == 2 ? "Body" : "Foot";
            float em = ribbon.Count == 2 ? 32 : 24;
            Assert.Equal(em, RecordedTextSize(rows, value));
            Assert.Equal(em + 2, RecordedText(rows, detail).Top - RecordedText(rows, value).Top);
        }
        AssertCanvasRgb(surface, RenderMotionFrame(surface, theme, 0, Draw), 11, 13, 64, 0, 0);
        ribbon.Update(4.4f);
        byte[] inherited = RenderMotionFrame(surface, theme, 1, Draw);
        AssertCanvasRgb(surface, inherited, 11, 13, 0, 128, 0);
        AssertCanvasRgb(surface, inherited, 25, 25, 255, 255, 255);
    }

    private static void CanvasToastIconsShareTheWrapLayout(IGpuDevice device)
    {
        using var owned = device;
        using var surface = new CanvasBatchSurface(device, 220, 140);
        using var folder = new ThemeCanvasFolder();
        folder.Write("""
            "icons":{"font":"plain","names":{"mark":"0057"}},
            "styles":{"box":{"rest":{"fill":"#000000"}},
                      "toast":{"pad":4,"gap":6,"ink":"#00ff00"}}
            """);
        using var theme = WindowTheme.Attach(surface.Batch, folder.Library, "neutral");
        theme.BeginFrame(surface.Width, surface.Height, 0);
        var font = theme.Font("text");
        var text = LocalizedText.Raw("Wide words");
        float width = MathF.Ceiling(font.Measure(text.Resolve()).X) + 9;
        var stack = new ToastStack();
        var view = new ToastView(stack, font, new ToastTheme { Width = width, MinHeight = 1, Corner = OverlayCorner.TopLeft })
            { Bounds = new(0, 0, 220, 140) };
        void Draw() => view.Draw(surface.Batch, surface.White, font);

        stack.ShowSticky(text, key: "sample");
        byte[] plain = RenderMotionFrame(surface, theme, 0, Draw);
        Rect bounds = view.GetToastBounds(0);
        stack.ShowSticky(text, key: "sample", icon: "missing");
        Assert.Equal(plain, RenderMotionFrame(surface, theme, 0, Draw));
        Assert.Equal(bounds, view.GetToastBounds(0));

        stack.Show(text, key: "sample", icon: "mark");
        byte[] known = RenderMotionFrame(surface, theme, 0, Draw);
        Rect wrapped = view.GetToastBounds(0);
        Assert.True(wrapped.Height > bounds.Height);
        AssertOverlayColor(surface, known, "Icon in the notice ink", new(wrapped.X, wrapped.Y, 21, 21), new Color(0, 1, 0));
    }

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
