using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace KhaozEngine.Gui.Styles;

/// <summary>Reads the parts of one theme file into plain records and refuses what the form does not know.</summary>
internal static class ThemeDocumentReader
{
    private const int Format = 1;
    private const string Compact = "compact";

    private static readonly string[] Middles = ["stretch", "repeat"];

    internal static ThemeDocument Read(ReadOnlyMemory<byte> utf8, ThemeFolder folder)
    {
        var place = new ThemePlace(folder.Theme);
        using JsonDocument json = ThemeJson.Parse(utf8, place);
        var root = new ThemeNode(json.RootElement, place);
        var document = new ThemeDocument(place);
        List<ThemeNode> parts = root.Fields();
        CheckFormat(parts, root);
        int styles = 0;
        foreach (ThemeNode part in parts)
        {
            if (part.Key == ThemeParts.Fonts) ThemeDocument.CheckCount(place, part.Key, ThemeLimit.Fonts, part.Count);
            if (part.Key == ThemeParts.Pictures) ThemeDocument.CheckCount(place, part.Key, ThemeLimit.Pictures, part.Count);
            if (part.Key is ThemeParts.Texts or ThemeParts.Styles) styles += part.Count;
        }
        ThemeDocument.CheckCount(place, ThemeParts.Styles, ThemeLimit.Styles, styles);
        foreach (ThemeNode part in parts) ReadPart(document, part, folder);
        return document;
    }

    private static void CheckFormat(List<ThemeNode> parts, ThemeNode root)
    {
        int index = parts.FindIndex(static part => part.Key == ThemeParts.Format);
        if (index >= 0 && parts[index].Number(new ThemeBounds(float.MinValue, float.MaxValue)) == Format) return;
        throw ThemeRefusedException.At(root.Place.Under(ThemeParts.Format), ThemeRefusal.FormatUnsupported, $"the engine reads format {Format}.");
    }

    private static void ReadPart(ThemeDocument document, ThemeNode part, ThemeFolder folder)
    {
        switch (part.Key)
        {
            case ThemeParts.Format:
                break;
            case ThemeParts.Extends:
                document.Extends = ReadExtends(part);
                break;
            case ThemeParts.Colors:
                foreach (ThemeNode color in part.Entries()) document.Colors.Add(color.Key, color.Color());
                break;
            case ThemeParts.Sizes:
                ReadSizes(document, part);
                break;
            case ThemeParts.Fonts:
                foreach (ThemeNode font in part.Entries()) document.Fonts.Add(font.Key, ReadFont(font, folder));
                break;
            case ThemeParts.Icons:
                ReadIcons(document, part);
                break;
            case ThemeParts.Pictures:
                foreach (ThemeNode picture in part.Entries()) document.Pictures.Add(picture.Key, ReadPicture(picture, folder));
                break;
            case ThemeParts.Texts:
                foreach (ThemeNode text in part.Entries()) document.Texts.Add(text.Key, StyleReader.ReadText(text));
                break;
            case ThemeParts.Styles:
                foreach (ThemeNode style in part.Entries()) document.Styles.Add(style.Key, StyleReader.ReadStyle(style));
                break;
            default:
                throw part.Unknown();
        }
    }

    private static RawName ReadExtends(ThemeNode node)
    {
        RawName name = node.Name();
        return ThemeNames.IsThemeName(name.Value)
            ? name
            : throw ThemeRefusedException.At(node.Place, ThemeRefusal.NameForm, "the name of a theme has small letters, figures and hyphens. It is no path.");
    }

    private static void ReadSizes(ThemeDocument document, ThemeNode part)
    {
        foreach (ThemeNode size in part.Entries())
        {
            if (size.Key != Compact) document.Sizes.Add(size.Key, size.Size(ThemeBounds.Named));
            else
                foreach (ThemeNode compact in size.Entries()) document.CompactSizes.Add(compact.Key, compact.Size(ThemeBounds.Named));
        }
    }

