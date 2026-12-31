using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using KhaozEngine.Physics;
using KhaozEngine.Locomotion;

namespace KhaozEngine.TileWorld.Physics;

/// <summary>
/// A tile world described as static colliders: data only, registered with no physics world. Build it once per
/// loaded world and catalog set, and build it again after an edit.
/// </summary>
public sealed partial class TileWorldColliders
{
    readonly byte[] _hash;
    readonly IMovementAnalyticSupportSource _analyticSupport;

    TileWorldColliders(TileCollider[] colliders, byte[] hash, TileGroundSampler ground, TileMediumSampler medium,
        TileColliderProvenance[] provenance, string worldId, TileMovementSnapshot captured, OrdinaryMovementExtent extent)
    {
        Colliders = Array.AsReadOnly(colliders);
        _hash = hash;
        _analyticSupport = new TileAnalyticSupportSource(captured, worldId, provenance);
        Ground = ground;
        Medium = medium;
        _provenance = provenance;
        MovementWorldId = worldId;
        MovementGroundHeight = captured.Height;
        MovementGroundNormal = captured.Normal;
        MovementExtent = extent;
    }

    /// <summary>
    /// Every collider in canonical order: by <see cref="TileColliderKind"/>, then region (z, then x), then anchor tile
    /// (z, then x), then object id. A wall corner lists its two edges in the order the collision baker applies them,
    /// and an object lists its walk surfaces in catalog order. A retained ground shape keeps the captured ground alive.
    /// </summary>
    public IReadOnlyList<TileCollider> Colliders { get; }

    /// <summary>
    /// SHA-256 over every collider in order: its kind byte, its shape as <see cref="PropCollisionFormat.Write"/>
    /// writes it, and its pose as seven little-endian floats (position x, y, z, then orientation x, y, z, w). The same
    /// world and catalogs hash equal on every rebuild and reload, whatever order the regions were created or loaded
    /// in. Turned walk surfaces and collision boxes use the engine's portable trigonometry. Each read returns a fresh copy.
    /// </summary>
    public byte[] Hash => (byte[])_hash.Clone();

    /// <summary>The floor on plane 0, read from the same drawn ground triangles as the ground colliders.</summary>
    public TileGroundSampler Ground { get; }

    /// <summary>The water medium on plane 0, from the water bodies of the loaded regions.</summary>
    public TileMediumSampler Medium { get; }

