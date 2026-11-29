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
    public int BodyVertices => _posedBody.Length;

    public void Pose(double seconds, Vector3 position)
    {
        _pose = HangingPanelFixture.PoseAt(seconds) with { Wearer = Matrix4x4.CreateTranslation(position) };
        _cape?.SetCostPose(_pose);
    }

    public bool Prepare(float dt, bool held, bool handoff, Vector3[] proxy, Vector3[] vertices, Func<int, int> phases)
    {
        var pose = _pose;
        PinnedClothCostProbe.Switch = phases;
        try
        {
            using (PinnedClothCostProbe.Enter(3))
            {
                Matrix4x4 bodyModel = pose.Chest * pose.Wearer;
                if (_cape is null)
                    PackBody(_body!.Body, bodyModel, _posedBody);
                else
                    _cape.PackCostBody(bodyModel, _posedBody);
            }
            return _cape is not null && _cape.PrepareCostEndpoint(pose, dt,
                held ? MotionLevel.Held : MotionLevel.Simulated, handoff, proxy, vertices);
        }
        finally
        {
            PinnedClothCostProbe.Switch = null;
        }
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

    internal bool PrepareCostEndpoint(in HangingPanelPose pose, float dt, MotionLevel level, bool handoff,
        Span<Vector3> proxy, Span<Vector3> vertices)
    {
        WornMotion wearer = motion!;
        using (PinnedClothCostProbe.Enter(0))
            wearer.Step(rig.Skeleton, palette, pose.Wearer, dt, level, handoff ? clothRequest : null);

        using (PinnedClothCostProbe.Enter(3))
        {
            _ = Write(0, pose.Wearer);
            var garmentDraw = Write(garmentIndex, pose.Wearer);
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
            garment.Read(garmentDraw);
        }

        using (PinnedClothCostProbe.Enter(2))
        {
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = Vector3.Transform(garment.Positions[i], pose.Wearer);
            var binding = wearer.FindClothBinding(garmentIndex, 1)!;
            binding.CopyFallback(wearer, rig.Skeleton, palette, pose.Wearer, proxy, fitted: false);
            binding.Surface.CopyPins(palette, pose.Wearer, proxy);
        }
        return false;
    }
}
