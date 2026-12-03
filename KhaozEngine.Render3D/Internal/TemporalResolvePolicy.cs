using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal
{
    /// <summary>The bundled fused and split passes share Slang preparation and accumulation code.</summary>
    internal enum TemporalResolveEntry
    {
        /// <summary>Prepares the 3x3 inline at display resolution and stores depth at internal resolution.</summary>
        Fused,

        /// <summary>Prepares once per internal texel, then accumulates over the display grid.</summary>
        Split,
    }

    /// <summary>Selects the bundled split passes by default and falls back to the fused passes when the attachment limit requires it.</summary>
    internal static class TemporalResolvePolicy
    {
        /// <summary>The environment variable that forces an entry point for the process.</summary>
        public const string EnvironmentVariable = "KE_TEMPORAL_RESOLVE";

        /// <summary>The entry point <see cref="EnvironmentVariable"/> forced when the process first asked, or
        /// null.</summary>
        public static TemporalResolveEntry? Forced { get; } =
            Parse(Environment.GetEnvironmentVariable(EnvironmentVariable));

        /// <summary><c>fused</c> or <c>split</c> in any case, anything else null.</summary>
        internal static TemporalResolveEntry? Parse(string? value) =>
            string.Equals(value, "fused", StringComparison.OrdinalIgnoreCase) ? TemporalResolveEntry.Fused
            : string.Equals(value, "split", StringComparison.OrdinalIgnoreCase) ? TemporalResolveEntry.Split
            : null;

        /// <summary>The default selected by the measurements in the temporal resolve design.</summary>
        public const TemporalResolveEntry Measured = TemporalResolveEntry.Split;

        /// <summary>The entry point a resolve records: the forced one, else the measured pick.</summary>
        public static TemporalResolveEntry Choose() => Forced ?? Measured;

        /// <summary>The entry point a device can record: the fused one in place of the split where the split's first
        /// pass writes more colour attachments (<see cref="TemporalSplitFormats.FirstPassAttachments"/>) than the
        /// device allows (<see cref="GpuCapabilities.MaxColorAttachments"/>).</summary>
        public static TemporalResolveEntry Supported(TemporalResolveEntry entry, int maxColorAttachments) =>
            entry == TemporalResolveEntry.Split && TemporalSplitFormats.FirstPassAttachments > maxColorAttachments
                ? TemporalResolveEntry.Fused
                : entry;
    }
}
