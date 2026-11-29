using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;

namespace KhaozEngine.Tests.Physics.Jolt;

internal sealed record ClothFixtureCase(bool Flat, string MeshSha256, string DefinitionSha256,
    ClothPatch Patch, ClothSurface Surface, ClothMotion Motion, ClothSample[] Samples, ClothBounds Bounds,
    ClothReference Direct, ClothReference Sparse)
{
    internal IReadOnlyList<ClothControl> Controls => Flat ? ClothControl.Flat : ClothControl.Raised;
}

internal sealed record ClothPatch(float Density, float WarpStiffness, float WeftStiffness, float ShearStiffness,
    float BendModulus, float Damping, float HalfThickness, float StaticFriction, float KineticFriction, float AirDrag,
    Vector3[] Rest, Vector3[] Fitted, Vector2[] MaterialCoordinates, ClothTriangle[] Faces, ClothPin[] Pins,
    ClothSourcePoint[] Fallback);

internal sealed record ClothSurface(Vector3[] Source, Vector3[] Pattern, ClothTriangle[] Faces,
    ClothEmbedding[] Fit, ClothEmbedding[] Material, ClothMaterialTriangle[] MaterialTriangles,
    ClothProbes Probes, byte[] Mesh, byte[] Sidecar, byte[] Definition);

internal readonly record struct ClothPin(int Node, ClothSourcePoint Source);
internal readonly record struct ClothSourcePoint(int Mesh, int Primitive, int Element, Vector3? Weights, float Offset);
internal readonly record struct ClothEmbedding(int Vertex, int Triangle, Vector3 Weights, float Offset, Vector3 FittedOffset);
internal enum ClothFace : byte { Lining, Outer, Rim }
internal readonly record struct ClothTriangle(int A, int B, int C, ClothFace Face = ClothFace.Lining);
internal readonly record struct ClothPoint(int Lining, int Outer)
{
    internal Vector3 Read(ReadOnlySpan<Vector3> positions) => (positions[Lining] + positions[Outer]) * .5f;
}
internal readonly record struct ClothMaterialTriangle(ClothPoint A, ClothPoint B, ClothPoint C);
internal readonly record struct ClothCenterlinePoint(float Length, ClothPoint Point);
internal sealed record ClothProbes(ClothPoint LeftSeam, ClothPoint Clasp, ClothPoint RightSeam,
    ClothPoint Bridge, ClothPoint Quarter, ClothPoint Hem, int MarkedPatch, ClothCenterlinePoint[] Centerline);

internal sealed record ClothMotion(double DrivingStart, double MeasurementStart, double WithdrawalStart,
    double Cycle, float HalfThickness, Vector3 Seam, Vector3 Pivot, Vector3 RecessCenter, int StepHz,
    ClothPose[] Ticks);
internal readonly record struct ClothPose(double Phase, Matrix4x4 Chest, Matrix4x4 Support, Matrix4x4 Wearer,
    Vector3 Marker, ClothCapsule Lip, ClothCapsule Recess);
internal readonly record struct ClothCapsule(Vector3 A, Vector3 B, float Radius);
internal readonly record struct ClothSample(double Time, bool Measured, bool Released, bool Deadline,
    ClothPose Opening, ClothPose Closing);
internal sealed record ClothReference(string ManifestTraceSha256, string ExportedTraceSha256, ClothFrame[] Frames);
internal readonly record struct ClothFrame(double Time, ReadOnlyMemory<Vector3> Visible, bool Refused = false,
    bool Recovered = false, int BroadVisits = 0, int NarrowCandidates = 0);

internal sealed record ClothBounds(float Bearing, double ReentryWindow, float Strain, float Seam, float Handoff,
    float HemAngle, float Bridge, float Tangent, double WithdrawalTime, float Plumb, int BroadVisits,
    int NarrowCandidates, int Crossings, int Contained, int Refusals, int Recoveries)
{
    internal const float Clearance = .00025f;
    internal const float ReleaseGap = .040f;
}

internal static class ClothFixturePacket
{
    private const string Schema = "khaozengine.jolt.cloth-fixture.v1";
    private const int PacketLimit = 48 * 1024 * 1024;
    private const int NodeLimit = 128;
    private const int VertexLimit = 4096;
    private const int FaceLimit = 8192;
    private const int SampleLimit = 4096;

