using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering
{
    /// <summary>The resolve's two entry points (<see cref="TemporalResolveEntry"/>). The scene chooses one per
    /// resolving render (<see cref="SelectEntry"/>) from <see cref="TemporalResolvePolicy"/>. Both write the same
    /// history pair and previous depth, so the choice may change from one frame to the next. Their histories match bit
    /// for bit wherever <c>TemporalEntryIdentityGpuTests</c> passes, which it does on Metal, on a Tesla T4 on
    /// Direct3D 11 and Vulkan, and on WARP. On a software Vulkan device (llvmpipe) the state matches and the colour
    /// stays within a measured bound. The fused entry point's
    /// objects are built on its first frame, and the split's (<see cref="TemporalSplitResolve"/>) on its first frame,
    /// whose targets it retires on any frame that does not record it.</summary>
    internal sealed partial class TemporalResolveRenderer
    {
        TemporalSplitResolve? _split;

        /// <summary>The entry point <see cref="BindInputs"/> and <see cref="Run"/> use. A renderer starts on the one
        /// <see cref="TemporalResolvePolicy.EnvironmentVariable"/> forces, else the fused one, until
        /// <see cref="SelectEntry"/>.</summary>
        internal TemporalResolveEntry Entry { get; private set; } =
            TemporalResolvePolicy.Forced ?? TemporalResolveEntry.Fused;

        /// <summary>The entry point the last <see cref="Run"/> recorded, null before the first.</summary>
        internal TemporalResolveEntry? LastEntry { get; private set; }

        /// <summary>The split's objects once built. For tests.</summary>
        internal TemporalSplitResolve? SplitResolveForTests => _split;

        /// <summary>Whether the split's targets exist.</summary>
        internal bool SplitTargetsAllocated => _split?.TargetsAllocated == true;

        /// <summary>Choose the entry point for the next <see cref="BindInputs"/> and <see cref="Run"/>. Choosing the
        /// fused one retires the split's targets and sets into <paramref name="retired"/>, so a frame that records the
        /// fused entry point holds none of them.</summary>
        internal void SelectEntry(TemporalResolveEntry entry, GpuRetireQueue retired)
        {
            Entry = entry;
            if (entry == TemporalResolveEntry.Fused) _split?.ReleaseTargets(retired);
        }

        /// <summary>The compiled programs from the most recent entry draws, in recording order.</summary>
        internal (GpuShaderProgram? First, GpuShaderProgram? Second) LastEntryProgramsForTests { get; private set; }

        /// <summary>The legacy Fine fixture sources for the last resolve.</summary>
        internal string[] LastDetailEntryFragmentsForTests()
        {
            if (_boundHistory?.DetailStore is null) throw new System.InvalidOperationException("The resolve did not bind Fine history.");
            TemporalResolvePrecision precision = TemporalResolvePrecisionPolicy.For(_gd);
            return DetailEntryFragments(_boundHistory, precision, ShaderSources.TemporalDetailResolveFragment(precision,
                _boundHistory.CaptureDetailPathForTests));
        }

        // BindInputs builds the chosen entry point's own objects after aligning visibility. A renderer used outside a scene, which
        // never selects, retires nothing, so the fused entry point there releases the split's targets by draining.
        void BindEntry(in TemporalResolveInputs inputs, TemporalHistory history, GpuRetireQueue? retired)
        {
            if (history.DetailStore is not null)
            {
                _split?.ReleaseTargets(retired);
                EnsureFused();
                return;
            }
            if (Entry == TemporalResolveEntry.Split)
            {
                _split ??= new TemporalSplitResolve(_gd, _fragmentSourceForTests, _programs.ResolveOverride);
                _split.Bind(inputs, history, _clampSampler, _resolveBuffer, VisibilityHistory, _visibilityBuffer, retired);
                return;
            }
            _split?.ReleaseTargets(retired);
            EnsureFused();
        }

        void RunSplit(IGpuCommandList cl, TemporalHistory history, TemporalVisibilityPipelinePair.Selection selection)
        {
            _split!.Profiling = Profiling;
            LastEntryProgramsForTests = _split.Record(cl, history, selection);
        }
    }
}
