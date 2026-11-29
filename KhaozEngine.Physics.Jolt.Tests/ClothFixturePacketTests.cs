using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class ClothFixturePacketTests
{
    private static readonly Lazy<System.Collections.Generic.IReadOnlyList<ClothFixtureCase>> Cases = new(Load);

    [Fact]
    public void PacketBindsFrozenCutAndBothUnderlayers()
    {
        var cases = Cases.Value;
        Assert.Collection(cases, flat =>
        {
            Assert.True(flat.Flat);
            Assert.Equal(723, flat.Samples.Count(sample => sample.Measured));
            Assert.Equal(2, flat.Samples.Count(sample => sample.Deadline));
            Assert.Equal("c7cc7532f0dd3aace438de0644b9aab4fa316a506a20a118c45d1f665505fe4f", flat.Direct.ManifestTraceSha256);
            Assert.Equal("e579319ce534906428ecd11a0654669912b2620e40825bcf91f03f42b4418dd7", flat.Sparse.ManifestTraceSha256);
        }, raised =>
        {
            Assert.False(raised.Flat);
            Assert.Equal(721, raised.Samples.Count(sample => sample.Measured));
            Assert.DoesNotContain(raised.Samples, sample => sample.Deadline);
            Assert.Equal("09e73087d18d28df6aa33d395c2700f22043a38883ecf38c8dea0bdf623581d4", raised.Direct.ManifestTraceSha256);
            Assert.Equal("ca7a693a6fe63735425855c1b428da8be89ba5561d28372aa0dacba706816f31", raised.Sparse.ManifestTraceSha256);
        });
        Assert.All(cases, fixture =>
        {
            Assert.Equal("bb4ac3cde592a2862cd4549d696593fcb03bde9905b5b6b5090104c54825dee1", fixture.MeshSha256);
            Assert.Equal("26e7388f984b424af4d24530e0260da2f28c37e62b77b15515b861efd7f440c5", fixture.DefinitionSha256);
            Assert.Equal(117, fixture.Patch.Rest.Length);
            Assert.Equal(192, fixture.Patch.Faces.Length);
            Assert.Equal(1018, fixture.Surface.Source.Length);
            Assert.Equal(1816, fixture.Surface.Faces.Length);

            foreach (var reference in new[] { fixture.Direct, fixture.Sparse })
            {
                ClothScore score = ClothReferenceMeasurements.Score(fixture, reference.Frames);
                Assert.True(score.Passed, score.ToString());
                Assert.Equal(fixture.Samples.Count(sample => sample.Deadline), score.DeadlineGaps.Length);
                Assert.All(score.DeadlineGaps, gap => Assert.InRange(gap, 0, fixture.Bounds.Bearing));
                Assert.Equal(score.DeadlineGaps.Length, score.ReentryTimes.Length);
                Assert.Equal(fixture.Samples.Where(sample => sample.Deadline).Select(sample => sample.Time),
                    score.ReentryTimes.Select(time => Math.BitDecrement(time + fixture.Bounds.ReentryWindow)));
                Assert.InRange(score.Strain, 0, fixture.Bounds.Strain);
                Assert.InRange(score.BarePlumb, 0, fixture.Bounds.Plumb);
            }
        });
    }

    [Theory]
    [InlineData("initial-load", ClothFailure.Bearing)]
    [InlineData("unqualified-unload", ClothFailure.Bearing)]
    [InlineData("delayed-return", ClothFailure.LateReentry)]
    [InlineData("nonclosing-return", ClothFailure.NonclosingReentry)]
    [InlineData("hover", ClothFailure.Bearing)]
    [InlineData("weld", ClothFailure.Withdrawal)]
    [InlineData("crossing", ClothFailure.Crossing)]
    [InlineData("containment", ClothFailure.Containment)]
    [InlineData("swept-crossing", ClothFailure.Sweep)]
    public void ScorerRejectsWrongPhysicalPhenomenon(string name, ClothFailure failure)
    {
        var fixture = Cases.Value.Single(item => item.Controls.Any(control => control.Name == name));
        var control = fixture.Controls.Single(control => control.Name == name);
        var (input, frames) = control.Apply(fixture);
        ClothScore score = ClothReferenceMeasurements.Score(input, frames);
        Assert.True(score.Failures.HasFlag(failure), score.ToString());
        if (failure is ClothFailure.LateReentry or ClothFailure.NonclosingReentry)
            Assert.Single(score.ReentryTimes);
        if (failure == ClothFailure.Sweep)
        {
            Assert.Equal(0, score.Crossings);
            Assert.Equal(0, score.Contained);
        }
    }

    [Fact]
    public void ScorerRejectsTransientStrainDuringWithdrawal()
    {
        var fixture = Cases.Value.Single(item => !item.Flat);
        double time = fixture.Motion.WithdrawalStart + fixture.Bounds.WithdrawalTime / 2;
        ClothFrame[] frames = (ClothFrame[])fixture.Direct.Frames.Clone();
        int index = Array.FindIndex(frames, frame => frame.Time == time);
        Assert.True(index >= 0);
        ClothFrame frame = frames[index];
        Vector3[] positions = frame.Visible.ToArray();
        ClothPoint hem = fixture.Surface.Probes.Hem;
        Vector3 displacement = .01f * Vector3.UnitX;
        positions[hem.Lining] += displacement;
        positions[hem.Outer] += displacement;
        frames[index] = frame with { Visible = positions };

        ClothScore score = ClothReferenceMeasurements.Score(fixture, frames);

        Assert.Equal(ClothFailure.Strain, score.Failures);
        Assert.Equal(time, score.FirstFailureTime);
    }

    [Fact]
    public void PacketRefusesMismatchedWholePacketDigest()
    {
        using var reference = Open("reference.json");
        using var input = Open("portable-inputs.bin");
        JsonNode manifest = JsonNode.Parse(reference)!;
        const string digestKey = "portableInputSha256";
        string digest = manifest[digestKey]!.GetValue<string>();
        manifest[digestKey] = (digest[0] == '0' ? "1" : "0") + digest[1..];
        using var changed = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(manifest));
        Assert.Throws<InvalidDataException>(() => ClothFixturePacket.Read(input, changed));
    }

    private static System.Collections.Generic.IReadOnlyList<ClothFixtureCase> Load()
    {
        using var packet = Open("portable-inputs.bin");
        using var reference = Open("reference.json");
        return ClothFixturePacket.Read(packet, reference);
    }

    private static Stream Open(string name) =>
        typeof(ClothFixturePacketTests).Assembly.GetManifestResourceStream($"Cloth.{name}")!;
}