    internal static IReadOnlyList<ClothFixtureCase> Read(Stream packet, Stream reference)
    {
        try
        {
            using JsonDocument manifest = JsonDocument.Parse(reference);
            JsonElement root = manifest.RootElement;
            Require(root.GetProperty("schema").GetString() == Schema, "Unknown cloth reference schema.");
            VerifySources(root);
            byte[] inputBytes = ReadBounded(packet, PacketLimit);
            VerifyHash(inputBytes, root.GetProperty("portableInputSha256"));
            using var reader = new BinaryReader(new MemoryStream(inputBytes, writable: false));
            Require(reader.ReadBytes(8).AsSpan().SequenceEqual("KECLTH01"u8), "Unknown cloth input schema.");
            JsonElement geometry = root.GetProperty("geometryFixture");
            ClothBounds bounds = ReadBounds(root.GetProperty("gates"));
            ClothFixtureCase flat = ReadCase(reader, root, geometry, bounds, "flat");
            ClothFixtureCase raised = ReadCase(reader, root, geometry, bounds, "raised");
            AtEnd(reader);
            return System.Array.AsReadOnly(new[] { flat, raised });
        }
        catch (Exception error) when (error is EndOfStreamException or JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            throw new InvalidDataException("Malformed cloth fixture packet or reference.", error);
        }
    }

    private static ClothFixtureCase ReadCase(BinaryReader packet, JsonElement root, JsonElement geometry,
        ClothBounds bounds, string name)
    {
        bool flat = name == "flat";
        string mesh = Digest(geometry.GetProperty("garmentMeshSha256"));
        string definition = Digest(geometry.GetProperty("garmentDefinitionSha256"));
        JsonElement observations = root.GetProperty("referenceObservations").GetProperty(name);
        JsonElement hashes = root.GetProperty("exportedTraces").GetProperty(name);
        byte[] input = Block(packet, PacketLimit);
        VerifyHash(input, hashes.GetProperty("inputSha256"));
        using var reader = new BinaryReader(new MemoryStream(input, writable: false));
        float[] knobs = Enumerable.Range(0, 10).Select(_ => Float(reader)).ToArray();
        int nodes = Count(reader, NodeLimit);
        var rest = new Vector3[nodes];
        var fitted = new Vector3[nodes];
        var material = new Vector2[nodes];
        for (int i = 0; i < nodes; i++)
        {
            rest[i] = Vector(reader);
            fitted[i] = Vector(reader);
            material[i] = new(Float(reader), Float(reader));
        }

        ClothTriangle[] faces = Triangles(reader, nodes, withLabels: false);
        ClothPin[] pins = Array(reader, nodes, () => new ClothPin(Index(reader, nodes), SourcePoint(reader)));
        var fallback = new ClothSourcePoint[nodes];
        for (int i = 0; i < nodes; i++) fallback[i] = SourcePoint(reader);
        var patch = new ClothPatch(knobs[0], knobs[1], knobs[2], knobs[3], knobs[4], knobs[5], knobs[6], knobs[7],
            knobs[8], knobs[9], rest, fitted, material, faces, pins, fallback);

        ClothSurface surface = ReadSurface(reader, mesh, definition, faces.Length);
        Require(nodes == geometry.GetProperty("proxyNodes").GetInt32() &&
            faces.Length == geometry.GetProperty("proxyFaces").GetInt32() &&
            surface.Source.Length == geometry.GetProperty("detailedVerticesPerFrame").GetInt32() &&
            surface.Faces.Length == geometry.GetProperty("visibleGarmentFaces").GetInt32(),
            "Cloth packet topology differs from the reference manifest.");
        ClothMotion motion = ReadMotion(reader, root.GetProperty("units").GetProperty("simulationRateHz").GetInt32());
        ClothSample[] samples = ReadSamples(reader, motion);
        AtEnd(reader);
        double[] measuredTimes = samples.Where(sample => sample.Measured).Select(sample => sample.Time).ToArray();
        Require(measuredTimes.Length == observations.GetProperty("measuredFrames").GetInt32() &&
            samples.Count(sample => sample.Deadline) == (flat ? 2 : 0),
            "The cloth schedule omits reference observations.");
        ClothReference direct = ReadFrames(packet, observations.GetProperty("managedReferenceTraceSha256"),
            hashes.GetProperty("directSha256"), measuredTimes, surface.Source.Length);
        ClothReference sparse = ReadFrames(packet, observations.GetProperty("managedSparseTraceSha256"),
            hashes.GetProperty("sparseSha256"), measuredTimes, surface.Source.Length);
        return new(flat, mesh, definition, patch, surface, motion, samples, bounds, direct, sparse);
    }

