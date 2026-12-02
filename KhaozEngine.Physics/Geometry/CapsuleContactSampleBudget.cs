namespace KhaozEngine.Physics.Geometry;

internal ref struct CapsuleContactSampleBudget
{
    private int _consumed;

    internal bool TryConsume(int count)
    {
        if ((uint)count > (uint)(CapsuleContactProof.MaximumSourceSamples - _consumed)) return false;
        _consumed += count;
        return true;
    }
}
