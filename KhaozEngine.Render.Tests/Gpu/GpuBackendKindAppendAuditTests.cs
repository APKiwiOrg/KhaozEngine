using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// The first append audit: the sites that switch on a backend kind or derive a string from one, for the kind
    /// that was appended first. The registry rows of the live kinds are in the Vulkan and Metal audits.
    /// </summary>
    public sealed class GpuBackendKindAppendAuditTests
    {
        // --- the enum itself (decision I1) ---

        /// <summary>
        /// The published values, pinned. A consuming game persists the player's backend choice as a stored
        /// preference and hands it back as a <see cref="GpuBackendKind"/>, so a renumbering repoints every saved
        /// graphics setting at a different backend, silently, on the next launch.
        /// </summary>
        [Theory]
        [InlineData(GpuBackendKind.Metal, 0)]
        [InlineData(GpuBackendKind.Vulkan, 1)]
        [InlineData(GpuBackendKind.Direct3D11, 2)]
        [InlineData(GpuBackendKind.OpenGL, 3)]
        [InlineData(GpuBackendKind.Direct3D11Native, 4)]
        [InlineData(GpuBackendKind.VulkanNative, 5)]
        [InlineData(GpuBackendKind.MetalNative, 6)]
        public void Ordinals_ArePinnedAndAppendOnly(GpuBackendKind kind, int expected)
            => Assert.Equal(expected, (int)kind);

        /// <summary>
        /// The native kind is a SEPARATE member rather than a flag on the incumbent one, which is what makes the
        /// telemetry header, the session log and a golden filename each name the implementation that actually ran.
        /// </summary>
        [Fact]
        public void TheNativeKind_IsDistinctFromTheVeldridOne()
            => Assert.NotEqual(GpuBackendKind.Direct3D11, GpuBackendKind.Direct3D11Native);

        /// <summary>
        /// Both implementations answer the Direct3D11 family predicate, and nothing else does. This is the one
        /// source the driver-threading probe and its log line share, so a drift here is a drift in both.
        /// </summary>
        [Fact]
        public void IsDirect3D11_CoversBothImplementations_AndNothingElse()
        {
            Assert.True(GpuBackendKind.Direct3D11.IsDirect3D11());
            Assert.True(GpuBackendKind.Direct3D11Native.IsDirect3D11());
            Assert.False(GpuBackendKind.Metal.IsDirect3D11());
            Assert.False(GpuBackendKind.Vulkan.IsDirect3D11());
            Assert.False(GpuBackendKind.OpenGL.IsDirect3D11());
            Assert.False(GpuBackendKind.VulkanNative.IsDirect3D11());
            Assert.False(GpuBackendKind.MetalNative.IsDirect3D11());
        }

        /// <summary>
        /// No kind is claimed by more than one family predicate. Worth asserting once rather than reasoning
        /// about, because the three are read by different subsystems and a member that satisfied two would get a
        /// Direct3D 11 driver diagnostic written about a Metal session, or a software frame cap applied to a
        /// Vulkan one.
        /// <para>
        /// Here rather than in either native audit file because it is a theory over EVERY member, which is this
        /// file's half of the split. It grew from a pair to a trio when
        /// <see cref="GpuBackendKind.MetalNative"/> landed, and growing is the point: the cost of a fourth
        /// predicate is one term here, not a new test nobody writes.
        /// </para>
        /// </summary>
        [Fact]
        public void TheFamilyPredicates_NeverClaimTheSameKindTwice()
        {
            foreach (GpuBackendKind kind in Enum.GetValues<GpuBackendKind>())
            {
                int claims = (kind.IsDirect3D11() ? 1 : 0) + (kind.IsVulkan() ? 1 : 0) + (kind.IsMetal() ? 1 : 0);
                Assert.True(claims <= 1, $"{kind} is claimed by {claims} family predicates");
            }
        }

        // --- row 1: GpuDeviceContext.LogThreadingCaps, and row 2: D3D11ThreadingProbe.IsApplicable ---
        // Both are the same silent degradation: an equality check against the Veldrid kind alone drops the driver
        // threading INFO line, its WARN arm, and the two telemetry fields the probe feeds, on the one backend the
        // probe was written for. The probe's pure guard is the observable half.

        [Theory]
        [InlineData(GpuBackendKind.Direct3D11Native, true, true)]
        [InlineData(GpuBackendKind.Direct3D11Native, false, false)]
        [InlineData(GpuBackendKind.Direct3D11, true, true)]
        [InlineData(GpuBackendKind.Metal, true, false)]
        [InlineData(GpuBackendKind.Vulkan, true, false)]
        [InlineData(GpuBackendKind.VulkanNative, true, false)]
        [InlineData(GpuBackendKind.MetalNative, true, false)]
        [InlineData(GpuBackendKind.OpenGL, true, false)]
        public void ThreadingProbe_AppliesToBothDirect3D11Implementations(
            GpuBackendKind backend, bool isWindows, bool expected)
            => Assert.Equal(expected, D3D11ThreadingProbe.IsApplicable(backend, isWindows));

        /// <summary>
        /// The log line's own gate reads the same predicate the probe does, so the two cannot disagree about
        /// whether an answer was worth asking for and worth printing.
        /// </summary>
        [Fact]
        public void TheThreadingLogGate_AndTheProbeGate_AgreeOnEveryKind()
        {
            foreach (GpuBackendKind kind in Enum.GetValues<GpuBackendKind>())
                Assert.Equal(kind.IsDirect3D11(), D3D11ThreadingProbe.IsApplicable(kind, isWindows: true));
        }

        /// <summary>
        /// The fourteenth site, and the one section 4.3 does not list because it did not exist when the table was
        /// written. <see cref="GpuBackendProviders.RequiresProvider"/> was "everything the built-in path does not
        /// build" and is CONSTANT TRUE since 18.0.0, because there is no built-in path left. An APPENDED member
        /// is provider-backed with nothing to remember, which is the safe direction and now the only one:
        /// forgetting the registration throws a message naming it rather than routing the new kind anywhere.
        /// </summary>
        [Fact]
        public void EveryKind_IsProviderBacked_WithNoEditToTheRegistry()
        {
            foreach (GpuBackendKind kind in Enum.GetValues<GpuBackendKind>())
                Assert.True(GpuBackendProviders.RequiresProvider(kind));
        }

        // --- row 4: GpuBackendSelector.ToVeldrid, DELETED in 18.0.0 with the backend it mapped onto ---

        /// <summary>
        /// The row that used to live here mapped a <see cref="GpuBackendKind"/> onto Veldrid's own backend enum,
        /// behind a discard (<c>_ =&gt; GraphicsBackend.Metal</c>), so a missing arm was never a compile error
        /// and never a <c>SwitchExpressionException</c>: it was a wrong answer, and the worst of them asked for a
        /// Metal device on Windows. It is gone with the Veldrid backend, and what stands in its place is the
        /// property that made it dangerous being impossible: there is no map from a kind to an implementation any
        /// more, only the registry, and an unregistered kind throws by name.
        /// </summary>
        [Fact]
        public void ThereIsNoBackendMapLeftToGetWrong_OnlyTheRegistry()
        {
            var ex = Assert.Throws<GpuBackendProviderMissingException>(
                () => GpuBackendProviders.Require((GpuBackendKind)9003));

            Assert.Equal((GpuBackendKind)9003, ex.Backend);
            Assert.Equal(GpuBackendProviderMissingRefusal.ProviderNotRegistered, ex.Reason);
            Assert.Equal("KhaozEngine<Backend>.Register()", ex.RegistrationConvention);
            Assert.Null(ex.RegistrationMethod);
        }

        // --- row 5: GpuBackendSelector.TryParseBackend ---

        [Theory]
        [InlineData("d3d11-native")]
        [InlineData("direct3d11-native")]
        [InlineData("D3D11-Native")]
        [InlineData("  DIRECT3D11-NATIVE\t")]
        public void TryParseBackend_RecognizesBothNativeTokens(string value)
        {
            Assert.True(GpuBackendSelector.TryParseBackend(value, out GpuBackendKind backend));
            Assert.Equal(GpuBackendKind.Direct3D11Native, backend);
        }

        /// <summary>
        /// The suffix must not bleed either way. A tester who wanted the incumbent and typed <c>d3d11</c> gets the
        /// incumbent, and a typo'd suffix is an unrecognized override (a loud diagnostic) rather than a silent run
        /// on the wrong implementation under the right name, which is the exact attribution failure a separate
        /// member exists to prevent.
        /// </summary>
        [Theory]
        [InlineData("d3d11", GpuBackendKind.Direct3D11)]
        [InlineData("direct3d11", GpuBackendKind.Direct3D11)]
        public void TryParseBackend_KeepsTheIncumbentTokensPointingAtTheIncumbent(string value, GpuBackendKind expected)
        {
            Assert.True(GpuBackendSelector.TryParseBackend(value, out GpuBackendKind backend));
            Assert.Equal(expected, backend);
        }

        [Theory]
        [InlineData("d3d11native")]
        [InlineData("d3d11_native")]
        [InlineData("native")]
        [InlineData("d3d11-nativ")]
        public void TryParseBackend_RejectsANearMissRatherThanGuessing(string value)
        {
            Assert.False(GpuBackendSelector.TryParseBackend(value, out _));
            // And an unrecognized value keeps its raw text for the diagnostic, so the tester is told their
            // variable did nothing instead of reading the OS default as the backend they asked for.
            GpuBackendSelection selection = GpuBackendSelector.Resolve(value, OSPlatformKind.Windows);
            Assert.Equal(GpuBackendSource.UnrecognizedOverride, selection.Source);
            Assert.Equal(value, selection.RequestedOverride);
        }

        // --- the FIFTEENTH site, and the one BOTH appends walked past: the token list the unrecognized-override
        // WARN prints. It was a literal in GpuDeviceContext, so it named five tokens while the parser accepted
        // six, and the field consequence is the whole reason that warning exists. A typo'd KE_GRAPHICS_BACKEND
        // does not fail: the run boots on the OS probe and looks entirely normal, so this list is the only clue
        // the tester gets that their variable did nothing. One naming a token they cannot type, or missing the one
        // they meant, sends them hunting a machine problem instead. It is single-sourced on
        // GpuBackendSelector.RecognizedTokens now, and these rows are what keeps it agreeing with the switch.
        //
        // Here rather than in either native audit because it is a theory over EVERY member, which is this file's
        // half of the split. ---

        /// <summary>
        /// Every token the warning offers parses, and parses to a DISTINCT and LIVE backend. A list carrying a
        /// stale token is worse than a short one, because it tells the reader to type something the parser
        /// rejects, or (since 18.0.0) something that names a backend the engine no longer has.
        /// </summary>
        [Fact]
        public void EveryTokenTheWarningNames_Parses_ToADistinctLiveBackend()
        {
            var named = new List<GpuBackendKind>();

            foreach (string token in WarningTokens())
            {
                Assert.True(GpuBackendSelector.TryParseBackend(token, out GpuBackendKind backend), token);
                Assert.False(GpuBackendSelector.IsRetired(backend), token);
                Assert.DoesNotContain(backend, named);
                named.Add(backend);
            }
        }

        /// <summary>
        /// And every LIVE member is named by one of them. This is the half an append breaks: the appending change
        /// edits the parse switch because nothing works without it, then leaves the list alone because nothing
        /// fails. The four retired members are deliberately absent, which is the other half of the same
        /// agreement: they still PARSE, so a script that sets one keeps working, but a diagnostic must not OFFER
        /// a backend that no longer exists.
        /// </summary>
        [Fact]
        public void EveryLiveBackendKind_IsNamedByTheWarning_AndNoRetiredOneIs()
        {
            var named = new HashSet<GpuBackendKind>();
            foreach (string token in WarningTokens())
            {
                if (GpuBackendSelector.TryParseBackend(token, out GpuBackendKind backend))
                    named.Add(backend);
            }

            foreach (GpuBackendKind kind in Enum.GetValues<GpuBackendKind>())
            {
                if (GpuBackendSelector.IsRetired(kind)) Assert.DoesNotContain(kind, named);
                else Assert.Contains(kind, named);
            }
        }

        /// <summary>
        /// The rest of the sentence, pinned in one row because the token list is only actionable beside it: the
        /// variable to fix, the value that did nothing, and the backend that ran instead of it.
        /// </summary>
        [Fact]
        public void TheWarning_NamesTheVariable_TheTypo_AndTheBackendThatRanInstead()
        {
            string warning = GpuDeviceContext.UnrecognizedOverrideWarning("vulcan", GpuBackendKind.Metal);

            Assert.Contains(GpuBackendSelector.EnvVarName, warning, StringComparison.Ordinal);
            Assert.Contains("'vulcan'", warning, StringComparison.Ordinal);
            Assert.Contains(nameof(GpuBackendKind.Metal), warning, StringComparison.Ordinal);
        }

        // The tokens as the tester reads them, taken out of the real warning text rather than off the constant, so
        // the pin covers the composition too: a message that stopped interpolating the list would still satisfy a
        // test that read the constant directly.
        static IEnumerable<string> WarningTokens()
        {
            string warning = GpuDeviceContext.UnrecognizedOverrideWarning("vulcan", GpuBackendKind.Metal);
            int open = warning.IndexOf('(');
            int close = warning.IndexOf(')');

            Assert.True(open >= 0 && close > open + 1, warning);
            return warning.Substring(open + 1, close - open - 1).Split('/');
        }

        // --- row 7: GpuBackendSelector.ProbeOS, FLIPPED at 17.40.0 (the decision of 2026-08-22, ahead of I4's
        // remaining gates) ---

        /// <summary>
        /// Every OS probes to the ENGINE'S OWN backend. This row read "still answers the incumbent" for three
        /// appends and was the single line each program's rollout was pointed at, so it is the row whose flip WAS
        /// the release. The incumbent map that used to be pinned beside it, <c>IncumbentFor</c>, was deleted in
        /// 18.0.0 with the backend it named, and the retired member each of its arms answered is asserted here
        /// instead: what the probe answers now is a LIVE backend on every OS, which is the property a fallback
        /// landing on the probe depends on.
        /// </summary>
        [Theory]
        [InlineData(OSPlatformKind.MacOS, GpuBackendKind.MetalNative)]
        [InlineData(OSPlatformKind.Windows, GpuBackendKind.VulkanNative)]
        [InlineData(OSPlatformKind.Linux, GpuBackendKind.VulkanNative)]
        [InlineData(OSPlatformKind.Unknown, GpuBackendKind.VulkanNative)]
        public void ProbeOS_AnswersTheNativeBackend_OnEveryOs(OSPlatformKind os, GpuBackendKind expected)
        {
            Assert.Equal(expected, GpuBackendSelector.ProbeOS(os));
            Assert.False(GpuBackendSelector.IsRetired(GpuBackendSelector.ProbeOS(os)));
        }

        // --- rows 9 and 10: FrameCap.Resolve and DisplaySettings.RequiresFrameCapWarning ---
        // Correct by DEFAULT (the native kind falls into the uncapped arm, identical to the incumbent), recorded
        // because this is the arm #380's present-pacing work will revisit and a later edit must not quietly
        // reclassify the native leg.

        [Theory]
        [InlineData(PresentMode.Vsync)]
        [InlineData(PresentMode.Immediate)]
        public void FrameCapAuto_ResolvesTheNativeKindExactlyLikeTheIncumbent(PresentMode present)
        {
            int incumbent = FrameCap.Auto.Resolve(GpuBackendKind.Direct3D11, present, 144);
            int native = FrameCap.Auto.Resolve(GpuBackendKind.Direct3D11Native, present, 144);

            Assert.Equal(0, incumbent);
            Assert.Equal(incumbent, native);
        }

        [Theory]
        [InlineData(PresentMode.Vsync)]
        [InlineData(PresentMode.Immediate)]
        public void FrameCapWarning_IsSilentOnTheNativeKind_ExactlyLikeTheIncumbent(PresentMode present)
        {
            Assert.False(DisplaySettings.RequiresFrameCapWarning(GpuBackendKind.Direct3D11, present, 0));
            Assert.False(DisplaySettings.RequiresFrameCapWarning(GpuBackendKind.Direct3D11Native, present, 0));
        }

        // --- row 11: GoldenCompare, at BOTH filename sites (decision I3, superseded at 17.41.0) ---

        /// <summary>
        /// OWNED FROM 17.41.0. Decision I3 made this kind a GUEST in the incumbent's <c>direct3d11</c> family,
        /// which was the strongest free proof the port had: the native backend was held to 36 already-committed
        /// reference grids, unmodified, on the same WARP rasterizer, at the same tolerance. Row 2 of the Veldrid
        /// removal (<c>docs/design/VELDRID-REMOVAL-DESIGN-2026-08-22.md</c> section 3,
        /// <see href="https://github.com/APKiwiOrg/KhaozEngine/issues/685">#685</see>) promoted it to owner of
        /// <c>direct3d11-native</c>, because the incumbent that owns <c>direct3d11</c> is being deleted and a
        /// family whose owner is gone is a set of references nothing may ever re-bake. The guest-era agreement is
        /// not thrown away: the new family was seeded as a byte-identical COPY, asserted cell for cell by
        /// <c>GoldenFamilyCopyGoldenTests</c>.
        /// </summary>
        [Fact]
        public void EachDirect3D11Implementation_OwnsItsOwnGoldenFamily()
        {
            Assert.Equal("direct3d11", GoldenCompare.GoldenBackendToken(GpuBackendKind.Direct3D11));
            Assert.Equal("direct3d11-native", GoldenCompare.GoldenBackendToken(GpuBackendKind.Direct3D11Native));
        }

        [Theory]
        [InlineData(GpuBackendKind.Metal, "metal")]
        [InlineData(GpuBackendKind.MetalNative, "metal-native")]
        [InlineData(GpuBackendKind.Vulkan, "vulkan")]
        [InlineData(GpuBackendKind.VulkanNative, "vulkan-native")]
        [InlineData(GpuBackendKind.OpenGL, "opengl")]
        public void EveryOtherBackend_KeepsItsOwnGoldenFamily(GpuBackendKind kind, string expected)
            => Assert.Equal(expected, GoldenCompare.GoldenBackendToken(kind));

        /// <summary>
        /// SIX LIVE TOKENS AND SEVEN DISTINCT ONES, which is the whole of row 2 stated as one claim. Asserted as
        /// a set rather than arm by arm because the failure this catches is two arms returning the same string,
        /// which every per-arm equality above passes right over: a duplicate token silently merges two families
        /// and the run compares against grids another implementation baked.
        /// </summary>
        [Fact]
        public void NoTwoBackendKinds_ShareAGoldenFamily()
        {
            var tokens = Enum.GetValues<GpuBackendKind>()
                .Select(GoldenCompare.GoldenBackendToken)
                .ToList();

            Assert.Equal(tokens.Count, tokens.Distinct(StringComparer.Ordinal).Count());
        }

        /// <summary>
        /// No member may be left without a decided family. The mapping throws rather than guessing, and this is
        /// what turns that throw into a device-free red instead of a golden-missing failure on a GPU leg nobody
        /// runs locally. Since 17.41.0 it also pins that every token is the kind's OWN name, which is the rule
        /// <c>GoldenCompare.OwnsFamily</c> derives ownership from rather than from a second list.
        /// </summary>
        [Fact]
        public void EveryBackendKind_HasADecidedGoldenFamily()
        {
            foreach (GpuBackendKind kind in Enum.GetValues<GpuBackendKind>())
            {
                string token = GoldenCompare.GoldenBackendToken(kind);
                Assert.False(string.IsNullOrWhiteSpace(token));
                Assert.Equal(token.ToLowerInvariant(), token);
                Assert.True(GoldenCompare.OwnsFamily(kind, token));
            }
        }

        [Fact]
        public void AnUnmappedKind_ThrowsRatherThanInventingAFamily()
            => Assert.Throws<NotSupportedException>(() => GoldenCompare.GoldenBackendToken((GpuBackendKind)9001));

        // The native kind is allowed to bake because it owns direct3d11-native. That is asserted by the
        // Direct3D11Native row of Baking_IsAllowedOnEveryBackendThatOwnsItsFamily below.

        /// <summary>A backend that OWNS its family bakes as it always did, and since 17.41.0 that is every live
        /// member of the enum. The guard must not cost the ordinary rebake anything, or it gets worked around
        /// instead of respected.</summary>
        [Theory]
        [InlineData(GpuBackendKind.Metal)]
        [InlineData(GpuBackendKind.MetalNative)]
        [InlineData(GpuBackendKind.Vulkan)]
        [InlineData(GpuBackendKind.VulkanNative)]
        [InlineData(GpuBackendKind.Direct3D11)]
        [InlineData(GpuBackendKind.Direct3D11Native)]
        [InlineData(GpuBackendKind.OpenGL)]
        public void Baking_IsAllowedOnEveryBackendThatOwnsItsFamily(GpuBackendKind kind)
            => Assert.Null(GoldenCompare.BakeRefusal(kind, familyOverride: false));

        /// <summary>
        /// THE GUEST RULE OUTLIVES THE LAST GUEST, and this is where it stays under test. No live kind trips
        /// <c>BakeRefusal</c> any more, so the only way to keep the rule honest is to hand it a token the kind
        /// does not own, which the internal overload exists for: it takes the token rather than deriving it, so
        /// a guest pairing can be pinned without a fake enum member existing. The rule is what the NEXT append
        /// that decides to share rather than own will be judged by, and the failure mode it guards is that a
        /// shared bake is undetectable after the fact.
        /// </summary>
        [Fact]
        public void AGuestPairing_IsStillRefused_EvenThoughNoLiveKindIsAGuest()
        {
            string? refusal = GoldenCompare.BakeRefusal(
                GpuBackendKind.Direct3D11Native, "direct3d11", familyOverride: false);

            Assert.NotNull(refusal);
            Assert.Contains("KE_UPDATE_GOLDENS", refusal);
            // Actionable on its own: the reader is looking at a red bake they expected to be a write.
            Assert.Contains(GoldenCompare.FamilyOverrideEnvVar, refusal);

            Assert.Null(GoldenCompare.BakeRefusal(
                GpuBackendKind.Direct3D11Native, "direct3d11", familyOverride: true));
        }

        // --- decision I4: no new telemetry field ---

        /// <summary>
        /// The session header writes the enum NAME, so the attribution a soak session depends on is already
        /// carried and no field is added. This is the half of I4 that decided against reusing the incumbent
        /// member: under that shape both implementations would report <c>"Direct3D11"</c> here and every existing
        /// reader would ignore whatever secondary field said which one ran.
        /// </summary>
        [Fact]
        public void TheSessionHeader_NamesTheNativeBackend_WithNoNewField()
        {
            var selection = new GpuBackendSelection(
                GpuBackendKind.Direct3D11Native, GpuBackendSource.EnvironmentOverride, "d3d11-native");

            var info = new TelemetrySessionInfo().WithGpu(selection, "Microsoft Basic Render Driver", null,
                new GpuThreadingCaps(DriverCommandLists: true, DriverConcurrentCreates: false));

            Assert.Equal("Direct3D11Native", info.GpuBackend);
            Assert.Equal("EnvironmentOverride", info.GpuBackendSource);
            Assert.Equal("d3d11-native", info.GpuRequestedOverride);
            // And the threading fields the two probe sites feed survive on the native leg, which is what rows 1
            // and 2 exist to keep true.
            Assert.True(info.DriverCommandLists);
            Assert.False(info.DriverConcurrentCreates);
        }
    }

    /// <summary>
    /// Groups the tests that mutate PROCESS-WIDE graphics backend state, of which there are two kinds and both
    /// belong here: <c>KE_GRAPHICS_BACKEND</c>, which <c>GoldenCompare</c> also reads to pick a golden family, and
    /// the <c>GpuBackendProviders</c> registry (plus the support cache keyed off it) whenever the kind being
    /// registered under is a REAL one. <c>DisableParallelization</c> keeps the whole group off the parallel pool,
    /// so nothing else is running while either is temporarily something other than what the run was launched with.
    /// <para>
    /// Named for the state rather than for the env var on purpose. The registry half was the miss: a test that
    /// registers a fake under a real kind reads as ordinary local setup, right up until a concurrent collection
    /// enumerating <c>GpuBackendKind</c> probes that fake and moves its counters.
    /// </para>
    /// </summary>
    [CollectionDefinition("GraphicsBackendGlobalState", DisableParallelization = true)]
    public sealed class GraphicsBackendGlobalStateCollection { }

    /// <summary>Sets an environment variable for the duration of a test and puts the previous value back,
    /// including putting back "not set at all", which is not the same thing as empty.</summary>
    internal sealed class EnvScope : IDisposable
    {
        readonly string _name;
        readonly string? _previous;

        internal EnvScope(string name, string? value)
        {
            _name = name;
            _previous = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose() => Environment.SetEnvironmentVariable(_name, _previous);
    }
}
