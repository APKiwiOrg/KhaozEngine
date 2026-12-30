using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Attachments.Render3D;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Terrain;
using TileGroundMaterialHandle = KhaozEngine.Render3D.Scene3D.TileGroundMaterialHandle;

namespace KhaozEngine.TileWorld;

/// <summary>One TileWorld view's adapter around the shared prop-cluster renderer.</summary>
public interface ITileWorldPropClusterOwner : IDisposable
{
    /// <summary>Build one detached cluster generation without GPU access.</summary>
    PropClusterCpuBuild BuildCpu(PropClusterBuildRequest request);

    /// <summary>Apply one completed generation on the scene thread.</summary>
    void Apply(PropClusterKey key, PropClusterCpuBuild build);

    /// <summary>Force the next accepted build to replace the current generation.</summary>
    void Invalidate(PropClusterKey key);

    /// <summary>Release one region-plane layer.</summary>
    void Unload(PropClusterKey key);

    /// <summary>Draw all retained layers once for this frame.</summary>
    void Draw(Vector3 focus);

    /// <summary>Draw retained layers with generation-aware colour and shadow visibility, returning placement
    /// totals. Older adapters retain their existing Draw path for uncontrolled layers and return no counts.
    /// A roof layer requires an implementation that supports visibility-aware submission.</summary>
    PropClusterDrawCounts DrawWithVisibility(Vector3 focus, IPropClusterVisibility visibility)
    {
        if (visibility.RequiresVisibility)
            throw new NotSupportedException("This prop cluster owner does not support visibility-aware draws.");
        Draw(focus);
        return default;
    }

    /// <summary>Reports the exact individual and merged choices used by the retained cluster's draw.</summary>
    bool TryGetDrawState(PropClusterKey key, Vector3 focus, out PropClusterDrawState state)
    {
        state = default;
        return false;
    }
}

/// <summary>The slice of a 3D scene a tile world draws through: upload and free a ground mesh, draw one at a
/// world transform, upload and free an archetype's prop parts, and queue a placement list through the prop path.
/// Shaped exactly on what <see cref="Scene3D"/> and the prop renderer already offer, because its job is to let
/// the view's bookkeeping run without a device, not to add an abstraction of its own. The shipped implementation
/// is <see cref="Scene3DTileWorldScene"/>, and the tests drive a recording fake.</summary>
public interface ITileWorldScene
{
    /// <summary>The render frame of the current picture, shared with cut-aware picks.</summary>
    InteriorCutFrame InteriorCutFrame => default;

    /// <summary>Publish the interior field shared by the picture and this view's picks.</summary>
    void SetInteriorCut(InteriorHeightField? field) { }

    /// <summary>Create one view-owned adapter around the shared prop-cluster renderer.</summary>
    ITileWorldPropClusterOwner CreatePropClusterOwner() =>
        throw new NotSupportedException("This tile-world scene does not support prop clusters.");

    /// <summary>Uploads one region-plane's ground mesh and returns its handle.</summary>
    MeshHandle LoadMesh(GltfMesh mesh);

    /// <summary>Frees a ground-mesh handle. A default handle is a no-op.</summary>
    void UnloadMesh(MeshHandle handle);

    /// <summary>Queues one ground mesh at its world transform for this frame.</summary>
    void DrawMesh(MeshHandle handle, Matrix4x4 world);

    /// <summary>Queues one translucent, unlit, depth-tested mesh in the overlay pass. An implementation that
    /// cannot reach that pass refuses the call rather than silently drawing an opaque mesh.</summary>
    /// <exception cref="NotSupportedException">This scene implementation has no overlay-mesh pass.</exception>
    void DrawOverlayMesh(MeshHandle handle, Matrix4x4 world) =>
        throw new NotSupportedException("This tile-world scene does not support translucent overlay meshes.");

    /// <summary>Queues one rigid mesh with a dissolve threshold, edge width and edge colour. Defaults to the
    /// solid draw so an implementation written before rigid dissolve support keeps compiling and keeps the body
    /// visible.</summary>
    void DrawMeshDissolved(MeshHandle handle, Matrix4x4 world, float dissolve, float edgeWidth, Color edgeColor) =>
        DrawMesh(handle, world);

