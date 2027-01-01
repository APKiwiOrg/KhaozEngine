using System;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.Gui;

internal static class ThemeTableRecord
{
    internal static void Write(StringBuilder output, Theme theme, ThemeDocument document)
    {
        var textNames = theme.TextRows.ToDictionary(pair => pair.Value, pair => pair.Key);
        ThemeValues ordinary = ThemeValues.Ordinary(document), compact = ordinary.Compact(document);
        foreach (var (name, source) in document.Sizes.OrderBy(value => value.Key, StringComparer.Ordinal))
        {
            var alias = source with { Alias = name, Bounds = new ThemeBounds(float.MinValue, float.MaxValue) };
            Line(output, "size", name, new { ordinary = F(ordinary.Number(alias)), compact = F(compact.Number(alias)) });
        }
        foreach (var (name, source) in document.Colors.OrderBy(value => value.Key, StringComparer.Ordinal))
            Line(output, "color", name, Four(ordinary.Color(source with { Alias = name })));
        foreach (ThemeFont font in theme.Fonts.OrderBy(item => item.Name, StringComparer.Ordinal))
            Line(output, "font", font.Name, new { file = font.File.RelativePath });
        foreach (RawIcon icon in theme.Icons.OrderBy(icon => icon.Place.Key, StringComparer.Ordinal))
            Line(output, "icon", icon.Place.Key, new { font = theme.Fonts[theme.IconFont].Name, letter = icon.Letter });
        foreach (ThemePicture picture in theme.Pictures.OrderBy(item => item.Name, StringComparer.Ordinal))
            Line(output, "picture", picture.Name, new
            {
                file = picture.File.RelativePath, picture.PixelWidth, picture.PixelHeight,
                density = F(picture.Density), size = Pair(picture.Size), margin = Edges(picture.Margin),
                cut = Edges(picture.Cut), picture.Parts, direction = picture.Direction.ToString(), picture.RepeatsMiddle,
                frames = new { picture.Frames.Count, picture.Frames.Columns, perSecond = F(picture.Frames.PerSecond) }
            });
        foreach (ThemeNotice notice in theme.Notices)
            Line(output, "notice", notice.Name, new { kind = notice.Kind.ToString(), notice.Theme, notice.Layer, notice.State });
        Table("ordinary", theme.Ordinary);
        Table("compact", theme.Compact);

        void Table(string size, ThemeTable table)
        {
            foreach (var (name, row) in theme.TextRows.OrderBy(entry => entry.Key, StringComparer.Ordinal))
                Line(output, size + "-text", name, Text(table.Text(row), theme));
            foreach (var (name, row) in theme.StyleRows.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            foreach (StyleState state in Enum.GetValues<StyleState>())
            {
                StyleLook look = table.Look(row, state);
                Line(output, $"{size}-style-{StyleStates.Name(state)}", name, new
                {
                    shadow = table.Shadows(look.Shadow).ToArray().Select(Shadow),
                    fill = new
                    {
                        kind = look.Fill.Kind.ToString(), color = Four(look.Fill.Color),
                        stops = table.Stops(look.Fill.Stops).ToArray().Select(stop => new { offset = F(stop.Offset), color = Four(stop.Color) })
                    },
                    picture = Pictures(table.Pictures(look.Picture), theme),
                    inner = table.Shadows(look.Inner).ToArray().Select(Shadow),
                    border = new { width = F(look.Border.Width), color = Four(look.Border.Color), sides = (byte)look.Border.Sides, outside = F(look.Border.Outside) },
                    cover = Pictures(table.Pictures(look.Cover), theme),
                    light = Pictures(table.Pictures(look.Light), theme),
                    radius = Four(new(look.Radius.TopLeft, look.Radius.TopRight, look.Radius.BottomRight, look.Radius.BottomLeft)),
                    pad = Edges(look.Pad), look.HasPad, gap = F(look.Gap), minimum = Pair(look.Min), ink = Four(look.Ink),
                    content = new { tint = Four(look.Content.Tint), grey = F(look.Content.Grey), bright = F(look.Content.Bright), opacity = F(look.Content.Opacity) },
                    move = Pair(look.Move), change = F(look.Change),
                    pulse = new { low = F(look.Pulse.Low), high = F(look.Pulse.High), time = F(look.Pulse.Time) },
                    steps = new { look.Steps.Enabled, come = F(look.Steps.Come), from = Pair(look.Steps.From),
                        go = F(look.Steps.Go), stay = F(look.Steps.Stay), flare = F(look.Steps.Flare) },
                    text = textNames[look.TextRow], pictureMix = look.PictureMixesWith.Bits,
                    coverMix = look.CoverMixesWith.Bits, lightMix = look.LightMixesWith.Bits
                });
            }
        }
    }

    private static object Text(in TextLook look, Theme theme) => new
    {
        font = theme.Fonts[look.Font].Name, size = F(look.Size), lineHeight = F(look.LineHeight),
        spacing = F(look.Spacing), thicken = F(look.Thicken), color = Four(look.Color),
        outlineWidth = F(look.OutlineWidth), outlineColor = Four(look.OutlineColor), look.HasShadow,
        shadow = Shadow(look.Shadow), secondShadow = Shadow(look.SecondShadow),
        look.EqualFigures, look.Wraps, look.EndsWithDots
    };

    private static object Shadow(ThemeShadow shadow) => new
    { offset = Pair(shadow.Offset), soft = F(shadow.Soft), spread = F(shadow.Spread), color = Four(shadow.Color) };

    internal static void Line(StringBuilder output, string kind, string name, object value) =>
        output.Append(kind).Append('\t').Append(name).Append('\t').Append(JsonSerializer.Serialize(value)).Append('\n');

    private static object[] Pictures(ReadOnlySpan<PlacedPicture> pictures, Theme theme) =>
        pictures.ToArray().Select(placed => (object)new
        {
            picture = theme.Pictures[placed.Picture].Name, stand = placed.Stand.ToString(),
            at = placed.At.ToString(), over = Edges(placed.Over), move = Pair(placed.Move), opacity = F(placed.Opacity)
        }).ToArray();

    private static string F(float value) => RecordBits.Float(value);
    private static string Four(Vector4 value) => RecordBits.Four(value);
    private static string Pair(Vector2 value) => $"{F(value.X)},{F(value.Y)}";
    private static string Edges(ThemeEdges value) => Four(new(value.Left, value.Top, value.Right, value.Bottom));
}
