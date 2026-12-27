using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal.Animation;

/// <summary>An AnimationPlayer's native side: it advances and poses in one crossing and keeps what it posed.</summary>
internal sealed unsafe class NativePlayer
{
    readonly record struct PoseKey(long Skeleton, long To, long From, int ToTime, int FromTime, int Blend);

    readonly Skeleton _skeleton;
    readonly JointPose[] _locals;
    Matrix4x4[]? _palette;
    NativeAnimator? _animator;

    PoseKey _posed;
    bool _hasLocals, _hasPalette;

    // What the owner read since the last advance, which the next advance poses.
    uint _wanted = Locals | Palette;

    const uint Locals = (uint)khaoz_animation_output.KHAOZ_ANIMATION_OUTPUT_LOCALS;
    const uint Palette = (uint)khaoz_animation_output.KHAOZ_ANIMATION_OUTPUT_PALETTE;

    internal NativePlayer(Skeleton skeleton)
    {
        _skeleton = skeleton;
        _locals = new JointPose[skeleton.NodeCount];
    }

    internal int Crossings => _animator?.Crossings ?? 0;

    /// <summary>The local poses of the last successful <see cref="TryPose"/>.</summary>
    internal ReadOnlySpan<JointPose> PosedLocals => _locals;

    /// <summary>The joint palette of the last <see cref="TryPose"/> that asked for it, or null when C# composes.</summary>
    internal Matrix4x4[]? PosedPalette => _hasPalette ? _palette : null;

    internal void Advance(ref PlayerState state, float dt, float speedMultiplier)
    {
        AnimationClip to = state.To!;
        // Math.Clamp refuses inverted bounds, before anything moves.
        if (state.Holds && to.Duration < 0f) Math.Clamp(0f, 0f, to.Duration);

        NativeSkeletonUpload skeleton = NativeSkeletonUpload.Of(_skeleton);
        uint outputs = _wanted;
        NativeClipUpload? toKeys = null, fromKeys = null;
        if (outputs != 0 && !TryClips(state, out toKeys, out fromKeys)) outputs = 0;
        if (!skeleton.Composable) outputs &= ~Palette;

        Run(khaoz_animation_operation.KHAOZ_ANIMATION_ADVANCE, ref state, skeleton, toKeys, fromKeys, outputs, dt, speedMultiplier);
        _wanted = 0;
    }

    /// <summary>Makes the kept pose that of <paramref name="state"/>, crossing only when something changed. False when
    /// only the C# loops can pose these inputs.</summary>
    internal bool TryPose(in PlayerState state, bool palette)
    {
        _wanted |= palette ? Locals | Palette : Locals;
        NativeSkeletonUpload skeleton = NativeSkeletonUpload.Of(_skeleton);
        if (!TryClips(state, out NativeClipUpload? toKeys, out NativeClipUpload? fromKeys)) return false;

        bool composed = palette && skeleton.Composable;
        if (_hasLocals && (!composed || _hasPalette) && _posed == Key(state, skeleton, toKeys!, fromKeys))
            return true;

        uint outputs = composed ? Locals | Palette : Locals;
        PlayerState unmoved = state;
        Run(khaoz_animation_operation.KHAOZ_ANIMATION_EVALUATE, ref unmoved, skeleton, toKeys, fromKeys, outputs, 0f, 1f);
        return true;
    }

    static bool Blending(in PlayerState state) => state.From is not null && state.Blend < 1f;

    bool TryClips(in PlayerState state, out NativeClipUpload? to, out NativeClipUpload? from)
    {
        from = null;
        to = NativeClipUpload.Of(state.To!, _skeleton);
        if (to is null) return false;
        if (!Blending(state)) return true;
        from = NativeClipUpload.Of(state.From!, _skeleton);
        return from is not null;
    }

    static PoseKey Key(in PlayerState state, NativeSkeletonUpload skeleton, NativeClipUpload to, NativeClipUpload? from) =>
        Blending(state) && from is not null
            ? new(skeleton.Stamp, to.Stamp, from.Stamp, BitConverter.SingleToInt32Bits(state.ToTime),
                BitConverter.SingleToInt32Bits(state.FromTime), BitConverter.SingleToInt32Bits(state.Blend))
            : new(skeleton.Stamp, to.Stamp, 0, BitConverter.SingleToInt32Bits(state.ToTime), 0, 0);

    void Run(khaoz_animation_operation operation, ref PlayerState state, NativeSkeletonUpload skeleton,
        NativeClipUpload? to, NativeClipUpload? from, uint outputs, float dt, float speedMultiplier)
    {
        _animator ??= new NativeAnimator(skeleton);
        if ((outputs & Palette) != 0) _palette ??= new Matrix4x4[_skeleton.BoneCount];

        uint flags = state.Holds ? 0u : (uint)khaoz_animation_player_flags.KHAOZ_ANIMATION_PLAYER_LOOPS;
        if (state.From is not null) flags |= (uint)khaoz_animation_player_flags.KHAOZ_ANIMATION_PLAYER_BLENDING;
        var step = new khaoz_animation_step
        {
            operation = (uint)operation,
            outputs = outputs,
            source = (uint)khaoz_animation_source.KHAOZ_ANIMATION_SOURCE_PLAYER,
            dt = dt,
            speed_multiplier = speedMultiplier,
            first_base = KhaozNative.KHAOZ_ANIMATION_NONE,
            player = new khaoz_animation_player
            {
                to_clip = to?.Token ?? 0,
                from_clip = from?.Token ?? 0,
                to_duration = state.To!.Duration,
                from_duration = state.From?.Duration ?? 0f,
                to_time = state.ToTime,
                from_time = state.FromTime,
                blend = state.Blend,
                blend_duration = state.BlendDuration,
                flags = flags,
            },
        };

        _hasLocals = _hasPalette = false;
        fixed (JointPose* locals = _locals)
        fixed (Matrix4x4* palette = _palette)
        {
            var batch = new khaoz_animation_batch
            {
                locals = (khaoz_animation_pose*)locals,
                palette = (float*)palette,
                local_capacity = (uint)_locals.Length,
                joint_capacity = (uint)(_palette?.Length ?? 0),
            };
            _animator.Run(&step, &batch);
        }
        GC.KeepAlive(to);
        GC.KeepAlive(from);

        state.ToTime = step.player.to_time;
        state.FromTime = step.player.from_time;
        state.Blend = step.player.blend;
        if ((step.player.flags & (uint)khaoz_animation_player_flags.KHAOZ_ANIMATION_PLAYER_BLENDING) == 0)
            state.From = null;

        if (outputs == 0) return;
        _hasLocals = true;
        _hasPalette = (outputs & Palette) != 0;
        _posed = Key(state, skeleton, to!, from);
    }
}
