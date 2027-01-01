using System;

namespace KhaozEngine.Gui.Styles;

/// <summary>Reads styles and text styles into plain records.</summary>
internal static class StyleReader
{
    private const string None = "none";

    private static readonly string[] Froms = ["top", "left", "centre"];
    private static readonly string[] Places = ["top.left", "top", "top.right", "left", "centre", "right", "bottom.left", "bottom", "bottom.right"];
    private static readonly string[] Sides = ["left", "top", "right", "bottom"];
    private static readonly string[] Ends = ["cut", "dots"];

    internal static RawStyle ReadStyle(ThemeNode node)
    {
        var style = new RawStyle(node.Place);
        foreach (ThemeNode field in node.Fields())
        {
            if (field.Key == "parent") style.Parent = field.Name();
            else if (StyleStates.TryRead(field.Key, out StyleState state))
            {
                RawLook look = style.LookToFill(state);
                foreach (ThemeNode property in field.Fields())
                    if (!TryLayer(look, property) && !TrySetting(look, property)) throw property.Unknown();
            }
            else if (!TrySetting(style.LookToFill(StyleState.Rest), field)) throw field.Unknown();
        }
        return style;
    }

    internal static RawText ReadText(ThemeNode node)
    {
        var text = new RawText(node.Place);
        foreach (ThemeNode field in node.Fields())
        {
            switch (field.Key)
            {
                case "parent":
                    text.Parent = field.Name();
                    break;
                case "font":
                    text.Font = field.Name();
                    break;
                case "size":
                    text.Size = field.Size(ThemeBounds.TextSize);
                    break;
                case "line":
                    text.Line = field.Size(ThemeBounds.TextLine);
                    break;
                case "spacing":
                    text.Spacing = field.Size(ThemeBounds.TextSpacing);
                    break;
                case "thicken":
                    text.Thicken = field.Size(ThemeBounds.TextThicken);
                    break;
                case "color":
                    text.Color = field.Color();
                    break;
                case "outline":
                    text.Outline = field.Is(None) ? RawOutline.None : ReadOutline(field);
                    break;
                case "shadow":
                    text.Shadow = ReadShadows(field, isText: true);
                    break;
                case "wrap":
                    text.Wraps = field.Flag();
                    break;
                case "end":
                    text.EndsWithDots = field.Word(Ends) == 1;
                    break;
                default:
                    throw field.Unknown();
            }
        }
        return text;
    }

    private static bool TryLayer(RawLook look, ThemeNode node)
    {
        switch (node.Key)
        {
            case "shadow":
                look.Shadow = ReadShadows(node);
                return true;
            case "fill":
                look.Fill = ReadFill(node);
                return true;
            case "picture":
                look.Picture = ReadPictures(node);
                return true;
            case "inner":
                look.Inner = ReadShadows(node);
                return true;
            case "border":
                look.Border = node.Is(None) ? RawBorderLayer.None : new RawBorderLayer(ReadBorder(node));
                return true;
            case "cover":
                look.Cover = ReadPictures(node);
                return true;
            case "light":
                look.Light = ReadPictures(node);
                return true;
            default:
                return false;
        }
    }

    // A setting beside the states is a setting of rest, so the same one in both places stands twice.
    private static bool TrySetting(RawLook look, ThemeNode node)
    {
        switch (node.Key)
        {
            case "radius":
                look.Radius = Once(look.Radius, node.OneOrFour(ThemeBounds.Length), node);
                return true;
            case "pad":
                look.Pad = Once(look.Pad, node.OneOrFour(ThemeBounds.Length), node);
                return true;
            case "gap":
                look.Gap = Once(look.Gap, node.Size(ThemeBounds.Length), node);
                return true;
            case "min":
                look.Min = Once(look.Min, node.Pair(ThemeBounds.Length), node);
                return true;
            case "text":
                look.Text = Once(look.Text, node.Name(), node);
                return true;
            case "ink":
                look.Ink = Once(look.Ink, node.Color(), node);
                return true;
            case "content":
                look.Content = Once(look.Content, ReadContent(node), node);
                return true;
            case "move":
                look.Move = Once(look.Move, node.Pair(ThemeBounds.WholeOffset), node);
                return true;
            case "change":
                look.Change = Once(look.Change, node.Size(ThemeBounds.Milliseconds), node);
                return true;
            case "pulse":
                look.Pulse = Once(look.Pulse, RawPulse.Read(node), node);
                return true;
            case "steps":
                look.Steps = Once(look.Steps, RawSteps.Read(node), node);
                return true;
            default:
                return false;
        }
    }

    private static T Once<T>(T? before, T value, ThemeNode node) where T : class =>
        before is null ? value : throw ThemeNode.Twice(node.Place);

    private static RawShadows ReadShadows(ThemeNode node, bool isText = false)
    {
        if (node.Is(None)) return RawShadows.None;
        ThemeNode[] items = node.OneOrMore(ThemeLimit.ShadowsInALayer);
        return new RawShadows(isText
            ? Array.ConvertAll(items, static item => ReadShadow(item, ThemeBounds.TextShadowSoft, spreads: false))
            : Array.ConvertAll(items, static item => ReadShadow(item, ThemeBounds.Soft, spreads: true)));
    }

