using System.Globalization;

namespace KhaozEngine.Gui.Styles;

/// <summary>A theme was refused. The members name the rule and the place, the message is for a person.</summary>
internal sealed class ThemeRefusedException : MalformedDataException
{
    private ThemeRefusedException(ThemeRefusal reason, string theme, string? file, ThemeSpot spot, string prose, System.Exception? inner = null)
        : base($"Theme {theme}, {file ?? ThemeLibrary.FileName}{(spot == default ? "" : $", {spot}")}: {prose}", inner)
    {
        Reason = reason;
        Theme = theme;
        File = file ?? ThemeLibrary.FileName;
        Part = spot.Part;
        Name = spot.Name;
        State = spot.State;
        Field = spot.Field;
    }

    internal ThemeRefusal Reason { get; }

    /// <summary>The name of the theme whose file holds the mistake.</summary>
    internal string Theme { get; }

    /// <summary>The refused file, as a path below the folder of the theme.</summary>
    internal string File { get; }

    /// <summary>The part of the theme file.</summary>
    internal string? Part { get; }

    /// <summary>The entry of the part, such as the name of a style.</summary>
    internal string? Name { get; }

    /// <summary>The state of the style.</summary>
    internal string? State { get; }

    /// <summary>The way of keys inside the entry or state.</summary>
    internal string? Field { get; }

    /// <summary>The limit that was passed.</summary>
    internal ThemeLimit? Limit { get; private init; }

    /// <summary>The lowest value that is allowed.</summary>
    internal double? Minimum { get; private init; }

    /// <summary>The highest value that is allowed.</summary>
    internal double? Maximum { get; private init; }

    /// <summary>The number that was found.</summary>
    internal double? Found { get; private init; }

    /// <summary>The name or word that was found, made safe for a log.</summary>
    internal string? Value { get; private init; }

    /// <summary>The line of a JSON mistake, from 1.</summary>
    internal long? Line { get; private init; }

    /// <summary>The byte in the line of a JSON mistake, from 1.</summary>
    internal long? Column { get; private init; }

    internal static ThemeRefusedException At(ThemePlace place, ThemeRefusal reason, string prose) =>
        new(reason, place.Theme, null, place.Spot(), prose);

    internal static ThemeRefusedException Named(ThemePlace place, ThemeRefusal reason, string value, string prose)
    {
        string shown = ThemeNames.Shown(value);
        return new(reason, place.Theme, null, place.Spot(), $"\"{shown}\" {prose}") { Value = shown };
    }

    internal static ThemeRefusedException Past(ThemePlace place, ThemeLimit limit, double found, string? file = null)
    {
        int maximum = ThemeLimits.Maximum(limit);
        return new(ThemeRefusal.LimitPassed, place.Theme, file, place.Spot(), $"{Number(found)} passes the limit {limit} of {maximum}.")
        { Limit = limit, Maximum = maximum, Found = found };
    }

    internal static ThemeRefusedException Outside(ThemePlace place, ThemeRefusal reason, double minimum, double maximum, double found, string? alias = null) =>
        new(reason, place.Theme, null, place.Spot(), $"{(alias is null ? "" : $"${alias} is {Number(found)}, and ")}{Number(found)} is not between {Number(minimum)} and {Number(maximum)}.")
        { Minimum = minimum, Maximum = maximum, Found = found };

    internal static ThemeRefusedException OfFile(ThemePlace place, ThemeRefusal reason, string file, string prose, System.Exception? inner = null) =>
        new(reason, place.Theme, file, place.Spot(), prose, inner);

    internal static ThemeRefusedException OfJson(ThemePlace place, long line, long column) =>
        new(ThemeRefusal.JsonForm, place.Theme, null, default, $"line {line}, byte {column} is not JSON.") { Line = line, Column = column };

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