    /// <summary>Queues one rigid mesh from a full draw descriptor, its motion key included. The
    /// <see cref="MotionKey"/> lets the engine find the draw's previous transform so temporal rendering reprojects it,
    /// so it must stay the same across frames and be unique per draw: each part of a multi-part body takes its own
    /// key, derived with <see cref="MotionKey.Combine"/>. Defaults to the solid or dissolved mesh draw, which keeps an
    /// implementation written before descriptors compiling and keeps the body visible. That fallback keeps the mesh,
    /// the transform and the dissolve with its edge. It drops the key, the tint, the material, <c>ShadowMobility</c>, <c>CastsShadows</c> and
    /// <c>InvertShadowDissolve</c>, and does not forward <c>DissolveComplement</c>. It draws nothing for a shadow-only
    /// descriptor, which an older scene never cast. It also draws nothing for a complement phase above one half with
    /// no dissolve. <see cref="Scene3D"/> shows no body for that draw, at most a shadow, so the fallback treats it like
    /// a shadow-only draw.</summary>
    /// <exception cref="DrawAdmissionArgumentException">The descriptor is shadow-only and casts no shadow.
    /// <see cref="DrawAdmissionRefusal.ShadowOnlyWithoutCasting"/> is the shared queue reason.
    /// It names <c>draw</c> as its parameter and carries both shadow flags.</exception>
    void DrawMesh(in RigidInstanceDraw draw)
    {
        if (draw.ShadowOnly && !draw.CastsShadows)
            throw new DrawAdmissionArgumentException(DrawAdmissionRefusal.ShadowOnlyWithoutCasting,
                "A shadow-only instance must cast shadows: shadowOnly with castsShadows false draws in neither pass.",
                nameof(draw))
            { ShadowOnly = draw.ShadowOnly, CastsShadows = draw.CastsShadows };
        // The colour pass and the plain shadow passes read a phase above one half as the complement, which keeps
        // nothing at a threshold of zero. An inverted shadow ignores the phase, so such a draw is at most a shadow.
        if (draw.ShadowOnly || (draw.DissolveComplement > 0.5f && draw.Dissolve <= 0f)) return;
        if (draw.Dissolve > 0f)
            DrawMeshDissolved(draw.Mesh, draw.World, draw.Dissolve, draw.DissolveEdgeWidth, draw.DissolveEdgeColor);
        else DrawMesh(draw.Mesh, draw.World);
    }

    /// <summary>Uploads one skinned mesh. An implementation that cannot preserve its skin refuses the call.</summary>
    /// <exception cref="NotSupportedException">This scene implementation has no skinned-mesh pass.</exception>
    SkinnedMeshHandle LoadSkinnedMesh(SkinnedGltfMesh mesh) =>
        throw new NotSupportedException("This tile-world scene does not support skinned meshes.");

    /// <summary>Uploads one skinned mesh with its decoded glTF material maps. An implementation that cannot
    /// preserve its skin refuses the call.</summary>
    /// <exception cref="NotSupportedException">This scene implementation has no skinned-mesh pass.</exception>
    SkinnedMeshHandle LoadSkinnedMesh(SkinnedGltfMesh mesh, GltfMaterialMaps maps) =>
        throw new NotSupportedException("This tile-world scene does not support skinned meshes.");

    /// <summary>Frees a skinned-mesh handle. An implementation without skinned meshes refuses the call.</summary>
    /// <exception cref="NotSupportedException">This scene implementation has no skinned-mesh pass.</exception>
    void UnloadSkinnedMesh(SkinnedMeshHandle handle) =>
        throw new NotSupportedException("This tile-world scene does not support skinned meshes.");

    /// <summary>Queues one skinned mesh with this frame's bone palette, world transform and tint. An implementation
    /// that cannot preserve its skin refuses the call.</summary>
    /// <exception cref="NotSupportedException">This scene implementation has no skinned-mesh pass.</exception>
    void DrawSkinned(SkinnedMeshHandle handle, ReadOnlySpan<Matrix4x4> boneMatrices, Matrix4x4 world, Color tint) =>
        throw new NotSupportedException("This tile-world scene does not support skinned meshes.");

