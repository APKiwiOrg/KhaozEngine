using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using KhaozEngine.Attachments;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Physics.Jolt;
using KhaozEngine.Tests.Render3D;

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
    ClothPhaseWindow? Window, int PackedBodyVertices, bool? HandoffReferenceCertified,
    string? HandoffFallbackDigest, string? PublishedSurfaceDigest, int NativeSupportCount, int? FirstRefusedFrame,
    int ArchiveDetailVertices, ClothProofObservation? FirstRefusal);
internal sealed record ClothCostSummary(ClothObservation[] Observations, ClothFrameSample[] Samples,
    string ReferenceMesh, int ReferenceDetailedVertices, string[] UnavailablePhases,
    ClothCostSchedule[] ArchivedSchedules, int[] WearerSearch, ClothObservation[] HandoffControls)
{
    internal bool WholeWindowAvailable => UnavailablePhases.Length == 0;
}

internal sealed record ClothProofObservation(string Status, int BroadVisits, int NarrowCandidates,
    WearableClothWitness Witness, string FitFailure, bool Retried, ClothPredictionRefusal? RefusedPrediction,
    ClothGateObservation? RejectedGate)
{
    internal static ClothProofObservation? From(WearableClothStatus? status, WearableClothStatus? prediction = null) =>
        status is { } outcome ? new(outcome.Reason.ToString(), outcome.BroadVisits, outcome.NarrowCandidates,
            outcome.Witness, outcome.FitFailure.ToString(), prediction.HasValue,
            prediction is { } refused ? new(refused.Reason.ToString(), refused.Witness) : null,
            outcome.GateWitness is { } gate ? new(gate.Gate.ToString(), gate.Ordinal) : null) : null;
}

internal sealed record ClothGateObservation(string Field, int Ordinal);

internal sealed record ClothPredictionRefusal(string Status, WearableClothWitness Witness);

internal readonly record struct ClothFrameSample(int RateHz, string Cohort, int Wearers, int Frame, string Phase,
    int FixedSteps, ClothPhaseWindow Window);

internal static class WearableCost
{
    private const int SingleSmokeFrames = 12;

