using System;
using System.Collections.Generic;

namespace KhaozEngine.Physics.Geometry;

internal sealed class CapsuleContactSampleAccumulator(float separation, int leafCount)
{
    private readonly record struct LeafSamples(int Body, bool Dynamic, int Child, List<PhysicsContactSample> Samples);

    private readonly List<LeafSamples> _leaves = new(leafCount);
    private int _consumed;
    private float _leafError;
    private bool _refused;

    internal bool TryAddLeaf(int body, bool dynamic, int child, List<PhysicsContactSample> samples, float error)
    {
        if (_refused || samples.Count > CapsuleContactProof.MaximumSourceSamples - _consumed)
        {
            _refused = true;
            return false;
        }

        _consumed += samples.Count;
        _leafError = MathF.Max(_leafError, error);
        _leaves.Add(new(body, dynamic, child, samples));
        return true;
    }

    internal CapsuleContactResult Publish(Span<CapsuleContact> destination, float error)
    {
        if (_refused || !float.IsFinite(error) || error < _leafError || error > CapsuleContactProof.MaximumErrorMetres)
            return CapsuleContactProof.Uncertified();

        // Use the final certified error for every sample, including those captured before the maximum is known.
        float margin = separation + error;
        var proof = new CapsuleContactProof();
        foreach (var leaf in _leaves)
            foreach (var sample in leaf.Samples)
                if (!proof.Add(leaf.Body, leaf.Dynamic, leaf.Child, sample, margin))
                    return CapsuleContactProof.Uncertified();
        return proof.Publish(destination, error);
    }
}
