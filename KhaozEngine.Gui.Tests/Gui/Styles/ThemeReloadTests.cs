using System;
using System.Threading.Tasks;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Imaging;
using KhaozEngine.Render2D;
using Xunit;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

[Trait("Category", "Native")]
public sealed class ThemeReloadTests
{
    [Fact]
    public void The_last_factor_queued_while_preparing_takes_over_and_releases_the_old_texture()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json => Set(json, "pictures/a", """{"file":"test.png","density":1}"""));
        fixture.WriteFile("test.png", PngWriter.Encode(new byte[32], 4, 2));
        fixture.WriteRenderableFont();
        using var device = new TreeViewDrawRig.Device();
        using var assets = new ThemeAssets(device, PreparedTheme.Read(fixture.Library, Main, 1, notices: false));
        var original = Assert.IsType<TreeViewDrawRig.Texture>(assets.Atlas.Texture(0));

        Task? first = assets.Queue(fixture.Library, Main, 1.25f);
        Task? replaced = assets.Queue(fixture.Library, Main, 1.5f);
        Task? last = assets.Queue(fixture.Library, Main, 2);
        WaitForPreparation(first);
        Assert.False(original.IsDisposed);
        Assert.True(assets.ApplyReady());
        Assert.True(original.IsDisposed);
        WaitForPreparation(replaced);
        Assert.True(replaced!.IsCanceled);
        WaitForPreparation(last);
        Assert.True(assets.ApplyReady());
        Assert.Equal(2, assets.Factor);
        Assert.Equal(8, assets.Atlas.Image(0).Layout.X.Pixels);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Refused_file_checks_wait_until_the_file_changes(bool missing)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json => Set(json, "pictures/a", """{"file":"test.png","density":1}"""));
        byte[] good = PngWriter.Encode(new byte[32], 4, 2);
        fixture.WriteFile("test.png", good);
        fixture.WriteRenderableFont();
        using var device = new TreeViewDrawRig.Device();
        using var assets = new ThemeAssets(device, PreparedTheme.Read(fixture.Library, Main, 1, notices: false));
        if (missing)
            System.IO.File.Delete(System.IO.Path.Combine(fixture.Folder(), "test.png"));
        else
            fixture.WriteFile("test.png", PngStart(4, 2));

        WaitForPreparation(assets.CheckForChanges(fixture.Library));
        Assert.Equal(missing ? ThemeRefusal.FileMissing : ThemeRefusal.PictureDecode,
            Assert.Throws<ThemeRefusedException>(() => assets.ApplyReady()).Reason);
        WaitForPreparation(assets.CheckForChanges(fixture.Library));
        Assert.False(assets.ApplyReady());

        fixture.WriteFile("test.png", good);
        WaitForPreparation(assets.CheckForChanges(fixture.Library));
        Assert.True(assets.ApplyReady());
    }

    [Fact]
    public void An_invalid_font_names_its_file_and_the_live_face_survives_the_refusal()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, _ => { });
        fixture.WriteRenderableFont();
        using var device = new TreeViewDrawRig.Device();
        using var assets = new ThemeAssets(device, PreparedTheme.Read(fixture.Library, Main, 1, notices: false));
        var face = assets.Font(0);

        fixture.WriteFile("plain.ttf", "invalid font bytes"u8);
        WaitForPreparation(assets.CheckForChanges(fixture.Library));
        var refusal = Assert.Throws<ThemeRefusedException>(() => assets.ApplyReady());
        Assert.Equal((ThemeRefusal.FontDecode, "plain.ttf", "fonts", "plain", "file"),
            (refusal.Reason, refusal.File, refusal.Part, refusal.Name, refusal.Field));
        Assert.Same(face, assets.Font(0));
        Assert.True(face.Metrics(16).ascent > 0);

        WaitForPreparation(assets.CheckForChanges(fixture.Library));
        Assert.False(assets.ApplyReady());
        fixture.WriteRenderableFont();
        WaitForPreparation(assets.CheckForChanges(fixture.Library));
        Assert.True(assets.ApplyReady());
    }

    [Fact]
    public void The_same_face_survives_factor_and_theme_changes_until_the_file_changes()
    {
        const string Alternate = "alternate";
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, _ => { });
        fixture.WriteRenderableFont();
        fixture.Offer(Alternate);
        var alternate = new System.Text.Json.Nodes.JsonObject { ["format"] = 1, ["extends"] = Main };
        fixture.WriteTheme(alternate, Alternate);

        using var device = new TreeViewDrawRig.Device();
        using var assets = new ThemeAssets(device, PreparedTheme.Read(fixture.Library, Main, 1, notices: false));
        var face = assets.Font(0);

        WaitForPreparation(assets.Queue(fixture.Library, Main, 2));
        Assert.True(assets.ApplyReady());
        Assert.Same(face, assets.Font(0));
        WaitForPreparation(assets.Queue(fixture.Library, Alternate, 2));
        Assert.True(assets.ApplyReady());
        Assert.Same(face, assets.Font(0));
        Assert.True(face.Metrics(16).ascent > 0);

        fixture.WriteFile("plain.ttf", [.. DefaultFont.Bytes, 0]);
        WaitForPreparation(assets.CheckForChanges(fixture.Library));
        Assert.Same(face, assets.Font(0));
        Assert.True(assets.ApplyReady());
        var replacement = assets.Font(0);
        Assert.NotSame(face, replacement);
        Assert.Throws<ObjectDisposedException>(() => _ = face.Token);
        assets.Dispose();
        Assert.Throws<ObjectDisposedException>(() => _ = replacement.Token);
    }

    [Fact]
    public void Disposing_assets_cancels_the_queued_ticket()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, _ => { });
        fixture.WriteRenderableFont();
        using var device = new TreeViewDrawRig.Device();
        var assets = new ThemeAssets(device, PreparedTheme.Read(fixture.Library, Main, 1, notices: false));
        Task first = assets.Queue(fixture.Library, Main, 2);
        Task waiting = assets.Queue(fixture.Library, Main, 3);
        assets.Dispose();
        WaitForPreparation(waiting);
        Assert.True(waiting.IsCanceled);
        WaitForPreparation(first);
    }

    internal static void WaitForPreparation(Task? task)
    {
        Assert.NotNull(task);
        Task.WaitAny(task);
    }
}
