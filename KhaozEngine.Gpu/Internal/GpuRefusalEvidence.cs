using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KhaozEngine.Gpu.Internal;

internal interface IGpuRefusalEvidenceSource
{
    IReadOnlyList<GpuRefusalEvidence> Refusals { get; }
}

internal sealed record GpuRefusalEvidence(string Type, string[] Wrappers, string? Call = null, string? Family = null,
    string? Reason = null, Dictionary<string, JsonElement>? Identifiers = null, string[]? Callers = null)
{
    internal static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    internal static GpuRefusalEvidence[] Capture(Exception error) => Capture(error, []).ToArray();

    static IEnumerable<GpuRefusalEvidence> Capture(Exception error, string[] wrappers)
    {
        Type type = error.GetType();
        string name = type.FullName ?? type.Name;
        string[] chain = [.. wrappers, name];
        if (error is IGpuRefusalEvidenceSource remote)
            return remote.Refusals.Select(entry => entry with { Wrappers = [.. chain, .. entry.Wrappers] });
        if (error is AggregateException aggregate)
            return aggregate.InnerExceptions.SelectMany(inner => Capture(inner, chain));
        if (error.InnerException is { } cause)
        {
            GpuRefusalEvidence[] nested = Capture(cause, chain).ToArray();
            if (nested.Any(entry => entry.Reason is not null))
                return nested;
            if (!TryReason(error, out _))
                return nested;
        }
        return [Describe(error, type, name, wrappers)];
    }

    static bool TryReason(Exception error, out Enum? reason)
    {
        Type type = error.GetType();
        reason = type.Namespace is "KhaozEngine.Gpu" or "KhaozEngine.Gpu.Vulkan" or "KhaozEngine.Gpu.Metal" or "KhaozEngine.Gpu.D3D11"
            ? type.GetProperty("Reason")?.GetValue(error) as Enum : null;
        return reason is not null;
    }

    static GpuRefusalEvidence Describe(Exception error, Type type, string name, string[] wrappers)
    {
        if (!TryReason(error, out Enum? reason))
            return new(name, wrappers);

        MethodBase?[] frames = new StackTrace(error).GetFrames().Select(frame => frame.GetMethod()).ToArray();
        int operationIndex = Array.FindLastIndex(frames, method =>
            method?.DeclaringType?.FullName?.StartsWith("KhaozEngine.Gpu.", StringComparison.Ordinal) == true);
        MethodBase? operation = operationIndex < 0 ? null : frames[operationIndex];
        string[]? callers = operationIndex < 0 ? null : frames.Skip(operationIndex + 1)
            .Take(8)
            .Where(method => method?.DeclaringType is not null)
            .Select(method => $"{method!.DeclaringType!.FullName}.{method.Name}")
            .ToArray();
        var identifiers = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(property => property.Name != "Reason")
            .ToDictionary(property => property.Name, property => Identifier(property.GetValue(error)));
        if (error is ArgumentException argument) identifiers["ParamName"] = Identifier(argument.ParamName);
        if (error is ArgumentOutOfRangeException range) identifiers["ActualValue"] = Identifier(range.ActualValue);
        if (error is ObjectDisposedException disposed) identifiers["ObjectName"] = Identifier(disposed.ObjectName);
        string? Text(string key) => identifiers.TryGetValue(key, out JsonElement element)
            && element.ValueKind == JsonValueKind.String ? element.GetString() : null;
        string? call = Text("Command") ?? Text("Call") ?? operation?.Name ?? Text("FeatureName");
        return new(name, wrappers, call, OperationFamily(call, operation?.DeclaringType?.Name),
            reason!.ToString(), identifiers, callers);
    }

    static JsonElement Identifier(object? value) => value is IReadOnlyList<string?> list
        ? JsonSerializer.SerializeToElement(list, Json)
        : JsonSerializer.SerializeToElement(Scalar(value), Json);

    static string? Scalar(object? value) => value switch
    {
        Type type => type.FullName,
        string or Enum or IConvertible => Convert.ToString(value, CultureInfo.InvariantCulture),
        _ => null,
    };

    static string OperationFamily(string? call, string? type) => call switch
    {
        string name when name.Contains("Resolve", StringComparison.OrdinalIgnoreCase) => "resolve",
        string name when name.Contains("Submit", StringComparison.OrdinalIgnoreCase) => "submit",
        string name when name.Contains("Map", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("ReadBuffer", StringComparison.OrdinalIgnoreCase) => "map",
        string name when name.StartsWith("Set", StringComparison.Ordinal) ||
            name.StartsWith("Bind", StringComparison.Ordinal) => "bind",
        string name when name.StartsWith("Create", StringComparison.Ordinal) ||
            type?.Contains("Factory", StringComparison.Ordinal) == true => "factory",
        _ => "record",
    };
}
