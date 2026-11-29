using System;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using KhaozEngine.Attachments;
using KhaozEngine.Attachments.Render3D;
using KhaozEngine.Tests.Attachments;

namespace KhaozEngine.Tests.Render3D;

public sealed class ClothReferenceExport
{
    private const double DrivingStart = 4;
    private const double MeasurementStart = 8;
    private const double WithdrawalStart = 16;
    private const int DisplayHz = 60;
    private const int StepHz = 120;

    [Xunit.Fact]
    public void ExportSyntheticCloth()
    {
        string? output = Environment.GetEnvironmentVariable("KE_JOLT_CLOTH_EXPORT");
        if (output is null) throw new InvalidOperationException("Set the export directory in the archive shim.");
        bool sparse = Environment.GetEnvironmentVariable("KE_JOLT_CLOTH_SPARSE") == "1";
        foreach (bool flat in new[] { true, false })
            ExportCase(output, flat, sparse);
    }

    private static void ExportCase(string output, bool flat, bool sparse)
    {
        var cut = new HangingPanelCut();
        var fixture = new ClothDrapeFixture();
        HangingPanelPose neutral = Pose(0, false, flat);
#if CLOTH_MEASURED_REVISION
        using var direct = new HangingPanelDrawRig(cut, neutral, fixture, useMaterialMapping: true);
        using var batch = new HangingPanelDrawRig(cut, neutral, fixture, useMaterialMapping: true);
#else
        using var direct = new HangingPanelDrawRig(cut, neutral, fixture, useMaterialMapping: true, reuseMaterialFactor: sparse);
        using var batch = new HangingPanelDrawRig(cut, neutral, fixture, useMaterialMapping: true, reuseMaterialFactor: sparse);
#endif
        using (var fallback = new HangingPanelDrawRig(cut, neutral))
        {
            direct.VerifyOriginalFallback(fallback, neutral);
            batch.VerifyOriginalFallback(fallback, neutral);
        }

        string name = flat ? "flat" : "raised";
        using var input = new BinaryWriter(File.Create(Path.Combine(output, name + ".input")));
        using var trace = new BinaryWriter(File.Create(Path.Combine(output, name + ".trace")));
        direct.ExportGarment(input, cut, fixture);
        WriteMotion(input, flat);

        double prior = 0;
        double? deadline = null;
        int samples = 0, measured = 0, deadlines = 0;
        long countOffset = input.BaseStream.Position;
        input.Write(0);
        for (int frame = 0; frame <= 20 * DisplayHz; frame++)
        {
            double time = frame / (double)DisplayHz;
            bool released = time > WithdrawalStart;
            if (flat && !released && time >= MeasurementStart)
            {
                double before = (frame - 1) / (double)DisplayHz - DrivingStart;
                double now = time - DrivingStart;
                if (!Eligible(before) && Eligible(now))
                {
                    double entry = FlatLipReentry.FindEntry(Eligible, before, now);
                    deadline = Math.BitDecrement(DrivingStart + entry + FlatLipReentry.RecoveryWindowSeconds);
                }
                if (deadline is double probe && probe <= time)
                {
                    Present(probe, released, deadlineSample: true);
                    deadline = null;
                    deadlines++;
                }
            }
            Present(time, released, deadlineSample: false);
        }
        input.BaseStream.Position = countOffset;
        input.Write(samples);

        if (measured != (flat ? 723 : 721) || deadlines != (flat ? 2 : 0))
            throw new InvalidDataException("The pinned schedule did not reproduce its observed frames.");

        File.WriteAllText(Path.Combine(output, name + ".identity"), JsonSerializer.Serialize(new {
            mesh = direct.GarmentMeshDigest, definition = direct.GarmentDefinitionDigest, measured, deadlines,
        }));

        void Present(double time, bool released, bool deadlineSample)
        {
            HangingPanelPose pose = Pose(time, released, flat);
            float elapsed = (float)(time - prior);
            var panel = direct.PresentCloth(pose, elapsed, batch: false);
            var batched = batch.PresentCloth(pose, elapsed, batch: true);
            if (!panel.Vertices.SequenceEqual(batched.Vertices) ||
                !direct.CurrentClothPose || !batch.CurrentClothPose || direct.CurrentClothStatus != batch.CurrentClothStatus)
                throw new InvalidDataException($"Direct and mixed-batch display differ at {time:R}.");
            WriteSample(input, time, time >= MeasurementStart, released, deadlineSample, prior, flat);
            prior = time;
            samples++;
            if (time < MeasurementStart) return;
            measured++;
            WornClothStatus status = direct.CurrentClothStatus;
            trace.Write(status.Fallback != WornClothFallback.None);
            trace.Write(status.Solve.Recovered);
            trace.Write(status.DisplayWork.BroadPhaseVisits);
            trace.Write(status.DisplayWork.NarrowPhaseCandidates);
            foreach (Vector3 vertex in panel.Vertices) Write(trace, vertex);
        }
    }

