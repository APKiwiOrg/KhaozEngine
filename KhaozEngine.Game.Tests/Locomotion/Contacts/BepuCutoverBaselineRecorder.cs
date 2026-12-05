using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal sealed class BepuCutoverRecordFactAttribute : FactAttribute
{
    public BepuCutoverRecordFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KE_RECORD_BEPU_CUTOVER")))
            Skip = "Set KE_RECORD_BEPU_CUTOVER to an absolute output directory.";
    }
}

internal static class BepuCutoverBaseline
{
    internal const string Movement = "bepu-cutover-movement.json";
    internal const string Stair = "bepu-cutover-stair-boundaries.json";
    internal const string Support = "bepu-cutover-support.jsonl";
    internal const string Historical = "bepu-cutover-historical-anchors.jsonl";
    internal static readonly JsonSerializerOptions Options = new() { IncludeFields = true };

    internal static T Read<T>(string name) where T : class =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(SupportEquivalenceFields.Fixture(name)), Options)
        ?? throw new InvalidDataException(name);

    internal static readonly Lazy<Dictionary<string, SupportCutoverRow>> SupportRows =
        new(() => ReadRows<SupportCutoverRow>(Support).ToDictionary(row => row.Row, StringComparer.Ordinal));

    internal static readonly Lazy<Dictionary<string, SupportHistoricalAnchor>> HistoricalRows =
        new(() => ReadRows<SupportHistoricalAnchor>(Historical).ToDictionary(row => row.Scene, StringComparer.Ordinal));

    static IEnumerable<T> ReadRows<T>(string name) where T : class =>
        File.ReadLines(SupportEquivalenceFields.Fixture(name)).Select(row =>
            JsonSerializer.Deserialize<T>(row, Options) ?? throw new InvalidDataException(name));

    internal static void Write<T>(string name, T value) => WriteRows(name, new[] { value });

    internal static void WriteRows<T>(string name, IEnumerable<T> rows)
    {
        using var output = new StreamWriter(File.Open(Output(name), FileMode.CreateNew)) { NewLine = "\n" };
        foreach (T row in rows)
            output.WriteLine(JsonSerializer.Serialize(row, Options));
    }

    static string Output(string name)
    {
        string? directory = Environment.GetEnvironmentVariable("KE_RECORD_BEPU_CUTOVER");
        Assert.True(Path.IsPathFullyQualified(directory ?? string.Empty));
        return Path.Combine(directory!, name);
    }
}

internal sealed record SupportHistoricalAnchor(string Scene, OracleVector[][]? Faces, SupportHistoricalTangent[]? Tangents);
internal sealed record SupportHistoricalTangent(int Id, OracleSurface Surface, OracleVector Centre,
    OracleVector Axis, double Radius, double HalfLength)
{
    internal static SupportHistoricalTangent From(OracleTangent tangent) =>
        new(tangent.ElementId, tangent.Surface, tangent.Centre, tangent.Axis, tangent.Radius, tangent.HalfLength);
}

internal sealed record SupportCutoverRow(string Row, SupportEquivalenceFields.Field[] Decisions,
    SupportFeatureCorrespondence.Entry[] Correspondence, SupportRefusalPremise? Refusal);

internal sealed record SupportRefusalPremise(CapsuleFeatureStatus Authored, CapsuleFeatureStatus Represented,
    CapsuleFeatureStatus Actual);

public sealed partial class PairedMovementTraceTests
{
    private sealed record FrozenTraceRow(int Tick, CommandBits Command, Vector3 Position, string? World, string? Local,
        KhaozEngine.Locomotion.MovementStepOutcome Outcome, KhaozEngine.Movement.ExplicitMotionProofStatus? Traversal,
        Transition Transitions)
    {
        internal static FrozenTraceRow From(MovementTraceRow row) => new(row.Tick, row.Command, row.Position,
            row.Support?.WorldId, row.Support?.LocalId, row.Outcome, row.Traversal, row.Transitions);

        internal MovementTraceRow Decode() => new(Tick, Command, Position,
            World is null ? null : new(World, Local!), Outcome, Traversal, Transitions);
    }