    private static readonly string[] MissingPhases =
    [
        "The headless draw prepares the upload buffer. GPU submission and T4 execution require a renderer.",
        "Vendor work outside identified soft-body contact and constraint scopes remains unattributed.",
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
        using var fallback = new PinnedFallbackHost(recipe.ReferenceCommit);
        var observations = new List<ClothObservation>();
        string recipeDigest = CostFixtures.Digest(recipe);
        var handoffControls = new List<ClothObservation>();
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
            using (var single = fallback.Create(true, false, fixture.Patch.Fitted.Length, fixture.Surface.Source.Length))
            using (var screen = new CapeSlot(fixture, singleSchedule, single, false))
                for (int index = 1; index <= singleSchedule.LastFrame; index++)
                {
                    bool sample = index >= singleSchedule.FirstObservedFrame;
                    var plan = new ClothFramePlan(sample ? "screen" : "screen-prime", index, 0, 1);
                    single.Pose(singleSchedule.PoseSeconds(index), Vector3.Zero);
                    bool observe = !timed || sample;
                    using var work = new JoltCostScope(observe, timed && sample);
                    using var capture = observe ? trace.Begin(timed, native: true, callerCpu: ThreadCpuClock.Read) : default;
                    single.Prepare(1f / rate, false, true, false);
                    var cape = screen.Prepare(plan);
                    if (observe)
                    {
                        var window = trace.Finish();
                        observations.Add(Observe(rate, "single-cape", plan, singleDigest, 1, 0, 0, 0, 0,
                            cape.Packed, cape, window, single.BodyVertices, work.Finish()));
                    }
                }

            var crowdSchedule = timed ? archive with { ObservedFrames = observationsPerCase } :
                ClothCostSchedule.Smoke(rate, 2, recipe.Frames.Length);
            foreach (int count in sizes)
            {
                string digest = CostFixtures.Digest(new { recipeDigest, rate, wearers = count });
                foreach (string control in recipe.Controls)
                    RunCrowd(recipe, fixture, fallback, crowdSchedule, count, control, digest, observations, trace, timed);
                if (!timed)
                {
                    string controlDigest = CostFixtures.Digest(new { digest, layeredOwner = false });
                    RunCrowd(recipe, fixture, fallback, crowdSchedule, count, "mixed", controlDigest, handoffControls,
                        trace, false, layeredOwner: false);
                }
            }
        }
        ClothFrameSample[] samples = timed ? observations.Where(row => row.FirstRefusedFrame is null)
            .Select(row => new ClothFrameSample(row.RateHz, row.Control, row.PosedWearers, row.Frame, row.Phase,
                row.FixedSteps, row.Window!)).ToArray() : [];
        string[] unavailable = observations.Any(row => row.Generation == 0 && row.FirstRefusedFrame.HasValue)
            ? [.. MissingPhases, "A layered owner refused its initial bind and displayed fallback. Its mixed timing sample is unavailable."]
            : MissingPhases;
        return new(observations.ToArray(), samples, fixture.MeshSha256, fixture.Direct.Frames[0].Visible.Length,
            unavailable, archived.ToArray(), sizes, handoffControls.ToArray());
    }

    private static void RunCrowd(in ClothCostRecipe recipe, ClothFixtureCase fixture, PinnedFallbackHost fallback,
        ClothCostSchedule schedule, int count, string control, string digest, List<ClothObservation> observations,
        ClothPhaseTrace trace, bool timed, bool layeredOwner = true)
    {
        int rate = schedule.RateHz;
        int budget = Math.Min(recipe.Cloth + recipe.Swing, Math.Max(1, count / 2));
        var positions = new Vector3[count];
        var levels = new MotionLevel[count];
        var selection = new int[budget];
        bool equipped = control != "body-only";

        var wardrobes = new PinnedFallbackHost.Wearer[count];
        try
        {
            for (int i = 0; i < wardrobes.Length; i++)
            {
                positions[i] = new(i * 2, 0, 0);
                wardrobes[i] = fallback.Create(equipped, layered: i != 0 || layeredOwner, fixture.Patch.Fitted.Length,
                    fixture.Surface.Source.Length);
            }

            using CapeSlot? slot = control == "mixed" ? new CapeSlot(fixture, schedule, wardrobes[0], layeredOwner) : null;
            int lowerJoints = wardrobes.Sum(wearer => wearer.LowerTailJoints);
            int bodyVertices = wardrobes.Sum(wearer => wearer.BodyVertices);
            foreach (var frame in schedule.Frames(recipe.Frames))
            {
                int poseFrame = ClothCostSchedule.CrowdPoseFrame(frame);
                double time = schedule.PoseSeconds(poseFrame);
                for (int i = 0; i < count; i++)
                    wardrobes[i].Pose(time, positions[i]);

                bool observe = frame.Frame >= schedule.FirstObservedFrame;
                using var work = new JoltCostScope(observe && slot is not null, timed && observe);
                using var capture = observe
                    ? trace.Begin(timed, native: slot is not null, callerCpu: ThreadCpuClock.Read) : default;
                int simulated = equipped ? MotionLevels.Assign(positions, Vector3.Zero, count * 2, budget, selection, levels) : 0;
                if (equipped && (simulated != budget || levels[frame.Owner] != MotionLevel.Simulated))
                    throw new InvalidOperationException("The fallback scene lost a scheduled wearer.");

                FallbackEndpoint endpoint = default;
                for (int i = 0; i < wardrobes.Length; i++)
                {
                    bool owner = slot is not null && i == frame.Owner;
                    var prepared = wardrobes[i].Prepare(frame.Frame == 0 || frame.Phase == "handoff" ? 0 : 1f / rate,
                        levels[i] == MotionLevel.Held, owner, owner && slot!.CanHandoff && frame.Phase == "handoff");
                    if (owner)
                        endpoint = prepared;
                }
                CapeObservation cape = slot?.Prepare(frame, endpoint, poseFrame) ?? default;
                if (observe)
                {
                    var window = trace.Finish();
                    var nativeWork = work.Finish();
                    int packed = wardrobes.Sum(wearer => wearer.CapeVertices);
                    observations.Add(Observe(rate, control, frame, digest, count, simulated - (slot is null ? 0 : 1),
                        equipped ? count - simulated : 0, lowerJoints, equipped ? wardrobes.Length : 0, packed + cape.Packed,
                        cape, window, bodyVertices, nativeWork));
                }
            }
        }
        finally
        {
            foreach (var wardrobe in wardrobes)
                wardrobe?.Dispose();
        }
    }

    private static ClothObservation Observe(int rate, string control, ClothFramePlan frame, string digest,
        int wearers, int swing, int held, int lowerJoints, int fallbackWearers, int packed, CapeObservation cape,
        ClothPhaseWindow window, int packedBodyVertices, JoltCostObservation? nativeWork)
    {
        foreach (var vertex in cape.Surface.Span)
            if (!float.IsFinite(vertex.LengthSquared()))
                throw new InvalidOperationException("The spike returned nonfinite detailed cloth.");

        return new(rate, control, frame.Frame, frame.Phase, digest, wearers, swing, held, lowerJoints,
            cape.Detail, cape.Faces, cape.Steps,
            cape.Generation == 0 ? -1 : frame.Owner, cape.Generation,
            cape.ReferenceCertified == false ? "ReferenceTransferRefused" : cape.Refusal?.ToString(),
            ClothProofObservation.From(cape.Fixed), ClothProofObservation.From(cape.Display, cape.RefusedPrediction),
            ClothProofObservation.From(cape.Replacement), nativeWork, cape.ReferenceCertified.HasValue ? cape.Generation == cape.OpeningGeneration && cape.Surface.Span.SequenceEqual(cape.Opening.Span) : null,
            cape.ReferenceCertified.HasValue ? cape.ReferenceCertified.Value && cape.Refusal is null &&
                cape.Generation > cape.OpeningGeneration && cape.Surface.Span.SequenceEqual(cape.Endpoint.Span) : null, fallbackWearers, packed, window, packedBodyVertices, cape.ReferenceCertified,
            cape.ReferenceCertified.HasValue ? SurfaceDigest(cape.Endpoint.Span) : null,
            frame.Phase is "steady" or "handoff" && !cape.Surface.IsEmpty ? SurfaceDigest(cape.Surface.Span) : null, cape.Supports, cape.FirstRefusedFrame,
            cape.ArchiveDetailVertices, ClothProofObservation.From(cape.FirstRefusal));
    }

    private static string SurfaceDigest(ReadOnlySpan<Vector3> vertices) =>
        Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(vertices)));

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

    private readonly record struct CapeObservation(int Detail, int Faces, int Steps, ulong Generation, WearableClothRefusal? Refusal,
        WearableClothStatus? Fixed, WearableClothStatus? Display, WearableClothStatus? Replacement,
        ulong OpeningGeneration, ReadOnlyMemory<Vector3> Opening, int Packed,
        WearableClothStatus? RefusedPrediction, bool? ReferenceCertified, ReadOnlyMemory<Vector3> Endpoint,
        ReadOnlyMemory<Vector3> Surface, int Supports, int? FirstRefusedFrame = null, int ArchiveDetailVertices = 0,
        WearableClothStatus? FirstRefusal = null);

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
        private readonly PinnedFallbackHost.Wearer _wearer;
        private readonly ArchivedSupportPose? _supports;
        private ulong _lip;
        private ulong _recess;
        private WearableClothSession? _session;
        private WearableClothStatus? _failedBind;
        private int? _firstRefusedFrame;
        private WearableClothStatus? _firstRefusal;
        private int _tick;
        private ulong _epoch = 1;

        internal CapeSlot(ClothFixtureCase fixture, ClothCostSchedule schedule, PinnedFallbackHost.Wearer wearer, bool layered)
        {
            _fixture = fixture;
            _schedule = schedule;
            _wearer = wearer;
            int count = layered ? wearer.Supports : 2;
            if (layered)
                _supports = new(count);
            _bind = CapeFixtureBinding.CapeBind(fixture);
            _tickInputs = [new(fixture, count), new(fixture, count)];
            _closingInput = new(fixture, count);
            _openingInput = new(fixture, count);
            _lastFixedInput = new(fixture, count);
            _world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { WorkerMode = JoltWorkerMode.Pool });
        }

        internal bool CanHandoff => _failedBind is null;

        internal CapeObservation Prepare(ClothFramePlan frame, FallbackEndpoint fittedFallback = default,
            int? poseFrame = null)
        {
            _supports?.Capture(_wearer, _world);
            WearableClothStatus? replacement = null;
            if (_session is null)
            {
                _session = new(_world);
                ClothPose initial = PoseAt(_fixture, 0);
                if (_supports is null)
                {
                    _lip = Install(initial.Lip, frame.Owner, 1);
                    _recess = Install(initial.Recess, frame.Owner, 2);
                }
                var input = ToInput(initial, frame.Owner, _openingInput);
                _openingInput.CopyTo(_lastFixedInput);
                for (int i = 0; i < _bind.Nodes.Length; i++)
                    _bind.Nodes[i] = _bind.Nodes[i] with { Fitted = input.Skin.Span[i] };
                if (!_session.TryRebind(_bind, input, out var bindStatus))
                {
                    if (_supports is null)
                        throw new InvalidOperationException($"The frozen cape could not bind: {bindStatus.Reason}.");
                    _failedBind = bindStatus;
                    RecordFailure(frame.Frame, bindStatus);
                }
            }
            if (_failedBind is { } failed)
                return new(0, 0, 0, 0, failed.Reason, null, failed, null, 0, default,
                    _wearer.Draw(default), null, null, default, default, _wearer.Supports, _firstRefusedFrame, FirstRefusal: _firstRefusal);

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
                RecordFailure(frame.Frame, result);
            }

            int sourceFrame = poseFrame ?? frame.Frame;
            var closing = ToInput(PoseAt(_fixture, _schedule.PoseSeconds(sourceFrame)), frame.Owner, _closingInput);
            bool handoff = frame.Phase == "handoff";
            ReadOnlyMemory<Vector3> openingDisplay = session.Surface.Current;
            ulong openingGeneration = session.Surface.Generation;
            if (handoff)
            {
                if (fittedFallback.Vertices.Length != _fixture.Surface.Source.Length ||
                    fittedFallback.Proxy.Length != _bind.Nodes.Length)
                    throw new InvalidOperationException("The cloth handoff requires the paired live fallback endpoint.");
                closing = closing with { Fallback = fittedFallback.Vertices, FallbackProxy = fittedFallback.Proxy };
            }
            double elapsed = ClothCostRecipe.ClothClockSeconds(sourceFrame, _schedule.RateHz);
            int target = (int)Math.Floor(elapsed * WearableClothSession.TickHz + 1e-9);
            int steps = target - _tick;
            if (handoff && steps != 0)
                throw new InvalidOperationException("The fallback handoff must use the previous pose and material tick.");
            for (int i = 0; i < steps; i++)
            {
                double elapsedTick = (_tick + i + 1) / (double)WearableClothSession.TickHz;
                double poseTime = Math.Max(0, elapsedTick - _schedule.HoldFrames / (double)_schedule.RateHz);
                _ticks[i] = ToInput(PoseAt(_fixture, poseTime), frame.Owner, _tickInputs[i],
                    (float)Math.Clamp(1 - (elapsed - elapsedTick) * _schedule.RateHz, 0, 1));
            }
            _tick = target;
            ulong before = _world.CompletedTick;
            bool submitted = !handoff || fittedFallback.ReferenceCertified;
            bool advancedFrame = elapsed != 0 && submitted;
            WearableClothStatus status = advancedFrame
                ? session.Advance(new(elapsed, _ticks.AsMemory(0, steps), closing, frame.Weight))
                : session.Surface.Status;
            int advanced = checked((int)(_world.CompletedTick - before));
            if (advanced > 0)
                _tickInputs[advanced - 1].CopyTo(_lastFixedInput);

            var surface = session.Surface;
            var vertices = surface.Current.Span;
            if (surface.Generation == 0 || vertices.Length != _fixture.Surface.Source.Length)
                throw new InvalidOperationException("The spike did not publish the frozen detailed cape.");

            RecordFailure(frame.Frame, status);
            int packed = _wearer.Draw(surface.Current, session.CurrentMaterial);
            return new(vertices.Length, _bind.VisibleFaces.Length, advanced, surface.Generation,
                status.Reason == WearableClothRefusal.None ? null : status.Reason,
                advancedFrame ? session.LastFixedOutcome : null,
                advancedFrame ? session.LastPresentationOutcome : null, replacement,
                openingGeneration, openingDisplay, packed, advancedFrame ? session.LastRefusedPrediction : null,
                handoff ? fittedFallback.ReferenceCertified : null,
                fittedFallback.Vertices, surface.Current, closing.Supports.Length, _firstRefusedFrame, packed, _firstRefusal);
        }

        private void RecordFailure(int frame, WearableClothStatus status)
        {
            if (status.Reason != WearableClothRefusal.None && _firstRefusal is null)
            {
                _firstRefusedFrame = frame;
                _firstRefusal = status;
            }
        }

        private ulong Install(ClothCapsule capsule, int owner, ulong id) => _world.InstallClothSupport(
            new CapsuleShape(capsule.Radius, Vector3.Distance(capsule.A, capsule.B)),
            Translate(CapeFixtureBinding.RigidPose(capsule), owner), id, .5f);

        private WearableClothPose ToInput(ClothPose pose, int owner, PoseBuffers buffers, float fraction = 1)
        {
            var chest = pose.Chest * pose.Wearer * Matrix4x4.CreateTranslation(owner * 2, 0, 0);
            for (int i = 0; i < buffers.Skin.Length; i++)
                buffers.Skin[i] = Vector3.Transform(_fixture.Patch.Fitted[i], chest);
            for (int i = 0; i < buffers.Fallback.Length; i++)
                buffers.Fallback[i] = Vector3.Transform(_fixture.Surface.Source[i], chest);
            if (_supports is not null)
            {
                _supports.PoseSupports(_world, buffers.Supports, fraction);
                return buffers.Input(_epoch);
            }
            buffers.Supports[0] = _world.ClothSupportAt(_lip, Translate(CapeFixtureBinding.RigidPose(pose.Lip), owner));
            buffers.Supports[1] = _world.ClothSupportAt(_recess, Translate(CapeFixtureBinding.RigidPose(pose.Recess), owner));
            return buffers.Input(_epoch);
        }

        private sealed class PoseBuffers(ClothFixtureCase fixture, int count)
        {
            internal Vector3[] Skin { get; } = new Vector3[fixture.Patch.Fitted.Length];
            internal Vector3[] Fallback { get; } = new Vector3[fixture.Surface.Source.Length];
            internal WearableClothSupport[] Supports { get; } = new WearableClothSupport[count];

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
