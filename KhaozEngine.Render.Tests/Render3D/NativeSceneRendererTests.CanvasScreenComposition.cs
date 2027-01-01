using System;
using System.Numerics;
using System.Collections.Generic;
using KhaozEngine.App;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Chat;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed partial class NativeSceneRendererTests
{
    [MetalCandidateFact]
    public void MetalCanvasScreenCompositionKeepsTitleSpacingAndNamedStyles()
    {
        using var device = new CppMetalProvider().CreateHeadless().Device;
        using var folder = new ThemeCanvasFolder();
        System.IO.File.WriteAllText(folder.File("theme.json"), """
            {"format":1,"extends":"plain","icons":{"font":"plain","names":{"mark":"0057"}},
             "texts":{"text":{"font":"plain","size":18,"line":1.25,"color":"#ffffff"},"text.quiet":{"size":18,"color":"#00ff00"},"chat.time":{"size":18,"color":"#ff00ff"},
                      "text.label":{"size":18,"color":"#00ffff"}},
             "styles":{"window.title":{"gap":24},"window.close":{"min":[28,28]},
                       "test.caption":{"text":"text.label","ink":"#ff0000","selected":{"ink":"#ffff00"}},
                       "test.icon":{"text":"text.label","ink":"#ff0000"},
                       "test.row":{"pressed":{"fill":"#0000ff"}},
                       "test.picture":{"rest":{"content":{"tint":"#ff0000"}}}}}
            """);
        using var surface = new CanvasBatchSurface(device, 390, 300);
        using var theme = WindowTheme.Attach(surface.Batch, folder.Library, "neutral");
        theme.BeginFrame(surface.Width, surface.Height, milliseconds: 0);
        var font = theme.Font("text");
        var panel = new Rect(8, 8, 200, 48);
        const int gap = 24;
        var frame = theme.Frame();
        Rect title = PanelFrame.TitleRect(panel, 0, frame);
        Rect close = PanelFrame.CloseRect(panel, 0, frame);
        var rows = new List<ListRow>
        {
            new() { Bounds = new(8, 62, 200, 35), Theme = theme, StyleName = "test.row", Name = Caption("Label"),
                Value = Caption("Value"), ValueStyleName = "text.quiet" }
        };
        var pointer = new Pointer();
        pointer.Update(OverlayInput(new(40, 75), true));
        rows[0].Update(pointer);
        var picture = new Rect(220, 10, 130, 78);
        var image = new Rect(230, 16, 24, 24);
        var caption = new Rect(220, 102, 130, 40);
        var tabs = new TabBar([new TabBarItem(default) { Icon = "mark" }], font, new(8, 100, 80, 40))
        {
            StyleName = "test.icon", DrawMode = TabBarDrawMode.Flat
        };
        var history = new ChatHistory(8);
        history.Add(new(DateTimeOffset.UnixEpoch, "a", Caption("Author"), Caption("first line first line first line"),
            "a", ChatEntryKind.Ordinary, false));
        history.Add(new(DateTimeOffset.UnixEpoch, "b", null, Caption("Quiet"), "b", ChatEntryKind.System, false));
        var chat = new ChatBox(history, new(8, 145, 230, 145), font);

        surface.Record(() =>
        {
            var batch = surface.Batch;
            batch.Begin();
            PanelFrame.DrawTitle(batch, font, surface.White, panel, 0, Caption("Title"), Caption("MMMM"),
                showClose: true, metrics: frame);
            rows[0].Draw(batch, surface.White, font);
            ThemeDraw.Picture(batch, picture, "test.picture", WidgetState.Rest,
                surface.White, new Vector4(0, 0, 1, 1), Color.White, image);
            ThemeDraw.Label(batch, caption, "test.caption", WidgetState.Selected, Caption("Selected"));
            tabs.Draw(batch, surface.White);
            chat.Draw(batch, surface.White);
            batch.End();
        });

        byte[] pixels = surface.Read();
        AssertOverlayColor(surface, pixels, "Window readout", title, new Color(0, 1, 0));
        Assert.Equal(0, OverlayPixels(surface, pixels, new(close.X - gap + 1, title.Y, gap - 1, title.Height), 0, 255, 0));
        AssertOverlayColor(surface, pixels, "List value", rows[0].Bounds, new Color(0, 1, 0));
        AssertOverlayColor(surface, pixels, "Indexed list row keeps its press state", rows[0].Bounds, new Color(0, 0, 1));
        AssertOverlayColor(surface, pixels, "Positioned picture", image, new Color(1, 0, 0));
        var outsideImage = new Rect(image.Right, picture.Y, picture.Right - image.Right, picture.Height);
        Assert.Equal(0, OverlayPixels(surface, pixels, outsideImage, 255, 0, 0));
        AssertOverlayColor(surface, pixels, "Selected label", caption, new Color(1, 1, 0));
        AssertOverlayColor(surface, pixels, "Tab icon", tabs.TabRect(0), new Color(1, 0, 0));
        AssertOverlayColor(surface, pixels, "Chat time", chat.Bounds, new Color(1, 0, 1));
        AssertOverlayColor(surface, pixels, "Chat author", chat.Bounds, new Color(0, 1, 1));
        AssertOverlayColor(surface, pixels, "Unauthored chat", chat.Bounds, new Color(0, 1, 0));
        Assert.True(chat.CachedLines.Count > 2);
    }

    private static LocalizedText Caption(string text) => LocalizedText.Raw(text);
}
