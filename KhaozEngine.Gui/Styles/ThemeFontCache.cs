using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal enum ThemePass { Default, Pixels, Points, Design }

internal readonly struct ThemePassScales
{
    internal static ThemePassScales Identity => new(1);

    private readonly float _default, _points, _design;

    internal ThemePassScales(float defaultScale, float points = 1, float design = 1)
    {
        _default = Check(defaultScale, nameof(defaultScale));
        _points = Check(points, nameof(points));
        _design = Check(design, nameof(design));
    }

    internal float PixelsPerUnit(ThemePass pass) => pass switch
    {
        ThemePass.Pixels => 1,
        ThemePass.Points => _points > 0 ? _points : 1,
        ThemePass.Design => _design > 0 ? _design : 1,
        _ => _default > 0 ? _default : 1,
    };

    private static float Check(float scale, string parameter) => float.IsFinite(scale) && scale > 0 ? scale :
        throw new ArgumentOutOfRangeException(parameter, scale, "Pass scale must be finite and positive.");
}

internal sealed class ThemeFontCache(WindowTheme owner, SpriteBatch batch)
{
    private readonly Dictionary<(string, ThemePass), SpriteFont> _texts = [];
    private readonly Dictionary<(string, ThemePass, bool, StyleState), SpriteFont> _parts = [];

    internal SpriteFont Text(string name, ThemePass pass)
    {
        ObjectDisposedException.ThrowIf(owner.IsDisposed, owner);
        if (!_texts.TryGetValue((name, pass), out SpriteFont? font))
        {
            var source = new ThemeFontSource(owner, pass, owner.Assets.Styles.Text(name), null);
            _texts.Add((name, pass), font = new(source, batch));
        }
        return font;
    }

    internal SpriteFont Part(string name, ThemePass pass, bool equalFigures, StyleState state)
    {
        ObjectDisposedException.ThrowIf(owner.IsDisposed, owner);
        if (!_parts.TryGetValue((name, pass, equalFigures, state), out SpriteFont? font))
        {
            var source = new ThemeFontSource(owner, pass, default, owner.Assets.Styles.Style(name), equalFigures, state);
            _parts.Add((name, pass, equalFigures, state), font = new(source, batch));
        }
        return font;
    }
}

internal sealed class ThemeFontSource(WindowTheme owner, ThemePass pass, TextNumber text, StyleNumber? part, bool equalFigures = false, StyleState state = StyleState.Rest)
    : CanvasFontSource
{
    private ThemeTable? _table;
    private float _factor, _pixels;
    private CanvasFontMetrics _metrics;

    private int _revision;

    internal ThemePass Pass => pass;
    internal float Baseline { get; private set; }

    internal override int Revision
    {
        get { Get(); return _revision; }
    }

    internal override CanvasFontMetrics Get()
    {
        ObjectDisposedException.ThrowIf(owner.IsDisposed, owner);
        ThemeAssets assets = owner.Assets;
        ThemeStyles styles = assets.Styles;
        ThemeTable table = styles.Table;
        float factor = assets.DrawingFactor;
        float pixels = owner.PassScales.PixelsPerUnit(pass);
        if (ReferenceEquals(table, _table) && factor == _factor && pixels == _pixels) return _metrics;

        int row = part is { } style ? styles.Look(style, state).TextRow : styles.Row(text);
        ref readonly TextLook look = ref table.Text(row);
        NativeFont face = assets.Font(look.Font);
        CanvasTextFormat format = ThemeTextFormat.CanvasStyle(look, factor);
        if (equalFigures) format = format with { EqualFigures = true };
        _metrics = new(face, format, pixels, face.VerticalMetrics(format.Size).X,
            ThemeTextFormat.LineHeight(look) * factor / pixels, ThemeTextFormat.Outline(look, factor, 1),
            ThemeTextFormat.Shadows(look, factor, 1, Vector2.Zero));
        Baseline = ThemeTextFormat.BaselineOffset(look, face) * factor / pixels;
        _table = table;
        _factor = factor;
        _pixels = pixels;
        _revision++;
        return _metrics;
    }
}