    private static ClothSurface ReadSurface(BinaryReader reader, string meshDigest, string definitionDigest, int patchFaces)
    {
        Vector3[] source = Array(reader, VertexLimit, () => Vector(reader));
        Vector3[] pattern = Array(reader, source.Length, () => Vector(reader));
        ClothTriangle[] faces = Triangles(reader, pattern.Length, withLabels: true);
        ClothEmbedding[] fit = Array(reader, source.Length, () => Embedding(reader, source.Length, patchFaces, fitted: true));
        ClothEmbedding[] material = Array(reader, source.Length, () => Embedding(reader, source.Length, patchFaces, fitted: false));
        Require(fit.Length == material.Length && fit.Select(entry => entry.Vertex).SequenceEqual(material.Select(entry => entry.Vertex)),
            "Cloth registrations use different source ordinals.");

        ClothPoint Point() => new(Index(reader, pattern.Length), Index(reader, pattern.Length));
        var triangles = Array(reader, faces.Length, () => new ClothMaterialTriangle(Point(), Point(), Point()));
        var probes = new ClothProbes(Point(), Point(), Point(), Point(), Point(), Point(), Index(reader, pattern.Length),
            Array(reader, pattern.Length, () => new ClothCenterlinePoint(Float(reader), Point())));
        byte[] mesh = Asset(reader, meshDigest);
        byte[] sidecar = Asset(reader);
        byte[] definition = Asset(reader, definitionDigest);
        return new(source, pattern, faces, fit, material, triangles, probes, mesh, sidecar, definition);
    }

    private static ClothMotion ReadMotion(BinaryReader reader, int expectedRate)
    {
        double driving = Time(reader);
        double measuring = Time(reader);
        double withdrawal = Time(reader);
        double cycle = Time(reader);
        float halfThickness = Float(reader);
        Vector3 seam = Vector(reader), pivot = Vector(reader), recess = Vector(reader);
        int stepHz = reader.ReadInt32();
        Require(stepHz == expectedRate && stepHz == 120 && cycle > 0 && halfThickness > 0 &&
            driving < measuring && measuring < withdrawal, "Invalid cloth clock or thickness.");
        return new(driving, measuring, withdrawal, cycle, halfThickness, seam, pivot, recess, stepHz,
            Array(reader, SampleLimit, () => Pose(reader)));
    }

    private static ClothSample[] ReadSamples(BinaryReader reader, ClothMotion motion)
    {
        double prior = -1;
        return Array(reader, SampleLimit, () =>
        {
            double time = Time(reader);
            byte flags = reader.ReadByte();
            bool measured = (flags & 1) != 0, released = (flags & 2) != 0, deadline = (flags & 4) != 0;
            Require(time > prior && flags < 8 && measured == (time >= motion.MeasurementStart) &&
                released == (time > motion.WithdrawalStart) && (!deadline || measured && !released),
                "Invalid cloth sample schedule.");
            prior = time;
            return new ClothSample(time, measured, released, deadline, Pose(reader), Pose(reader));
        });
    }

    private static ClothReference ReadFrames(BinaryReader packet, JsonElement historical, JsonElement hash,
        double[] times, int vertices)
    {
        byte[] packed = Block(packet, PacketLimit);
        using var gzip = new GZipStream(new MemoryStream(packed, writable: false), CompressionMode.Decompress);
        int size = checked(times.Length * (10 + vertices * 12));
        byte[] encoded = ReadBounded(gzip, size);
        Require(encoded.Length == size, "The cloth trace has a wrong frame size or count.");
        byte[] bytes = DecodeTrace(encoded, times.Length, vertices * 3);
        VerifyHash(bytes, hash);
        using var reader = new BinaryReader(new MemoryStream(bytes, writable: false));
        var frames = new ClothFrame[times.Length];
        for (int i = 0; i < times.Length; i++)
        {
            bool refused = reader.ReadBoolean();
            bool recovered = reader.ReadBoolean();
            int broad = reader.ReadInt32(), narrow = reader.ReadInt32();
            var visible = new Vector3[vertices];
            for (int j = 0; j < vertices; j++) visible[j] = Vector(reader);
            frames[i] = new(times[i], visible, refused, recovered, broad, narrow);
        }
        return new(Digest(historical), Digest(hash), frames);
    }

