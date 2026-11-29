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
                { Phase: "handoff", Frame: 2, Owner: 0, Weight: 0 },
                { Phase: "replacement", Frame: 3, Owner: 0, Weight: 1 }] ||
            (recipe.SettleFrames, recipe.WarmFrames, recipe.ReferenceFrames) != (1200, 120, 600) ||
            (recipe.CpuBudgetMilliseconds, recipe.GpuBudgetMilliseconds, recipe.WearerCeiling) != (2, 1.3, 32))
            throw new InvalidDataException("The wearable workload differs from the frozen recipe.");
        return recipe;
    }
}

internal sealed record ClothObservation(int RateHz, string Control, int Frame, string Phase, string Digest,
    int PosedWearers, int SwingWearers, int HeldWearers, int LowerTailJoints, int DetailedVertices, int NominalFaces,
    int FixedSteps, int Owner, ulong Generation, string? Refusal, ClothProofObservation? FixedProof,
    ClothProofObservation? DisplayProof, ClothProofObservation? ReplacementProof, JoltCostObservation? NativeWork,
    bool? HandoffPreservedSurface, bool? HandoffUsedFittedFallback, int FallbackWearers, int PackedCapeVertices,
    ClothPhaseWindow? Window, int PackedBodyVertices);
internal sealed record ClothCostSummary(ClothObservation[] Observations, ClothFrameSample[] Samples,
    string ReferenceMesh, int ReferenceDetailedVertices, string[] UnavailablePhases,
    ClothCostSchedule[] ArchivedSchedules, int[] WearerSearch)
{
    internal bool WholeWindowAvailable => UnavailablePhases.Length == 0;
}

internal sealed record ClothProofObservation(string Status, int BroadVisits, int NarrowCandidates,
    WearableClothWitness Witness, string FitFailure, bool Retried, ClothPredictionRefusal? RefusedPrediction)
{
    internal static ClothProofObservation? From(WearableClothStatus? status, WearableClothStatus? prediction = null) =>
        status is { } outcome ? new(outcome.Reason.ToString(), outcome.BroadVisits, outcome.NarrowCandidates,
            outcome.Witness, outcome.FitFailure.ToString(), prediction.HasValue,
            prediction is { } refused ? new(refused.Reason.ToString(), refused.Witness) : null) : null;
}

internal sealed record ClothPredictionRefusal(string Status, WearableClothWitness Witness);

internal readonly record struct ClothFrameSample(int RateHz, string Cohort, int Wearers, int Frame, string Phase,
    int FixedSteps, ClothPhaseWindow Window);

internal static class WearableCost
{
    private const int SingleSmokeFrames = 12;

    private static readonly string[] MissingPhases =
    [
        "Matched underlayer, body palette and lower-tail contact coupling from the archived renderer outfit",
        "Production body and wearable draw descriptors and upload preparation",
        "The archived renderer's own material and contact capture on the same crowd inputs",
        "Worker CPU and native allocator attribution across the whole frame",
    ];

