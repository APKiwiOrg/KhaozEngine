namespace KhaozEngine.Gpu
{
    /// <summary>The command-list and concurrent-creation capabilities reported by the graphics backend.</summary>
    public readonly record struct GpuThreadingCaps(bool DriverCommandLists, bool DriverConcurrentCreates)
    {
        /// <summary>Whether Direct3D11 would emulate command lists in software.</summary>
        public bool CommandListsAreEmulated => !DriverCommandLists;
    }

    /// <summary>Formats reported threading capabilities and Direct3D11 emulation warnings.</summary>
    public static class GpuThreadingDiagnostics
    {
        /// <summary>The description used when the backend provides no threading capability value.</summary>
        public const string UnknownDescription = "unknown (threading capabilities were not reported)";

        /// <summary>The INFO-line body for a threading-caps value, or <see cref="UnknownDescription"/> for null.
        /// Names the raw D3D11 field names so a log line can be matched against the Microsoft documentation, then
        /// says in plain words what the answer means.</summary>
        public static string Describe(GpuThreadingCaps? caps)
        {
            if (caps is not GpuThreadingCaps c) return UnknownDescription;
            string verdict = c.DriverCommandLists
                ? "the driver builds command lists"
                : "the D3D11 runtime is EMULATING command lists in software";
            return $"DriverCommandLists={Yes(c.DriverCommandLists)}, "
                + $"DriverConcurrentCreates={Yes(c.DriverConcurrentCreates)} ({verdict})";
        }

        /// <summary>True only for a KNOWN-bad driver: caps were read and <c>DriverCommandLists</c> came back false.
        /// An unknown value never warns, because "we could not ask" is not evidence of a problem.</summary>
        public static bool ShouldWarn(GpuThreadingCaps? caps) => caps is { DriverCommandLists: false };

        /// <summary>
        /// The WARN body logged when <see cref="ShouldWarn"/> is true. Written for a tester reading their own log
        /// with no graphics background: it says what is wrong, how bad it is, and the one thing to try next.
        /// </summary>
        public static string EmulatedCommandListsWarning { get; } =
            "This graphics driver reports DriverCommandLists=FALSE, so Windows has to emulate Direct3D11 command "
            + "lists in software instead of letting the driver build them. That is a KNOWN SEVERE performance "
            + "risk: it puts a fixed cost on every single drawing command the game records, and the same machine "
            + "can run many times faster on another backend. If this session feels slow, set "
            + $"{GpuBackendSelector.EnvVarName}=vulkan and compare before investigating anything else.";

        /// <summary>
        /// The WARN body for a probe that was ATTEMPTED and produced no answer, naming <paramref name="failure"/>
        /// as the reason. A different fact from <see cref="EmulatedCommandListsWarning"/>, which reports a driver
        /// that answered badly: this one reports that nothing was learned, so it says what a later report cannot
        /// rule out rather than telling the reader to change something.
        /// </summary>
        internal static string ProbeFailureWarning(string failure)
            => $"Could not read the Direct3D11 driver threading capabilities ({failure}). "
                + "Rendering is unaffected, but a slow-session report from this run cannot rule out a driver "
                + "that emulates command lists.";

        /// <summary>
        /// The one WARN (if any) belonging under the Direct3D11 threading INFO line, given the caps and the probe's
        /// failure reason. Null means no warning at all. A known-bad driver wins over a failure reason: caps that
        /// came back are the actionable fact, and in practice the two arms are exclusive anyway, since a probe that
        /// failed has no caps to be bad.
        /// <para>
        /// Pure and separate from the logging so both device-creation paths can be pinned headlessly. The failure
        /// string is the one input an ADOPTED native device must supply for itself (the context has no device object
        /// of its own to probe), and a provider whose raw-pointer probe faulted has to still produce this warning
        /// instead of a bare "unknown" INFO line.
        /// </para>
        /// </summary>
        internal static string? WarningFor(GpuThreadingCaps? caps, string? probeFailure)
        {
            if (ShouldWarn(caps)) return EmulatedCommandListsWarning;
            return probeFailure is null ? null : ProbeFailureWarning(probeFailure);
        }

        static string Yes(bool value) => value ? "TRUE" : "FALSE";
    }
}
