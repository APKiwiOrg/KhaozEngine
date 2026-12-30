using System;

namespace KhaozEngine.TileWorld;

/// <summary>The representation retained for one authored region.</summary>
public enum TileRegionResidencyState
{
    /// <summary>No CPU snapshot or region-owned GPU handle is retained.</summary>
    Unloaded,
    /// <summary>Render-only far representation. It carries no picking or ordinary prop batches.</summary>
    Decor,
    /// <summary>The full interactive representation used by existing TileWorld views.</summary>
    Gameplay,
}

/// <summary>The inclusive Chebyshev radii, in regions, of a <see cref="TileRegionResidency"/>, and its loads per update.</summary>
public sealed record TileRegionResidencyProfile(int GameplayRadius, int DecorRadius, int UnloadRadius,
    int MaxLoadsPerUpdate = 2)
{
    /// <summary>Throws an <see cref="ArgumentException"/> for rings that are not strictly ordered or a budget below 1.</summary>
    public void Validate(string? paramName = null)
    {
        if (GameplayRadius < 0)
            throw new ArgumentException($"GameplayRadius ({GameplayRadius}) must not be negative.", paramName);
        if (DecorRadius <= GameplayRadius)
            throw new ArgumentException(
                $"DecorRadius ({DecorRadius}) must exceed GameplayRadius ({GameplayRadius}).", paramName);
        if (UnloadRadius <= DecorRadius)
            throw new ArgumentException(
                $"UnloadRadius ({UnloadRadius}) must exceed DecorRadius ({DecorRadius}).", paramName);
        if (MaxLoadsPerUpdate < 1)
            throw new ArgumentException($"MaxLoadsPerUpdate ({MaxLoadsPerUpdate}) must be positive.", paramName);
    }

    /// <summary>Classifies one region relative to a focus region. A region already held by the view receives the
    /// unload hysteresis band. A missing region does not enter that band.</summary>
    /// <param name="region">Candidate region.</param>
    /// <param name="focus">Region containing the current focus.</param>
    /// <param name="currentlyResident">Whether the candidate already has state in the view.</param>
    public TileRegionResidencyState Classify(RegionCoord region, RegionCoord focus, bool currentlyResident)
    {
        int distance = Math.Max(Math.Abs(region.Rx - focus.Rx), Math.Abs(region.Rz - focus.Rz));
        if (distance <= GameplayRadius) return TileRegionResidencyState.Gameplay;
        if (distance <= DecorRadius || currentlyResident && distance <= UnloadRadius)
            return TileRegionResidencyState.Decor;
        return TileRegionResidencyState.Unloaded;
    }
}
