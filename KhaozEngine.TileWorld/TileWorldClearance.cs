using System;
using System.Collections.Generic;
using System.IO;

namespace KhaozEngine.TileWorld;

/// <summary>Checks placed meshes against the clearance rules in a held tile world.</summary>
public static class TileWorldClearance
{
    public const string OverlapCode = "clearance.overlap", MeshCode = "clearance.mesh", RuleCode = "clearance.rule";

    /// <summary>Resolves the mesh root against the directory holding the world manifest.</summary>
    public static string ResolveMeshRoot(string worldDirectory, TileClearanceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(worldDirectory);
        ArgumentNullException.ThrowIfNull(settings);
        return Path.GetFullPath(Path.Combine(worldDirectory, settings.MeshRoot));
    }

    /// <summary>Reports rule, mesh and overlap findings in order using the placements captured before mesh acquisition.</summary>
    public static IReadOnlyList<TileWorldIssue> Check(TileWorldDocument doc, TileWorldCatalogs catalogs,
        ITileMeshGeometry meshes)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(catalogs);
        ArgumentNullException.ThrowIfNull(meshes);
        if (doc.Clearance is not { Rules.Count: > 0 }) return [];
        using var hold = TileNativeWorld.Of(doc).HoldCurrent(catalogs);
        try { return TileClearanceAdapter.Check(hold, meshes, throwOnCorruptIndex: true); }
        catch (TileClearanceUnsupportedException error) when (error.MeshRef is null)
        {
            throw new ArgumentNullException("key");
        }
    }
}
