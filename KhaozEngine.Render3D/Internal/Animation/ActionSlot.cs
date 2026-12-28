using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal.Animation;

internal enum ActionPhase
{
    Idle = khaoz_animation_phase.KHAOZ_ANIMATION_PHASE_IDLE,
    FadeIn = khaoz_animation_phase.KHAOZ_ANIMATION_PHASE_FADE_IN,
    Sustain = khaoz_animation_phase.KHAOZ_ANIMATION_PHASE_SUSTAIN,
    FadeOut = khaoz_animation_phase.KHAOZ_ANIMATION_PHASE_FADE_OUT,
}

// Lifecycle record for one pooled action slot. The slot's AnimationLayer lives in the stack at LayerIndex; a slot
// is REUSED (its layer's clip/mask/weight reset) rather than removed, so N sequential actions churn no
// allocation. Generation increments on each retire so a stale ActionHandle cannot drive a reused slot.
internal sealed class ActionSlot
{
    public AnimationLayer Layer = null!;
    public int LayerIndex;           // its index in the stack's layers (fixed once the slot is created)
    public int Generation;           // bumped on retire; an ActionHandle carries the generation it was issued at
    public ActionPhase Phase = ActionPhase.Idle;
    public float Elapsed;            // real (wall-clock) seconds since PlayAction
    public float PlayDuration;       // real seconds for the clip to play once (clipDuration / speed)
    public float FadeIn;
    public float FadeOut;
    public float FadeOutStart;       // real-second mark the auto fade-out begins (PlayDuration - FadeOut)
    public bool Hold;                // held action: suppress the auto Sustain->FadeOut so it loops at weight 1
    public bool Cancelling;          // Cancel() forced an early fade-out from the current weight
    public float CancelFromWeight;   // weight at the moment Cancel() was called (fade linearly from here)
    public float CancelElapsed;      // seconds into the cancel fade
    public float CancelDuration;     // the cancel fade-out length
}
