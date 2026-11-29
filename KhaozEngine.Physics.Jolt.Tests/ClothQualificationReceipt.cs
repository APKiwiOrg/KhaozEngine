using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics.Jolt;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Physics.Jolt;

internal sealed class ClothQualificationReceipt(bool flat, bool batch) : IWearableClothEvidence
{
    private readonly List<ClothQualificationCapture> _captures = new(3);
    private readonly List<GateWindow> _gateWindows = [];
    internal void CaptureGate(string gate, in ClothSample sample, int tick, WearableClothSession session)
    {
        _gateWindows.Add(new(gate, sample.Time, tick, session.NativeContactEvidence.ToArray(),
            session.CurrentMaterial.ToArray(), session.Surface.Current.ToArray(), session.CaptureWitnesses(), sample.Closing));
    }

    private sealed record GateWindow(string Gate, double PresentationTime, int MaterialTick,
        khaoz_cloth_vertex[] MaterialAndContacts, Vector3[] Candidate, Vector3[] Presented, ClothContactFit.Witness[] FaceWitnesses, ClothPose Pose);
    private bool _capturedCorrection;
    private bool _capturedRefusal;

    internal ClothQualificationRefusal? FirstRefusal { get; private set; }
    internal ClothScore? Score { get; set; }
    internal int PeakBroadVisits { get; private set; }
    internal int PeakNarrowCandidates { get; private set; }
    internal int RefusedSamples { get; private set; }
    internal int RecoveredSamples { get; private set; }
    internal bool Passed => FirstRefusal is null && Score is { Passed: true };

    internal void Observe(double time, in WearableClothStatus status)
    {
        if (status.Reason != WearableClothRefusal.None)
            RefusedSamples++;
        if (status.Recovered)
            RecoveredSamples++;
        PeakBroadVisits = Math.Max(PeakBroadVisits, status.BroadVisits);
        PeakNarrowCandidates = Math.Max(PeakNarrowCandidates, status.NarrowCandidates);
        if (status.Reason != WearableClothRefusal.None || status.Recovered)
            FirstRefusal ??= new(time, status);
    }

    public void Record(in WearableClothFrame frame, in WearableClothStatus raw,
        in WearableClothStatus result, ReadOnlySpan<khaoz_cloth_vertex> native,
        ReadOnlySpan<Vector3> candidate,
        ReadOnlySpan<Vector3> attemptedMaterial, ReadOnlySpan<Vector3> rawVisible, ReadOnlySpan<Vector3> visible)
    {
        bool refused = result.Reason != WearableClothRefusal.None;
        if (refused ? _capturedRefusal : _capturedCorrection)
            return;
        if (refused)
            _capturedRefusal = true;
        else
            _capturedCorrection = true;

        _captures.Add(new(frame.Time, raw, result, native.ToArray(), candidate.ToArray(),
            attemptedMaterial.ToArray(), rawVisible.ToArray(), visible.ToArray(), frame.Pose.Supports.ToArray().SelectSupportPoses()));
    }

    internal void Write(ITestOutputHelper output)
    {
        output.WriteLine($"Qualified={Passed}. First refusal={FirstRefusal}. Frozen score={Score}.");
        foreach (var capture in _captures)
            output.WriteLine($"Tick {capture.Result.Tick}, t={capture.Time:R}, prior={capture.Raw}, after={capture.Result}.");
        if (Environment.GetEnvironmentVariable("KE_JOLT_CLOTH_RECEIPT") is not { Length: > 0 } directory)
            return;

        string file = $"cloth-{(flat ? "flat" : "raised")}-{(batch ? "batch" : "direct")}.json";
        Directory.CreateDirectory(directory);
        var result = new
        {
            Flat = flat, Batch = batch, Qualified = Passed, FirstRefusal, Score, PeakBroadVisits, PeakNarrowCandidates,
            RefusedSamples, RecoveredSamples, Captures = _captures, GateWindows = _gateWindows,
        };
        var options = new JsonSerializerOptions
        {
            IncludeFields = true,
            WriteIndented = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        };
        File.WriteAllText(Path.Combine(directory, file), JsonSerializer.Serialize(result, options));
    }

    public void RecordBind(in WearableClothPose pose, in WearableClothStatus raw, in WearableClothStatus result,
        ReadOnlySpan<Vector3> fitted, ReadOnlySpan<Vector3> seed, ReadOnlySpan<Vector3> rawVisible, ReadOnlySpan<Vector3> visible)
    {
        if (raw.Reason == WearableClothRefusal.None)
            return;

        var source = new khaoz_cloth_vertex[fitted.Length];
        for (int i = 0; i < source.Length; i++)
        {
            source[i].current = PhysicsBatch.Vector(fitted[i]);
            source[i].contact.before_friction = source[i].current;
        }
        _captures.Add(new(0, raw, result, source, seed.ToArray(), seed.ToArray(), rawVisible.ToArray(), visible.ToArray(), pose.Supports.ToArray().SelectSupportPoses()));
    }
}

internal readonly record struct ClothQualificationRefusal(double Time, WearableClothStatus Status);
internal sealed record ClothQualificationCapture(double Time, WearableClothStatus Raw, WearableClothStatus Result,
    khaoz_cloth_vertex[] NativeMaterialAndContacts, Vector3[] CandidateMaterial, Vector3[] AttemptedMaterial, Vector3[] RawVisible, Vector3[] ReturnedVisible,
    ClothQualificationSupport[] Supports);
internal readonly record struct ClothQualificationSupport(ulong Body, Vector3 Position, Quaternion Rotation,
    Vector3 Size, float Radius);

internal static class ClothQualificationSupportRecords
{
    internal static ClothQualificationSupport[] SelectSupportPoses(this WearableClothSupport[] supports) =>
        Array.ConvertAll(supports, static support =>
            new ClothQualificationSupport(support.Body, support.Pose.Position, support.Pose.Orientation,
                support.Extents, support.Radius));
}