    private static void WriteMotion(BinaryWriter writer, bool flat)
    {
        writer.Write(DrivingStart);
        writer.Write(MeasurementStart);
        writer.Write(WithdrawalStart);
        writer.Write(HangingPanelFixture.CycleSeconds);
        writer.Write(HangingPanelFixture.HalfThickness);
        Write(writer, HangingPanelFixture.Seam);
        Write(writer, HangingPanelFixture.ChestPivot);
        Write(writer, HangingPanelFixture.RecessCenter);
        writer.Write(StepHz);
        writer.Write(20 * StepHz + 1);
        for (int tick = 0; tick <= 20 * StepHz; tick++)
        {
            double time = tick / (double)StepHz;
            WritePose(writer, Pose(time, time > WithdrawalStart, flat));
        }
    }

    private static void WriteSample(BinaryWriter writer, double time, bool measured, bool released, bool deadline,
        double prior, bool flat)
    {
        writer.Write(time);
        writer.Write((byte)((measured ? 1 : 0) | (released ? 2 : 0) | (deadline ? 4 : 0)));
        WritePose(writer, Pose(prior, prior > WithdrawalStart, flat));
        WritePose(writer, Pose(time, released, flat));
    }

    private static void WritePose(BinaryWriter writer, in HangingPanelPose pose)
    {
        writer.Write(pose.PhaseSeconds);
        Write(writer, pose.Chest);
        Write(writer, pose.Support);
        Write(writer, pose.Wearer);
        Write(writer, pose.MarkerInModel);
        Write(writer, pose.LipInWorld);
        Write(writer, pose.RecessInWorld);
    }

    private static HangingPanelPose Pose(double time, bool released, bool flat)
    {
        HangingPanelPose pose = HangingPanelFixture.PoseAt(released ? 0 : Math.Max(0, time - DrivingStart));
        if (flat) pose = pose.WithFlatLip();
        return released ? pose.WithWithdrawal() : pose;
    }

    private static bool Eligible(double driven)
    {
        var pose = HangingPanelFixture.PoseAt(driven).WithFlatLip();
        Vector3 pin = Vector3.Transform(HangingPanelFixture.Seam, pose.Chest * pose.Wearer);
        return PanelDrape.TryTangent(pin, pose.Support.Translation,
            HangingPanelFixture.LipRadius + HangingPanelFixture.HalfThickness, out _);
    }

    internal static void Write(BinaryWriter writer, Vector3 value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }

    private static void Write(BinaryWriter writer, Matrix4x4 m)
    {
        writer.Write(m.M11); writer.Write(m.M12); writer.Write(m.M13); writer.Write(m.M14);
        writer.Write(m.M21); writer.Write(m.M22); writer.Write(m.M23); writer.Write(m.M24);
        writer.Write(m.M31); writer.Write(m.M32); writer.Write(m.M33); writer.Write(m.M34);
        writer.Write(m.M41); writer.Write(m.M42); writer.Write(m.M43); writer.Write(m.M44);
    }

    private static void Write(BinaryWriter writer, PanelCapsule value)
    {
        Write(writer, value.Start);
        Write(writer, value.End);
        writer.Write(value.Radius);
    }

    internal static void Write(BinaryWriter writer, PanelMaterialPoint point)
    {
        writer.Write(point.Lining);
        writer.Write(point.Outer);
    }
}

