using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal sealed class ThemeWindowLights(CanvasRows rows)
{
    private const uint Snap = CanvasRows.Snap;
    private const int NoClip = -1;
    private const int MaxClipDepth = 32;

    private readonly record struct Window(Vector4 Bounds, int Start, int Clip, bool Front, int ScissorDepth);
    private readonly record struct Clip(Vector4 Bounds, Vector4 Radii, int Parent, int Depth, bool ApplyRows, int ScissorDepth);
    private readonly record struct Light(PlacedPicture Picture, Vector4 Bounds, float Opacity, int Second, float Share,
        int Clip, bool Window, Vector4? Scissor);

    private readonly List<Window> _windows = [];
    private readonly List<Clip> _clips = [];
    private readonly List<Light> _pending = [];
    private int _clip = NoClip;

    internal bool BeginFrame()
    {
        bool leftOpen = _windows.Count != 0 || _clip != NoClip;
        _windows.Clear();
        _clips.Clear();
        _pending.Clear();
        _clip = NoClip;
        return leftOpen;
    }

    internal bool FrontWindow => _windows.Count == 0 || _windows[^1].Front;

    internal void BeginWindow(Vector4 bounds, bool front, int scissorDepth) =>
        _windows.Add(new(bounds, _pending.Count, _clip, front, scissorDepth));

    internal void BeginScroll(Vector4 bounds, Vector4 radii, bool applyRows, int scissorDepth)
    {
        int depth = _clip == NoClip ? 1 : _clips[_clip].Depth + 1;
        if (depth >= MaxClipDepth) throw new InvalidOperationException("The scroll clip limit has been reached.");
        _clips.Add(new(bounds, radii, _clip, depth, applyRows, scissorDepth));
        _clip = _clips.Count - 1;
        if (applyRows) rows.BeginClip(bounds, radii, Snap);
    }

    private int WindowClip => _windows.Count == 0 ? NoClip : _windows[^1].Clip;

    internal void EndScroll()
    {
        if (_clip != WindowClip && _clips[_clip].ApplyRows) PopClip();
    }

    private Clip PopClip()
    {
        Clip clip = _clips[_clip];
        _clip = clip.Parent;
        if (clip.ApplyRows) rows.EndClip();
        return clip;
    }

    internal bool EndRegion(SpriteBatch batch)
    {
        for (int index = _clip; index != WindowClip; index = _clips[index].Parent)
        {
            if (_clips[index].ApplyRows) continue;
            if (index != _clip) Report(batch);
            while (_clip != index) PopClip();
            RestoreScissor(batch, PopClip().ScissorDepth);
            return true;
        }
        Report(batch);
        return false;
    }

    internal void AbandonRegion(SpriteBatch batch)
    {
        try { EndRegion(batch); }
        catch (Exception) { }
    }

    internal void Add(in PlacedPicture picture, Vector4 bounds, float opacity, int second, float share, bool window, Vector4? scissor) =>
        _pending.Add(new(picture, bounds, opacity, second, share, _clip, window, scissor));

    internal void EndBox(ThemeAtlas atlas, ThemePictureDrawing pictures, float factor, double clock, bool steady)
    {
        if (_windows.Count != 0) return;
        foreach (Light light in _pending)
            pictures.Draw(atlas, light.Picture, light.Bounds, factor, clock, steady, light.Opacity, CanvasRows.Additive, light.Second, light.Share);
        _pending.Clear();
    }

    internal void EndWindow(ThemeAtlas atlas, ThemePictureDrawing pictures, float factor, double clock, bool steady,
        SpriteBatch? batch, Matrix3x2 transform)
    {
        if (_windows.Count == 0)
        {
            Report(batch);
            return;
        }

        Window window = _windows[^1];
        try
        {
            Unwind(window, batch);
            DrawWindow(window, atlas, pictures, factor, clock, steady, transform);
        }
        finally { RemoveWindow(window); }
    }

    internal void AbandonWindow(SpriteBatch batch)
    {
        if (_windows.Count == 0) return;
        Window window = _windows[^1];
        try { Unwind(window, batch); }
        catch (Exception) { }
        finally { RemoveWindow(window); }
    }

    private void Unwind(Window window, SpriteBatch? batch)
    {
        try
        {
            if (_clip != window.Clip || batch is not null && batch.ScissorDepth != window.ScissorDepth) Report(batch);
            while (_clip != window.Clip) PopClip();
        }
        finally
        {
            if (batch is not null) RestoreScissor(batch, window.ScissorDepth);
        }
    }

    private void RemoveWindow(Window window)
    {
        _clip = window.Clip;
        _pending.RemoveRange(window.Start, _pending.Count - window.Start);
        _windows.RemoveAt(_windows.Count - 1);
    }

    private void DrawWindow(Window window, ThemeAtlas atlas, ThemePictureDrawing pictures, float factor,
        double clock, bool steady, Matrix3x2 transform)
    {
        Span<int> chain = stackalloc int[MaxClipDepth];
        for (int i = window.Start; i < _pending.Count; i++)
        {
            Light light = _pending[i];
            bool mapped = false;
            if (light.Scissor is { } device)
            {
                Matrix3x2 inverse = default;
                mapped = TryMapDeviceScissor(transform, out inverse);
                if (mapped) rows.BeginTransform(inverse);
                rows.BeginClip(device);
                if (mapped) rows.BeginTransform(transform);
            }
            if (!light.Window) rows.BeginClip(window.Bounds, flags: Snap);
            int count = 0;
            for (int clip = light.Clip; clip != window.Clip; clip = _clips[clip].Parent)
                if (_clips[clip].ApplyRows) chain[count++] = clip;
            for (int j = count - 1; j >= 0; j--)
            {
                Clip clip = _clips[chain[j]];
                rows.BeginClip(clip.Bounds, clip.Radii, Snap);
            }
            pictures.Draw(atlas, light.Picture, light.Bounds, factor, clock, steady, light.Opacity, CanvasRows.Additive, light.Second, light.Share);
            for (int j = 0; j < count; j++) rows.EndClip();
            if (!light.Window) rows.EndClip();
            if (light.Scissor.HasValue)
            {
                if (mapped) rows.EndTransform();
                rows.EndClip();
                if (mapped) rows.EndTransform();
            }
        }
    }

    internal static bool TryMapDeviceScissor(Matrix3x2 transform, out Matrix3x2 inverse)
    {
        inverse = default;
        return !transform.IsIdentity && Matrix3x2.Invert(transform, out inverse);
    }

    private static void RestoreScissor(SpriteBatch batch, int depth)
    {
        batch.RestoreScissorDepth(depth);
        batch.OpenCanvas(out _);
    }

    private static void Report(SpriteBatch? batch) =>
        (batch?.FrameTheme as WindowTheme)?.ReportScope();
}
