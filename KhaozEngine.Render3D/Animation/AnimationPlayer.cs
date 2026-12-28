using System;
using System.Numerics;
using KhaozEngine.Render3D.Internal.Animation;

namespace KhaozEngine.Render3D
{
    /// <summary>Stateful clip playback for one skinned character: holds the current clip + a looping playhead,
    /// advances it by <c>dt</c>, and CROSSFADES into a new clip over a short blend (the previous clip and the new
    /// clip both keep advancing during the blend; their per-node local poses are interpolated by the blend weight,
    /// then composed once). Produces the joint-WORLD bone palette
    /// <see cref="Scene3D.DrawSkinned(SkinnedMeshHandle, ReadOnlySpan{Matrix4x4}, Matrix4x4, Primitives.Color)"/>
    /// consumes. Presentation only; GPU-free; not thread-safe (one per character).</summary>
    public sealed class AnimationPlayer
    {
        readonly Skeleton _skeleton;
        readonly AnimationEngine _engine;
        readonly NativePlayer? _native;
        PlayerState _state;
        bool _singleKeyClockNeedsNative;

        public AnimationPlayer(Skeleton skeleton) : this(skeleton, AnimationEngines.Current) { }

        internal AnimationPlayer(Skeleton skeleton, AnimationEngine engine)
        {
            _skeleton = skeleton ?? throw new ArgumentNullException(nameof(skeleton));
            _engine = engine;
            if (engine == AnimationEngine.Native) _native = new NativePlayer(skeleton);
        }

        internal AnimationEngine Engine => _engine;

        /// <summary>How often this player crossed into native code to advance or pose.</summary>
        internal int NativeCrossings => _native?.Crossings ?? 0;

        /// <summary>The clip currently playing (the crossfade target), or null before the first <see cref="Play"/>.</summary>
        public AnimationClip? Current => _state.To;

        /// <summary>True while a crossfade from a previous clip into <see cref="Current"/> is in progress.</summary>
        public bool IsBlending => _state.From != null && _state.Blend < 1f;

        /// <summary>The current clip's playhead time (seconds, looped within the clip duration).</summary>
        public float Time => _state.ToTime;

        /// <summary>Switch to <paramref name="clip"/>. If it is already the current clip this is a no-op (the
        /// playhead is not reset). Otherwise the current pose becomes the crossfade source and the new clip starts
        /// from time 0, blending in over <paramref name="crossfade"/> seconds (an immediate snap when there is no
        /// current clip or <paramref name="crossfade"/> &lt;= 0).</summary>
        public void Play(AnimationClip clip, float crossfade = 0.15f) => SwitchTo(clip, crossfade, loop: true);

        /// <summary>Like <see cref="Play(AnimationClip, float)"/> but plays <paramref name="clip"/> ONCE: the playhead
        /// CLAMPS at the clip's <see cref="AnimationClip.Duration"/> instead of looping, so once it reaches the end it
        /// HOLDS the final frame (the tracks clamp to their end keys). The clean primitive for a one-shot pose that must
        /// settle and stay - a death / knockdown pose held on its last frame. Switching to any clip via
        /// <see cref="Play(AnimationClip, float)"/> restores looping. If it is already the current clip the playhead is
        /// kept (no restart) but the clamp mode is (re)asserted, so re-asserting a hold on the clip already playing does
        /// not rewind it.</summary>
        public void PlayOnce(AnimationClip clip, float crossfade = 0.15f) => SwitchTo(clip, crossfade, loop: false);

        void SwitchTo(AnimationClip clip, float crossfade, bool loop)
        {
            if (clip is null) throw new ArgumentNullException(nameof(clip));
            if (ReferenceEquals(clip, _state.To)) { _state.Holds = !loop; return; }   // already playing: keep the playhead, no blend
            _state.From = _state.To;
            _state.FromTime = _state.ToTime;
            _state.To = clip;
            _state.ToTime = 0f;
            _singleKeyClockNeedsNative = false;
            _state.Holds = !loop;
            bool canBlend = _state.From != null && crossfade > 0f;
            _state.BlendDuration = canBlend ? crossfade : 0f;
            _state.Blend = canBlend ? 0f : 1f;
            if (!canBlend) _state.From = null;
        }

        /// <summary>Advance the playhead(s) by <paramref name="dt"/> seconds (looping each clip) and progress any
        /// crossfade.</summary>
        public void Update(float dt) => Update(dt, 1f);