    private static byte[] DecodeTrace(byte[] encoded, int frames, int coordinates)
    {
        const int header = 10;
        int planeSize = frames * coordinates;
        int stride = header + coordinates * sizeof(uint);
        ReadOnlySpan<byte> data = encoded.AsSpan(frames * header);
        var decoded = new byte[encoded.Length];
        var previous = new uint[coordinates];

        for (int frame = 0; frame < frames; frame++)
        {
            Span<byte> row = decoded.AsSpan(frame * stride, stride);
            encoded.AsSpan(frame * header, header).CopyTo(row);
            for (int coordinate = 0; coordinate < coordinates; coordinate++)
            {
                int offset = frame * coordinates + coordinate;
                uint delta = data[offset] | (uint)data[planeSize + offset] << 8 |
                    (uint)data[2 * planeSize + offset] << 16 | (uint)data[3 * planeSize + offset] << 24;
                previous[coordinate] = unchecked(previous[coordinate] + delta);
                BinaryPrimitives.WriteUInt32LittleEndian(row[(header + coordinate * sizeof(uint))..], previous[coordinate]);
            }
        }

        return decoded;
    }

    private static ClothBounds ReadBounds(JsonElement gates)
    {
        float Millimetres(string key) => (float)(gates.GetProperty(key).GetDouble() / 1000);
        int Limit(string key) => gates.GetProperty(key).GetInt32();
        return new(Millimetres("loadedBearingMm"), gates.GetProperty("closingFlatReentryAfterGenuineUnloadMs").GetDouble() / 1000,
            (float)(gates.GetProperty("maxTensileStrainPercent").GetDouble() / 100), Millimetres("maxFixedSeamErrorMm"),
            Millimetres("maxHandoffEndpointErrorMm"), gates.GetProperty("maxLowerHemAngleDegrees").GetSingle(),
            Millimetres("minimumLumbarBridgeMm"), Millimetres("maxTangentErrorMm"),
            gates.GetProperty("bareHemAfterWithdrawalSeconds").GetDouble(), Millimetres("maxBareHemErrorMm"),
            Limit("maxContactBroadVisits"), Limit("maxContactNarrowCandidates"), Limit("requiredCrossings"),
            Limit("requiredContainedTriangles"), Limit("nominalRefusals"), Limit("nominalRecoveries"));
    }

    private static void VerifySources(JsonElement root)
    {
        string oracle = GitIdentity(root.GetProperty("managedOracleCommit"));
        string measured = GitIdentity(root.GetProperty("measuredReferenceCommit"));
        JsonElement receipt = root.GetProperty("sourceReceipt");
        Require(receipt.TryGetProperty(measured, out _), "Missing measured source receipt.");
        JsonElement oracleReceipt = receipt.GetProperty(oracle);
        foreach (JsonProperty fixture in root.GetProperty("fixtureSource").EnumerateObject())
        {
            JsonElement row = oracleReceipt.GetProperty(fixture.Name);
            Require(GitIdentity(row.GetProperty("blob")) == GitIdentity(fixture.Value), "Oracle fixture blob differs from manifest.");
            _ = Digest(row.GetProperty("sha256"));
        }
    }

    private static byte[] Asset(BinaryReader reader, string? expected = null)
    {
        string hash = reader.ReadString();
        byte[] data = Block(reader, 4 * 1024 * 1024);
        Require(Sha256(data) == hash && (expected is null || hash == expected), "Cloth asset digest mismatch.");
        return data;
    }

    private static ClothEmbedding Embedding(BinaryReader reader, int vertices, int faces, bool fitted) =>
        new(Index(reader, vertices), Index(reader, faces), Vector(reader), Float(reader), fitted ? Vector(reader) : default);

    private static ClothSourcePoint SourcePoint(BinaryReader reader) =>
        new(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadBoolean() ? Vector(reader) : null, Float(reader));

    private static ClothTriangle[] Triangles(BinaryReader reader, int vertices, bool withLabels) =>
        Array(reader, FaceLimit, () =>
        {
            int a = Index(reader, vertices), b = Index(reader, vertices), c = Index(reader, vertices);
            var face = withLabels ? (ClothFace)reader.ReadByte() : ClothFace.Lining;
            Require(a != b && b != c && c != a && face <= ClothFace.Rim, "Invalid cloth triangle.");
            return new ClothTriangle(a, b, c, face);
        });

    private static ClothPose Pose(BinaryReader reader) =>
        new(Time(reader), Matrix(reader), Matrix(reader), Matrix(reader), Vector(reader), Capsule(reader), Capsule(reader));

