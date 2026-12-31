using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using KhaozEngine.Gui.Styles;
using Xunit;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

/// <summary>The pictures here are 100 x 60 units with density 1, unless a row says otherwise.</summary>
public sealed class ThemePictureTests
{
    private const string Across = "\"parts\": 3, \"cut\": [10, 0, 10, 0]", Down = "\"parts\": 3, \"cut\": [0, 10, 0, 10]";

    [Theory]
    [InlineData("\"parts\": 1", "\"name\": \"it\", \"over\": [1, 2, 3, 4]", nameof(PictureStand.FillsBox), 1, 2, 3, 4)]
    [InlineData(Across, "\"name\": \"it\", \"over\": [1, 2, 3, 4]", nameof(PictureStand.FillsBox), 1, 2, 3, 4)]
    [InlineData("\"parts\": 1", "\"name\": \"it\", \"at\": \"left\", \"over\": [0, 0, 0, 0]", nameof(PictureStand.OwnSize), 0, 0, 0, 0)]
    [InlineData("\"parts\": 9, \"cut\": [10, 10, 10, 10]", "\"name\": \"it\", \"at\": \"top\"", nameof(PictureStand.OwnSize), 0, 0, 0, 0)]
    [InlineData(Across, "\"name\": \"it\", \"at\": \"centre\"", nameof(PictureStand.OwnSize), 0, 0, 0, 0)]
    [InlineData(Across, "\"name\": \"it\", \"at\": \"top\", \"over\": [5, 0, 6, 0]", nameof(PictureStand.AlongEdge), 5, 0, 6, 0)]
    [InlineData(Down, "\"name\": \"it\", \"at\": \"right\", \"over\": [0, 5, 0, 6]", nameof(PictureStand.AlongEdge), 0, 5, 0, 6)]
    [InlineData(Across + ", \"over\": [1, 2, 3, 4]", "\"name\": \"it\", \"at\": \"bottom\", \"over\": [5, 0, 6, 0]", nameof(PictureStand.AlongEdge), 6, 2, 9, 4)]
    [InlineData("\"over\": [1, 2, 3, 4]", "\"name\": \"it\", \"at\": \"top.left\"", nameof(PictureStand.OwnSize), 1, 2, 3, 4)]
    public void A_placed_picture_has_one_kind_and_one_reach(string picture, string placed, string stand, float left, float top, float right, float bottom)
    {
        using var themes = new ThemeFixture();
        Write(themes, picture, $"{{ {placed} }}");

        Theme theme = themes.Read();
        PlacedPicture one = Assert.Single(theme.Ordinary.Pictures(theme.Ordinary.Look(0, StyleState.Rest).Cover).ToArray());
        Assert.Equal((stand, new ThemeEdges(left, top, right, bottom)), (one.Stand.ToString(), one.Over));
    }

    [Theory]
    [InlineData(Down, "\"at\": \"top\"", nameof(ThemeRefusal.EdgeDirection), "at")]
    [InlineData(Across, "\"at\": \"left\"", nameof(ThemeRefusal.EdgeDirection), "at")]
    [InlineData(Across, "\"at\": \"top\", \"over\": [0, 1, 0, 0]", nameof(ThemeRefusal.OverNotPossible), "over")]
    [InlineData(Down, "\"at\": \"left\", \"over\": [0, 0, 1, 0]", nameof(ThemeRefusal.OverNotPossible), "over")]
    [InlineData("\"parts\": 1", "\"at\": \"left\", \"over\": [0, 1, 0, 0]", nameof(ThemeRefusal.OverNotPossible), "over")]
    public void A_picture_that_cannot_stand_there_is_refused_in_its_layer(string picture, string placed, string reason, string field)
    {
        using var themes = new ThemeFixture();
        Write(themes, picture, $"[\"it\", {{ \"name\": \"it\", {placed} }}]");

        var refused = Assert.Throws<ThemeRefusedException>(() => themes.Read());
        Assert.Equal((reason, "box", "rest", $"cover[1].{field}"), (refused.Reason.ToString(), refused.Name, refused.State, refused.Field));
    }

    [Theory]
    [InlineData("\"parts\": 2", nameof(ThemeRefusal.WordUnknown), "parts")]
    [InlineData("\"density\": 0", nameof(ThemeRefusal.NumberOutOfRange), "density")]
    [InlineData("\"parts\": 9, \"cut\": [50, 0, 50.5, 0]", nameof(ThemeRefusal.CutTooLarge), "cut")]
    [InlineData("\"parts\": 9, \"cut\": [0, 30, 0, 31]", nameof(ThemeRefusal.CutTooLarge), "cut")]
    [InlineData("\"density\": 2, \"parts\": 9, \"cut\": [26, 0, 25, 0]", nameof(ThemeRefusal.CutTooLarge), "cut")]
    [InlineData("\"parts\": 9, \"cut\": [-1, 0, 0, 0]", nameof(ThemeRefusal.NumberOutOfRange), "cut[0]")]
    [InlineData("\"parts\": 3", nameof(ThemeRefusal.PartsDirectionUnknown), "cut")]
    [InlineData("\"parts\": 3, \"cut\": [5, 5, 5, 5]", nameof(ThemeRefusal.PartsDirectionUnknown), "cut")]
    [InlineData("\"parts\": 3, \"cut\": [50, 0, 50, 0], \"middle\": \"repeat\"", nameof(ThemeRefusal.MiddleMissing), "middle")]
    [InlineData("\"over\": [0, 0, -1, 0]", nameof(ThemeRefusal.NumberOutOfRange), "over[2]")]
    [InlineData("\"over\": [50, 0, 50, 0]", nameof(ThemeRefusal.MarginTooLarge), "over")]
    [InlineData("\"over\": [0, 20, 0, 40]", nameof(ThemeRefusal.MarginTooLarge), "over")]
    [InlineData("\"parts\": 9, \"cut\": [10, 10, 10, 10], \"over\": [10, 10, 10, 11]", nameof(ThemeRefusal.MarginPastCut), "over[3]")]
    [InlineData("\"frames\": { \"count\": 8, \"columns\": 3, \"per.second\": 12 }", nameof(ThemeRefusal.FramesUneven), "frames")]
    [InlineData("\"frames\": { \"count\": 8, \"columns\": 1, \"per.second\": 12 }", nameof(ThemeRefusal.FramesUneven), "frames")]
    [InlineData("\"frames\": { \"count\": 4, \"columns\": 5, \"per.second\": 12 }", nameof(ThemeRefusal.FramesUneven), "frames")]
    [InlineData("\"frames\": { \"count\": 4, \"columns\": 4 }", nameof(ThemeRefusal.ValueMissing), "frames.per.second")]
    public void A_picture_that_does_not_fit_its_file_is_refused(string picture, string reason, string field)
    {
        using var themes = new ThemeFixture();
        Write(themes, picture, "\"it\"");

        var refused = Assert.Throws<ThemeRefusedException>(() => themes.Read());
        Assert.Equal((reason, "pictures", "it", field), (refused.Reason.ToString(), refused.Part, refused.Name, refused.Field));
    }

