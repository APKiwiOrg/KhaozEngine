using System;
using System.IO;
using KhaozEngine.Gui.Styles;
using Xunit;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeFileTests
{
    [Theory]
    [InlineData("")]
    [InlineData("../plain.ttf")]
    [InlineData("fonts/../plain.ttf")]
    [InlineData("./plain.ttf")]
    [InlineData("fonts//plain.ttf")]
    [InlineData("fonts/")]
    [InlineData("/plain.ttf")]
    [InlineData("//server/share/plain.ttf")]
    [InlineData("C:/plain.ttf")]
    [InlineData("C:plain.ttf")]
    [InlineData("\\\\server\\plain.ttf")]
    [InlineData("fonts\\plain.ttf")]
    [InlineData("plain.ttf:stream")]
    [InlineData("plain.ttf.")]
    [InlineData("plain.ttf ")]
    [InlineData("fonts./plain.ttf")]
    [InlineData(".hidden/plain.ttf")]
    [InlineData("CON")]
    [InlineData("nul.ttf")]
    [InlineData("fonts/Com1.old.ttf")]
    [InlineData("LPT9/plain.ttf")]
    [InlineData("PLAIN~1.TTF")]
    [InlineData("%2e%2e/plain.ttf")]
    [InlineData("pl\u0430in.ttf")]
    [InlineData("plain.ttf\0.png")]
    public void A_path_that_is_not_plain_is_refused_without_repeating_it(string path)
    {
        using var themes = new ThemeFixture();
        themes.WriteSmall(Main, json => json["fonts"]!["plain"]!["file"] = path);

        var refused = Assert.Throws<ThemeRefusedException>(() => themes.Read());
        Assert.Equal((ThemeRefusal.PathForm, "fonts", "plain", "file"), (refused.Reason, refused.Part, refused.Name, refused.Field));
        if (path.Length > 0) Assert.DoesNotContain(path, refused.ToString());
    }

    [Theory]
    [InlineData("plain.ttf", null)]
    [InlineData("fonts/Name-700_a.b.ttf", null)]
    [InlineData("console/com10.ttf", null)]
    [InlineData("nobody.ttf", nameof(ThemeRefusal.FileMissing))]
    [InlineData("nobody/plain.ttf", nameof(ThemeRefusal.FileMissing))]
    [InlineData("plain.ttf/plain.ttf", nameof(ThemeRefusal.FileMissing))]
    [InlineData("Plain.ttf", nameof(ThemeRefusal.FileLetterCase))]
    [InlineData("Fonts/Name-700_a.b.ttf", nameof(ThemeRefusal.FileLetterCase))]
    [InlineData("fonts", nameof(ThemeRefusal.FileNotPlain))]
    [InlineData("empty.ttf", nameof(ThemeRefusal.FileEmpty))]
    public void A_file_is_found_by_its_exact_name(string path, string? reason)
    {
        using var themes = new ThemeFixture();
        themes.WriteSmall(Main, json => json["fonts"]!["plain"]!["file"] = path);
        themes.WriteFile("fonts/Name-700_a.b.ttf", "font"u8);
        themes.WriteFile("console/com10.ttf", "font"u8);
        themes.WriteFile("empty.ttf", []);

        if (reason is null)
        {
            using FileStream stream = Assert.Single(themes.Read().Fonts).File.Open();
            Assert.Equal(4, stream.Length);
        }
        else AssertRefused(themes, reason, path);
    }

    [LinkTheory]
    [InlineData("file.link")]
    [InlineData("inside.link")]
    [InlineData("broken.link")]
    [InlineData("folder.link/outside.ttf")]
    [InlineData("folder.inside/plain.ttf")]
    public void A_link_on_the_way_is_refused_wherever_it_leads(string path)
    {
        using var themes = new ThemeFixture();
        themes.WriteSmall(Main, json => json["fonts"]!["plain"]!["file"] = path);
        themes.WriteFile("fonts/plain.ttf", "font"u8);
        string outside = Path.Combine(themes.Root, "elsewhere");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "outside.ttf"), "font");
        File.CreateSymbolicLink(Path.Combine(themes.Folder(), "file.link"), Path.Combine(outside, "outside.ttf"));
        File.CreateSymbolicLink(Path.Combine(themes.Folder(), "inside.link"), Path.Combine(themes.Folder(), "plain.ttf"));
        File.CreateSymbolicLink(Path.Combine(themes.Folder(), "broken.link"), Path.Combine(outside, "nobody.ttf"));
        Directory.CreateSymbolicLink(Path.Combine(themes.Folder(), "folder.link"), outside);
        Directory.CreateSymbolicLink(Path.Combine(themes.Folder(), "folder.inside"), Path.Combine(themes.Folder(), "fonts"));

        AssertRefused(themes, nameof(ThemeRefusal.FileIsLink), path);
    }

    [LinkFact]
    public void The_theme_file_itself_is_no_link_and_its_folder_may_be_one()
    {
        using var themes = new ThemeFixture();
        themes.WriteSmall(Main, static _ => { });
        string link = Path.Combine(themes.Root, "link");
        Directory.CreateSymbolicLink(link, themes.Folder());
        themes.Library.Register("linked", link);
        Assert.Equal("linked", themes.Read("linked").Name);

        themes.Offer("copy");
        File.CreateSymbolicLink(Path.Combine(themes.Folder("copy"), "theme.json"), Path.Combine(themes.Folder(), "theme.json"));
        Assert.Equal(ThemeRefusal.FileIsLink, Assert.Throws<ThemeRefusedException>(() => themes.Read("copy")).Reason);
    }

    [LinkFact]
    public void A_file_that_became_a_link_after_loading_is_not_opened()
    {
        using var themes = new ThemeFixture();
        themes.WriteSmall(Main, static _ => { });
        ThemeFile font = Assert.Single(themes.Read().Fonts).File;
        string path = Path.Combine(themes.Folder(), "plain.ttf"), outside = Path.Combine(themes.Root, "outside.ttf");
        File.Move(path, outside);
        File.CreateSymbolicLink(path, outside);

        Assert.Equal(ThemeRefusal.FileIsLink, Assert.Throws<ThemeRefusedException>(() => font.Open()).Reason);
    }

    [Theory]
    [InlineData(24, 7)]
    [InlineData(25, 1)]
    [InlineData(16, 0x80)]
    [InlineData(26, 1)]
    [InlineData(28, 2)]
    [InlineData(1, 0)]
    public void A_picture_that_does_not_start_like_a_PNG_is_refused(int position, byte value)
    {
        using var themes = new ThemeFixture();
        themes.WriteSmall(Main, static json => Set(json, "pictures/it", "{ \"file\": \"it.png\" }"));
        byte[] start = PngStart(16, 16);
        themes.WriteFile("it.png", start);
        Assert.Single(themes.Read().Pictures);

        start[position] = value;
        themes.WriteFile("it.png", start);
        var refused = Assert.Throws<ThemeRefusedException>(() => themes.Read());
        Assert.Equal((ThemeRefusal.PictureForm, "it.png"), (refused.Reason, refused.File));
        themes.WriteFile("it.png", PngStart(16, 16).AsSpan(0, 32));
        Assert.Equal(ThemeRefusal.PictureForm, Assert.Throws<ThemeRefusedException>(() => themes.Read()).Reason);
    }

    private static void AssertRefused(ThemeFixture themes, string reason, string path)
    {
        var refused = Assert.Throws<ThemeRefusedException>(() => themes.Read());
        Assert.Equal((reason, path, "fonts", "plain"), (refused.Reason.ToString(), refused.File, refused.Part, refused.Name));
        Assert.DoesNotContain(themes.Root, refused.ToString());
    }
}
