using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.Attachments;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Physics.Jolt;

namespace JoltSpike.Cost;

internal sealed record ClothFramePlan(string Phase, int Frame, int Owner, float Weight);
internal sealed record ClothCostRecipe(string Schema, int[] Rates, int SimulationRate, int Cloth, int Swing, int Held,
    string[] Controls, ClothFramePlan[] Frames, int SettleFrames, int WarmFrames, int ReferenceFrames,
    double CpuBudgetMilliseconds, double GpuBudgetMilliseconds, int WearerCeiling, string ReferenceCommit,
    string ReferencePacketSha256)
{
    internal static double ClothClockSeconds(int frames, int rate) =>
        frames * (double)(1f / rate) / (1f / WearableClothSession.TickHz) / WearableClothSession.TickHz;

    internal static ClothCostRecipe Read(string path)
    {
        var recipe = CostFixtures.Read<ClothCostRecipe>(path);
        if (recipe.Schema != "khaozengine.jolt.wearable-cost.v1" || recipe.Rates is not [144, 60] ||
            recipe.SimulationRate != WearableClothSession.TickHz || (recipe.Cloth, recipe.Swing, recipe.Held) != (1, 15, 16) ||
            recipe.Controls is not ["body-only", "full-fallback", "mixed"] ||
            recipe.Frames is not [{ Phase: "steady", Frame: 1, Owner: 0, Weight: 1 },
                { Phase: "handoff", Frame: 2, Owner: 0, Weight: .5f },
                { Phase: "replacement", Frame: 3, Owner: 1, Weight: 1 }] ||
            (recipe.SettleFrames, recipe.WarmFrames, recipe.ReferenceFrames) != (1200, 120, 600) ||
            (recipe.CpuBudgetMilliseconds, recipe.GpuBudgetMilliseconds, recipe.WearerCeiling) != (2, 1.3, 32))
            throw new InvalidDataException("The wearable workload differs from the frozen recipe.");
        return recipe;
    }
}

internal sealed record ClothObservation(int RateHz, string Control, int Frame, string Phase, string Digest,
    int PosedWearers, int SwingWearers, int HeldWearers, int DetailedVertices, int VerifiedFaces,
    int FixedSteps, int Owner, ulong Generation, string? Refusal);
internal sealed record ClothCostSummary(ClothObservation[] Observations, ClothFrameSample[] Samples,
    string ReferenceMesh, int ReferenceDetailedVertices, string[] UnavailablePhases)
{
    internal bool WholeWindowAvailable => UnavailablePhases.Length == 0;
}

internal readonly record struct ClothFrameSample(int RateHz, string Cohort, int Wearers, int Frame, string Phase,
    int FixedSteps, CostWindow Cost);

internal static class WearableCost
{
    private const int SingleSmokeFrames = 12;

    private static readonly string[] MissingPhases =
    [
        "The reference 32-wearer outfitted renderer scene, including lower tails and rig scheduling",
        "Renderer-equivalent fitted fallback and outgoing-to-incoming handoff history",
        "Production body and wearable draw descriptors, shading frames, and upload preparation",
        "Worker CPU and native allocator attribution across the whole frame",
    ];

