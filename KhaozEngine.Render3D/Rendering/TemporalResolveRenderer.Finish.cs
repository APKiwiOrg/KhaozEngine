using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Rendering
{
    /// <summary>The finishing members on the resolve, starting with the debug views. Each evaluates the resolve's own
    /// per-pixel function over the set the resolve bound this frame and is built on first use, so a scene that asks
    /// for none of them owns none of them.</summary>
    internal sealed partial class TemporalResolveRenderer
    {
        TemporalDebugViewPass? _debugView;
        TemporalDebugViewPass? _detailDebugView;

        /// <summary>Whether the debug view pass has been built. For tests.</summary>
        internal bool DebugViewBuilt => _debugView != null || _detailDebugView != null;

        /// <summary>Replace <paramref name="target"/>'s image with <paramref name="view"/>, reading this frame's
        /// resolve inputs through <see cref="CurrentSet"/>. Does nothing before the resolve has bound a set. The
        /// caller calls it only on a render that ran <see cref="Run"/>, so the set and the uniforms are that
        /// render's.</summary>
        internal void DrawDebugView(IGpuCommandList cl, SceneDebugView view, IGpuFramebuffer target,
            GpuOutputDescription targetOutput)
        {
            if (CurrentSet is not { } set) return;
            if (_boundHistory?.DetailStore is { } detail)
            {
                (_detailDebugView ??= new TemporalDebugViewPass(_gd, ResolveLayout, FullyLitResolveLayout,
                    targetOutput, _fragmentSourceForTests, _detailLayout, _programs.ResolveOverride, _boundRetirement)).Draw(cl, view, set, target,
                        detailSet: detail.ReadSet(_boundHistory.WriteIndex));
                return;
            }
            var pass = _debugView ??= new TemporalDebugViewPass(_gd, ResolveLayout, FullyLitResolveLayout, targetOutput,
                _fragmentSourceForTests, programResolver: _programs.ResolveOverride, retired: _boundRetirement);
            bool certified = LastVisibilityDecisionSkipped;
            pass.Draw(cl, view, ResolveSet(_boundHistory!.ReadIndex, pass.UsesVisibility(certified)), target, certified);
        }

        TemporalCountProbe? _countProbe;
        TemporalCountProbe? _detailCountProbe;
        bool _lastCountsFine;
        bool _countsArmed;

        /// <summary>Whether the count probe has been built. For tests.</summary>
        internal bool CountProbeBuilt => _countProbe != null || _detailCountProbe != null;

        /// <summary>How many times the count probe's grid has been read back. For tests.</summary>
        internal int CountReadbacks => (_countProbe?.Readbacks ?? 0) + (_detailCountProbe?.Readbacks ?? 0);

        /// <summary>Arm the probe for the next resolve this renderer records.</summary>
        internal void ArmCounts() => _countsArmed = true;

        /// <summary>The last statement of the method that records the resolve draw: runs an armed probe over the
        /// set the resolve just bound. Every pass after the resolve binds its own framebuffer first, so switching
        /// to the probe's here disturbs nothing.</summary>
        void RecordFinishProbe(IGpuCommandList cl)
        {
            if (!_countsArmed || CurrentSet is not { } set) return;
            using var profile = Profiling?.Pass(cl, "display.temporal-count-probe") ?? default;
            _countsArmed = false;
            _lastCountsFine = _boundHistory?.DetailStore is not null;
            if (_boundHistory?.DetailStore is { } detail)
            {
                (_detailCountProbe ??= new TemporalCountProbe(_gd, ResolveLayout, FullyLitResolveLayout,
                    _fragmentSourceForTests, _detailLayout, _programs.ResolveOverride, _boundRetirement)).Record(cl, set,
                        detailSet: detail.ReadSet(_boundHistory.WriteIndex));
                return;
            }
            var pass = _countProbe ??= new TemporalCountProbe(_gd, ResolveLayout, FullyLitResolveLayout,
                _fragmentSourceForTests, programResolver: _programs.ResolveOverride, retired: _boundRetirement);
            bool certified = LastVisibilityDecisionSkipped;
            pass.Record(cl, ResolveSet(_boundHistory!.ReadIndex, pass.UsesVisibility(certified)), certified);
        }

        /// <summary>Harvest the armed frame's grid (TemporalCountProbe.TryHarvest). Drains on Metal and
        /// Vulkan.</summary>
        internal bool TryHarvestCounts(out int disoccluded, out int reactive, out int clipped)
        {
            disoccluded = reactive = clipped = 0;
            return (_lastCountsFine ? _detailCountProbe : _countProbe) is { } probe
                && probe.TryHarvest(out disoccluded, out reactive, out clipped);
        }

        void DisposeFinish()
        {
            _debugView?.Dispose();
            _countProbe?.Dispose();
            _detailDebugView?.Dispose();
            _detailCountProbe?.Dispose();
            _debugView = null;
            _countProbe = null;
            _detailDebugView = null;
            _detailCountProbe = null;
        }
    }
}
