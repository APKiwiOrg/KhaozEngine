using System;
using System.Numerics;
using KhaozEngine.Attachments;
using KhaozEngine.Attachments.Render3D;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Attachments;

namespace KhaozEngine.Tests.Render3D;

public sealed class PinnedFallbackWearer : IDisposable
{
    public const string Revision = "63200c391587f4ccf3fac5d69ad0a5bbffd0dab9";
#if KHAOZ_PINNED_CLOTH_COST_PROBES
    public const bool ProbesAvailable = true;
#else
    public const bool ProbesAvailable = false;
#endif
    private readonly HangingPanelDrawRig? _cape;
    private readonly OutfitRig? _body;
    private readonly ModelVertex[] _posedBody;
    private HangingPanelPose _pose;

    public PinnedFallbackWearer(bool equipped, bool layered)
    {
        if (equipped)
            _cape = new(new HangingPanelCut(), HangingPanelFixture.PoseAt(0), new ClothDrapeFixture(),
                useMaterialMapping: true, clothBlendSeconds: 1f / 12, layeredCost: layered);
        else
            _body = new();
        _posedBody = new ModelVertex[_cape?.CostBodyVertices ?? _body!.Body.Vertices.Length];
    }

    public int LowerTailJoints => _cape?.CostLowerTailJoints ?? 0;
    public int Supports => _cape?.CostSupportCount ?? 0;
    public void CopySupports(Vector4[] ends) => _cape!.CopySupports(_pose.Wearer, ends);
    public int Draw(ReadOnlyMemory<Vector3> detail, ReadOnlySpan<Vector3> nodes, Func<int, int>? phases)
    {
#if KHAOZ_PINNED_CLOTH_COST_PROBES
        using var observer = PinnedClothCostProbe.Observe(phases);
#endif
        return _cape!.DrawCostCape(_pose.Wearer, detail.Span, nodes);
    }

    public (string, string, int, int, int, string?, int, int, int, bool) RequestLiveCloth() =>
        _cape!.RequestLiveCloth(_pose);

    public bool MatchesMaterialShading(ReadOnlySpan<Vector3> nodes) => _cape!.MatchesMaterialShading(_pose.Wearer, nodes);

    public int BodyVertices => _posedBody.Length;

    public void Pose(double seconds, Vector3 position)
    {
        _pose = HangingPanelFixture.PoseAt(seconds) with { Wearer = Matrix4x4.CreateTranslation(position) };
        _cape?.SetCostPose(_pose);
    }

    public bool Prepare(float dt, bool held, bool owner, bool handoff, Vector3[] proxy, Vector3[] vertices,
        Func<int, int>? phases, out int packed)
    {
        var pose = _pose;
        packed = 0;
#if KHAOZ_PINNED_CLOTH_COST_PROBES
        using var observer = PinnedClothCostProbe.Observe(phases);
        using (PinnedClothCostProbe.Enter(3))
#endif
        {
            Matrix4x4 bodyModel = pose.Chest * pose.Wearer;
            if (_cape is null)
                PackBody(_body!.Body, bodyModel, _posedBody);
            else
                _cape.PackCostBody(bodyModel, _posedBody);
        }
        return _cape is not null && _cape.PrepareCostEndpoint(pose, dt,
            held ? MotionLevel.Held : MotionLevel.Simulated, owner, handoff, proxy, vertices, out packed);
    }

    internal static void PackBody(SkinnedGltfMesh mesh, in Matrix4x4 model, Span<ModelVertex> output)
    {
        for (int index = 0; index < output.Length; index++)
        {
            var vertex = mesh.Vertices[index];
            output[index] = new ModelVertex
            {
                Position = Vector3.Transform(vertex.Position, model),
                Normal = Vector3.TransformNormal(vertex.Normal, model),
            };
            if (!float.IsFinite(output[index].Position.LengthSquared()))
                throw new InvalidOperationException("The pinned body draw produced a nonfinite vertex.");
        }
    }

    public void Dispose()
    {
        _cape?.Dispose();
        _body?.Dispose();
    }
}

internal sealed partial class HangingPanelDrawRig
{
    internal void SetCostPose(in HangingPanelPose pose) => SetPose(pose);
    internal int CostBodyVertices => host.Vertices.Length;
    internal int CostLowerTailJoints => motion!.JointsFromAnchor.Length - HangingPanelCut.Columns * JointsPerGuide;

