using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Terrain;

namespace KhaozEngine.TileWorld;

/// <summary>Detached CPU input for one profile build. Workers read only the input.</summary>
internal abstract record TileProfileBuildInput;

/// <summary>The CPU result of one profile build, applied on the scene thread.</summary>
internal abstract record TileProfileBuildOutput;

/// <summary>One region-plane's ground capture, materials and mesher settings. The snapshot is there only for a
/// build that records an optical surface.</summary>
internal sealed record TileGroundBuildInput(
    TileGroundCapture Capture,
    TileWorldDocument? Witness,
    TileWorldCatalogs Catalogs,
    RegionCoord Region,
    int Plane,
    TileGroundLod Lod,
    TileGroundMesherOptions Options, TileWaterPreparation Water) : TileProfileBuildInput;

/// <summary>A built ground mesh, null when the region-plane has no drawable tile.</summary>
internal sealed record TileGroundBuildOutput(TileGroundCpuBuild Ground, TileWaterPreparation Water) : TileProfileBuildOutput;

/// <summary>A built region cover batch, and its finished draw batch where the scene asked for one.</summary>
internal sealed record TileCoverBuildOutput(IReadOnlyList<GroundCoverInstance> Cover, GroundCoverFoliage? Foliage)
    : TileProfileBuildOutput
{
    /// <summary>True where the rows are the ones already shown, whose batch is uploaded.</summary>
    internal bool Kept { get; init; }

    // Without a finished batch the scene expands the rows itself, at about one instance of 96 bytes a plant.
    internal long UploadBytes => Kept ? 0 : Foliage?.UploadBytes ?? Cover.Count * 96L;
}

// The one background owner of profile ground and cover. Every request carries a view-wide generation, so a
// result can only land on the residency, plane and kind that asked for it, even across demotion and reload.
public sealed partial class TileWorldView
{
    readonly TileWorldBuildQueue<TileProfileBuildInput, TileProfileBuildOutput> _profileBuilds;
    // The headless witness of every ground and cover CPU build, synchronous or worker. Null outside tests.
    readonly Action<TileWorldBuildKey>? _onCpuBuild;
    long _profileGeneration;

    // About a millisecond of copying on the machine the copy times were measured on.
    internal const long ProfileUploadByteLimit = 8L << 20;

    internal long UploadByteLimit
    {
        get => _profileBuilds.UploadByteLimit;
        set => _profileBuilds.UploadByteLimit = value;
    }

    static long UploadBytesOf(TileProfileBuildOutput output) => output switch
    {
        TileGroundBuildOutput ground => ground.Ground.Prepared?.UploadBytes ?? 0,
        TileCoverBuildOutput cover => cover.UploadBytes,
        _ => 0,
    };

    /// <summary>Profile builds still queued, running or awaiting their frame apply.</summary>
    internal int TrackedProfileBuilds => _profileBuilds.TrackedCount + IdleChangeCount();

    /// <summary>Ground ring and material captures taken on the frame thread for profile builds.</summary>
    internal int GroundCaptures { get; private set; }

    internal Action<int, int>? GroundManifestRead { get; set; }

    internal int MaterialCaptures { get; private set; }

    internal Action<TileGroundCapture>? GroundCaptured { get; set; }

    internal Action<TileCoverRowsInput>? CoverTaken { get; set; }

    long NextProfileGeneration() => ++_profileGeneration;

    TileWorldDocument CaptureGround(RegionCoord region)
    {
        EnsureWaterSources(region);
        GroundCaptures++;
        return TileWorldBuildSnapshot.CaptureGround(_doc, region, GroundSurfaceRequested, GroundManifestRead);
    }

    TileWorldCatalogs CaptureMaterials()
    {
        MaterialCaptures++;
        return TileWorldBuildSnapshot.CaptureMaterials(_catalogs);
    }

    // Runs on a worker, or inline only for an explicit prime. Reads nothing but the detached input.
    TileProfileBuildOutput BuildProfileCpu(TileWorldBuildRequest<TileProfileBuildInput> request)
    {
        _onCpuBuild?.Invoke(request.Key);
        return request.Input switch
        {
            TileGroundBuildInput ground => new TileGroundBuildOutput(TileGroundCpuBuild.Build(ground.Capture,
                ground.Witness, ground.Catalogs, ground.Region, ground.Plane, ground.Lod, ground.Options),
                ground.Water),
            TileCoverJob cover => cover.Run(),
            TileWaterCertificationInput certification => certification.Build(_proofs.Permit()),
            _ => throw new InvalidOperationException($"Unknown profile build input {request.Input.GetType().Name}."),
        };
    }

    // Hands the world over before the view changes anything, so a refused hand-over leaves the view as it was. The
    // captures that follow meet the same version.
    void AskForWorld() => TileGroundLease.Take(_doc, _catalogs).Dispose();

    // The queue calls this for every request, run or dropped, and twice for one that it ran inline.
    static void ReleaseProfileInput(TileProfileBuildInput input)
    {
        (input as TileGroundBuildInput)?.Capture.Dispose();
        (input as TileCoverJob)?.Release();
    }

    void ApplyProfileBuild(TileWorldBuildResult<TileProfileBuildOutput> result)
    {
        switch (result.Payload)
        {
            case TileGroundBuildOutput ground:
                ApplyGround(result.Key, result.Generation, ground.Ground, ground.Water);
                break;
            case TileCoverBuildOutput cover:
                ApplyCover(result.Key.Region, result.Generation, cover);
                break;
            case TileWaterCertificationOutput certification:
                ApplyProof(result.Key, result.Generation, certification);
                break;
        }
    }

    void PumpProfileBuilds(Vector3 focus)
    {
        int x = (int)MathF.Floor(TileWorldSpace.TileX(focus.X, _doc.TileSize));
        int z = (int)MathF.Floor(TileWorldSpace.TileZ(focus.Z, _doc.TileSize));
        _usedWaterStep = false;
        try
        {
            _profileBuilds.Pump(RegionCoord.Of(x, z), _canApplyProfileBuild);
            if (!_usedWaterStep) CaptureNextChange();
        }
        finally { DropFailedProofs(); }
    }
}