    /// <summary>
    /// Describes the loaded regions of a document as colliders. Plane 0 and walk surfaces only: objects and walk
    /// surfaces on other planes are skipped, and so are roofs and objects whose archetype the catalogs do not define.
    /// <list type="bullet">
    /// <item><b>Ground:</b> one triangle mesh per region with any drawable tile, the
    /// <see cref="TileGroundTriangles.Build"/> triangles with the second and third index of each swapped so the
    /// one-sided front of a backend mesh faces up, posed at the region's world origin.</item>
    /// <item><b>Wall:</b> one box per edge a placed <c>Wall</c> or <c>WallCorner</c> blocks, as the collision baker
    /// reads its rotation, <see cref="TileColliderOptions.WallThickness"/> thick and centred on the edge.</item>
    /// <item><b>Blocked:</b> one box per tile with no underlay or marked <see cref="TileSettings.Blocked"/>, from the
    /// tile's lowest corner to its highest corner plus <see cref="TileColliderOptions.BlockedHeight"/>, so it stands
    /// above every point of the tile's ground however steep the tile is.</item>
    /// <item><b>Object:</b> a box over a <c>Solid</c> object's rotated footprint, or a <c>Diagonal</c> object's
    /// anchor tile. When the archetype lists <see cref="TileObjectArchetype.CollisionBoxes"/>, one box per authored
    /// box instead, in catalog order, turned with the object and by the box's own yaw.</item>
    /// <item><b>WalkSurface:</b> a box <see cref="TileColliderOptions.WalkSurfaceThickness"/> thick under each walk
    /// surface's top, over its rectangle as <see cref="TileWalkSurfaces"/> resolves it. A rectangle that resolves
    /// empty gets none. Neither does a surface whose placed values or turned corners a float cannot hold, checked
    /// against the same finite widened bounds as an authored collision box. Other surfaces and objects still build,
    /// and the collider hash, provenance and movement registration digest cover only the colliders built.</item>
    /// </list>
    /// A wall or footprint object box's top is the height the model stands at,
    /// <see cref="TileObjectPlacement.AnchorPosition"/>, plus the archetype's
    /// <see cref="TileObjectArchetype.CollisionHeight"/>. Its bottom is the lower of the lowest ground corner under it
    /// and that standing height, so it never inverts on a steep slope. An authored collision box spans its own
    /// bottom and top above that standing height instead, and one that rests on the base reaches down to the lowest
    /// ground corner under it the same way. Every box is axis-aligned except a walk surface or a collision box turned
    /// off a quarter turn.
    /// <para>A <see cref="TileSettings.NoDraw"/> tile gets no ground triangle, so it is a hole in the
    /// physics floor. NoDraw marks a plane whose floor is an object, the upper-floor case this round leaves
    /// out.</para>
    /// <para>The floor and water samplers, <see cref="Ground"/> and <see cref="Medium"/>, are built here from the same
    /// document and catalogs.</para>
    /// </summary>
    /// <param name="document">The world. Only its loaded regions are read.</param>
    /// <param name="catalogs">The archetypes its objects are placed from and the materials that mark water.</param>
    /// <param name="options">Thicknesses and the blocked height, defaults when null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> or <paramref name="catalogs"/> is
    /// null.</exception>
    /// <exception cref="TileColliderOptionsRangeException"><see cref="TileColliderOptions.WallThickness"/>,
    /// <see cref="TileColliderOptions.WalkSurfaceThickness"/> or a set <see cref="TileColliderOptions.BlockedHeight"/>
    /// is not a finite number above 0. Carries <see cref="TileColliderOptionsRefusal.OptionNotFinitePositive"/>,
    /// <see cref="TileColliderOptionsRangeException.OptionName"/>, ParamName = options and ActualValue.</exception>
    /// <exception cref="TileWorldException">A placed <c>Wall</c> or <c>WallCorner</c> object's archetype, or a placed
    /// <c>Solid</c> or <c>Diagonal</c> one that lists no collision boxes, has no
    /// <see cref="TileObjectArchetype.CollisionHeight"/>. Carries
    /// <see cref="TileWorldRefusal.ColliderCollisionHeightMissing"/>, <see cref="TileWorldException.ArchetypeId"/>,
    /// <see cref="TileWorldException.CollisionKind"/>, <see cref="TileWorldException.ObjectId"/> and
    /// <see cref="TileWorldException.Tile"/>.</exception>
    public static TileWorldColliders Build(TileWorldDocument document, TileWorldCatalogs catalogs,
                                           TileColliderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(catalogs);
        RequireTileSize(document.TileSize);
        return BuildNative(document, catalogs, options, null);
    }

    /// <summary>Builds a captured ordinary movement world under the installer's authoritative world identity.</summary>
    public static TileWorldColliders Build(TileWorldDocument document, TileWorldCatalogs catalogs,
        string worldId, TileColliderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(catalogs);
        RequireTileSize(document.TileSize);
        if (string.IsNullOrWhiteSpace(worldId)) throw new ArgumentException("A movement world identity is required.", nameof(worldId));
        return BuildNative(document, catalogs, options, worldId);
    }

    static TileWorldColliders BuildNative(TileWorldDocument document, TileWorldCatalogs catalogs,
        TileColliderOptions? options, string? capturedWorldId)
    {
        options ??= new TileColliderOptions();
        RequirePositive(options.WallThickness, nameof(TileColliderOptions.WallThickness));
        RequirePositive(options.WalkSurfaceThickness, nameof(TileColliderOptions.WalkSurfaceThickness));
        if (options.BlockedHeight is { } blockedHeight)
            RequirePositive(blockedHeight, nameof(TileColliderOptions.BlockedHeight));

        var regions = document.Regions.Keys.OrderBy(region => region.Rz).ThenBy(region => region.Rx).ToArray();
        using var hold = TileNativeWorld.Of(document).HoldCurrent(regions.Length == 0 ? TileWorldCatalogs.Empty() : catalogs);
        var rows = TileNativeColliderRows.Read(hold, regions.Length, options.WallThickness,
            options.BlockedHeight ?? document.PlaneHeight, options.WalkSurfaceThickness);
        var snapshot = TileNativeColliderRows.Capture(hold, regions.Length, capturedWorldId is null);
        var captured = new TileMovementSnapshot(document, regions, snapshot);
        var colliders = new TileCollider[rows.Rows.Length];
        var owners = new TileColliderProvenance[rows.Rows.Length];
        for (int i = 0; i < rows.Rows.Length; i++)
        {
            var row = rows.Rows[i];
            var kind = (TileColliderKind)row.Kind;
            PhysicsShape shape = row.Vertices is { } vertices
                ? captured.WeakGroundMesh(row.Region, vertices, row.Indices!)
                : new BoxShape(row.HalfExtents);
            colliders[i] = new(kind, shape, new Pose(row.Position, row.Orientation));
            string owner = kind switch
            {
                TileColliderKind.Ground => FormattableString.Invariant($"ground/{row.Region.Rx}/{row.Region.Rz}/0"),
                TileColliderKind.Blocked => FormattableString.Invariant($"blocked/{row.Tile.Plane}/{row.Tile.X}/{row.Tile.Z}"),
                _ => FormattableString.Invariant($"placed/{row.ObjectId}"),
            };
            owners[i] = new(owner, row.Minimum, row.Maximum)
            {
                GroundRegion = kind == TileColliderKind.Ground ? row.Region : null,
            };
        }
        string worldId = capturedWorldId ?? snapshot.ContentId!;
        var medium = new TileMediumSampler(document, catalogs, regions, worldId, captured);
        var built = new TileWorldColliders(colliders, rows.Hash, new TileGroundSampler(document, regions), medium,
            owners, worldId, captured, DescribeExtent(document, regions, owners, captured, medium));
        GC.KeepAlive(rows.Rows);
        return built;
    }
    internal static TileWorldColliders BuildManagedReference(TileWorldDocument document, TileWorldCatalogs catalogs)
        => BuildCore(document, catalogs, TileMovementSnapshot.ContentWorldId(document, document.Regions.Keys.ToArray()), null);

