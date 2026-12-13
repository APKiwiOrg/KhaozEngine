using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D
{
    /// <summary>
    /// WHEN the point-shadow atlas comes into existence, changes shape and goes away: all of it at the FRAME
    /// BOUNDARY, which is <see cref="Begin"/>, and none of it inside a recorded frame.
    /// <para>
    /// This is the cascade atlas's rule (<c>Scene3D.ShadowReconfigure.cs</c>) applied to the second atlas. An
    /// allocation is a texture pair, a framebuffer, seven pipelines and a rebuild of every material set in the
    /// scene, and the rebuild carries a <c>WaitForIdle</c>. Doing that with a command list open means a full GPU
    /// stall in the middle of recording a frame, and it means the sets the model pass is about to bind being
    /// swapped underneath it. So a frame that finds no atlas of the layout it wants RECORDS what it wanted,
    /// renders unshadowed, and the next frame boundary brings the atlas up. The visible cost is that the first
    /// frame of a new request carries no map. That is one frame, once.
    /// </para>
    /// <para>
    /// LAZY IS PRESERVED (design decision 6). The boundary allocates nothing until a frame has actually carried a
    /// request, so a game that never asks for a point shadow still pays nothing, and turning the settings off
    /// gives the memory back at the next boundary.
    /// </para>
    /// </summary>
    public sealed partial class Scene3D
    {
        // The settings object RequestPointShadowSettings was handed, adopted at the next boundary. Separate from
        // the layout below because it is a different question: this is "the game changed the budget", that is "a
        // frame wanted a map and there was no atlas for it".
        PointShadowSettings? _pendingPointShadowSettings;

        // Whether a rendered frame has ever carried a shadow request, and how many stable static owners that frame
        // carried. Settings supply the configured floor. The request count is what can expand it.
        bool _pointShadowLayoutPending;
        int _pointShadowStaticRequests;

        PointShadowAtlasPair? _failedPointShadowLayout;
        int _pointShadowTransientDemandRows;

        PointShadowResolution _resolvedPointShadows;
        PointShadowResolution? _pointShadowLayoutBeforeFaceRefusal;
        string? _pointShadowFaceGrowthReason;

        /// <summary>
        /// What the point-shadow atlas is LIVE at right now: whether one exists, its layout, and whether the last
        /// requested layout was refused. A settings screen reads this rather than the settings object, because
        /// the settings object is what was asked for and this is what the frame is rendering.
        /// </summary>
        public PointShadowResolution ResolvedPointShadows => _resolvedPointShadows;

        /// <summary>Record this frame's transient row demand for the next frame boundary.</summary>
        internal void RecordPointShadowTransientDemand(int requiredRows)
        {
            if (requiredRows < 0) throw new ArgumentOutOfRangeException(nameof(requiredRows));
            _pointShadowTransientDemandRows = Math.Max(_pointShadowTransientDemandRows, requiredRows);
        }

        /// <summary>
        /// Request a whole point-shadow budget. The settings are CLONED, so the caller may keep and reuse the
        /// object it passed, and the clone is adopted at the next <see cref="Begin"/> along with any atlas
        /// reallocation it implies. Disabling releases the atlas entirely at that boundary.
        /// <para>
        /// Mutating <see cref="ShadowSettings.PointShadows"/> in place keeps working and is read at the same
        /// boundary. The two do not MERGE, and a request wins: the boundary assigns the clone over the live
        /// settings object, so an in-place edit made in the same frame goes with the object it was made on,
        /// whether it was made before the request or after it. Use one or the other within a frame.
        /// </para>
        /// <para>
        /// This overload exists for the case the cascade atlas has the same overload for: handing a whole profile
        /// over at once, without the caller having to know which fields a profile touches.
        /// </para>
        /// </summary>
        /// <param name="settings">The budget to adopt. Not retained.</param>
        public void RequestPointShadowSettings(PointShadowSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ThrowIfShadowReconfigureDisposed();
            _pendingPointShadowSettings = settings.Clone();
        }

        /// <summary>
        /// The frame boundary's point-shadow half, called from <see cref="Begin"/> directly after the cascade
        /// atlas's own (which may have rebuilt every material set, so this runs against the fresh ones). Adopts a
        /// requested budget, then brings the atlas into line with it: allocate, reshape, or release.
        /// </summary>
        void ApplyPendingPointShadowLayout()
        {
            RestorePointShadowBoundaryResolution();
            if (_pendingPointShadowSettings is { } requested)
            {
                // The clone REPLACES the live settings object, so a request made in a frame takes any in-place
                // edit made to that object in the same frame with it. That is the documented rule rather than an
                // accident: merging two descriptions of the same budget would need a per-field dirty flag on a
                // plain settings object, and the caller already knows which of the two it meant.
                Post.Quality.Shadows.PointShadows = requested;
                _pendingPointShadowSettings = null;
            }

            PointShadowSettings settings = Post.Quality.Shadows.PointShadows;
            if (_nativeRenderer is { } native)
            {
                ApplyNativePointShadowLayout(native, settings);
                return;
            }
            ApplyManagedPointShadowLayout(settings);
            if (settings.Enabled && !_resolvedPointShadows.Degraded && _pointShadows is { RefusedFaceRows: > 0 } pass)
                ReportPointShadowFaceGrowthRefusal(pass.RefusedFaceRows, log: false);
        }

        void ApplyManagedPointShadowLayout(PointShadowSettings settings)
        {
            int transientDemand = _pointShadowTransientDemandRows;
            _pointShadowTransientDemandRows = 0;
            if (!settings.Enabled)
            {
                ReleasePointShadows();
                return;
            }

            if (_pointShadowAtlas is null && !_pointShadowLayoutPending)
            {
                PublishResolvedPointShadows(false, false, null);
                return;
            }

            PointShadowLayout layout = ResolvePointShadowLayout(settings, _pointShadowStaticRequests);
            bool replaceBase = _pointShadowAtlas?.MatchesLayout(layout.FaceResolution, layout.Rows) != true;
            int transientRows = replaceBase && transientDemand == 0
                ? 0 : Math.Min(layout.Rows, Math.Max(PointShadowTransientRows, transientDemand));
            var wanted = new PointShadowAtlasPair(layout, transientRows);
            if (_failedPointShadowLayout == wanted) return;
            _failedPointShadowLayout = null;
            if (!replaceBase && transientRows == PointShadowTransientRows)
            {
                PublishResolvedPointShadows(true, false, null);
                return;
            }
            if (_pointShadowStaticRequests > PointShadowSettings.MaxLights)
            {
                FailPointShadowLayout(wanted, $"{_pointShadowStaticRequests} static requests exceed the supported "
                    + $"{PointShadowSettings.MaxLights} rows");
                return;
            }
            AttemptPointShadowLayout(wanted, replaceBase);
        }

        static PointShadowLayout ResolvePointShadowLayout(PointShadowSettings settings, int staticRequests)
        {
            int staticRows = Math.Max(0, staticRequests);
            int dynamicReserve = Math.Min(Math.Max(0, settings.MaxDynamicLightsPerFrame),
                settings.ResolvedMaxLights);
            dynamicReserve = Math.Min(dynamicReserve, Math.Max(0, PointShadowSettings.MaxLights - staticRows));
            int rows = Math.Max(settings.ResolvedMaxLights, staticRows + dynamicReserve);
            return new PointShadowLayout(settings.ResolveFaceResolution(rows), rows);
        }

        static string TransientRefusalReason(PointShadowLayout requested, string cause) =>
            $"transient point-shadow atlas at {requested.FaceResolution} by {requested.Rows} refused ({cause}). "
            + "Using the live base with its available transient atlas or the white default.";

        void PublishResolvedPointShadows(bool enabled, bool degraded, string? reason)
        {
            _resolvedPointShadows = new PointShadowResolution(enabled, PointShadowFaceResolution, PointShadowRows,
                degraded, reason, _pointShadowAtlas?.ByteSize ?? 0L, PointShadowTransientRows,
                _pointShadowTransientAtlas?.ByteSize ?? 0L);
        }

        void AttemptPointShadowLayout(PointShadowAtlasPair wanted, bool replaceBase)
        {
            var layout = wanted.Base;
            bool shrinking = layout.Rows < PointShadowRows;
            using var rollback = new ResourceConstruction(_gd.WaitForIdle);
            PointShadowReplacement? replacement = null;
            if (replaceBase)
            {
                replacement = BuildPointShadowReplacement(layout.FaceResolution, layout.Rows);
                if (replacement is null)
                {
                    if (shrinking) TryReleasePointShadowAtlases();
                    FailPointShadowLayout(wanted, "the device refused the atlas or its pass");
                    return;
                }
                rollback.Own(replacement.Atlas);
                rollback.Own(replacement.Renderer);
            }

            var atlas = replacement?.Atlas ?? _pointShadowAtlas!;
            var renderer = replacement?.Renderer ?? _pointShadows!;
            using var transientRollback = new ResourceConstruction(_gd.WaitForIdle);
            PointShadowAtlas? transient = null;
            string? shortfall = null;
            if (wanted.TransientRows > 0)
            {
                transient = PointShadowAtlas.TryCreate(_gd, layout.FaceResolution, wanted.TransientRows);
                if (transient is null)
                    shortfall = "the device refused the atlas";
                else
                {
                    transientRollback.Own(transient);
                    if (!renderer.TryReserveTransientFaces(wanted.TransientRows))
                    {
                        shortfall = "the device refused face storage";
                        transient = null;
                    }
                }
                if (shortfall is not null && !shrinking)
                {
                    FailPointShadowLayout(wanted, shortfall, transient: true);
                    return;
                }
            }

            if (BindPointShadowAtlasesToReceivers(atlas.Texture, transient?.Texture) == PointShadowBindResult.Failed)
            {
                renderer.DiscardPendingFaces();
                if (replacement is not null) _model.ForgetPointShadowBindFailure(atlas.Texture);
                if (transient is not null) _model.ForgetPointShadowBindFailure(transient.Texture);
                if (shrinking) TryReleasePointShadowAtlases();
                FailPointShadowLayout(wanted, "the receiver sets could not be rebuilt against the atlas",
                    transient: !replaceBase);
                return;
            }

            rollback.Commit();
            if (transient is not null) transientRollback.Commit();
            renderer.CommitFaceLayout();
            if (replacement is not null)
            {
                replacement.TransientAtlas = transient;
                CommitPointShadowReplacement(replacement);
            }
            else
            {
                _retired.Retire(_pointShadowTransientAtlas);
                _pointShadowTransientAtlas = transient;
            }
            if (shortfall is not null) FailPointShadowLayout(wanted, shortfall, transient: true);
            else PublishResolvedPointShadows(true, false, null);
        }

        void FailPointShadowLayout(PointShadowAtlasPair wanted, string what, bool transient = false)
        {
            _failedPointShadowLayout = wanted;
            string reason = transient
                ? TransientRefusalReason(new(wanted.Base.FaceResolution, wanted.TransientRows), what)
                : BasePointShadowRefusalReason(wanted.Base, what, new(PointShadowFaceResolution, PointShadowRows));
            PublishResolvedPointShadows(_pointShadowAtlas is not null, true, reason);
            _shadowReconfigureLogger.Error(reason);
        }

        static string BasePointShadowRefusalReason(PointShadowLayout wanted, string what, PointShadowLayout live)
        {
            string retained = live.Rows != 0 ? $"{live.FaceResolution} by {live.Rows}" : "no point shadows";
            return $"point-shadow atlas at {wanted.FaceResolution} by {wanted.Rows} refused ({what}). "
                + $"Retaining {retained}.";
        }

        const string PointShadowDefaultBindRefusal =
            "point shadows were turned off but the receiver sets could not be rebuilt, so the atlas is still allocated.";

        static string PointShadowFaceGrowthRefusalReason(PointShadowLayout requested) =>
            $"point-shadow face storage for {requested.Rows} rows at {requested.FaceResolution} refused. "
            + "Retaining the cached base maps.";

        void ReportPointShadowFaceGrowthRefusal(int rows, bool log)
        {
            _pointShadowLayoutBeforeFaceRefusal ??= _resolvedPointShadows;
            if (log || _pointShadowFaceGrowthReason is null)
                _pointShadowFaceGrowthReason = PointShadowFaceGrowthRefusalReason(new(PointShadowFaceResolution, rows));
            PublishResolvedPointShadows(true, true, _pointShadowFaceGrowthReason);
            if (log) _shadowReconfigureLogger.Error(_pointShadowFaceGrowthReason);
        }

        void RestorePointShadowBoundaryResolution()
        {
            if (_pointShadowLayoutBeforeFaceRefusal is not { } boundary) return;
            _resolvedPointShadows = boundary;
            _pointShadowLayoutBeforeFaceRefusal = null;
        }

        /// <summary>Give the atlas back: unbind it to the 1x1 default, free it, and forget every row. The frame
        /// path is left with nothing to sample and nothing to schedule, which is the same state a scene that
        /// never asked for a point shadow is in.</summary>
        void ReleasePointShadows()
        {
            _pointShadowLayoutPending = false;
            _pointShadowStaticRequests = 0;
            _failedPointShadowLayout = null;
            _pointShadowTransientDemandRows = 0;
            if (_pointShadowAtlas is null)
            {
                // Nothing is allocated and the default is already bound, so the disabled path costs a compare.
                PublishResolvedPointShadows(false, false, null);
                return;
            }

            _pointShadows?.ClearFaceGrowthRefusal();
            bool alreadyRefused = _model.DefaultPointShadowBindRefused;
            if (!TryReleasePointShadowAtlases())
            {
                // The receivers still hold the atlas, so it cannot be freed. Nothing samples it (the frame path
                // clears the tail), but the memory stays until a rebind can be built.
                _model.ClearPointShadowUniforms();
                PublishResolvedPointShadows(false, true, PointShadowDefaultBindRefusal);
                if (!alreadyRefused) _shadowReconfigureLogger.Error(PointShadowDefaultBindRefusal);
                return;
            }

            PublishResolvedPointShadows(false, false, null);
        }

        bool TryReleasePointShadowAtlases()
        {
            if (BindPointShadowAtlasesToReceivers(null, null) == PointShadowBindResult.Failed) return false;
            RetirePointShadows();
            DropPointShadowSlotCache();
            _model.ClearPointShadowUniforms();
            return true;
        }

        /// <summary>RendererPerfColdLifecycleTests exercises receiver replacement before adopting replacement atlases.</summary>
        internal PointShadowBindResult BindPointShadowAtlasesForTests(IGpuTexture? baseAtlas, IGpuTexture? transientAtlas) =>
            BindPointShadowAtlasesToReceivers(baseAtlas, transientAtlas);

        /// <summary>Rebuild every receiver set against <paramref name="baseAtlas"/> and
        /// <paramref name="transientAtlas"/> (or their 1x1 defaults when null).
        /// The same two arguments the cascade replacement takes, for the same reason: a resource set is immutable,
        /// so one changed binding means building replacements and handing them back to their holders.</summary>
        PointShadowBindResult BindPointShadowAtlasesToReceivers(
            IGpuTexture? baseAtlas, IGpuTexture? transientAtlas)
        {
            var liveSets = new List<IGpuResourceSet>();
            CollectLiveMaterialSets(liveSets);
            return _model.BindPointShadowAtlases(baseAtlas, transientAtlas, liveSets, CommitMaterialSets);
        }

        readonly record struct PointShadowAtlasPair(PointShadowLayout Base, int TransientRows);

        void DropPointShadowSlotCache()
        {
            _pointRigidLayers.Reset(0);
            _pointSlotCache = null;
            _pointCasterSignatures = Array.Empty<long>();
        }

        /// <summary>One atlas shape: a face size and a row count. The pair the whole reconfigure path compares by,
        /// so "the same layout" is one definition rather than two ints tested in four places.</summary>
        readonly record struct PointShadowLayout(int FaceResolution, int Rows);
    }
}
