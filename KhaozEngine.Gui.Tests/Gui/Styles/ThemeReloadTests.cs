using System.Threading.Tasks;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Imaging;
using Xunit;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeReloadTests
{
    [Fact]
    public void The_last_factor_queued_while_preparing_takes_over_and_releases_the_old_texture()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json => Set(json, "pictures/a", """{"file":"test.png","density":1}"""));
        fixture.WriteFile("test.png", PngWriter.Encode(new byte[32], 4, 2));
        using var device = new TreeViewDrawRig.Device();
        using var assets = new ThemeAssets(device, PreparedTheme.Read(fixture.Library, Main, 1, notices: false));
        var original = Assert.IsType<TreeViewDrawRig.Texture>(assets.Atlas.Texture(0));

        Task? first = assets.Queue(fixture.Library, Main, 1.25f);
        Task? replaced = assets.Queue(fixture.Library, Main, 1.5f);
        Task? last = assets.Queue(fixture.Library, Main, 2);
        Wait(first);
        Assert.False(original.IsDisposed);
        Assert.True(assets.ApplyReady());
        Assert.True(original.IsDisposed);
        Wait(replaced);
        Assert.True(replaced!.IsCanceled);
        Wait(last);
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
        using var device = new TreeViewDrawRig.Device();
        using var assets = new ThemeAssets(device, PreparedTheme.Read(fixture.Library, Main, 1, notices: false));
        if (missing)
            System.IO.File.Delete(System.IO.Path.Combine(fixture.Folder(), "test.png"));
        else
            fixture.WriteFile("test.png", PngStart(4, 2));

        Wait(assets.CheckForChanges(fixture.Library));
        Assert.Equal(missing ? ThemeRefusal.FileMissing : ThemeRefusal.PictureDecode,
            Assert.Throws<ThemeRefusedException>(() => assets.ApplyReady()).Reason);
        Wait(assets.CheckForChanges(fixture.Library));
        Assert.False(assets.ApplyReady());

        fixture.WriteFile("test.png", good);
        Wait(assets.CheckForChanges(fixture.Library));
        Assert.True(assets.ApplyReady());
    }

    private static void Wait(Task? task)
    {
        Assert.NotNull(task);
        Task.WaitAny(task);
    }
}