    static TileWorldColliders BuildCore(TileWorldDocument document, TileWorldCatalogs catalogs,
        string worldId, TileColliderOptions? options)
    {
        options ??= new TileColliderOptions();
        RequirePositive(options.WallThickness, nameof(TileColliderOptions.WallThickness));
        RequirePositive(options.WalkSurfaceThickness, nameof(TileColliderOptions.WalkSurfaceThickness));
        if (options.BlockedHeight is { } blockedHeight)
            RequirePositive(blockedHeight, nameof(TileColliderOptions.BlockedHeight));

        RegionCoord[] regions = document.Regions.Keys.OrderBy(c => c.Rz).ThenBy(c => c.Rx).ToArray();
        TileObject[] placed = TileColliderBuilder.PlacedObjects(document, regions);
        var colliders = new List<TileCollider>();
        var provenance = new List<TileColliderProvenance>();
        TileColliderBuilder.AddGround(document, regions, colliders, provenance);
        TileColliderBuilder.AddWalls(document, catalogs, placed, options.WallThickness, colliders, provenance);
        TileColliderBuilder.AddBlocked(document, regions, options.BlockedHeight ?? document.PlaneHeight, colliders, provenance);
        TileColliderBuilder.AddObjects(document, catalogs, placed, colliders, provenance);
        TileColliderBuilder.AddWalkSurfaces(document, catalogs, placed, options.WalkSurfaceThickness, colliders, provenance);

        TileCollider[] ordered = colliders.ToArray();
        var captured = new TileMovementSnapshot(document, regions);
        var medium = new TileMediumSampler(document, catalogs, regions, worldId, captured);
        TileColliderProvenance[] owners = provenance.ToArray();
        return new TileWorldColliders(ordered, HashOf(ordered), new TileGroundSampler(document, regions), medium,
            owners, worldId, captured, DescribeExtent(document, regions, owners, captured, medium));
    }

    /// <summary>
    /// Adds every collider to a physics world as a static, in <see cref="Colliders"/> order. The colliders are in
    /// absolute document coordinates and the world speaks relative to its <see cref="IPhysicsWorld.Origin"/>, so each
    /// pose is moved by that origin once, here. A later <see cref="IPhysicsWorld.Rebase"/> moves the statics with the
    /// rest of the world. <see cref="Ground"/> and <see cref="Medium"/> still answer in document coordinates, so a
    /// caller stepping a body in a rebased world adds the origin to the coordinates it hands them and takes it off the
    /// heights they answer.
    /// <para>If the world refuses a static partway through, the statics already added are removed again and the
    /// world's exception is rethrown, so a failed call leaves nothing behind.</para>
    /// </summary>
    /// <param name="world">The world to add the statics to.</param>
    /// <returns>The handles, to remove the statics again.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="world"/> is null.</exception>
    /// <exception cref="AggregateException">Adding failed and removing what was added failed too. The add failure is
    /// the first inner exception.</exception>
    public TileColliderRegistration AddTo(IPhysicsWorld world)
        => TileColliderInstallation.Install(world, Colliders, _provenance, MovementWorldId, MovementExtent, null, _analyticSupport);