    internal static ClothCostSummary Run(in ClothCostRecipe recipe, int observationsPerCase = 0)
    {
        bool timed = observationsPerCase > 0;
        if (timed && (observationsPerCase < recipe.Frames.Length || observationsPerCase > recipe.ReferenceFrames))
            throw new ArgumentOutOfRangeException(nameof(observationsPerCase));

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
        var lower = HeadlessCostWardrobe.BuildLowerRig();
        var observations = new List<ClothObservation>();
        string recipeDigest = CostFixtures.Digest(recipe);
        var archived = new List<ClothCostSchedule>(recipe.Rates.Length);
        int[] sizes = timed ? [recipe.WearerCeiling] : ClothCostSchedule.WearerCounts(recipe.WearerCeiling);
        var trace = new ClothPhaseTrace();
        foreach (int rate in recipe.Rates)
        {
            var archive = ClothCostSchedule.Archived(recipe, rate);
            archived.Add(archive);
            var singleSchedule = timed ? archive with { ObservedFrames = observationsPerCase } :
                ClothCostSchedule.Smoke(rate, SingleSmokeFrames, SingleSmokeFrames);
            var singleDigest = CostFixtures.Digest(new { recipeDigest, rate, wearers = 1 });
            using (var screen = new CapeSlot(fixture, singleSchedule))
                for (int index = 1; index <= singleSchedule.LastFrame; index++)
                {
                    bool sample = index >= singleSchedule.FirstObservedFrame;
                    var plan = new ClothFramePlan(sample ? "screen" : "screen-prime", index, 0, 1);
                    bool observe = !timed || sample;
                    using var capture = observe ? trace.Begin(timed) : default;
                    var cape = screen.Prepare(plan, timed: timed && sample);
                    if (observe)
                        observations.Add(Observe(rate, "single-cape", plan, singleDigest, 1, 0, 0, 0, 0,
                            cape.Packed, cape, trace.Finish(), 0));
                }

            var crowdSchedule = timed ? archive with { ObservedFrames = observationsPerCase } :
                ClothCostSchedule.Smoke(rate, 2, recipe.Frames.Length);
            foreach (int count in sizes)
            {
                string digest = CostFixtures.Digest(new { recipeDigest, rate, wearers = count });
                foreach (string control in recipe.Controls)
                    RunCrowd(recipe, fixture, fallback, lower, crowdSchedule, count, control, digest, observations, trace, timed);
            }
        }
        ClothFrameSample[] samples = timed ? observations.Select(row => new ClothFrameSample(row.RateHz, row.Control,
            row.PosedWearers, row.Frame, row.Phase, row.FixedSteps, row.Window!)).ToArray() : [];
        return new(observations.ToArray(), samples, fixture.MeshSha256, fixture.Direct.Frames[0].Visible.Length,
            (string[])MissingPhases.Clone(), archived.ToArray(), sizes);
    }

    private static void RunCrowd(in ClothCostRecipe recipe, ClothFixtureCase fixture, CapeFallback fallback, ChainRig lower,
        ClothCostSchedule schedule, int count, string control, string digest, List<ClothObservation> observations,
        ClothPhaseTrace trace, bool timed)
    {
        int rate = schedule.RateHz;
        int budget = Math.Min(recipe.Cloth + recipe.Swing, Math.Max(1, count / 2));
        var models = new Matrix4x4[count];
        var body = new HeadlessBodyDraw();
        var positions = new Vector3[count];
        var levels = new MotionLevel[count];
        var selection = new int[budget];
        bool equipped = control != "body-only";
        using CapeSlot? slot = control == "mixed" ? new CapeSlot(fixture, schedule) : null;
        var wardrobes = equipped ? new HeadlessCostWardrobe[count] : [];
        for (int i = 0; i < wardrobes.Length; i++)
            wardrobes[i] = new(fallback, lower, fixture);

        foreach (var frame in schedule.Frames(recipe.Frames))
        {
            double time = schedule.PoseSeconds(frame.Frame);
            var pose = PoseAt(fixture, time);
            for (int i = 0; i < count; i++)
            {
                positions[i] = new(i * 2, 0, 0);
                models[i] = pose.Chest * pose.Wearer * Matrix4x4.CreateTranslation(positions[i]);
            }

            bool observe = frame.Frame >= schedule.FirstObservedFrame;
            using var capture = observe ? trace.Begin(timed) : default;
            int simulated = equipped ? MotionLevels.Assign(positions, Vector3.Zero, count * 2, budget, selection, levels) : 0;
            if (equipped && (simulated != budget || levels[frame.Owner] != MotionLevel.Simulated))
                throw new InvalidOperationException("The fallback scene lost a scheduled wearer.");

            int lowerJoints = 0, packed = 0;
            for (int i = 0; i < wardrobes.Length; i++)
            {
                var prepared = wardrobes[i].Prepare(pose, positions[i], frame.Frame == 0 ? 0 : 1f / rate,
                    levels[i], slot is not null && i == frame.Owner);
                lowerJoints += prepared.LowerJoints;
                packed += prepared.PackedVertices;
            }
            int bodyVertices = 0;
            foreach (var model in models)
                bodyVertices += body.Prepare(model);

            CapeObservation cape = slot?.Prepare(frame, wardrobes[frame.Owner].Fallback, timed && observe) ?? default;
            if (observe)
                observations.Add(Observe(rate, control, frame, digest, count, simulated - (slot is null ? 0 : 1),
                    equipped ? count - simulated : 0, lowerJoints, wardrobes.Length, packed + cape.Packed,
                    cape, trace.Finish(), bodyVertices));
        }
    }

