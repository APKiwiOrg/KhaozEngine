using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.Movement;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Movement;

public class TerrainEvidenceCodecTests
{
    [Fact]
    public void DecodedIdentifierStorageIsReservedBeforeStringAllocation()
    {
        // #1697. A small storage ceiling exercises the same preallocation boundary as a large hostile name.
        var writer = new NavBakeWriter(); TerrainEvidenceBinary.Text(writer, "a\u00e9");
        byte[] bytes = writer.ToArray();
        var budget = new DescentCaptureIndexBudget(3);
        var failure = Assert.Throws<PhysicsNavDescentEvidenceException>(() => ReadText(bytes, budget));
        Assert.Equal(PhysicsNavDescentEvidenceReason.IndexStorageExceeded, failure.Reason);
        Assert.Equal(0, budget.UsedBytes);
        Assert.Equal("a\u00e9", ReadText(bytes, new(4)));
    }
    static string ReadText(byte[] bytes, DescentCaptureIndexBudget budget)
    { var reader = new TerrainEvidenceReader(bytes); return reader.Text(budget); }

    [Theory]
    [InlineData("names-count")]
    [InlineData("point-nan")]
    [InlineData("point-order")]
    [InlineData("analytic-tag")]
    [InlineData("kind-tag")]
    [InlineData("vertex-count")]
    [InlineData("adjacency")]
    [InlineData("excluded")]
    [InlineData("reference-count")]
    [InlineData("reference")]
    [InlineData("raw-missing")]
    [InlineData("raw-range")]
    [InlineData("trailing")]
    public void MalformedEvidenceIsRejectedBeforeItCanSupplyCandidates(string mutation)
    {
        var (e, columns) = Fixture();
        byte[] payload = TerrainEvidenceWriter.Encode(e, columns);
        var offsets = Offsets(payload);
        if (mutation == "names-count") payload = [255, 255, 255, 255, 15];
        else if (mutation == "point-nan") BitConverter.GetBytes(float.NaN).CopyTo(payload, offsets["point"]);
        // #1697. Equivalent geometry with a swapped pool must still be refused as noncanonical.
        else if (mutation == "point-order")
        {
            var first = payload.AsSpan(offsets["point"] - 1, 13).ToArray();
            payload.AsSpan(offsets["point"] + 12, 13).CopyTo(payload.AsSpan(offsets["point"] - 1));
            first.CopyTo(payload.AsSpan(offsets["point"] + 12));
            payload[offsets["indices"]] = 1; payload[offsets["indices"] + 1] = 0;
        }
        else if (mutation == "analytic-tag") payload[offsets["analytic"]] = 2;
        else if (mutation == "kind-tag") payload[offsets["kind"]] = 255;
        else if (mutation == "vertex-count") payload[offsets["vertices"]] = 2;
        else if (mutation == "adjacency") payload[offsets["adjacency"]] = 255;
        else if (mutation == "excluded") payload[offsets["coverage"]] = (byte)DescentCoverage.Excluded;
        else if (mutation == "reference-count") payload[offsets["references"]] = 127;
        else if (mutation == "reference") payload[offsets["reference"]] = 1;
        else if (mutation == "raw-missing") payload[offsets["raw"]] = 0;
        else if (mutation == "raw-range") payload[offsets["raw"]] = 2;
        else payload = [.. payload, 0];
        Assert.Throws<InvalidDataException>(() => TerrainEvidenceDecoder.Decode(payload, e.Options, columns));
    }