    /// <summary>Queues one skinned mesh with the scene's dissolve treatment. An implementation that cannot
    /// preserve its skin refuses the call.</summary>
    /// <exception cref="NotSupportedException">This scene implementation has no skinned-mesh pass.</exception>
    void DrawSkinnedDissolved(SkinnedMeshHandle handle, ReadOnlySpan<Matrix4x4> boneMatrices, Matrix4x4 world,
        Color tint, float dissolve, float edgeWidth, Color edgeColor) =>
        throw new NotSupportedException("This tile-world scene does not support skinned meshes.");

    /// <summary>Queues one skinned mesh from a full draw descriptor, its motion key included. The
    /// <see cref="MotionKey"/> lets the engine find the draw's previous transform and bone palette so temporal
    /// rendering reprojects it, so it must stay the same across frames and be unique per draw: each part of a
    /// multi-part body takes its own key, derived with <see cref="MotionKey.Combine"/>. Defaults to the plain skinned
    /// draw, or to the dissolved one when the descriptor dissolves. That fallback keeps the mesh, the palette,
    /// the model transform, the tint and the dissolve with its edge, and drops the key, the material and
    /// <c>CastsShadows</c>. Each route refuses where the older draw it reaches refuses: a scene with no skinned pass
    /// throws on every descriptor, and a scene that implements only the plain <c>DrawSkinned</c> throws from the
    /// dissolved default when the descriptor dissolves.</summary>
    /// <exception cref="NotSupportedException">This scene implementation does not implement the older skinned draw the
    /// descriptor routes to.</exception>
    void DrawSkinned(in SkinnedInstanceDraw draw, ReadOnlySpan<Matrix4x4> boneMatrices)
    {
        if (draw.Dissolve > 0f)
            DrawSkinnedDissolved(draw.Mesh, boneMatrices, draw.Model, draw.Tint, draw.Dissolve, draw.DissolveEdgeWidth,
                draw.DissolveEdgeColor);
        else DrawSkinned(draw.Mesh, boneMatrices, draw.Model, draw.Tint);
    }

    /// <summary>Uploads the ground material set every region-plane mesh of this world is drawn with, once per
    /// view, and returns its handle. Defaults to an invalid handle so an implementation written before textured
    /// ground existed keeps compiling and keeps drawing through the untextured upload below.</summary>
    TileGroundMaterialHandle LoadTileGroundMaterial(TileGroundMaterialSet set) => TileGroundMaterialHandle.Invalid;

    /// <summary>Frees a ground material set. Defaults to a no-op, which is right for an implementation whose
    /// <see cref="LoadTileGroundMaterial"/> never uploaded one.</summary>
    void UnloadTileGroundMaterial(TileGroundMaterialHandle handle) { }

    /// <summary>Uploads one region-plane's ground mesh bound to a ground material, so it draws through the
    /// tile-ground pipeline. Defaults to the material-free upload, which renders the same geometry through the
    /// model path.</summary>
    MeshHandle LoadMesh(GltfMesh mesh, TileGroundMaterialHandle material) => LoadMesh(mesh);

    /// <summary>Uploads a ground that a build of the view finished and returns its handle. Defaults to the mesh upload
    /// above, so a scene of a host's own keeps working. <see cref="Scene3DTileWorldScene"/> takes the finished
    /// streams and does no work on the mesh here.</summary>
    MeshHandle LoadGround(PreparedTileGround ground, TileGroundMaterialHandle material) => LoadMesh(ground.Mesh, material);

    /// <summary>Uploads one archetype's mesh parts and returns the per-part handles, one textured sub-mesh per
    /// source material.</summary>
    IReadOnlyList<MeshHandle> LoadPropMeshes(IReadOnlyList<GltfMeshPart> parts);

    /// <summary>Frees every part handle of one archetype.</summary>
    void UnloadPropMeshes(IReadOnlyList<MeshHandle> handles);

    /// <summary>Queues every placement within <paramref name="drawRadius"/> of <paramref name="focus"/> whose
    /// archetype id has parts in <paramref name="parts"/>, and returns how many were drawn.
    /// <para><paramref name="placements"/> is READ during the call and never retained, so a caller may hand over
    /// a scratch list it refills for the next call of the same frame. The view relies on that for the roofs it
    /// filters per region-plane.</para></summary>
    int DrawProps(IReadOnlyList<PropPlacement> placements,
                  IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> parts,
                  Vector3 focus, float drawRadius);

