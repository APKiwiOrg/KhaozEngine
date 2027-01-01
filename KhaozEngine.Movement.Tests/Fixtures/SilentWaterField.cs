using System;
using System.Numerics;
using KhaozEngine.Locomotion;

namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>Which question about the water gets no answer.</summary>
public enum SilentWater
{
    None,
    Point,
    Trace,
}

/// <summary>Water far below, which can stop to answer for a while.</summary>
internal sealed class SilentWaterField : IMovementWaterField
{
    private readonly IMovementWaterField _inner = MovementWaterField.Level("world", -9, -10);
    private SilentWater _silent;

    internal SilentWater Silent
    {
        get => _silent;
        set
        {
            _silent = value;
            Generation++;
        }
    }

    public string SemanticIdentity => "silent-water-field";

    public long Generation { get; private set; }

    public MovementWaterExtent Extent => _inner.Extent;

    public MovementWaterPoint SampleCentreWater(in MovementBodyQuery body, Vector3 physicsOrigin)
        => Silent == SilentWater.Point
            ? new(MovementAvailability.Unresolved, default, null, false, 1f, null)
            : _inner.SampleCentreWater(body, physicsOrigin);

    public MovementCoverageResult TraceWater(in MovementMediumSweepQuery query, Vector3 physicsOrigin,
        in MovementQueryIdentity identity, Span<MovementCoverageSpan> spans, Span<MovementDomainContact> contacts)
        => Silent == SilentWater.Trace
            ? new(MovementAvailability.Unresolved, 0, 0, 0, 0, 0, identity)
            : _inner.TraceWater(query, physicsOrigin, identity, spans, contacts);
}
