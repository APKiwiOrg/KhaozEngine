using KhaozEngine.Render2D;
using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal readonly record struct ThemeBox(Vector4 Bounds, Vector4 Radii, Vector2 Move, StyleNumber Style, ThemeBlend Blend, bool Focus, bool Window)
{
    internal float Opacity { get; init; } = 1;
    internal Vector4? Scissor { get; init; }
    internal Vector4? Fill { get; init; }
    internal ThemeBorder? Border { get; init; }
}

internal sealed class ThemeDrawing(CanvasRows rows)
{
    private readonly ThemeBoxPaint _paint = new(rows);
    private readonly ThemeFillPaint _fills = new(rows);
    private readonly ThemePictureDrawing _pictures = new(rows);
    private readonly ThemeWindowLights _lights = new(rows);
    private ThemeStyles _styles = null!;
    private ThemeAtlas _atlas = null!;
    private float _factor;
    private double _clock;
    private bool _steady, _snapControls;

    internal bool BeginFrame(ThemeAssets assets, double milliseconds, bool steady, bool? snapControls = null) =>
        BeginFrame(assets.Styles, assets.Atlas, assets.DrawingFactor, milliseconds, steady, snapControls);

    internal bool BeginFrame(ThemeStyles styles, ThemeAtlas atlas, float factor, double milliseconds, bool steady, bool? snapControls = null)
    {
        if (!double.IsFinite(milliseconds) || milliseconds < 0) throw new ArgumentOutOfRangeException(nameof(milliseconds));
        if (!float.IsFinite(factor) || factor <= 0) throw new ArgumentOutOfRangeException(nameof(factor));
        bool leftOpen = _lights.BeginFrame();
        _styles = styles;
        _atlas = atlas;
        _factor = factor;
        _clock = milliseconds;
        _steady = steady;
        _snapControls = snapControls ?? steady;
        return leftOpen;
    }

    internal bool FrontWindow => _lights.FrontWindow;

    internal void BeginWindow(Vector4 bounds, bool front = true, int scissorDepth = 0) => _lights.BeginWindow(Pixels(bounds), front, scissorDepth);

    internal void EndWindow(SpriteBatch? batch = null, Matrix3x2 transform = default) =>
        _lights.EndWindow(_atlas, _pictures, _factor, _clock, _steady, batch, transform);

    internal bool EndRegion(SpriteBatch batch) => _lights.EndRegion(batch);

    internal void AbandonWindow(SpriteBatch batch) => _lights.AbandonWindow(batch);

    internal void AbandonRegion(SpriteBatch batch) => _lights.AbandonRegion(batch);

    internal void BeginScroll(Vector4 bounds, ThemeCorners corners = default, bool applyRows = true, int scissorDepth = 0) =>
        _lights.BeginScroll(Pixels(bounds), ThemeBoxPaint.Scaled(corners, _factor), applyRows, scissorDepth);

    internal void EndScroll() => _lights.EndScroll();

    internal ThemeBox BeginBox(Vector4 bounds, StyleNumber style, StyleState state, ref ThemeTransition transition,
        bool focus = false, bool window = false, float opacity = 1, Vector4? fill = null) =>
        BeginBox(bounds, style, transition.Advance(state, _snapControls ? 0 : _styles.Look(style, state).Change, _clock), focus, window, opacity, fill);

    internal ThemeBox BeginBox(Vector4 bounds, StyleNumber style, StyleState state, bool focus = false, bool window = false) =>
        BeginBox(bounds, style, ThemeBlend.At(state), focus, window, 1);

    internal ThemeBox BeginBox(Vector4 bounds, StyleNumber style, ThemeBlend blend, bool focus, bool window, float opacity, Vector4? fill = null)
    {
        if (opacity <= 0) return default;
        ref readonly StyleLook from = ref _styles.Look(style, blend.From);
        ref readonly StyleLook to = ref _styles.Look(style, blend.To);
        Vector2 move = Vector2.Lerp(from.Move, to.Move, blend.Share);
        Vector4 box = Pixels(bounds + new Vector4(move, 0, 0));
        Vector4 radii = Vector4.Lerp(ThemeBoxPaint.Scaled(from.Radius, _factor),
            ThemeBoxPaint.Scaled(to.Radius, _factor), blend.Share);
        var drawing = new ThemeBox(box, radii, move, style, blend, focus, window) { Opacity = opacity, Fill = fill };
        if (box.Z > 0 && box.W > 0)
            Back(drawing, from, to);
        return drawing;
    }

