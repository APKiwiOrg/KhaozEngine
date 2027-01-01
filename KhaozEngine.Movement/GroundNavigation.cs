using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>Immutable capsule and area checked ground routes, independent of the capture and physics world.</summary>
public sealed partial class GroundNavigation
{
    private readonly ProfileTuning _tuning;
    private readonly SwimFractions _swim;
    private readonly NavTraversalGraph? _graph;
    private readonly NavAreaFootprint? _footprint;

    internal GroundNavigation(NavTraversalGraph graph, in MoveTuning tuning, NavAreaFootprint footprint)
        : this(graph, tuning, footprint, aquatic: false)
    {
    }

    internal GroundNavigation(NavTraversalGraph graph, in MoveTuning tuning, NavAreaFootprint footprint, bool aquatic, float maxDropMetres = 0,
        bool allowTerrainDescents = false)
        : this(tuning, footprint.Areas, aquatic, maxDropMetres, allowTerrainDescents)
    {
        _graph = graph;
        _footprint = footprint;
        _whole = new WholeGroundMap(this);
        Map = MapForTests?.Invoke(this) ?? _whole;
    }

    /// <summary>One body of a path world. Its numbers there are the ones of this tuning.</summary>
    internal GroundNavigation(NavPathWorld world, uint body, in MoveTuning tuning, NavAreaFilter areas,
        GroundProfileOptions options)
        : this(tuning, areas, options.Aquatic, options.MaxDropMetres, options.AllowTerrainDescents)
    {
        // Nothing over pieces answers for a way down a slope yet, so the walk of such a body would end there.
        if (AllowTerrainDescents)
            throw new NotSupportedException("A profile with descents over terrain needs a whole map, a path world cannot take it yet.");
        Map = new GroundPathMap(world, body, 0, tuning.CapsuleRadius);
    }

    private GroundNavigation(in MoveTuning tuning, NavAreaFilter areas, bool aquatic, float maxDropMetres,
        bool allowTerrainDescents)
    {
        _tuning = new ProfileTuning(tuning.CapsuleRadius, tuning.CapsuleHalfHeight, tuning.MaxSlopeRadians, tuning.StepHeight);
        _swim = new SwimFractions(tuning.SwimEnterDepthFraction, tuning.SwimExitDepthFraction,
            tuning.SwimSurfaceSubmersionFraction);
        Aquatic = aquatic;
        Areas = areas;
        MaxDropMetres = maxDropMetres == 0 ? 0 : maxDropMetres;
        AllowTerrainDescents = allowTerrainDescents;
        Identity = new(new NavBakeProfile("", tuning, areas)
        {
            Aquatic = aquatic,
            MaxDropMetres = MaxDropMetres,
            AllowTerrainDescents = allowTerrainDescents
        }.ResolveKind(), tuning, MaxDropMetres, allowTerrainDescents);
        Planner = new GroundPlanner(this, straighten: false);
        Map = null!;
    }

    /// <summary>True when the profile was baked aquatic, with float nodes where its body rests while swimming.</summary>
    public bool Aquatic { get; }

    /// <summary>The baked unpowered descent permission in metres. Zero disables Drop topology.
    /// This is a profile permission, independent of manual falling and fall damage.</summary>
    public float MaxDropMetres { get; }

    /// <summary>Whether this profile owns certified continuous-terrain Drop transitions.</summary>
    public bool AllowTerrainDescents { get; }

    /// <summary>The source topology of a whole map. Path worlds have no source topology.</summary>
    internal NavSpace? Space => _graph?.Space;

    /// <summary>Guarded region and point search with exact radius matching and unsmoothed cell-center routes.
    /// <see cref="RouteApproachOptions.StraightenRoutes"/> opts a <see cref="MoveToRange"/> into straightened
    /// routes. Direct callers first call <see cref="Validate(EffectiveMovementBinding)"/> with their runtime binding.</summary>
    public IRegionPathPlanner Planner { get; }

    /// <summary>The baked capsule radius in metres.</summary>
    public float AgentRadius => _graph?.AgentRadius ?? _tuning.Radius;

    /// <summary>The baked full capsule height in metres.</summary>
    public float AgentHeight => _graph?.AgentHeight ?? 2f * _tuning.HalfHeight;

    internal NavTraversalGraph Graph => _graph ?? throw NoWholeMap();

    internal double StepHeight => _tuning.Step;

    /// <summary>The areas that the profile needs and refuses, without what a view excludes.</summary>
    internal NavAreaFilter Areas { get; }

    internal NavProfileIdentity Identity { get; }

    /// <summary>The area footprint over the captured columns, which a bake writes and shares across profiles.</summary>
    internal NavAreaFootprint Footprint => _footprint ?? throw NoWholeMap();

    private static InvalidOperationException NoWholeMap() => new("A profile over a path world holds no bake.");

    /// <summary>Checks captured footprint areas and every directed crossed graph edge.
    /// Unknown, padded, off-grid and incompatible-height endpoints fail. Cross-layer segments must
    /// be one accepted Stair link. This pure guard does not replace live collision resolution. Direct callers first
    /// call <see cref="Validate(EffectiveMovementBinding)"/> with their runtime binding.</summary>
    public bool AllowsSegment(Vector3 fromFeet, Vector3 toFeet) => Map.AllowsSegment(fromFeet, toFeet);

    private readonly record struct ProfileTuning(float Radius, float HalfHeight, float Slope, float Step);
    private readonly record struct SwimFractions(float Enter, float Exit, float Submersion);
}
