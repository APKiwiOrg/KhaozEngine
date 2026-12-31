using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal sealed class ThemeFonts : IDisposable
{
    private sealed class Face(ThemeFileStamp stamp, NativeFont font)
    {
        private int _owners = 1;

        internal ThemeFileStamp Stamp { get; } = stamp;
        internal NativeFont Font { get; } = font;

        internal Face Retain()
        {
            Interlocked.Increment(ref _owners);
            return this;
        }

        internal void Release()
        {
            if (Interlocked.Decrement(ref _owners) == 0) Font.Dispose();
        }
    }

    private readonly Face[] _faces;
    private int _owners = 1;

    private readonly Dictionary<int, Vector2> _iconCentres = [];

    private ThemeFonts(Face[] faces, Theme theme)
    {
        _faces = faces;
        if (theme.IconFont < 0) return;
        NativeFont face = faces[theme.IconFont].Font;
        IconAscent = face.VerticalMetrics(1).X;
        foreach (RawIcon icon in theme.Icons)
        {
            if (_iconCentres.ContainsKey(icon.Letter)) continue;
            Vector4 bounds = face.GlyphBounds(icon.Letter);
            if (bounds.Z <= bounds.X || bounds.W <= bounds.Y)
                throw ThemeRefusedException.OfFile(icon.Place, ThemeRefusal.IconGlyphMissing,
                    theme.Fonts[theme.IconFont].File.RelativePath, "the icon font has no outline for this letter.");
            _iconCentres.Add(icon.Letter, new((bounds.X + bounds.Z) * 0.5f, (bounds.Y + bounds.W) * 0.5f));
        }
    }

    internal NativeFont this[int index] => _faces[index].Font;
    internal float IconAscent { get; }
    internal Vector2 IconCentre(int letter) => _iconCentres[letter];

    internal static ThemeFonts Read(Theme theme, List<ThemeFileStamp> stamps, ThemeFonts? previous)
    {
        var faces = new Face[theme.Fonts.Length];
        int count = 0;
        try
        {
            foreach (ThemeFont font in theme.Fonts)
            {
                ThemeFileStamp stamp = font.File.Embedded ? font.File.Stamp() : stamps.Find(item => item.File == font.File);
                Face? kept = Find(faces.AsSpan(0, count), stamp) ?? Find(previous?._faces, stamp);
                faces[count] = kept?.Retain() ?? Open(stamp);
                count++;
            }
            return new ThemeFonts(faces, theme);
        }
        catch
        {
            foreach (Face face in faces.AsSpan(0, count)) face.Release();
            throw;
        }
    }

    internal ThemeFonts Retain()
    {
        Interlocked.Increment(ref _owners);
        return this;
    }

    public void Dispose()
    {
        if (Interlocked.Decrement(ref _owners) != 0) return;
        foreach (Face face in _faces) face.Release();
    }

    private static Face? Find(ReadOnlySpan<Face> faces, ThemeFileStamp wanted)
    {
        foreach (Face face in faces)
            if (face.Stamp.Length == wanted.Length && face.Stamp.LastWrite == wanted.LastWrite &&
                face.Stamp.File.HasSamePath(wanted.File))
                return face;
        return null;
    }

    private static Face Open(ThemeFileStamp stamp)
    {
        ThemeFile file = stamp.File;
        try
        {
            return new Face(stamp, new NativeFont(file.ReadAll()));
        }
        catch (NativeFontException error)
        {
            throw file.Refused(ThemeRefusal.FontDecode, "the font could not be opened.", error);
        }
    }
}