    [Fact]
    public void The_size_of_a_picture_is_one_frame_in_units_without_its_margin()
    {
        using var themes = new ThemeFixture();
        Write(themes, "\"density\": 2, \"over\": [1, 2, 3, 4], \"cut\": [5, 0, 5, 0], \"parts\": 3, \"frames\": { \"count\": 5, \"columns\": 2, \"per.second\": 12 }", "\"it\"");

        ThemePicture picture = themes.Read().Pictures.Single(static one => one.Name == "it");
        Assert.Equal((new Vector2(21, 4), PartsDirection.SideBySide, 3), (picture.Size, picture.Direction, picture.Frames.Rows));
    }

    [Fact]
    public void A_list_replaces_the_list_of_the_parent_as_a_whole()
    {
        using var themes = new ThemeFixture();
        Write(themes, "\"parts\": 1", "[\"it\", \"it\", \"it\", \"it\"]", static json =>
        {
            Set(json, "styles/two", "{ \"rest\": { \"cover\": [\"other\", \"it\"] } }");
            Set(json, "styles/none", "{ \"rest\": { \"cover\": \"none\" } }");
            Set(json, "styles/same", "{}");
        });

        Theme theme = themes.Read();
        string[] Names(string style) => [.. theme.Ordinary.Pictures(theme.Ordinary.Look(theme.StyleRow(style, out _), StyleState.Rest).Cover).ToArray()
            .Select(one => theme.Pictures[one.Picture].Name)];
        Assert.Equal(["it", "it", "it", "it"], Names("same"));
        Assert.Equal(["other", "it"], Names("two"));
        Assert.Empty(Names("none"));
    }

    [Theory]
    [InlineData("picture", "\"it\"", "", true)]
    [InlineData("picture", "\"it\"", "\"density\": 2", false)]
    [InlineData("picture", "\"it\"", "\"parts\": 9", false)]
    [InlineData("picture", "\"it\"", "\"cut\": [1, 0, 0, 0]", false)]
    [InlineData("picture", "\"it\"", "\"over\": [1, 0, 1, 0]", false)]
    [InlineData("picture", "[\"it\", \"it\"]", "", false)]
    [InlineData("cover", "\"it\"", "\"density\": 2", true)]
    [InlineData("cover", "[\"it\", \"it\"]", "", false)]
    [InlineData("light", "\"it\"", "\"parts\": 9", true)]
    [InlineData("light", "\"none\"", "", false)]
    public void The_flag_for_a_soft_change_compares_two_states(string layer, string hover, string other, bool soft)
    {
        using var themes = new ThemeFixture();
        // With its margin of 1 and 1 this file leaves the same size as the other one.
        themes.WritePicture("wide.png", 102, 60);
        Write(themes, "\"parts\": 1", "\"it\"", json =>
        {
            Set(json, "pictures/other", $"{{ \"file\": \"{(other.Contains("over") ? "wide" : "it")}.png\", {(other.Length == 0 ? "\"density\": 1" : other.Contains("density") ? other : "\"density\": 1, " + other)} }}");
            Set(json, $"styles/box/rest/{layer}", hover);
            Set(json, $"styles/box/hover/{layer}", "\"other\"");
        });

        StyleLook rest = themes.Read().Ordinary.Look(0, StyleState.Rest), back = themes.Read().Ordinary.Look(0, StyleState.Hover);
        StyleStateSet Flags(StyleLook look) => layer switch { "picture" => look.SoftPicture, "cover" => look.SoftCover, _ => look.SoftLight };
        Assert.Equal((soft, soft), (Flags(rest).Has(StyleState.Hover), Flags(back).Has(StyleState.Rest)));
        Assert.True(Flags(rest).Has(StyleState.Pressed));
    }

    private static void Write(ThemeFixture themes, string picture, string cover, System.Action<JsonObject>? change = null)
    {
        themes.WritePicture("it.png", 100, 60);
        themes.WriteSmall(Main, json =>
        {
            string density = picture.Contains("density") ? "" : "\"density\": 1, ";
            Set(json, "pictures/it", $"{{ \"file\": \"it.png\", {density}{picture} }}");
            Set(json, "pictures/other", "{ \"file\": \"it.png\" }");
            Set(json, "styles/box/rest/cover", cover);
            change?.Invoke(json);
        });
    }
}
