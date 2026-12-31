using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>One cell of a follow fact over a set of jitter start phases: the measure at each phase (a trail's
    /// excess, a line's worst share or a stop's worst margin in thousandths) and the fact's bound there.</summary>
    internal sealed record PhaseSweep(string Cell, int[] Phases, int[] Values, int[] Bounds, bool AtLeast = false)
    {
        /// <summary>The worst value over the phases: the most excess, or the least share.</summary>
        public int Worst => AtLeast ? Values.Min() : Values.Max();

        public int WorstPhase => Phases[Array.IndexOf(Values, Worst)];

        /// <summary>The phases whose value passes their bound.</summary>
        public int Over => Values.Where((v, i) => AtLeast ? v < Bounds[i] : v > Bounds[i]).Count();

        public string Row(string family) =>
            $"| {family} | {Cell} | {(AtLeast ? Bounds.Max() : Bounds.Min())} | {Phases.Length} | {Over} | {Worst} "
            + $"| {WorstPhase} | {Values[0]} | {string.Join(" ", Values)} |";

        public const string Header = "| Family | Cell | Bound | Phases | Over | Worst | Worst phase | Phase 0 "
            + "| By phase |";
    }

    /// <summary>
    /// The follow facts across the jitter phase a walk starts on
    /// (<see href="https://github.com/APKiwiOrg/KhaozEngine/issues/1207">#1207</see>). The trail behind a followed
    /// edge at Quality and below depends on it, and each follow fact starts on one phase. So each cell here is run from
    /// a set of start phases (<see cref="TemporalFixture.SkipPhases"/>), every phase of its preset's jitter sequence
    /// (<see cref="PhaseCount"/>) for the cells a phase moves most and their neighbours, and four phases a quarter
    /// sequence apart for the rest, and read against the fact's own bound at each phase. Each table prints every
    /// cell's worst value over its phases, the phases over its bound, and the value at each phase, and holds every
    /// cell within its bound from every phase run. Those bounds are regression bounds set from the worst over the
    /// phases, not acceptance 3 where the phase breaks it: within the reconstruction's reach of a followed edge a
    /// pixel keeps one history, which either holds the edge's anti-aliasing in place or shows the ground or wall
    /// passing under it, and the jitter decides which. A history for the edge's coverage apart from the surface under
    /// it is the fix (<see href="https://github.com/APKiwiOrg/KhaozEngine/issues/1191">#1191</see>). A cell run from
    /// four phases may read more from another. By default each table runs a few cells, and with
    /// <c>KE_TEMPORAL_ACCEPTANCE_TABLE=1</c> every cell its fact holds. HDR is off, the sharpen is at its default, and
    /// the measured values are Metal on Apple silicon.
    /// <para>
    /// A follow trail is read in two regions. Near the edge: every pixel the followed object uncovered but those
    /// within one display pixel of it now. Below Native that region lies within the reconstruction's reach, so it also
    /// reads the current frame's own spread of the object's texel onto the ground or wall, which no history removes:
    /// the orthographic walk rendered with no history at all reads up to 60 there at Performance and 1.5 display
    /// pixels a frame. Past the reach: only the pixels more than
    /// <see cref="TemporalFollowCameraRuns.SpillPixels"/> from the object now, 3 display pixels at Quality, 4 at
    /// Performance and 6 at UltraPerformance, where the reconstruction cannot spread its texel and only a history
    /// kept from it can leave its colour. Each walk at Quality and Performance prints both, the second beside the
    /// first, and so does each UltraPerformance walk the past-the-reach fact holds.
    /// </para>
    /// </summary>
    public sealed partial class TemporalFollowPhaseGpuTests(TemporalFollowRuns runs, ITestOutputHelper output)
        : IClassFixture<TemporalFollowRuns>
    {
        const TemporalUpscale N = TemporalUpscale.Native, Q = TemporalUpscale.Quality,
            P = TemporalUpscale.Performance, U = TemporalUpscale.UltraPerformance;
        const float B = TemporalPerspectiveFollowGpuTests.BootPitch, L = TemporalPerspectiveFollowGpuTests.LowPitch;
        const FollowHeading A = FollowHeading.Away, S = FollowHeading.Sideways, T = FollowHeading.Towards;

        static readonly float[] Speeds = { 0.5f, 1f, 1.5f, 2f, 2.5f, 3f };
        static readonly FollowHeading[] Headings = { A, S, T };

        static bool FullTable => TemporalStabilityRuns.FullTable;

        TemporalHistoryDetail _detail;

        TemporalFollowCameraRuns Ortho => runs.Ortho.For(_detail);

        TemporalPerspectiveFollowRuns Perspective => runs.Perspective.For(_detail);

        TemporalFollowLinesRuns Lines => runs.Lines.For(_detail);

        TemporalFollowStopRuns Stops => runs.Stops.For(_detail);

        /// <summary>The length of <paramref name="preset"/>'s jitter sequence at 320 x 180: 8 at Native, 18 at Quality,
        /// 32 at Performance and 72 at UltraPerformance.</summary>
        internal static int PhaseCount(TemporalUpscale preset) =>
            TemporalJitter.PhaseCount(TemporalSettings.DisplayOverInternal(preset));

        /// <summary>Every start phase of <paramref name="preset"/>'s sequence, or four a quarter sequence
        /// apart.</summary>
        internal static int[] Phases(TemporalUpscale preset, bool every)
        {
            int count = PhaseCount(preset);
            return every ? Enumerable.Range(0, count).ToArray()
                : new[] { 0, count / 4, count / 2, 3 * count / 4 };
        }

        // The orthographic walks run from every phase: every Native walk, the Quality and Performance walks the phase
        // moves most and their neighbours, and two at UltraPerformance.
        static bool OrthoEvery(TemporalUpscale preset, float speed) => preset switch
        {
            N => true,
            Q or P => speed <= 2f,
            _ => speed is 1f or 2f,
        };

        // The perspective walks run from every phase: the Native walks over acceptance 3, and at the other presets the
        // walks the phase moves most and their neighbours.
        static readonly (float Pitch, FollowHeading Heading, float Speed, TemporalUpscale Preset)[] PerspectiveEvery =
        {
            (B, A, 1f, N), (L, S, 0.5f, N), (L, S, 1f, N),
            (B, A, 1f, Q), (B, T, 1f, Q), (B, S, 2f, Q), (L, A, 1f, Q), (L, A, 1.5f, Q),
            (B, T, 1f, P), (B, T, 1.5f, P), (B, T, 2f, P), (B, T, 2.5f, P), (B, S, 2.5f, P), (L, A, 0.5f, P),
            (L, A, 1.5f, P), (L, S, 3f, P),
            (B, A, 2f, U), (B, T, 1f, U), (L, S, 1.5f, U),
        };

        static void Header(ITestOutputHelper output, string what)
        {
            output.WriteLine(what);
            output.WriteLine(PhaseSweep.Header);
            output.WriteLine("|" + string.Concat(Enumerable.Repeat(" --- |", 9)));
        }

        void Footer(ITestOutputHelper output, List<PhaseSweep> sweeps, double seconds)
        {
            int runs = sweeps.Sum(s => s.Phases.Length);
            output.WriteLine($"{sweeps.Count(s => s.Over == 0)} of {sweeps.Count} cells within their bound at every "
                + $"phase, {runs} runs in {seconds:0.0} s");
            output.WriteLine(FullTable ? "the full table"
                : $"the default cells only. Set {TemporalStabilityRuns.TableVariable}=1 for the full table");
        }

        // The full table reads every run, so it draws every cold floor.
        static FollowBoundTest? Over(Func<int, int> bound, Func<int, int?> pastBound) => FullTable ? null
            : (near, past) => near.Total.Excess > bound(near.Total.Checked)
                || past.Total.Excess > pastBound(past.Total.Checked);

        /// <summary>A walk's trail past the reconstruction's reach over its start phases
        /// (<see cref="TemporalFollowCameraRuns.BeyondSpill"/>), at Quality, Performance and UltraPerformance, against
        /// the past-the-reach fact's bound over a region of so many pixels. Null at Native, where no pixel lies past
        /// the reach at any phase, and where the fact holds no bound.</summary>
        PhaseSweep? PastTheReach(string cell, TemporalUpscale preset, int[] phases, Func<int, CrossingTrail> beyond,
            Func<int, int?> bound)
        {
            if (preset == N) return null;
            CrossingTrail[] runs = phases.Select(beyond).ToArray();
            if (runs.All(c => c.Total.Checked == 0))
            {
                output.WriteLine($"{cell} past the reach: nothing lies there at any phase");
                return null;
            }
            int?[] bounds = runs.Select(c => bound(c.Total.Checked)).ToArray();
            if (bounds.Any(b => b is null)) return null;
            return new PhaseSweep($"{cell} past the reach", phases, runs.Select(c => c.Total.Excess).ToArray(),
                bounds.Select(b => b!.Value).ToArray());
        }

        /// <summary>Every orthographic follow walk at Native (<see cref="TemporalFollowCameraRuns"/>) over its start
        /// phases, the trail near the edge against the bound of <see cref="TemporalFollowCameraGpuTests.Walks"/>.
        /// By default the walk at 1 display pixel a frame. Split from Quality so the GPU matrix can schedule the
        /// presets on different shards (#1458).</summary>
        [GpuTheory, TemporalHistoryModeData]
        public void The_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Native(
            TemporalHistoryDetail detail) =>
            OrthographicTable(detail, N);

        /// <summary>The orthographic walks at Quality with Fine history. A CI shard holds whole methods, so each detail has one.</summary>
        [GpuFact]
        public void The_fine_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Quality() =>
            OrthographicTable(TemporalHistoryDetail.Fine, Q);

        /// <summary>The orthographic walks at Quality with Display history.</summary>
        [GpuFact]
        public void The_display_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Quality() =>
            OrthographicTable(TemporalHistoryDetail.Display, Q);

        /// <summary>The orthographic walks at Performance and UltraPerformance with Fine history.</summary>
        [GpuFact]
        public void The_fine_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Performance_and_Ultra() =>
            OrthographicTable(TemporalHistoryDetail.Fine, P, U);

        /// <summary>The orthographic walks at Performance and UltraPerformance with Display history.</summary>
        [GpuFact]
        public void The_display_orthographic_follow_holds_its_bounds_from_every_start_phase_at_Performance_and_Ultra() =>
            OrthographicTable(TemporalHistoryDetail.Display, P, U);

        void OrthographicTable(TemporalHistoryDetail detail, params TemporalUpscale[] presets)
        {
            _detail = detail;
            double before = Ortho.Seconds;
            Header(output, $"orthographic follow at {string.Join(" and ", presets)} over jitter start phases (#1207), "
                + "regression bounds");
            var sweeps = new List<PhaseSweep>();
            foreach (TemporalUpscale preset in presets)
                foreach (float speed in Speeds)
                {
                    bool every = OrthoEvery(preset, speed);
                    bool asserted = speed == 1f && preset != U || preset == Q && speed == 0.5f;
                    if (!FullTable && !asserted) continue;
                    int[] phases = Phases(preset, every);
                    int Bound(int count) => TemporalFollowCameraGpuTests.Bound(preset, speed, count, _detail)!.Value;
                    int? PastBound(int count) => TemporalFollowCameraGpuTests.SpillBound(preset, speed, count, _detail);
                    FollowBoundTest? over = Over(Bound, PastBound);
                    CrossingTrail[] runs = phases.Select(p => Ortho.Run(preset, speed, phase: p, over: over)).ToArray();
                    foreach (CrossingTrail c in runs)
                        Assert.True(c.Total.Checked > 0, $"{c.Name}: the trail region measured nothing");
                    sweeps.Add(new PhaseSweep($"{preset} {speed}", phases, runs.Select(c => c.Total.Excess).ToArray(),
                        runs.Select(c => Bound(c.Total.Checked)).ToArray()));
                    output.WriteLine(sweeps[^1].Row("ortho"));
                    if (PastTheReach($"{preset} {speed}", preset, phases,
                        p => Ortho.BeyondSpill(preset, speed, phase: p, over: over), PastBound) is not { } past) continue;
                    sweeps.Add(past);
                    output.WriteLine(past.Row("ortho"));
                }
            Footer(output, sweeps, Ortho.Seconds - before);
            Hold(sweeps, "the orthographic follow");
        }

        /// <summary>Every perspective follow walk at Native and Quality (<see cref="TemporalPerspectiveFollowRuns"/>)
        /// over its start phases, the trail near the edge against the bound of the perspective follow fact, and beside
        /// it on Quality the trail past the reconstruction's reach against acceptance 3 of its region. By default the
        /// low pitch walking away at 1 display pixel a frame on Quality and the boot pitch walking away at 1 on
        /// Native.</summary>
        [GpuTheory, TemporalHistoryModeData]
        public void The_perspective_follow_holds_its_bounds_from_every_start_phase_at_Native_and_Quality(
            TemporalHistoryDetail detail) =>
            PerspectiveTable(detail, new[] { N, Q }, (B, A, 1f, N), (L, A, 1f, Q));

        /// <summary>The perspective walks at Performance and UltraPerformance with Fine history.</summary>
        [GpuFact]
        public void The_fine_perspective_follow_holds_its_bounds_from_every_start_phase_at_Performance_and_Ultra() =>
            PerspectiveTable(TemporalHistoryDetail.Fine, new[] { P, U }, (B, T, 2f, P), (B, A, 2f, U));

        /// <summary>The perspective walks at Performance and UltraPerformance with Display history.</summary>
        [GpuFact]
        public void The_display_perspective_follow_holds_its_bounds_from_every_start_phase_at_Performance_and_Ultra() =>
            PerspectiveTable(TemporalHistoryDetail.Display, new[] { P, U }, (B, T, 2f, P), (B, A, 2f, U));

        void PerspectiveTable(TemporalHistoryDetail detail, TemporalUpscale[] presets,
            params (float Pitch, FollowHeading Heading, float Speed, TemporalUpscale Preset)[] defaults)
        {
            _detail = detail;
            double before = Perspective.Seconds;
            Header(output, $"perspective follow at {string.Join(" and ", presets)} over jitter start phases (#1207), "
                + "regression bounds");
            var sweeps = new List<PhaseSweep>();
            foreach (TemporalUpscale preset in presets)
                foreach (float pitch in new[] { B, L })
                    foreach (FollowHeading heading in Headings)
                        foreach (float speed in Speeds)
                        {
                            var cell = (pitch, heading, speed, preset);
                            if (!FullTable && !defaults.Contains(cell)) continue;
                            int[] phases = Phases(preset, PerspectiveEvery.Contains(cell)
                                && (FullTable || preset != U));
                            int Bound(int count) =>
                                TemporalPerspectiveFollowGpuTests.Bound(pitch, heading, speed, preset, count);
                            int? PastBound(int count) =>
                                TemporalPerspectiveFollowGpuTests.ReachBound(pitch, heading, speed, preset, count);
                            FollowBoundTest? over = Over(Bound, PastBound);
                            CrossingTrail[] runs = phases
                                .Select(p => Perspective.Run(preset, speed, pitch, heading, phase: p, over: over)).ToArray();
                            foreach (CrossingTrail c in runs)
                                Assert.True(c.Total.Checked > 0, $"{c.Name}: the trail region measured nothing");
                            string name = $"{(pitch == B ? "boot" : "low")} {heading} {speed} {preset}";
                            sweeps.Add(new PhaseSweep(name, phases, runs.Select(c => c.Total.Excess).ToArray(),
                                runs.Select(c => Bound(c.Total.Checked)).ToArray()));
                            output.WriteLine(sweeps[^1].Row("perspective"));
                            if (PastTheReach(name, preset, phases,
                                p => Perspective.BeyondSpill(preset, speed, pitch, heading, phase: p, over: over),
                                PastBound) is not { } past) continue;
                            sweeps.Add(past);
                            output.WriteLine(past.Row("perspective"));
                        }
            Footer(output, sweeps, Perspective.Seconds - before);
            Hold(sweeps, "the perspective follow");
        }
    }
}
