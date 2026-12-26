using System;
using System.Globalization;

namespace KhaozEngine.Windowing
{
    /// <summary>Whether a new window takes the input focus when it is created visible, and when it is shown later.</summary>
    public readonly record struct WindowCreationHints(bool Focused, bool FocusOnShow);

    /// <summary>The monitor and focus for a new window, whether KE_WINDOW_MONITOR chose the monitor, and the environment values that name nothing.</summary>
    public readonly record struct LaunchPlacement(
        InitialMonitor Monitor,
        WindowCreationHints Hints,
        bool PlacementOverridden,
        string? UnrecognizedMonitorValue = null,
        string? UnrecognizedFocusValue = null);

    /// <summary>Resolves the launch options and their KE_WINDOW_MONITOR and KE_WINDOW_FOCUS overrides, without a window.</summary>
    public static class WindowLaunch
    {
        /// <summary>The dev override for which monitor the window launches on: <c>rightmost</c>, <c>leftmost</c>,
        /// <c>primary</c>, or a monitor index.</summary>
        public const string MonitorVar = "KE_WINDOW_MONITOR";

        /// <summary>The dev override for launch focus: <c>0</c> (also <c>false</c> / <c>no</c> / <c>off</c>) creates
        /// the window without keyboard focus.</summary>
        public const string FocusVar = "KE_WINDOW_FOCUS";

        /// <summary>The focus hints for a launch with or without focus.</summary>
        public static WindowCreationHints HintsFor(bool focusOnLaunch) => new(focusOnLaunch, focusOnLaunch);

        /// <summary>
        /// Resolve the launch placement from the consumer's options and the two environment values (pass the raw
        /// strings, null when unset). Pure: <see cref="FromEnvironment"/> is the impure wrapper.
        /// </summary>
        public static LaunchPlacement Resolve(InitialMonitor option, bool focusOnLaunch,
            string? monitorEnv, string? focusEnv)
        {
            bool overridden = TryParseMonitor(monitorEnv, out InitialMonitor envMonitor, out string? badMonitor);
            bool focus = TryParseFocus(focusEnv, out bool envFocus, out string? badFocus) ? envFocus : focusOnLaunch;
            return new LaunchPlacement(overridden ? envMonitor : option, HintsFor(focus), overridden,
                badMonitor, badFocus);
        }

        /// <summary>The same decision read from the live environment. The one impure member here.</summary>
        public static LaunchPlacement FromEnvironment(InitialMonitor option, bool focusOnLaunch)
            => Resolve(option, focusOnLaunch,
                Environment.GetEnvironmentVariable(MonitorVar),
                Environment.GetEnvironmentVariable(FocusVar));

        /// <summary>
        /// Parse a <see cref="MonitorVar"/> value: <c>rightmost</c>, <c>leftmost</c>, <c>primary</c> (case and
        /// surrounding whitespace insensitive), or a non-negative integer index. Returns false for an unset, blank or
        /// unrecognized value, and a non-blank unrecognized one comes back through
        /// <paramref name="unrecognizedValue"/> verbatim (original case) so the caller can warn.
        /// </summary>
        public static bool TryParseMonitor(string? value, out InitialMonitor monitor, out string? unrecognizedValue)
        {
            monitor = InitialMonitor.Saved;
            unrecognizedValue = null;
            if (string.IsNullOrWhiteSpace(value)) return false;

            string token = value.Trim();
            switch (token.ToLowerInvariant())
            {
                case "rightmost": monitor = InitialMonitor.Rightmost; return true;
                case "leftmost": monitor = InitialMonitor.Leftmost; return true;
                case "primary": monitor = InitialMonitor.Primary; return true;
            }

            if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) && index >= 0)
            {
                monitor = InitialMonitor.At(index);
                return true;
            }

            unrecognizedValue = value;
            return false;
        }

        /// <summary>
        /// Parse a <see cref="FocusVar"/> value: <c>1</c> / <c>true</c> / <c>yes</c> / <c>on</c> for focus, <c>0</c> /
        /// <c>false</c> / <c>no</c> / <c>off</c> for no focus. Returns false for an unset, blank or unrecognized
        /// value (the caller keeps its own default), and a non-blank unrecognized one comes back through
        /// <paramref name="unrecognizedValue"/> verbatim.
        /// </summary>
        public static bool TryParseFocus(string? value, out bool focus, out string? unrecognizedValue)
        {
            focus = true;
            unrecognizedValue = null;
            if (string.IsNullOrWhiteSpace(value)) return false;

            switch (value.Trim().ToLowerInvariant())
            {
                case "1":
                case "true":
                case "yes":
                case "on":
                    focus = true;
                    return true;
                case "0":
                case "false":
                case "no":
                case "off":
                    focus = false;
                    return true;
                default:
                    unrecognizedValue = value;
                    return false;
            }
        }

        /// <summary>The WARN body for a <see cref="MonitorVar"/> value that was set and understood as nothing. Names
        /// what was typed and what would have worked.</summary>
        public static string UnrecognizedMonitorWarning(string value)
            => $"{MonitorVar}='{value}' is not a recognized monitor (rightmost, leftmost, primary, or a monitor "
                + "index from 0). Leaving the launch placement to the game.";

        /// <summary>The WARN body for a <see cref="FocusVar"/> value that was set and understood as nothing.</summary>
        public static string UnrecognizedFocusWarning(string value)
            => $"{FocusVar}='{value}' is not a recognized on/off value (1/true/yes/on, 0/false/no/off). Leaving "
                + "launch focus at the game's own setting.";
    }
}
