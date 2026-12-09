using System;
using System.Numerics;

namespace KhaozEngine.Physics;

/// <summary>One standable surface a <see cref="PhysicsColumnProbe"/> sweep found: its world-space top
/// Y and the clear vertical space above it (<see cref="float.PositiveInfinity"/> when nothing hangs
/// overhead within the probe's range).</summary>
/// <param name="Height">World Y of the surface top.</param>
/// <param name="Headroom">Clear vertical space above the surface, world units.</param>
public readonly record struct ColumnSurface(float Height, float Headroom);

/// <summary>Finds standable faces and headroom bottom-up using downward casts in the physics world's own coordinates.</summary>
public sealed class PhysicsColumnProbe
{
    /// <summary>The target vertical nudge below each hit, in world units. When this rounds away,
    /// the next cast starts at the next representable lower Y.</summary>
    const float DescendEpsilon = 0.01f;

    // Skip an interior hit so descending through a solid cannot report a stack of phantom surfaces.
    const float InsideSolidEpsilon = 1e-4f;

    readonly IPhysicsWorld _world;

    /// <summary>Y the sweep's first downward ray starts from (world units). Must sit above the
    /// tallest geometry in range, same contract as <see cref="PhysicsGroundProbe.ProbeHeight"/>.</summary>
    public float ProbeHeight { get; init; } = 1000f;

    /// <summary>How far down the sweep reaches from <see cref="ProbeHeight"/> (world units).</summary>
    public float ProbeRange { get; init; } = 2000f;

    /// <summary>Max walkable slope in radians: a hit is standable when its normal's Y component is at
    /// least cos of this. Default 50 degrees, a common walkable-slope gate.</summary>
    public float MaxSlopeRadians { get; init; } = 50f * MathF.PI / 180f;

    /// <summary>Which body mobilities the sweep may hit. Defaults to <see cref="QueryMobility.Statics"/>
    /// so only terrain / props / buildings shape the column, matching <see cref="PhysicsGroundProbe"/>.</summary>
    public QueryMobility GroundMobility { get; init; } = QueryMobility.Statics;

    /// <summary>Sweeps the column in <paramref name="world"/>.</summary>
    public PhysicsColumnProbe(IPhysicsWorld world) => _world = world ?? throw new ArgumentNullException(nameof(world));

    QueryFilter Filter => new(GroundMobility);

    /// <summary>
    /// Sweeps the column at (<paramref name="x"/>, <paramref name="z"/>) and writes every standable
    /// surface into <paramref name="surfaces"/> bottom-up (ascending height), returning how many were
    /// written. Zero means nothing standable in the column. Each surface's headroom is the gap to the
    /// hit directly above it, standable or not (<see cref="float.PositiveInfinity"/> for the topmost
    /// hit). When the column holds more standable surfaces than the buffer, the LOWEST ones are kept
    /// and the highest dropped, deterministically, matching the <c>INavColumnProvider</c> convention
    /// (the ground is the surface navigation can least afford to lose).
    /// The sweep uses the next representable lower Y when its usual nudge rounds away. It returns the
    /// collected surfaces if a finite lower cast origin or reduced remaining range cannot be represented.
    /// </summary>
    public int Sample(float x, float z, Span<ColumnSurface> surfaces)
    {
        if (surfaces.Length == 0) return 0;

        float minWalkableNormalY = MathF.Cos(MaxSlopeRadians);
        float castY = ProbeHeight;
        float remaining = ProbeRange;
        float ceilingAbove = float.PositiveInfinity;
        // Y of the last surface written, so each accepted surface stays strictly below the previous one
        // by at least DescendEpsilon (keeps the results monotonic even if a backend ever reports two
        // faces at the same height). Starts at +inf so the first hit is always eligible.
        float lastAcceptedY = float.PositiveInfinity;

        // The sweep walks top-down, so results land here highest-first and are reversed into
        // ascending order at the end. On overflow the FIRST (highest) entry is shifted out, so the
        // lowest surfaces survive.
        int found = 0;

        while (remaining > 0f
            && _world.Raycast(new Vector3(x, castY, z), -Vector3.UnitY, remaining, out RayHit hit, Filter))
        {
            // An interior hit cannot contribute a standable face.
            bool insideSolid = hit.Distance <= InsideSolidEpsilon;

            if (!insideSolid)
            {
                bool standable = hit.Normal.LengthSquared() > 1e-12f
                    && Vector3.Normalize(hit.Normal).Y >= minWalkableNormalY;

                if (standable && hit.Point.Y <= lastAcceptedY - DescendEpsilon)
                {
                    float headroom = float.IsPositiveInfinity(ceilingAbove)
                        ? float.PositiveInfinity
                        : ceilingAbove - hit.Point.Y;

                    if (found == surfaces.Length)
                    {
                        for (int i = 1; i < found; i++) surfaces[i - 1] = surfaces[i];
                        found--;
                    }
                    surfaces[found++] = new ColumnSurface(hit.Point.Y, headroom);
                    lastAcceptedY = hit.Point.Y;
                }
            }

            // Every hit bounds the clear space below it. For a genuine face that is the face itself; while
            // the sweep descends through a solid's interior the successive inside-solid samples trace the
            // solid down to its underside, so the first real surface below the solid measures its headroom
            // to that underside (a solid deck's underside becomes the ground's ceiling), not to the deck top.
            ceilingAbove = hit.Point.Y;
            float nextY = hit.Point.Y - DescendEpsilon;
            // At large local heights the nudge can round back to the hit. Every recast must move
            // strictly down and consume range, or the sweep stops with the surfaces already found.
            if (nextY >= hit.Point.Y) nextY = FloatUlp.Down(hit.Point.Y);
            if (!float.IsFinite(nextY) || !(nextY < castY)) break;
            float nextRemaining = remaining - (castY - nextY);
            if (!(nextRemaining < remaining)) break;
            remaining = nextRemaining;
            castY = nextY;
        }

        // Reverse the top-down fill into the ascending order the nav bake expects.
        for (int i = 0; i < found / 2; i++)
        {
            (surfaces[i], surfaces[found - 1 - i]) = (surfaces[found - 1 - i], surfaces[i]);
        }

        return found;
    }
}