    private static ClothCapsule Capsule(BinaryReader reader)
    {
        var capsule = new ClothCapsule(Vector(reader), Vector(reader), Float(reader));
        Require(capsule.Radius > 0, "A cloth support needs a positive radius.");
        return capsule;
    }

    private static Matrix4x4 Matrix(BinaryReader r) =>
        new(Float(r), Float(r), Float(r), Float(r), Float(r), Float(r), Float(r), Float(r),
            Float(r), Float(r), Float(r), Float(r), Float(r), Float(r), Float(r), Float(r));

    private static Vector3 Vector(BinaryReader reader) => new(Float(reader), Float(reader), Float(reader));

    private static T[] Array<T>(BinaryReader reader, int limit, Func<T> read)
    {
        var values = new T[Count(reader, limit)];
        for (int i = 0; i < values.Length; i++) values[i] = read();
        return values;
    }

    private static byte[] Block(BinaryReader reader, int limit)
    {
        int length = Count(reader, limit);
        byte[] bytes = reader.ReadBytes(length);
        Require(bytes.Length == length, "A cloth packet block is truncated.");
        return bytes;
    }

    private static byte[] ReadBounded(Stream stream, int limit)
    {
        using var result = new MemoryStream();
        Span<byte> buffer = stackalloc byte[8192];
        int read;
        while ((read = stream.Read(buffer)) != 0)
        {
            Require(result.Length + read <= limit, "A cloth fixture block exceeds its size limit.");
            result.Write(buffer[..read]);
        }
        return result.ToArray();
    }

    private static int Count(BinaryReader reader, int limit)
    {
        int count = reader.ReadInt32();
        Require(count > 0 && count <= limit, "A cloth fixture array has an invalid length.");
        return count;
    }

    private static int Index(BinaryReader reader, int length)
    {
        int index = reader.ReadInt32();
        Require((uint)index < (uint)length, "A cloth fixture index is outside its topology.");
        return index;
    }

    private static double Time(BinaryReader reader)
    {
        double time = reader.ReadDouble();
        Require(time >= 0 && double.IsFinite(time), "A cloth fixture clock value is invalid.");
        return time;
    }

    private static float Float(BinaryReader reader)
    {
        float value = reader.ReadSingle();
        Require(float.IsFinite(value), "A cloth fixture value is nonfinite.");
        return value;
    }

    private static void AtEnd(BinaryReader reader) =>
        Require(reader.BaseStream.Position == reader.BaseStream.Length, "A cloth fixture block has trailing bytes.");

    private static void VerifyHash(byte[] data, JsonElement digest) =>
        Require(Sha256(data) == Digest(digest), "Cloth fixture digest mismatch.");

    private static string Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static string Digest(JsonElement hash) => Hex(hash, 64);
    private static string GitIdentity(JsonElement hash) => Hex(hash, 40);

    private static string Hex(JsonElement element, int length)
    {
        string? value = element.GetString();
        Require(value is not null && value.Length == length && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'),
            "A cloth fixture identity is malformed.");
        return value!;
    }

    private static void Require(bool valid, string reason)
    {
        if (!valid) throw new InvalidDataException(reason);
    }
}

internal sealed record ClothControl(string Name)
{
    internal static IReadOnlyList<ClothControl> Flat { get; } =
        [new("initial-load"), new("unqualified-unload"), new("delayed-return"), new("nonclosing-return")];
    internal static IReadOnlyList<ClothControl> Raised { get; } =
        [new("hover"), new("weld"), new("crossing"), new("containment"), new("swept-crossing")];