    internal static ClothCostSummary Run(in ClothCostRecipe recipe, Span<ClothFrameSample> samples)
    {
        if (!samples.IsEmpty)
            throw new InvalidOperationException("The whole wearable preparation window is unavailable.");

        var assembly = typeof(WearableCost).Assembly;
        using Stream packet = assembly.GetManifestResourceStream("Cloth.portable-inputs.bin")!;
        using Stream manifest = assembly.GetManifestResourceStream("Cloth.reference.json")!;
        using (var document = JsonDocument.Parse(manifest))
        {
            var root = document.RootElement;
            if (root.GetProperty("measuredReferenceCommit").GetString() != recipe.ReferenceCommit ||
                root.GetProperty("portableInputSha256").GetString() != recipe.ReferencePacketSha256)
                throw new InvalidDataException("The cost recipe must name the embedded reference packet.");
        }
        manifest.Position = 0;
        var fixture = ClothFixturePacket.Read(packet, manifest).Single(row => !row.Flat);
        var fallback = ReadFallbackRig(fixture);
        var observations = new List<ClothObservation>();
        string recipeDigest = CostFixtures.Digest(recipe);
        foreach (int rate in recipe.Rates)
        {
            var singleDigest = CostFixtures.Digest(new { recipeDigest, rate, wearers = 1 });
            using (var screen = new CapeSlot(fixture))
                for (int index = 1; index <= 2 * SingleSmokeFrames; index++)
                {
                    var plan = new ClothFramePlan(index <= SingleSmokeFrames ? "screen-prime" : "screen", index, 0, 1);
                    observations.Add(Observe(rate, "single-cape", plan, singleDigest, 1, 0, 0,
                        screen.Prepare(rate, plan)));
                }

            string digest = CostFixtures.Digest(new { recipeDigest, rate, wearers = recipe.WearerCeiling });
            foreach (string control in recipe.Controls)
                RunCrowd(recipe, fixture, fallback, rate, control, digest, observations);
        }
        return new(observations.ToArray(), [], fixture.MeshSha256, fixture.Direct.Frames[0].Visible.Length,
            (string[])MissingPhases.Clone());
    }

    private static void RunCrowd(in ClothCostRecipe recipe, ClothFixtureCase fixture, ChainRig fallback,
        int rate, string control, string digest, List<ClothObservation> observations)
    {
        int count = recipe.WearerCeiling;
        int budget = recipe.Cloth + recipe.Swing;
        var models = new Matrix4x4[count];
        var positions = new Vector3[count];
        var levels = new MotionLevel[count];
        var selection = new int[budget];
        bool equipped = control != "body-only";
        using CapeSlot? slot = control == "mixed" ? new CapeSlot(fixture) : null;
        var chains = equipped ? new ChainSimulation[count] : [];
        for (int i = 0; i < chains.Length; i++)
            chains[i] = new(fallback, 2);
        Span<Matrix4x4> anchors = stackalloc Matrix4x4[1];
        Span<ColliderCapsule> colliders = stackalloc ColliderCapsule[2];

        foreach (var frame in recipe.Frames.Prepend(new ClothFramePlan("bind", 0, 0, 1)))
        {
            double time = frame.Frame / (double)rate;
            var pose = PoseAt(fixture, time);
            for (int i = 0; i < count; i++)
            {
                positions[i] = new(i * 2, 0, 0);
                models[i] = pose.Chest * pose.Wearer * Matrix4x4.CreateTranslation(positions[i]);
                if (!float.IsFinite(models[i].M11 + models[i].M41))
                    throw new InvalidOperationException("The frozen body pose is invalid.");
            }

            int simulated = equipped ? MotionLevels.Assign(positions, Vector3.Zero, count * 2, budget, selection, levels) : 0;
            if (equipped && (simulated != budget || levels[frame.Owner] != MotionLevel.Simulated))
                throw new InvalidOperationException("The fallback scene lost a scheduled wearer.");

            for (int i = 0; i < chains.Length; i++)
            {
                if (slot is not null && i == frame.Owner)
                    continue;
                anchors[0] = models[i];
                colliders[0] = Capsule(pose.Lip, positions[i]);
                colliders[1] = Capsule(pose.Recess, positions[i]);
                var model = pose.Wearer * Matrix4x4.CreateTranslation(positions[i]);
                chains[i].Step(anchors, colliders, model, frame.Frame == 0 ? 0 : 1f / rate, levels[i]);
                if (!float.IsFinite(chains[i].JointsFromAnchor[^1].M41))
                    throw new InvalidOperationException("The frozen fallback guide produced a nonfinite joint.");
            }

            CapeObservation cape = slot?.Prepare(rate, frame) ?? default;
            if (frame.Frame != 0)
                observations.Add(Observe(rate, control, frame, digest, count, simulated - (slot is null ? 0 : 1),
                    equipped ? count - simulated : 0, cape));
        }
    }

    private static ClothObservation Observe(int rate, string control, ClothFramePlan frame, string digest,
        int wearers, int swing, int held, CapeObservation cape) =>
        new(rate, control, frame.Frame, frame.Phase, digest, wearers, swing, held, cape.Detail, cape.Faces, cape.Steps,
            cape.Generation == 0 ? -1 : frame.Owner, cape.Generation, cape.Refusal);

