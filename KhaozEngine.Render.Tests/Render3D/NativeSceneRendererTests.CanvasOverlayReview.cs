using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Threading.Tasks;
using KhaozEngine.App;
using KhaozEngine.Gpu;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Chat;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    private static void CanvasRestoresForgottenClips(CanvasBatchSurface surface, WindowTheme theme, ScrollablePanel region)
    {
        SpriteBatch batch = surface.Batch;
        var gameError = new ArgumentException("game callback");
        var stack = new WindowStack();
        stack.Add(new TestCanvasWindow(new(0, 0, 64, 48), current =>
        {
            current.SetScissor(new(32, 8, 8, 12));
            ThemeDraw.Box(current, new(26, 4, 22, 22), "probe");
            current.ClearScissor();
            region.BeginClip(current);
            throw gameError;
        }));
        theme.BeginFrame(surface.Width, surface.Height, milliseconds: 20);
        surface.Record(() =>
        {
            batch.Begin();
            batch.SetScissor(new(0, 0, 60, 48));
            Assert.Same(gameError, Assert.Throws<ArgumentException>(() => stack.Draw(batch, new Pointer())));
            Assert.Equal(1, batch.ScissorDepth);
            batch.ClearScissor();
            batch.End();
        });
        byte[] pixels = surface.Read();
        AssertCanvasRgb(surface, pixels, 35, 12, 0, 0, 0);
        AssertCanvasRgb(surface, pixels, 30, 12, 0, 0, 0);
        AssertCanvasRgb(surface, pixels, 42, 12, 0, 0, 0);

        theme.BeginFrame(surface.Width, surface.Height, milliseconds: 21);
        CheckRefusal(queuedSprite: true);
        CheckRefusal(queuedSprite: false);

        void CheckRefusal(bool queuedSprite) => surface.Record(() =>
        {
            batch.Begin();
            region.BeginClip(batch);
            batch.OpenCanvas(out _)!.Box(new Vector4(1, 1, -3, 5), Vector4.One);
            if (queuedSprite)
            {
                batch.Draw(surface.White, new Rect(6, 6, 4, 4), Color.White);
                Assert.Throws<CanvasException>(() => region.EndClip(batch));
            }
            else region.EndClip(batch);
            Assert.Equal(0, batch.ScissorDepth);
            if (queuedSprite) batch.End();
            else Assert.Throws<CanvasException>(batch.End);
        });
    }

    private static void OverlayWidgetsUseThemeGeometryAndState(IGpuDevice device)
    {
        using var owned = device;
        using var folder = new ThemeCanvasFolder();
        WriteOverlayTheme(folder, 13);
        using var surface = new CanvasBatchSurface(device, 576, 420);
        using var font = surface.Core.LoadDefaultFont(10);
        using var theme = WindowTheme.Attach(surface.Batch, folder.Library, "neutral");
        theme.BeginFrame(surface.Width, surface.Height, milliseconds: 0);
        var scroll = new ScrollablePanel(new(8, 8, 105, 98)) { Theme = theme, ItemHeight = 28, ItemCount = 12 };
        scroll.ScrollTo(scroll.MaxScroll);
        Assert.True(scroll.ItemBounds(0).Right < scroll.ContentBounds.Right);

        var stack = new ToastStack();
        stack.Show(LocalizedText.Raw("Notice"), ToastKind.Danger, 5);
        var notices = new ToastView(stack, font) { Bounds = new(135, 4, 250, 40) };
        var grid = new SlotGrid(new(306, 44, 130, 100), 2, 2) { Theme = theme, BeginDragPayload = _ => new DragPayload("item") };
        Assert.Equal(new Vector2(61, 32), grid.ContentSize);
        var slots = CarryToOverlayTarget(grid);

        var wheel = new RadialMenu { SafeBounds = new(0, 0, surface.Width, surface.Height) };
        wheel.Metrics = wheel.Metrics with { InnerRadius = 17, OuterRadius = 43 };
        wheel.Open(default, [new(default, 1), new(default, 2, Enabled: false), new(default, 3), new(default, 4)], new Vector2(501, 128));

        var modal = new PopupPanel { Viewport = new(462, 410), TitleFont = font, BodyFont = font, ScrimOpacity = 0 };
        modal.SetFooterButtons([new PopupAction(LocalizedText.Raw("Disabled"), enabled: false)]);
        Assert.True(modal.FooterButtonBounds()[0].Height > 30);
        var menu = new ContextMenu(font, font) { Viewport = new(surface.Width, surface.Height) };
        menu.Open(LocalizedText.Raw("Actions"), [ContextMenuEntry.Of(LocalizedText.Raw("Inspect"))], new Vector2(434, 241));
        var sheet = new DraggableBottomSheet([BottomSheetDetent.Fixed("open", 96)], "open") { Theme = theme };
        var input = new InputManager();
        input.Update(OverlayInput(default, false));
        sheet.Update(input, new(415, 314, 150, 100), default, 180, 0);

        Rect art = new(455, 10, 30, 24);
        var cooldown = new SlotGrid(new(490, 183, 60, 52), 1, 1)
        {
            Theme = theme, SlotSize = 44, CellStyle = _ => "cell.special", CooldownTextStyleName = "text.cooldown",
        };
        cooldown.SetContent(0, new SlotContent(null, Vector4.One, cooldown: .5f) { CooldownSeconds = 8 });
        Rect key = default;
        SpriteBatch batch = surface.Batch;
        surface.Record(() =>
        {
            batch.Begin();
            scroll.DrawBackground(batch, surface.White);
            scroll.BeginClip(batch);
            scroll.EndClip(batch);
            notices.Draw(batch, surface.White, font);
            grid.Draw(batch, surface.White, font);
            slots.Draw(batch, surface.White, font);
            wheel.Draw(batch, surface.White, font);
            modal.Draw(batch, surface.White, new Pointer());
            menu.Draw(batch, surface.White);
            sheet.Draw(batch, static (_, _) => { });
            cooldown.Draw(batch, surface.White);
            key = ThemeDraw.Key(batch, new(487, 8), LocalizedText.Raw("Shift"));
            Assert.True(ThemeDraw.Picture(batch, art, "picture.probe", WidgetState.Rest,
                surface.White, new(0, 0, 1, 1), new Color(.5f, 1, 1)));
            batch.End();
        });
        byte[] first = surface.Read();
        AssertOverlayColor(surface, first, "ScrollablePanel", scroll.Bounds, new Color(0, 1, 0));
        AssertCanvasRgb(surface, first, 108, 92, 0, 255, 0);
        AssertOverlayColor(surface, first, "ToastView", notices.GetToastBounds(0), new Color(1, 0, 0));
        AssertOverlayColor(surface, first, "SlotGrid drop target", grid.ContentBounds, new Color(1, 1, 0));
        AssertOverlayColor(surface, first, "RadialMenu", wheel.Bounds, new Color(1, 0, 1));
        AssertOverlayColor(surface, first, "PopupPanel", modal.FooterButtonBounds()[0], new Color(0, 1, 1));
        AssertOverlayColor(surface, first, "ContextMenu", menu.Bounds, new Color(0, 0, 1));
        AssertOverlayColor(surface, first, "DraggableBottomSheet", sheet.Bounds, Color.White);
        Assert.True(key.Width > theme.Font("text").Measure("Shift").X, "Key cap reserves padding around its caption.");
        AssertCanvasRgb(surface, first, 465, 20, 128, 0, 0);
        AssertOverlayColor(surface, first, "SlotGrid cell style", cooldown.ContentBounds, new Color(1, 0, 0));
        AssertOverlayColor(surface, first, "SlotGrid cooldown seconds", cooldown.ContentBounds, new Color(0, 1, 1));
    }

    private static void OverlayWidgetsRefreshOnReload(IGpuDevice device)
    {
        using var owned = device;
        using var folder = new ThemeCanvasFolder();
        WriteOverlayTheme(folder, 13);
        using var surface = new CanvasBatchSurface(device, 576, 420);
        using var font = surface.Core.LoadDefaultFont(10);
        using var theme = WindowTheme.Attach(surface.Batch, folder.Library, "neutral");
        theme.BeginFrame(surface.Width, surface.Height, milliseconds: 0);
        var tip = new Tooltip(font, font) { Viewport = new(surface.Width, surface.Height), AnchorMode = TooltipAnchorMode.Offset };
        tip.Show(LocalizedText.Raw("Hint"), [TooltipLine.Of(LocalizedText.Raw("A readable label"), Vector4.One)], new(14, 215));
        var history = new ChatHistory(8);
        history.Add(new ChatEntry(DateTimeOffset.UnixEpoch, "sample", null,
            LocalizedText.Raw("WWWWWWWWWWWW"), "sample", ChatEntryKind.Ordinary, false));
        var chat = new ChatBox(history, new(6, 272, 193, 138), font) { ShowTimestamps = false };
        void Record()
        {
            surface.Record(() =>
            {
                surface.Batch.Begin();
                tip.Draw(surface.Batch, surface.White);
                chat.Draw(surface.Batch, surface.White);
                surface.Batch.End();
            });
        }
        Record();
        int oldTip = OverlayPixels(surface, surface.Read(), new(8, 110, 205, 115), 200, 30, 190);
        Assert.True(oldTip > 0, "Tooltip initially draws.");
        int oldLineCount = chat.CachedLines.Count;
        Assert.True(oldLineCount > 0);

        WriteOverlayTheme(folder, 24);
        AwaitOverlayTheme(theme.Assets.CheckForChanges(folder.Library));
        theme.BeginFrame(surface.Width, surface.Height, milliseconds: 16);
        Record();
        Assert.True(OverlayPixels(surface, surface.Read(), new(8, 110, 205, 115), 200, 30, 190) > oldTip, "Tooltip grows after reload.");
        Assert.True(chat.CachedLines.Count > oldLineCount, $"Chat line count after reload was {chat.CachedLines.Count}, before was {oldLineCount}.");
    }

    private static GuiDragContext CarryToOverlayTarget(SlotGrid grid)
    {
        var drag = new GuiDragContext();
        var pointer = new Pointer();
        var start = new Vector2(grid.Bounds.X + 4, grid.Bounds.Y + 4);
        var end = start + new Vector2(34, 0);
        pointer.Update(OverlayInput(start, false));
        pointer.Update(OverlayInput(start, true));
        pointer.Update(OverlayInput(end, true));
        grid.CanAcceptDrop = static (_, _) => false;
        drag.BeginFrame(pointer, 0);
        grid.Update(pointer, drag);
        drag.EndFrame();
        Assert.True(drag.IsDragging);
        return drag;
    }

    private static InputState OverlayInput(Vector2 position, bool down) =>
        new(new HashSet<Key>(), new HashSet<Key>(), new HashSet<Key>(), down ? new HashSet<MouseButton> { MouseButton.Left } :
            new HashSet<MouseButton>(), new HashSet<MouseButton>(), position, Vector2.Zero, 0, 576, 420);

    private static void AwaitOverlayTheme(Task? task)
    {
        Assert.NotNull(task);
        task.GetAwaiter().GetResult();
    }

    private static void WriteOverlayTheme(ThemeCanvasFolder folder, int size) =>
        File.WriteAllText(folder.File("theme.json"), $$$$"""
            {"format":1,"extends":"plain","texts":{"text":{"font":"plain","size":{{{{size}}}},"line":1.25,"color":"#ffffff"},
                "text.title":{"size":{{{{size}}}}},"text.quiet":{"size":{{{{size}}}}},"text.cooldown":{"size":21,"color":"#00ffff"}},"styles":{
              "box":{"radius":0,"rest":{"fill":"none","border":"none"}},
              "slot":{"min":[28,32]},
              "slots":{"gap":5},
              "cell.special":{"radius":0,"rest":{"fill":"#ff0000","border":"none"}},
              "picture.probe":{"radius":0,"rest":{"content":{"tint":"#ff0000"}}},
              "keycap":{"text":"text","pad":[5,2,5,2]},
              "slot.drop":{"rest":{"fill":"#008050"},"disabled":{"fill":"#ffff00"}},
              "drag":{"rest":{"fill":"#804080"},"disabled":{"fill":"#804080"}},
              "list":{"gap":0},
              "scrollbar":{"rest":{"fill":"#202020"}},
              "scrollbar.knob":{"rest":{"fill":"#00ff00"}},
              "toast.danger":{"rest":{"fill":"#ff0000"}},
              "menu":{"rest":{"fill":"#0000ff"}},
              "button.quiet":{"min":[0,36],"rest":{"fill":"#ffffff"},"hover":{"fill":"#ffffff"},"pressed":{"fill":"#ffffff"},
                "selected":{"fill":"#ffffff"},"disabled":{"fill":"#00ffff"}},
              "button.primary":{"parent":"button.quiet"},
              "radial.segment":{"rest":{"fill":"#403020"},"hover":{"fill":"#403020"},"pressed":{"fill":"#403020"},
                "selected":{"fill":"#403020"},"disabled":{"fill":"#ff00ff"}},
              "chat":{"text":"text"},
              "sheet":{"pad":[3,6,9,10],"rest":{"fill":"#ffffff"}},
              "tooltip":{"rest":{"fill":"#c81ebe"}}
            }}
            """);

    private static void AssertOverlayColor(CanvasBatchSurface surface, byte[] pixels, string widget, Rect bounds, Color color) =>
        Assert.True(OverlayPixels(surface, pixels, bounds, (byte)(color.R * 255), (byte)(color.G * 255),
            (byte)(color.B * 255)) > 0, $"{widget} should draw {color} in {bounds}.");

    private static int OverlayPixels(CanvasBatchSurface surface, byte[] pixels, Rect bounds, byte red, byte green, byte blue)
    {
        int count = 0;
        for (int y = Math.Max(0, (int)bounds.Y); y < Math.Min(surface.Height, bounds.Bottom); y++)
        for (int x = Math.Max(0, (int)bounds.X); x < Math.Min(surface.Width, bounds.Right); x++)
        {
            int at = (y * surface.Width + x) * 4;
            if (pixels[at] == red && pixels[at + 1] == green && pixels[at + 2] == blue) count++;
        }
        return count;
    }
}
