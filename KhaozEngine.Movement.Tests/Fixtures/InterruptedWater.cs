using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion;

namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>Water far below, where something happens at one question.</summary>
internal sealed class InterruptedWater : IMovementWaterField
{
    private readonly IMovementWaterField _inner = MovementWaterField.Level("world", -9, -10);
    private Func<bool>? _happens;
    private int _left;

    /// <summary>The feet of the body that each question was about.</summary>
    internal List<Vector3> Asked { get; } = [];

    /// <summary>Lets this happen at one of the next questions, the first of which is one. It says whether that question
    /// gets its answer.</summary>
    internal void At(int question, Func<bool> happens) => (_left, _happens) = (question, happens);

    /// <summary>Lets nothing happen any more, and says whether it did.</summary>
    internal bool Stop()
    {
        bool happened = _left <= 0;
        (_left, _happens) = (0, null);
        return happened;
    }

    public string SemanticIdentity => "interrupted-water";

    public long Generation => 0;

    public MovementWaterExtent Extent => _inner.Extent;

    public MovementWaterPoint SampleCentreWater(in MovementBodyQuery body, Vector3 physicsOrigin)
        => Answers(body) ? _inner.SampleCentreWater(body, physicsOrigin)
            : new(MovementAvailability.Unresolved, default, null, false, 1f, null);

    public MovementCoverageResult TraceWater(in MovementMediumSweepQuery query, Vector3 physicsOrigin,
        in MovementQueryIdentity identity, Span<MovementCoverageSpan> spans, Span<MovementDomainContact> contacts)
        => Answers(query.Body) ? _inner.TraceWater(query, physicsOrigin, identity, spans, contacts)
            : new(MovementAvailability.Unresolved, 0, 0, 0, 0, 0, identity);

    private bool Answers(in MovementBodyQuery body)
    {
        Asked.Add(body.Feet);
        return _happens is null || --_left != 0 || _happens();
    }
}