internal sealed partial class HangingPanelDrawRig
{
    internal void ExportGarment(BinaryWriter writer, HangingPanelCut cut, ClothDrapeFixture fixture)
    {
        BoundClothSurface surface = outfit.ClothSurface(garmentIndex, 1)!;
        BoundClothMaterial view = surface.Materials[0];
        var rigged = fixture.Rig;
        var m = rigged.Material;
        foreach (float value in new[] { m.Density, m.WarpStiffness, m.WeftStiffness, m.ShearStiffness, m.BendModulus,
            m.DampingSeconds, m.HalfThickness, m.StaticFriction, m.KineticFriction, m.NormalAirDrag })
            writer.Write(value);
        writer.Write(rigged.RestPositions.Length);
        for (int i = 0; i < rigged.RestPositions.Length; i++)
        {
            ClothReferenceExport.Write(writer, rigged.RestPositions[i]);
            ClothReferenceExport.Write(writer, surface.FittedNodes[i]);
            writer.Write(rigged.MaterialCoordinates[i].X);
            writer.Write(rigged.MaterialCoordinates[i].Y);
        }
        writer.Write(rigged.Triangles.Length);
        foreach (ClothTriangle triangle in rigged.Triangles)
        {
            writer.Write(triangle.A);
            writer.Write(triangle.B);
            writer.Write(triangle.C);
        }
        writer.Write(surface.Description.Pins.Length);
        foreach (var pin in surface.Description.Pins)
        {
            writer.Write(pin.Node);
            WritePoint(writer, pin.Point);
        }
        foreach (var point in surface.Description.Fallback)
            WritePoint(writer, point);

        writer.Write(view.Vertices.Length);
        foreach (var vertex in garment.SourceMesh.Vertices)
            ClothReferenceExport.Write(writer, vertex.Position);
        writer.Write(cut.Rest.Length);
        foreach (var vertex in cut.Rest)
            ClothReferenceExport.Write(writer, vertex);
        writer.Write(shownFaces!.Length);
        foreach (PanelTriangle face in shownFaces)
        {
            writer.Write(face.A);
            writer.Write(face.B);
            writer.Write(face.C);
            writer.Write((byte)face.Face);
        }

        writer.Write(view.Embeddings.Length);
        foreach (var entry in view.Embeddings)
        {
            writer.Write(entry.VertexIndex);
            writer.Write(entry.Triangle);
            ClothReferenceExport.Write(writer, entry.Barycentric);
            writer.Write(entry.SignedOffset);
            ClothReferenceExport.Write(writer, entry.FittedOffset);
        }
        writer.Write(view.MaterialEmbeddings.Length);
        foreach (var entry in view.MaterialEmbeddings)
        {
            writer.Write(entry.VertexIndex);
            writer.Write(entry.Triangle);
            ClothReferenceExport.Write(writer, entry.Barycentric);
            writer.Write(entry.SignedOffset);
        }

        writer.Write(cut.MaterialTriangles.Length);
        foreach (var face in cut.MaterialTriangles)
        {
            ClothReferenceExport.Write(writer, face.A);
            ClothReferenceExport.Write(writer, face.B);
            ClothReferenceExport.Write(writer, face.C);
        }
        PanelProbes probes = cut.Probes;
        foreach (var point in new[] { probes.LeftSeam, probes.Clasp, probes.RightSeam, probes.Bridge, probes.HemQuarter, probes.Hem })
            ClothReferenceExport.Write(writer, point);
        writer.Write(probes.MarkedPatch);
        writer.Write(probes.Centerline.Length);
        foreach (var point in probes.Centerline)
        {
            writer.Write(point.Length);
            ClothReferenceExport.Write(writer, point.Point);
        }
        WriteAsset(writer, "hanging-cloth-panel.glb", GarmentMeshDigest);
        WriteAsset(writer, "hanging-cloth-panel.kecs");
        WriteAsset(writer, "hanging-cloth-panel.json", GarmentDefinitionDigest);

        static void WritePoint(BinaryWriter writer, ClothSourcePoint point)
        {
            writer.Write(point.Mesh);
            writer.Write(point.Primitive);
            writer.Write(point.Element);
            writer.Write(point.Barycentric.HasValue);
            if (point.Barycentric is Vector3 barycentric)
                ClothReferenceExport.Write(writer, barycentric);
            writer.Write(point.SignedOffset);
        }

        void WriteAsset(BinaryWriter writer, string key, string? expected = null)
        {
            byte[] data = rig.Source.Bytes[key];
            string sha = Convert.ToHexStringLower(SHA256.HashData(data));
            if (expected is not null && sha != expected)
                throw new InvalidDataException($"The generated {key} does not match its fixture digest.");
            writer.Write(sha);
            writer.Write(data.Length);
            writer.Write(data);
        }
    }
}