        /// <summary>Advance the playhead(s) by <paramref name="dt"/> * <paramref name="speedMultiplier"/> seconds
        /// (looping each clip) while progressing any crossfade at the REAL <paramref name="dt"/>. Scaling the
        /// multiplier lets a caller sync clip playback to movement speed (e.g. <c>LocomotionSpeedSync</c> in
        /// KhaozEngine.Game.Render3D) without changing how long a crossfade takes: the clip
        /// playheads (both the incoming and the outgoing clip during a blend) move at the scaled rate so the feet
        /// track speed even mid-blend, but the crossfade TIMER always runs at wall-clock <paramref name="dt"/> so a
        /// blend still completes in its authored duration regardless of speed. <paramref name="speedMultiplier"/> 1
        /// (the default path via <see cref="Update(float)"/>) is byte-identical to the pre-speed-sync behaviour.
        /// A NEGATIVE multiplier plays backwards: a looping clip wraps onto its tail, a one-shot holds at frame 0
        /// the way the forward direction holds the final frame.</summary>
        public void Update(float dt, float speedMultiplier)
        {
            if (_state.To is not { } clip) return;
            if (_native is not null)
            {
                if (clip.MayBeSingleKeyPose)
                {
                    _singleKeyClockNeedsNative = _state.From is not null
                        || !SingleKeyPose.TryAdvanceClock(ref _state, clip.Duration, dt * speedMultiplier);
                    if (!_singleKeyClockNeedsNative) return;
                }
                _native.Advance(ref _state, dt, speedMultiplier);
                return;
            }
            float clipDt = dt * speedMultiplier;   // clip playheads advance at the scaled rate...
            // A looping clip wraps within its duration. A one-shot (PlayOnce) clamps at BOTH ends and HOLDS the
            // frame there: the final one played forward, frame 0 played backwards on a negative speedMultiplier.
            // Clamping only the top let a negative clip dt drive the playhead below zero without bound, and the
            // sampler was then asked for a negative time on a clamped clip. The FROM clip during a crossfade always
            // wraps (it is fading out, never a held pose), and Wrap already handles a negative time.
            _state.ToTime = _state.Holds
                ? Math.Clamp(_state.ToTime + clipDt, 0f, clip.Duration)
                : AnimationSampler.Wrap(_state.ToTime + clipDt, clip.Duration);
            if (_state.From != null)
            {
                _state.FromTime = AnimationSampler.Wrap(_state.FromTime + clipDt, _state.From.Duration);
                if (_state.BlendDuration > 0f)
                {
                    _state.Blend += dt / _state.BlendDuration;   // ...but the crossfade TIMER runs at wall-clock dt (blend duration is speed-independent)
                    if (_state.Blend >= 1f) { _state.Blend = 1f; _state.From = null; }
                }
                else { _state.Blend = 1f; _state.From = null; }
            }
        }

        /// <summary>Write the current joint-WORLD bone palette into <paramref name="outPalette"/> (length
        /// <see cref="Skeleton.BoneCount"/>). Before the first <see cref="Play"/> this is the rest pose.</summary>
        public void GetBonePalette(Matrix4x4[] outPalette)
        {
            if (outPalette is null) throw new ArgumentNullException(nameof(outPalette));
            if (_native is not null && _state.To is { } clip)
            {
                if (CanSampleSingleKeyPose(clip) && SingleKeyPose.TrySample(clip, _skeleton, _localScratch()))
                {
                    _skeleton.ComposeInto(_localsBuf!, outPalette);
                    return;
                }
                if (_native.TryPose(_state, palette: true))
                {
                    if (_native.PosedPalette is { } posed && outPalette.Length == posed.Length) posed.CopyTo(outPalette, 0);
                    else _skeleton.ComposeInto(_native.PosedLocals, outPalette);
                    return;
                }
            }
            GetLocalPoses(_localScratch());
            _skeleton.ComposeInto(_localsBuf!, outPalette);
        }

        bool CanSampleSingleKeyPose(AnimationClip clip) =>
            clip.MayBeSingleKeyPose && _state.From is null && !_singleKeyClockNeedsNative;

        // Reused scratch for the composited LOCAL poses (crossfade result), so GetBonePalette / GetLocalPoses do not
        // allocate a per-frame pose array. Grown once to the skeleton node count.
        JointPose[]? _localsBuf;
        JointPose[]? _fromBuf;
        JointPose[] _localScratch()
        {
            if (_localsBuf is null || _localsBuf.Length != _skeleton.NodeCount) _localsBuf = new JointPose[_skeleton.NodeCount];
            return _localsBuf;
        }

        /// <summary>Write the current composited LOCAL poses (the crossfade result, one per skeleton node, BEFORE
        /// hierarchy composition) into <paramref name="outLocals"/> (length <see cref="Skeleton.NodeCount"/>). This is
        /// the exact intermediate <see cref="GetBonePalette"/> composes, exposed so a <see cref="LayeredAnimator"/> can
        /// take the locomotion crossfade as its BASE layer and stack masked action layers on top (attack-while-running)
        /// while the base stays byte-identical to the single-clip path. Before the first <see cref="Play"/> this is the
        /// rest pose. Steady-state allocation-free.</summary>
        public void GetLocalPoses(JointPose[] outLocals)
        {
            if (outLocals is null) throw new ArgumentNullException(nameof(outLocals));
            if (outLocals.Length != _skeleton.NodeCount)
                throw new ArgumentException($"outLocals length {outLocals.Length} must equal node count {_skeleton.NodeCount}.", nameof(outLocals));

            if (_state.To is null)
            {
                for (int n = 0; n < outLocals.Length; n++) outLocals[n] = _skeleton.RestLocal[n];
                return;
            }
            if (_native is not null)
            {
                if (CanSampleSingleKeyPose(_state.To) && SingleKeyPose.TrySample(_state.To, _skeleton, outLocals))
                    return;
                if (_native.TryPose(_state, palette: false))
                {
                    _native.PosedLocals.CopyTo(outLocals);
                    return;
                }
            }

            AnimationSampler.SampleIntoWith(_state.To, _skeleton, _state.ToTime, outLocals, _engine);
            if (_state.From != null && _state.Blend < 1f)
            {
                if (_fromBuf is null || _fromBuf.Length != _skeleton.NodeCount) _fromBuf = new JointPose[_skeleton.NodeCount];
                AnimationSampler.SampleIntoWith(_state.From, _skeleton, _state.FromTime, _fromBuf, _engine);
                for (int n = 0; n < outLocals.Length; n++) outLocals[n] = JointPose.LerpWith(_fromBuf[n], outLocals[n], _state.Blend, _engine);
            }
        }

        /// <summary>Allocate + return the current joint-WORLD bone palette. Prefer <see cref="GetBonePalette"/> with
        /// a reused buffer in the per-frame draw path.</summary>
        public Matrix4x4[] BonePalette()
        {
            var palette = new Matrix4x4[_skeleton.BoneCount];
            GetBonePalette(palette);
            return palette;
        }
    }
}
