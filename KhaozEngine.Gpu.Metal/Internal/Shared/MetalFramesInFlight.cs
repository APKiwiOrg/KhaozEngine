using System;
using System.Globalization;

namespace KhaozEngine.Gpu.Metal.Internal
{
    /// <summary>KE_METAL_FRAMES_IN_FLIGHT, the one depth this backend pipelines at. It counts recordings, not frames.</summary>
    internal static partial class MetalFramesInFlight
    {
        /// <summary>The env var, following the engine's <c>KE_</c> convention. A whole number of frames,
        /// whitespace trimmed. Unset, empty, unparseable or out of range leaves <see cref="Default"/>.</summary>
        internal const string EnvVarName = "KE_METAL_FRAMES_IN_FLIGHT";

        /// <summary>Three, which is the number section 9.2 fixes and MM4 is the bet on.</summary>
        internal const int Default = 3;

        /// <summary>One, which pipelines nothing and is legal headless. No command list here owns a pool that would need two.</summary>
        internal const int Minimum = 1;

        /// <summary>The ceiling. Nothing about the ring breaks above it, and a value this large already means the
        /// caller mistyped something rather than chose it: sixteen frames of latency is far past anything a
        /// renderer can use, and sixteen times the uniform memory is not free.</summary>
        internal const int Maximum = 16;

        /// <summary>The supported CAMetalLayer drawable counts also bound the presenting device's ring.</summary>
        internal const int WindowedMinimum = 2;
        internal const int WindowedMaximum = 3;

        /// <summary>
        /// How many frames <paramref name="envValue"/> asks for. A non-blank value that does not parse, or that
        /// parses outside the device's range (2 to 3 presenting, 1 to 16 headless), comes back through
        /// <paramref name="unrecognizedValue"/> verbatim so the caller can WARN, and <see cref="Default"/> is
        /// used.
        /// <para>
        /// The unrecognized case is worth the branch because this variable exists to settle a MEASUREMENT: a
        /// mistyped value that silently left three frames in place would produce a capture that reads as evidence
        /// about four and was taken on three.
        /// </para>
        /// </summary>
        internal static int Resolve(string? envValue, out string? unrecognizedValue, bool presenting = false)
        {
            unrecognizedValue = null;
            if (string.IsNullOrWhiteSpace(envValue)) return Default;

            if (!int.TryParse(envValue.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int frames)
                || !IsSupported(frames, presenting))
            {
                unrecognizedValue = envValue;
                return Default;
            }

            return frames;
        }

        /// <summary>Explicit settings take priority over the environment and are refused rather than defaulted.
        /// Settings are internal plain parameters, with their name and rejected value carried by the exception.</summary>
        internal static int ResolveForDevice(int? framesInFlight, string? envValue, bool presenting,
            out string? unrecognizedValue)
        {
            unrecognizedValue = null;
            return framesInFlight is { } configured
                ? RequireSupported(configured, presenting, nameof(MetalHeadlessDiagnosticSettings.FramesInFlight))
                : Resolve(envValue, out unrecognizedValue, presenting);
        }

        /// <summary>Validate a programmatic depth before it sizes a ring or reaches layer configuration.</summary>
        internal static int RequireSupported(int framesInFlight, bool presenting, string parameterName)
        {
            if (!IsSupported(framesInFlight, presenting))
                throw new ArgumentOutOfRangeException(parameterName, framesInFlight,
                    presenting
                        ? $"A presenting Metal device requires {WindowedMinimum} to {WindowedMaximum} frames in flight, matching CAMetalLayer's drawable count."
                        : $"A headless Metal device requires {Minimum} to {Maximum} frames in flight.");
            return framesInFlight;
        }

        static bool IsSupported(int framesInFlight, bool presenting)
            => presenting
                ? framesInFlight is >= WindowedMinimum and <= WindowedMaximum
                : framesInFlight is >= Minimum and <= Maximum;

        /// <summary>The same decision read from the live environment. The one impure member here.</summary>
        internal static int FromEnvironment(out string? unrecognizedValue, bool presenting = false,
            int? framesInFlight = null)
            => ResolveForDevice(framesInFlight,
                framesInFlight.HasValue ? null : Environment.GetEnvironmentVariable(EnvVarName),
                presenting, out unrecognizedValue);

        /// <summary>The WARN body for a value that was set and understood as nothing.</summary>
        internal static string UnrecognizedWarning(string value, bool presenting = false)
            => presenting
                ? $"{EnvVarName}='{value}' is not a whole number of frames in the supported windowed range "
                    + $"{WindowedMinimum} to {WindowedMaximum}. The native Metal backend keeps {Default} frames "
                    + "in flight, which is the default, so the uniform ring and CAMetalLayer drawable count match."
                : $"{EnvVarName}='{value}' is not a whole number of frames between {Minimum} and {Maximum}. The "
                + $"native Metal backend keeps {Default} frames in flight, which is the default. The floor is "
                + $"{Minimum} rather than the Vulkan backend's 2 because nothing here is allocated per frame in "
                + "flight except uniform ring segments: this backend has no command-buffer pool to advance onto.";

        /// <summary>
        /// The INFO line naming what depth this run got, so a capture proves the number its backpressure counter
        /// was measured against rather than resting on the tester believing they set the variable. MM4's exit
        /// criterion is a count taken at a specific depth, so the two belong in one session log.
        /// <para>
        /// IT SAYS WHAT IS TRUE TODAY, AND AS OF ROW 15 THAT IS ALL THREE CONSUMERS
        /// (https://github.com/APKiwiOrg/KhaozEngine/issues/581). The uniform ring's segments and each list's
        /// staging arena slots rotate at a command list's <c>Begin</c>, and a windowed device's
        /// <c>maximumDrawableCount</c> is set to the same number, so the depth of the drawable queue and the depth
        /// of the uniform ring are one figure (M-W4). The drawable half is the only one a HEADLESS run does not
        /// spend, which the line says rather than leaving a reader to infer. This matters more here than anywhere
        /// else this backend logs: it is the line MM4's measurement is read out of, and a session log a
        /// measurement rests on cannot be the place a claim runs ahead of the code.
        /// </para>
        /// <para>
        /// AND IT SAYS RECORDINGS, not frames, for the reason the class note gives: both things this number sizes
        /// rotate at a command list's <c>Begin</c>, and a frame opens several of those. A reader taking the line
        /// as frames of headroom would read a depth of three as three frames on a frame loop where it is one.
        /// </para>
        /// </summary>
        internal static string ActiveDescription(int framesInFlight)
            => framesInFlight == Default
                ? $"The native Metal backend resolved {Default} frames in flight, the default, which is "
                    + $"{Default} RECORDINGS of headroom rather than {Default} frames: it sizes every uniform "
                    + "buffer's ring segments and each command list's staging arena slots, both of which rotate "
                    + "at a command list's Begin, and a windowed device's CAMetalLayer maximumDrawableCount, and "
                    + "nothing else ever, because there is no command-buffer pool on this backend. A frame that "
                    + "opens several command lists spends several of these. Set "
                    + $"{EnvVarName}=<n> to change it, which is the MM4 lever."
                : $"The native Metal backend resolved {framesInFlight} frames in flight (from "
                    + $"{EnvVarName}={framesInFlight}) rather than the default {Default}. Every uniform buffer's "
                    + "ring and every command list's staging arena were built at that depth, and a windowed "
                    + "device's CAMetalLayer maximumDrawableCount with them, so a backpressure reading from this "
                    + $"run describes {framesInFlight} RECORDINGS of headroom rather than the default, and a "
                    + "frame that opens several command lists spends several of them.";
    }
}
