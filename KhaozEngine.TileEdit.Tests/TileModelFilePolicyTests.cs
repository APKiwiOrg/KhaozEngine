using System;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.TileEdit;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileEdit;

public sealed class TileModelFilePolicyTests
{
    [Theory]
    [InlineData("parent", false)]
    [InlineData("link", false)]
    [InlineData("absolute", false)]
    [InlineData("sibling", true)]
    [InlineData("ancestor-link", true)]
    public void Height_and_clearance_load_only_model_resources_inside_the_session_root(string route, bool allowed)
    {
        if (OperatingSystem.IsWindows() && route is "link" or "ancestor-link") return;

        using var temp = new TempDir();
        string root = temp.Sub("physical/content");
        string sessionRoot = root;
        string world = Path.Combine(root, "world");
        string kit = Path.Combine(root, "models");
        string model = Path.Combine(kit, "box.gltf");
        string buffer = route is "parent" or "link" ? temp.Sub("outside/geometry.bin") : Path.Combine(root, "shared", "geometry.bin");
        string reference = route switch
        {
            "absolute" => "/" + buffer[Path.GetPathRoot(buffer)!.Length..].Replace(Path.DirectorySeparatorChar, '/'),
            "link" => "linked.bin",
            _ => Path.GetRelativePath(kit, buffer).Replace(Path.DirectorySeparatorChar, '/'),
        };

        ClearanceGlbFixtures.WriteBox(model, new Vector3(-.5f, 0, -.5f), new Vector3(.5f, 2, .5f),
            externalBuffer: (reference, buffer));
        if (route == "link")
            File.CreateSymbolicLink(Path.Combine(kit, reference), buffer);
        if (route == "ancestor-link")
        {
            Directory.CreateSymbolicLink(temp.Sub("alias"), temp.Sub("physical"));
            sessionRoot = temp.Sub("alias/content");
        }

        TileEditSession session = CreateWorld(world, "../models", sessionRoot);

        var height = new ArchetypeHeightService(session).Measure(kit).Archetypes.Single(entry => entry.Id == "box");
        var issues = session.ClearanceIssues();
        if (allowed)
        {
            Assert.Equal(2f, height.Height);
            Assert.Null(height.Error);
            Assert.Empty(issues);
            return;
        }

        Assert.Null(height.Height);
        string heightError = Assert.IsType<string>(height.Error);
        var issue = Assert.Single(issues);
        Assert.Equal(TileWorldClearance.MeshCode, issue.Code);
        string refused = route == "absolute" ? "KHAOZ_GLTF_REASON_EXTERNAL_PATH_ROOTED" : Path.GetFileName(reference);
        foreach (string diagnostic in new[] { heightError, issue.Message })
        {
            Assert.Contains("box.gltf", diagnostic, StringComparison.Ordinal);
            Assert.Contains(refused, diagnostic, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_moved_world_without_a_content_root_reads_model_resources_in_its_new_folder()
    {
        using var temp = new TempDir();
        string original = temp.Sub("world");
        string moved = temp.Sub("moved");
        ClearanceGlbFixtures.WriteBox(Path.Combine(original, "models", "box.gltf"), new Vector3(-.5f, 0, -.5f),
            new Vector3(.5f, 2, .5f), externalBuffer: ("geometry.bin", Path.Combine(original, "models", "geometry.bin")));
        TileEditSession session = CreateWorld(original, "models", contentRoot: null);
        Assert.Empty(session.ClearanceIssues());

        Directory.Move(original, moved);
        TileEditSaveDestinationTests.Save(session.Editing!.Document, moved, TileNativeVersionSave.Instance);

        var height = new ArchetypeHeightService(session).Measure("models").Archetypes.Single(entry => entry.Id == "box");
        Assert.Null(height.Error);
        Assert.Equal(2f, height.Height);
        Assert.Empty(session.ClearanceIssues());
    }

    [Fact]
    public void A_root_refusal_returns_no_path_to_the_loader()
    {
        using var temp = new TempDir();
        string root = Directory.CreateDirectory(temp.Sub("content")).FullName;
        string sibling = temp.Sub("buffer.bin");
        File.WriteAllBytes(sibling, [0]);

        Assert.Null(TileEditContentPaths.ResolveModelFile(root, Path.Combine(root, "model.gltf"), sibling));
    }

    [Fact]
    public void A_missing_model_resource_reports_its_path()
    {
        using var temp = new TempDir();
        string root = Directory.CreateDirectory(temp.Sub("content")).FullName;
        string missing = Path.Combine(root, "missing.bin");

        var error = Assert.Throws<FileNotFoundException>(() =>
            TileEditContentPaths.ResolveModelFile(root, Path.Combine(root, "model.gltf"), missing));
        Assert.Equal(missing, error.FileName);
    }

    private static TileEditSession CreateWorld(string world, string meshRoot, string? contentRoot)
    {
        Directory.CreateDirectory(world);
        File.WriteAllText(Path.Combine(world, "props.json"), """
            {
              "materials": [ { "id": 1, "name": "ground", "color": "#587645" } ],
              "archetypes": [
                { "id": "box", "name": "Box", "meshRef": "box.gltf", "collisionKind": "None", "tags": ["subject"] },
                { "id": "obstacle", "name": "Obstacle", "meshRef": "box.gltf", "collisionKind": "None", "tags": ["obstacle"] }
              ]
            }
            """);
        var session = new TileEditSession();
        session.Create(world, "resources", "Resources", 1, 1f, ["props.json"], contentRoot);
        var mutate = new MutationService(session);
        mutate.TilesFill(new TileRect(0, 0, 1, 1), 0, underlay: 1);
        mutate.ClearanceSet(meshRoot, .1f, waiverTag: null);
        mutate.ClearanceRuleSet("check-box", ["subject"], ["obstacle"], tolerance: 0);
        mutate.ObjectPlace("box", 0, 0, 0);
        return session;
    }
}
