using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// Tolerance-based image regression: downsamples a raw RGBA buffer to a small grid of average RGB per cell
    /// and either WRITES a committed reference grid (when <c>KE_UPDATE_GOLDENS=1</c>) or COMPARES against it with
    /// a per-channel tolerance.
    /// <para>
    /// WHAT IT SEES, AS MEASURED (<c>docs/design/GOLDEN-TEST-AUDIT-2026-09-23.md</c> section 3). A change that moves
    /// a region of the frame: a pass that stops drawing, a wrong sampler address mode or texture slot, a broken water
    /// or particle shader. Every whole-area deletion the audit tried failed with margin. What it does not see is
    /// sparse, thin or low-contrast detail, or anything held in an intermediate target. At the old 0.06 tolerance the
    /// starfield, debug ring, edge outline, bloom and MSAA could each be deleted with the golden still green (worst
    /// cells 0.0258 to 0.0524, so they fail at the current <see cref="Tolerance"/>). Dropping the cascade blend band
    /// moves its grid by only 0.0080, under even 0.01. A feature like that needs an in-session pixel A/B beside its
    /// scene (<c>CascadeHandoffBlendGoldenTests</c>).
    /// </para>
    /// <para>
    /// GOLDEN NAMING CONTRACT: the cross-platform GPU matrix
    /// (<c>.github/workflows/cross-platform-gpu.yml</c>) selects tests with
    /// <c>--filter FullyQualifiedName~Golden</c>, so a GPU test is run on every backend IFF its fully-qualified
    /// name contains "Golden". Never rename a golden test to drop "Golden" from its class or method name: it would
    /// silently vanish from the CI filter and stop being verified cross-backend, with no red. Two flavors both
    /// carry "Golden" and both are run by the matrix: (a) committed-grid goldens that diff against a per-backend
    /// reference grid via <see cref="AssertOrUpdate(string,byte[],int,int)"/>, and (b) property/invariant "goldens"
    /// (e.g. <c>SplatTerrainGoldenTests</c>) that assert thresholds/invariants on the rendered pixels instead of a
    /// committed grid. See <c>docs/CROSS-PLATFORM.md</c> for the full contract.
    /// </para>
    /// </summary>
    internal static class GoldenCompare
    {
        /// <summary>Downsample grid width in cells.</summary>
        public const int GridW = KhaozEngine.Imaging.GoldenGrid.DefaultGridW;
        /// <summary>Downsample grid height in cells.</summary>
        public const int GridH = KhaozEngine.Imaging.GoldenGrid.DefaultGridH;
        /// <summary>
        /// Per-channel absolute-difference tolerance (channels are 0..1) for the engine's own goldens. Deliberately
        /// not <see cref="KhaozEngine.Imaging.GoldenGrid.DefaultTolerance"/>: that is the consumer default games
        /// golden-test their own scenes with, and it is a separate decision.
        /// <para>
        /// Measured, not guessed (<c>docs/design/GOLDEN-TEST-AUDIT-2026-09-23.md</c> sections 2 and 6). Same-backend
        /// captures are bit-identical from run to run on all three legs, real Metal matches the hosted Metal leg
        /// pixel for pixel, and every committed grid reproduced within 0.0005. At 0.06 six measured feature
        /// deletions still passed: the starfield, the debug ring, the edge outline, bloom, MSAA and the cascade blend
        /// band. At 0.01 five of the six fail (the blend band moves only 0.0080), and a one 8-bit step rounding
        /// change (0.0046) still passes.
        /// </para>
        /// <para>
        /// A grid that moves past this is a code, toolchain, driver or runner-image change, never noise. Rebake it
        /// through the controlled same-GPU comparison and attribute the move (<c>docs/CROSS-PLATFORM.md</c>,
        /// "Tolerance and rebakes").
        /// </para>
        /// </summary>
        public const float Tolerance = 0.01f;

        /// <summary>
        /// The per-channel bar for rows that compare two grids they rendered themselves in one session (a scene at
        /// the origin against the same scene 100 km out, a depth field swapped and restored), rather than a capture
        /// against a committed grid. Those rows often compare two different code paths, which legitimately differ
        /// by edge and rounding noise (the mid-frame camera swap in <c>FarFromOriginGoldenTests</c> measures 0.029
        /// on Metal), and they were calibrated against 0.06. It stays at that value so tightening
        /// <see cref="Tolerance"/> changes no A/B verdict in either direction.
        /// </summary>
        public const float InSessionTolerance = 0.06f;

        /// <summary>
        /// Downsample <paramref name="rgba"/> (raw RGBA8, <paramref name="w"/>×<paramref name="h"/>) to a
        /// <see cref="GridW"/>×<see cref="GridH"/> grid of average RGB per cell as floats 0..1, row-major,
        /// 3 floats per cell. Delegates to <see cref="KhaozEngine.Imaging.GoldenGrid.Downsample"/>.
        /// </summary>
        public static float[] Downsample(byte[] rgba, int w, int h)
            => KhaozEngine.Imaging.GoldenGrid.Downsample(rgba, w, h, GridW, GridH);

        /// <summary>
        /// Capture-and-check entry point. Downsamples <paramref name="rgba"/>; when <c>KE_UPDATE_GOLDENS=1</c>
        /// writes the reference for <paramref name="name"/> and skips the assert, otherwise compares against the
        /// committed reference and fails listing the worst-offending cells. On failure / missing golden / bake it
        /// also writes viewable PNG evidence (see the internal overload) so the outcome can be eyeballed without
        /// re-running: the got frame, the reconstructed want image, and a per-cell diff heat map.
        /// </summary>
        public static void AssertOrUpdate(string name, byte[] rgba, int w, int h)
        {
            KhaozEngine.Gpu.GpuBackendKind kind = KhaozEngine.Gpu.GpuBackendSelector.Select();
            AssertOrUpdate(name, rgba, w, h, GoldenDir(), EvidenceDir(), GoldenBackendToken(kind),
                Environment.GetEnvironmentVariable("KE_UPDATE_GOLDENS") == "1",
                BakeRefusal(kind, Environment.GetEnvironmentVariable(FamilyOverrideEnvVar) == "1"));
        }

        internal static void AssertAgainstFamily(string name, byte[] rgba, int w, int h,
            KhaozEngine.Gpu.GpuBackendKind kind, string? goldenDir = null, string? evidenceDir = null)
            => AssertOrUpdate(name, rgba, w, h, goldenDir ?? GoldenDir(), evidenceDir ?? EvidenceDir(),
                GoldenBackendToken(kind), updateGoldens: false);

        /// <summary>The env var that lets a bake write into a golden family the running backend does not OWN.</summary>
        public const string FamilyOverrideEnvVar = "KE_GOLDEN_FAMILY_OVERRIDE";

        /// <summary>
        /// The golden FAMILY a backend's references live in: the <c>&lt;backend&gt;</c> token in
        /// <c>&lt;name&gt;.&lt;backend&gt;.txt</c>. Every kind now OWNS the family named after it, and the token is
        /// the kind's own name in the spelling <c>KE_GRAPHICS_BACKEND</c> accepts, hyphen included
        /// (<c>metal-native</c>, not <c>metalnative</c>), so a reader who set the variable can find the grids the
        /// run compared against without a lookup table.
        /// <para>
        /// IT WAS NOT ALWAYS SIX FAMILIES, and the history is the reason the three native ones are trustworthy.
        /// Until <c>17.41.0</c> each native kind was a GUEST in its incumbent's family (decision I3 of
        /// <c>docs/design/D3D11-NATIVE-BACKEND-DESIGN-2026-08-02.md</c>, V-I3 of
        /// <c>docs/design/VULKAN-NATIVE-BACKEND-DESIGN-2026-08-05.md</c>, M-I3 of
        /// <c>docs/design/METAL-NATIVE-BACKEND-DESIGN-2026-08-09.md</c>): a second IMPLEMENTATION of one API
        /// renders the same images on the same rasterizer, so holding it to the incumbent's already-committed
        /// references, unmodified, at the existing tolerance, was the strongest free proof each port had.
        /// </para>
        /// <para>
        /// Rows 2 and 3 of the Veldrid removal
        /// (<c>docs/design/VELDRID-REMOVAL-DESIGN-2026-08-22.md</c> section 3,
        /// <see href="https://github.com/APKiwiOrg/KhaozEngine/issues/683">#683</see>) promoted all three to
        /// owners, because the incumbents that own the other three families are being deleted and a family whose
        /// owner is gone is a set of references nothing may ever re-bake. <b>The three new families were created
        /// as byte-identical COPIES of the incumbent ones rather than baked</b>, so every guest-era green run is
        /// still the thing the committed bytes record, and <c>GoldenFamilyCopyGoldenTests</c> asserts the copy
        /// cell for cell. What is genuinely lost is what happens NEXT: from this commit on, a native family is a
        /// reference only its own producer has ever agreed with, and its value is regression detection rather
        /// than correctness evidence.
        /// </para>
        /// <para>
        /// The <c>metal</c> pair is still the one that is not symmetric with the other two. That family is the
        /// FLEET's cross-backend reference, baked on real Apple hardware rather than on a software rasterizer,
        /// and every other family is read in relation to it. <c>metal-native</c> inherits that standing with its
        /// bytes, which is what makes a bake into either of them the most expensive mistake available here.
        /// </para>
        /// <para>
        /// No discard that guesses. An appended kind lands on the throwing arm rather than silently inventing a
        /// family nobody baked, and <c>GpuBackendKindAppendAuditTests</c> walks every member so the failure
        /// arrives from a device-free test rather than from a GPU leg.
        /// </para>
        /// </summary>
        public static string GoldenBackendToken(KhaozEngine.Gpu.GpuBackendKind kind)
            => KhaozEngine.Gpu.TestKit.GpuTestGate.BackendNameFor(kind);

        /// <summary>
        /// Whether <paramref name="kind"/> OWNS the family <paramref name="token"/> names, which is true exactly
        /// when the token is the kind's own name. The hyphen a multi-word token carries is not part of the
        /// comparison, so <c>metal-native</c> owns for <c>MetalNative</c> while <c>metal</c> does not, under one
        /// rule rather than a second list somebody has to append to.
        /// </summary>
        internal static bool OwnsFamily(KhaozEngine.Gpu.GpuBackendKind kind, string token)
            => string.Equals(token.Replace("-", string.Empty), kind.ToString(), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Why <c>KE_UPDATE_GOLDENS</c> must NOT write on <paramref name="kind"/>, or null when baking is allowed.
        /// <para>
        /// A backend that is a GUEST in another backend's family (its token is not its own name) would, on a bake,
        /// overwrite both the reference it is itself being checked against and the owning implementation's, from a
        /// run that proves nothing about either. There is no way to notice afterwards: the file it wrote is
        /// exactly the file it would have compared against. So the refusal is the guard, and
        /// <see cref="FamilyOverrideEnvVar"/> is the deliberate way past it for the one case that is legitimate,
        /// moving the shared family on purpose.
        /// </para>
        /// <para>
        /// NO LIVE BACKEND IS A GUEST AS OF <c>17.41.0</c>, so this returns null for every member of the enum
        /// today, and saying that plainly is the point of keeping it. What it still guards is the RULE, for the
        /// next append that decides to share rather than own. That decision was taken three times in a row
        /// (I3, V-I3, M-I3) and would be taken again the moment a fourth implementation of an API already in the
        /// table arrives, and the whole failure mode is that a shared bake is undetectable after the fact. The
        /// rule costs one comparison and is exercised through <see cref="BakeRefusal(KhaozEngine.Gpu.GpuBackendKind,string,bool)"/>,
        /// which takes the token rather than deriving it, so a guest pairing can be pinned by a test without a
        /// fake enum member existing.
        /// </para>
        /// </summary>
        public static string? BakeRefusal(KhaozEngine.Gpu.GpuBackendKind kind, bool familyOverride)
            => BakeRefusal(kind, GoldenBackendToken(kind), familyOverride);

        /// <summary>
        /// <see cref="BakeRefusal(KhaozEngine.Gpu.GpuBackendKind,bool)"/> against a token supplied by the caller,
        /// which is how the guest rule stays under test now that no live pairing trips it.
        /// </summary>
        internal static string? BakeRefusal(KhaozEngine.Gpu.GpuBackendKind kind, string token, bool familyOverride)
        {
            if (familyOverride) return null;
            if (OwnsFamily(kind, token)) return null;

            return $"KE_UPDATE_GOLDENS refused on {kind}: it does not own the '{token}' golden family, it shares "
                + "it. Baking here would overwrite the very references this backend is being CHECKED against, and "
                + "the owning implementation's with them, which is the one proof the shared family exists to buy. "
                + $"Re-bake on the backend that owns '{token}', or set {FamilyOverrideEnvVar}=1 if you really do "
                + "mean to move the shared family.";
        }

        /// <summary>
        /// Core compare/bake logic, parameterized on directories + backend so it is testable against throwaway
        /// temp dirs (never the committed goldens dir, never a process-wide env-var mutation). The public
        /// <see cref="AssertOrUpdate(string,byte[],int,int)"/> resolves those from the environment and delegates
        /// here. Golden text lives at <c>&lt;goldenDir&gt;/&lt;name&gt;.&lt;backend&gt;.txt</c>, with evidence PNGs at
        /// <c>&lt;evidenceDir&gt;/&lt;name&gt;.&lt;backend&gt;.{got,want,diff,bake}.png</c>.
        /// </summary>
        internal static void AssertOrUpdate(string name, byte[] rgba, int w, int h,
            string goldenDir, string evidenceDir, string backend, bool updateGoldens,
            string? bakeRefusal = null) =>
            CompareOrUpdate(name, rgba, w, h, goldenDir, evidenceDir, backend, updateGoldens, bakeRefusal)?.Throw();

        /// <summary>Returns comparison, missing-reference and bake-policy failures as values, with evidence paths
        /// or the bake refusal. A successful comparison or bake returns null. Malformed golden grids retain their
        /// existing assertion path.</summary>
        internal static GoldenComparisonFailure? CompareOrUpdate(string name, byte[] rgba, int w, int h,
            string goldenDir, string evidenceDir, string backend, bool updateGoldens,
            string? bakeRefusal = null)
        {
            float[] grid = Downsample(rgba, w, h);
            string path = Path.Combine(goldenDir, name + "." + backend + ".txt");
            if (updateGoldens)
            {
                // Fails rather than quietly degrading to a compare. The operator asked to overwrite a reference
                // and must be told they did not get one, or the next run's green is read as the bake having
                // worked.
                if (bakeRefusal != null)
                    return new GoldenComparisonFailure(GoldenComparisonRefusal.BakeRefused, bakeRefusal)
                    {
                        BakeRefusal = bakeRefusal,
                    };
                Directory.CreateDirectory(goldenDir);
                File.WriteAllText(path, Serialize(grid));
                // Evidence: the full-res capture, so CI bake artifacts are viewable.
                WriteEvidence(evidenceDir, name, backend, "bake", rgba, w, h);
                return null;
            }

            if (!File.Exists(path))
            {
                // Write the captured frame so a brand-new scene can be eyeballed before its first bake.
                string gotPath = WriteEvidence(evidenceDir, name, backend, "got", rgba, w, h);
                return new GoldenComparisonFailure(GoldenComparisonRefusal.MissingGolden,
                    $"golden '{name}' missing at {path}. Run with KE_GPU_TESTS=1 KE_UPDATE_GOLDENS=1 to generate it. " +
                    $"Captured frame written to: {gotPath}")
                {
                    GotPath = gotPath,
                };
            }
            float[] golden = Deserialize(File.ReadAllText(path));
            Assert.True(golden.Length == grid.Length,
                $"golden '{name}' has {golden.Length / 3} cells, expected {grid.Length / 3}. Re-bake with KE_UPDATE_GOLDENS=1.");

            // Collect the worst offenders for a useful failure message.
            var comparison = KhaozEngine.Imaging.GoldenGrid.Compare(grid, golden, Tolerance);
            var offenders = comparison.Offenders;
            float worst = comparison.WorstDiff;

            // RECORDED ON EVERY COMPARE, PASS INCLUDED, which is the whole point: rollout gate 1 of the native
            // Direct3D 11 backend wants the observed worst-cell delta of the 36 goldens from a GREEN run, and a
            // green run is exactly the one that used to compute this number and drop it. See GoldenDeltaLog.
            GoldenDeltaLog.Append(evidenceDir, backend, name, worst);

            if (offenders.Count > 0)
            {
                var sb = new StringBuilder();
                sb.Append($"golden '{name}' regressed: {offenders.Count} channel(s) over tol {Tolerance:0.###} ")
                  .Append($"(worst abs diff {worst:0.###}). Top cells (cx,cy ch got/want):\n");
                int show = Math.Min(8, offenders.Count);
                for (int k = 0; k < show; k++)
                {
                    var off = offenders[k];
                    int cx = off.Cell % GridW, cy = off.Cell / GridW;
                    string chN = off.Channel == 0 ? "R" : off.Channel == 1 ? "G" : "B";
                    sb.Append($"  ({cx},{cy}) {chN} got {off.Got:0.###} want {off.Want:0.###} (diff {off.Diff:0.###})\n");
                }

                // Viewable evidence: the captured frame, the golden reconstructed as an image, and a diff heat map.
                string gotPath = WriteEvidence(evidenceDir, name, backend, "got", rgba, w, h);
                string wantPath = WriteEvidence(evidenceDir, name, backend, "want", GridToImage(golden, w, h), w, h);
                string diffPath = WriteEvidence(evidenceDir, name, backend, "diff", DiffHeatMap(grid, golden, w, h), w, h);
                sb.Append("Evidence PNGs:\n")
                  .Append("  got:  ").Append(gotPath).Append('\n')
                  .Append("  want: ").Append(wantPath).Append('\n')
                  .Append("  diff: ").Append(diffPath).Append('\n');
                sb.Append("Re-bake intentionally with KE_GPU_TESTS=1 KE_UPDATE_GOLDENS=1 if the change is expected.");
                return new GoldenComparisonFailure(GoldenComparisonRefusal.ImageRegressed, sb.ToString())
                {
                    GotPath = gotPath,
                    WantPath = wantPath,
                    DiffPath = diffPath,
                };
            }
            return null;
        }

        /// <summary>Encode <paramref name="rgba"/> (w x h RGBA8) to <c>&lt;dir&gt;/&lt;name&gt;.&lt;backend&gt;.&lt;kind&gt;.png</c> and return the path.</summary>
        internal static string WriteEvidence(string dir, string name, string backend, string kind, byte[] rgba, int w, int h)
        {
            Directory.CreateDirectory(dir);
            string p = Path.Combine(dir, $"{name}.{backend}.{kind}.png");
            KhaozEngine.Imaging.PngWriter.Save(p, rgba, w, h);
            return p;
        }

        /// <summary>
        /// Reconstruct a <see cref="GridW"/>x<see cref="GridH"/> golden grid (3 floats/cell, 0..1) into a
        /// <paramref name="w"/>x<paramref name="h"/> RGBA8 image, each cell painted as a flat nearest-neighbour
        /// block, so it lines up dimensionally with the captured frame. Delegates to
        /// <see cref="KhaozEngine.Imaging.GoldenGrid.GridToImage"/>.
        /// </summary>
        static byte[] GridToImage(float[] grid, int w, int h)
            => KhaozEngine.Imaging.GoldenGrid.GridToImage(grid, w, h, GridW, GridH);

        /// <summary>
        /// Build a <paramref name="w"/>x<paramref name="h"/> per-cell diff heat map: black for zero diff, scaling
        /// to full red at/above 2x <see cref="Tolerance"/> (max channel abs diff of the cell). Cells over
        /// tolerance are painted full-saturation red with a black inner border so they are unmistakable.
        /// Delegates to <see cref="KhaozEngine.Imaging.GoldenGrid.DiffHeatMap"/>.
        /// </summary>
        static byte[] DiffHeatMap(float[] got, float[] golden, int w, int h)
            => KhaozEngine.Imaging.GoldenGrid.DiffHeatMap(got, golden, w, h, GridW, GridH, Tolerance);

        static string Serialize(float[] grid)
            => KhaozEngine.Imaging.GoldenGrid.Serialize(grid, GridW, GridH);

        static float[] Deserialize(string text)
            => KhaozEngine.Imaging.GoldenGrid.Deserialize(text);

        /// <summary>
        /// Resolve <c>Gpu/goldens/&lt;name&gt;.&lt;backend&gt;.txt</c> next to this source file, where
        /// <c>&lt;backend&gt;</c> is the active <see cref="KhaozEngine.Gpu.GpuBackendSelector.Select()"/> result
        /// mapped through <see cref="GoldenBackendToken"/> (metal / metal-native / vulkan / vulkan-native /
        /// direct3d11 / direct3d11-native / opengl). Each rendering API gets its own reference grid because a
        /// software rasterizer (lavapipe, WARP) won't match Metal pixel-for-pixel, and since <c>17.41.0</c> each
        /// IMPLEMENTATION of an API gets one too, seeded as a byte-identical copy of the incumbent's. Using
        /// <see cref="CallerFilePathAttribute"/> makes the path independent of <c>dotnet test</c>'s working
        /// directory and the build output layout, so generated references and checks always hit the committed
        /// source tree.
        /// </summary>
        public static string GoldenPath(string name, [CallerFilePath] string thisFile = "")
        {
            // Through GoldenBackendToken, the same as the compare/bake site above. These are the TWO places the
            // kind becomes a filename, and a copy that derived it differently would have a bake path and a compare
            // path disagreeing about which family a backend belongs to.
            string backend = GoldenBackendToken(KhaozEngine.Gpu.GpuBackendSelector.Select());
            return Path.Combine(GoldenDir(thisFile), name + "." + backend + ".txt");
        }

        /// <summary>The committed goldens directory next to this source file (<c>Gpu/goldens/</c>).</summary>
        static string GoldenDir([CallerFilePath] string thisFile = "")
            => Path.Combine(Path.GetDirectoryName(thisFile)!, "goldens");

        /// <summary>
        /// Where failure-evidence PNGs are written: the <c>KE_GOLDEN_EVIDENCE_DIR</c> env var if set, else
        /// <c>Gpu/goldens-evidence/</c> next to this source file (via <see cref="CallerFilePathAttribute"/>, the
        /// same working-dir-independent technique as <see cref="GoldenPath"/>). The default dir is gitignored.
        /// </summary>
        internal static string EvidenceDir([CallerFilePath] string thisFile = "")
        {
            string? env = Environment.GetEnvironmentVariable("KE_GOLDEN_EVIDENCE_DIR");
            if (!string.IsNullOrEmpty(env)) return env;
            return Path.Combine(Path.GetDirectoryName(thisFile)!, "goldens-evidence");
        }
    }
}