    private sealed record FrozenMovement(FrozenTraceRow[] Frames, FrozenEvent[] Events);

    private static readonly Lazy<Dictionary<string, FrozenMovement>> FrozenWorkloads =
        new(() => BepuCutoverBaseline.Read<Dictionary<string, FrozenMovement>>(BepuCutoverBaseline.Movement));
    private readonly record struct FrozenEvent(int Tick, Transition Transitions);

    [BepuCutoverRecordFact, Trait("Category", "Diagnostic")]
    public void RecordBepuCutoverMovement() =>
        BepuCutoverBaseline.Write(BepuCutoverBaseline.Movement,
            new[] { "stairs", "platform-jump" }.ToDictionary(workload => workload, Capture));

    private static FrozenMovement Capture(string workload)
    {
        var trace = Replay(workload, false);
        return new(trace.Select(FrozenTraceRow.From).ToArray(),
            OrderedEvents(trace).Select(row => new FrozenEvent(row.Tick, row.Transitions)).ToArray());
    }
}

public sealed partial class CapturedStairExplicitSweepTests
{
    private sealed record FrozenBoundary(bool Compound, SupportFootprintRequest Request);

    [BepuCutoverRecordFact, Trait("Category", "Diagnostic")]
    public void RecordBepuCutoverStairBoundary() =>
        BepuCutoverBaseline.Write(BepuCutoverBaseline.Stair,
            new[] { false, true }.Select(compound => new FrozenBoundary(compound, CaptureBepuAcquiredBoundary(compound))).ToArray());
}

public partial class SupportNeighborhoodEquivalenceTests
{
    [BepuCutoverRecordFact, Trait("Category", "Diagnostic")]
    public void RecordBepuCutoverSupport()
    {
        var historical = new List<SupportHistoricalAnchor>();
        var rows = new List<SupportCutoverRow>();
        var refusalIds = File.ReadAllLines(SupportEquivalenceFields.Fixture("support-bepu-refusal-ids.txt")).ToHashSet();
        var anchors = new SupportEquivalenceQueryAnchors(candidate: false, recordHistory: historical.Add);
        anchors.GenerateScenes((question, scene, lease) =>
        {
            var geometry = scene.Represented(lease);
            var row = SupportEquivalenceFields.Read(question, scene.Receiver, lease, geometry: geometry);
            SupportRefusalPremise? refusal = refusalIds.Contains(question.Row)
                ? ReadRefusalPremise(question, scene, lease, geometry) : null;
            rows.Add(new(question.Row, Decisions(row).ToArray(),
                SupportFeatureCorrespondence.Capture(question, scene.Receiver, lease).Entries(), refusal));
        });
        anchors.Complete();
        AssertFrozenIds("support-bepu-refusal-ids.txt", rows.Where(row => row.Refusal is not null)
            .Select(row => row.Row).ToList(), 26);
        BepuCutoverBaseline.WriteRows(BepuCutoverBaseline.Support, rows);
        BepuCutoverBaseline.WriteRows(BepuCutoverBaseline.Historical, historical.OrderBy(row => row.Scene, StringComparer.Ordinal));
    }

    static SupportRefusalPremise ReadRefusalPremise(SupportEquivalenceQueryAnchor question,
        SupportEquivalenceQueryAnchors.Scene scene, IPhysicsQueryLease lease, RepresentedSupportScene geometry)
    {
        var audit = SupportDecisionOracle.Check(question, geometry, scene.Receiver, lease, new(0), geometry.IsMesh);
        Assert.Null(audit.NumericFailure);
        var authored = SupportDecisionOracle.AuthoredEligibility(question, scene.Oracle, geometry.IsMesh);
        Assert.Equal(CapsuleFeatureStatus.Complete, authored);
        Assert.Equal(CapsuleFeatureStatus.Complete, audit.Expected);
        Assert.Equal(CapsuleFeatureStatus.Unresolved, audit.Actual);
        return new(authored, audit.Expected, audit.Actual);
    }
}
