using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace KhaozEngine.Gui.Styles;

/// <summary>Writes the layers of all looks into shared arrays. Looks that inherit a layer share its entries.</summary>
internal sealed class LayerWriter(ThemeValues values, ThemePicture[] pictures, Dictionary<string, int> pictureRows)
{
    private readonly Dictionary<object, ThemeRun> _written = new(ReferenceEqualityComparer.Instance);
    private readonly List<PlacedPicture> _placed = [];
    private readonly List<ThemeShadow> _shadows = [];
    private readonly List<ThemeStop> _stops = [];

    internal ThemeTable Table(StyleLook[] looks, TextLook[] texts) => new(looks, texts, [.. _placed], [.. _shadows], [.. _stops]);

    /// <summary>Notes for every look with which states of the same style its pictures can be mixed.</summary>
    internal void MarkMixes(StyleLook[] looks)
    {
        for (int first = 0; first < looks.Length; first += StyleStates.Count)
        {
            Span<StyleLook> style = looks.AsSpan(first, StyleStates.Count);
            // Focus lies on top of the other states, so nothing changes into it.
            for (int from = 0; from < (int)StyleState.Focus; from++)
            {
                StyleLook look = style[from];
                StyleStateSet picture = default, cover = default, light = default;
                for (int to = 0; to < (int)StyleState.Focus; to++)
                {
                    if (Mixes(look.Picture, style[to].Picture)) picture = picture.With((StyleState)to);
                    if (Mixes(look.Cover, style[to].Cover)) cover = cover.With((StyleState)to);
                    if (Mixes(look.Light, style[to].Light)) light = light.With((StyleState)to);
                }
                style[from] = look with { PictureMixesWith = picture, CoverMixesWith = cover, LightMixesWith = light };
            }
        }
    }

    internal ThemeRun Shadows(RawShadows? layer) =>
        layer is null ? default : Write(layer, layer.Items, _shadows, shadow => Shadow(shadow, values));

    internal ThemeRun Pictures(RawPictures? layer) => layer is null ? default : Write(layer, layer.Items, _placed, Placed);

    internal ThemeFill Fill(RawFill? layer) => layer switch
    {
        null or { Stops.Length: 0 } => default,
        { From: FillKind.Plain } => new ThemeFill(FillKind.Plain, values.Color(layer.Stops[0].Color), default),
        _ => new ThemeFill(layer.From, default, Write(layer, layer.Stops, _stops, stop => new ThemeStop(stop.Offset, values.Color(stop.Color)))),
    };

    internal ThemeBorder Border(RawBorderLayer? layer) => layer?.Line is { } line
        ? new ThemeBorder(values.Number(line.Width), values.Color(line.Color), line.Sides, values.Number(line.Outside, 0))
        : default;

    internal static ThemeShadow Shadow(RawShadow raw, ThemeValues values) =>
        new(values.Pair(raw.Offset), values.Number(raw.Soft, 0), values.Number(raw.Spread, 0), values.Color(raw.Color));

    private ThemeRun Write<TRaw, TValue>(object layer, TRaw[] items, List<TValue> all, Func<TRaw, TValue> read)
    {
        ref ThemeRun run = ref CollectionsMarshal.GetValueRefOrAddDefault(_written, layer, out bool written);
        if (written || items.Length == 0) return run;
        run = new ThemeRun(all.Count, items.Length);
        foreach (TRaw item in items) all.Add(read(item));
        return run;
    }

    private bool Mixes(ThemeRun from, ThemeRun to)
    {
        if (from == to) return true;
        if (from.Count != to.Count) return false;
        for (int i = 0; i < from.Count; i++)
        {
            PlacedPicture one = _placed[from.Start + i], other = _placed[to.Start + i];
            if (one with { Picture = other.Picture, Opacity = other.Opacity } != other) return false;
            if (!pictures[one.Picture].HasShapeOf(pictures[other.Picture])) return false;
        }
        return true;
    }

    private PlacedPicture Placed(RawPlaced raw)
    {
        if (!pictureRows.TryGetValue(raw.Picture.Value, out int row))
            throw ThemeRefusedException.Named(raw.Picture.Place, ThemeRefusal.PictureUnknown, raw.Picture.Value, "is no picture of this theme.");
        ThemePicture picture = pictures[row];
        ThemeEdges over = values.Edges(raw.Over);
        PictureStand stand = Stand(raw, picture);
        bool acrossOnly = raw.At is PicturePlace.Top or PicturePlace.Bottom;
        bool reachesDown = over.Top != 0 || over.Bottom != 0, reachesAcross = over.Left != 0 || over.Right != 0;
        bool possible = stand switch
        {
            PictureStand.FillsBox => true,
            PictureStand.OwnSize => !reachesDown && !reachesAcross,
            _ => acrossOnly ? !reachesDown : !reachesAcross,
        };
        if (!possible)
            throw ThemeRefusedException.At(raw.Place.Under("over"), ThemeRefusal.OverNotPossible, "this picture keeps its size on that side, so use move instead.");
        return new PlacedPicture(row, stand, raw.At ?? default, over + picture.Margin, values.Pair(raw.Move), raw.Opacity);
    }

    private static PictureStand Stand(RawPlaced raw, ThemePicture picture)
    {
        if (raw.At is not { } at) return PictureStand.FillsBox;
        if (picture.Parts != 3 || at is not (PicturePlace.Top or PicturePlace.Bottom or PicturePlace.Left or PicturePlace.Right)) return PictureStand.OwnSize;
        PartsDirection along = at is PicturePlace.Top or PicturePlace.Bottom ? PartsDirection.SideBySide : PartsDirection.OneAboveTheOther;
        return picture.Direction == along
            ? PictureStand.AlongEdge
            : throw ThemeRefusedException.At(raw.Place.Under("at"), ThemeRefusal.EdgeDirection, "the three parts of this picture lie across this edge.");
    }
}
