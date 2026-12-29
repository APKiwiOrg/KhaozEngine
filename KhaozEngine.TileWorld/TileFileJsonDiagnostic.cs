using System.IO;
using System.Text;
using System.Text.Json;

namespace KhaozEngine.TileWorld;

internal static class TileFileJsonDiagnostic
{
    internal static JsonException? SyntaxError(byte[] bytes, bool decodeText)
    {
        if (decodeText)
        {
            using var reader = new StreamReader(new MemoryStream(bytes, writable: false));
            bytes = Encoding.UTF8.GetBytes(reader.ReadToEnd());
        }

        try
        {
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            while (reader.Read()) { }
            return null;
        }
        catch (JsonException error)
        {
            return error;
        }
    }
}