    [Fact]
    public void CanonicalEvidenceRetainsExactRawIdentityAndRewritesByteForByte()
    {
        var (e, columns) = Fixture();
        byte[] bytes = TerrainEvidenceWriter.Encode(e, columns);
        var loaded = TerrainEvidenceDecoder.Decode(bytes, e.Options, columns);
        Assert.Equal(bytes, TerrainEvidenceWriter.Encode(loaded, columns));
        Assert.True(loaded.TryRaw(0, 0, 0, out var raw));
        Assert.Equal(new DescentRawBinding(0, 0, 0, 0, 0), raw);
        Assert.True(loaded.StrictDependencies);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DriftedEvidenceDecodesOnlyWhileEachAuthoredVertexIsWithinItsAudit(bool outside)
    {
        const float drift = 1f / 1024;
        var (e, columns) = Fixture(drift, outside ? 2 * drift : drift / 2);
        byte[] bytes = TerrainEvidenceWriter.Encode(e, columns);
        if (outside)
        {
            Assert.Throws<InvalidDataException>(() => TerrainEvidenceDecoder.Decode(bytes, e.Options, columns, versioned: true));
            return;
        }
        var loaded = TerrainEvidenceDecoder.Decode(bytes, e.Options, columns, versioned: true);
        Assert.Equal(bytes, TerrainEvidenceWriter.Encode(loaded, columns));
        Assert.Equal(e.Face(0).Authored.ToArray(), loaded.Face(0).Authored.ToArray());
    }

    [Fact]
    public void DriftedEvidenceFromBeforeTheStripRuleRequiresRebaking()
    {
        var (evidence, columns) = Fixture(drift: 1f / 1024);
        byte[] bytes = TerrainEvidenceWriter.Encode(evidence, columns);
        Assert.Equal(evidence.ReferenceCount, TerrainEvidenceDecoder.Decode(bytes, evidence.Options, columns, versioned: true).ReferenceCount);

        bytes[0] = 5;
        Assert.Throws<TerrainEvidenceEncodingException>(() =>
            TerrainEvidenceDecoder.Decode(bytes, evidence.Options, columns, versioned: true));
    }

    [Fact]
    [Trait("Issue", "2114")]
    public void AValidDriftedReferenceBatchIsChargedBeforeItsColumnCanAllocate()
    {
        var (e, columns) = Fixture(drift: 1f / 1024);
        byte[] bytes = TerrainEvidenceWriter.Encode(e, columns);
        Assert.Equal(e.ReferenceCount, TerrainEvidenceDecoder.Decode(bytes, e.Options, columns, versioned: true).ReferenceCount);

        const int referenceCountFromEnd = 5;
        byte[] invalidCount = (byte[])bytes.Clone();
        invalidCount[^referenceCountFromEnd] = 127;
        var beforeReferences = new DescentCaptureIndexBudget();
        Assert.Throws<InvalidDataException>(() => TerrainEvidenceDecoder.Decode(invalidCount, e.Options, columns,
            versioned: true, budget: beforeReferences));

        var limited = new DescentCaptureIndexBudget(beforeReferences.UsedBytes);
        var refusal = Assert.Throws<PhysicsNavDescentEvidenceException>(() => TerrainEvidenceDecoder.Decode(bytes,
            e.Options, columns, versioned: true, budget: limited));
        Assert.Equal(PhysicsNavDescentEvidenceReason.IndexStorageExceeded, refusal.Reason);
        Assert.Equal(beforeReferences.UsedBytes, refusal.MaximumIndexBytes);
        Assert.Equal(beforeReferences.UsedBytes + 16 * e.ReferenceCount, refusal.RequestedIndexBytes);
    }

    [Fact]
    public void TheWorkloadDigestBindsTheVersionedEvidenceFlag()
    {
        byte[] identity = [1], evidence = [2], profile = [3], facts = [4];
        Assert.NotEqual(TerrainWorkload.Digest(identity, evidence, "player", profile, facts, versionedEvidence: false),
            TerrainWorkload.Digest(identity, evidence, "player", profile, facts, versionedEvidence: true));
    }

    static Dictionary<string, int> Offsets(byte[] payload)
    {
        var r = new TerrainEvidenceReader(payload); var result = new Dictionary<string, int>();
        uint names = r.Unsigned(); for (int i = 0; i < names; i++) _ = r.Text();
        uint points = r.Unsigned();
        for (int i = 0; i < points; i++)
        {
            Assert.True(r.Boolean()); if (i == 0) result["point"] = payload.Length - r.Remaining;
            _ = r.Single(); _ = r.Single(); _ = r.Single();
        }
        Assert.Equal(1u, r.Unsigned());
        _ = r.Unsigned(); _ = r.Address(); _ = r.Unsigned(); _ = r.Unsigned(); _ = r.Unsigned();
        result["analytic"] = payload.Length - r.Remaining; _ = r.Boolean();
        result["kind"] = payload.Length - r.Remaining; _ = r.Byte();
        result["vertices"] = payload.Length - r.Remaining; uint vertices = r.Unsigned();
        result["indices"] = payload.Length - r.Remaining;
        for (int i = 0; i < vertices; i++) _ = r.Unsigned();
        result["adjacency"] = payload.Length - r.Remaining; Assert.Equal(0u, r.Unsigned());
        Assert.Equal(1u, r.Unsigned()); _ = r.Unsigned();
        result["coverage"] = payload.Length - r.Remaining; _ = r.Byte();
        result["references"] = payload.Length - r.Remaining; _ = r.Unsigned();
        result["reference"] = payload.Length - r.Remaining; _ = r.Unsigned(); _ = r.Unsigned();
        result["raw"] = payload.Length - r.Remaining;
        return result;
    }

    static (PhysicsNavDescentEvidence, PhysicsNavColumns) Fixture(float? drift = null, float authoredOffset = 0)
    {
        var options = new PhysicsNavBakeOptions(0, 0, 1, 1, 1, 10, 14, 0.7f, 1, 16) { CaptureTerrainDescentEvidence = true };
        var columns = new PhysicsNavColumns(options, 1, 1, [0, 1], [new(0, float.PositiveInfinity, 0)], []);
        DescentFace[] faces = [new(new("ground", 0, 0), new("world", "ground"), true, PhysicsEvidenceKind.Triangle,
            [new(0, 0, 0), new(0, 0, 1), new(1, 0, 0)], default, 0, 0)
        {
            AuthoredDriftMetres = drift ?? 0,
            Installed = drift is null ? null : new(0, 0, [new(authoredOffset, 0, 0), new(0, 0, 1), new(1, 0, 0)]),
        }];
        return (new(options, 1, 1, faces, [0, 1], [new(0, 0)], [DescentCoverage.Complete], [new(0, 0, 0, 0, 0)], [[]], null,
            drift is not null), columns);
    }
}
