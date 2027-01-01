using System;
using System.Numerics;

namespace KhaozEngine.TileWorld;

/// <summary>Reads catalog colours, and names the default brightness jitter of the ground mesh.</summary>
public static class TileColors
{
    /// <summary>The default jitter amplitude, plus or minus 4 percent of the material colour.</summary>
    public const float DefaultJitterAmplitude = 0.04f;

    /// <summary>Parses <c>#rrggbb</c> or <c>#rrggbbaa</c> into 0..1 RGBA, alpha 1 when the string omits it.</summary>
    /// <exception cref="TileWorldException">The string is null, or is not one of those two forms. A null is bad
    /// content like any other malformed colour (a catalog material whose colour was written as JSON null), so it
    /// fails the same way rather than as an argument error. Inspect <see cref="TileWorldException.Reason"/>
    /// for <see cref="TileWorldRefusal.ColourNull"/>, <see cref="TileWorldRefusal.ColourShapeInvalid"/> or
    /// <see cref="TileWorldRefusal.ColourDigitInvalid"/>. Malformed strings carry
    /// <see cref="TileWorldException.ColourText"/>, and a bad digit also carries
    /// <see cref="TileWorldException.CharacterIndex"/> and <see cref="TileWorldException.Character"/>.
    /// Null colours carry no identifiers.</exception>
    public static Vector4 Parse(string? hex)
    {
        if (hex is null)
            throw new TileWorldException(TileWorldRefusal.ColourNull,
                "a null colour is not a colour: expected #rrggbb or #rrggbbaa");
        if ((hex.Length != 7 && hex.Length != 9) || hex[0] != '#')
            throw new TileWorldException(TileWorldRefusal.ColourShapeInvalid,
                $"'{hex}' is not a colour: expected #rrggbb or #rrggbbaa")
            { ColourText = hex };

        int channels = (hex.Length - 1) / 2;
        Span<float> rgba = stackalloc float[4] { 0f, 0f, 0f, 1f };
        for (int i = 0; i < channels; i++)
            rgba[i] = ((Nibble(hex, 1 + i * 2) << 4) | Nibble(hex, 2 + i * 2)) / 255f;
        return new Vector4(rgba[0], rgba[1], rgba[2], rgba[3]);
    }

    /// <summary>Parses the material's authored colour.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="material"/> is null.</exception>
    /// <exception cref="TileWorldException">Its colour is null or malformed, see <see cref="Parse(string)"/>.</exception>
    public static Vector4 Parse(GroundMaterial material)
    {
        ArgumentNullException.ThrowIfNull(material);
        return Parse(material.Color);
    }

    static int Nibble(string hex, int index)
    {
        char c = hex[index];
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        throw new TileWorldException(TileWorldRefusal.ColourDigitInvalid,
            $"'{hex}' is not a colour: '{c}' is not a hex digit")
        { ColourText = hex, CharacterIndex = index, Character = c };
    }
}