    /// <summary>
    /// Adds only selected colliders as statics, retaining their canonical owners, absolute bounds and the full
    /// resident movement extent. Physical poses are moved by <see cref="IPhysicsWorld.Origin"/> once, as in
    /// <see cref="AddTo(IPhysicsWorld)"/>. Handles are compact, with original indices in
    /// <see cref="TileColliderRegistration.ColliderIndices"/>.
    /// <para>The policy runs synchronously once per collider in <see cref="Colliders"/> order, on absolute
    /// document-space data, before reading the origin or adding any static. It must be pure for this call: do not
    /// mutate the document, shapes or world, re-enter installation, or depend on concurrently changing state.
    /// Decisions are captured and the callback is never invoked again by the registration.</para>
    /// <para>A callback failure is rethrown unchanged without inserting statics. An add failure removes successfully
    /// added selected statics through the same cleanup path as <see cref="AddTo(IPhysicsWorld)"/>.</para>
    /// </summary>
    /// <param name="world">The caller-owned world to add the selected statics to.</param>
    /// <param name="include">A pure policy returning true to retain a whole collider, or false to omit it.</param>
    /// <returns>The selected handles and original collider indices, including an empty disposable registration when
    /// nothing is selected.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="world"/> or <paramref name="include"/> is null.</exception>
    /// <exception cref="AggregateException">Adding and rollback both failed. The add failure is first.</exception>
    public TileColliderRegistration AddTo(IPhysicsWorld world, Func<TileCollider, bool> include)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(include);
        return TileColliderInstallation.Install(world, Colliders, _provenance, MovementWorldId, MovementExtent, include, _analyticSupport);
    }

    static void RequirePositive(float value, string option)
    {
        if (!(float.IsFinite(value) && value > 0f))
            throw new TileColliderOptionsRangeException(TileColliderOptionsRefusal.OptionNotFinitePositive,
                $"{nameof(TileColliderOptions)}.{option} must be a finite number above 0.", "options", value)
            { OptionName = option };
    }

    static void RequireTileSize(float tileSize)
    {
        if (!(float.IsFinite(tileSize) && tileSize > 0f))
            throw new TileWorldException(TileWorldRefusal.ManifestTileSizeInvalid, "Tile size must be finite and positive.")
            { Field = "tileSize", TileSize = tileSize };
    }

    static byte[] HashOf(TileCollider[] colliders)
    {
        const int headerBytes = 7;
        const int vectorBytes = 3 * sizeof(float);
        const int poseBytes = 7 * sizeof(float);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var fallback = new MemoryStream();
        Span<byte> record = stackalloc byte[headerBytes + vectorBytes + poseBytes];
        Span<byte> pose = record[(headerBytes + vectorBytes)..];
        BinaryPrimitives.WriteUInt32LittleEndian(record[1..], PropCollisionFormat.Magic);
        record[5] = PropCollisionFormat.Version;
        bool packedMesh = BitConverter.IsLittleEndian && Unsafe.SizeOf<Vector3>() == vectorBytes;
        foreach (TileCollider collider in colliders)
        {
            record[0] = (byte)collider.Kind;
            WritePose(pose, collider.Pose);
            if (collider.Shape is BoxShape box)
            {
                record[6] = PropCollisionFormat.KindBox;
                BinaryPrimitives.WriteSingleLittleEndian(record[7..], box.HalfExtents.X);
                BinaryPrimitives.WriteSingleLittleEndian(record[11..], box.HalfExtents.Y);
                BinaryPrimitives.WriteSingleLittleEndian(record[15..], box.HalfExtents.Z);
                sha.AppendData(record);
                continue;
            }

            if (packedMesh && collider.Shape is TriangleMeshShape mesh)
            {
                record[6] = PropCollisionFormat.KindTriangleMesh;
                Span<byte> count = record.Slice(headerBytes, sizeof(int));
                BinaryPrimitives.WriteInt32LittleEndian(count, mesh.Vertices.Length);
                sha.AppendData(record[..(headerBytes + sizeof(int))]);
                sha.AppendData(MemoryMarshal.AsBytes(mesh.Vertices.AsSpan()));
                BinaryPrimitives.WriteInt32LittleEndian(count, mesh.Indices.Length);
                sha.AppendData(count);
                sha.AppendData(MemoryMarshal.AsBytes(mesh.Indices.AsSpan()));
            }
            else
            {
                sha.AppendData(record[..1]);
                fallback.SetLength(0);
                PropCollisionFormat.Write(collider.Shape, fallback);
                sha.AppendData(fallback.GetBuffer(), 0, (int)fallback.Length);
            }
            sha.AppendData(pose);
        }
        return sha.GetHashAndReset();
    }

    static void WritePose(Span<byte> bytes, Pose pose)
    {
        BinaryPrimitives.WriteSingleLittleEndian(bytes[0..], pose.Position.X);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[4..], pose.Position.Y);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[8..], pose.Position.Z);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[12..], pose.Orientation.X);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[16..], pose.Orientation.Y);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[20..], pose.Orientation.Z);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[24..], pose.Orientation.W);
    }
}
