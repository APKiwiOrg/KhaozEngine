using System;
using System.IO;
using System.Text;

namespace KhaozEngine.MapDoc;

/// <summary>Reads a map file whole after its length passed a limit.</summary>
internal static class MapFileReader
{
    internal static string Text(string path, long limit, Func<long, MapDocumentException> refusal)
    {
        using FileStream stream = Open(path, limit, refusal);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    internal static byte[] Bytes(string path, long limit, Func<long, MapDocumentException> refusal)
    {
        using FileStream stream = Open(path, limit, refusal);
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>Whether a text has more bytes in UTF-8 than the limit. A UTF-16 unit has at most three, so most need no count.</summary>
    internal static bool IsLonger(string? text, long limit, out long bytes)
    {
        bytes = text?.Length > limit / 3 ? Encoding.UTF8.GetByteCount(text) : 0;
        return bytes > limit;
    }

    static FileStream Open(string path, long limit, Func<long, MapDocumentException> refusal)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!stream.CanSeek || stream.Length <= limit) return stream;
        long length = stream.Length;
        stream.Dispose();
        throw refusal(length);
    }
}