    private static ColliderCapsule Capsule(in ClothCapsule capsule, Vector3 offset) =>
        new(capsule.A + offset, capsule.B + offset, capsule.Radius);

    private static ClothPose PoseAt(ClothFixtureCase fixture, double time)
    {
        var motion = fixture.Motion;
        double phase = time % motion.Cycle;
        double angle = Math.Tau * phase / motion.Cycle;
        float sin = (float)Math.Sin(angle), cos = (float)Math.Cos(angle);
        var chest = Matrix4x4.CreateTranslation(-motion.Pivot) *
            Matrix4x4.CreateRotationX(MathF.PI / 36 * sin) *
            Matrix4x4.CreateTranslation(motion.Pivot + new Vector3(0, 0, .008f * sin));
        var support = Matrix4x4.CreateTranslation(0, .83f + .005f * cos, .025f + .006f * cos);
        var neutral = motion.Ticks[0];
        return new(phase, chest, support, Matrix4x4.Identity, Vector3.Transform(new(0, 0, neutral.Lip.Radius), support),
            Transverse(Vector3.Zero, neutral.Lip.Radius, support),
            Transverse(motion.RecessCenter, neutral.Recess.Radius, chest));

        static ClothCapsule Transverse(Vector3 centre, float radius, in Matrix4x4 transform)
        {
            Vector3 halfAxis = Vector3.UnitX * .31f;
            return new(Vector3.Transform(centre - halfAxis, transform),
                Vector3.Transform(centre + halfAxis, transform), radius);
        }
    }

    private static ChainRig ReadFallbackRig(ClothFixtureCase fixture)
    {
        var document = JsonNode.Parse(fixture.Surface.Definition)!;
        var original = document["parts"]![0]!;
        var cloth = original["motion"]!;
        if (cloth["kind"]!.GetValue<string>() != "cloth")
            throw new InvalidDataException("The pinned garment did not declare a cloth fallback.");
        document["formatVersion"] = AttachmentSetJson.FootprintFormatVersion;
        original["motion"] = cloth["fallback"]!.DeepClone();
        var definition = AttachmentSetJson.Parse(JsonSerializer.SerializeToUtf8Bytes(document), "frozen hanging panel fallback");
        var part = (SkinnedAttachmentPartDefinition)definition.Parts.Single();
        var motion = (ChainMotionDefinition)part.Motion!;
        var mesh = fixture.Surface.Mesh;
        int length = BinaryPrimitives.ReadInt32LittleEndian(mesh.AsSpan(12, 4));
        using var glb = JsonDocument.Parse(mesh.AsMemory(20, length));
        var joints = glb.RootElement.GetProperty("nodes").EnumerateArray()
            .Where(node => node.TryGetProperty("name", out _)).ToDictionary(
            node => node.GetProperty("name").GetString()!, node => ReadTranslation(node), StringComparer.Ordinal);
        var chains = motion.Chains.Select(chain => new ChainRigChain(0, chain.Joints.Select(name =>
            new ChainJointRest(joints[name], Quaternion.Identity, Vector3.One)).ToArray(), chain.Tip, chain.Settings)
        {
            Layer = definition.Layer,
        });
        return new(1, chains, motion.Links.Select(link => link with { Stretch = link.Stretch ?? motion.LinkStretch }));

        static Vector3 ReadTranslation(JsonElement node)
        {
            if (!node.TryGetProperty("translation", out var value))
                return Vector3.Zero;
            return new(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle());
        }
    }

    private readonly record struct CapeObservation(int Detail, int Faces, int Steps, ulong Generation, string? Refusal);

    private sealed class CapeSlot : IDisposable
    {
        private readonly ClothFixtureCase _fixture;
        private readonly JoltPhysicsWorld _world;
        private readonly WearableClothBind _bind;
        private readonly WearableClothPose[] _ticks = new WearableClothPose[2];
        private ulong _lip;
        private ulong _recess;
        private WearableClothSession? _session;
        private int _owner = -1;
        private int _tick;
        private int _startFrame;

        internal CapeSlot(ClothFixtureCase fixture)
        {
            _fixture = fixture;
            _bind = CapeFixtureBinding.CapeBind(fixture);
            _world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { WorkerMode = JoltWorkerMode.Pool });
        }

