using System;
using System.Collections.Generic;
using KhaozEngine.Locomotion;

namespace KhaozEngine.TileWorld.Physics;

/// <summary>
/// The water medium of a tile world on plane 0, from the bodies <see cref="TileWaterBodies.Collect"/> finds in each
/// region loaded at build. A point is in water when it is over a body and the feet are below that body's surface,
/// <see cref="TileWaterBody.SurfaceY"/>, so a body standing on a deck above a river stays dry. The in-water medium
/// carries the surface height and leaves the wade speed to the movement tuning.
/// <para>Every water tile's surface is collected once into a per-tile table, so a call is one lookup with no search
/// and no allocation. The table is a snapshot of the document it was built from, so a document edited after
/// <see cref="TileWorldColliders.Build(TileWorldDocument, TileWorldCatalogs, TileColliderOptions?)"/> needs a rebuild.</para>
/// <para>A computed nonuniform trace prepares each selected prism and face once. Hit preparations occupy an
/// optional 4 MiB per-thread slab, with one temporary workspace for 176 bases and ten planes. Exhaustion uses
/// direct evaluation. Geometry-only terms are cached under matching floating point controls. Every miss resets
/// query headers and lazy masks, and no preparation survives its trace.</para>
/// <para>The table and the water field are read-only after construction, so several threads may call the sampler at
/// once. The field's columns, boundaries and index are immutable. Prism traces use bounded per-thread scratch and
/// an instance-owned exact-query memo with four thread tables of 128 entries each, retaining at most eight spans
/// and 48 contacts per entry. Query bits, buffer lengths, space and floating point controls must match.
/// A fixed hash index locates the FIFO slot and always checks the complete key for equality.
/// A hit reproduces every output bit, caller-owned references, caller buffer contents, refusals and validation
/// outside the kernel. Joined-triangle boundary ids replay by string value. Sticky floating point status
/// is excluded because the kernel itself can leave different status across compiled tiers for the same inputs.
/// Work counters report executed work rather than replayed work. Entries survive ticks until oldest-insertion
/// eviction. A hit is an optimization, never a guarantee. Readers without a table or a supported control reader
/// run uncached, as do oversized results or space identifiers over 256 characters. A separate eight-entry tier
/// retains flat traces and larger prism results, at most 64 spans and 256 contacts each. Its four thread tables
/// each cap owned storage at 256 KiB and independently charge at most 16 KiB of retained identifier strings.
/// Small-tier counters keep their meanings. Cheap dry flat traces and point queries bypass the added tier.
/// <see cref="SampleCentreWater"/>, <see cref="TraceWater"/>, <see cref="SemanticIdentity"/>, <see cref="Generation"/>,
/// <see cref="Extent"/>, <see cref="MediumAt"/> and <see cref="MediumDelegate"/> are endorsed providers for a parallel
/// contact navigation bake.</para>
/// </summary>
public sealed partial class TileMediumSampler : IMovementWaterField
{
    // The one plane this round describes.
    const int Plane = 0;

    readonly float _tileSize;
    readonly Dictionary<(int X, int Z), float> _surfaceByTile = new();

    internal TileMediumSampler(TileWorldDocument document, TileWorldCatalogs catalogs, RegionCoord[] regions)
        : this(document, catalogs, regions, TileMovementSnapshot.ContentWorldId(document, regions))
    {
    }

    internal TileMediumSampler(TileWorldDocument document, TileWorldCatalogs catalogs, RegionCoord[] regions, string worldId,
        TileMovementSnapshot? captured = null)
    {
        if (string.IsNullOrWhiteSpace(worldId)) throw new ArgumentException("A movement world identity is required.", nameof(worldId));
        _tileSize = document.TileSize;
        _field = new FieldSnapshot(document, catalogs, regions, worldId, captured ?? TileMovementSnapshot.Capture(document, regions));
        foreach (RegionCoord region in regions)
            foreach (TileWaterBody body in TileWaterBodies.Collect(document, catalogs, region, Plane))
                foreach (TileRect rect in body.Rects)
                    for (int z = rect.Z; z < rect.Z1; z++)
                        for (int x = rect.X; x < rect.X1; x++)
                            _surfaceByTile[(x, z)] = body.SurfaceY;
        MediumDelegate = MediumAt;
    }

    /// <summary><see cref="MediumAt"/> as the medium delegate the movement step takes, created once.</summary>
    public Func<float, float, float, MovementMedium> MediumDelegate { get; }

    /// <summary>The medium at a world point for feet at a height: in water at the body's surface when the point is
    /// over a water tile and <paramref name="feetY"/> is below that surface, otherwise
    /// <see cref="MovementMedium.Dry"/>.</summary>
    /// <param name="worldX">World x in metres.</param>
    /// <param name="worldZ">World z in metres, which runs against tile z.</param>
    /// <param name="feetY">The height of the feet in metres.</param>
    public MovementMedium MediumAt(float worldX, float worldZ, float feetY)
    {
        int x = (int)MathF.Floor(TileWorldSpace.TileX(worldX, _tileSize));
        int z = (int)MathF.Floor(TileWorldSpace.TileZ(worldZ, _tileSize));
        return _surfaceByTile.TryGetValue((x, z), out float surfaceY) && feetY < surfaceY
            ? new MovementMedium(surfaceY, inWater: true)
            : MovementMedium.Dry;
    }
}