    /// <summary>Queues every placement within <paramref name="drawRadius"/> of <paramref name="focus"/> whose
    /// archetype id has parts in <paramref name="parts"/> into the SHADOW depth pass ALONE (issue #974): they
    /// record depth for the key light and draw nothing in the colour pass. Returns how many were queued.
    /// <para>This is how a view keeps the shadow of geometry it hides from the eye, the hidden roof being the
    /// first consumer. <paramref name="placements"/> is READ during the call and never retained, the same
    /// contract <see cref="DrawProps"/> carries, so a caller may hand over a scratch list it refills.</para>
    /// <para>Defaults to no draws, so a scene seam written before shadow-only casters existed keeps compiling
    /// and simply casts nothing, which is the behaviour it already had.</para></summary>
    int DrawShadowOnlyProps(IReadOnlyList<PropPlacement> placements,
                            IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> parts,
                            Vector3 focus, float drawRadius) => 0;

    /// <summary>Queues every placement within <paramref name="drawRadius"/> of <paramref name="focus"/> into the
    /// COLOUR pass alone, dissolved by <paramref name="dissolve"/> and casting no shadow: a camera-faded prop, whose
    /// shadow the caller queues separately through <see cref="DrawShadowOnlyProps"/> so it stays whole. The default
    /// draws nothing, so an older scene seam hides a fading prop rather than drawing it solid.</summary>
    int DrawColourOnlyProps(IReadOnlyList<PropPlacement> placements,
                            IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> parts,
                            Vector3 focus, float drawRadius, float dissolve) => 0;

    /// <summary>Queues cached ground cover. Defaults to no draws for an older
    /// headless scene seam implementation.</summary>
    int DrawGroundCover(IReadOnlyList<GroundCoverInstance> cover,
                        IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> parts,
                        Vector3 focus, GroundCoverRenderOptions options) => 0;

    // What a build needs to finish a cover batch off the scene thread, or null when this scene draws cover without one.
    internal GroundCoverFoliageCapture? CaptureGroundCover(IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> parts,
        GroundCoverRenderOptions options, IEnumerable<string> modelIds) => null;

    // Keeps a finished batch as the cover's next draw, or returns false when its capture no longer holds.
    internal bool AdoptGroundCover(GroundCoverFoliage foliage,
        IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> parts, GroundCoverRenderOptions options) => false;

    /// <summary>Releases retained draw resources for one ground-cover batch. Defaults to a no-op for
    /// scenes that use immediate draws or implement the older scene seam.</summary>
    void ReleaseGroundCover(IReadOnlyList<GroundCoverInstance> cover) { }

    /// <summary>Queues one water surface for this frame, defaulting to a no-op so an implementation written
    /// before water existed keeps compiling and simply draws none.</summary>
    void DrawWater(in WaterPlane plane) { }

    /// <summary>Queues one per-entity SILHOUETTE (the inverted-hull highlight for a clicked monster or a
    /// selected prop) of an already-loaded mesh at a world transform, in a flat colour, with the hull pushed
    /// out by <paramref name="widthMetres"/>. Defaults to a no-op so an implementation written before
    /// silhouettes existed keeps compiling and simply draws none.</summary>
    void DrawMeshSilhouette(MeshHandle handle, Matrix4x4 world, Color color, float widthMetres) { }

    /// <summary>Queues a silhouette with the model's interior-cut opt-in. Older scenes draw their existing hull.</summary>
    void DrawMeshSilhouette(MeshHandle handle, Matrix4x4 world, Color color, float widthMetres,
        bool cutInsideInteriors) => DrawMeshSilhouette(handle, world, color, widthMetres);

    /// <summary>Starts one frame-local pixel-width outline group. Defaults to an inert handle for an older scene.</summary>
    MeshOutlineGroup BeginMeshOutline(Color color, float widthPixels) => default;

    /// <summary>Starts one frame-local pixel-width outline group whose border <paramref name="occlusion"/> may hide.
    /// Defaults to the scene-depth group for a scene written before the choice existed.</summary>
    MeshOutlineGroup BeginMeshOutline(Color color, float widthPixels, MeshOutlineOcclusion occlusion) =>
        BeginMeshOutline(color, widthPixels);

