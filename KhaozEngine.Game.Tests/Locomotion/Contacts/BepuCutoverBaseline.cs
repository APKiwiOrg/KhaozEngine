using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;

namespace KhaozEngine.Tests.Locomotion.Contacts;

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
}

internal sealed record SupportHistoricalAnchor(string Scene, OracleVector[][]? Faces, SupportHistoricalTangent[]? Tangents);
internal sealed record SupportHistoricalTangent(int Id, OracleSurface Surface, OracleVector Centre,
    OracleVector Axis, double Radius, double HalfLength);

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
        internal MovementTraceRow Decode() => new(Tick, Command, Position,
            World is null ? null : new(World, Local!), Outcome, Traversal, Transitions);
    }

    private sealed record FrozenMovement(FrozenTraceRow[] Frames, FrozenEvent[] Events);

    private static readonly Lazy<Dictionary<string, FrozenMovement>> FrozenWorkloads =
        new(() => BepuCutoverBaseline.Read<Dictionary<string, FrozenMovement>>(BepuCutoverBaseline.Movement));
    private readonly record struct FrozenEvent(int Tick, Transition Transitions);
}

public sealed partial class CapturedStairExplicitSweepTests
{
    private sealed record FrozenBoundary(bool Compound, SupportFootprintRequest Request);
}
