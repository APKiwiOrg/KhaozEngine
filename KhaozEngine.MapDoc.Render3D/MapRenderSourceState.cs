using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Scene;

namespace KhaozEngine.MapDoc.Render3D;

public sealed record MapRenderSourceState(MapSceneSource Source, MapAssetClosure Closure,
    MapAssetExtentProofSet Extents, MapRenderPolicy Policy, IReadOnlyList<MapSceneScope> Windows)
{
    public KhaozEngine.Render3D.GltfDecodeLimits? DecodeLimits { get; init; }
    public MapRenderAssetLimits? AssetLimits { get; init; }
    /// <summary>Replaces <see cref="MapSceneLimits.MaxPreparedBytes"/> of the source for these windows. Null keeps it.</summary>
    public long? MaxPreparedBytes { get; init; }
    /// <summary>Replaces <see cref="MapSceneLimits.MaxPreparedFaces"/> of the source for these windows. Null keeps it.</summary>
    public int? MaxPreparedFaces { get; init; }
    public IReadOnlyList<MapSceneScope> Windows { get; init; } = Array.AsReadOnly(Windows.ToArray());

    internal MapSceneLimits SceneLimits => MaxPreparedBytes is null && MaxPreparedFaces is null ? Source.Data.Limits
        : Source.Data.Limits with { MaxPreparedBytes = MaxPreparedBytes ?? Source.Data.Limits.MaxPreparedBytes, MaxPreparedFaces = MaxPreparedFaces ?? Source.Data.Limits.MaxPreparedFaces };
}

public sealed record MapRenderTransition(long Epoch, MapSceneStatus Status, MapSceneWitness? AcceptedWitness, MapSceneWitness? PendingWitness)
{
    public MapSceneCapacity? Capacity { get; init; }
    public KhaozEngine.Render2D.NativeImageBackendFailure? BackendFailure { get; init; }
    /// <summary>The roof with an animated asset that refused the scene, or null for every other refusal.</summary>
    public string? RoofPlacementId { get; init; }
    /// <summary>The animated asset of <see cref="RoofPlacementId"/>.</summary>
    public string? RoofAssetId { get; init; }
    public IReadOnlyList<string> Findings { get; init; } = Array.Empty<string>();
}
public sealed record MapRenderReadiness(MapRenderTransition Transition, int Pending, int Ready, long CpuBytes, long GpuBytes, long QueuedBytes);