    internal (ClothFixtureCase Fixture, ClothFrame[] Frames) Apply(ClothFixtureCase fixture)
    {
        ClothSample[] samples = fixture.Samples.Where(sample => sample.Measured).ToArray();
        ClothFrame[] captured = fixture.Direct.Frames;
        if (Name is "initial-load" or "hover")
            return Window(0, 1, captured[0] with { Visible = Shift(captured[0].Visible.Span, .015f * Vector3.UnitZ) });

        if (Name == "weld")
        {
            int loaded = System.Array.FindIndex(samples, sample => sample.Time == fixture.Motion.WithdrawalStart);
            Vector3 withdrawal = samples[^1].Closing.Marker - samples[loaded].Closing.Marker;
            return Window(samples.Length - 1, samples.Length,
                captured[^1] with { Visible = Shift(captured[loaded].Visible.Span, withdrawal) });
        }

        if (Name is "crossing" or "containment" or "swept-crossing")
        {
            var pose = samples[0].Closing;
            var face = fixture.Surface.Faces[0];
            Vector3 center = pose.Support.Translation;
            float r = pose.Lip.Radius;
            if (Name == "crossing")
                return Window(0, 1, Triangle(0, center + new Vector3(-.01f, -2 * r, 0),
                    center + new Vector3(.01f, -2 * r, 0), center + new Vector3(0, 2 * r, 0)));
            if (Name == "containment")
                return Window(0, 1, Triangle(0, center + new Vector3(-.01f, -.01f, 0),
                    center + new Vector3(.01f, -.01f, 0), center + new Vector3(0, .01f, 0)));

            return Window(0, 2, Sheet(0, -2 * r), Sheet(1, 2 * r));

            ClothFrame Triangle(int index, Vector3 a, Vector3 b, Vector3 c)
            {
                Vector3[] points = captured[index].Visible.ToArray();
                (points[face.A], points[face.B], points[face.C]) = (a, b, c);
                return captured[index] with { Visible = points };
            }

            ClothFrame Sheet(int index, float offset)
            {
                var points = new Vector3[fixture.Surface.Source.Length];
                Vector3 origin = samples[index].Closing.Support.Translation + offset * Vector3.UnitZ;
                Vector3[] corners = [origin + new Vector3(-.01f, -.01f, 0), origin + new Vector3(.01f, -.01f, 0),
                    origin + new Vector3(0, .01f, 0)];
                for (int i = 0; i < points.Length; i++) points[i] = corners[i % 3];
                return captured[index] with { Visible = points };
            }
        }

        int deadline = System.Array.FindIndex(samples, sample => sample.Deadline);
        int entry = deadline;
        while (entry > 0 && Loaded(samples[entry - 1])) entry--;
        int unload = entry - 1;
        while (unload > 0 && !Loaded(samples[unload - 1])) unload--;

        if (Name == "unqualified-unload")
        {
            return Window(unload - 1, entry + 1,
                Enumerable.Range(unload, entry - unload).Select(i => MarkerPlane(i, .0025f)).Append(MarkerPlane(entry, .004f)).ToArray());
        }
        if (Name == "delayed-return")
        {
            ClothFrame[] delayed = Enumerable.Range(entry, deadline - entry + 1)
                .Select(i => MarkerPlane(i, float.Lerp(.004f, .0035f, (float)(i - entry) / (deadline - entry))))
                .Prepend(MarkerPlane(entry - 1, .006f)).ToArray();
            return Window(unload - 1, deadline + 1, delayed);
        }
        if (Name == "nonclosing-return")
            return Window(unload - 1, deadline + 1, MarkerPlane(entry, .004f), MarkerPlane(entry + 1, .0042f));
        throw new InvalidOperationException($"Unknown cloth control '{Name}'.");

        bool Loaded(ClothSample sample)
        {
            ClothPose pose = sample.Closing;
            return ClothGeometry.TryTangent(Vector3.Transform(fixture.Motion.Seam, pose.Chest), pose.Support.Translation,
                pose.Lip.Radius + fixture.Motion.HalfThickness, out _);
        }

        ClothFrame MarkerPlane(int index, float gap)
        {
            Vector3[] points = Shift(captured[index].Visible.Span, .015f * Vector3.UnitZ);
            Vector3 marker = samples[index].Closing.Marker + gap * Vector3.UnitZ;
            int patch = fixture.Surface.Probes.MarkedPatch;
            ClothTriangle face = fixture.Surface.Faces.First(face =>
                face.Face == ClothFace.Lining && (face.A == patch || face.B == patch || face.C == patch));
            points[face.A] = marker + new Vector3(-.005f, -.005f, 0);
            points[face.B] = marker + new Vector3(.005f, -.005f, 0);
            points[face.C] = marker + new Vector3(0, .005f, 0);
            return captured[index] with { Visible = points };
        }

        (ClothFixtureCase, ClothFrame[]) Window(int start, int end, params ClothFrame[] replacements)
        {
            ClothFrame[] frames = captured[start..end];
            foreach (ClothFrame frame in replacements)
                frames[System.Array.FindIndex(frames, item => item.Time == frame.Time)] = frame;
            return (fixture with { Samples = samples[start..end] }, frames);
        }
    }

    private static Vector3[] Shift(ReadOnlySpan<Vector3> source, Vector3 shift)
    {
        Vector3[] points = source.ToArray();
        for (int i = 0; i < points.Length; i++) points[i] += shift;
        return points;
    }
}