    internal void EndBox(in ThemeBox draw, Vector4? scissor = null)
    {
        if (draw.Bounds.Z <= 0 || draw.Bounds.W <= 0) return;
        ref readonly StyleLook from = ref _styles.Look(draw.Style, draw.Blend.From);
        ref readonly StyleLook to = ref _styles.Look(draw.Style, draw.Blend.To);
        Front(draw with { Scissor = scissor }, from, to);
        if (draw.Focus) PaintFocus(draw, scissor);
        _lights.EndBox(_atlas, _pictures, _factor, _clock, _steady);
    }

    internal void EndFocusOverlay(in ThemeBox draw, Vector4? scissor)
    {
        PaintFocus(draw, scissor);
        _lights.EndBox(_atlas, _pictures, _factor, _clock, _steady);
    }

    internal void Flare(in ThemeBox draw, float strength)
    {
        PictureRun(draw, _styles.Look(draw.Style, StyleState.Rest).Light, strength, light: true);
        _lights.EndBox(_atlas, _pictures, _factor, _clock, _steady);
    }

    private void PaintFocus(in ThemeBox draw, Vector4? scissor)
    {
        ref readonly StyleLook focus = ref _styles.Look(draw.Style, StyleState.Focus);
        var overlay = draw with { Radii = ThemeBoxPaint.Scaled(focus.Radius, _factor), Blend = ThemeBlend.At(StyleState.Focus),
            Fill = null, Border = null, Scissor = scissor };
        Back(overlay, focus, focus);
        Front(overlay, focus, focus);
    }

    internal void FocusBox(Vector4 bounds, StyleNumber style, float opacity) =>
        EndBox(BeginBox(bounds, style, ThemeBlend.At(StyleState.Focus), focus: false, window: false, opacity));

    internal void Box(Vector4 bounds, StyleNumber style, StyleState state, bool focus = false, bool window = false) =>
        EndBox(BeginBox(bounds, style, state, focus, window));

    internal void Box(Vector4 bounds, StyleNumber style, StyleState state, ref ThemeTransition transition,
        bool focus = false, bool window = false) =>
        EndBox(BeginBox(bounds, style, state, ref transition, focus, window));

    internal void Content(in ThemeBox draw, IGpuTexture texture, Vector4 bounds, Vector4 uv, bool linear = false,
        Vector4? tint = null)
    {
        ThemeContent content = ContentPaint(_styles, draw);
        if (tint is { } color) content = content with { Tint = (Primitives.Color)((Vector4)content.Tint * color) };
        _pictures.Content(texture, Pixels(bounds + new Vector4(draw.Move, 0, 0)), uv, content, linear);
    }

    internal static ThemeContent ContentPaint(ThemeStyles styles, in ThemeBox draw)
    {
        ThemeContent from = styles.Look(draw.Style, draw.Blend.From).Content;
        ThemeContent to = styles.Look(draw.Style, draw.Blend.To).Content;
        float share = draw.Blend.Share;
        return new ThemeContent(Primitives.Color.FromVector4(ThemeBoxPaint.Tint(from.Tint, to.Tint, share)),
            ThemeBoxPaint.Lerp(from.Grey, to.Grey, share), ThemeBoxPaint.Lerp(from.Bright, to.Bright, share),
            ThemeBoxPaint.Lerp(from.Opacity, to.Opacity, share) * draw.Opacity);
    }

    internal void Bar(Vector4 bounds, StyleNumber fill, StyleNumber front, StyleState state, float value, Vector2 frontSize)
    {
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (value <= 0) return;
        if (value >= 1)
        {
            Box(bounds, fill, state);
            return;
        }

        Vector4 full = Pixels(bounds);
        float cut = ThemePixels.Round(full.Z * value);
        ref readonly StyleLook look = ref _styles.Look(fill, state);
        Vector4 moved = Pixels(bounds + new Vector4(look.Move, 0, 0));
        Vector4 clip = ThemeBarClip.Bounds(moved, full.X + cut, look, _styles.Table, _atlas, _factor);
        _lights.BeginScroll(clip, default, applyRows: true, scissorDepth: 0);
        Box(bounds, fill, state);
        _lights.EndScroll();
        float x = (full.X + cut) / _factor - frontSize.X * 0.5f;
        float y = bounds.Y + (bounds.W - frontSize.Y) * 0.5f;
        Box(new(x, y, frontSize.X, frontSize.Y), front, state);
    }

