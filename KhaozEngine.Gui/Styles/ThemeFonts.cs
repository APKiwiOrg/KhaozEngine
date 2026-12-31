using System;
using System.Collections.Generic;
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

    private ThemeFonts(Face[] faces) => _faces = faces;

    internal NativeFont this[int index] => _faces[index].Font;

    internal static ThemeFonts Read(Theme theme, List<ThemeFileStamp> stamps, ThemeFonts? previous)
    {
        var faces = new Face[theme.Fonts.Length];
        int count = 0;
        try
        {
            foreach (ThemeFont font in theme.Fonts)
            {
                ThemeFileStamp stamp = stamps.Find(item => item.File == font.File);
                Face? kept = Find(faces.AsSpan(0, count), stamp) ?? Find(previous?._faces, stamp);
                faces[count] = kept?.Retain() ?? Open(stamp);
                count++;
            }
            return new ThemeFonts(faces);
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