    /// <summary>Adds one mesh part to a pixel-width outline group. Defaults to a no-op for an older scene.</summary>
    void DrawMeshOutline(MeshOutlineGroup group, MeshHandle handle, Matrix4x4 world) { }

    /// <summary>Adds a part whose visible mask follows the rigid dissolve used by the ordinary model draw.</summary>
    void DrawMeshOutlineDissolved(MeshOutlineGroup group, MeshHandle handle, Matrix4x4 world,
        float dissolve, bool dissolveComplement) => DrawMeshOutline(group, handle, world);

    /// <summary>Adds a rigid part with its interior-cut opt-in. Older scenes retain their existing dissolve.</summary>
    void DrawMeshOutlineDissolved(MeshOutlineGroup group, MeshHandle handle, Matrix4x4 world,
        float dissolve, bool dissolveComplement, bool cutInsideInteriors) =>
        DrawMeshOutlineDissolved(group, handle, world, dissolve, dissolveComplement);

    /// <summary>Adds one posed skinned part to a pixel-width outline group. Defaults to a no-op for an older scene.</summary>
    void DrawSkinnedOutline(
        MeshOutlineGroup group,
        SkinnedMeshHandle mesh,
        ReadOnlySpan<Matrix4x4> boneMatrices,
        Matrix4x4 world)
    { }

    /// <summary>Adds a posed skinned part whose visible mask follows the ordinary skinned dissolve.</summary>
    void DrawSkinnedOutlineDissolved(
        MeshOutlineGroup group,
        SkinnedMeshHandle mesh,
        ReadOnlySpan<Matrix4x4> boneMatrices,
        Matrix4x4 world,
        float dissolve,
        bool dissolveComplement) =>
        DrawSkinnedOutline(group, mesh, boneMatrices, world);
}

