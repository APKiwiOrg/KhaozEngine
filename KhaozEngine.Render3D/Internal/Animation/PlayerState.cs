namespace KhaozEngine.Render3D.Internal.Animation;

/// <summary>Where an AnimationPlayer stands: what both engines read and move.</summary>
internal struct PlayerState
{
    public AnimationClip? To;
    public float ToTime;
    public bool Holds;          // true == To clamps at its Duration (one-shot hold), see Play/PlayOnce
    public AnimationClip? From;
    public float FromTime;
    public float Blend;         // 0..1 progress of the From -> To crossfade (1 == done)
    public float BlendDuration; // crossfade duration in seconds (0 == snap)
}
