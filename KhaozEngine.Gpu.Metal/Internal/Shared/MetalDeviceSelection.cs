using System;
using System.Globalization;

namespace KhaozEngine.Gpu.Metal.Internal
{
    /// <summary>What <c>KE_METAL_DEVICE</c> was understood to be asking for (decision M-N1).</summary>
    internal enum MetalDeviceRequestKind
    {
        /// <summary>Unset or blank: <c>MTLCreateSystemDefaultDevice()</c>, which is what the incumbent did and
        /// what keeps <c>GpuCapabilities.DeviceName</c> parity satisfiable by construction. On this path the
        /// machine is never enumerated at all.</summary>
        Default = 0,

        /// <summary>A zero-based index into <c>MTLCopyAllDevices()</c>.</summary>
        Index = 1,

        /// <summary>A case-insensitive substring of a device name.</summary>
        NameSubstring = 2,

        /// <summary>The first device that is NOT low-power. Metal has no discrete flag, so this is the negation
        /// of the one flag it does have.</summary>
        Discrete = 3,

        /// <summary>The first low-power device. On a dual-GPU Intel Mac that is the integrated GPU.</summary>
        Integrated = 4,

        /// <summary>The first low-power device, asked for by the name Metal itself uses. The same predicate as
        /// <see cref="Integrated"/>, kept a separate kind so a warning quotes the word the tester typed.</summary>
        LowPower = 5,
    }

    /// <summary>The parsed request, keeping the raw value so a warning can quote what was actually typed.</summary>
    /// <param name="Kind">What form the value took.</param>
    /// <param name="Index">The requested index, meaningful only for
    /// <see cref="MetalDeviceRequestKind.Index"/>.</param>
    /// <param name="Name">The requested substring, meaningful only for
    /// <see cref="MetalDeviceRequestKind.NameSubstring"/>. Trimmed, matched case-insensitively.</param>
    /// <param name="RawValue">The environment value exactly as it was read, or null when nothing was set.
    /// Verbatim on purpose: a stray quote or a trailing space is what a warning has to make visible.</param>
    internal readonly record struct MetalDeviceRequest(
        MetalDeviceRequestKind Kind,
        int Index,
        string Name,
        string? RawValue);

    /// <summary>Reads KE_METAL_DEVICE.</summary>
    internal static partial class MetalDeviceSelection
    {
        /// <summary>The env var, following the engine's <c>KE_</c> convention. Recognized values:
        /// <c>discrete</c>, <c>integrated</c>, <c>low-power</c>, a zero-based index, or any other text as a
        /// case-insensitive substring of a device name. Unset takes the system default device.</summary>
        internal const string EnvVarName = "KE_METAL_DEVICE";

        /// <summary>What no device at all looks like, so a caller cannot read "nothing qualified" as device
        /// zero.</summary>
        internal const int NoDevice = -1;

        /// <summary>What <paramref name="envValue"/> asks for. Anything but the names and an integer is part of a device name.</summary>
        internal static MetalDeviceRequest Parse(string? envValue)
        {
            if (string.IsNullOrWhiteSpace(envValue))
                return new MetalDeviceRequest(MetalDeviceRequestKind.Default, NoDevice, string.Empty, null);

            string trimmed = envValue.Trim();
            switch (trimmed.ToLowerInvariant())
            {
                case "discrete":
                    return new MetalDeviceRequest(MetalDeviceRequestKind.Discrete, NoDevice, string.Empty, envValue);
                case "integrated":
                    return new MetalDeviceRequest(MetalDeviceRequestKind.Integrated, NoDevice, string.Empty, envValue);
                // Both spellings, because the design names the token with a hyphen and a tester who types the
                // property's own spelling should not get a name-substring search for "lowpower".
                case "low-power":
                case "lowpower":
                    return new MetalDeviceRequest(MetalDeviceRequestKind.LowPower, NoDevice, string.Empty, envValue);
                default:
                    break;
            }

            // Invariant culture, so a machine with a comma as decimal separator reads "2" the same way.
            if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
                return new MetalDeviceRequest(MetalDeviceRequestKind.Index, index, string.Empty, envValue);

            return new MetalDeviceRequest(MetalDeviceRequestKind.NameSubstring, NoDevice, trimmed, envValue);
        }

        /// <summary>The same decision read from the live environment. The one impure member here.</summary>
        internal static MetalDeviceRequest FromEnvironment()
            => Parse(Environment.GetEnvironmentVariable(EnvVarName));
    }
}