/// <summary>The shipped <see cref="ITileWorldScene"/>: every member forwards straight to a <see cref="Scene3D"/>
/// and its prop-renderer extension, so the seam costs one virtual call and adds no behaviour of its own.</summary>
public sealed class Scene3DTileWorldScene : ITileWorldScene, IAttachmentCoverageScene, IAttachmentDisplacedViewScene,
    ITileWorldWaterTriangleOpticsScene
{
    readonly Scene3D _scene;
    readonly Scene3DAttachmentScene _attachments;

    /// <summary>Wraps a scene. The scene stays owned by its creator, so disposing a view never disposes it.</summary>
    public Scene3DTileWorldScene(Scene3D scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _scene = scene;
        _attachments = new Scene3DAttachmentScene(scene);
    }

    /// <summary>The wrapped scene, for a caller that needs the full surface alongside the seam.</summary>
    public Scene3D Scene => _scene;

    /// <summary>Upload owned attachment resources through the optional scene capability.</summary>
    public IAttachmentMeshLease UploadAttachment(IReadOnlyList<GltfMeshPart> parts) =>
        _attachments.UploadAttachment(parts);

    /// <summary>Upload owned skinned attachment resources through the optional scene capability.</summary>
    public ISkinnedAttachmentMeshLease UploadSkinnedAttachment(IReadOnlyList<GltfSkinnedMeshPart> parts) =>
        _attachments.UploadSkinnedAttachment(parts);

    /// <inheritdoc />
    public SkinnedMeshHandle CreateSkinnedView(SkinnedMeshHandle source, ReadOnlySpan<uint> indices) =>
        _attachments.CreateSkinnedView(source, indices);

    /// <inheritdoc/>
    public SkinnedMeshHandle CreateSkinnedView(SkinnedMeshHandle source, ReadOnlySpan<uint> indices, ReadOnlySpan<Vector3> restPositions) =>
        _attachments.CreateSkinnedView(source, indices, restPositions);

    /// <inheritdoc />
    public void ReleaseSkinnedView(SkinnedMeshHandle view) => _attachments.ReleaseSkinnedView(view);

    /// <inheritdoc />
    public object CoverageResourceOwner => _attachments.CoverageResourceOwner;

    /// <inheritdoc />
    public SkinnedHostCoverage CreateHostCoverage(Skeleton skeleton, IReadOnlyList<SkinnedMeshHandle> meshes,
        CoverageRecessionTable table) => _attachments.CreateHostCoverage(skeleton, meshes, table);

    /// <inheritdoc />
    public bool TryStageCoverageEquipment(MotionKey actorKey, ulong equipmentInstanceId,
        ReadOnlySpan<CoverageEquipmentCommand> commands, ReadOnlySpan<RigidInstanceDraw> draws,
        Span<RigidInstanceDraw> frozenDraws, out CoverageFailure failure) =>
        _attachments.TryStageCoverageEquipment(actorKey, equipmentInstanceId, commands, draws, frozenDraws, out failure);

    /// <inheritdoc />
    public void DrawMeshOutline(MeshOutlineGroup group, in RigidInstanceDraw draw) =>
        _attachments.DrawMeshOutline(group, draw);

    /// <inheritdoc />
    public void DrawSkinnedOutline(MeshOutlineGroup group, in SkinnedInstanceDraw draw, ReadOnlySpan<Matrix4x4> palette) =>
        _attachments.DrawSkinnedOutline(group, draw, palette);

    /// <inheritdoc />
    public ITileWorldPropClusterOwner CreatePropClusterOwner() => new ScenePropClusterOwner(_scene);

    /// <inheritdoc />
    public MeshHandle LoadMesh(GltfMesh mesh) => _scene.LoadMesh(mesh);

    /// <inheritdoc />
    public void UnloadMesh(MeshHandle handle) => _scene.UnloadMesh(handle);

    /// <inheritdoc />
    public void DrawMesh(MeshHandle handle, Matrix4x4 world) => _scene.Draw(handle, world);

    /// <inheritdoc />
    public void DrawOverlayMesh(MeshHandle handle, Matrix4x4 world) => _scene.DrawOverlayMesh(handle, world);

    /// <inheritdoc />
    public void DrawMeshDissolved(MeshHandle handle, Matrix4x4 world, float dissolve, float edgeWidth, Color edgeColor) =>
        _scene.Draw(handle, world, Color.White, Material.None, dissolve, edgeWidth, edgeColor);

    /// <summary>Forwards the whole descriptor, motion key included, to
    /// <see cref="Scene3D.Draw(in RigidInstanceDraw)"/>. Nothing is dropped, unlike the interface's fallback.</summary>
    /// <exception cref="DrawAdmissionArgumentException">The descriptor is shadow-only and casts no shadow,
    /// with <see cref="DrawAdmissionRefusal.ShadowOnlyWithoutCasting"/>.</exception>
    public void DrawMesh(in RigidInstanceDraw draw) => _scene.Draw(in draw);
    /// <summary>Publish the field for the next scene render.</summary>
    public void SetInteriorCut(InteriorHeightField? field) => _scene.InteriorCut = field;

    /// <inheritdoc />
    public InteriorCutFrame InteriorCutFrame => new(_scene.RenderOrigin ?? Vector3.Zero);

    /// <inheritdoc />
    public SkinnedMeshHandle LoadSkinnedMesh(SkinnedGltfMesh mesh) => _scene.LoadSkinnedMesh(mesh);

    /// <inheritdoc />
    public SkinnedMeshHandle LoadSkinnedMesh(SkinnedGltfMesh mesh, GltfMaterialMaps maps) =>
        _scene.LoadSkinnedMesh(mesh, maps);

    /// <inheritdoc />
    public void UnloadSkinnedMesh(SkinnedMeshHandle handle) => _scene.UnloadSkinnedMesh(handle);

    /// <inheritdoc />
    public void DrawSkinned(SkinnedMeshHandle handle, ReadOnlySpan<Matrix4x4> boneMatrices, Matrix4x4 world,
        Color tint) => _scene.DrawSkinned(handle, boneMatrices, world, tint);

    /// <inheritdoc />
    public void DrawSkinnedDissolved(SkinnedMeshHandle handle, ReadOnlySpan<Matrix4x4> boneMatrices,
        Matrix4x4 world, Color tint, float dissolve, float edgeWidth, Color edgeColor) =>
        _scene.DrawSkinned(handle, boneMatrices, world, tint, Material.None, dissolve, edgeWidth, edgeColor);

    /// <summary>Forwards the whole descriptor, motion key included, to
    /// <see cref="Scene3D.DrawSkinned(in SkinnedInstanceDraw, ReadOnlySpan{Matrix4x4})"/>. Both scene interfaces use
    /// this implementation, retaining material, shadow, dissolve and motion fields. Nothing is dropped, unlike
    /// the interface's fallback.</summary>
    public void DrawSkinned(in SkinnedInstanceDraw draw, ReadOnlySpan<Matrix4x4> boneMatrices) =>
        _scene.DrawSkinned(in draw, boneMatrices);

    /// <inheritdoc />
    public void DrawMeshSilhouette(MeshHandle handle, Matrix4x4 world, Color color, float widthMetres) =>
        _scene.DrawMeshSilhouette(handle, world, color, widthMetres);

    /// <inheritdoc />
    public void DrawMeshSilhouette(MeshHandle handle, Matrix4x4 world, Color color, float widthMetres,
        bool cutInsideInteriors) => _scene.DrawMeshSilhouette(handle, world, color, widthMetres, cutInsideInteriors);

    /// <inheritdoc />
    public MeshOutlineGroup BeginMeshOutline(Color color, float widthPixels) =>
        _scene.BeginMeshOutline(color, widthPixels);

    /// <inheritdoc />
    public MeshOutlineGroup BeginMeshOutline(Color color, float widthPixels, MeshOutlineOcclusion occlusion) =>
        _scene.BeginMeshOutline(color, widthPixels, occlusion);

    /// <inheritdoc />
    public void DrawMeshOutline(MeshOutlineGroup group, MeshHandle handle, Matrix4x4 world) =>
        _scene.DrawMeshOutline(group, handle, world);

    /// <inheritdoc />
    public void DrawMeshOutlineDissolved(MeshOutlineGroup group, MeshHandle handle, Matrix4x4 world,
        float dissolve, bool dissolveComplement) =>
        _scene.DrawMeshOutlineDissolved(group, handle, world, dissolve, dissolveComplement);

    /// <inheritdoc />
    public void DrawMeshOutlineDissolved(MeshOutlineGroup group, MeshHandle handle, Matrix4x4 world,
        float dissolve, bool dissolveComplement, bool cutInsideInteriors) =>
        _scene.DrawMeshOutlineDissolved(group, handle, world, dissolve, dissolveComplement, cutInsideInteriors);

    /// <inheritdoc />
    public void DrawSkinnedOutline(
        MeshOutlineGroup group, SkinnedMeshHandle mesh,
        ReadOnlySpan<Matrix4x4> boneMatrices, Matrix4x4 world) =>
        _scene.DrawSkinnedOutline(group, mesh, boneMatrices, world);

    /// <inheritdoc />
    public void DrawSkinnedOutlineDissolved(
        MeshOutlineGroup group, SkinnedMeshHandle mesh,
        ReadOnlySpan<Matrix4x4> boneMatrices, Matrix4x4 world,
        float dissolve, bool dissolveComplement) =>
        _scene.DrawSkinnedOutlineDissolved(
            group, mesh, boneMatrices, world, dissolve, dissolveComplement);

    /// <inheritdoc />
    public TileGroundMaterialHandle LoadTileGroundMaterial(TileGroundMaterialSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return _scene.LoadTileGroundMaterial(set.Width, set.Height, set.Layers, set.SurfaceWidth, set.SurfaceHeight);
    }

    /// <inheritdoc />
    public void UnloadTileGroundMaterial(TileGroundMaterialHandle handle) => _scene.UnloadTileGroundMaterial(handle);

    /// <inheritdoc />
    public MeshHandle LoadMesh(GltfMesh mesh, TileGroundMaterialHandle material) => _scene.LoadMesh(mesh, material);

    /// <inheritdoc />
    public MeshHandle LoadGround(PreparedTileGround ground, TileGroundMaterialHandle material)
    {
        ArgumentNullException.ThrowIfNull(ground);
        return _scene.LoadPreparedGround(ground.Mesh, ground.Upload, material);
    }

    /// <inheritdoc />
    public IReadOnlyList<MeshHandle> LoadPropMeshes(IReadOnlyList<GltfMeshPart> parts) => _scene.LoadPropMeshes(parts);

    /// <inheritdoc />
    public void UnloadPropMeshes(IReadOnlyList<MeshHandle> handles)
    {
        ArgumentNullException.ThrowIfNull(handles);
        var release = new TileSceneRelease();
        using var releases = release.Enter();
        foreach (MeshHandle handle in handles) release.Add(_scene.UnloadMesh, handle);
    }

    /// <inheritdoc />
    public int DrawProps(IReadOnlyList<PropPlacement> placements,
                         IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> parts,
                         Vector3 focus, float drawRadius) =>
        _scene.DrawProps(placements, parts, focus, drawRadius);

    /// <inheritdoc />
    public int DrawShadowOnlyProps(IReadOnlyList<PropPlacement> placements,
                                   IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> parts,
                                   Vector3 focus, float drawRadius) =>
        _scene.DrawShadowOnlyProps(placements, parts, focus, drawRadius);

    /// <inheritdoc />
    public int DrawColourOnlyProps(IReadOnlyList<PropPlacement> placements,
                                   IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> parts,
                                   Vector3 focus, float drawRadius, float dissolve) =>
        _scene.DrawProps(placements, parts, focus, drawRadius, dissolveFloor: dissolve, castsShadows: false);

    /// <inheritdoc />
    public int DrawGroundCover(IReadOnlyList<GroundCoverInstance> cover,
                               IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> parts,
                               Vector3 focus, GroundCoverRenderOptions options) =>
        _scene.DrawGroundCover(cover, parts, focus, options);

    /// <inheritdoc />
    public void ReleaseGroundCover(IReadOnlyList<GroundCoverInstance> cover) => _scene.ReleaseGroundCover(cover);

    GroundCoverFoliageCapture? ITileWorldScene.CaptureGroundCover(
        IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> parts, GroundCoverRenderOptions options,
        IEnumerable<string> modelIds) => _scene.CaptureGroundCover(parts, options, modelIds);

    bool ITileWorldScene.AdoptGroundCover(GroundCoverFoliage foliage,
        IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> parts, GroundCoverRenderOptions options) =>
        _scene.AdoptGroundCover(foliage, parts, options) is not null;

    /// <inheritdoc />
    public void DrawWater(in WaterPlane plane) => _scene.DrawWater(plane);

    /// <inheritdoc />
    public WaterOpticsHandle LoadWaterOpticsTriangles(WaterOpticsTriangleField field) =>
        _scene.LoadWaterOpticsTriangles(field);

    /// <inheritdoc />
    public void UnloadWaterOpticsField(WaterOpticsHandle handle) => _scene.UnloadWaterOpticsField(handle);

    /// <inheritdoc />
    public bool TryGetWaterOpticsPadding(WaterLook? look, out float padding, out WaterOpticsSurfaceFailure reason) =>
        _scene.TryGetWaterOpticsPadding(look, out padding, out reason);

    /// <inheritdoc />
    public bool TryResolveWaterLook(WaterLook? look, WaterLook into)
    {
        _scene.ResolveWaterLook(look, into);
        return true;
    }

    sealed class ScenePropClusterOwner : ITileWorldPropClusterOwner
    {
        readonly PropClusterRenderer _renderer;

        public ScenePropClusterOwner(Scene3D scene) => _renderer = new PropClusterRenderer(scene);
        public PropClusterCpuBuild BuildCpu(PropClusterBuildRequest request) => _renderer.BuildCpu(request);
        public void Apply(PropClusterKey key, PropClusterCpuBuild build) => _renderer.Apply(key, build);
        public void Invalidate(PropClusterKey key) => _renderer.Invalidate(key);
        public void Unload(PropClusterKey key) => _renderer.Unload(key);
        public void Draw(Vector3 focus) => _renderer.Draw(focus);
        public PropClusterDrawCounts DrawWithVisibility(Vector3 focus, IPropClusterVisibility visibility) =>
            _renderer.DrawWithVisibility(focus, visibility);
        public bool TryGetDrawState(PropClusterKey key, Vector3 focus, out PropClusterDrawState state) =>
            _renderer.TryGetDrawState(key, focus, out state);
        public void Dispose() => _renderer.Dispose();
    }
}
