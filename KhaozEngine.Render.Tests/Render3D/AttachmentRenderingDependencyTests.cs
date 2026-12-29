using System;
using System.Linq;
using System.Reflection;
using KhaozEngine.Attachments.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

/// <summary>Guards attachment rendering against direct assembly references outside the package graph.</summary>
public sealed class AttachmentRenderingDependencyTests
{
    [Fact]
    public void Attachment_rendering_references_no_SharpGLTF_assembly()
    {
        Assembly arm = typeof(AttachmentSetCache).Assembly;
        Assert.Equal("KhaozEngine.Attachments.Render3D", arm.GetName().Name);

        string[] gltf = arm.GetReferencedAssemblies()
            .Select(a => a.Name ?? "")
            .Where(n => n.StartsWith("SharpGLTF", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.True(gltf.Length == 0,
            "KhaozEngine.Attachments.Render3D references SharpGLTF assemblies: [" + string.Join(", ", gltf) + "].");
    }
}
