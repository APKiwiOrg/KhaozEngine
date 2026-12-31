using System;
using System.Text.Json;
using System.Text.Unicode;

namespace KhaozEngine.Gui.Styles;

/// <summary>Turns the bytes of a theme file into JSON whose depth and texts are checked.</summary>
internal static class ThemeJson
{
    private static ReadOnlySpan<byte> ByteOrderMark => [0xEF, 0xBB, 0xBF];

    internal static JsonDocument Parse(ReadOnlyMemory<byte> utf8, ThemePlace place)
    {
        if (utf8.Span.StartsWith(ByteOrderMark)) utf8 = utf8[ByteOrderMark.Length..];
        if (!Utf8.IsValid(utf8.Span)) throw InvalidText(place);
        try
        {
            CheckDepthAndTexts(utf8.Span, place);
            return JsonDocument.Parse(utf8, new JsonDocumentOptions { MaxDepth = ThemeLimits.JsonDepth });
        }
        catch (JsonException error)
        {
            throw ThemeRefusedException.OfJson(place, (error.LineNumber ?? 0) + 1, (error.BytePositionInLine ?? 0) + 1);
        }
    }

    private static void CheckDepthAndTexts(ReadOnlySpan<byte> utf8, ThemePlace place)
    {
        // One level more than the limit, so that the reader hands over the first level that is too deep.
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = ThemeLimits.JsonDepth + 1 });
        while (reader.Read())
        {
            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray && reader.CurrentDepth >= ThemeLimits.JsonDepth)
                throw ThemeRefusedException.Past(place, ThemeLimit.JsonDepth, reader.CurrentDepth + 1);
            if (reader.ValueIsEscaped) CheckEscapes(ref reader, place);
        }
    }

    private static void CheckEscapes(ref Utf8JsonReader reader, ThemePlace place)
    {
        try
        {
            _ = reader.GetString();
        }
        catch (InvalidOperationException)
        {
            // Half of a surrogate pair is valid JSON and no valid text.
            throw InvalidText(place);
        }
    }

    private static ThemeRefusedException InvalidText(ThemePlace place) =>
        ThemeRefusedException.At(place, ThemeRefusal.TextInvalid, "a text is not valid Unicode.");
}
