using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal.Animation;

/// <summary>The native scratch and kept pose of one player or stack, and the one crossing that moves it.</summary>
internal sealed unsafe class NativeAnimator
{
    readonly NativeAnimationToken _token = new();
    readonly NativeSkeletonUpload _skeleton;
    ulong _revision;

    internal NativeAnimator(NativeSkeletonUpload skeleton)
    {
        _skeleton = skeleton;
        var desc = new khaoz_animation_animator_desc
        {
            size = (uint)sizeof(khaoz_animation_animator_desc),
            version = KhaozNative.KHAOZ_ANIMATION_DESCRIPTOR_VERSION,
            skeleton = skeleton.Token,
            fused = NativeFrameMath.FusedTransforms,
        };
        khaoz_animation_refusal refusal;
        ulong token;
        int status = KhaozNative.khaoz_animation_animator_create(&desc, &token, &refusal);
        AnimationCall.ThrowIfFailed(status, refusal);
        _token.Own(token);
    }

    /// <summary>How often this animator crossed to step or pose.</summary>
    internal int Crossings { get; private set; }

    /// <summary>Runs one step over the tables the batch names. The caller pins them.</summary>
    internal void Run(khaoz_animation_step* step, khaoz_animation_batch* batch)
    {
        step->animator = _token.Value;
        step->revision = _revision;
        batch->size = (uint)sizeof(khaoz_animation_batch);
        batch->version = KhaozNative.KHAOZ_ANIMATION_DESCRIPTOR_VERSION;
        batch->steps = step;
        batch->step_count = 1;
        batch->step_stride = (uint)sizeof(khaoz_animation_step);
        batch->layer_stride = (uint)sizeof(khaoz_animation_layer);
        batch->action_stride = (uint)sizeof(khaoz_animation_action);
        Crossings++;
        khaoz_animation_refusal refusal;
        int status = KhaozNative.khaoz_animation_step_batch(batch, &refusal);
        GC.KeepAlive(this);
        GC.KeepAlive(_skeleton);
        AnimationCall.ThrowIfFailed(status, refusal);
        _revision = step->revision;
    }
}
