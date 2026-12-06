using System;
using System.Linq;
using System.Reflection;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class PreciseShaderCompileTests
{
    [Fact]
    public void Compiler_context_copy_preserves_every_public_identifier()
    {
        var original = new ShaderValidationException(ShaderValidationRefusal.PreciseMslHelperUnsupported, "original");
        var properties = typeof(ShaderValidationException).GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        Assert.Equal(new[] { nameof(ShaderValidationException.Reason) },
            properties.Where(p => !p.CanWrite).Select(p => p.Name).Order(StringComparer.Ordinal));
        var identifiers = properties.Where(p => p.CanWrite).ToArray();
        Assert.True(identifiers.Length > 40);
        foreach (var property in identifiers)
        {
            Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            object value = type == typeof(string) ? "original-" + property.Name
                : type == typeof(int) ? 17
                : type == typeof(uint) ? 23u
                : type == typeof(bool) ? true
                : type.IsEnum ? Enum.GetValues(type).GetValue(0)!
                : type == typeof(System.Collections.Generic.IReadOnlyList<string>) ? new[] { "one", "two" }
                : throw new NotSupportedException("Add a distinct copy marker for " + property.Name);
            property.SetValue(original, value);
        }
        var copied = original.WithContext("wrapped", "new-label", GpuShaderStages.Compute, "new-target");
        Assert.Equal(original.Reason, copied.Reason);
        Assert.Same(original, copied.InnerException);
        foreach (var property in identifiers)
        {
            if (property.Name == nameof(ShaderValidationException.RepairSourcePaths))
                Assert.True(copied.RepairSourcePaths is { } paths && original.RepairSourcePaths!.SequenceEqual(paths),
                    "Identifier " + property.Name + " was not copied.");
            else Assert.True(Equals(property.GetValue(original), property.GetValue(copied)),
                "Identifier " + property.Name + " was not copied. Expected "
                + property.GetValue(original) + ", actual " + (property.GetValue(copied) ?? "<null>") + ".");
        }
    }

}
