using System;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

public sealed partial class GroundNavigation
{
    private readonly WholeGroundMap? _whole;

    /// <summary>Gives a whole profile another map to ask, so tests can run it over blocks.</summary>
    internal static Func<GroundNavigation, GroundMap>? MapForTests { get; set; }

    /// <summary>The map that every question of this profile goes to.</summary>
    internal GroundMap Map { get; }

    /// <summary>The native view of the whole bake.</summary>
    internal NavNativeHandle NativeView => Whole.View;

    internal bool HasNativeViewForTests => Whole.HasView;

    private WholeGroundMap Whole => _whole ?? throw new InvalidOperationException("This profile has no whole map.");
}
