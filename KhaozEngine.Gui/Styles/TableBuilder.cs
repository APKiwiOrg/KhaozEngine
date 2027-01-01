using System;
using System.Collections.Generic;
using KhaozEngine.Primitives;

namespace KhaozEngine.Gui.Styles;

/// <summary>Resolves states and parents once, then writes a flat table for each set of sizes.</summary>
internal sealed class TableBuilder
{
    private readonly RawLook[] _looks;
    private readonly RawText[] _texts;
    private readonly bool[] _equalFigures;
    private readonly Dictionary<string, int> _textRows = new(StringComparer.Ordinal);
    private readonly ThemePicture[] _pictures;
    private readonly Dictionary<string, int> _pictureRows, _fontRows;

    internal TableBuilder(List<(string Name, RawStyle Entry, int Parent)> styles, List<(string Name, RawText Entry, int Parent)> texts,
        ThemePicture[] pictures, Dictionary<string, int> pictureRows, Dictionary<string, int> fontRows)
    {
        _pictures = pictures;
        _pictureRows = pictureRows;
        _fontRows = fontRows;
        _texts = FallBack(texts);
        _equalFigures = new bool[texts.Count];
        for (int i = 0; i < texts.Count; i++)
        {
            (string name, _, int parent) = texts[i];
            _textRows.Add(name, i);
            _equalFigures[i] = name == "text.number" || parent >= 0 && _equalFigures[parent];
        }
        _looks = FallBack(styles);
    }

    internal ThemeTable Build(ThemeValues values)
    {
        var texts = new TextLook[_texts.Length];
        for (int i = 0; i < texts.Length; i++) texts[i] = Text(_texts[i], values) with { EqualFigures = _equalFigures[i] };
        var layers = new LayerWriter(values, _pictures, _pictureRows);
        var looks = new StyleLook[_looks.Length];
        for (int i = 0; i < looks.Length; i++) looks[i] = Look(i, values, layers, texts);
        layers.MarkMixes(looks);
        return layers.Table(looks, texts);
    }

    private static RawText[] FallBack(List<(string Name, RawText Entry, int Parent)> texts)
    {
        RawText root = texts[0].Entry;
        string? missing = root.Font is null ? "font" : root.Size is null ? "size" : root.Line is null ? "line" : root.Color is null ? "color" : null;
        if (missing is not null)
            throw ThemeRefusedException.At(root.Place.Under(missing), ThemeRefusal.ValueMissing, "the root of all texts must give this value.");
        var resolved = new RawText[texts.Count];
        for (int i = 0; i < texts.Count; i++)
        {
            resolved[i] = texts[i].Entry;
            if (texts[i].Parent >= 0) resolved[i].FallBackTo(resolved[texts[i].Parent]);
        }
        return resolved;
    }

    private static RawLook[] FallBack(List<(string Name, RawStyle Entry, int Parent)> styles)
    {
        var looks = new RawLook[styles.Count * StyleStates.Count];
        for (int i = 0; i < styles.Count; i++)
        {
            (_, RawStyle style, int parent) = styles[i];
            for (int s = 0; s < StyleStates.Count; s++)
            {
                var state = (StyleState)s;
                var look = new RawLook();
                look.FallBackTo(style.Look(state));
                if (state == StyleState.SelectedHover) look.FallBackTo(style.Look(StyleState.Selected));
                if (state == StyleState.Focus) look.SettingsFallBackTo(style.Look(StyleState.Rest));
                else look.FallBackTo(style.Look(StyleState.Rest));
                if (parent >= 0) look.FallBackTo(looks[parent * StyleStates.Count + s]);
                looks[i * StyleStates.Count + s] = look;
            }
        }
        return looks;
    }

    private StyleLook Look(int index, ThemeValues values, LayerWriter layers, TextLook[] texts)
    {
        RawLook raw = _looks[index];
        int textRow = 0;
        if (raw.Text is { } text && !_textRows.TryGetValue(text.Value, out textRow))
            throw ThemeRefusedException.Named(text.Place, ThemeRefusal.TextUnknown, text.Value, "is no text style of this theme.");
        return new StyleLook
        {
            Shadow = layers.Shadows(raw.Shadow),
            Fill = layers.Fill(raw.Fill),
            Picture = layers.Pictures(raw.Picture),
            Inner = layers.Shadows(raw.Inner),
            Border = layers.Border(raw.Border),
            Cover = layers.Pictures(raw.Cover),
            Light = layers.Pictures(raw.Light),
            Radius = values.Corners(raw.Radius),
            Pad = values.Edges(raw.Pad),
            HasPad = raw.Pad is not null,
            Gap = values.Number(raw.Gap, 0),
            Min = values.Pair(raw.Min),
            TextRow = textRow,
            Ink = raw.Ink is null ? texts[textRow].Color : values.Color(raw.Ink),
            Content = raw.Content is { } content
                ? new ThemeContent(content.Tint is null ? Color.White : values.Color(content.Tint), content.Grey, content.Bright, content.Opacity)
                : new ThemeContent(Color.White, 0, 0, 1),
            Move = values.Pair(raw.Move),
            Change = values.Number(raw.Change, 0),
            Pulse = raw.Pulse?.Resolve(values) ?? default,
            Steps = raw.Steps?.Resolve(values) ?? default,
        };
    }

    private TextLook Text(RawText raw, ThemeValues values)
    {
        if (!_fontRows.TryGetValue(raw.Font!.Value, out int font))
            throw ThemeRefusedException.Named(raw.Font.Place, ThemeRefusal.FontUnknown, raw.Font.Value, "is no font of this theme.");
        float size = values.Number(raw.Size!);
        bool hasShadow = raw.Shadow is { Items.Length: > 0 };
        return new TextLook
        {
            Font = font,
            Size = size,
            LineHeight = size * values.Number(raw.Line!),
            Spacing = values.Number(raw.Spacing, 0),
            Thicken = values.Number(raw.Thicken, 0),
            Color = values.Color(raw.Color!),
            OutlineWidth = values.Number(raw.Outline?.Width, 0),
            OutlineColor = raw.Outline?.Color is { } outline ? values.Color(outline) : default,
            HasShadow = hasShadow,
            Shadow = hasShadow ? LayerWriter.Shadow(raw.Shadow!.Items[0], values) : default,
            SecondShadow = raw.Shadow is { Items.Length: 2 } shadows ? LayerWriter.Shadow(shadows.Items[1], values) : default,
            Wraps = raw.Wraps ?? false,
            EndsWithDots = raw.EndsWithDots ?? false,
        };
    }
}
