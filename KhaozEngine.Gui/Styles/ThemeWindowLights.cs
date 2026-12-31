using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal sealed class ThemeWindowLights(CanvasRows rows)
{
    private const uint Snap = CanvasRows.Snap;
    private const int NoClip = -1;
    private const int MaxClipDepth = 32;

    private readonly record struct Window(Vector4 Bounds, int Start, int Clip, bool Front);
    private readonly record struct Clip(Vector4 Bounds, Vector4 Radii, int Parent, int Depth, bool ApplyRows);
    private readonly record struct Light(PlacedPicture Picture, Vector4 Bounds, float Opacity, int Second, float Share, int Clip, bool Window);

    private readonly List<Window> _windows = [];
    private readonly List<Clip> _clips = [];
    private readonly List<Light> _pending = [];
    private int _clip = NoClip;
    private bool _reportedOpenScope;

    internal void BeginFrame()
    {
        if (!_reportedOpenScope && (_windows.Count != 0 || _clip != NoClip))
        {
            Debug.WriteLine("The previous theme frame left a window or clip open.");
            _reportedOpenScope = true;
        }
        _windows.Clear();
        _clips.Clear();
        _pending.Clear();
        _clip = NoClip;
    }

    internal bool FrontWindow => _windows.Count == 0 || _windows[^1].Front;

    internal void BeginWindow(Vector4 bounds, bool front) => _windows.Add(new(bounds, _pending.Count, _clip, front));

    internal void BeginScroll(Vector4 bounds, Vector4 radii, bool applyRows)
    {
        int depth = _clip == NoClip ? 1 : _clips[_clip].Depth + 1;
        if (depth >= MaxClipDepth) throw new InvalidOperationException("The scroll clip limit has been reached.");
        _clips.Add(new(bounds, radii, _clip, depth, applyRows));
        _clip = _clips.Count - 1;
        if (applyRows) rows.BeginClip(bounds, radii, Snap);
    }

    internal void EndScroll()
    {
        if (_clip == NoClip || _windows.Count != 0 && _clip == _windows[^1].Clip)
            throw new InvalidOperationException("There is no scroll area to close in this window.");
        Clip clip = _clips[_clip];
        _clip = clip.Parent;
        if (clip.ApplyRows) rows.EndClip();
    }

    internal void Add(in PlacedPicture picture, Vector4 bounds, float opacity, int second, float share, bool window)
    {
        _pending.Add(new(picture, bounds, opacity, second, share, _clip, window));
    }

    internal void EndBox(ThemeAtlas atlas, ThemePictureDrawing pictures, float factor, double clock, bool steady)
    {
        if (_windows.Count != 0) return;
        foreach (Light light in _pending)
            pictures.Draw(atlas, light.Picture, light.Bounds, factor, clock, steady, light.Opacity, CanvasRows.Additive, light.Second, light.Share);
        _pending.Clear();
    }

    internal void EndWindow(ThemeAtlas atlas, ThemePictureDrawing pictures, float factor, double clock, bool steady)
    {
        if (_windows.Count == 0) throw new InvalidOperationException("There is no window to close.");
        Window window = _windows[^1];
        if (_clip != window.Clip) throw new InvalidOperationException("Close scroll areas before ending the window.");

        Span<int> chain = stackalloc int[MaxClipDepth];
        for (int i = window.Start; i < _pending.Count; i++)
        {
            Light light = _pending[i];
            if (!light.Window) rows.BeginClip(window.Bounds, flags: Snap);
            int count = 0;
            for (int clip = light.Clip; clip != window.Clip; clip = _clips[clip].Parent)
                chain[count++] = clip;
            for (int j = count - 1; j >= 0; j--)
            {
                Clip clip = _clips[chain[j]];
                rows.BeginClip(clip.Bounds, clip.Radii, Snap);
            }
            pictures.Draw(atlas, light.Picture, light.Bounds, factor, clock, steady, light.Opacity, CanvasRows.Additive, light.Second, light.Share);
            for (int j = 0; j < count; j++) rows.EndClip();
            if (!light.Window) rows.EndClip();
        }
        _pending.RemoveRange(window.Start, _pending.Count - window.Start);
        _windows.RemoveAt(_windows.Count - 1);
    }
}
