using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    static int s_nextOutlineOwner;

    readonly int _outlineOwner = Interlocked.Increment(ref s_nextOutlineOwner);
    readonly List<MeshOutlineDrawGroup> _meshOutlineGroups = new();
    readonly List<MeshOutlineDrawGroup> _meshOutlineGroupPool = new();
    int _outlineFrame;
    int _meshOutlinePartCount;

    /// <summary>
    /// Starts one frame-local target outline group. Every mesh part added to the returned handle forms one
    /// projected union with <paramref name="color"/> and a width measured in final framebuffer pixels. Scene depth
    /// hides the border, as <see cref="MeshOutlineOcclusion.SceneDepth"/> describes.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="widthPixels"/> is not finite or is outside the supported 0.5 to 8 pixel range.
    /// </exception>
    public MeshOutlineGroup BeginMeshOutline(Color color, float widthPixels)
        => BeginMeshOutline(color, widthPixels, MeshOutlineOcclusion.SceneDepth);

    /// <summary>
    /// Starts one frame-local target outline group whose border <paramref name="occlusion"/> may hide. Every mesh
    /// part added to the returned handle forms one projected union with <paramref name="color"/> and a width
    /// measured in final framebuffer pixels.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="widthPixels"/> is not finite or is outside the supported 0.5 to 8 pixel range, or
    /// <paramref name="occlusion"/> is not a defined <see cref="MeshOutlineOcclusion"/>.
    /// </exception>
    public MeshOutlineGroup BeginMeshOutline(Color color, float widthPixels, MeshOutlineOcclusion occlusion)
    {
        if (!float.IsFinite(widthPixels) || widthPixels < 0.5f || widthPixels > 8f)
            throw new ArgumentOutOfRangeException(nameof(widthPixels), widthPixels,
                "outline width must be finite and between 0.5 and 8 pixels.");
        // Avoid runtime enum-metadata allocation after a collection on this warm queue path.
        if (occlusion is not (MeshOutlineOcclusion.SceneDepth or MeshOutlineOcclusion.None))
            throw new ArgumentOutOfRangeException(nameof(occlusion), occlusion, "unknown outline occlusion.");

        int index = _meshOutlineGroups.Count;
        MeshOutlineDrawGroup drawGroup;
        if (_meshOutlineGroupPool.Count == 0) drawGroup = new(color, widthPixels, occlusion);
        else
        {
            drawGroup = _meshOutlineGroupPool[^1];
            _meshOutlineGroupPool.RemoveAt(_meshOutlineGroupPool.Count - 1);
            drawGroup.Configure(color, widthPixels, occlusion);
        }
        _meshOutlineGroups.Add(drawGroup);
        return new MeshOutlineGroup(_outlineOwner, _outlineFrame, index);
    }

    /// <summary>Adds one mesh part to a group returned by <see cref="BeginMeshOutline(Color, float, MeshOutlineOcclusion)"/> this frame.</summary>
    public void DrawMeshOutline(MeshOutlineGroup group, MeshHandle mesh, Matrix4x4 world)
        => AddMeshOutlinePart(group, mesh, world, 0f, false, false);

    public void DrawMeshOutlineDissolved(MeshOutlineGroup group, MeshHandle mesh, Matrix4x4 world,
        float dissolve, bool dissolveComplement)
        => DrawMeshOutlineDissolved(group, mesh, world, dissolve, dissolveComplement, false);

    /// <summary>Adds one rigid part whose coverage follows the model's dissolve and optional interior cut.</summary>
    public void DrawMeshOutlineDissolved(MeshOutlineGroup group, MeshHandle mesh, Matrix4x4 world,
        float dissolve, bool dissolveComplement, bool cutInsideInteriors)
        => AddMeshOutlinePart(group, mesh, world, dissolve, dissolveComplement, cutInsideInteriors);

    /// <summary>Adds a rigid outline with the same precise anchor and coverage as anchored colour submission.</summary>
    public void DrawMeshOutlineAnchored(MeshOutlineGroup group, MeshHandle mesh, Matrix4x4 local, RenderAnchor anchor,
        float dissolve = 0, bool dissolveComplement = false) =>
        AddMeshOutlinePart(group, mesh, local, dissolve, dissolveComplement, false, anchor);

    void AddMeshOutlinePart(MeshOutlineGroup group, MeshHandle mesh, Matrix4x4 world,
        float dissolve, bool dissolveComplement, bool cutInsideInteriors, RenderAnchor? anchor = null)
    {
        MeshOutlineDrawGroup drawGroup = RequireMeshOutlineGroup(group);
        drawGroup.Parts.Add(MeshOutlinePart.Rigid(mesh, world,
            Math.Clamp(dissolve, 0f, 1f), dissolveComplement, cutInsideInteriors) with
        { CutInsideInteriors = cutInsideInteriors && RelevantInteriorCut(mesh, world), Anchor = anchor });
        _meshOutlinePartCount++;
    }

    MeshOutlineDrawGroup RequireMeshOutlineGroup(MeshOutlineGroup group)
    {
        if (group.Owner != _outlineOwner || group.Frame != _outlineFrame
            || group.Index < 0 || group.Index >= _meshOutlineGroups.Count)
            throw new ArgumentException("outline group does not belong to this scene and frame.", nameof(group));
        return _meshOutlineGroups[group.Index];
    }

    /// <summary>Queues a one-part target outline with a width measured in final framebuffer pixels.</summary>
    public void DrawMeshOutline(MeshHandle mesh, Matrix4x4 world, Color color, float widthPixels)
        => DrawMeshOutline(mesh, world, color, widthPixels, MeshOutlineOcclusion.SceneDepth);

    /// <summary>Queues a one-part target outline whose border <paramref name="occlusion"/> may hide.</summary>
    public void DrawMeshOutline(MeshHandle mesh, Matrix4x4 world, Color color, float widthPixels,
        MeshOutlineOcclusion occlusion)
    {
        MeshOutlineGroup group = BeginMeshOutline(color, widthPixels, occlusion);
        DrawMeshOutline(group, mesh, world);
    }

    internal int MeshOutlineGroupCount => _meshOutlineGroups.Count;
    internal int MeshOutlinePartCount => _meshOutlinePartCount;
    internal MeshOutlineOcclusion MeshOutlineOcclusionAt(int groupIndex) => _meshOutlineGroups[groupIndex].Occlusion;
    internal float MeshOutlineDissolveAt(int groupIndex, int partIndex) =>
        _meshOutlineGroups[groupIndex].Parts[partIndex].Dissolve;

    void BeginMeshOutlineFrame()
    {
        if (_nativeRenderer is null) _targetOutlines.BeginFrame();
        _outlineFrame = _outlineFrame == int.MaxValue ? 1 : _outlineFrame + 1;
        foreach (var group in _meshOutlineGroups)
        {
            group.Parts.Clear();
            _meshOutlineGroupPool.Add(group);
        }
        _meshOutlineGroups.Clear();
        _outlineBoneMatrices.Clear();
        _meshOutlinePartCount = 0;
    }

    /// <summary>InteriorCutRelevanceTests observes each group's cut decisions while retaining group and part cardinality checks.</summary>
    internal IReadOnlyList<IReadOnlyList<bool>> OutlineCutsForTests =>
        _meshOutlineGroups.ConvertAll<IReadOnlyList<bool>>(group =>
            group.Parts.ConvertAll(part => part.CutInsideInteriors).AsReadOnly()).AsReadOnly();

    /// <summary>InteriorCutHighlightGpuTests reads the actual coverage mask without exposing the outline renderer.
    /// Borrowed for observation and GPU readback. Never dispose or mutate it.</summary>
    internal IGpuTexture? OutlineCoverageForTests(bool visible) => ManagedOnly()._targetOutlines.CoverageForTests(visible);

    sealed class MeshOutlineDrawGroup
    {
        public Color Color { get; private set; }
        public float WidthPixels { get; private set; }
        public MeshOutlineOcclusion Occlusion { get; private set; }
        public List<MeshOutlinePart> Parts { get; } = new();

        public MeshOutlineDrawGroup(Color color, float widthPixels, MeshOutlineOcclusion occlusion)
            => Configure(color, widthPixels, occlusion);

        public void Configure(Color color, float widthPixels, MeshOutlineOcclusion occlusion)
        {
            Color = color;
            WidthPixels = widthPixels;
            Occlusion = occlusion;
        }
    }

    enum MeshOutlinePartKind
    {
        Rigid,
        Skinned,
    }

    readonly record struct MeshOutlinePart(
        MeshOutlinePartKind Kind,
        MeshHandle Mesh,
        SkinnedMeshHandle SkinnedMesh,
        Matrix4x4 World,
        float Dissolve,
        bool DissolveComplement,
        bool CutInsideInteriors,
        int BoneStart,
        int BoneCount)
    {
        public bool InteriorCutRequested { get; init; }
        public MotionKey Motion { get; init; }
        public int CoverageBindingSlot { get; init; } = -1;
        public RenderAnchor? Anchor { get; init; }

        public static MeshOutlinePart Rigid(
            MeshHandle mesh, Matrix4x4 world, float dissolve, bool complement, bool cutInsideInteriors) =>
            new(MeshOutlinePartKind.Rigid, mesh, default, world, dissolve, complement, cutInsideInteriors, 0, 0)
            { InteriorCutRequested = cutInsideInteriors };

        public static MeshOutlinePart Skinned(
            SkinnedMeshHandle mesh, Matrix4x4 world, float dissolve, bool complement,
            int boneStart, int boneCount) =>
            new(MeshOutlinePartKind.Skinned, default, mesh, world, dissolve, complement, false,
                boneStart, boneCount);
    }

    void DrawTargetOutlines(IGpuCommandList cl, Matrix4x4 viewProjection, IGpuFramebuffer target)
    {
        if (_meshOutlinePartCount == 0) return;
        Matrix4x4 clipViewProjection = GpuClip.Correct(viewProjection, _gd.Capabilities);
        _targetOutlines.EnsureCapacity(_meshOutlinePartCount);
        int drawIndex = 0;
        for (int groupIndex = 0; groupIndex < _meshOutlineGroups.Count; groupIndex++)
        {
            MeshOutlineDrawGroup group = _meshOutlineGroups[groupIndex];
            if (group.Parts.Count == 0) continue;
            _targetOutlines.BeginGroup(clipViewProjection);
            int groupDraws = 0;
            foreach (MeshOutlinePart part in group.Parts)
            {
                if ((!part.DissolveComplement && part.Dissolve >= 1f)
                    || (part.DissolveComplement && part.Dissolve <= 0f)) continue;
                if (part.Kind == MeshOutlinePartKind.Rigid)
                {
                    if (!_slots.IsValid(part.Mesh.Index, part.Mesh.Generation)) continue;
                    if (_meshes[part.Mesh.Index] is not { } mesh) continue;
                    _targetOutlines.EnqueueRigid(mesh.Vb, mesh.Ib, mesh.IndexCount, mesh.IndexFormat,
                        mesh.OutlineMaterialSet, drawIndex++, part.Anchor is { } anchor
                            ? new AnchoredRigidTransform(part.World, anchor).RelativeTo(_frameOrigin) : ToRender(part.World), mesh.AlphaCutoff,
                        part.Dissolve, part.DissolveComplement, _frameOrigin, part.CutInsideInteriors);
                    groupDraws++;
                    continue;
                }
                if (!_skinnedSlots.IsValid(part.SkinnedMesh.Index, part.SkinnedMesh.Generation)) continue;
                if (_skinnedMeshes[part.SkinnedMesh.Index] is not { } skinned) continue;
                if (EnqueueCoverageOutline(part, skinned, drawIndex)) { drawIndex++; groupDraws++; continue; }
                ReadOnlySpan<Matrix4x4> pose = CollectionsMarshal.AsSpan(_outlineBoneMatrices)
                    .Slice(part.BoneStart, part.BoneCount);
                if (UseGpuSkinning)
                {
                    _targetOutlines.EnqueueSkinnedGpu(skinned.Vb, skinned.Ib, skinned.IndexCount,
                        skinned.IndexFormat, skinned.OutlineMaterialSet, pose, drawIndex++, ToRender(part.World),
                        skinned.AlphaCutoff, part.Dissolve, part.DissolveComplement, _frameOrigin, part.Motion, part.SkinnedMesh);
                }
                else
                {
                    if (_skinnedCpuVerts[part.SkinnedMesh.Index] is not { } source) continue;
                    _targetOutlines.EnqueueSkinnedCpu(source, skinned.Ib, skinned.IndexCount,
                        skinned.IndexFormat, skinned.OutlineMaterialSet, pose, drawIndex++, ToRender(part.World),
                        skinned.AlphaCutoff, part.Dissolve, part.DissolveComplement, _frameOrigin, part.Motion, part.SkinnedMesh);
                }
                groupDraws++;
            }
            if (!_targetOutlines.HasQueuedDraws)
            {
                _targetOutlines.SkipGroup(cl, groupIndex);
                continue;
            }
            bool occluded = group.Occlusion == MeshOutlineOcclusion.SceneDepth;
            _targetOutlines.Render(cl, _res, target, group.Color, group.WidthPixels, Post.BackgroundColor.R,
                Post.Pixelated, groupIndex, occluded);
            _frameStats.DrawCalls += groupDraws * (occluded ? 2 : 1) + 1;
        }
    }
}
