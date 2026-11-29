using System;
using System.Collections.Generic;

namespace KhaozEngine.Gpu;

/// <summary>Checks a compiled program's bindings against the resource layouts a pipeline declares.</summary>
public static class GpuShaderBindingCheck
{
    /// <summary>Refuses unless every binding and every declared layout element match one to one by position and kind.</summary>
    public static void RequireMatches(GpuShaderProgram program, IReadOnlyList<GpuResourceLayoutDescription> layouts)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(layouts);

        var byPosition = new Dictionary<(int Set, int Binding), GpuShaderBinding>();
        var repeated = new HashSet<(int Set, int Binding)>();
        var bindingCount = new Dictionary<int, int>();
        foreach (var binding in program.Bindings)
        {
            if (!byPosition.TryAdd((binding.Set, binding.Binding), binding))
                repeated.Add((binding.Set, binding.Binding));
            bindingCount[binding.Set] = Math.Max(bindingCount.GetValueOrDefault(binding.Set), binding.Binding + 1);
        }

        int setCount = layouts.Count;
        foreach (int set in bindingCount.Keys) setCount = Math.Max(setCount, set + 1);
        for (int set = 0; set < setCount; set++)
        {
            var elements = set < layouts.Count ? layouts[set].Elements ?? [] : [];
            int count = Math.Max(elements.Length, bindingCount.GetValueOrDefault(set));
            for (int index = 0; index < count; index++)
            {
                if (repeated.Contains((set, index)))
                    throw Mismatch(program, set, index,
                        $"declares two bindings at set {set} binding {index}, so one layout element would answer for both");
                GpuResourceKind? declared = index < elements.Length ? elements[index].Kind : null;
                bool read = byPosition.TryGetValue((set, index), out var binding);
                if (read ? declared == binding.Kind : declared is null)
                    continue;
                throw Mismatch(program, set, index, read
                    ? $"reads {binding.Kind} '{binding.Name}' at set {set} binding {index}, but the pipeline layout declares {declared?.ToString() ?? "nothing"} there"
                    : $"reads nothing at set {set} binding {index}, but the pipeline layout declares {declared} there");
            }
        }
    }

    static ShaderValidationException Mismatch(GpuShaderProgram program, int set, int binding, string detail)
        => new(ShaderValidationRefusal.BundleLayoutMismatch, $"Shader program '{program.Id}' {detail}.")
        {
            Label = program.Id,
            Set = set,
            Binding = binding,
        };
}
