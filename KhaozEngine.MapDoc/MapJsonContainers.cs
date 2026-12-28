using System;
using System.Numerics;

namespace KhaozEngine.MapDoc;

/// <summary>Counts the objects and lists of a JSON text that a parser accepted or a writer made.</summary>
internal struct MapJsonContainers
{
    bool _inText, _escaped;

    internal long Count { get; private set; }

    internal static long Of(string json)
    {
        var containers = new MapJsonContainers();
        containers.Add(json.AsSpan());
        return containers.Count;
    }

    /// <summary>Adds the next piece of the text. A piece may end inside a string and not inside a comment, which a writer never makes.</summary>
    internal void Add<T>(ReadOnlySpan<T> json) where T : unmanaged, IBinaryInteger<T>
    {
        T quote = T.CreateTruncating('"'), escape = T.CreateTruncating('\\'), comment = T.CreateTruncating('/');
        ReadOnlySpan<T> marks = [quote, comment, T.CreateTruncating('{'), T.CreateTruncating('[')];
        while (!json.IsEmpty)
        {
            if (_escaped)
            {
                _escaped = false;
                json = json[1..];
                continue;
            }
            int at = _inText ? json.IndexOfAny(quote, escape) : json.IndexOfAny(marks);
            if (at < 0) return;
            T mark = json[at];
            json = json[(at + 1)..];
            if (mark == quote) _inText = !_inText;
            else if (mark == escape) _escaped = true;
            else if (mark == comment) json = AfterComment(json);
            else Count++;
        }
    }

    static ReadOnlySpan<T> AfterComment<T>(ReadOnlySpan<T> json) where T : unmanaged, IBinaryInteger<T>
    {
        T star = T.CreateTruncating('*');
        bool block = json[0] == star;
        json = json[1..];
        int end = block ? json.IndexOf([star, T.CreateTruncating('/')]) : json.IndexOfAny(T.CreateTruncating('\r'), T.CreateTruncating('\n'));
        return end < 0 ? default : json[(end + (block ? 2 : 1))..];
    }
}
