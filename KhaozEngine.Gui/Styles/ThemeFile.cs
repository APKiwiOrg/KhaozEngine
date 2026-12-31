using System;
using System.IO;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui.Styles;

/// <summary>One file of a theme. Every opening checks the way to it again.</summary>
internal sealed class ThemeFile
{
    private readonly string? _root;
    private readonly ThemeLimit _limit;
    private readonly ThemePlace _place;

    internal ThemeFile(string? root, string path, ThemeLimit limit, ThemePlace place)
    {
        _root = root;
        _limit = limit;
        _place = place;
        RelativePath = path;
    }

    /// <summary>The path below the folder of the theme, with forward slashes.</summary>
    internal string RelativePath { get; }
    internal bool Embedded => _root is null;

    internal bool HasSamePath(ThemeFile other) => _root == other._root && RelativePath == other.RelativePath;

    internal ThemeRefusedException Refused(ThemeRefusal reason, string prose, Exception? inner = null) =>
        ThemeRefusedException.OfFile(_place, reason, RelativePath, prose, inner);

    internal ThemeFileStamp Stamp()
    {
        if (Embedded) return new(this, DefaultFont.Bytes.Length, default);
        try
        {
            var info = new FileInfo(CheckWay());
            return new(this, info.Length, info.LastWriteTimeUtc);
        }
        catch (Exception error) when (ThemeFolder.IsRefusedBySystem(error))
        {
            throw ThemeFolder.Unreadable(error, RelativePath, _place);
        }
    }

    internal ThemeFileStamp RefusedStamp(ThemeRefusal reason)
    {
        try
        {
            return Stamp() with { Refusal = reason };
        }
        catch (ThemeRefusedException)
        {
            return new(this, 0, default, reason);
        }
    }

    internal bool IsCurrent(ThemeFileStamp previous)
    {
        try
        {
            if (previous.Refusal is not null)
                _ = new ThemeFolder(_place.Theme, _root).Find(RelativePath, _limit, _place);
            return Stamp() == previous;
        }
        catch (ThemeRefusedException error)
        {
            return RefusedStamp(error.Reason) == previous;
        }
    }

    /// <summary>Opens the file for reading. Its length is within the limit of its kind.</summary>
    internal FileStream Open()
    {
        FileStream? stream = null;
        try
        {
            string path = CheckWay();
            // A pipe has no length and would hold the opening until somebody writes.
            CheckLength(new FileInfo(path).Length, _limit, RelativePath, _place);
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            // The second look leaves only a swap during the opening. That is accepted, for a link and for a pipe,
            // because a program that can swap files here already has the rights of the player.
            CheckWay();
            CheckLength(stream.Length, _limit, RelativePath, _place);
            return stream;
        }
        catch (Exception error)
        {
            stream?.Dispose();
            if (ThemeFolder.IsRefusedBySystem(error)) throw ThemeFolder.Unreadable(error, RelativePath, _place);
            throw;
        }
    }

    /// <summary>Reads up to the length that the file has when it is opened.</summary>
    internal byte[] ReadAll()
    {
        if (Embedded) return DefaultFont.Bytes;
        using FileStream stream = Open();
        byte[] bytes = new byte[stream.Length];
        int read = Read(stream, bytes);
        return read == bytes.Length ? bytes : bytes[..read];
    }

    /// <summary>Reads the first bytes, fewer when the file is shorter.</summary>
    internal int ReadStart(Span<byte> start)
    {
        using FileStream stream = Open();
        return Read(stream, start);
    }

    internal static void CheckLength(long length, ThemeLimit limit, string path, ThemePlace place)
    {
        if (length == 0) throw ThemeRefusedException.OfFile(place, ThemeRefusal.FileEmpty, path, "this file is empty.");
        if (length > ThemeLimits.Maximum(limit)) throw ThemeRefusedException.Past(place, limit, length, path);
    }

    private int Read(FileStream stream, Span<byte> bytes)
    {
        try
        {
            return stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        }
        catch (Exception error) when (ThemeFolder.IsRefusedBySystem(error))
        {
            throw ThemeFolder.Unreadable(error, RelativePath, _place);
        }
    }

    private string CheckWay()
    {
        string path = _root!;
        foreach (string part in RelativePath.Split('/'))
        {
            path = Path.Combine(path, part);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw ThemeFolder.Link(RelativePath, _place);
        }
        return path;
    }
}

internal readonly record struct ThemeFileStamp(ThemeFile File, long Length, DateTime LastWrite, ThemeRefusal? Refusal = null)
{
    internal bool IsCurrent() => File.IsCurrent(this);
}
