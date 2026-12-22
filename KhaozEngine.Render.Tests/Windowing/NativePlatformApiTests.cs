using System;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using KhaozEngine.Native.Interop;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

public sealed class NativePlatformApiTests
{
    [Fact]
    public void Startup_requires_exactly_the_platform_imports_windowing_calls()
    {
        using var assembly = new PEReader(File.OpenRead(typeof(AppWindow).Assembly.Location));
        var metadata = assembly.GetMetadataReader();
        var called = metadata.MemberReferences.Select(metadata.GetMemberReference)
            .Where(member => member.GetKind() == MemberReferenceKind.Method && DeclaredByTheBindings(member))
            .Select(member => metadata.GetString(member.Name))
            .Where(name => name.StartsWith("khaoz_platform_", StringComparison.Ordinal));

        Assert.Equal(called.Order(StringComparer.Ordinal), NativePlatformApi.Required.Order(StringComparer.Ordinal));

        bool DeclaredByTheBindings(MemberReference member) =>
            member.Parent.Kind == HandleKind.TypeReference && metadata.GetString(
                metadata.GetTypeReference((TypeReferenceHandle)member.Parent).Name) == nameof(KhaozNative);
    }
}
