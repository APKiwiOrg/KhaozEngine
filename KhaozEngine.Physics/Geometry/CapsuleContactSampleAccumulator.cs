using System;
using System.Collections.Generic;

namespace KhaozEngine.Physics.Geometry;

internal sealed class CapsuleContactSampleAccumulator(float separation = 0, int leafCount = 0)
{
    private readonly record struct LeafSamples(int Body, bool Dynamic, int Child, List<PhysicsContactSample> Samples);

    private readonly List<LeafSamples> _leaves = new(leafCount);
    private readonly CapsuleContactProof _proof = new();
    private float _separation = separation;
    private int _consumed;
    private float _leafError;
    private bool _refused;

    internal void Reset(float separation)
    {
        _leaves.Clear();
        _proof.Reset();
        _separation = separation;
        _consumed = 0;
        _leafError = 0;
        _refused = false;
    }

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
        float margin = _separation + error;
        _proof.Reset();
        foreach (var leaf in _leaves)
            foreach (var sample in leaf.Samples)
                if (!_proof.Add(leaf.Body, leaf.Dynamic, leaf.Child, sample, margin))
                    return CapsuleContactProof.Uncertified();
        return _proof.Publish(destination, error);
    }
}