    private void Back(in ThemeBox draw, in StyleLook from, in StyleLook to)
    {
        float share = draw.Blend.Share;
        ThemeTable table = _styles.Table;
        if (from.Shadow.Count + to.Shadow.Count != 0)
            _paint.Shadows(table, draw.Bounds, draw.Radii, from.Shadow, to.Shadow, Strength(from) * draw.Opacity, Strength(to) * draw.Opacity, share, _factor, inner: false);
        bool target = draw.Blend.Current == draw.Blend.To;
        bool pictured = (target ? to.Picture : from.Picture).Count != 0;
        _fills.Draw(table, draw.Bounds, draw.Radii, from.Fill, to.Fill, share, draw.Opacity, pictured ? null : draw.Fill);
        Pictures(draw, from.Picture, to.Picture, from.PictureMixesWith.Has(draw.Blend.To), fade: false);
    }

    private void Front(in ThemeBox draw, in StyleLook from, in StyleLook to)
    {
        float share = draw.Blend.Share;
        if (from.Inner.Count + to.Inner.Count != 0)
            _paint.Shadows(_styles.Table, draw.Bounds, draw.Radii, from.Inner, to.Inner, draw.Opacity, draw.Opacity, share, _factor, inner: true);
        _paint.Borders(draw.Bounds, draw.Radii, draw.Border ?? from.Border, draw.Border ?? to.Border, share, _factor, draw.Opacity);
        Pictures(draw with { Fill = null }, from.Cover, to.Cover, from.CoverMixesWith.Has(draw.Blend.To), fade: true);
        if (from.Light.Count + to.Light.Count != 0)
            Pictures(draw, from.Light, to.Light, from.LightMixesWith.Has(draw.Blend.To), fade: true, light: true,
                fromStrength: Strength(from), toStrength: Strength(to));
    }

    private void Pictures(in ThemeBox draw, ThemeRun from, ThemeRun to, bool mixes, bool fade, bool light = false,
        float fromStrength = 1, float toStrength = 1)
    {
        if (from.Count + to.Count == 0) return;
        float share = draw.Blend.Share;
        if (from == to && fromStrength == toStrength)
        {
            PictureRun(draw, to, toStrength, light);
            return;
        }
        if (mixes)
        {
            ReadOnlySpan<PlacedPicture> first = _styles.Table.Pictures(from), second = _styles.Table.Pictures(to);
            for (int i = 0; i < first.Length; i++)
            {
                float weightA = (1 - share) * first[i].Opacity * fromStrength;
                float weightB = share * second[i].Opacity * toStrength;
                float opacity = weightA + weightB;
                if (opacity <= 0) continue;
                if (weightA == 0) Picture(draw, second[i], opacity, light);
                else if (weightB == 0) Picture(draw, first[i], opacity, light);
                else Picture(draw, first[i], opacity, light, second[i].Picture, weightB / opacity);
            }
        }
        else if (fade)
        {
            PictureRun(draw, from, (1 - share) * fromStrength, light);
            PictureRun(draw, to, share * toStrength, light);
        }
        else
        {
            bool target = draw.Blend.Current == draw.Blend.To;
            PictureRun(draw, target ? to : from, target ? toStrength : fromStrength, light);
        }
    }

    private void PictureRun(in ThemeBox draw, ThemeRun run, float strength, bool light)
    {
        if (strength <= 0) return;
        foreach (ref readonly PlacedPicture picture in _styles.Table.Pictures(run))
            Picture(draw, picture, picture.Opacity * strength, light);
    }

    private void Picture(in ThemeBox draw, in PlacedPicture picture, float opacity, bool light, int second = -1, float share = 0)
    {
        opacity *= draw.Opacity;
        if (opacity <= 0) return;
        if (light)
            _lights.Add(picture, draw.Bounds, opacity, second, share, draw.Window, draw.Scissor);
        else
            _pictures.Draw(_atlas, picture, draw.Bounds, _factor, _clock, _steady, opacity, 0, second, share, draw.Fill);
    }

    private float Strength(in StyleLook look) => look.Pulse.Strength(_clock, _steady);

    private Vector4 Pixels(Vector4 bounds) => ThemePixels.Bounds(bounds, _factor);
}