        internal CapeObservation Prepare(int rate, ClothFramePlan frame)
        {
            double time = frame.Frame / (double)rate;
            WearableClothStatus status;
            if (_owner != frame.Owner)
            {
                if (_session is not null)
                {
                    _session.Dispose();
                    _world.RemoveCosmeticClothSupport(_lip);
                    _world.RemoveCosmeticClothSupport(_recess);
                }
                _owner = frame.Owner;
                _session = new(_world);
                _startFrame = _owner == 0 ? 0 : frame.Frame;
                _tick = 0;
                ClothPose initial = PoseAt(_fixture, _startFrame / (double)rate);
                _lip = Install(initial.Lip, _owner, 1);
                _recess = Install(initial.Recess, _owner, 2);
                var input = ToInput(initial, _owner);
                var nodes = new WearableClothNode[_bind.Nodes.Length];
                for (int i = 0; i < nodes.Length; i++)
                    nodes[i] = _bind.Nodes[i] with { Fitted = input.Skin.Span[i] };
                var bind = _bind with { Source = (ulong)_owner + 1, Nodes = nodes };
                if (!_session.TryRebind(bind, input, out status))
                    throw new InvalidOperationException($"The frozen cape could not bind for wearer {_owner}: {status.Reason}.");
            }

            var closing = ToInput(PoseAt(_fixture, time), frame.Owner);
            double elapsed = ClothCostRecipe.ClothClockSeconds(frame.Frame - _startFrame, rate);
            int target = (int)Math.Floor(elapsed * WearableClothSession.TickHz + 1e-9);
            int steps = target - _tick;
            for (int i = 0; i < steps; i++)
                _ticks[i] = ToInput(PoseAt(_fixture, _startFrame / (double)rate + (_tick + i + 1) / (double)WearableClothSession.TickHz), _owner);
            _tick = target;
            var session = _session!;
            ulong before = _world.CompletedTick;
            status = elapsed == 0 ? session.Surface.Status :
                session.Advance(new(elapsed, _ticks.AsMemory(0, steps), closing, frame.Weight));

            var surface = session.Surface;
            var vertices = surface.Current.Span;
            if (surface.Generation == 0 || vertices.Length != _fixture.Surface.Source.Length)
                throw new InvalidOperationException("The spike did not publish the frozen detailed cape.");
            foreach (var vertex in vertices)
                if (!float.IsFinite(vertex.LengthSquared()))
                    throw new InvalidOperationException("The spike returned nonfinite detailed cloth.");

            return new(vertices.Length, status.Reason == WearableClothRefusal.None ? _bind.VisibleFaces.Length : 0,
                checked((int)(_world.CompletedTick - before)), surface.Generation, status.Reason == WearableClothRefusal.None ? null : status.Reason.ToString());
        }

        private ulong Install(ClothCapsule capsule, int owner, ulong id) => _world.InstallClothSupport(
            new CapsuleShape(capsule.Radius, Vector3.Distance(capsule.A, capsule.B)),
            Translate(CapeFixtureBinding.RigidPose(capsule), owner), id, .5f);

        private WearableClothPose ToInput(ClothPose pose, int owner)
        {
            var chest = pose.Chest * pose.Wearer * Matrix4x4.CreateTranslation(owner * 2, 0, 0);
            return new(1, Array.ConvertAll(_fixture.Patch.Fitted, point => Vector3.Transform(point, chest)),
                Array.ConvertAll(_fixture.Surface.Source, point => Vector3.Transform(point, chest)),
                new WearableClothSupport[]
                {
                    _world.ClothSupportAt(_lip, Translate(CapeFixtureBinding.RigidPose(pose.Lip), owner)),
                    _world.ClothSupportAt(_recess, Translate(CapeFixtureBinding.RigidPose(pose.Recess), owner)),
                });
        }

        private static Pose Translate(Pose pose, int owner) =>
            pose with { Position = pose.Position + new Vector3(owner * 2, 0, 0) };

        public void Dispose()
        {
            try
            {
                _session?.Dispose();
            }
            finally
            {
                _world.Dispose();
            }
        }
    }
}