    internal void PackCostBody(in Matrix4x4 model, Span<ModelVertex> output) =>
        PinnedFallbackWearer.PackBody(host, model, output);

    private BoundOutfit BuildCostOutfit(BoundAttachmentSet support, BoundAttachmentSet cape)
    {
        var pieces = LayeredSwingCostOutfit.LoadSheetCase(rig, sevenGuides: true);
        return rig.Cache.BindOutfit(bodyRegions, [support, cape, rig.Bind(pieces[1].Set), rig.Bind(pieces[2].Set)]);
    }

    internal bool PrepareCostEndpoint(in HangingPanelPose pose, float dt, MotionLevel level, bool owner, bool handoff,
        Span<Vector3> proxy, Span<Vector3> vertices, out int packed)
    {
        packed = 0;
        WornMotion wearer = motion!;
#if KHAOZ_PINNED_CLOTH_COST_PROBES
        using (PinnedClothCostProbe.Enter(0))
#endif
            wearer.Step(rig.Skeleton, palette, pose.Wearer, dt, level, handoff ? clothRequest : null);

#if KHAOZ_PINNED_CLOTH_COST_PROBES
        using (PinnedClothCostProbe.Enter(3))
#endif
        {
            _ = Write(0, pose.Wearer);

            if (CostLowerTailJoints != 0)
            {
                _ = Write(2, pose.Wearer);
                _ = Write(3, pose.Wearer);
            }
            if (handoff && outfit.TryGetClothPresentation(garmentIndex, wearer, 1, out var shown) &&
                shown.IsCurrentPose && wearer.ClothStatus.Fallback == WornClothFallback.None &&
                wearer.ClothStatus.Projection.Status == ClothStepStatus.Accepted &&
                wearer.ClothStatus.DetailedProjection.Status == ClothStepStatus.Accepted)
            {
                var detail = shown.DetailedVertices(0).Span;
                if (detail.Length != vertices.Length || shown.Nodes.Length != proxy.Length)
                    throw new InvalidOperationException("The pinned display does not match the candidate's binding.");
                for (int i = 0; i < vertices.Length; i++)
                    vertices[i] = Vector3.Transform(detail[i].Position, shown.Model);
                for (int i = 0; i < proxy.Length; i++)
                    proxy[i] = shown.Nodes[i] + shown.WorldOrigin;
                return true;
            }
            if (!owner)
                packed = DrawCostCape(pose.Wearer, default);
        }

        return false;
    }

    private WornClothBinding CostBinding => motion!.FindClothBinding(garmentIndex, 1)!;
    internal int CostSupportCount => CostBinding.Capsules.Length + CostBinding.Segments.Length;

    internal void CopySupports(in Matrix4x4 model, Vector4[] ends)
    {
        var binding = CostBinding;
        int offset = 0;
        foreach (var capsule in binding.Capsules)
            Copy(capsule.Pose(palette, model).WorldCapsule);
        foreach (var lower in binding.Segments)
            Copy(motion!.CostSegment(lower.Segment));

        void Copy(ColliderCapsule capsule)
        {
            ends[offset++] = new(capsule.Start, capsule.Radius);
            ends[offset++] = new(capsule.End, capsule.Radius);
        }
    }

    private ModelVertex[][]? costDetail;
    private ModelVertex[]? upload;
    private Matrix4x4[]? composed;
    private Vector3[]? localNodes;
    private ClothFittedFrame[]? materialFrames;
    private Matrix4x4[]? skinPalette;

    internal (string, string, int, int, int, string?, int, int, int, bool) RequestLiveCloth(in HangingPanelPose pose)
    {
        var wearer = motion!;
        wearer.Step(rig.Skeleton, palette, pose.Wearer, 0, MotionLevel.Simulated, clothRequest);
        var status = wearer.ClothStatus;
        var projection = status.Projection;
        var detail = status.DetailedProjection;
        bool published = outfit.TryGetClothPresentation(garmentIndex, wearer, 1, out var shown) && shown.IsCurrentPose;
        return (status.Fallback.ToString(), projection.Status.ToString(), projection.ContactChecks,
            projection.ContactCandidates, projection.SweepRefinements,
            published || detail.ContactChecks > 0 ? detail.Status.ToString() : null,
            detail.ContactChecks, detail.ContactCandidates, detail.SweepRefinements, published);
    }

