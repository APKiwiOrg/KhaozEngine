using System;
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
    [InlineData("\"parts\": 3, \"cut\": [49.99999, 0, 50, 0], \"middle\": \"repeat\"", nameof(ThemeRefusal.MiddleMissing), "middle")]
    [InlineData("\"parts\": 9, \"cut\": [0, 29.75, 0, 29.75], \"middle\": \"repeat\"", nameof(ThemeRefusal.MiddleMissing), "middle")]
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

    [Theory]
    [InlineData("\"parts\": 3, \"cut\": [50, 0, 50, 0]")]
    [InlineData("\"parts\": 3, \"cut\": [2.2, 0, 7.8, 0], \"density\": 10")]
    [InlineData("\"parts\": 3, \"cut\": [24.75, 0, 24.75, 0], \"density\": 2, \"middle\": \"repeat\"")]
    [InlineData("\"parts\": 3, \"cut\": [0, 20, 0, 0], \"middle\": \"repeat\"")]
    public void Cuts_up_to_the_whole_picture_or_up_to_one_pixel_that_repeats_are_read(string picture)
    {
        using var themes = new ThemeFixture();
        Write(themes, picture, "\"it\"");
        Assert.Equal(Main, themes.Read().Name);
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

    private const string Shape = "\"density\": 1, \"parts\": 9, \"cut\": [10, 0, 10, 0]", Reach = "\"over\": [1, 2, 3, 4], \"move\": [5, 6]";

    [Theory]
    [InlineData(Shape, Reach, Reach, true)]
    [InlineData(Shape, Reach, Reach + ", \"opacity\": 0.5", true)]
    [InlineData(Shape + ", \"file\": \"wide.png\"", Reach, Reach, false)]
    [InlineData(Shape + ", \"file\": \"wide.png\", \"over\": [1, 0, 1, 0]", Reach, "\"over\": [0, 2, 2, 4], \"move\": [5, 6]", false)]
    [InlineData("\"density\": 1, \"parts\": 3, \"cut\": [10, 0, 10, 0]", Reach, Reach, false)]
    [InlineData("\"density\": 1, \"parts\": 9, \"cut\": [11, 0, 10, 0]", Reach, Reach, false)]
    [InlineData(Shape + ", \"middle\": \"repeat\"", Reach, Reach, false)]
    [InlineData(Shape + ", \"frames\": { \"count\": 1, \"columns\": 1, \"per.second\": 5 }", Reach, Reach, false)]
    [InlineData(Shape, Reach, "\"over\": [1, 2, 3, 5], \"move\": [5, 6]", false)]
    [InlineData(Shape, Reach, "\"over\": [1, 2, 3, 4], \"move\": [5, 7]", false)]
    [InlineData(Shape, "\"at\": \"top\"", "\"at\": \"top\"", true)]
    [InlineData(Shape, "\"at\": \"top\"", "\"at\": \"bottom\"", false)]
    [InlineData(Shape, "\"at\": \"top.left\"", "\"opacity\": 1", false)]
    [InlineData(Shape, Reach, "\"over\": [1, 2, 3, 4], \"move\": [\"$five\", 6]", true, false)]
    public void Two_states_mix_only_pictures_of_one_shape_at_one_place(string other, string rest, string hover, bool mixes, bool? inCompact = null)
    {
        using var themes = new ThemeFixture();
        themes.WritePicture("wide.png", 102, 60);
        Write(themes, Shape, "\"none\"", json =>
        {
            Set(json, "pictures/other", other.Contains("file") ? $"{{ {other} }}" : $"{{ \"file\": \"it.png\", {other} }}");
            Set(json, "sizes", "{ \"five\": 5, \"compact\": { \"five\": 6 } }");
            foreach (string layer in (string[])["picture", "cover", "light"])
            {
                Set(json, $"styles/box/rest/{layer}", $"[\"it\", {{ \"name\": \"it\", {rest} }}]");
                Set(json, $"styles/box/hover/{layer}", $"[\"it\", {{ \"name\": \"other\", {hover} }}]");
                Set(json, $"styles/box/selected/{layer}", "\"it\"");
                Set(json, $"styles/box/disabled/{layer}", "\"none\"");
            }
        });

        Theme theme = themes.Read();
        foreach ((ThemeTable table, bool expected) in (ReadOnlySpan<(ThemeTable, bool)>)[(theme.Ordinary, mixes), (theme.Compact, inCompact ?? mixes)])
        {
            StyleLook from = table.Look(0, StyleState.Rest), to = table.Look(0, StyleState.Hover);
            // Pressed inherits the list of rest, selected has one picture and disabled none.
            StyleStateSet all = default(StyleStateSet).With(StyleState.Rest).With(StyleState.Pressed);
            if (expected) all = all.With(StyleState.Hover);
            Assert.Equal((all, all, all), (from.PictureMixesWith, from.CoverMixesWith, from.LightMixesWith));
            Assert.Equal((expected, true), (to.CoverMixesWith.Has(StyleState.Rest), to.CoverMixesWith.Has(StyleState.Hover)));
            foreach (StyleState shorter in (ReadOnlySpan<StyleState>)[StyleState.Selected, StyleState.Disabled])
                Assert.False(table.Look(0, shorter).PictureMixesWith.Has(StyleState.Rest));
        }
    }

    private static void Write(ThemeFixture themes, string picture, string cover, Action<JsonObject>? change = null)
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
