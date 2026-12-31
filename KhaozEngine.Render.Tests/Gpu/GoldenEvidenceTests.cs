using System;
using System.IO;
using System.Linq;
using KhaozEngine.Render2D;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// Headless ([Fact], no GPU device) tests for the evidence-PNG side of <see cref="GoldenCompare"/>. They drive
    /// the internal <c>AssertOrUpdate</c> overload with throwaway temp directories and an explicit backend name, so
    /// they never touch the committed goldens dir and never mutate process-wide env vars.
    /// </summary>
    public sealed class GoldenEvidenceTests : IDisposable
    {
        const string Backend = "testbackend";
        readonly string _root;
        readonly string _goldenDir;
        readonly string _evidenceDir;

        public GoldenEvidenceTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "ke-golden-evidence-" + Guid.NewGuid().ToString("N"));
            _goldenDir = Path.Combine(_root, "goldens");
            _evidenceDir = Path.Combine(_root, "evidence");
            Directory.CreateDirectory(_goldenDir);
            Directory.CreateDirectory(_evidenceDir);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
            catch { /* best-effort temp cleanup */ }
        }

        // A solid w x h RGBA buffer of one color.
        static byte[] Solid(int w, int h, byte r, byte g, byte b)
        {
            var px = new byte[w * h * 4];
            for (int i = 0; i < w * h; i++)
            {
                px[i * 4] = r; px[i * 4 + 1] = g; px[i * 4 + 2] = b; px[i * 4 + 3] = 255;
            }
            return px;
        }

        // Bake a golden text for a solid color by running the internal overload in bake mode.
        void BakeSolidGolden(string name, int w, int h, byte r, byte g, byte b)
        {
            GoldenCompare.AssertOrUpdate(name, Solid(w, h, r, g, b), w, h,
                _goldenDir, _evidenceDir, Backend, updateGoldens: true);
        }

        [Fact]
        public void CompareFailure_WritesGotWantDiff_AllDecodable_AndReportsPaths()
        {
            const int w = 64, h = 36;
            const string name = "cmpfail";
            // Golden is a solid red scene; the captured frame is solid green: every cell fails.
            BakeSolidGolden(name, w, h, 220, 0, 0);
            // Bake also wrote evidence; clear it so we only see the compare-failure output.
            foreach (var f in Directory.GetFiles(_evidenceDir)) File.Delete(f);

            var failure = Assert.IsType<GoldenComparisonFailure>(
                GoldenCompare.CompareOrUpdate(name, Solid(w, h, 0, 220, 0), w, h,
                    _goldenDir, _evidenceDir, Backend, updateGoldens: false));

            string got = Path.Combine(_evidenceDir, $"{name}.{Backend}.got.png");
            string want = Path.Combine(_evidenceDir, $"{name}.{Backend}.want.png");
            string diff = Path.Combine(_evidenceDir, $"{name}.{Backend}.diff.png");

            // Exactly these three PNGs. The deltas file sits in the same directory and is filtered out here on
            // purpose: it is written by every compare rather than by a failure, so it is asserted on its own below
            // and has no business widening this list.
            var written = Directory.GetFiles(_evidenceDir, "*.png").Select(Path.GetFileName).OrderBy(x => x).ToArray();
            Assert.Equal(new[] { $"{name}.{Backend}.diff.png", $"{name}.{Backend}.got.png", $"{name}.{Backend}.want.png" }, written);

            foreach (var p in new[] { got, want, diff })
            {
                var img = ImageRgba.Load(p);
                Assert.Equal(w, img.Width);
                Assert.Equal(h, img.Height);
            }

            Assert.Equal(GoldenComparisonRefusal.ImageRegressed, failure.Reason);
            Assert.Equal(got, failure.GotPath);
            Assert.Equal(want, failure.WantPath);
            Assert.Equal(diff, failure.DiffPath);
            Assert.Throws<Xunit.Sdk.FailException>(() =>
                GoldenCompare.AssertOrUpdate(name, Solid(w, h, 0, 220, 0), w, h,
                    _goldenDir, _evidenceDir, Backend, updateGoldens: false));
        }

        [Fact]
        public void MissingGolden_WritesGotPng_AndReportsItsPath()
        {
            const int w = 64, h = 36;
            const string name = "missing";
            var failure = Assert.IsType<GoldenComparisonFailure>(
                GoldenCompare.CompareOrUpdate(name, Solid(w, h, 10, 20, 30), w, h,
                    _goldenDir, _evidenceDir, Backend, updateGoldens: false));

            string got = Path.Combine(_evidenceDir, $"{name}.{Backend}.got.png");
            Assert.True(File.Exists(got), "missing-golden path should still write got.png");
            var img = ImageRgba.Load(got);
            Assert.Equal(w, img.Width);
            Assert.Equal(h, img.Height);
            Assert.Equal(GoldenComparisonRefusal.MissingGolden, failure.Reason);
            Assert.Equal(got, failure.GotPath);
            Assert.Throws<Xunit.Sdk.FailException>(() =>
                GoldenCompare.AssertOrUpdate(name, Solid(w, h, 10, 20, 30), w, h,
                    _goldenDir, _evidenceDir, Backend, updateGoldens: false));
        }

        [Fact]
        public void BakeMode_WritesGoldenText_AndBakePng()
        {
            const int w = 64, h = 36;
            const string name = "bakes";
            GoldenCompare.AssertOrUpdate(name, Solid(w, h, 100, 150, 200), w, h,
                _goldenDir, _evidenceDir, Backend, updateGoldens: true);

            string goldenTxt = Path.Combine(_goldenDir, $"{name}.{Backend}.txt");
            string bakePng = Path.Combine(_evidenceDir, $"{name}.{Backend}.bake.png");
            Assert.True(File.Exists(goldenTxt), "bake should write the golden text");
            Assert.True(File.Exists(bakePng), "bake should write bake.png evidence");
            var img = ImageRgba.Load(bakePng);
            Assert.Equal(w, img.Width);
            Assert.Equal(h, img.Height);
        }

        /// <summary>
        /// The bake refusal, wired (decision I3). The pure decision is pinned in
        /// <c>GpuBackendKindAppendAuditTests</c>. What matters here is that a refusal actually STOPS the write and
        /// fails loudly, because the file a shared-family bake would produce is exactly the file it would then
        /// have compared against, so nothing downstream could ever notice the reference had been replaced by the
        /// run that was supposed to be checked against it.
        /// </summary>
        [Fact]
        public void ARefusedBake_WritesNothing_AndFailsSayingHowToProceed()
        {
            const int w = 64, h = 36;
            const string name = "refused";
            const string refusal = "KE_UPDATE_GOLDENS refused on TestNative: set KE_GOLDEN_FAMILY_OVERRIDE=1";

            var failure = Assert.IsType<GoldenComparisonFailure>(
                GoldenCompare.CompareOrUpdate(name, Solid(w, h, 10, 20, 30), w, h,
                    _goldenDir, _evidenceDir, Backend, updateGoldens: true, bakeRefusal: refusal));

            Assert.Equal(GoldenComparisonRefusal.BakeRefused, failure.Reason);
            Assert.Equal(refusal, failure.BakeRefusal);
            Assert.Throws<Xunit.Sdk.FailException>(() =>
                GoldenCompare.AssertOrUpdate(name, Solid(w, h, 10, 20, 30), w, h,
                    _goldenDir, _evidenceDir, Backend, updateGoldens: true, bakeRefusal: refusal));
            Assert.False(File.Exists(Path.Combine(_goldenDir, $"{name}.{Backend}.txt")),
                "a refused bake must not write the golden text");
            Assert.Empty(Directory.GetFiles(_evidenceDir));
        }

        /// <summary>A bake writes only what the native renderer drew.</summary>
        [Theory]
        [InlineData(null, true, false)]
        [InlineData("", true, false)]
        [InlineData("native", true, false)]
        [InlineData("managed", true, true)]
        [InlineData(" Managed ", true, true)]
        [InlineData(null, false, true)]
        public void ABakeIsRefusedWhenTheManagedRendererWouldDraw(string? renderer, bool cppProvider, bool refused)
            => Assert.Equal(refused, GoldenCompare.RendererBakeRefusal(renderer, cppProvider) is not null);

        /// <summary>The other half: no refusal means the bake behaves exactly as it always did, so the guard costs
        /// an ordinary rebake nothing and does not get worked around.</summary>
        [Fact]
        public void ANullRefusal_LeavesTheBakeExactlyAsItWas()
        {
            const int w = 64, h = 36;
            const string name = "allowed";
            GoldenCompare.AssertOrUpdate(name, Solid(w, h, 10, 20, 30), w, h,
                _goldenDir, _evidenceDir, Backend, updateGoldens: true, bakeRefusal: null);

            Assert.True(File.Exists(Path.Combine(_goldenDir, $"{name}.{Backend}.txt")));
        }

        [Fact]
        public void PassingCompare_WritesNoPngEvidence()
        {
            const int w = 64, h = 36;
            const string name = "passes";
            BakeSolidGolden(name, w, h, 40, 80, 120);
            foreach (var f in Directory.GetFiles(_evidenceDir)) File.Delete(f);

            // Same solid color -> passes.
            GoldenCompare.AssertOrUpdate(name, Solid(w, h, 40, 80, 120), w, h,
                _goldenDir, _evidenceDir, Backend, updateGoldens: false);

            // The deltas file is the one thing a green compare now leaves behind, and it is asserted for content
            // in its own test below. No PNG is written, which is what this one has always been about.
            Assert.Empty(Directory.GetFiles(_evidenceDir, "*.png"));
        }

        /// <summary>
        /// THE GREEN RUN IS THE ONE THE NUMBER HAS TO COME FROM, so a PASSING compare writes its worst-cell delta.
        /// Rollout gate 1 of the native Direct3D 11 backend reads the observed delta of the 36 goldens off a green
        /// CI run, and before this the number was computed on every compare and only ever survived into a failure
        /// message, which is the one run where the other goldens' headroom is unknown.
        /// </summary>
        [Fact]
        public void APassingCompare_AppendsItsWorstDeltaToTheDeltasFile()
        {
            const int w = 64, h = 36;
            const string name = "deltapass";
            BakeSolidGolden(name, w, h, 40, 80, 120);
            foreach (var f in Directory.GetFiles(_evidenceDir)) File.Delete(f);

            GoldenCompare.AssertOrUpdate(name, Solid(w, h, 40, 80, 120), w, h,
                _goldenDir, _evidenceDir, Backend, updateGoldens: false);

            string deltas = GoldenDeltaLog.PathFor(_evidenceDir, Backend);
            Assert.True(File.Exists(deltas), "a passing compare must record its delta, that is the whole point");

            string[] lines = File.ReadAllLines(deltas);
            Assert.Single(lines);
            Assert.StartsWith(name + " worst=", lines[0], StringComparison.Ordinal);

            // An identical frame against its own bake is zero difference, so the recorded number is a real
            // measurement rather than a placeholder the format would print either way.
            Assert.Equal(name + " worst=0", lines[0]);
        }

        [Fact]
        public void APassingCompare_KeepsItsPictureAndGridOnRequest()
        {
            const int w = 64, h = 36;
            const string name = "keptpass";
            BakeSolidGolden(name, w, h, 40, 80, 120);
            foreach (var f in Directory.GetFiles(_evidenceDir)) File.Delete(f);

            GoldenCompare.AssertOrUpdate(name, Solid(w, h, 40, 80, 120), w, h,
                _goldenDir, _evidenceDir, Backend, updateGoldens: false, keepPicture: true);

            Assert.True(File.Exists(Path.Combine(_evidenceDir, $"{name}.{Backend}.got.png")));
            Assert.Equal(File.ReadAllText(Path.Combine(_goldenDir, $"{name}.{Backend}.txt")),
                File.ReadAllText(Path.Combine(_evidenceDir, $"{name}.{Backend}.got.txt")));
        }

        /// <summary>The failing half, and the accumulation with it: a second compare appends rather than replacing,
        /// so one process run leaves one file holding every golden it compared.</summary>
        [Fact]
        public void AFailingCompare_AppendsItsWorstDeltaToo_BesideThePassingOne()
        {
            const int w = 64, h = 36;
            const string passing = "deltapass2";
            const string failing = "deltafail";
            BakeSolidGolden(passing, w, h, 40, 80, 120);
            BakeSolidGolden(failing, w, h, 220, 0, 0);
            foreach (var f in Directory.GetFiles(_evidenceDir)) File.Delete(f);

            GoldenCompare.AssertOrUpdate(passing, Solid(w, h, 40, 80, 120), w, h,
                _goldenDir, _evidenceDir, Backend, updateGoldens: false);
            Assert.Throws<Xunit.Sdk.FailException>(() =>
                GoldenCompare.AssertOrUpdate(failing, Solid(w, h, 0, 220, 0), w, h,
                    _goldenDir, _evidenceDir, Backend, updateGoldens: false));

            string[] lines = File.ReadAllLines(GoldenDeltaLog.PathFor(_evidenceDir, Backend));
            Assert.Equal(2, lines.Length);
            Assert.StartsWith(passing + " worst=", lines[0], StringComparison.Ordinal);
            Assert.StartsWith(failing + " worst=", lines[1], StringComparison.Ordinal);

            // Solid red against solid green moves a whole channel, so the failing line carries a large number and
            // is visibly not the passing one repeated.
            Assert.NotEqual(lines[0], lines[1]);
        }

        /// <summary>A BAKE RECORDS NO DELTA, because it compared nothing. Writing a zero there would put a number
        /// into the gate's evidence file that no comparison produced.</summary>
        [Fact]
        public void ABake_RecordsNoDelta()
        {
            const int w = 64, h = 36;
            GoldenCompare.AssertOrUpdate("deltabake", Solid(w, h, 1, 2, 3), w, h,
                _goldenDir, _evidenceDir, Backend, updateGoldens: true);

            Assert.False(File.Exists(GoldenDeltaLog.PathFor(_evidenceDir, Backend)));
        }

        [Fact]
        public void DiffHeatMap_DifferingCellIsRed_MatchingCellIsBlack()
        {
            // Build a scene where exactly one grid cell differs. Grid is 32x18; make the image big enough
            // that each cell maps to a clean block. Use w = GridW*2, h = GridH*2 so each cell is a 2x2 block.
            int w = GoldenCompare.GridW * 4;   // 128
            int h = GoldenCompare.GridH * 4;   // 72
            const string name = "onediff";

            // Golden: solid black everywhere.
            BakeSolidGolden(name, w, h, 0, 0, 0);
            foreach (var f in Directory.GetFiles(_evidenceDir)) File.Delete(f);

            // Captured: black everywhere EXCEPT one known cell (cx=5, cy=3) painted bright white.
            int diffCx = 5, diffCy = 3;
            var px = Solid(w, h, 0, 0, 0);
            int x0 = diffCx * w / GoldenCompare.GridW, x1 = (diffCx + 1) * w / GoldenCompare.GridW;
            int y0 = diffCy * h / GoldenCompare.GridH, y1 = (diffCy + 1) * h / GoldenCompare.GridH;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int i = (y * w + x) * 4;
                    px[i] = 255; px[i + 1] = 255; px[i + 2] = 255;
                }

            Assert.Throws<Xunit.Sdk.FailException>(() =>
                GoldenCompare.AssertOrUpdate(name, px, w, h,
                    _goldenDir, _evidenceDir, Backend, updateGoldens: false));

            string diff = Path.Combine(_evidenceDir, $"{name}.{Backend}.diff.png");
            var img = ImageRgba.Load(diff);

            // Sample the center of the differing cell: must be red-dominant.
            int dcx = (x0 + x1) / 2, dcy = (y0 + y1) / 2;
            int di = (dcy * img.Width + dcx) * 4;
            Assert.True(img.Pixels[di] > 128, "differing cell should be strongly red");
            Assert.True(img.Pixels[di] > img.Pixels[di + 1] && img.Pixels[di] > img.Pixels[di + 2],
                "differing cell should be red-dominant");

            // Sample a matching cell (cx=0, cy=0) center: must be black.
            int mcx = (0 * w / GoldenCompare.GridW + 1 * w / GoldenCompare.GridW) / 2;
            int mcy = (0 * h / GoldenCompare.GridH + 1 * h / GoldenCompare.GridH) / 2;
            int mi = (mcy * img.Width + mcx) * 4;
            Assert.True(img.Pixels[mi] < 16 && img.Pixels[mi + 1] < 16 && img.Pixels[mi + 2] < 16,
                "matching cell should stay black");
        }
    }
}
