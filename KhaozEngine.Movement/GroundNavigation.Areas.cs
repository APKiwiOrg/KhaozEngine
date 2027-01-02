namespace KhaozEngine.Movement;

public sealed partial class GroundNavigation
{
    internal GroundNavigation? AreaExclusionSource { get; }

    /// <summary>The areas that this view leaves out beside those of its baked profile.</summary>
    internal uint ExcludedAreas { get; }

    /// <summary>Creates an immutable query view that additionally refuses these captured area bits.
    /// The baked graph and captured columns are shared. Zero returns this instance. Views accumulate exclusions
    /// and never widen the baked profile, including when an excluded bit is required by that profile.
    /// Terrain ownership and preparation follow the source, including later evidence rebinding.
    /// Search nodes, edges and supported-walk segments check the complete captured footprint.
    /// Terrain links also check excluded areas across their full certified shell.
    /// The call builds the view's native refusals, which takes tens of milliseconds for a new area. Call it at load.</summary>
    public GroundNavigation ExcludingAreas(uint excludedAreas)
    {
        if (excludedAreas == 0) return this;
        var view = new GroundNavigation(this, excludedAreas);
        // Terrain facts attach after construction, and a map made before them would miss its terrain links.
        if (!AllowTerrainDescents || Terrain is not null) view.Map.Prepare();
        return view;
    }

    private GroundNavigation(GroundNavigation source, uint excludedAreas)
    {
        _graph = source._graph;
        _tuning = source._tuning;
        _swim = source._swim;
        _footprint = source._footprint?.ExcludingAreas(excludedAreas);
        ExcludedAreas = source.ExcludedAreas | excludedAreas;
        Aquatic = source.Aquatic;
        Areas = source.Areas;
        MaxDropMetres = source.MaxDropMetres;
        AllowTerrainDescents = source.AllowTerrainDescents;
        Identity = source.Identity;
        AreaExclusionSource = source.AreaExclusionSource ?? source;
        _whole = source._whole?.For(this) as WholeGroundMap;
        Map = ReferenceEquals(source.Map, source._whole) ? _whole! : source.Map.For(this);
        Planner = new GroundPlanner(this, straighten: false);
    }
}
