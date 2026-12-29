using System;
using System.Linq;
using Xunit;

namespace KhaozEngine.Tests;

public partial class ArchitectureTests
{
    [Fact]
    public void Attachment_definitions_reference_only_the_shared_primitives()
    {
        string[] actual = LoadGraph()["KhaozEngine.Attachments"].ProjectRefs
            .Select(Short).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "Primitives" }, actual);
    }

    [Fact]
    public void Attachment_rendering_keeps_its_existing_dependency_edges()
    {
        string[] actual = LoadGraph()["KhaozEngine.Attachments.Render3D"].ProjectRefs
            .Select(Short).OrderBy(name => name, StringComparer.Ordinal).ToArray();

        Assert.Equal(new[] { "Attachments", "Determinism", "Render3D", "Simulation" }, actual);
    }

    [Fact]
    public void TileWorldRenderer_ReferencesTheOptionalAttachmentCapability()
    {
        string[] actual = LoadGraph()["KhaozEngine.TileWorld.Render3D"].ProjectRefs
            .Select(Short).OrderBy(name => name, StringComparer.Ordinal).ToArray();

        Assert.Equal(new[] { "Attachments.Render3D", "Determinism", "Render2D", "Render3D", "Terrain", "Terrain.Render3D", "TileWorld" }, actual);
    }
}