    internal bool MatchesMaterialShading(in Matrix4x4 model, ReadOnlySpan<Vector3> nodes)
    {
        var surface = CostBinding.Surface;
        var reference = new ClothDetailedReconstruction(surface);
        var bones = new Matrix4x4[surface.JointCount];
        CostBinding.CopySkinPalette(rig.Skeleton, palette, bones);
        if (!reference.Material(surface, nodes, model, bones))
            return false;
        var expected = reference.Vertices(0);
        for (int i = 0; i < expected.Length; i++)
            if (expected[i].Normal != upload![i].Normal || expected[i].Tangent != upload[i].Tangent)
                return false;
        return true;
    }

    internal int DrawCostCape(in Matrix4x4 model, ReadOnlySpan<Vector3> world, ReadOnlySpan<Vector3> nodes = default)
    {
#if KHAOZ_PINNED_CLOTH_COST_PROBES
        using var draw = PinnedClothCostProbe.Enter(3);
#endif
        var descriptor = Write(garmentIndex, model);
        var mesh = garment.SourceMesh;
        upload ??= new ModelVertex[mesh.Vertices.Length];
        costDetail ??= [new ModelVertex[mesh.Vertices.Length]];
        ReadOnlyMemory<ModelVertex> detail;
        if (world.IsEmpty)
        {
#if KHAOZ_PINNED_CLOTH_COST_PROBES
            using var surface = PinnedClothCostProbe.Enter(2);
#endif
            composed ??= new Matrix4x4[mesh.InverseBind.Length];
            for (int i = 0; i < composed.Length; i++)
                composed[i] = SkinningMath.Compose(descriptor.BoneMatrices.Span[i], mesh.InverseBind[i]);
            for (int i = 0; i < upload.Length; i++)
                costDetail[0][i] = SkinningMath.SkinVertex(mesh.Vertices[i], composed);
            detail = costDetail[0];
        }
        else
        {
#if KHAOZ_PINNED_CLOTH_COST_PROBES
            using (PinnedClothCostProbe.Enter(2))
#endif
            {
                var surface = CostBinding.Surface;
                var view = surface.Materials[0];
                if (!Matrix4x4.Invert(descriptor.Skinned.Model, out var inverse))
                    throw new InvalidOperationException("The cape model must be invertible.");
                localNodes ??= new Vector3[surface.Rig.RestPositions.Length];
                materialFrames ??= new ClothFittedFrame[surface.Rig.Triangles.Length];
                skinPalette ??= new Matrix4x4[surface.JointCount];
                composed ??= new Matrix4x4[surface.JointCount];
                CostBinding.CopySkinPalette(rig.Skeleton, palette, skinPalette);
                surface.ComposeGarment(skinPalette, composed);
                for (int i = 0; i < localNodes.Length; i++)
                    localNodes[i] = Vector3.Transform(nodes[i], inverse);
                for (int i = 0; i < materialFrames.Length; i++)
                    if (!ClothFittedFrame.TryCreate(surface.Rig.Triangles[i], localNodes, out materialFrames[i]))
                        throw new InvalidOperationException("The accepted cape has a collapsed material frame.");

                for (int i = 0; i < world.Length; i++)
                {
                    if (view.Moves(i)) continue;
                    var vertex = SkinningMath.SkinVertex(view.Vertices[i], composed);
                    vertex.Position = Vector3.Transform(world[i], inverse);
                    costDetail[0][i] = vertex;
                }
                for (int i = 0; i < view.MaterialEmbeddings.Length; i++)
                {
                    var embedding = view.MaterialEmbeddings[i];
                    int index = embedding.VertexIndex;
                    costDetail[0][index] = view.Shading[i].Pose(Vector3.Transform(world[index], inverse),
                        view.Vertices[index], materialFrames[embedding.Triangle]);
                }
            }
            var wearer = motion!;
            var shown = new WornClothPresentation(wearer, wearer.PoseRevision, wearer.HistoryRevision, garmentIndex,
                CostBinding.Surface, nodes, Vector3.Zero, model, descriptor.BoneMatrices.Span, costDetail);
            detail = shown.DetailedVertices(0);
        }
        detail.Span.CopyTo(upload);
        return upload.Length;
    }
}
