using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

public sealed partial class GroundNavigation
{
    internal GroundNavigation? AreaExclusionSource { get; }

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
        if (!AllowTerrainDescents || Terrain is not null) _ = view.NativeView;
        return view;
    }

    private GroundNavigation(GroundNavigation source, uint excludedAreas)
    {
        Graph = source.Graph;
        _tuning = source._tuning;
        _swim = source._swim;
        _footprint = source._footprint.ExcludingAreas(excludedAreas);
        _nativeGate = source._nativeGate;
        Aquatic = source.Aquatic;
        MaxDropMetres = source.MaxDropMetres;
        AllowTerrainDescents = source.AllowTerrainDescents;
        Identity = source.Identity;
        AreaExclusionSource = source.AreaExclusionSource ?? source;
        Planner = new ProfilePlanner(this, new GridPathPlanner(Graph.Space, Graph,
            link => ContactTerrainAreaExclusions.Allows(this, link)));
    }
}
