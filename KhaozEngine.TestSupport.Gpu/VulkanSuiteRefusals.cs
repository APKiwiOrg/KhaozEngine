using System;
using System.Diagnostics;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace KhaozEngine.Tests.Gpu;

internal static class VulkanSuiteRefusals
{
    internal static string? Describe(Exception? exception)
    {
        if (exception is null) return null;
        var leaves = exception is AggregateException aggregate ? aggregate.Flatten().InnerExceptions.ToArray() : [exception];
        return JsonSerializer.Serialize(leaves.Select(DescribeLeaf));
    }

    static object DescribeLeaf(Exception error)
    {
        Type type = error.GetType();
        if (type.Namespace is not ("KhaozEngine.Gpu" or "KhaozEngine.Gpu.Vulkan")
            || type.GetProperty("Reason")?.GetValue(error) is not Enum reason)
            return new { type = type.FullName };

        var operation = new StackTrace(error).GetFrames().Select(frame => frame.GetMethod())
            .LastOrDefault(method => method?.DeclaringType?.FullName?.StartsWith(
                "KhaozEngine.Gpu.", StringComparison.Ordinal) == true);
        var identifiers = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(property => property.Name != "Reason")
            .ToDictionary(property => property.Name, property => Scalar(property.GetValue(error)));
        if (error is ArgumentException argument) identifiers["ParamName"] = argument.ParamName;
        if (error is ArgumentOutOfRangeException range) identifiers["ActualValue"] = Scalar(range.ActualValue);
        if (error is ObjectDisposedException disposed) identifiers["ObjectName"] = disposed.ObjectName;
        string? call = identifiers.GetValueOrDefault("Command") ?? identifiers.GetValueOrDefault("Call") ?? operation?.Name;
        return new
        {
            type = type.FullName,
            call,
            family = Family(call, operation?.DeclaringType?.Name),
            reason = reason.ToString(),
            identifiers,
        };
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