    private static ClothObservation Observe(int rate, string control, ClothFramePlan frame, string digest,
        int wearers, int swing, int held, int lowerJoints, int fallbackWearers, int packed, CapeObservation cape,
        ClothPhaseWindow window, int packedBodyVertices) =>
        new(rate, control, frame.Frame, frame.Phase, digest, wearers, swing, held, lowerJoints,
            cape.Detail, cape.Faces, cape.Steps,
            cape.Generation == 0 ? -1 : frame.Owner, cape.Generation, cape.Refusal,
            ClothProofObservation.From(cape.Fixed), ClothProofObservation.From(cape.Display, cape.RefusedPrediction),
            ClothProofObservation.From(cape.Replacement), cape.NativeWork, cape.HandoffPreservedSurface,
            cape.HandoffUsedFittedFallback, fallbackWearers, packed, window, packedBodyVertices);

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

    private static CapeFallback ReadFallbackRig(ClothFixtureCase fixture)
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
        var rig = new ChainRig(1, chains, motion.Links.Select(link => link with { Stretch = link.Stretch ?? motion.LinkStretch }));
        return new(rig, CapeFallbackSkin.Read(fixture.Surface, motion.Chains.SelectMany(chain => chain.Joints).ToArray()));

        static Vector3 ReadTranslation(JsonElement node)
        {
            if (!node.TryGetProperty("translation", out var value))
                return Vector3.Zero;
            return new(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle());
        }
    }

    private readonly record struct CapeObservation(int Detail, int Faces, int Steps, ulong Generation, string? Refusal,
        WearableClothStatus? Fixed, WearableClothStatus? Display, WearableClothStatus? Replacement,
        JoltCostObservation? NativeWork, bool? HandoffPreservedSurface, bool? HandoffUsedFittedFallback, int Packed,
        WearableClothStatus? RefusedPrediction);

    private sealed class CapeSlot : IDisposable
    {
        private readonly ClothFixtureCase _fixture;
        private readonly JoltPhysicsWorld _world;
        private WearableClothBind _bind;
        private readonly ClothCostSchedule _schedule;
        private readonly WearableClothPose[] _ticks = new WearableClothPose[2];
        private readonly PoseBuffers[] _tickInputs;
        private readonly PoseBuffers _closingInput;
        private readonly PoseBuffers _openingInput;
        private readonly PoseBuffers _lastFixedInput;
        private readonly HeadlessSurfaceDraw _draw;
        private ulong _lip;
        private ulong _recess;
        private WearableClothSession? _session;
        private int _tick;
        private ulong _epoch = 1;

        internal CapeSlot(ClothFixtureCase fixture, ClothCostSchedule schedule)
        {
            _fixture = fixture;
            _schedule = schedule;
            _draw = new(fixture.Surface);
            _bind = CapeFixtureBinding.CapeBind(fixture);
            _tickInputs = [new(fixture), new(fixture)];
            _closingInput = new(fixture);
            _openingInput = new(fixture);
            _lastFixedInput = new(fixture);
            _world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { WorkerMode = JoltWorkerMode.Pool });
        }

        internal CapeObservation Prepare(ClothFramePlan frame, ReadOnlyMemory<Vector3> fittedFallback = default, bool timed = false)
        {
            using var work = new JoltCostScope(enabled: true, timed);
            WearableClothStatus? replacement = null;
            if (_session is null)
            {
                _session = new(_world);
                ClothPose initial = PoseAt(_fixture, 0);
                _lip = Install(initial.Lip, frame.Owner, 1);
                _recess = Install(initial.Recess, frame.Owner, 2);
                var input = ToInput(initial, frame.Owner, _openingInput);
                _openingInput.CopyTo(_lastFixedInput);
                for (int i = 0; i < _bind.Nodes.Length; i++)
                    _bind.Nodes[i] = _bind.Nodes[i] with { Fitted = input.Skin.Span[i] };
                if (!_session.TryRebind(_bind, input, out var bindStatus))
                    throw new InvalidOperationException($"The frozen cape could not bind: {bindStatus.Reason}.");
            }
            var session = _session;
            if (frame.Phase == "replacement")
            {
                var replacementBind = _bind with { Source = _bind.Source + 1 };
                var replacementPose = _lastFixedInput.Input(_epoch + 1);
                if (session.TryRebind(replacementBind, replacementPose, out var result))
                {
                    _epoch++;
                    _bind = replacementBind;
                }
                replacement = result;
            }

            var closing = ToInput(PoseAt(_fixture, _schedule.PoseSeconds(frame.Frame)), frame.Owner, _closingInput);
            bool handoff = frame.Phase == "handoff";
            ReadOnlyMemory<Vector3> openingDisplay = session.Surface.Current;
            if (handoff)
            {
                if (fittedFallback.Length != _fixture.Surface.Source.Length)
                    throw new InvalidOperationException("The cloth handoff requires the live fitted fallback.");
                closing = closing with { Fallback = fittedFallback };
            }
            double elapsed = ClothCostRecipe.ClothClockSeconds(frame.Frame, _schedule.RateHz);
            int target = (int)Math.Floor(elapsed * WearableClothSession.TickHz + 1e-9);
            int steps = target - _tick;
            for (int i = 0; i < steps; i++)
            {
                double elapsedTick = (_tick + i + 1) / (double)WearableClothSession.TickHz;
                double poseTime = Math.Max(0, elapsedTick - _schedule.HoldFrames / (double)_schedule.RateHz);
                _ticks[i] = ToInput(PoseAt(_fixture, poseTime), frame.Owner, _tickInputs[i]);
            }
            _tick = target;
            ulong before = _world.CompletedTick;
            WearableClothStatus status = elapsed == 0 ? session.Surface.Status :
                session.Advance(new(elapsed, _ticks.AsMemory(0, steps), closing, frame.Weight));
            int advanced = checked((int)(_world.CompletedTick - before));
            if (advanced > 0)
                _tickInputs[advanced - 1].CopyTo(_lastFixedInput);

            var surface = session.Surface;
            var vertices = surface.Current.Span;
            if (surface.Generation == 0 || vertices.Length != _fixture.Surface.Source.Length)
                throw new InvalidOperationException("The spike did not publish the frozen detailed cape.");
            foreach (var vertex in vertices)
                if (!float.IsFinite(vertex.LengthSquared()))
                    throw new InvalidOperationException("The spike returned nonfinite detailed cloth.");

            return new(vertices.Length, _bind.VisibleFaces.Length, advanced, surface.Generation,
                status.Reason == WearableClothRefusal.None ? null : status.Reason.ToString(),
                session.LastFixedOutcome, session.LastPresentationOutcome, replacement, work.Finish(),
                handoff ? vertices.SequenceEqual(openingDisplay.Span) : null, handoff ? true : null,
                _draw.Prepare(vertices), session.LastRefusedPrediction);
        }

        private ulong Install(ClothCapsule capsule, int owner, ulong id) => _world.InstallClothSupport(
            new CapsuleShape(capsule.Radius, Vector3.Distance(capsule.A, capsule.B)),
            Translate(CapeFixtureBinding.RigidPose(capsule), owner), id, .5f);

        private WearableClothPose ToInput(ClothPose pose, int owner, PoseBuffers buffers)
        {
            var chest = pose.Chest * pose.Wearer * Matrix4x4.CreateTranslation(owner * 2, 0, 0);
            for (int i = 0; i < buffers.Skin.Length; i++)
                buffers.Skin[i] = Vector3.Transform(_fixture.Patch.Fitted[i], chest);
            for (int i = 0; i < buffers.Fallback.Length; i++)
                buffers.Fallback[i] = Vector3.Transform(_fixture.Surface.Source[i], chest);
            buffers.Supports[0] = _world.ClothSupportAt(_lip, Translate(CapeFixtureBinding.RigidPose(pose.Lip), owner));
            buffers.Supports[1] = _world.ClothSupportAt(_recess, Translate(CapeFixtureBinding.RigidPose(pose.Recess), owner));
            return buffers.Input(_epoch);
        }

        private sealed class PoseBuffers(ClothFixtureCase fixture)
        {
            internal Vector3[] Skin { get; } = new Vector3[fixture.Patch.Fitted.Length];
            internal Vector3[] Fallback { get; } = new Vector3[fixture.Surface.Source.Length];
            internal WearableClothSupport[] Supports { get; } = new WearableClothSupport[2];

            internal WearableClothPose Input(ulong epoch) => new(epoch, Skin, Fallback, Supports);

            internal void CopyTo(PoseBuffers destination)
            {
                Skin.CopyTo(destination.Skin, 0);
                Fallback.CopyTo(destination.Fallback, 0);
                Supports.CopyTo(destination.Supports, 0);
            }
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