    private static RawFont ReadFont(ThemeNode node, ThemeFolder folder)
    {
        RawName? file = null;
        foreach (ThemeNode field in node.Fields())
        {
            if (field.Key != "file") throw field.Unknown();
            file = field.Name();
        }
        return new RawFont(folder, file ?? throw node.Missing("file"), node.Place);
    }

    private static void ReadIcons(ThemeDocument document, ThemeNode part)
    {
        foreach (ThemeNode field in part.Fields())
        {
            switch (field.Key)
            {
                case "font":
                    document.IconFont = field.Name();
                    break;
                case "names":
                    foreach (ThemeNode icon in field.Entries()) document.Icons.Add(icon.Key, new RawIcon(ReadLetter(icon), icon.Place));
                    break;
                default:
                    throw field.Unknown();
            }
        }
    }

    private static int ReadLetter(ThemeNode node)
    {
        string text = node.Text();
        if (text.Length is >= 4 and <= 6 && ThemeNames.IsHex(text))
        {
            int letter = int.Parse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            if (Rune.IsValid(letter)) return letter;
        }
        throw ThemeRefusedException.Named(node.Place, ThemeRefusal.IconLetter, text, "is no Unicode letter in 4 to 6 hex figures.");
    }

    private static RawPicture ReadPicture(ThemeNode node, ThemeFolder folder)
    {
        RawName? file = null;
        float density = 2;
        int parts = 1;
        bool repeats = false;
        ThemeEdges cut = default, margin = default;
        PictureFrames frames = PictureFrames.One;
        foreach (ThemeNode field in node.Fields())
        {
            switch (field.Key)
            {
                case "file":
                    file = field.Name();
                    break;
                case "density":
                    density = field.Number(ThemeBounds.Density);
                    break;
                case "parts":
                    parts = ReadParts(field);
                    break;
                case "cut":
                    cut = ReadEdges(field);
                    break;
                case "middle":
                    repeats = field.Word(Middles) == 1;
                    break;
                case "over":
                    margin = ReadEdges(field);
                    break;
                case "frames":
                    frames = ReadFrames(field);
                    break;
                default:
                    throw field.Unknown();
            }
        }
        return new RawPicture(folder, file ?? throw node.Missing("file"), node.Place, density, parts, cut, repeats, margin, frames);
    }

    private static int ReadParts(ThemeNode node)
    {
        float parts = node.Number(new ThemeBounds(1, 9, Whole: true));
        return parts is 1 or 3 or 9
            ? (int)parts
            : throw ThemeRefusedException.Named(node.Place, ThemeRefusal.WordUnknown, parts.ToString(CultureInfo.InvariantCulture), "is none of 1, 3 and 9.");
    }

    // The cut and the margin belong to the pixels of the file, so they take no size that compact could change.
    private static ThemeEdges ReadEdges(ThemeNode node)
    {
        ThemeNode[] items = node.Items(4, 4);
        return new ThemeEdges(items[0].Number(ThemeBounds.Length), items[1].Number(ThemeBounds.Length),
            items[2].Number(ThemeBounds.Length), items[3].Number(ThemeBounds.Length));
    }

    private static PictureFrames ReadFrames(ThemeNode node)
    {
        int? count = null, columns = null;
        float? perSecond = null;
        foreach (ThemeNode field in node.Fields())
        {
            switch (field.Key)
            {
                case "count":
                    count = (int)field.Number(ThemeBounds.Frames);
                    break;
                case "columns":
                    columns = (int)field.Number(ThemeBounds.Frames);
                    break;
                case "per.second":
                    perSecond = field.Number(ThemeBounds.FramesPerSecond);
                    break;
                default:
                    throw field.Unknown();
            }
        }
        return new PictureFrames(count ?? throw node.Missing("count"), columns ?? throw node.Missing("columns"), perSecond ?? throw node.Missing("per.second"));
    }
}
