using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [NativeFact]
    public void VulkanCanvasOrdersThemedWidgetsWithSpriteRuns() =>
        CanvasOrdersThemedWidgetsWithSpriteRuns(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasOrdersThemedWidgetsWithSpriteRuns() =>
        CanvasOrdersThemedWidgetsWithSpriteRuns(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanThemedButtonUsesThePointerAndFrameClock() =>
        ThemedButtonUsesThePointerAndFrameClock(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalThemedButtonUsesThePointerAndFrameClock() =>
        ThemedButtonUsesThePointerAndFrameClock(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasClipsScrollLightAndLayersWindows() =>
        CanvasClipsScrollLightAndLayersWindows(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasClipsScrollLightAndLayersWindows() =>
        CanvasClipsScrollLightAndLayersWindows(new CppMetalProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasOverlayWidgetsUseThemeGeometryAndState() =>
        OverlayWidgetsUseThemeGeometryAndState(new CppVulkanProvider().CreateHeadless().Device);

    [NativeFact]
    public void VulkanCanvasOverlayWidgetsRefreshOnReload() =>
        OverlayWidgetsRefreshOnReload(new CppVulkanProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasOverlayWidgetsUseThemeGeometryAndState() =>
        OverlayWidgetsUseThemeGeometryAndState(new CppMetalProvider().CreateHeadless().Device);

    [MetalCandidateFact]
    public void MetalCanvasOverlayWidgetsRefreshOnReload() =>
        OverlayWidgetsRefreshOnReload(new CppMetalProvider().CreateHeadless().Device);

    private static void CanvasClipsScrollLightAndLayersWindows(IGpuDevice device)
    {
        using var owned = device;
        using var folder = new ThemeCanvasFolder();
        folder.Picture("light", [64, 0, 0, 255]);
        folder.Write("""
            "extends":"plain",
            "pictures":{"light":{"file":"light.png","density":1}},
            "styles":{
              "window":{"radius":0,"rest":{"fill":"#002000","border":"none"},
                "selected":{"fill":"#000020","border":"none","light":{"name":"light","over":[4,4,4,4]}}},
              "probe":{"radius":0,"rest":{"fill":"none","border":"none","light":"light"}}
            }
            """);
        using var surface = new CanvasBatchSurface(device, 64, 48);
        using var theme = WindowTheme.Attach(surface.Batch, folder.Library, "neutral");
        theme.BeginFrame(surface.Width, surface.Height, milliseconds: 0);
        var region = new ScrollablePanel(new(31, 12, 14, 13));
        Rect behind = new(4, 5, 42, 36), front = new(26, 8, 26, 25);
        var stack = new WindowStack();
        stack.Add(new TestCanvasWindow(behind, batch => PanelFrame.DrawFrame(batch, surface.White, behind)));
        stack.Add(new TestCanvasWindow(front, batch =>
        {
            PanelFrame.DrawFrame(batch, surface.White, front);
            region.BeginClip(batch);
            Assert.True(ThemeDraw.Box(batch, new(28, 10, 20, 17), "probe"));
            batch.Draw(surface.White, new Rect(29, 16, 5, 4), new Color(0, 0.25f, 0));
            region.EndClip(batch);
        }));

        surface.Record(() =>
        {
            surface.Batch.Begin();
            stack.Draw(surface.Batch, new Pointer());
            surface.Batch.End();
        });
        byte[] pixels = surface.Read();
        AssertCanvasRgb(surface, pixels, 20, 17, 0, 32, 0);
        AssertCanvasRgb(surface, pixels, 24, 17, 64, 32, 0);
        AssertCanvasRgb(surface, pixels, 29, 17, 64, 0, 32);
        AssertCanvasRgb(surface, pixels, 33, 17, 128, 64, 0);
        AssertCanvasRgb(surface, pixels, 38, 17, 128, 0, 32);
        CanvasRestoresForgottenClips(surface, theme, region);
    }

    private sealed class TestCanvasWindow(Rect bounds, Action<SpriteBatch> draw) : IStackWindow
    {
        public bool IsOpen => true;
        public Rect Bounds => bounds;
        public void Close() { }
        public void Update(in WindowUpdate update) { }
        public void Draw(SpriteBatch batch, Pointer pointer) => draw(batch);
    }

    private static void CanvasOrdersThemedWidgetsWithSpriteRuns(IGpuDevice device)
    {
        using var owned = device;
        using var folder = new ThemeCanvasFolder();
        folder.Picture("light", [64, 32, 0, 255]);
        folder.Write("""
            "extends":"plain",
            "pictures":{"light":{"file":"light.png","density":1}},
            "styles":{
                "window":{"radius":0,"rest":{"fill":"#006000","border":"none"}},
                "button.test":{"radius":0,"rest":{"fill":"#000040","border":"none","light":"light"}},
                "text.check":{"parent":"text","text":"text","ink":"#a0ffc0"}
            }
            """);
        using var surface = new CanvasBatchSurface(device, 56, 54);
        using var font = surface.Core.LoadDefaultFont(12);
        using var theme = new WindowTheme(surface.Batch, folder.Library, "neutral");
        var panel = new Panel(new Rect(3, 3, 24, 26)) { StyleName = "window" };
        var button = new Button(new Rect(12, 11, 24, 15), default, font) { StyleName = "button.test" };
        var label = new Label(new Rect(3, 32, 34, 20), new StringId("Hi"), font) { StyleName = "text.check" };
        SpriteBatch batch = surface.Batch;
        theme.BeginFrame(surface.Width, surface.Height, 1, 0, steady: true);

        surface.Record(() =>
        {
            batch.Begin(SamplerMode.Point);
            batch.Draw(surface.White, new Rect(0, 0, 32, 31), new Color(1, 0, 0));
            panel.Draw(batch, surface.White);
            batch.Draw(surface.White, new Rect(7, 7, 14, 15), new Color(0, 0, 1));
            button.Draw(batch, surface.White);
            batch.SetScissor(new Rect(18, 17, 10, 10));
            batch.Draw(surface.White, new Rect(16, 15, 18, 14), new Color(1, 1, 0));
            batch.ClearScissor();
            label.Draw(batch);
            batch.End();
        });
        byte[] pixels = surface.Read();
        AssertCanvasRgb(surface, pixels, 1, 1, 255, 0, 0);
        AssertCanvasRgb(surface, pixels, 4, 4, 0, 96, 0);
        AssertCanvasRgb(surface, pixels, 8, 8, 0, 0, 255);
        AssertCanvasRgb(surface, pixels, 14, 14, 64, 32, 64);
        AssertCanvasRgb(surface, pixels, 17, 20, 64, 32, 64);
        AssertCanvasRgb(surface, pixels, 20, 20, 255, 255, 0);
        AssertCanvasRgb(surface, pixels, 29, 20, 64, 32, 64);

        bool labelInk = false;
        for (int y = 32; y < 52; y++)
        for (int x = 3; x < 36; x++)
        {
            int at = (y * surface.Width + x) * 4;
            labelInk |= pixels[at + 1] > 200 && pixels[at] < 190;
        }
        Assert.True(labelInk);

        var viewport = new DesignViewport(surface.Width, surface.Height - 20);
        viewport.Update(surface.Width, surface.Height);
        surface.Record(() =>
        {
            batch.Begin(viewport, SamplerMode.Point);
            panel.Draw(batch, surface.White);
            batch.End();
        });
        byte[] offset = surface.Read();
        AssertCanvasRgb(surface, offset, 5, 5, 0, 0, 0);
        AssertCanvasRgb(surface, offset, 5, 15, 0, 96, 0);
    }

    private static void ThemedButtonUsesThePointerAndFrameClock(IGpuDevice device)
    {
        using var owned = device;
        using var folder = new ThemeCanvasFolder();
        folder.Write("""
            "styles":{
              "box":{},
              "button":{"change":100,
                "rest":{"fill":"#400000"},
                "hover":{"fill":"#800000"},
                "pressed":{"fill":"#000040"},
                "selected":{"fill":"#600000"},
                "selected.hover":{"fill":"#004000"},
                "disabled":{"fill":"#303030"}
              }
            }
            """);
        using var surface = new CanvasBatchSurface(device);
        using var font = surface.Core.LoadDefaultFont(12);
        using var theme = new WindowTheme(surface.Batch, folder.Library, "neutral");
        var target = new Button(new Rect(4, 4, 25, 18), default, font);
        var pointer = new Pointer();

        Probe(0, inside: false, down: false, 64, 0, 0);
        Probe(10, inside: true, down: false, 64, 0, 0);
        Probe(60, inside: true, down: false, 96, 0, 0);
        Probe(110, inside: true, down: false, 128, 0, 0);
        target.Selected = true;
        Probe(120, inside: false, down: false, 128, 0, 0);
        Probe(220, inside: false, down: false, 96, 0, 0);
        Probe(230, inside: true, down: false, 96, 0, 0);
        Probe(330, inside: true, down: false, 0, 64, 0);
        Probe(340, inside: true, down: true, 0, 64, 0);
        Probe(440, inside: true, down: true, 0, 0, 64);
        target.Enabled = false;
        Probe(450, inside: true, down: true, 0, 0, 64);
        Probe(550, inside: true, down: true, 48, 48, 48);
        target.Opacity = 0.5f;
        Probe(560, inside: true, down: false, 24, 24, 24);

        void Probe(int milliseconds, bool inside, bool down, int red, int green, int blue)
        {
            Vector2 point = inside ? new(12, 12) : new(2, 2);
            var held = new HashSet<MouseButton>();
            if (down) held.Add(MouseButton.Left);
            pointer.Update(new InputState(new HashSet<Key>(), new HashSet<Key>(), new HashSet<Key>(),
                held, new HashSet<MouseButton>(), point, Vector2.Zero, 0, surface.Width, surface.Height));
            theme.BeginFrame(surface.Width, surface.Height, 1, milliseconds, steady: false);
            target.Update(pointer);
            surface.Record(() =>
            {
                surface.Batch.Begin();
                target.Draw(surface.Batch, surface.White);
                surface.Batch.End();
            });
            AssertCanvasRgb(surface, surface.Read(), 12, 12, red, green, blue);
        }
    }
}
