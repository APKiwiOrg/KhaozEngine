using System;
using System.IO;
using System.Linq;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D
{
    /// <summary>
    /// The frozen D oracle cannot drift. Its texts hash to the pins taken from production at 583a3ae7b, and the shipped
    /// D rewrite turns every program the resolve renderer and its split compile into the program D shipped, the first
    /// pass and the depth store included. D prime is that program with production's lock release helper. Device-free.
    /// </summary>
    public sealed class TemporalVisibilityFrozenDTests
    {
        // Every program the renderer compiles that carries the visibility release: the fused resolve and the split's
        // second pass, at both precisions, upscaling and at the display's own size.
        static readonly string[] ReleasePrograms =
        [
            ShaderSources.TemporalResolveFrag, ShaderSources.TemporalResolveHalfFrag,
            ShaderSources.TemporalAccumulateFrag, ShaderSources.TemporalAccumulateHalfFrag,
            ShaderSources.TemporalAccumulateAtDisplaySizeFrag, ShaderSources.TemporalAccumulateAtDisplaySizeHalfFrag,
        ];

        /// <summary>Permanent. The fixture is the text D shipped, whatever production becomes.</summary>
        [Fact]
        public void FrozenDTextHashesToTheShippedDPin()
        {
            Assert.Equal(TemporalVisibilityFrozenD.VisibilitySha256,
                TemporalVisibilityFrozenD.Sha256(TemporalVisibilityFrozenD.VisibilityGlsl));
            Assert.Equal(TemporalVisibilityFrozenD.CallSiteSha256,
                TemporalVisibilityFrozenD.Sha256(TemporalVisibilityFrozenD.CallSiteGlsl));
            Assert.Equal(TemporalVisibilityFrozenD.HoldReleaseSha256,
                TemporalVisibilityFrozenD.Sha256(TemporalVisibilityFrozenD.HoldReleaseGlsl));
            Assert.Equal(TemporalVisibilityFrozenD.LockReleaseSha256,
                TemporalVisibilityFrozenD.Sha256(TemporalVisibilityFrozenD.LockReleaseGlsl));
        }

        /// <summary>Permanent. The first pass, surface and fused entry pieces are the text D shipped.</summary>
        [Fact]
        public void FrozenDMaskPiecesHashToTheShippedDPins()
        {
            Assert.Equal(7, TemporalVisibilityFrozenDMask.All.Length);
            foreach (TemporalVisibilityFrozenDMask.Hunk hunk in TemporalVisibilityFrozenDMask.All)
            {
                Assert.True(hunk.Sha256 == TemporalVisibilityFrozenD.Sha256(hunk.D), $"{hunk.Name} is not D's text");
                Assert.StartsWith(hunk.FirstLine, hunk.D, StringComparison.Ordinal);
                Assert.EndsWith(hunk.LastLine, hunk.D, StringComparison.Ordinal);
            }
        }

        /// <summary>Every program the shipped D rig compiles is the program D shipped at 583a3ae7b, byte for byte. The
        /// split's first pass is the one the current mask moved into, and it is D's again.</summary>
        [Theory]
        [MemberData(nameof(RigPrograms))]
        public void TheDRewriteIsTheProgramDShipped(string program, string sha256)
        {
            string legacy = TemporalVisibilityFrozenD.ToShippedD(Program(program));
            var (role, half) = FrozenRole(program);
            string materialized = TemporalVisibilityFrozenDClosure.Fragment(role, half,
                TemporalVisibilityFrozenDClosure.Lock.Precise);
            Assert.Equal(sha256, TemporalVisibilityFrozenD.Sha256(materialized));
            Assert.Equal(legacy, materialized);
        }

        /// <summary>D prime is the program D shipped with production's lock release helper in place of D's, and
        /// nothing else apart.</summary>
        [Theory]
        [MemberData(nameof(RigProgramNames))]
        public void DPrimeDiffersFromShippedDInTheLockReleaseHelperAlone(string program)
        {
            string prime = TemporalVisibilityFrozenD.ToD(Program(program));
            string shipped = TemporalVisibilityFrozenD.ToShippedD(Program(program));
            var (role, half) = FrozenRole(program);
            string materialized = TemporalVisibilityFrozenDClosure.Fragment(role, half,
                TemporalVisibilityFrozenDClosure.Lock.Ordered);
            Assert.Equal(prime, materialized);
            if (role is not (TemporalVisibilityFrozenDClosure.Role.Prepare or TemporalVisibilityFrozenDClosure.Role.DepthStore))
                AssertFxcSourcePin(program, materialized);
            int helpers = Count(prime, ShaderSources.TemporalLockReleaseGlsl);
            Assert.Equal(helpers, Count(shipped, TemporalVisibilityFrozenD.LockReleaseGlsl));
            Assert.Equal(prime.Replace(ShaderSources.TemporalLockReleaseGlsl, TemporalVisibilityFrozenD.LockReleaseGlsl,
                StringComparison.Ordinal), shipped);
            Assert.DoesNotContain("temporalOrdered", shipped, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"\bprecise\b", prime);
            Assert.True(helpers == (Program(program).Contains("temporalReleaseLock(", StringComparison.Ordinal) ? 1 : 0),
                $"{program}: {helpers} lock release helpers in D prime");
        }

        [Theory]
        [MemberData(nameof(RigProgramNames))]
        public void MaterializedPrecisionFloorReplaysBothLegacyLocks(string program)
        {
            var (role, half) = FrozenRole(program);
            string source = Program(program);
            bool fixedPass = role is TemporalVisibilityFrozenDClosure.Role.Prepare or TemporalVisibilityFrozenDClosure.Role.DepthStore;
            string ApplyFloor(string fragment) => fixedPass ? fragment : TemporalVisibilityFrozenDLaterChanges.WithPrecisionFloor(fragment);
            Assert.Equal(ApplyFloor(TemporalVisibilityFrozenD.ToShippedD(source)),
                TemporalVisibilityFrozenDClosure.Fragment(role, half, TemporalVisibilityFrozenDClosure.Lock.Precise,
                    precisionFloor: true));
            Assert.Equal(ApplyFloor(TemporalVisibilityFrozenD.ToD(source)),
                TemporalVisibilityFrozenDClosure.Fragment(role, half, TemporalVisibilityFrozenDClosure.Lock.Ordered,
                    precisionFloor: true));
        }

        [Fact]
        public void PrecisionFloorRefusesAChangedAccumulationAnchor()
        {
            string source = TemporalVisibilityFrozenDClosure.Fragment(TemporalVisibilityFrozenDClosure.Role.Resolve,
                half: false, TemporalVisibilityFrozenDClosure.Lock.Ordered);
            string changed = source.Replace("excess.x *= 1.0 - hold;", "excess.x *= 0.0;", StringComparison.Ordinal);
            Assert.NotEqual(source, changed);
            Assert.Throws<InvalidOperationException>(() => TemporalVisibilityFrozenDLaterChanges.WithPrecisionFloor(changed));
        }

        [Fact]
        public void TheMaterializedDecisionPairReplaysTheLegacyCompilerInputs()
        {
            Assert.Equal(ShaderSources.FullscreenVert, TemporalVisibilityFrozenDClosure.FullscreenVertex);
            Assert.Equal(TemporalVisibilityEquivalenceProbe.DSource.Replace("\r\n", "\n", StringComparison.Ordinal),
                TemporalVisibilityFrozenDClosure.Decision);
        }

        [Fact]
        public void TheMaterializedFxcDecisionMatchesItsHistoricalCompilerInput()
        {
            string frozen = TemporalVisibilityFrozenDClosure.FxcDecision;
            Assert.Equal(D3D11FxcValidationTests.DHelperProgram.Replace("\r\n", "\n", StringComparison.Ordinal), frozen);
            AssertFxcSourcePin("DecisionHelper", frozen);
        }

        static void AssertFxcSourcePin(string program, string materialized)
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "taa-visibility-dxbc", program + ".d.glsl.sha256");
            Assert.Equal(File.ReadAllText(path).Trim(), TemporalVisibilityFrozenD.Sha256(materialized));
        }

        [Fact]
        public void TheShippedDRewriteRefusesAProgramWithALostHelper()
        {
            string lostHelper = ShaderSources.TemporalAccumulateFrag.Replace(ShaderSources.TemporalLockReleaseGlsl,
                TemporalVisibilityFrozenD.LockReleaseGlsl, StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() => TemporalVisibilityFrozenD.ToShippedD(lostHelper));
        }

        [Fact]
        public void TheDPrepareProgramIsTheOneDShipped()
        {
            string d = TemporalVisibilityFrozenD.ToShippedD(ShaderSources.TemporalPrepareFrag);
            Assert.Equal(TemporalVisibilityFrozenDMask.ProgramSha256.Single(p => p.Program
                == nameof(ShaderSources.TemporalPrepareFrag)).Sha256, TemporalVisibilityFrozenD.Sha256(d));
            Assert.DoesNotContain("temporalVisibilityCurrent", d, StringComparison.Ordinal);
            Assert.Contains(TemporalVisibilityFrozenDMask.PassOne.D, d, StringComparison.Ordinal);
            Assert.NotEqual(ShaderSources.TemporalPrepareFrag, d);
        }

        public static TheoryData<string> RigProgramNames()
        {
            var data = new TheoryData<string>();
            foreach ((string program, _) in TemporalVisibilityFrozenDMask.ProgramSha256) data.Add(program);
            return data;
        }

        public static TheoryData<string, string> RigPrograms()
        {
            var data = new TheoryData<string, string>();
            foreach ((string program, string sha256) in TemporalVisibilityFrozenDMask.ProgramSha256) data.Add(program, sha256);
            return data;
        }

        static (TemporalVisibilityFrozenDClosure.Role Role, bool Half) FrozenRole(string program) => program switch
        {
            nameof(ShaderSources.TemporalPrepareFrag) => (TemporalVisibilityFrozenDClosure.Role.Prepare, false),
            nameof(ShaderSources.TemporalDepthStoreFrag) => (TemporalVisibilityFrozenDClosure.Role.DepthStore, false),
            nameof(ShaderSources.TemporalResolveFrag) => (TemporalVisibilityFrozenDClosure.Role.Resolve, false),
            nameof(ShaderSources.TemporalResolveHalfFrag) => (TemporalVisibilityFrozenDClosure.Role.Resolve, true),
            nameof(ShaderSources.TemporalAccumulateFrag) => (TemporalVisibilityFrozenDClosure.Role.Accumulate, false),
            nameof(ShaderSources.TemporalAccumulateHalfFrag) => (TemporalVisibilityFrozenDClosure.Role.Accumulate, true),
            nameof(ShaderSources.TemporalAccumulateAtDisplaySizeFrag)
                => (TemporalVisibilityFrozenDClosure.Role.AccumulateDisplay, false),
            nameof(ShaderSources.TemporalAccumulateAtDisplaySizeHalfFrag)
                => (TemporalVisibilityFrozenDClosure.Role.AccumulateDisplay, true),
            _ => throw new ArgumentOutOfRangeException(nameof(program)),
        };

        static string Program(string name) => name switch
        {
            nameof(ShaderSources.TemporalPrepareFrag) => ShaderSources.TemporalPrepareFrag,
            nameof(ShaderSources.TemporalResolveFrag) => ShaderSources.TemporalResolveFrag,
            nameof(ShaderSources.TemporalResolveHalfFrag) => ShaderSources.TemporalResolveHalfFrag,
            nameof(ShaderSources.TemporalAccumulateFrag) => ShaderSources.TemporalAccumulateFrag,
            nameof(ShaderSources.TemporalAccumulateHalfFrag) => ShaderSources.TemporalAccumulateHalfFrag,
            nameof(ShaderSources.TemporalAccumulateAtDisplaySizeFrag) => ShaderSources.TemporalAccumulateAtDisplaySizeFrag,
            nameof(ShaderSources.TemporalAccumulateAtDisplaySizeHalfFrag)
                => ShaderSources.TemporalAccumulateAtDisplaySizeHalfFrag,
            nameof(ShaderSources.TemporalDepthStoreFrag) => ShaderSources.TemporalDepthStoreFrag,
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "not a program the rig compiles"),
        };

        [Fact]
        public void TheDRewriteCarriesTheFrozenTextIntoEveryReleaseProgram()
        {
            foreach (string program in ReleasePrograms)
            {
                string d = TemporalVisibilityFrozenD.ToD(program);
                Assert.Equal(1, Count(d, TemporalVisibilityFrozenD.VisibilityGlsl));
                Assert.Equal(1, Count(d, TemporalVisibilityFrozenD.CallSiteGlsl));
                Assert.Equal(1, Count(d, TemporalVisibilityFrozenD.HoldReleaseGlsl));
            }
            Assert.Equal(ShaderSources.TemporalDepthStoreFrag,
                TemporalVisibilityFrozenD.ToD(ShaderSources.TemporalDepthStoreFrag));
        }

        [Fact]
        public void TheDRewriteRefusesAProgramWithALostAnchor()
        {
            string lostHold = ShaderSources.TemporalAccumulateFrag.Replace(TemporalVisibilityFrozenD.ProductionHoldRelease,
                "    if (released) hold = 0.0;", StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() => TemporalVisibilityFrozenD.ToD(lostHold));
            string lostHelper = ShaderSources.TemporalAccumulateFrag.Replace(ShaderSources.TemporalVisibilityGlsl, "\n",
                StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() => TemporalVisibilityFrozenD.ToD(lostHelper));
            string lostSurface = ShaderSources.TemporalAccumulateFrag.Replace(TemporalVisibilityFrozenDMask.Stored.FirstLine,
                "    s.edgeMotion = edgeMotion + 0.0;", StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() => TemporalVisibilityFrozenD.ToD(lostSurface));
            string lostMask = ShaderSources.TemporalPrepareFrag.Replace(ShaderSources.TemporalVisibilityMaskGlsl, "\n",
                StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() => TemporalVisibilityFrozenD.ToD(lostMask));
        }

        [Fact]
        public void TheMutantRewriteChangesOnlyTheCallSite()
        {
            string mutant = TemporalVisibilityFrozenD.ToMutantD(ShaderSources.TemporalAccumulateFrag,
                callSite => callSite.Replace("> VisibilityReleaseThreshold", "> 2.0", StringComparison.Ordinal));
            Assert.NotEqual(TemporalVisibilityFrozenD.ToD(ShaderSources.TemporalAccumulateFrag), mutant);
            Assert.Contains("abs(signedVisibilityChange) > 2.0", mutant, StringComparison.Ordinal);
            Assert.Equal(1, Count(mutant, TemporalVisibilityFrozenD.VisibilityGlsl));
        }

        static int Count(string text, string part)
        {
            int n = 0;
            for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0;
                 at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
                n++;
            return n;
        }
    }
}
