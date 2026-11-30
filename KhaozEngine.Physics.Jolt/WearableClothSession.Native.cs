using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class WearableClothSession
{
    private readonly khaoz_cloth_support[] _nativeSupports = new khaoz_cloth_support[MaxSupports];
    private khaoz_cloth_vertex[] _nativeNodes = [];

    private unsafe int BindNative(in WearableClothBind bind, ReadOnlySpan<Vector3> fitted, ulong epoch, out ulong token)
    {
        var nodes = new khaoz_cloth_node[bind.Nodes.Length];
        for (int i = 0; i < nodes.Length; i++)
        {
            var node = bind.Nodes[i];
            nodes[i] = new()
            {
                rest = PhysicsBatch.Vector(node.Rest),
                fitted = PhysicsBatch.Vector(fitted[i]),
                inverse_mass = node.InverseMass,
                max_distance = node.MaxDistance,
                backstop_distance = node.BackstopDistance,
                backstop_radius = node.BackstopRadius,
                source_id = node.Source,
            };
        }
        var faces = Array.ConvertAll(bind.Faces, static face =>
            new khaoz_cloth_triangle { a = (uint)face.A, b = (uint)face.B, c = (uint)face.C });
        var edges = Array.ConvertAll(bind.Edges, static edge => new khaoz_cloth_edge
        {
            a = (uint)edge.A, b = (uint)edge.B, rest_length = edge.RestLength, compliance = edge.Compliance,
        });
        var bends = Array.ConvertAll(bind.Bends, static bend => new khaoz_cloth_bend
        {
            a = (uint)bend.A, b = (uint)bend.B, opposite_a = (uint)bend.OppositeA, opposite_b = (uint)bend.OppositeB,
            rest_angle = bend.RestAngle, compliance = bend.Compliance,
        });

        if (!bind.MaterialCoordinates.IsDefaultOrEmpty && bind.MaterialCoordinates.Length != nodes.Length)
        {
            token = 0;
            return 1;
        }
        var uv = new khaoz_vec3[bind.MaterialCoordinates.AsSpan().Length];
        for (int i = 0; i < uv.Length; i++)
            uv[i] = new() { x = bind.MaterialCoordinates[i].X, y = bind.MaterialCoordinates[i].Y };
        ulong result = 0;
        if (_nativeNodes.Length < nodes.Length)
            Array.Resize(ref _nativeNodes, nodes.Length);
        fixed (khaoz_vec3* coordinates = uv)
        fixed (khaoz_cloth_node* n = nodes)
        fixed (khaoz_cloth_triangle* t = faces)
        fixed (khaoz_cloth_edge* e = edges)
        fixed (khaoz_cloth_bend* b = bends)
        {
            var desc = new khaoz_cloth_bind_desc
            {
                material_coordinates = coordinates, stiffness = PhysicsBatch.Vector(bind.Stiffness),
                nodes = n, triangles = t, edges = e, bends = b,
                node_count = (uint)nodes.Length, triangle_count = (uint)faces.Length, edge_count = (uint)edges.Length,
                bend_count = (uint)bends.Length, half_thickness = bind.HalfThickness, static_friction = bind.StaticFriction,
                kinetic_friction = bind.KineticFriction,
                damping = bind.Damping, normal_air_drag = bind.NormalAirDrag, density = bind.Density, solver_iterations = SolverIterations, epoch = epoch,
            };
            int status = KhaozNative.khaoz_cloth_bind(_world.ClothWorldToken, &desc, &result);
            token = result;
            return status;
        }
    }

    private unsafe int StageTick(in WearableClothPose pose)
    {
#if KHAOZ_MANAGED_COST_PROBES
        using var phase = ClothPhaseTrace.Enter(ClothPhase.Transport);
#endif
        int count = WriteSupports(pose.Supports.Span, requireOpening: true);
        if (count < 0)
            return (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT;
        fixed (Vector3* opening = _lastSkin, closing = pose.Skin.Span)
        fixed (khaoz_cloth_support* supports = _nativeSupports)
        {
            var batch = new khaoz_cloth_pose_batch
            {
                opening = (khaoz_vec3*)opening, closing = (khaoz_vec3*)closing,
                supports = supports, epoch = _epoch, generation = checked(_nativeGeneration + 1),
                node_count = (uint)_nodes.Length, support_count = (uint)count,
            };
            return KhaozNative.khaoz_cloth_pose(_world.ClothWorldToken, _token, &batch);
        }
    }

    private unsafe void CancelTick()
    {
        var cancel = new khaoz_cloth_pose_batch { epoch = _epoch };
        KhaozNative.khaoz_cloth_pose(_world.ClothWorldToken, _token, &cancel);
    }

    internal unsafe WearableClothStatus ReadTick(in WearableClothPose pose, ReadOnlySpan<khaoz_leaf_bounds> supports)
    {
        _tick++;
        _nativeGeneration++;
        khaoz_counts counts = default;
        int read;
#if KHAOZ_MANAGED_COST_PROBES
        using (ClothPhaseTrace.Enter(ClothPhase.Transport))
#endif
        fixed (khaoz_cloth_vertex* output = _nativeNodes)
            read = KhaozNative.khaoz_cloth_read(_world.ClothWorldToken, _token, _nativeGeneration,
                output, (uint)_nativeNodes.Length, &counts);
        if (read == (int)khaoz_status_code.KHAOZ_ERROR_UNSUPPORTED)
        {
            RememberPose(pose);
            var refused = new WearableClothStatus(WearableClothRefusal.InvalidMaterial, _bind.Source, _epoch,
                Tick: _tick, NativeStatus: read);
            MarkRefused(refused);
            _fixedProof!.ForgetOpening();
            return refused;
        }
        PhysicsBatch.Check(read);

        _nodes.CopyTo(_previousNodes, 0);
        for (int i = 0; i < _nodes.Length; i++)
            _nodes[i] = JoltPhysicsWorld.Vector(_nativeNodes[i].current);

        RememberPose(pose);
        var scene = _world.WithInstalledClothScene(pose,
            ClothSweptGeometry.SceneBounds(_bind, _previousNodes, _nodes, pose.Fallback.Span, _fixedProof!.OpeningVisible), supports);
        var frame = new WearableClothFrame(_tick / (double)TickHz, default, scene);
        var proof = _fixedProof!;
        bool refitting = _refusedSince != 0 && !_recoveredEndpoint;
        if (refitting)
            proof.ForgetOpening();
        bool clear = proof.TryFit(frame, _nodes, out var candidate, out var raw, Evidence is not null, NativeContactEvidence);
        if (raw.Reason != WearableClothRefusal.None)
            RawContact = raw with { Tick = _tick };

        WearableClothStatus result = candidate.Status with { Tick = _tick };
        if (clear && (proof.HasResponse || raw.Reason != WearableClothRefusal.None))
        {
            fixed (Vector3* positions = _nodes)
            fixed (khaoz_cloth_face_response* response = proof.ContactResponse)
            {
                int status = KhaozNative.khaoz_cloth_correct_contacts(_world.ClothWorldToken, _token, _nativeGeneration,
                    (khaoz_vec3*)positions, response, (uint)_nodes.Length);
                if (status == 0)
                {
                    fixed (khaoz_cloth_vertex* output = _nativeNodes)
                        PhysicsBatch.Check(KhaozNative.khaoz_cloth_read(_world.ClothWorldToken, _token, _nativeGeneration, output, (uint)_nodes.Length, &counts));
                }
                else
                {
                    clear = false;
                    result = result with { Reason = WearableClothRefusal.NativeWriteback, NativeStatus = status };
                    if (raw.Reason != WearableClothRefusal.None)
                        proof.RestoreRawEndpoint(_nodes);
                }
            }
        }
        if (raw.Reason != WearableClothRefusal.None)
            Evidence?.Record(frame, raw with { Tick = _tick }, result, NativeContactEvidence, _nodes,
                proof.AttemptedMaterial, proof.RawVisible, candidate.Current.Span);
        if (clear)
        {
            proof.Accept(candidate, scene.Supports.Span);
            if (refitting)
            {
                RefuseNativeReadback();
                _recoveredEndpoint = true;
                return result with { Reason = WearableClothRefusal.RefusedInterval };
            }
            if (_refusedSince != 0)
                _validatedAfterRefusal = true;
            return result;
        }

        RefuseNativeReadback();
        MarkRefused(result);
        if (!scene.SceneOverflow)
            proof.TrackRefusedEndpoint(scene.Supports.Span);
        else
            proof.ForgetOpening();
        return result;
    }

    private void MarkRefused(in WearableClothStatus result)
    {
        if (FirstFixedRefusal.Reason == WearableClothRefusal.None)
            FirstFixedRefusal = result;
        if (_refusedSince == 0)
            _refusedSince = _tick;
        _validatedAfterRefusal = false;
        _recoveredEndpoint = false;
    }

    private void RefuseNativeReadback() =>
        PhysicsBatch.Check(KhaozNative.khaoz_cloth_reject_tick(_world.ClothWorldToken, _token, _nativeGeneration));

    private unsafe int ResetNative(ulong token, in WearableClothPose pose, khaoz_cloth_reset_kind kind, Vector3 shift,
        ReadOnlySpan<Vector3> resetMaterial = default)
    {
        uint count = (uint)WriteSupports(pose.Supports.Span, requireOpening: false);
        fixed (Vector3* targets = resetMaterial.IsEmpty ? pose.Skin.Span : resetMaterial)
        fixed (khaoz_cloth_support* supports = _nativeSupports)
        {
            var desc = new khaoz_cloth_reset_desc
            {
                skin = (khaoz_vec3*)targets, supports = supports, epoch = pose.Epoch, translation = PhysicsBatch.Vector(shift),
                kind = (uint)kind, node_count = (uint)pose.Skin.Length, support_count = count,
            };
            int status = KhaozNative.khaoz_cloth_reset(_world.ClothWorldToken, token, &desc);
            if (status == 0 && count > 0)
                _world.ClothMovedSupports();
            return status;
        }
    }

    private int WriteSupports(ReadOnlySpan<WearableClothSupport> supports, bool requireOpening)
    {
        int count = 0;
        if (requireOpening && supports.Length != _lastSupportCount)
            return -1;
        foreach (ref readonly var close in supports)
        {
            var open = close;
            if (requireOpening && !TryLastSupport(close.Body, out open))
                return -1;
            if (close.Body == 0)
                continue;
            int at = count++;
            for (; at > 0 && _nativeSupports[at - 1].body > close.Body; at--)
                _nativeSupports[at] = _nativeSupports[at - 1];
            _nativeSupports[at] = new khaoz_cloth_support
            {
                body = close.Body, opening = PhysicsBatch.Pose(open.Pose), closing = PhysicsBatch.Pose(close.Pose),
            };
        }
        return count;
    }

    private bool TryLastSupport(ulong body, out WearableClothSupport support)
    {
        foreach (ref readonly var prior in _lastSupports.AsSpan(0, _lastSupportCount))
            if (prior.Body == body)
            {
                support = prior;
                return true;
            }
        support = default;
        return false;
    }

    private void ReleaseNative(ulong token) =>
        PhysicsBatch.Check(KhaozNative.khaoz_cloth_release(_world.ClothWorldToken, token));
}
