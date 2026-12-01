using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace KhaozEngine.Gpu.TestKit;

internal static class VulkanSuiteRefusals
{
    static readonly object Gate = new();
    static readonly HashSet<string> Recorded = new(StringComparer.Ordinal);

    internal static void Start(string directory)
    {
        string path = Path.Combine(directory, $"refusals-{Environment.ProcessId}.jsonl");
        AppDomain.CurrentDomain.FirstChanceException += (_, args) =>
        {
            try
            {
                string? record = Describe(args.Exception);
                if (record is null) return;
                lock (Gate)
                {
                    if (Recorded.Add(record)) File.AppendAllText(path, record + "\n");
                }
            }
            catch (Exception)
            {
                // Diagnostics cannot change the outcome of an exception observed during unwinding.
            }
        };
    }

    static string? Describe(Exception exception)
    {
        Type type = exception.GetType();
        if (type.Namespace is not ("KhaozEngine.Gpu" or "KhaozEngine.Gpu.Vulkan")) return null;
        if (type.GetProperty("Reason")?.GetValue(exception) is not Enum reason) return null;
        string? site = exception.StackTrace?.Split('\n')[0].Trim();
        var methods = new StackTrace(exception).GetFrames().Select(frame => frame.GetMethod()).ToArray();
        var operation = methods.LastOrDefault(method => method?.DeclaringType?.FullName?.StartsWith(
            "KhaozEngine.Gpu.", StringComparison.Ordinal) == true);
        string? call = operation?.Name;
        var identifiers = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(property => property.Name != "Reason")
            .ToDictionary(property => property.Name, property => Scalar(property.GetValue(exception)));
        if (exception is ArgumentException argument) identifiers["ParamName"] = argument.ParamName;
        if (exception is ArgumentOutOfRangeException range) identifiers["ActualValue"] = Scalar(range.ActualValue);
        if (exception is ObjectDisposedException disposed) identifiers["ObjectName"] = disposed.ObjectName;
        call = identifiers.GetValueOrDefault("Command") ?? identifiers.GetValueOrDefault("Call") ?? call;
        return JsonSerializer.Serialize(new
        {
            type = type.FullName,
            message = exception.Message,
            site,
            call,
            family = Family(call, operation?.DeclaringType?.Name),
            reason = reason.ToString(),
            identifiers,
        });
    }

    static string? Scalar(object? value) => value switch
    {
        Type type => type.FullName,
        string or Enum or IConvertible => Convert.ToString(value, CultureInfo.InvariantCulture),
        _ => null,
    };

    static string Family(string? call, string? type) => call switch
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