    private static RawShadow ReadShadow(ThemeNode node, ThemeBounds softness, bool spreads)
    {
        RawPair? offset = null;
        RawNumber? soft = null, spread = null;
        RawColor? color = null;
        foreach (ThemeNode field in node.Fields())
        {
            switch (field.Key)
            {
                case "offset":
                    offset = field.Pair(ThemeBounds.Offset);
                    break;
                case "soft":
                    soft = field.Size(softness);
                    break;
                case "spread" when spreads:
                    spread = field.Size(ThemeBounds.Offset);
                    break;
                case "color":
                    color = field.Color();
                    break;
                default:
                    throw field.Unknown();
            }
        }
        return new RawShadow(offset, soft, spread, color ?? throw node.Missing("color"));
    }

    private static RawFill ReadFill(ThemeNode node)
    {
        if (node.Is(None)) return RawFill.None;
        if (!node.IsObject) return new RawFill([new RawStop(0, node.Color())], FillKind.Plain);
        FillKind? from = null;
        RawStop[]? stops = null;
        foreach (ThemeNode field in node.Fields())
        {
            switch (field.Key)
            {
                case "from":
                    from = (FillKind)((int)FillKind.FromTop + field.Word(Froms));
                    break;
                case "stops":
                    stops = ReadStops(field);
                    break;
                default:
                    throw field.Unknown();
            }
        }
        return new RawFill(stops ?? throw node.Missing("stops"), from ?? throw node.Missing("from"));
    }

    private static RawStop[] ReadStops(ThemeNode node)
    {
        if (node.IsList && node.Count > ThemeLimits.GradientStops) throw ThemeRefusedException.Past(node.Place, ThemeLimit.GradientStops, node.Count);
        ThemeNode[] items = node.Items(2, ThemeLimits.GradientStops);
        var stops = new RawStop[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            ThemeNode[] pair = items[i].Items(2, 2);
            stops[i] = new RawStop(pair[0].Number(ThemeBounds.Share), pair[1].Color());
            if (i > 0 && stops[i].Offset <= stops[i - 1].Offset)
                throw ThemeRefusedException.At(pair[0].Place, ThemeRefusal.StopsOrder, "each offset of a gradient must be larger than the one before.");
        }
        return stops;
    }

    private static RawBorder ReadBorder(ThemeNode node)
    {
        RawNumber? width = null, outside = null;
        RawColor? color = null;
        BorderSides sides = BorderSides.All;
        foreach (ThemeNode field in node.Fields())
        {
            switch (field.Key)
            {
                case "width":
                    width = field.Size(ThemeBounds.Line);
                    break;
                case "color":
                    color = field.Color();
                    break;
                case "sides":
                    sides = ReadSides(field);
                    break;
                case "outside":
                    outside = field.Size(ThemeBounds.Line);
                    break;
                default:
                    throw field.Unknown();
            }
        }
        return new RawBorder(width ?? throw node.Missing("width"), color ?? throw node.Missing("color"), sides, outside);
    }

    private static BorderSides ReadSides(ThemeNode node)
    {
        BorderSides sides = BorderSides.None;
        foreach (ThemeNode item in node.Items(1, 4))
        {
            var side = (BorderSides)(1 << item.Word(Sides));
            if ((sides & side) != 0) throw ThemeNode.Twice(item.Place);
            sides |= side;
        }
        return sides;
    }

    private static RawPictures ReadPictures(ThemeNode node)
    {
        if (node.Is(None)) return RawPictures.None;
        return new RawPictures(Array.ConvertAll(node.OneOrMore(ThemeLimit.PicturesInALayer), static item => ReadPlaced(item)));
    }

    private static RawPlaced ReadPlaced(ThemeNode node)
    {
        if (!node.IsObject) return new RawPlaced(node.Name(), null, null, null, 1, node.Place);
        RawName? name = null;
        PicturePlace? at = null;
        RawFour? over = null;
        RawPair? move = null;
        float opacity = 1;
        foreach (ThemeNode field in node.Fields())
        {
            switch (field.Key)
            {
                case "name":
                    name = field.Name();
                    break;
                case "at":
                    at = (PicturePlace)field.Word(Places);
                    break;
                case "over":
                    over = field.Four(ThemeBounds.Offset);
                    break;
                case "move":
                    move = field.Pair(ThemeBounds.Offset);
                    break;
                case "opacity":
                    opacity = field.Number(ThemeBounds.Share);
                    break;
                default:
                    throw field.Unknown();
            }
        }
        return new RawPlaced(name ?? throw node.Missing("name"), at, over, move, opacity, node.Place);
    }

    private static RawContent ReadContent(ThemeNode node)
    {
        RawColor? tint = null;
        float grey = 0, bright = 0, opacity = 1;
        foreach (ThemeNode field in node.Fields())
        {
            switch (field.Key)
            {
                case "tint":
                    tint = field.Color();
                    break;
                case "grey":
                    grey = field.Number(ThemeBounds.Share);
                    break;
                case "bright":
                    bright = field.Number(ThemeBounds.Bright);
                    break;
                case "opacity":
                    opacity = field.Number(ThemeBounds.Share);
                    break;
                default:
                    throw field.Unknown();
            }
        }
        return new RawContent(tint, grey, bright, opacity);
    }

    private static RawOutline ReadOutline(ThemeNode node)
    {
        RawNumber? width = null;
        RawColor? color = null;
        foreach (ThemeNode field in node.Fields())
        {
            switch (field.Key)
            {
                case "width":
                    width = field.Size(ThemeBounds.TextOutline);
                    break;
                case "color":
                    color = field.Color();
                    break;
                default:
                    throw field.Unknown();
            }
        }
        return new RawOutline(width ?? throw node.Missing("width"), color ?? throw node.Missing("color"));
    }
}
