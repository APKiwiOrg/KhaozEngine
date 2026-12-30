namespace KhaozEngine.Movement;

/// <summary>How much of an asked area the loaded map covers.</summary>
public enum GroundMapCoverage
{
    /// <summary>Everything of the map that lies in the area is loaded.</summary>
    Whole,

    /// <summary>A part of the map in the area is not loaded, so the answer holds only what is there.</summary>
    Partial,
}
