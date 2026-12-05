using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Locomotion.Contacts;
using Xunit;

namespace KhaozEngine.Tests.Physics;

// Captured before each admission change. Floating point payloads include NaNs and signed zeros.
internal static class CylinderAdmissionSnapshot
{
    internal static string Before(bool capsule, uint bits) => Row("cylinder-admission-before.jsonl",
        "8175D7755A57577628F11F09A6ADAF29F9A0285887852C121EF91A9D84996980",
        "a251a3bf449baedf23529046075d7b8f1ffb5034", $"{capsule}-{bits:x8}");

    // The interior cylinder row, captured with the fixed finite candidate set before nearest-point candidates.
    internal static string InteriorBefore() => Row("cylinder-admission-interior-before.jsonl",
        "01EF72FFFB5C2F4A15394BA69D63DE905C44582EC633F09FE9C5B22BA146FE1E", "df3ff6d8c94b1c7245703dfefc379a15d5086ad9", "False-be800000");

    static string Row(string file, string sha, string commit, string key)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Physics", "Fixtures", file);
        Assert.Equal(sha, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
        using var row = JsonDocument.Parse(File.ReadLines(path).Single(line =>
        {
            using var candidate = JsonDocument.Parse(line);
            return candidate.RootElement.GetProperty("Key").GetString() == key;
        }));
        Assert.Equal(commit, row.RootElement.GetProperty("ProductionCommit").GetString());
        return row.RootElement.GetProperty("Bits").GetRawText();
    }

    internal static string Read(bool capsule, float x, bool candidate)
    {
        var (scene, _, _) = ContactFollowupScenes.Log(capsule, 0.3f, false, candidate);
        using (scene)
        using (var lease = ((IPhysicsQueryLeaseSource)scene.Physics).AcquireQueryReadLease())
        {
            var query = new FootSupportQuery(new(x, 0), 0.6f, 0.2f, 0.4f, 0.4f,
                ContactFollowupTraversalTests.CosMaxSlope);
            var request = FootSupport.DescribeFootprint(query);
            var sample = SupportFootprintEquivalence.AssertMatchesReference(() =>
                FootSupport.Find(null, scene.Physics, lease, query));
            var result = SupportFootprintEquivalence.AssertMatchesReference((IPhysicsSupportFootprint)scene.Physics, lease, request);
            var members = new SupportFootprintMember[256];
            var joins = new ulong[1024];
            result = ((IPhysicsSupportFootprint)scene.Physics).QuerySupportFootprint(lease, request, members, joins);
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            Assert.Same(scene.Physics, result.QueryWorld);
            Assert.Same(lease.SourceWorld, result.SourceWorld);
            Assert.Same(lease, result.Lease);
            if (candidate) CheckRepresentedAdmission(scene, capsule, query, request, result, members, sample);
            long warmBytes = AllocationMeasurement.Measure(nameof(CylinderAdmissionSnapshot), () =>
                FootSupport.Find(null, scene.Physics, lease, query));
            Assert.Equal(0, warmBytes);
            var options = new JsonSerializerOptions { IncludeFields = true };
            options.Converters.Add(new FloatBits());
            options.Converters.Add(new DoubleBits());
            return JsonSerializer.Serialize(new
            {
                query.Axis,
                Result = new
                {
                    result.Status,
                    result.Members,
                    result.Witnesses,
                    result.RequiredElements,
                    result.JoinWordsPerRow,
                    result.Origin,
                    result.GeometryGeneration,
                    result.AxisVerdict,
                    result.FootVerdict,
                },
                Members = members.Take(result.Members),
                Joins = joins.Take(result.Members * result.JoinWordsPerRow),
                Sample = new
                {
                    sample.Status,
                    sample.Height,
                    sample.HeightError,
                    sample.Normal,
                    Static = sample.Static?.Value,
                    sample.FeatureId,
                    sample.Witness,
                },
            }, options);
        }
    }

    static void CheckRepresentedAdmission(FootSupportScene scene, bool capsule, in FootSupportQuery query,
        SupportFootprintRequest request, SupportFootprintResult result, SupportFootprintMember[] members, SupportSample sample)
    {
        StaticHandle owner = scene["log"];
        PhysicsShape authored = capsule ? new CapsuleShape(0.3f, 1) : new CylinderShape(0.3f, 1);
        var roster = JoltCurvedInstallationOracle.Flatten(authored);
        var parts = SupportFootprintCurvedProofOracle.RepresentedJoltParts(roster, scene.PoseOf("log"), owner);
        var eligible = parts.Select(part => SupportFootprintOracle.Curved(part.Tangent, request))
            .OfType<FootprintOracleMember>().ToArray();
        var expected = SupportFootprintOracle.Select(eligible, request);

        Assert.Equal(expected.Status, sample.Status);
        Assert.Equal(expected.Static, sample.Static);
        if (expected.Static is null) return;

        Assert.Equal(owner, sample.Static);
        Assert.Equal(expected.ElementId, sample.FeatureId);
        var selected = Assert.Single(members.Take(result.Members),
            member => member.Static == owner && member.ElementId == expected.ElementId);
        Assert.Equal(SupportElementKind.Tangent, selected.Kind);
        var source = Assert.Single(parts, part => part.Tangent.ElementId == expected.ElementId);
        var reference = SupportFootprintClosedFormOracle.Measure(source, request);
        Assert.NotNull(reference.Maximum);
        Assert.True(selected.HasDiscMaximum);
        Assert.True(InstalledPoseOracle.R.From(selected.DiscHeightLower) <= reference.Maximum.Value.Lower);
        Assert.True(InstalledPoseOracle.R.From(selected.DiscHeightUpper) >= reference.Maximum.Value.Upper);
        Assert.True((double)sample.Height - sample.HeightError <= expected.HeightLower,
            $"Axis {query.Axis}, height {sample.Height:R} +/- {sample.HeightError:R}, oracle {expected.HeightLower:R}..{expected.HeightUpper:R}");
        Assert.True((double)sample.Height + sample.HeightError >= expected.HeightUpper);
    }

    sealed class FloatBits : JsonConverter<float>
    {
        public override float Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, float value, JsonSerializerOptions options) =>
            writer.WriteStringValue(unchecked((uint)BitConverter.SingleToInt32Bits(value)).ToString("x8"));
    }

    sealed class DoubleBits : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) =>
            writer.WriteStringValue(unchecked((ulong)BitConverter.DoubleToInt64Bits(value)).ToString("x16"));
    }
}
